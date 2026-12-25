using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RezervPayment.API;

internal sealed class LookupExamples : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var path = context.ApiDescription.RelativePath;
        foreach (var (code, response) in operation.Responses)
        {
            var title = (path, code) switch
            {
                ("api/checkout", "400") => "A nonempty UUID is required in Idempotency-Key.",
                ("api/checkout", "404") => "Product not found.",
                ("api/checkout", "409") => "Checkout in progress. Retry with the same key.",
                ("api/customers/{id}/cards", "400") => "Customer ID must be a positive integer.",
                ("api/customers/{id}/cards", "404") => "Customer not found.",
                ("api/payments/2c2p/notification", "400") => "Invalid payment notification.",
                (_, "404") => "Invoice not found.",
                (_, "502") => "Unable to confirm payment. Retry inquiry, not checkout.",
                _ => null
            };
            if (title != null)
                foreach (var media in response.Content.Values)
                    media.Example = new OpenApiObject
                    {
                        ["status"] = new OpenApiInteger(int.Parse(code)),
                        ["title"] = new OpenApiString(title)
                    };
            if (code == "503") response.Description = "MySQL or Redis unavailable (empty response).";
            if (path == "api/payments/2c2p/notification" && code == "200")
                response.Description = "Notification acknowledged (empty response).";
        }
        if (path == "api/checkout")
        {
            var header = operation.Parameters.Single(p => p.In == ParameterLocation.Header);
            header.Required = true;
            header.Description = "New UUID per purchase. Reuse it for the same retry.";
            header.Example = new OpenApiString(Guid.NewGuid().ToString());
            foreach (var media in operation.RequestBody.Content.Values)
                media.Example = OpenApiAnyFactory.CreateFromJson("""{"customerId":1,"productId":1,"customerCardId":null}""");
        }
        if (path == "api/payments/2c2p/notification")
            foreach (var media in operation.RequestBody.Content.Values)
                media.Example = OpenApiAnyFactory.CreateFromJson("""{"payload":"<signed JWT>"}""");
        foreach (var parameter in operation.Parameters.Where(p => p.Name == "invoiceNo"))
            parameter.Example = new OpenApiString("INV001");
        var example = path switch
        {
            "api/checkout" => """{"invoiceNo":"INV001","status":"Pending","redirectUrl":"https://sandbox-pgw-ui.2c2p.com/payment/4.3/#/token/..."}""",
            "api/transactions/{invoiceNo}" or "api/transactions/{invoiceNo}/inquiry" =>
                """{"invoiceNo":"INV001","customerId":1,"productId":1,"productName":"Gym Day Pass","amount":10,"currency":"SGD","status":"Succeeded","paymentChannel":"VI","maskedCardNo":"411111XXXXXX1111","respCode":"0000","respDesc":"Successful","paidAt":"2026-10-07T12:00:00Z"}""",
            "api/customers" => """[{"id":1,"firstName":"Aung","lastName":"Aung","email":"aung@example.com"}]""",
            "api/products" => """[{"id":1,"name":"Gym Day Pass","description":"One day of gym access","price":10.00,"currency":"SGD","paymentType":"OneTime"}]""",
            "api/customers/{id}/cards" => """[{"id":1,"maskedCardNo":"411111XXXXXX1111"}]""",
            "health" => """{"status":"Healthy"}""",
            _ => null
        };
        if (example is null) return;
        if (operation.Parameters.FirstOrDefault(p => p.Name == "id") is { } id)
        {
            id.Example = new OpenApiInteger(1);
            id.Schema = new OpenApiSchema { Type = "integer", Format = "int32", Minimum = 1 };
        }
        foreach (var media in operation.Responses["200"].Content.Values)
            media.Example = OpenApiAnyFactory.CreateFromJson(example);
    }
}

