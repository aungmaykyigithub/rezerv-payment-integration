using Microsoft.EntityFrameworkCore;
using RezervPayment.Application;

namespace RezervPayment.Infrastructure;

internal sealed class LookupReader(PaymentDbContext db) : ILookupReader
{
    public Task<CustomerDto[]> CustomersAsync(CancellationToken token) =>
        db.Customers.AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new CustomerDto(c.Id, c.FirstName, c.LastName, c.Email))
            .ToArrayAsync(token);

    public Task<ProductDto[]> ProductsAsync(CancellationToken token) =>
        db.Products.AsNoTracking().OrderBy(p => p.Id)
            .Select(p => new ProductDto(p.Id, p.Name, p.Description, p.Price, p.Currency, p.PaymentType))
            .ToArrayAsync(token);

    public Task<CardDto[]> CardsAsync(int customerId, CancellationToken token) =>
        db.CustomerCards.AsNoTracking().Where(c => c.CustomerId == customerId).OrderBy(c => c.Id)
            .Select(c => new CardDto(c.Id, c.MaskedCardNo))
            .ToArrayAsync(token);
}
