using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RezervPayment.Application;

namespace RezervPayment.API;

public static class CheckoutEndpoints
{
    public sealed record Notification(string Payload);

    public static void MapCheckout(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("Payments");
        api.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (CheckoutError ex) { return Results.Problem(statusCode: ex.Status, title: ex.Message); }
        });
        api.MapPost("/checkout", async (CheckoutRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? key, CheckoutService service, CancellationToken ct) =>
            Results.Ok(await service.StartAsync(request, key, ct)))
            .WithSummary("Start one purchase. Reuse its UUID only for retries.")
            .Produces<CheckoutResponse>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);

        api.MapGet("/transactions/{invoiceNo}", async (string invoiceNo, CheckoutService service, CancellationToken ct) =>
            Results.Ok(await service.DetailsAsync(invoiceNo, ct)))
            .WithSummary("Read current payment status from MySQL")
            .Produces<TransactionDetails>().ProducesProblem(404);

        api.MapPost("/transactions/{invoiceNo}/inquiry", async (string invoiceNo, CheckoutService service, CancellationToken ct) =>
            Results.Ok(await service.ConfirmAsync(invoiceNo, ct)))
            .WithSummary("Confirm after 3DS or recover a missing notification")
            .Produces<TransactionDetails>().ProducesProblem(404).ProducesProblem(502);

        api.MapPost("/payments/2c2p/notification", Notify)
            .WithSummary("Receive a signed 2C2P backend notification")
            .Produces(200).ProducesProblem(400).ProducesProblem(404);
    }

    private static async Task<IResult> Notify(Notification body, CheckoutService service, CancellationToken ct)
    {
        try
        {
            await service.NotifyAsync(body.Payload, ct);
            return Results.Ok();
        }
        catch (Exception ex) when (ex is PaymentProtocolException or JsonException)
        {
            return Results.Problem(statusCode: 400, title: "Invalid payment notification.");
        }
    }
}
