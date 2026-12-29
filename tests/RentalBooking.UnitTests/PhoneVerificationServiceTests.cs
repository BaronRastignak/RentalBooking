using System.Globalization;
using RentalBooking.Core;
using RentalBooking.Core.Identity;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет работу подтверждения телефона, сроки действия, ограничения попыток и частоты выдачи кодов.</summary>
public sealed class PhoneVerificationServiceTests
{
    /// <summary>Принимает демонстрационный код только в деморежиме и однократно завершает успешный проверочный сеанс.</summary>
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

    /// <summary>Требует сгенерированный код вне деморежима и блокирует сеанс после достижения лимита попыток.</summary>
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

    /// <summary>Проверяет истечение срока сеанса и ограничивает число кодов, выданных за час.</summary>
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

    /// <summary>Сохраняет последний выданный код, не отправляя его во внешнюю систему.</summary>
    private sealed class CapturingPhoneCodeSender : IPhoneCodeSender
    {
        /// <summary>Возвращает последний код, переданный отправителю.</summary>
        public string? LastCode { get; private set; }

        /// <summary>Сохраняет сгенерированный код для проверок в тестах подтверждения.</summary>
        /// <param name="normalizedPhone">Канонический номер телефона получателя.</param>
        /// <param name="code">Код, сгенерированный сервисом.</param>
        /// <param name="cancellationToken">Токен отмены отправки.</param>
        /// <returns>Завершённая задача, поскольку тестовый отправитель не выполняет операций ввода-вывода.</returns>
        public Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken)
        {
            LastCode = code;
            return Task.CompletedTask;
        }
    }

    /// <summary>Предоставляет управляемые часы UTC для проверки истечения срока сеанса.</summary>
    /// <param name="now">Начальное текущее время.</param>
    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        /// <summary>Возвращает текущее значение тестовых часов.</summary>
        /// <returns>Момент времени UTC, заданный в этом поставщике.</returns>
        public override DateTimeOffset GetUtcNow() => _now;

        /// <summary>Переводит тестовые часы вперёд на указанное время.</summary>
        /// <param name="amount">Интервал, добавляемый к текущему времени.</param>
        public void Advance(TimeSpan amount) => _now += amount;
    }
}