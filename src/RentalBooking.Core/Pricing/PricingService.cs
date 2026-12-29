namespace RentalBooking.Core.Pricing;

/// <summary>Представляет конфликт параллельного изменения тарифной сетки зала.</summary>
/// <param name="code">Стабильный код причины конфликта.</param>
public sealed class TariffConflictException(string code) : Exception(code)
{
    /// <summary>Возвращает стабильный код причины конфликта.</summary>
    public string Code { get; } = code;
}

/// <summary>Требует повторного подтверждения, если текущая стоимость отличается от показанного предложения.</summary>
/// <param name="quote">Актуальное предложение для повторного подтверждения.</param>
public sealed class PriceConfirmationRequiredException(PriceQuote quote) : Exception("pricing.confirmationRequired")
{
    /// <summary>Возвращает актуальное предложение для пользователя.</summary>
    public PriceQuote Quote { get; } = quote;
}

/// <summary>Определяет операции хранения тарифов и предварительного расчёта с проверкой наличия роли администратора.</summary>
public interface IPricingStore
{
    /// <summary>Возвращает тарифную сетку зала после проверки прав администратора.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании для проверки связи пользователя с компанией.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Тарифный план зала.</returns>
    Task<TariffPlan> GetTariffPlanForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken);

    /// <summary>Сохраняет тарифную сетку атомарно под блокировкой строки зала.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании для проверки связи пользователя с компанией.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="expectedVersion">Версия тарифов, которую редактировал администратор.</param>
    /// <param name="plan">Проверенная новая тарифная сетка без доверенной версии.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сохранённая тарифная сетка с новой версией.</returns>
    Task<TariffPlan> SaveTariffPlanForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        long expectedVersion,
        TariffPlan plan,
        CancellationToken cancellationToken);

    /// <summary>Рассчитывает актуальное предложение после проверки прав и блокировки зала.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании для проверки связи пользователя с компанией.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="startUtc">Начало интервала в UTC.</param>
    /// <param name="endUtc">Исключительный конец интервала в UTC.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Актуальное предложение с версией тарифов и детализацией.</returns>
    Task<PriceQuote> CalculateQuoteForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken);
}

/// <summary>Проверяет тарифную сетку и предоставляет API редактирования и расчёта цен.</summary>
/// <param name="store">Хранилище с серверной проверкой доступа к компании и залу.</param>
public sealed class PricingService(IPricingStore store)
{
    /// <summary>Возвращает тарифы указанного зала после проверки роли пользователя.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Тарифный план зала.</returns>
    public Task<TariffPlan> GetTariffPlanAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        return store.GetTariffPlanForAdministratorAsync(userId, businessId, roomId, cancellationToken);
    }

    /// <summary>Проверяет и сохраняет новую версию тарифной сетки.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="expectedVersion">Версия тарифов, которую редактировал администратор.</param>
    /// <param name="categories">Категории длительности.</param>
    /// <param name="rules">Часовые ставки по дням и локальным интервалам.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сохранённый тарифный план.</returns>
    public Task<TariffPlan> SaveTariffPlanAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        long expectedVersion,
        IReadOnlyList<TariffCategory> categories,
        IReadOnlyList<TariffRule> rules,
        CancellationToken cancellationToken = default)
    {
        if (expectedVersion < 0 || expectedVersion == long.MaxValue)
        {
            throw new PricingValidationException("pricing.versionInvalid");
        }

        TariffPlan plan = new(expectedVersion + 1, "RUB", categories, rules);
        PriceCalculator.ValidatePlan(plan);
        return store.SaveTariffPlanForAdministratorAsync(
            userId,
            businessId,
            roomId,
            expectedVersion,
            plan,
            cancellationToken);
    }

    /// <summary>Возвращает актуальную стоимость интервала после проверки прав администратора.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="startUtc">Начало интервала в UTC.</param>
    /// <param name="endUtc">Исключительный конец интервала в UTC.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Актуальное предложение с версией и детализацией.</returns>
    public Task<PriceQuote> GetQuoteAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken = default)
    {
        return store.CalculateQuoteForAdministratorAsync(
            userId,
            businessId,
            roomId,
            startUtc,
            endUtc,
            cancellationToken);
    }
}