namespace RentalBooking.Core.Identity;

public interface IUserAccountStore
{
    Task<Guid> GetOrCreateUserIdAsync(string normalizedPhone, CancellationToken cancellationToken);
}

public sealed class UserAccountService(IUserAccountStore store)
{
    public Task<Guid> GetOrCreateAsync(string phone, CancellationToken cancellationToken = default) =>
        store.GetOrCreateUserIdAsync(PhoneNumber.Normalize(phone), cancellationToken);
}