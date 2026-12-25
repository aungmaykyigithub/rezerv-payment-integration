using RezervPayment.Application;

namespace RezervPayment.API;

internal static class LookupEndpoints
{
    public static void MapLookupEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api").WithTags("Checkout");
        group.MapGet("/customers", (CheckoutLookups service, CancellationToken ct) => service.CustomersAsync(ct))
            .WithName("ListCustomers").WithSummary("List checkout customers").Produces<CustomerDto[]>();
        group.MapGet("/products", (CheckoutLookups service, CancellationToken ct) => service.ProductsAsync(ct))
            .WithName("ListProducts").WithSummary("List products with SGD prices and payment types").Produces<ProductDto[]>();
        group.MapGet("/customers/{id}/cards", GetCards)
            .WithName("ListCustomerCards").WithSummary("List masked cards for a customer")
            .Produces<CardDto[]>().ProducesProblem(400).ProducesProblem(404);
    }

    private static async Task<IResult> GetCards(string id, CheckoutLookups service, CancellationToken ct)
    {
        if (!int.TryParse(id, out var customerId) || customerId < 1)
            return Results.Problem(statusCode: 400, title: "Customer ID must be a positive integer.");
        var cards = await service.CardsAsync(customerId, ct);
        return cards is null
            ? Results.Problem(statusCode: 404, title: "Customer not found.")
            : Results.Ok(cards);
    }
}
