namespace RentalBooking.Core;

/// <summary>Представляет нарушение доменного правила, определяемое кодом для локализации.</summary>
/// <param name="code">Стабильный код ошибки, описывающий нарушенное правило.</param>
public sealed class DomainValidationException(string code) : Exception(code)
{
    /// <summary>Возвращает стабильный код, по которому вызывающий код выбирает локализованное сообщение об ошибке.</summary>
    public string Code { get; } = code;
}