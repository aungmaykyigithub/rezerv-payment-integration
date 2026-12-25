using System.Text.Json.Serialization;
using RezervPayment.Domain;

namespace RezervPayment.Application;

public sealed record CustomerDto(int Id, string FirstName, string LastName, string Email);
public sealed record ProductDto(int Id, string Name, string Description, decimal Price, string Currency,
    [property: JsonConverter(typeof(JsonStringEnumConverter<PaymentType>))] PaymentType PaymentType);
public sealed record CardDto(int Id, string MaskedCardNo);

public interface ILookupReader
{
    Task<CustomerDto[]> CustomersAsync(CancellationToken token);
    Task<ProductDto[]> ProductsAsync(CancellationToken token);
    Task<CardDto[]> CardsAsync(int customerId, CancellationToken token);
}

public interface ILookupCache
{
    Task<T> GetAsync<T>(string key, TimeSpan lifetime, Func<Task<T>> load, CancellationToken token) where T : class;
    Task InvalidateAsync(string key);
}

public sealed class CheckoutLookups(ILookupReader reader, ILookupCache cache)
{
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromMinutes(10);
    public static string CardsKey(int id) => $"customers:{id}:cards";

    public Task<CustomerDto[]> CustomersAsync(CancellationToken token) =>
        cache.GetAsync("customers", CatalogLifetime, () => reader.CustomersAsync(token), token);

    public Task<ProductDto[]> ProductsAsync(CancellationToken token) =>
        cache.GetAsync("products", CatalogLifetime, () => reader.ProductsAsync(token), token);

    public async Task<CardDto[]?> CardsAsync(int id, CancellationToken token)
    {
        if (!(await CustomersAsync(token)).Any(customer => customer.Id == id))
            return null;

        return await cache.GetAsync(CardsKey(id), TimeSpan.FromMinutes(5),
            () => reader.CardsAsync(id, token), token);
    }
}
