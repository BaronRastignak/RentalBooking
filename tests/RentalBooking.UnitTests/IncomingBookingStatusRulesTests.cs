using RentalBooking.Core;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет разрешённые переходы статусов для входящей интеграции.</summary>
public sealed class IncomingBookingStatusRulesTests
{
    /// <summary>Разрешает смену между известными активными статусами.</summary>
    [Theory]
    [InlineData(BookingStatus.Pending, BookingStatus.Confirmed)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Pending)]
    public void ResolveAcceptsChangeBetweenActiveStatuses(BookingStatus currentStatus, BookingStatus requestedStatus)
    {
        Assert.Equal(requestedStatus, IncomingBookingStatusRules.Resolve(currentStatus, requestedStatus, false));
    }

    /// <summary>Разрешает отмену активной брони без отдельного целевого статуса.</summary>
    [Theory]
    [InlineData(BookingStatus.Pending)]
    [InlineData(BookingStatus.Confirmed)]
    public void ResolveCancelsActiveBooking(BookingStatus currentStatus)
    {
        Assert.Equal(BookingStatus.Cancelled, IncomingBookingStatusRules.Resolve(currentStatus, null, true));
    }

    /// <summary>Отклоняет повтор целевого статуса и любой переход из отменённого состояния.</summary>
    [Fact]
    public void ResolveRejectsUnchangedAndTerminalTransitions()
    {
        var unchanged = Assert.Throws<BookingConflictException>(() =>
            IncomingBookingStatusRules.Resolve(BookingStatus.Confirmed, BookingStatus.Confirmed, false));
        var restore = Assert.Throws<BookingConflictException>(() =>
            IncomingBookingStatusRules.Resolve(BookingStatus.Cancelled, BookingStatus.Confirmed, false));

        Assert.Equal("integration.statusUnchanged", unchanged.Code);
        Assert.Equal("integration.bookingCancelled", restore.Code);
    }

    /// <summary>Отклоняет числовое значение, не входящее в модель доменных статусов.</summary>
    [Fact]
    public void ResolveRejectsUnknownStatusValue()
    {
        var exception = Assert.Throws<DomainValidationException>(() =>
            IncomingBookingStatusRules.Resolve(BookingStatus.Pending, (BookingStatus)99, false));

        Assert.Equal("integration.statusInvalid", exception.Code);
    }
}