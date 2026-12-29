using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RezervPayment.Application;
using RezervPayment.Domain;

namespace RezervPayment.Infrastructure.TwoC2P;

public sealed class TwoC2PClient : IPaymentProvider
{
    public static readonly Uri Sandbox = new("https://sandbox-pgw.2c2p.com/payment/4.3/");
    private readonly HttpClient http;
    private readonly TwoC2POptions options;
    private readonly TwoC2PJwt jwt;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public TwoC2PClient(HttpClient http, TwoC2POptions options)
    {
        if (!options.IsConfigured) throw new InvalidOperationException("Configure the TwoC2P sandbox settings.");
        this.http = http;
        this.options = options;
        jwt = new TwoC2PJwt(options.SecretKey);
    }

    public async Task<PaymentResult> StartAsync(PaymentOrder order, string? savedToken, CancellationToken ct)
    {
        ValidateOrder(order);
        var saved = savedToken is not null;
        if (saved && string.IsNullOrWhiteSpace(savedToken))
            throw new ArgumentException("Empty saved card token.", nameof(savedToken));
        var recurring = order.Type == PaymentType.Recurring;
        var frontendReturnUrl = options.FrontendReturnUrl
            + (options.FrontendReturnUrl.Contains('?') ? "&" : "?")
            + "invoiceNo=" + Uri.EscapeDataString(order.InvoiceNo);
        var response = await SignedPostAsync("paymentToken", new
        {
            merchantID = options.MerchantId, order.InvoiceNo, order.Description, order.Amount,
            currencyCode = "SGD", frontendReturnUrl, backendReturnUrl = options.BackendReturnUrl,
            paymentChannel = saved || recurring ? new[] { "CC" } : null,
            tokenize = recurring && !saved ? true : (bool?)null,
            customerToken = saved ? new[] { savedToken } : null,
            customerTokenOnly = saved ? true : (bool?)null,
            request3Ds = saved ? "N" : null
        }, ct);
        if (response.RespCode == "2001") return new PaymentResult("2001", response.RespDesc);
        if (response.RespCode != "0000") return Failed(response);
        if (string.IsNullOrWhiteSpace(response.PaymentToken))
            throw new PaymentProtocolException("Missing payment token.");
        if (!saved)
            return new PaymentResult(response.RespCode, response.RespDesc, Redirect(response.WebPaymentUrl))
                { PaymentToken = response.PaymentToken };

        // Do Payment uses plain JSON. Never retry a potentially accepted charge here.
        var direct = await PostAsync<Reply>("payment", new
        {
            response.PaymentToken, responseReturnUrl = frontendReturnUrl,
            clientID = Guid.NewGuid().ToString(), locale = "en",
            payment = new
            {
                code = new { channelCode = "CC" },
                data = new { customerToken = savedToken, accountTokenization = false }
            }
        }, ct);
        CheckCode(direct);
        var result = direct.RespCode switch
        {
            "1001" => new PaymentResult(direct.RespCode, direct.RespDesc, Redirect(direct.Data.ValueKind == JsonValueKind.String ? direct.Data.GetString() : null)),
            "2000" => await InquireAsync(order, ct),
            "2001" => new PaymentResult("2001", direct.RespDesc),
            _ => Failed(direct)
        };
        return result with { PaymentToken = response.PaymentToken };
    }

    public async Task<PaymentResult> InquireAsync(PaymentOrder order, CancellationToken ct)
    {
        ValidateOrder(order);
        var reply = await SignedPostAsync("paymentInquiry",
            new { merchantID = options.MerchantId, order.InvoiceNo, locale = "en" }, ct);//Request တည်ဆောက်
        if (reply.RespCode == "2002")
            throw new PaymentNotFoundException();
        return Confirm(reply, order);
    }

    public async Task<string> VerifiedInvoiceAsync(string payload)
    {
        var reply = await DecodeAsync(payload);
        if (string.IsNullOrWhiteSpace(reply.InvoiceNo) || reply.InvoiceNo.Length > 50)
            throw new PaymentProtocolException("Missing invoice.");
        return reply.InvoiceNo;
    }

    public async Task<PaymentResult> VerifyNotificationAsync(string payload, PaymentOrder expected)
    {
        ValidateOrder(expected);
        return Confirm(await DecodeAsync(payload), expected);
    }

    private PaymentResult Confirm(Reply reply, PaymentOrder order)
    {
        if (reply.MerchantID != options.MerchantId || reply.InvoiceNo != order.InvoiceNo
            || reply.Amount != order.Amount || reply.CurrencyCode != "SGD")
            throw new PaymentProtocolException("Payment details do not match the order.");
        if (reply.RespCode == "2001") return new PaymentResult("2001", reply.RespDesc);
        if (reply.RespCode != "0000") return Failed(reply);
        var account = reply.AccountNo;
        if (account?.Length > 30 || (account is not null && account.Count(char.IsDigit) > 10))
            account = null;
        return new PaymentResult(reply.RespCode, reply.RespDesc, null, TransactionStatus.Succeeded,
            reply.ChannelCode, account, reply.TranRef ?? reply.ReferenceNo)
            { CustomerToken = reply.CustomerToken };
    }

    private static void ValidateOrder(PaymentOrder order)
    {
        if (string.IsNullOrWhiteSpace(order.InvoiceNo) || order.InvoiceNo.Length > 50 ||
            order.Amount <= 0 || decimal.Round(order.Amount, 2) != order.Amount || !Enum.IsDefined(order.Type))
            throw new ArgumentException("Invalid payment order.");
    }

    private static Uri Redirect(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != "https"
            || url.UserInfo.Length != 0 || url.IsLoopback)
            throw new PaymentProtocolException("Invalid provider redirect.");
        return url;
    }

    private static PaymentResult Failed(Reply reply) =>
        new(reply.RespCode, reply.RespDesc, Status: TransactionStatus.Failed);

    private async Task<Reply> SignedPostAsync(string path, object body, CancellationToken ct)
    {
        var envelope = await PostAsync<Envelope>(path, new { payload = jwt.Sign(JsonSerializer.Serialize(body, Json)) }, ct);//ြjwt လုပ်တဲ့ပိုင်း
        return await DecodeAsync(envelope.Payload);
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct) where T : class
    {
        using var result = await http.PostAsJsonAsync(new Uri(Sandbox, path), body, Json, ct);//2C2P ကို api တကယ်ခေါ်တဲ့ အပိုင်း
        result.EnsureSuccessStatusCode();
        return await result.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new PaymentProtocolException("Missing provider response.");
    }

    private async Task<Reply> DecodeAsync(string payload)
    {
        var reply = JsonSerializer.Deserialize<Reply>(await jwt.VerifyAsync(payload), Json)
            ?? throw new PaymentProtocolException("Empty payment response.");
        CheckCode(reply);
        if (reply.MerchantID is not null && reply.MerchantID != options.MerchantId)
            throw new PaymentProtocolException("Wrong payment merchant.");
        return reply;
    }

    private static void CheckCode(Reply reply)
    {
        if (string.IsNullOrWhiteSpace(reply.RespCode))
            throw new PaymentProtocolException("Missing provider response code.");
    }

    private sealed record Envelope(string Payload);
    private sealed record Reply(string RespCode, string? RespDesc, string? PaymentToken,
        string? WebPaymentUrl, JsonElement Data, string? MerchantID, string? InvoiceNo, decimal? Amount,
        string? CurrencyCode, string? ChannelCode, string? AccountNo, string? TranRef,
        string? ReferenceNo, string? CustomerToken);
}



