using System.Globalization;
using RentalBooking.Core;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;

namespace RentalBooking.UnitTests;

public class UnitTest1
{
    [Theory]
    [InlineData("8 (999) 111-22-33", "+79991112233")]
    [InlineData("9991112233", "+79991112233")]
    [InlineData("+1 (202) 555-0123", "+12025550123")]
    public void PhoneNumberIsNormalizedToE164(string input, string expected)
    {
        Assert.Equal(expected, PhoneNumber.Normalize(input));
    }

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

    [Fact]
    public async Task DemoCodeIsAcceptedOnlyWhenDemoModeIsEnabledAndIsSingleUse()
    {
        var sender = new CapturingPhoneCodeSender();
        var service = new PhoneVerificationService(
            new PhoneVerificationOptions(DemoModeEnabled: true),
            sender,
            new ManualTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture)));

        var challenge = await service.StartAsync("+79991112233");
        Assert.Equal("0000", sender.LastCode);

        var verification = service.Verify(challenge.Id, "0000");
        Assert.True(verification.IsVerified);
        Assert.Equal("+79991112233", verification.NormalizedPhone);
        Assert.False(service.Verify(challenge.Id, "0000").IsVerified);
    }

    [Fact]
    public async Task NonDemoCodeRequiresGeneratedValueAndLimitsAttempts()
    {
        var sender = new CapturingPhoneCodeSender();
        var service = new PhoneVerificationService(
            new PhoneVerificationOptions(DemoModeEnabled: false, MaximumAttempts: 2),
            sender,
            new ManualTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture)));

        var challenge = await service.StartAsync("+12025550123");
        Assert.NotNull(sender.LastCode);
        Assert.Equal(6, sender.LastCode!.Length);
        Assert.False(service.Verify(challenge.Id, "0000").IsVerified);
        Assert.True(service.Verify(challenge.Id, sender.LastCode).IsVerified);

        var lockedChallenge = await service.StartAsync("+12025550124");
        Assert.False(service.Verify(lockedChallenge.Id, "111111").IsVerified);
        Assert.False(service.Verify(lockedChallenge.Id, "222222").IsVerified);
        Assert.False(service.Verify(lockedChallenge.Id, sender.LastCode).IsVerified);
    }

    [Fact]
    public async Task VerificationExpiresAndCodeRequestsAreRateLimited()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture));
        var sender = new CapturingPhoneCodeSender();
        var service = new PhoneVerificationService(
            new PhoneVerificationOptions(DemoModeEnabled: true, LifetimeMinutes: 1),
            sender,
            clock);

        var challenge = await service.StartAsync("+79991112233");
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(service.Verify(challenge.Id, "0000").IsVerified);

        await service.StartAsync("+12025550123");
        await service.StartAsync("+12025550123");
        await service.StartAsync("+12025550123");
        await Assert.ThrowsAsync<DomainValidationException>(() => service.StartAsync("+12025550123"));
    }

    [Fact]
    public void WeeklyScheduleRequiresSevenValidDaysAndStrictIntervals()
    {
        DailyWorkingHours[] weekdays =
        [
            .. Enum.GetValues<DayOfWeek>()
                .Select(day => new DailyWorkingHours(day,
                    TimeOnly.Parse("09:00", CultureInfo.InvariantCulture),
                    TimeOnly.Parse("18:00", CultureInfo.InvariantCulture)))
        ];

        var schedule = WeeklySchedule.Create(weekdays);
        Assert.Equal(7, schedule.Days.Count);
        Assert.Equal(Enum.GetValues<DayOfWeek>(), schedule.Days.Select(day => day.Day));

        Assert.Throws<DomainValidationException>(() => WeeklySchedule.Create(weekdays[..^1]));
        Assert.Throws<DomainValidationException>(() => WeeklySchedule.Create(
            weekdays.Select(day => day with { OpensAt = TimeOnly.Parse("18:00", CultureInfo.InvariantCulture) })));
        Assert.Throws<DomainValidationException>(() => WeeklySchedule.Create(
            weekdays.Select(day => day with { ClosesAt = null })));
    }

    private sealed class CapturingPhoneCodeSender : IPhoneCodeSender
    {
        public string? LastCode { get; private set; }

        public Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken)
        {
            LastCode = code;
            return Task.CompletedTask;
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan amount) => _now += amount;
    }
}
