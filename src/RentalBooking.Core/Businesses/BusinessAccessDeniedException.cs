namespace RentalBooking.Core.Businesses;

/// <summary>Указывает, что пользователь не может получить доступ к запрошенной компании или одному из её залов.</summary>
public sealed class BusinessAccessDeniedException : Exception
{
}