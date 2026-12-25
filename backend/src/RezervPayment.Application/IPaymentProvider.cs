using RezervPayment.Domain;

namespace RezervPayment.Application;

// Supplied by the checkout service from persisted data, never bound from a public request.
public sealed record PaymentOrder(string InvoiceNo, decimal Amount, string Description, PaymentType Type);

public sealed record PaymentResult(string Code, string? Description, Uri? RedirectUrl = null,
    TransactionStatus Status = TransactionStatus.Pending, string? Channel = null,
    string? MaskedAccount = null, string? ProviderReference = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? CustomerToken { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PaymentToken { get; init; }
    public override string ToString() => $"PaymentResult({Status}, {Code})";
}

public interface IPaymentProvider
{
    Task<PaymentResult> StartAsync(PaymentOrder order, string? savedToken, CancellationToken ct);
    Task<PaymentResult> InquireAsync(PaymentOrder order, CancellationToken ct);
    Task<string> VerifiedInvoiceAsync(string payload);
    Task<PaymentResult> VerifyNotificationAsync(string payload, PaymentOrder expected);
}

public class PaymentProtocolException(string message) : Exception(message);

public sealed class PaymentNotFoundException() : PaymentProtocolException("Provider transaction not found (2002).");

