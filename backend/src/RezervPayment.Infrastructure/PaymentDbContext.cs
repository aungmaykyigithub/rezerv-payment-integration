using RezervPayment.Application;
using Microsoft.EntityFrameworkCore;
using RezervPayment.Domain;

namespace RezervPayment.Infrastructure;

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options, ILookupCache cache) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<CustomerCard> CustomerCards => Set<CustomerCard>();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var keys = new HashSet<string>();
        foreach (var entry in ChangeTracker.Entries().Where(e =>
            e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            switch (entry.Entity)
            {
                case Customer:
                    keys.Add("customers");
                    break;
                case Product:
                    keys.Add("products");
                    break;
                case CustomerCard card:
                    keys.Add(CheckoutLookups.CardsKey(card.CustomerId));
                    if (entry.State == EntityState.Modified)
                        keys.Add(CheckoutLookups.CardsKey((int)entry.OriginalValues[nameof(CustomerCard.CustomerId)]!));
                    break;
            }
        }

        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (saved > 0)
            await Task.WhenAll(keys.Select(cache.InvalidateAsync));
        return saved;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCharSet("utf8mb4");

        modelBuilder.Entity<Customer>(entity =>
        {
            entity.ToTable("customer");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.FirstName).HasColumnName("first_name").HasMaxLength(100);
            entity.Property(x => x.LastName).HasColumnName("last_name").HasMaxLength(100);
            entity.Property(x => x.Email).HasColumnName("email").HasMaxLength(255);
            entity.HasData(
                new Customer { Id = 1, FirstName = "Aung", LastName = "Aung", Email = "aung@example.com" },
                new Customer { Id = 2, FirstName = "Su", LastName = "Su", Email = "su@example.com" },
                new Customer { Id = 3, FirstName = "Min", LastName = "Thu", Email = "min@example.com" });
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.ToTable("product");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(150);
            entity.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(x => x.Price).HasColumnName("price").HasPrecision(12, 2);
            entity.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
            entity.Property(x => x.PaymentType).HasColumnName("payment_type").HasConversion<string>().HasColumnType("enum('OneTime','Recurring')");
            entity.HasData(
                new Product { Id = 1, Name = "Gym Day Pass", Description = "One day of gym access",
                    Price = 10m, Currency = "SGD", PaymentType = PaymentType.OneTime },
                new Product { Id = 2, Name = "Yoga Class", Description = "Single instructor-led class",
                    Price = 25m, Currency = "SGD", PaymentType = PaymentType.OneTime },
                new Product { Id = 3, Name = "Monthly Membership", Description = "Monthly gym access",
                    Price = 50m, Currency = "SGD", PaymentType = PaymentType.Recurring },
                new Product { Id = 4, Name = "Premium Membership", Description = "Gym access and group classes",
                    Price = 100m, Currency = "SGD", PaymentType = PaymentType.Recurring });
        });

        modelBuilder.Entity<Transaction>(entity =>
        {
            entity.ToTable("transaction");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.CustomerId).HasColumnName("customer_id");
            entity.Property(x => x.ProductId).HasColumnName("product_id");
            entity.Property(x => x.InvoiceNo).HasColumnName("invoice_no").HasMaxLength(50).UseCollation("utf8mb4_bin");
            entity.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(100).UseCollation("utf8mb4_bin");
            entity.Property(x => x.CustomerCardId).HasColumnName("customer_card_id");
            entity.Property(x => x.PaymentToken).HasColumnName("payment_token").HasColumnType("text");
            entity.Property(x => x.RedirectUrl).HasColumnName("redirect_url").HasColumnType("text");
            entity.Property(x => x.CardClaimed).HasColumnName("card_claimed").HasDefaultValue(false);
            entity.Property(x => x.CheckoutStatus).HasColumnName("checkout_status").HasMaxLength(16);
            entity.Property(x => x.Amount).HasColumnName("amount").HasPrecision(12, 2);
            entity.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
            entity.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasColumnType("enum('Pending','Succeeded','Failed')");
            entity.Property(x => x.PaymentChannel).HasColumnName("payment_channel").HasMaxLength(20);
            entity.Property(x => x.MaskedCardNo).HasColumnName("masked_card_no").HasMaxLength(30);
            entity.Property(x => x.ProviderRef).HasColumnName("provider_ref").HasMaxLength(50);
            entity.Property(x => x.RespCode).HasColumnName("resp_code").HasMaxLength(10);
            entity.Property(x => x.RespDesc).HasColumnName("resp_desc").HasMaxLength(100);
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("datetime(6)");
            entity.Property(x => x.PaidAt).HasColumnName("paid_at").HasColumnType("datetime(6)");
            entity.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => x.InvoiceNo).IsUnique();
            entity.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        modelBuilder.Entity<CustomerCard>(entity =>
        {
            entity.ToTable("customer_card");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.CustomerId).HasColumnName("customer_id");
            entity.Property(x => x.CustomerToken).HasColumnName("customer_token").HasMaxLength(100).UseCollation("utf8mb4_bin");
            entity.Property(x => x.MaskedCardNo).HasColumnName("masked_card_no").HasMaxLength(30);
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("datetime(6)");
            entity.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.CustomerId, x.CustomerToken }).IsUnique();
        });
    }
}


