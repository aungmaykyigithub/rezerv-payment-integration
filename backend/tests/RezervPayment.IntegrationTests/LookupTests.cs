using Microsoft.Extensions.DependencyInjection;
using RezervPayment.Application;
using RezervPayment.Domain;
using RezervPayment.Infrastructure;
using StackExchange.Redis;
using Xunit;

namespace RezervPayment.IntegrationTests;

public class LookupTests
{
    [Fact]
    public async Task CacheReusesDataAndReloadsAfterInvalidation()
    {
        await using var provider = ConnectivityTests.CreateProvider();
        var cache = provider.GetRequiredService<ILookupCache>();
        var redis = provider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = $"tests:{Guid.NewGuid():N}";
        var calls = 0;
        Task<string> Read() => cache.GetAsync(key, TimeSpan.FromMinutes(1),
            () => Task.FromResult((++calls).ToString()), default);
        try
        {
            Assert.Equal("1", await Read());
            Assert.Equal("1", await Read());
            await cache.InvalidateAsync(key);
            Assert.Equal("2", await Read());
        }
        finally
        {
            await redis.KeyDeleteAsync("rezerv:lookup:v1:" + key);
        }
    }

    [Fact]
    public async Task CardWritesRefreshOnlyMaskedCardData()
    {
        await using var provider = ConnectivityTests.CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<PaymentDbContext>();
        var lookups = services.GetRequiredService<CheckoutLookups>();
        var redis = services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var owner = (await lookups.CustomersAsync(default)).First().Id;
        var before = (await lookups.CardsAsync(owner, default))!;
        var card = new CustomerCard
        {
            Id = -Random.Shared.Next(1, int.MaxValue),
            CustomerId = owner, CustomerToken = Guid.NewGuid().ToString("N"),
            MaskedCardNo = "411111XXXXXX1111"
        };
        db.CustomerCards.Add(card);
        await db.SaveChangesAsync();
        try
        {
            var after = await lookups.CardsAsync(owner, default);
            Assert.Contains(new CardDto(card.Id, card.MaskedCardNo), after!);
            var raw = (await redis.StringGetAsync("rezerv:lookup:v1:" + CheckoutLookups.CardsKey(owner))).ToString();
            Assert.Contains(card.MaskedCardNo, raw);
            Assert.DoesNotContain(card.CustomerToken, raw);
        }
        finally
        {
            db.CustomerCards.Remove(card);
            await db.SaveChangesAsync();
        }
        Assert.Equal(before, await lookups.CardsAsync(owner, default));
    }
}
