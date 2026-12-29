using RentalBooking.Core.Identity;

namespace RentalBooking.Web.Identity;

/// <summary>Отклоняет отправку кода на телефон, если провайдер доставки не настроен.</summary>
public sealed class UnavailablePhoneCodeSender : IPhoneCodeSender
{
    /// <inheritdoc />
    public Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Phone delivery is not configured.");
}