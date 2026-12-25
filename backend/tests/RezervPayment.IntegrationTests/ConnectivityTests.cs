using Microsoft.EntityFrameworkCore;
using RezervPayment.Domain;
using Microsoft.Extensions.DependencyInjection;
using RezervPayment.Application;
using RezervPayment.Infrastructure;
using Xunit;

namespace RezervPayment.IntegrationTests;

public class ConnectivityTests
{
    [Fact]
    public async Task ComposeServicesAreReachable()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var probes = scope.ServiceProvider.GetServices<IReadinessProbe>().ToArray();
        Assert.Equal(2, probes.Length);
        Assert.True(await new CheckReadiness(probes).ExecuteAsync(default));
    }

    [Fact]
    public async Task LocalSchemaHasSeedCustomersAndBothProductTypes()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.True(await db.Customers.CountAsync() >= 3);
        foreach (var type in Enum.GetValues<PaymentType>())
            Assert.True(await db.Products.CountAsync(p => p.PaymentType == type && p.Currency == "SGD") >= 2);
        _ = await db.Transactions.AnyAsync();
        _ = await db.CustomerCards.AnyAsync();
    }

    internal static string LocalPassword()
    {
        var password = Environment.GetEnvironmentVariable("MYSQL_PASSWORD")
            ?? File.ReadLines(Path.Combine(AppContext.BaseDirectory, "../../../../../../.env"))
                .Single(line => line.StartsWith("MYSQL_PASSWORD=", StringComparison.Ordinal))
                .Split('=', 2)[1];
        return password;
    }

    internal static ServiceProvider CreateProvider()
    {
        var password = LocalPassword();
        return new ServiceCollection()
            .AddInfrastructure(null, password, "127.0.0.1:6379")
            .BuildServiceProvider();
    }
}


