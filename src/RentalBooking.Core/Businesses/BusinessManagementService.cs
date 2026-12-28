using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RentalBooking.Core.Businesses;

public sealed record BusinessSummary(Guid Id, string Name, string Slug, string TimeZoneId);

public sealed record RoomSummary(
    Guid Id,
    string Name,
    bool IsActive,
    IReadOnlyList<DailyWorkingHours> WorkingHours);

public interface IBusinessManagementStore
{
    Task<IReadOnlyList<BusinessSummary>> GetBusinessesForAdministratorAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<BusinessSummary> CreateBusinessAsync(
        Guid userId,
        string name,
        string slug,
        string timeZoneId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RoomSummary>> GetRoomsForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken);

    Task<RoomSummary> SaveRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid? roomId,
        string name,
        WeeklySchedule schedule,
        CancellationToken cancellationToken);

    Task DeactivateRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken);
}

public sealed partial class BusinessManagementService(IBusinessManagementStore store)
{
    private static readonly Regex SlugSeparators = SlugSeparatorRegex();

    public Task<IReadOnlyList<BusinessSummary>> GetBusinessesAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        store.GetBusinessesForAdministratorAsync(userId, cancellationToken);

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

    public Task<IReadOnlyList<RoomSummary>> GetRoomsAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken = default) =>
        store.GetRoomsForAdministratorAsync(userId, businessId, cancellationToken);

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

    public Task DeactivateRoomAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken = default) =>
        store.DeactivateRoomForAdministratorAsync(userId, businessId, roomId, cancellationToken);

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

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SlugSeparatorRegex();
}