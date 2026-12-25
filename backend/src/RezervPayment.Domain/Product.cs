namespace RezervPayment.Domain;

public sealed class Product
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public decimal Price { get; set; }
    public required string Currency { get; set; }
    public PaymentType PaymentType { get; set; }
}
