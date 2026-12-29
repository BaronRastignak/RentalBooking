using RentalBooking.Core;
using RentalBooking.Core.Identity;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет каноническое форматирование номеров телефонов и отклонение неверных значений.</summary>
public sealed class PhoneNumberTests
{
    /// <summary>Нормализует распространённые локальные и международные форматы номеров к E.164.</summary>
    /// <param name="input">Номер телефона в поддерживаемом отображаемом формате.</param>
    /// <param name="expected">Ожидаемое каноническое значение в формате E.164.</param>
    [Theory]
    [InlineData("8 (999) 111-22-33", "+79991112233")]
    [InlineData("9991112233", "+79991112233")]
    [InlineData("+1 (202) 555-0123", "+12025550123")]
    public void PhoneNumberIsNormalizedToE164(string input, string expected)
    {
        Assert.Equal(expected, PhoneNumber.Normalize(input));
    }

    /// <summary>Отклоняет пустые номера, неверный формат и значения вне допустимых границ.</summary>
    /// <param name="input">Недопустимый номер телефона.</param>
    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("++79991112233")]
    [InlineData("+0 799 111 22 33")]
    [InlineData("abc79991112233")]
    public void InvalidPhoneNumbersAreRejected(string input)
    {
        Assert.Throws<DomainValidationException>(() => PhoneNumber.Normalize(input));
    }
}