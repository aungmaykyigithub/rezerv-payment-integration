using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using RezervPayment.Application;
using RezervPayment.Domain;

namespace RezervPayment.Infrastructure;

internal sealed class CheckoutStore(PaymentDbContext db, ILookupCache cache) : ICheckoutStore
{
    public Task<Transaction?> ByKeyAsync(string key, CancellationToken ct) =>
        db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.IdempotencyKey == key, ct);

    public Task<Transaction?> ByInvoiceAsync(string invoice, CancellationToken ct) =>
        db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.InvoiceNo == invoice, ct);

    public async Task<Product> ProductAsync(int id, CancellationToken ct) =>
        await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct)
        ?? throw new CheckoutError(404, "Product not found.");

    public async Task<string?> ValidateCustomerAsync(CheckoutRequest request, CancellationToken ct)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == request.CustomerId, ct))
            throw new CheckoutError(404, "Customer not found.");
        if (request.CustomerCardId is null) return null;
        return await db.CustomerCards.Where(c => c.Id == request.CustomerCardId && c.CustomerId == request.CustomerId)
            .Select(c => c.CustomerToken).SingleOrDefaultAsync(ct)
            ?? throw new CheckoutError(400, "Card is not available for this customer.");
    }

    public async Task<bool> TryReserveAsync(Transaction row, CancellationToken ct)
    {
        db.Transactions.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: 1062 })
        {
            return false;
        }
        finally { db.Entry(row).State = EntityState.Detached; }
    }

    public Task RecoverResponseAsync(Transaction row, CancellationToken ct) =>
        db.Transactions.Where(t => t.Id == row.Id && t.CheckoutStatus == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CheckoutStatus, row.Status.ToString()), ct);

    public async Task SaveResultAsync(Transaction row, PaymentResult result, bool initial, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var query = db.Transactions.Where(t => t.Id == row.Id);
        if (initial)
        {
            // Replay fields are independent of the live status: a notification may already have arrived.
            await query.Where(t => t.CheckoutStatus == null).ExecuteUpdateAsync(s => s
                .SetProperty(t => t.PaymentToken, result.PaymentToken)
                .SetProperty(t => t.RedirectUrl, result.RedirectUrl == null ? null : result.RedirectUrl.AbsoluteUri)
                .SetProperty(t => t.CheckoutStatus, result.Status.ToString()), ct);
        }
        var paid = result.Status == TransactionStatus.Succeeded;
        var now = paid ? DateTime.UtcNow : (DateTime?)null;
        var description = result.Description is { Length: > 100 } text ? text[..100] : result.Description;
        await query.Where(t => t.Status == TransactionStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, result.Status)
                .SetProperty(t => t.RespCode, result.Code)
                .SetProperty(t => t.RespDesc, description)
                .SetProperty(t => t.PaymentChannel, result.Channel)
                .SetProperty(t => t.MaskedCardNo, result.MaskedAccount)
                .SetProperty(t => t.ProviderRef, result.ProviderReference)
                .SetProperty(t => t.PaidAt, now), ct);

        var saveCard = paid && !row.CustomerCardId.HasValue && !string.IsNullOrWhiteSpace(result.CustomerToken)
            && !string.IsNullOrWhiteSpace(result.MaskedAccount)
            // Claim at most once, even if inquiry won without a token or a second
            // notification supplies a different token. Roll back with the insert.
            && await query.Where(t => t.Status == TransactionStatus.Succeeded && !t.CardClaimed
                && (t.ProviderRef == null || t.ProviderRef == result.ProviderReference)
                && (t.MaskedCardNo == null || t.MaskedCardNo == result.MaskedAccount))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CardClaimed, true), ct) == 1;
        if (saveCard)
        {
            // A later notification may include a token omitted from the earlier inquiry.
            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO customer_card (customer_id,customer_token,masked_card_no,created_at)
                VALUES ({row.CustomerId},{result.CustomerToken},{result.MaskedAccount},{DateTime.UtcNow})
                ON DUPLICATE KEY UPDATE id = id", ct);
        }
        await tx.CommitAsync(ct);
        if (saveCard) await cache.InvalidateAsync(CheckoutLookups.CardsKey(row.CustomerId));
    }

    public Task<TransactionDetails?> DetailsAsync(string invoice, CancellationToken ct) =>
        (from t in db.Transactions.AsNoTracking()
         join p in db.Products on t.ProductId equals p.Id
         where t.InvoiceNo == invoice
         select new TransactionDetails(t.InvoiceNo, t.CustomerId, t.ProductId, p.Name, t.Amount, t.Currency,
             t.Status.ToString(), t.PaymentChannel, t.MaskedCardNo, t.RespCode, t.RespDesc, t.PaidAt))
        .SingleOrDefaultAsync(ct);
}
