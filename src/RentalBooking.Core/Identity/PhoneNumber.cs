using System.Text;

namespace RentalBooking.Core.Identity;

/// <summary>Содержит инструменты нормализации введённых пользователем номеров телефонов.</summary>
public static class PhoneNumber
{
    /// <summary>Нормализует допустимый номер телефона в строку формата E.164.</summary>
    /// <param name="value">Номер для нормализации; распространённые знаки пунктуации и пробелы по краям игнорируются.</param>
    /// <returns>Канонический международный номер с ведущим знаком плюса.</returns>
    /// <exception cref="DomainValidationException">Значение пустое, имеет неверный формат или выходит за допустимые пределы количества цифр.</exception>
    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainValidationException("phone.invalid");
        }

        var digits = new StringBuilder(value.Length);
        var hasPlus = false;
        foreach (var character in value.Trim())
        {
            switch (character)
            {
                case '+' when digits.Length == 0 && !hasPlus:
                    hasPlus = true;
                    continue;
                case >= '0' and <= '9':
                    digits.Append(character);
                    continue;
            }

            if (char.IsWhiteSpace(character) || character is '-' or '(' or ')' or '.')
            {
                continue;
            }

            throw new DomainValidationException("phone.invalid");
        }

        var normalizedDigits = digits.ToString();
        if (!hasPlus && normalizedDigits.Length == 11 && normalizedDigits[0] == '8')
        {
            normalizedDigits = $"7{normalizedDigits[1..]}";
        }
        else if (!hasPlus && normalizedDigits.Length == 10)
        {
            normalizedDigits = $"7{normalizedDigits}";
        }

        if (normalizedDigits.Length is < 10 or > 15 || normalizedDigits[0] == '0')
        {
            throw new DomainValidationException("phone.invalid");
        }

        return $"+{normalizedDigits}";
    }
}