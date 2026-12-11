using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// Reads DESK2APP_API_KEY (and optional DESK2APP_API_URL) from environment variables or user secrets.
builder.Services.AddHttpClient<Desk2AppClient>(http =>
{
    http.BaseAddress = new Uri(builder.Configuration["DESK2APP_API_URL"] ?? "https://desk2app.digeo.nl");
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", builder.Configuration["DESK2APP_API_KEY"]);
    http.Timeout = TimeSpan.FromSeconds(10);
});

var app = builder.Build();

// Replace with your own user (the ClaimsPrincipal from your auth). desk2app only needs a stable id.
static (string Id, string Name) CurrentUser(HttpContext context) => ("demo-user", "Demo user");

app.MapPost("/desk2app/pair", async (HttpContext context, Desk2AppClient desk2app) =>
{
    var user = CurrentUser(context);
    return Results.Ok(await desk2app.CreatePairingAsync(user.Id, user.Name)); // {"code", "url", "expiresAt"}
});

app.MapPost("/orders", async (Order order, Desk2AppClient desk2app) =>
{
    // save the order in your database first
    await desk2app.SendNotificationAsync(new
    {
        userId = order.OwnerId,
        title = $"New order #{order.Id}",
        body = $"€{order.Total} from {order.Customer}",
        deepLink = $"/orders/{order.Id}",
        dedupeKey = $"order-{order.Id}",
    });
    return Results.Ok(new { ok = true });
});

app.MapPost("/quotes/{quote}/send", async (string quote, HttpContext context, Desk2AppClient desk2app) =>
{
    var approval = await desk2app.RequestApprovalAsync(new
    {
        userId = CurrentUser(context).Id,
        title = $"Send quote {quote}?",
        body = "€1,250 excl. VAT to Acme BV",
        deepLink = $"/quotes/{quote}",
    });
    return Results.Ok(new { approvalId = approval.GetProperty("id").GetString() }); // save it with the quote
});

app.MapPost("/desk2app/webhook", async (HttpRequest request, Desk2AppClient desk2app, ILogger<Program> log) =>
{
    using var reader = new StreamReader(request.Body);
    var raw = await reader.ReadToEndAsync(); // the raw body, before any JSON binding
    JsonElement evt;
    try
    {
        evt = desk2app.VerifyWebhook(raw, request.Headers["desk2app-signature"]);
    }
    catch (CryptographicException)
    {
        return Results.BadRequest("Invalid signature");
    }
    if (evt.GetProperty("type").GetString() == "approval.decided"
        && evt.GetProperty("data").GetProperty("decision").GetString() == "approve")
    {
        log.LogInformation("approved {ApprovalId}", evt.GetProperty("data").GetProperty("approvalId").GetString()); // send the quote
    }
    return Results.Ok(new { ok = true });
});

app.Run();

record Order(int Id, string OwnerId, string Total, string Customer);
