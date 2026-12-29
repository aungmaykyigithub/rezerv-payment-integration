using RezervPayment.Domain;
using RezervPayment.Infrastructure.TwoC2P;
using RezervPayment.API;
using Microsoft.EntityFrameworkCore;
using RezervPayment.Application;
using RezervPayment.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var password = config["MYSQL_PASSWORD"];
if (builder.Environment.IsDevelopment() && password is null && config.GetConnectionString("MySql") is null)
{
    // Read only the local Compose app password. Never import the root password.
    var file = Path.Combine(builder.Environment.ContentRootPath, "../../../.env");
    const string prefix = "MYSQL_PASSWORD=";
    if (File.Exists(file))
        password = File.ReadLines(file).FirstOrDefault(line =>
            line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}

// register servies

builder.Services.AddInfrastructure(config.GetConnectionString("MySql"), password,
    config.GetConnectionString("Redis") ?? "127.0.0.1:6379");
builder.Services.AddScoped<CheckReadiness>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options => options.OperationFilter<LookupExamples>());
builder.Services.AddProblemDetails();

var sandbox = config.GetSection("TwoC2P").Get<TwoC2POptions>() ?? new();
builder.Services.AddSingleton(sandbox);
builder.Services.AddHttpClient<IPaymentProvider, TwoC2PClient>(client =>  //Register လုပ်တဲ့ case  Dependency Injection (DI) လို့ခေါ်
{
    client.Timeout = TimeSpan.FromSeconds(25);
    client.MaxResponseContentBufferSize = 131072;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// end register servies



//  Start LI Sandbox Connectivity & Inquiry Probe (2c2p)
var app = builder.Build();
if (app.Environment.IsDevelopment() && args.Contains("--sandbox-check"))
{
    var provider = app.Services.GetRequiredService<IPaymentProvider>();
    foreach (var type in Enum.GetValues<PaymentType>())
    {
        var invoice = "TEST" + Guid.NewGuid().ToString("N")[..16];
        var order = new PaymentOrder(invoice, 1.00m, "Sandbox connectivity check", type);
        var result = await provider.StartAsync(order, null, CancellationToken.None);
        Console.WriteLine($"{type}: {result.Code}, hosted page: {result.RedirectUrl?.Host}, status: {result.Status}");
        if (result.RedirectUrl is null) Environment.ExitCode = 1;
        if (type == PaymentType.OneTime && result.RedirectUrl is not null && args.Contains("--probe-inquiry"))
        {
            // No payment was submitted. An incomplete reply must never authorize a payment.
            try
            {
                var inquiry = await provider.InquireAsync(order, CancellationToken.None);
                Console.WriteLine($"Unpaid invoice inquiry: {inquiry.Code}");
                if (inquiry.Status == TransactionStatus.Succeeded) Environment.ExitCode = 1;
            }
            catch (PaymentNotFoundException)
            {
                Console.WriteLine("Unpaid invoice inquiry: 2002 (not found, as expected)");
            }
            catch (PaymentProtocolException ex)
            {
                Console.WriteLine($"Unpaid invoice inquiry rejected: {ex.Message}");
                Environment.ExitCode = 1;
            }
        }
    }
    return;
}
//end


// 5. Dev Auto-Migration & Middleware / Endpoints
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
    await db.Database.MigrateAsync();
}
app.UseExceptionHandler();
app.MapLookupEndpoints();
app.MapCheckout();
app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/health", async (CheckReadiness check, CancellationToken token) =>
    await check.ExecuteAsync(token)
        ? Results.Ok(new { status = "Healthy" })
        : Results.StatusCode(503))
    .WithSummary("Check MySQL and Redis connectivity")
    .Produces<object>().Produces(503);
app.Run();






