namespace RezervPayment.Domain;

public sealed class Transaction
{
    public long Id { get; set; }
    public int CustomerId { get; set; }
    public int ProductId { get; set; }
    public required string InvoiceNo { get; set; }
    public required string IdempotencyKey { get; set; }
    public int? CustomerCardId { get; set; }
    public string? PaymentToken { get; set; }
    public string? RedirectUrl { get; set; }
    public bool CardClaimed { get; set; }
    public string? CheckoutStatus { get; set; }
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    public TransactionStatus Status { get; set; }
    public string? PaymentChannel { get; set; }
    public string? MaskedCardNo { get; set; }
    public string? ProviderRef { get; set; }
    public string? RespCode { get; set; }
    public string? RespDesc { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PaidAt { get; set; }
}

