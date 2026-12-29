using RentalBooking.Infrastructure;
using RentalBooking.Worker;

var builder = Host.CreateApplicationBuilder(args);
var webhookUrl = builder.Configuration["Integrations:WebhookUrl"];
var secret = builder.Configuration["Integrations:Secret"];
if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out var webhookUri) ||
    webhookUri.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(secret))
{
    throw new InvalidOperationException("A configured HTTP(S) webhook URL and integration secret are required.");
}

var timeoutSeconds = builder.Configuration.GetValue("Integrations:HttpTimeoutSeconds", 10);
var timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 120));
var leaseSeconds = Math.Clamp(builder.Configuration.GetValue("Integrations:LeaseSeconds", 30), 5, 600);
var leaseDuration = TimeSpan.FromSeconds(Math.Max(leaseSeconds, (int)timeout.TotalSeconds + 10));
var options = new DispatcherOptions(
    webhookUri,
    secret,
    builder.Configuration.GetValue("Integrations:BatchSize", 10),
    builder.Configuration.GetValue("Integrations:MaxAttempts", 5),
    timeout,
    leaseDuration,
    TimeSpan.FromSeconds(Math.Clamp(builder.Configuration.GetValue("Integrations:PollSeconds", 2), 1, 60)));

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
builder.Services.AddRentalBookingInfrastructure(builder.Configuration);
builder.Services.AddHostedService<OutboxDispatcher>();

await builder.Build().RunAsync();