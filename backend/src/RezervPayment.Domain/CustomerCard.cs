namespace RezervPayment.Domain;

public sealed class CustomerCard
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public required string CustomerToken { get; set; }
    public required string MaskedCardNo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
