using System.Text.Json;
using RezervPayment.Domain;

namespace RezervPayment.Application;

public sealed record CheckoutRequest(int CustomerId, int ProductId, int? CustomerCardId = null);
public sealed record CheckoutResponse(string InvoiceNo, string Status, string? RedirectUrl);
public sealed record TransactionDetails(string InvoiceNo, int CustomerId, int ProductId, string ProductName,
    decimal Amount, string Currency, string Status, string? PaymentChannel, string? MaskedCardNo,
    string? RespCode, string? RespDesc, DateTime? PaidAt);
public sealed class CheckoutError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
public interface ICheckoutLock
{
    Task<IAsyncDisposable?> AcquireAsync(string key, CancellationToken ct);
}

public interface ICheckoutStore
{
    Task<Transaction?> ByKeyAsync(string key, CancellationToken ct);
    Task<Transaction?> ByInvoiceAsync(string invoice, CancellationToken ct);
    Task<Product> ProductAsync(int id, CancellationToken ct);
    Task<string?> ValidateCustomerAsync(CheckoutRequest request, CancellationToken ct);
    Task RecoverResponseAsync(Transaction row, CancellationToken ct);
    Task<bool> TryReserveAsync(Transaction row, CancellationToken ct);
    Task SaveResultAsync(Transaction row, PaymentResult result, bool initial, CancellationToken ct);
    Task<TransactionDetails?> DetailsAsync(string invoice, CancellationToken ct);
}

public sealed class CheckoutService(ICheckoutStore store, ICheckoutLock locks, IPaymentProvider provider)
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(105);

    public async Task<CheckoutResponse> StartAsync(CheckoutRequest request, string? header, CancellationToken ct)
    {
        if (!Guid.TryParseExact(header, "D", out var id) || id == Guid.Empty)
            throw new CheckoutError(400, "A nonempty UUID is required in Idempotency-Key.");
        if (request.CustomerId <= 0 || request.ProductId <= 0 || request.CustomerCardId is <= 0)
            throw new CheckoutError(400, "IDs must be positive integers.");

        var key = id.ToString("D");
        if (await store.ByKeyAsync(key, ct) is { } existing)
        {
            ValidateReplay(existing, request);
            if (existing.CheckoutStatus != null) return Replay(existing, request);
            if (existing.CreatedAt + LeaseDuration > DateTime.UtcNow) throw Busy();
        }
        await using var lease = await locks.AcquireAsync(key, ct);
        if (lease is null) throw Busy();
        if (await store.ByKeyAsync(key, ct) is { } winner)
        {
            ValidateReplay(winner, request);
            if (winner.CheckoutStatus != null) return Replay(winner, request);
            if (winner.CreatedAt + LeaseDuration > DateTime.UtcNow) throw Busy();

            // A process may have died after sending the payment. Only inquire.
            // Never create another payment token or resubmit Do Payment here.
            if (winner.Status == TransactionStatus.Pending)
            {
                try { await ConfirmAsync(winner.InvoiceNo, ct); }
                catch (CheckoutError ex) when (ex.Status == 502 && !ct.IsCancellationRequested)
                {
                    // Return the invoice so the result page can continue polling.
                }
            }
            var current = await store.ByKeyAsync(key, ct) ?? throw Busy();
            await store.RecoverResponseAsync(current, ct);
            return Replay(await store.ByKeyAsync(key, ct) ?? throw Busy(), request);
        }

        var token = await store.ValidateCustomerAsync(request, ct);
        var product = await store.ProductAsync(request.ProductId, ct);
        if (product.Currency != "SGD" || product.Price <= 0)
            throw new CheckoutError(400, "Invalid product currency or price.");

        var row = new Transaction
        {
            InvoiceNo = "INV" + Guid.NewGuid().ToString("N")[..24],//invoice geneate case
            IdempotencyKey = key, CustomerId = request.CustomerId, ProductId = request.ProductId,
            CustomerCardId = request.CustomerCardId, Amount = product.Price, Currency = product.Currency,
            Status = TransactionStatus.Pending
        };
        if (!await store.TryReserveAsync(row, ct))
            return Replay(await store.ByKeyAsync(key, ct) ?? throw Busy(), request);

        // A client disconnect after the insert must not cancel recording the provider response.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(95));
        PaymentResult result;
        try
        {
            result = await provider.StartAsync(Order(row, product), token, timeout.Token); //Payment Service ခေါ်  provider က TwoC2PClient
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
            or PaymentProtocolException or JsonException)
        {
            // An uncertain outcome is not a decline. Preserve the invoice for safe inquiry.
            result = new PaymentResult("UNKNOWN", "Awaiting payment confirmation");
        }
        await store.SaveResultAsync(row, result, true, CancellationToken.None);
        return new(row.InvoiceNo, result.Status.ToString(), result.RedirectUrl?.AbsoluteUri);
    }

    private static CheckoutError Busy() => new(409, "Checkout in progress. Retry with the same key.");

    private static void ValidateReplay(Transaction row, CheckoutRequest request)
    {
        if (row.CustomerId != request.CustomerId || row.ProductId != request.ProductId ||
            row.CustomerCardId != request.CustomerCardId)
            throw new CheckoutError(409, "This key belongs to a different checkout.");
    }

    private static CheckoutResponse Replay(Transaction row, CheckoutRequest request)
    {
        ValidateReplay(row, request);
        return new(row.InvoiceNo, row.CheckoutStatus ?? throw Busy(), row.RedirectUrl);
    }

    private static PaymentOrder Order(Transaction row, Product product) =>
        new(row.InvoiceNo, row.Amount, product.Name, product.PaymentType);

    public async Task NotifyAsync(string payload, CancellationToken ct)
    {
        var invoice = await provider.VerifiedInvoiceAsync(payload);
        var row = await store.ByInvoiceAsync(invoice, ct) ?? throw Missing();
        var order = Order(row, await store.ProductAsync(row.ProductId, ct));
        var result = await provider.VerifyNotificationAsync(payload, order);
        await store.SaveResultAsync(row, result, false, ct);
    }

    public async Task<TransactionDetails> DetailsAsync(string invoice, CancellationToken ct) =>
        await store.DetailsAsync(invoice, ct) ?? throw Missing();

    public async Task<TransactionDetails> ConfirmAsync(string invoice, CancellationToken ct)
    {
        var row = await store.ByInvoiceAsync(invoice, ct) ?? throw Missing();
        // Use inquiry even if a saved-card notification won the race with the 3DS return.
        if (row.Status == TransactionStatus.Pending || row.CustomerCardId.HasValue)
        {
            var order = Order(row, await store.ProductAsync(row.ProductId, ct));
            try
            {
                var result = await provider.InquireAsync(order, ct);
                await store.SaveResultAsync(row, result, false, ct);
            }
            catch (PaymentNotFoundException) { /* No verified payment yet. */ }
            catch (Exception ex) when (ex is HttpRequestException or PaymentProtocolException or JsonException or TaskCanceledException)
            {
                throw new CheckoutError(502, "Unable to confirm payment. Retry inquiry, not checkout.");
            }
        }
        return await DetailsAsync(invoice, ct);
    }

    private static CheckoutError Missing() => new(404, "Invoice not found.");
}
