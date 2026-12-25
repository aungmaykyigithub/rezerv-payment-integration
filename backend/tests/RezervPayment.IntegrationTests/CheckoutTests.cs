using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RezervPayment.API;
using RezervPayment.Application;
using RezervPayment.Domain;
using RezervPayment.Infrastructure;
using StackExchange.Redis;
using Xunit;

namespace RezervPayment.IntegrationTests;

[Collection("Local checkout")]
public class CheckoutTests
{
    private sealed class StubProvider : IPaymentProvider
    {
        public int Calls;
        public int Inquiries;
        public bool Missing;
        public string Invoice = "";
        public readonly string Token = Guid.NewGuid().ToString("N");
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PaymentResult> StartAsync(PaymentOrder order, string? savedToken, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Invoice = order.InvoiceNo;
            Started.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            return new PaymentResult("0000", "OK", new Uri("https://example.com/pay")) { PaymentToken = "demo" };
        }

        public Task<string> VerifiedInvoiceAsync(string payload) => Task.FromResult(Invoice);
        public Task<PaymentResult> VerifyNotificationAsync(string payload, PaymentOrder expected) =>
            Task.FromResult(payload == "declined" ? new PaymentResult("1005", "Declined", Status: TransactionStatus.Failed)
                : Paid());
        private PaymentResult Paid() => new("0000", "OK", null, TransactionStatus.Succeeded, "VI",
            "411111XXXXXX1111", "demo-ref") { CustomerToken = Token };
        public Task<PaymentResult> InquireAsync(PaymentOrder order, CancellationToken ct)
        {
            Interlocked.Increment(ref Inquiries);
            if (Missing) throw new PaymentNotFoundException();
            return Task.FromResult(Paid() with { CustomerToken = null });
        }
    }

    [Theory]
    [InlineData(false, false, "Succeeded")]
    [InlineData(true, false, "Pending")]
    [InlineData(false, true, "Succeeded")]
    public async Task RecoverLostResponseWithoutResubmitting(bool missing, bool notified, string expected)
    {
        var fake = new StubProvider { Missing = missing };
        fake.Release.TrySetResult();
        var services = new ServiceCollection();
        services.AddInfrastructure(null, ConnectivityTests.LocalPassword(), "127.0.0.1:6379");
        services.AddSingleton<IPaymentProvider>(fake);
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var key = Guid.NewGuid().ToString();
        var invoice = "INV" + Guid.NewGuid().ToString("N");
        var request = new CheckoutRequest(2, 3);
        var row = new RezervPayment.Domain.Transaction
        {
            CustomerId = 2, ProductId = 3, Amount = 50, Currency = "SGD",
            InvoiceNo = invoice, IdempotencyKey = key,
            Status = notified ? TransactionStatus.Succeeded : TransactionStatus.Pending,
            CreatedAt = DateTime.UtcNow.AddMinutes(-5)
        };
        db.Transactions.Add(row);
        await db.SaveChangesAsync();
        try
        {
            await using var restart = root.CreateAsyncScope();
            var service = restart.ServiceProvider.GetRequiredService<CheckoutService>();
            var conflict = await Assert.ThrowsAsync<CheckoutError>(() =>
                service.StartAsync(request with { ProductId = 1 }, key, default));
            Assert.Equal(409, conflict.Status);
            Assert.Equal(0, fake.Inquiries);
            var recovered = await service.StartAsync(request, key, default);
            Assert.Equal(new CheckoutResponse(invoice, expected, null), recovered);
            Assert.Equal(recovered, await service.StartAsync(request, key, default));
            Assert.Equal(notified ? 0 : 1, fake.Inquiries);
            Assert.Equal(0, fake.Calls);
            Assert.Equal(1, await db.Transactions.CountAsync(t => t.IdempotencyKey == key));
            if (missing)
            {
                fake.Missing = false;
                Assert.Equal("Succeeded", (await service.ConfirmAsync(invoice, default)).Status);
                Assert.Equal(recovered, await service.StartAsync(request, key, default));
                Assert.Equal(0, fake.Calls);
            }
        }
        finally { await db.Transactions.Where(t => t.IdempotencyKey == key).ExecuteDeleteAsync(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MysqlReservationSurvivesLostLeaseOrUnreachableRedis(bool offline)
    {
        var fake = new StubProvider();
        var services = new ServiceCollection();
        // An unused loopback port isolates this test from the running Redis service.
        services.AddInfrastructure(null, ConnectivityTests.LocalPassword(), offline
            ? "127.0.0.1:1,connectRetry=0,connectTimeout=300,asyncTimeout=400" : "127.0.0.1:6379");
        services.AddSingleton<IPaymentProvider>(fake);
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var key = Guid.NewGuid().ToString();
        var lockKey = "rezerv:checkout:" + key;
        var redis = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        async Task<CheckoutResponse> Start()
        {
            await using var caller = root.CreateAsyncScope();
            return await caller.ServiceProvider.GetRequiredService<CheckoutService>()
                .StartAsync(new CheckoutRequest(2, 3), key, default);
        }
        var first = Start();
        try
        {
            await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (!offline)
            {
                Assert.True(await redis.KeyExpireAsync(lockKey, TimeSpan.FromMilliseconds(10)));
                await Task.Delay(100);
                Assert.True(await redis.LockTakeAsync(lockKey, "replacement", TimeSpan.FromSeconds(15)));
            }
            var conflict = await Assert.ThrowsAsync<CheckoutError>(Start);
            Assert.Equal(409, conflict.Status);
            fake.Release.TrySetResult();
            var result = await first;
            Assert.Equal(result, await Start());
            if (!offline) Assert.Equal("replacement", (string?)await redis.StringGetAsync(lockKey));
            Assert.Equal(1, fake.Calls);
            Assert.Equal(1, await db.Transactions.CountAsync(t => t.IdempotencyKey == key));
        }
        finally
        {
            fake.Release.TrySetResult();
            try { await first; }
            finally
            {
                await db.Transactions.Where(t => t.IdempotencyKey == key).ExecuteDeleteAsync();
                if (!offline) await redis.LockReleaseAsync(lockKey, "replacement");
            }
        }
    }

    [Fact]
    public async Task LateConflictingTokensCanClaimInvoiceOnlyOnce()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(null, ConnectivityTests.LocalPassword(), "127.0.0.1:6379");
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var key = Guid.NewGuid().ToString();
        var a = key + "-a";
        var b = key + "-b";
        var row = new RezervPayment.Domain.Transaction
        {
            CustomerId = 2, ProductId = 3, Amount = 50, Currency = "SGD",
            InvoiceNo = "INV" + Guid.NewGuid().ToString("N"), IdempotencyKey = key,
            Status = TransactionStatus.Pending
        };
        db.Transactions.Add(row);
        await db.SaveChangesAsync();
        async Task Apply(PaymentResult result)
        {
            await using var isolated = root.CreateAsyncScope();
            await isolated.ServiceProvider.GetRequiredService<ICheckoutStore>()
                .SaveResultAsync(row, result, false, default);
        }
        var success = new PaymentResult("0000", "OK", null, TransactionStatus.Succeeded,
            "VI", "411111XXXXXX1111", "ref");
        try
        {
            await Apply(new PaymentResult("2001", "Processing"));
            Assert.Equal(TransactionStatus.Pending, (await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == row.Id)).Status);
            await Apply(success);
            await Apply(success with { CustomerToken = a, ProviderReference = "other" });
            Assert.False(await db.CustomerCards.AnyAsync(c => c.CustomerToken == a));
            await Task.WhenAll(Apply(success with { CustomerToken = a }), Apply(success with { CustomerToken = b }));
            await Apply(success with { CustomerToken = b });
            await Apply(success with { CustomerToken = a });
            await Apply(new PaymentResult("2001", "Processing"));
            Assert.Equal(1, await db.CustomerCards.CountAsync(c => c.CustomerToken == a || c.CustomerToken == b));
            var final = await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == row.Id);
            Assert.True(final.CardClaimed);
            Assert.Equal(TransactionStatus.Succeeded, final.Status);
            Assert.Equal("0000", final.RespCode);
        }
        finally
        {
            await db.Transactions.Where(t => t.IdempotencyKey == key).ExecuteDeleteAsync();
            await db.CustomerCards.Where(c => c.CustomerId == 2 && (c.CustomerToken == a || c.CustomerToken == b)).ExecuteDeleteAsync();
            await scope.ServiceProvider.GetRequiredService<ILookupCache>().InvalidateAsync(CheckoutLookups.CardsKey(2));
        }
    }

    [Fact]
    public async Task TenHttpRequestsOneReservationOneProviderCallAndIdempotentNotification()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var fake = new StubProvider();
        builder.Services.AddInfrastructure(null, ConnectivityTests.LocalPassword(), "127.0.0.1:6379");
        builder.Services.AddSingleton<IPaymentProvider>(fake);
        await using var app = builder.Build();
        app.MapCheckout();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var redis = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = Guid.NewGuid().ToString();
        var lookups = scope.ServiceProvider.GetRequiredService<CheckoutLookups>();
        var owner = 2;
        var original = (await lookups.CardsAsync(owner, default))!;
        var body = new CheckoutRequest(owner, 3);
        Task<HttpResponseMessage> Send() => client.PostAsJsonAsync("/api/checkout", body);
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Send()).StatusCode);
            client.DefaultRequestHeaders.Add("Idempotency-Key", key);
            var requests = Enumerable.Range(0, 10).Select(_ => Send()).ToList();
            await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await redis.KeyExistsAsync("rezerv:checkout:" + key));
            var winner = await Task.WhenAny(requests).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.Conflict, (await winner).StatusCode);
            fake.Release.TrySetResult();
            var replies = await Task.WhenAll(requests);
            Assert.All(replies, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict));
            var first = await replies.First(r => r.IsSuccessStatusCode).Content.ReadAsStringAsync();
            foreach (var reply in replies.Where(r => r.IsSuccessStatusCode))
                Assert.Equal(first, await reply.Content.ReadAsStringAsync());
            Assert.Equal(1, fake.Calls);
            Assert.False(await redis.KeyExistsAsync("rezerv:checkout:" + key));
            var row = await db.Transactions.AsNoTracking().SingleAsync(t => t.IdempotencyKey == key);
            Assert.Equal(50m, row.Amount);
            Assert.Equal("demo", row.PaymentToken);
            Assert.Equal(TransactionStatus.Pending, row.Status);
            var conflict = await client.PostAsJsonAsync("/api/checkout", body with { ProductId = 1 });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var route = "/api/transactions/" + row.InvoiceNo;
            Task<HttpResponseMessage> Notify(string payload) =>
                client.PostAsJsonAsync("/api/payments/2c2p/notification", new { payload });
            var callbacks = await Task.WhenAll(Notify("ok"), Notify("ok"), client.PostAsync(route + "/inquiry", null));
            Assert.All(callbacks, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            Assert.Equal(HttpStatusCode.OK, (await Notify("declined")).StatusCode);
            var details = await client.GetFromJsonAsync<TransactionDetails>(route);
            Assert.Equal("Succeeded", details!.Status);
            Assert.NotNull(details.PaidAt);
            Assert.Equal(1, await db.CustomerCards.CountAsync(c => c.CustomerToken == fake.Token));
            var current = (await lookups.CardsAsync(owner, default))!;
            Assert.Equal(original.Length + 1, current.Length);
            Assert.Equal(first, await (await Send()).Content.ReadAsStringAsync());
            Assert.Equal(1, fake.Calls);
            var card = await db.CustomerCards.SingleAsync(c => c.CustomerToken == fake.Token);
            client.DefaultRequestHeaders.Remove("Idempotency-Key");
            client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
            var forbidden = await client.PostAsJsonAsync("/api/checkout", new CheckoutRequest(1, 3, card.Id));
            Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
            Assert.Equal(1, fake.Calls);
        }
        finally
        {
            fake.Release.TrySetResult();
            await app.StopAsync();
            await db.Transactions.Where(t => t.IdempotencyKey == key).ExecuteDeleteAsync();
            await db.CustomerCards.Where(c => c.CustomerId == owner && c.CustomerToken == fake.Token).ExecuteDeleteAsync();
            await scope.ServiceProvider.GetRequiredService<ILookupCache>().InvalidateAsync(CheckoutLookups.CardsKey(owner));
        }
    }
}
