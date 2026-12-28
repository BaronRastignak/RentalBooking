namespace RentalBooking.Core.Identity;

/// <summary>Определяет операции хранения учётных записей, ключом которых служит нормализованный номер телефона.</summary>
public interface IUserAccountStore
{
    /// <summary>Возвращает идентификатор учётной записи по номеру телефона, при необходимости создавая её.</summary>
    /// <param name="normalizedPhone">Канонический номер телефона в формате E.164.</param>
    /// <param name="cancellationToken">Токен отмены операции с базой данных.</param>
    /// <returns>Идентификатор существующего или созданного пользователя.</returns>
    Task<Guid> GetOrCreateUserIdAsync(string normalizedPhone, CancellationToken cancellationToken);
}

/// <summary>Предоставляет имплементацию сервиса поиска учётной записи по нормализованному номеру телефона.</summary>
/// <param name="store">Абстракция хранилища учётных записей.</param>
public sealed class UserAccountService(IUserAccountStore store)
{
    /// <summary>Возвращает или создаёт учётную запись, связанную с номером телефона.</summary>
    /// <param name="phone">Номер телефона в поддерживаемом отображаемом формате.</param>
    /// <param name="cancellationToken">Токен отмены операции с хранилищем.</param>
    /// <returns>Идентификатор существующего или созданного пользователя.</returns>
    public Task<Guid> GetOrCreateAsync(string phone, CancellationToken cancellationToken = default) =>
        store.GetOrCreateUserIdAsync(PhoneNumber.Normalize(phone), cancellationToken);
}