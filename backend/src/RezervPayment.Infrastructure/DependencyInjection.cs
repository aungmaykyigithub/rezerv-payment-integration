using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using RezervPayment.Application;
using StackExchange.Redis;

namespace RezervPayment.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services,
        string? mysql, string? password, string redis)
    {
        mysql ??= new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1", Database = "rezerv_payment", UserID = "rezerv",
            Password = password ?? throw new InvalidOperationException("Set MYSQL_PASSWORD or ConnectionStrings__MySql."),
            DateTimeKind = MySqlDateTimeKind.Utc, ConnectionTimeout = 5
        }.ConnectionString;
        services.AddDbContext<PaymentDbContext>(options =>
            options.UseMySql(mysql, new MySqlServerVersion(new Version(8, 0, 0))));
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var config = ConfigurationOptions.Parse(redis);
            config.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(config);
        });
        services.AddLogging();
        services.AddScoped<CheckoutService>();
        services.AddScoped<ICheckoutStore, CheckoutStore>();
        services.AddSingleton<ICheckoutLock, RedisCheckoutLock>();
        services.AddSingleton<ILookupCache, RedisLookupCache>();
        services.AddScoped<ILookupReader, LookupReader>();
        services.AddScoped<CheckoutLookups>();
        services.AddScoped<IReadinessProbe, MySqlProbe>();
        services.AddScoped<IReadinessProbe, RedisProbe>();
        return services;
    }
}

internal sealed class MySqlProbe(PaymentDbContext db) : IReadinessProbe
{
    public Task<bool> IsReadyAsync(CancellationToken token) => db.Database.CanConnectAsync(token);
}

internal sealed class RedisProbe(IConnectionMultiplexer redis) : IReadinessProbe
{
    public async Task<bool> IsReadyAsync(CancellationToken token)
    {
        try
        {
            await redis.GetDatabase().PingAsync().WaitAsync(token);
            return true;
        }
        catch (RedisException) { return false; }
        catch (TimeoutException) { return false; }
    }
}




