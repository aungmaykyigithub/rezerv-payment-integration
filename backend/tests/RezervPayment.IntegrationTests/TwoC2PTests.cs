using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using RezervPayment.Application;
using RezervPayment.Domain;
using RezervPayment.Infrastructure.TwoC2P;
using Xunit;

namespace RezervPayment.IntegrationTests;

public class TwoC2PTests
{
    private static readonly TwoC2POptions Options = new()
    {
        MerchantId = "TEST", SecretKey = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
        FrontendReturnUrl = "https://store.example/result",
        BackendReturnUrl = "https://api.example/notify"
    };
    private static readonly PaymentOrder Order = new("INV001", 25m, "Class", PaymentType.OneTime);
    private static string Sign(object body, string? secret = null) =>
        new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(
            JsonSerializer.Serialize(body), new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret ?? Options.SecretKey)),
                SecurityAlgorithms.HmacSha256));

    private static object Confirmation(string code = "0000", decimal amount = 25, string currency = "SGD",
        string invoice = "INV001", string merchant = "TEST") => new
    {
        merchantID = merchant, invoiceNo = invoice, amount, currencyCode = currency, respCode = code,
        customerToken = "demo-card", channelCode = "VI", accountNo = "411111XXXXXX1111", tranRef = "ref"
    };

    private sealed class Gateway(string directCode = "2000", string inquiryCode = "0000") : HttpMessageHandler
    {
        public List<(string Path, JsonElement Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var path = request.RequestUri!.Segments.Last();
            Assert.Equal(new Uri(TwoC2PClient.Sandbox, path), request.RequestUri);
            var json = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            if (path != "payment")
            {
                var token = json.GetProperty("payload").GetString()!;
                var signed = new JsonWebToken(token);
                Assert.Equal("HS256", signed.Alg);
                json = JsonSerializer.Deserialize<JsonElement>(Base64UrlEncoder.Decode(signed.EncodedPayload));
                Assert.Equal("TEST", json.GetProperty("merchantID").GetString());
                Assert.Equal("INV001", json.GetProperty("invoiceNo").GetString());
            }
            Calls.Add((path, json));
            object reply = path switch
            {
                "paymentToken" => new { payload = Sign(new { respCode = "0000", paymentToken = "session",
                    webPaymentUrl = "https://sandbox-pgw-ui.2c2p.com/payment/test" }) },
                "payment" => new { respCode = directCode, data = "https://bank.example/3ds" },
                "paymentInquiry" => new { payload = Sign(Confirmation(inquiryCode)) },
                _ => throw new InvalidOperationException(path)
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
        }
    }

    [Theory]
    [InlineData(PaymentType.OneTime)]
    [InlineData(PaymentType.Recurring)]
    public async Task HostedPaymentIsPending(PaymentType type)
    {
        var gateway = new Gateway();
        using var http = new HttpClient(gateway);
        var result = await new TwoC2PClient(http, Options).StartAsync(Order with { Type = type }, null, default);
        Assert.Equal(TransactionStatus.Pending, result.Status);
        Assert.Equal("sandbox-pgw-ui.2c2p.com", result.RedirectUrl!.Host);
        Assert.Equal("session", result.PaymentToken);
        var body = Assert.Single(gateway.Calls).Body;
        Assert.Equal(25m, body.GetProperty("amount").GetDecimal());
        Assert.Equal("SGD", body.GetProperty("currencyCode").GetString());
        Assert.Equal(Options.BackendReturnUrl, body.GetProperty("backendReturnUrl").GetString());
        Assert.EndsWith("?invoiceNo=INV001", body.GetProperty("frontendReturnUrl").GetString());
        Assert.False(body.TryGetProperty("customerToken", out _));
        if (type == PaymentType.OneTime)
        {
            Assert.False(body.TryGetProperty("paymentChannel", out _));
            Assert.False(body.TryGetProperty("tokenize", out _));
        }
        else
        {
            Assert.Equal("CC", body.GetProperty("paymentChannel")[0].GetString());
            Assert.True(body.GetProperty("tokenize").GetBoolean());
        }
    }

    [Theory]
    [InlineData("0000", TransactionStatus.Succeeded)]
    [InlineData("1005", TransactionStatus.Failed)]
    public async Task DirectCompletionRequiresInquiry(string code, TransactionStatus expected)
    {
        var gateway = new Gateway(inquiryCode: code);
        using var http = new HttpClient(gateway);
        var result = await new TwoC2PClient(http, Options).StartAsync(Order, "saved", default);
        Assert.Equal(expected, result.Status);
        Assert.Equal(new[] { "paymentToken", "payment", "paymentInquiry" }, gateway.Calls.Select(c => c.Path));
        var token = gateway.Calls[0].Body;
        Assert.Equal("saved", token.GetProperty("customerToken")[0].GetString());
        Assert.True(token.GetProperty("customerTokenOnly").GetBoolean());
        Assert.Equal("N", token.GetProperty("request3Ds").GetString());
        var direct = gateway.Calls[1].Body;
        Assert.False(direct.TryGetProperty("payload", out _));
        Assert.Equal("session", direct.GetProperty("paymentToken").GetString());
        var payment = direct.GetProperty("payment");
        Assert.Equal("CC", payment.GetProperty("code").GetProperty("channelCode").GetString());
        Assert.Equal("saved", payment.GetProperty("data").GetProperty("customerToken").GetString());
    }

    [Fact]
    public async Task InProgressRecurringCardUsesInquiryWithoutAnotherCharge()
    {
        var gateway = new Gateway("2001");
        using var http = new HttpClient(gateway);
        var client = new TwoC2PClient(http, Options);
        var recurring = Order with { Type = PaymentType.Recurring };
        var pending = await client.StartAsync(recurring, "saved", default);
        Assert.Equal("2001", pending.Code);
        Assert.Equal(TransactionStatus.Pending, pending.Status);
        Assert.Null(pending.RedirectUrl);
        Assert.True(gateway.Calls[0].Body.GetProperty("customerTokenOnly").GetBoolean());
        Assert.Equal(TransactionStatus.Succeeded, (await client.InquireAsync(recurring, default)).Status);
        Assert.Equal(new[] { "paymentToken", "payment", "paymentInquiry" }, gateway.Calls.Select(c => c.Path));
    }

    [Fact]
    public async Task SignedInProgressIsNeitherDeclineNorApproval()
    {
        using var http = new HttpClient(new Gateway(inquiryCode: "2001"));
        var client = new TwoC2PClient(http, Options);
        Assert.Equal(TransactionStatus.Pending, (await client.InquireAsync(Order, default)).Status);
        var result = await client.VerifyNotificationAsync(Sign(Confirmation("2001")), Order);
        Assert.Equal(TransactionStatus.Pending, result.Status);
        Assert.Null(result.CustomerToken);
        await Assert.ThrowsAsync<PaymentProtocolException>(() =>
            client.VerifyNotificationAsync(Sign(Confirmation("2001", amount: 1)), Order));
    }

    [Fact]
    public async Task ThreeDsWaitsForReturnBeforeInquiry()
    {
        var gateway = new Gateway("1001");
        using var http = new HttpClient(gateway);
        var client = new TwoC2PClient(http, Options);
        var pending = await client.StartAsync(Order with { Type = PaymentType.Recurring }, "saved", default);
        Assert.Equal(2, gateway.Calls.Count);
        Assert.Equal(TransactionStatus.Pending, pending.Status);
        Assert.Equal("bank.example", pending.RedirectUrl!.Host);
        var confirmed = await client.InquireAsync(Order, default);
        Assert.Equal(TransactionStatus.Succeeded, confirmed.Status);
        Assert.Equal("ref", confirmed.ProviderReference);
    }

    [Fact]
    public async Task MissingProviderTransactionCannotConfirmPayment()
    {
        using var http = new HttpClient(new Gateway(inquiryCode: "2002"));
        var client = new TwoC2PClient(http, Options);
        await Assert.ThrowsAsync<PaymentNotFoundException>(() => client.InquireAsync(Order, default));
    }

    [Fact]
    public async Task RejectsUntrustedOrMismatchedNotifications()
    {
        using var http = new HttpClient(new Gateway());
        var client = new TwoC2PClient(http, Options);
        foreach (var payload in new[] { "invalid", Sign(Confirmation(), new string('x', 64)),
            Sign(Confirmation(amount: 24)), Sign(Confirmation(currency: "USD")),
            Sign(Confirmation(invoice: "OTHER")), Sign(Confirmation(merchant: "OTHER")) })
            await Assert.ThrowsAsync<PaymentProtocolException>(() => client.VerifyNotificationAsync(payload, Order));
        var result = await client.VerifyNotificationAsync(Sign(Confirmation()), Order);
        Assert.Equal("demo-card", result.CustomerToken);
        Assert.DoesNotContain("demo-card", JsonSerializer.Serialize(result));
    }
}

