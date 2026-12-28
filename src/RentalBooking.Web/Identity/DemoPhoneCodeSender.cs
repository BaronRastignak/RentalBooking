using RentalBooking.Core.Identity;

namespace RentalBooking.Web.Identity;

/// <summary>Реализует пустую отправку кода для явно включённого демонстрационного режима.</summary>
public sealed class DemoPhoneCodeSender : IPhoneCodeSender
{
    /// <inheritdoc />
    public Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}