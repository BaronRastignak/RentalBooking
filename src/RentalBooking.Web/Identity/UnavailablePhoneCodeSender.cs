using RentalBooking.Core.Identity;

namespace RentalBooking.Web.Identity;

public sealed class UnavailablePhoneCodeSender : IPhoneCodeSender
{
    public Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Phone delivery is not configured.");
}