using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RentalBooking.Core.Businesses;

/// <summary>Содержит краткие сведения о компании, доступной одному из её администраторов.</summary>
/// <param name="Id">Идентификатор компании.</param>
/// <param name="Name">Отображаемое название.</param>
/// <param name="Slug">Уникальный идентификатор компании для URL.</param>
/// <param name="TimeZoneId">Идентификатор часового пояса для локального расписания.</param>
public sealed record BusinessSummary(Guid Id, string Name, string Slug, string TimeZoneId);

/// <summary>Содержит краткие сведения о зале и его недельном расписании.</summary>
/// <param name="Id">Идентификатор зала.</param>
/// <param name="Name">Отображаемое название зала.</param>
/// <param name="IsActive">Доступен ли зал для бронирования.</param>
/// <param name="WorkingHours">Список записей расписания зала.</param>
public sealed record RoomSummary(
    Guid Id,
    string Name,
    bool IsActive,
    IReadOnlyList<DailyWorkingHours> WorkingHours);

/// <summary>Определяет операции, используемые сценариями управления компаниями.</summary>
public interface IBusinessManagementStore
{
    /// <summary>Возвращает компании, в которых указанный пользователь состоит администратором.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Компании пользователя, отсортированные для отображения.</returns>
    Task<IReadOnlyList<BusinessSummary>> GetBusinessesForAdministratorAsync(
        Guid userId,
        CancellationToken cancellationToken);

    /// <summary>Создаёт компанию и назначает её создателя администратором.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="name">Проверенное отображаемое название.</param>
    /// <param name="slug">Уникальный идентификатор для URL.</param>
    /// <param name="timeZoneId">Идентификатор часового пояса компании.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Краткие сведения о созданной компании.</returns>
    Task<BusinessSummary> CreateBusinessAsync(
        Guid userId,
        string name,
        string slug,
        string timeZoneId,
        CancellationToken cancellationToken);

    /// <summary>Возвращает активные залы после проверки членства пользователя в компании в роли администратора.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, залы которой запрашиваются.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Активные залы и их расписания.</returns>
    Task<IReadOnlyList<RoomSummary>> GetRoomsForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken);

    /// <summary>Создаёт или изменяет зал и его недельное расписание в авторизованной компании.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, которой принадлежит зал.</param>
    /// <param name="roomId">Идентификатор существующего зала или <see langword="null"/> для создания нового.</param>
    /// <param name="name">Проверенное название зала.</param>
    /// <param name="schedule">Проверенное недельное расписание для сохранения.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Сохранённый зал и его расписание.</returns>
    Task<RoomSummary> SaveRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid? roomId,
        string name,
        WeeklySchedule schedule,
        CancellationToken cancellationToken);

    /// <summary>Деактивирует зал после проверки членства пользователя в компании в роли администратора.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, которому принадлежит зал.</param>
    /// <param name="roomId">Идентификатор зала для деактивации.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    Task DeactivateRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken);
}

/// <summary>Проверяет данные и координирует сценарии управления компаниями и залами.</summary>
/// <param name="store">Контекст доступа к хранилищу с изоляцией по компании.</param>
public sealed partial class BusinessManagementService(IBusinessManagementStore store)
{
    private static readonly Regex SlugSeparators = SlugSeparatorRegex();

    /// <summary>Возвращает компании, доступные указанному администратору.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Компании администратора.</returns>
    public Task<IReadOnlyList<BusinessSummary>> GetBusinessesAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        store.GetBusinessesForAdministratorAsync(userId, cancellationToken);

    /// <summary>Проверяет данные и создаёт компанию для указанного пользователя.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="name">Отображаемое название компании.</param>
    /// <param name="timeZoneId">Допустимый идентификатор часового пояса для локального расписания компании.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Краткие сведения о созданной компании.</returns>
    /// <exception cref="DomainValidationException">Название или идентификатор часового пояса недопустимы.</exception>
    public Task<BusinessSummary> CreateBusinessAsync(
        Guid userId,
        string name,
        string timeZoneId,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = name.Trim();
        if (normalizedName.Length is < 2 or > 100)
        {
            throw new DomainValidationException("business.nameInvalid");
        }

        if (string.IsNullOrWhiteSpace(timeZoneId) || !IsTimeZone(timeZoneId))
        {
            throw new DomainValidationException("business.timeZoneInvalid");
        }

        var slug = $"{CreateSlug(normalizedName)}-{Guid.NewGuid():N}";
        slug = slug[..Math.Min(slug.Length, 40)];
        return store.CreateBusinessAsync(userId, normalizedName, slug, timeZoneId, cancellationToken);
    }

    /// <summary>Возвращает активные залы после того, как слой хранения проверит членство пользователя.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, залы которой запрашиваются.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Активные залы и их расписания.</returns>
    public Task<IReadOnlyList<RoomSummary>> GetRoomsAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken = default) =>
        store.GetRoomsForAdministratorAsync(userId, businessId, cancellationToken);

    /// <summary>Проверяет данные и создаёт или изменяет зал с полным недельным расписанием.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, которой принадлежит зал.</param>
    /// <param name="roomId">Идентификатор существующего зала или <see langword="null"/> для создания нового.</param>
    /// <param name="name">Отображаемое название зала.</param>
    /// <param name="days">Предлагаемые записи расписания зала по дням.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Сохранённый зал и проверенное расписание.</returns>
    /// <exception cref="DomainValidationException">Название или расписание недопустимы.</exception>
    public Task<RoomSummary> SaveRoomAsync(
        Guid userId,
        Guid businessId,
        Guid? roomId,
        string name,
        IEnumerable<DailyWorkingHours> days,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = name.Trim();
        if (normalizedName.Length is < 1 or > 100)
        {
            throw new DomainValidationException("room.nameInvalid");
        }

        var schedule = WeeklySchedule.Create(days);
        return store.SaveRoomForAdministratorAsync(
            userId,
            businessId,
            roomId,
            normalizedName,
            schedule,
            cancellationToken);
    }

    /// <summary>Деактивирует зал после того, как слой хранения проверит членство пользователя в компании.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, которой принадлежит зал.</param>
    /// <param name="roomId">Идентификатор зала для деактивации.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    public Task DeactivateRoomAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken = default) =>
        store.DeactivateRoomForAdministratorAsync(userId, businessId, roomId, cancellationToken);

    /// <summary>Проверяет, соответствует ли идентификатор допустимому системному часовому поясу.</summary>
    /// <param name="timeZoneId">Проверяемый идентификатор системного часового пояса.</param>
    /// <returns><see langword="true"/>, если идентификатор допустим; иначе <see langword="false"/>.</returns>
    private static bool IsTimeZone(string timeZoneId)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }

    /// <summary>Транслитерирует название компании в ограниченный по длине URL-slug в нижнем регистре.</summary>
    /// <param name="value">Проверенное название компании.</param>
    /// <returns>Slug из латинских символов или фоллбэк-текст, если подходящих символов не осталось.</returns>
    private static string CreateSlug(string value)
    {
        var transliterated = new StringBuilder(value.Length);
        foreach (var character in value.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            transliterated.Append(character switch
            {
                'а' => "a", 'б' => "b", 'в' => "v", 'г' => "g", 'д' => "d", 'е' or 'ё' => "e",
                'ж' => "j", 'з' => "z", 'и' => "i", 'й' => "i", 'к' => "k", 'л' => "l", 'м' => "m",
                'н' => "n", 'о' => "o", 'п' => "p", 'р' => "r", 'с' => "s", 'т' => "t", 'у' => "u",
                'ф' => "f", 'х' => "h", 'ц' => "c", 'ч' => "ch", 'ш' => "sh", 'щ' => "sch",
                'ъ' or 'ь' => "", 'ы' => "y", 'э' => "e", 'ю' => "u", 'я' => "ya", _ => character.ToString()
            });
        }

        var slug = SlugSeparators.Replace(transliterated.ToString(), "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? "business" : slug[..Math.Min(slug.Length, 28)];
    }

    /// <summary>Создаёт сгенерированный шаблон для объединения разделителей slug, не входящих в ASCII.</summary>
    /// <returns>Скомпилированное регулярное выражение для поиска одного или нескольких символов, кроме строчных ASCII-букв и цифр.</returns>
    [GeneratedRegex("[^a-z0-9]+", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SlugSeparatorRegex();
}