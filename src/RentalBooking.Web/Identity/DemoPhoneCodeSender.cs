using RentalBooking.Core.Identity;

namespace RentalBooking.Web.Identity;

public sealed class DemoPhoneCodeSender : IPhoneCodeSender
{
    public Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}