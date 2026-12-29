using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using RentalBooking.Core.Integrations;
using RentalBooking.ExternalDemo;
using RentalBooking.Infrastructure;
using RentalBooking.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var supportedCultures = new[] { new CultureInfo("ru-RU"), new CultureInfo("en-US") };
    options.DefaultRequestCulture = new RequestCulture("ru-RU");
    options.SupportedCultures = supportedCultures;
    options.SupportedUICultures = supportedCultures;
    options.RequestCultureProviders =
    [
        new QueryStringRequestCultureProvider(),
        new CookieRequestCultureProvider()
    ];
});
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = ".RentalBooking.ExternalDemo.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddSingleton<FailureSwitch>();
builder.Services.AddRentalBookingInfrastructure(builder.Configuration);

var app = builder.Build();
app.UseRequestLocalization();
app.UseAntiforgery();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet("/health/ready", async (IDbContextFactory<AppDbContext> contextFactory, CancellationToken ct) =>
{
    await using var context = await contextFactory.CreateDbContextAsync(ct);
    var pendingMigrations = await context.Database.GetPendingMigrationsAsync(ct);
    return await context.Database.CanConnectAsync(ct) && !pendingMigrations.Any()
        ? Results.Ok(new { status = "ready" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.MapPost("/webhooks/bookings", async (
    HttpRequest request,
    IConfiguration configuration,
    IDbContextFactory<AppDbContext> contextFactory,
    FailureSwitch failureSwitch,
    CancellationToken cancellationToken) =>
{
    var webhookSecret = configuration["Integrations:Secret"];
    var suppliedSecret = request.Headers["X-Integration-Secret"].ToString();
    if (string.IsNullOrWhiteSpace(webhookSecret))
    {
        return Results.Unauthorized();
    }

    var expectedBytes = Encoding.UTF8.GetBytes(webhookSecret);
    var suppliedBytes = Encoding.UTF8.GetBytes(suppliedSecret);
    if (expectedBytes.Length != suppliedBytes.Length || !CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes))
    {
        return Results.Unauthorized();
    }

    if (failureSwitch.TryConsumeFailure())
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    IntegrationEventEnvelope? envelope;
    try
    {
        envelope = await request.ReadFromJsonAsync<IntegrationEventEnvelope>(cancellationToken);
    }
    catch (JsonException)
    {
        return Results.BadRequest();
    }

    if (envelope is null || envelope.SchemaVersion != 1 || envelope.EventId == Guid.Empty ||
        envelope.BookingId == Guid.Empty || envelope.BookingVersion < 1 ||
        envelope.EventType is not ("booking.created" or "booking.updated" or "booking.cancelled"))
    {
        return Results.BadRequest();
    }

    var normalizedJson = JsonSerializer.Serialize(envelope, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    var contentHash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedJson));
    var receivedAt = DateTimeOffset.UtcNow;
    await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
    var inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO "external_demo_events" ("EventId", "EventJson", "ContentHash", "ReceivedAtUtc")
        VALUES ({envelope.EventId}, CAST({normalizedJson} AS jsonb), {contentHash}, {receivedAt})
        ON CONFLICT ("EventId") DO NOTHING
        """, cancellationToken);
    if (inserted == 1)
    {
        return Results.Ok(new { accepted = true, duplicate = false });
    }

    var existingHash = await context.ExternalDemoEvents.AsNoTracking()
        .Where(item => item.EventId == envelope.EventId)
        .Select(item => item.ContentHash)
        .SingleAsync(cancellationToken);
    return CryptographicOperations.FixedTimeEquals(existingHash, contentHash)
        ? Results.Ok(new { accepted = true, duplicate = true })
        : Results.Conflict(new { accepted = false, error = "event_id_content_conflict" });
}).AllowAnonymous();

app.MapGet("/", async (
    HttpContext httpContext,
    IAntiforgery antiforgery,
    IDbContextFactory<AppDbContext> contextFactory,
    FailureSwitch failureSwitch,
    IStringLocalizer<DemoResource> text,
    CancellationToken cancellationToken) =>
{
    await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
    List<ExternalDemoEventEntity> events = await context.ExternalDemoEvents.AsNoTracking()
        .OrderByDescending(item => item.ReceivedAtUtc)
        .Take(100)
        .ToListAsync(cancellationToken);
    var requestToken = antiforgery.GetAndStoreTokens(httpContext).RequestToken ?? string.Empty;
    var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
    var html = new StringBuilder("<!doctype html><html lang=\"").Append(HtmlEncoder.Default.Encode(language))
        .Append("\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>");
    html.Append(HtmlEncoder.Default.Encode(text["title"])).Append("</title><body style=\"font-family:system-ui;max-width:1000px;margin:2rem auto;padding:0 1rem\">");
    html.Append("<p><a href=\"/?culture=ru-RU\">Русский</a> · <a href=\"/?culture=en-US\">English</a></p><h1>")
        .Append(HtmlEncoder.Default.Encode(text["title"]))
        .Append("</h1><p>").Append(HtmlEncoder.Default.Encode(text["description"]))
        .Append("</p><form method=\"post\" action=\"/demo/failures\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"")
        .Append(HtmlEncoder.Default.Encode(requestToken))
        .Append("\"><label>").Append(HtmlEncoder.Default.Encode(text["failCount"]))
        .Append(" <input name=\"count\" type=\"number\" min=\"0\" max=\"100\" value=\"2\"></label> <button type=\"submit\">")
        .Append(HtmlEncoder.Default.Encode(text["setFailures"]))
        .Append("</button></form><p>").Append(HtmlEncoder.Default.Encode(text["remaining"]))
        .Append(": ").Append(failureSwitch.RemainingFailures)
        .Append("</p><h2>").Append(HtmlEncoder.Default.Encode(text["journal"]))
        .Append("</h2><table border=\"1\" cellpadding=\"6\" cellspacing=\"0\"><thead><tr><th>")
        .Append(HtmlEncoder.Default.Encode(text["eventId"]))
        .Append("</th><th>").Append(HtmlEncoder.Default.Encode(text["eventType"]))
        .Append("</th><th>").Append(HtmlEncoder.Default.Encode(text["booking"]))
        .Append("</th><th>").Append(HtmlEncoder.Default.Encode(text["version"]))
        .Append("</th><th>").Append(HtmlEncoder.Default.Encode(text["receivedUtc"]))
        .Append("</th></tr></thead><tbody>");
    foreach (var item in events)
    {
        var envelope = JsonSerializer.Deserialize<IntegrationEventEnvelope>(item.EventJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (envelope is null)
        {
            continue;
        }

        html.Append("<tr><td>").Append(HtmlEncoder.Default.Encode(item.EventId.ToString("D")))
            .Append("</td><td>").Append(HtmlEncoder.Default.Encode(envelope.EventType))
            .Append("</td><td>").Append(HtmlEncoder.Default.Encode(envelope.BookingId.ToString("D")))
            .Append("</td><td>").Append(envelope.BookingVersion)
            .Append("</td><td>").Append(HtmlEncoder.Default.Encode(item.ReceivedAtUtc.ToString("u", CultureInfo.InvariantCulture)))
            .Append("</td></tr>");
    }

    html.Append("</tbody></table></body></html>");
    return Results.Content(html.ToString(), "text/html; charset=utf-8");
}).AllowAnonymous();

app.MapPost("/demo/failures", async (
    HttpContext httpContext,
    IAntiforgery antiforgery,
    FailureSwitch failureSwitch,
    CancellationToken cancellationToken) =>
{
    await antiforgery.ValidateRequestAsync(httpContext);
    var form = await httpContext.Request.ReadFormAsync(cancellationToken);
    int.TryParse(form["count"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count);
    failureSwitch.SetFailures(count);
    return Results.Redirect("/");
}).AllowAnonymous();

await app.RunAsync();
