using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using RentalBooking.Core.Identity;
using RentalBooking.Infrastructure;
using RentalBooking.Infrastructure.Persistence;
using RentalBooking.Web.Components;
using RentalBooking.Web.Endpoints;
using RentalBooking.Web.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var demoModeEnabled = builder.Configuration.GetValue("DemoMode:Enabled", false);
var secureCookies = builder.Configuration.GetValue("Authentication:SecureCookies", true);
var integrationSecrets = new Dictionary<string, string>(StringComparer.Ordinal);
var studioOneSecret = builder.Configuration["Integrations:DemoConnections:StudioOneSecret"];
var studioTwoSecret = builder.Configuration["Integrations:DemoConnections:StudioTwoSecret"];
if (!string.IsNullOrWhiteSpace(studioOneSecret))
{
    integrationSecrets.Add("demo-studio-one", studioOneSecret);
}

if (!string.IsNullOrWhiteSpace(studioTwoSecret))
{
    integrationSecrets.Add("demo-studio-two", studioTwoSecret);
}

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

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = ".RentalBooking.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.LoginPath = "/login";
    });
builder.Services.AddAuthorization();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRazorPages();
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = ".RentalBooking.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new PhoneVerificationOptions(demoModeEnabled));
builder.Services.AddSingleton<IPhoneCodeSender>(demoModeEnabled
    ? new DemoPhoneCodeSender()
    : new UnavailablePhoneCodeSender());
builder.Services.AddSingleton<PhoneVerificationService>();
builder.Services.AddRentalBookingInfrastructure(builder.Configuration);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (app.Configuration.GetValue("Web:RequireHttps", !app.Environment.IsDevelopment()))
{
    app.UseHttpsRedirection();
}

app.UseRequestLocalization();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

await using (var scope = app.Services.CreateAsyncScope())
{
    var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
    await using var context = await contextFactory.CreateDbContextAsync();
    await context.Database.MigrateAsync();
    await DemoDataSeeder.SeedAsync(contextFactory, demoModeEnabled, integrationSecrets);
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet("/health/ready", async (IDbContextFactory<AppDbContext> contextFactory, CancellationToken ct) =>
{
    try
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        return await context.Database.CanConnectAsync(ct)
            ? Results.Ok(new { status = "ready" })
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();

app.MapAuthEndpoints();
app.MapLocalizationEndpoints();
app.MapIntegrationEndpoints();
app.MapRazorPages();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
