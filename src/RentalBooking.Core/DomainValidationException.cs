namespace RentalBooking.Core;

public sealed class DomainValidationException(string code) : Exception(code)
{
    public string Code { get; } = code;
}