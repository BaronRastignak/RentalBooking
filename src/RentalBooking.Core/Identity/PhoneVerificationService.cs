using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RentalBooking.Core.Identity;

/// <summary>Задаёт поведение проверки телефона в деморежиме и ограничения проверочных сеансов.</summary>
/// <param name="DemoModeEnabled">Включён ли фиксированный демонстрационный код.</param>
/// <param name="LifetimeMinutes">Заданное время действия проверочного сеанса, ограничиваемое сервисом.</param>
/// <param name="MaximumAttempts">Заданное максимальное число попыток проверки для одного сеанса.</param>
public sealed record PhoneVerificationOptions(bool DemoModeEnabled, int LifetimeMinutes = 5, int MaximumAttempts = 5);

/// <summary>Содержит идентификатор проверочного сеанса телефона и время его истечения в UTC.</summary>
/// <param name="Id">Идентификатор запроса, необходимый для проверки сеанса.</param>
/// <param name="ExpiresAtUtc">Момент времени, после которого проверка больше не принимается.</param>
public sealed record PhoneChallenge(Guid Id, DateTimeOffset ExpiresAtUtc);

/// <summary>Содержит результат попытки проверки номера телефона.</summary>
/// <param name="IsVerified">Успешно ли указанный код подтвердил проверочный сеанс.</param>
/// <param name="NormalizedPhone">Канонический номер телефона при успехе; иначе <see langword="null"/>.</param>
public sealed record PhoneVerificationResult(bool IsVerified, string? NormalizedPhone);

/// <summary>Определяет отправку проверочного кода на нормализованный номер телефона.</summary>
public interface IPhoneCodeSender
{
    /// <summary>Отправляет проверочный код на указанный номер телефона.</summary>
    /// <param name="normalizedPhone">Канонический номер получателя в формате E.164.</param>
    /// <param name="code">Одноразовый проверочный код.</param>
    /// <param name="cancellationToken">Токен отмены отправки.</param>
    /// <returns>Задача, представляющая операцию отправки.</returns>
    Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken);
}

/// <summary>Создаёт и проверяет одноразовые сеансы подтверждения телефона с ограниченным сроком действия и частотой отправки кодов.</summary>
/// <param name="options">Настройки деморежима и ограничений проверочных сеансов.</param>
/// <param name="sender">Адаптер для отправки проверочных кодов.</param>
/// <param name="timeProvider">Источник времени для расчёта срока действия и ограничения частоты запросов.</param>
public sealed class PhoneVerificationService(
    PhoneVerificationOptions options,
    IPhoneCodeSender sender,
    TimeProvider timeProvider)
{
    /// <summary>Хранит активные проверочные сеансы по их идентификаторам.</summary>
    private readonly ConcurrentDictionary<Guid, VerificationSession> _sessions = new();
    
    /// <summary>Хранит интервалы выдачи кодов для каждого номера.</summary>
    private readonly ConcurrentDictionary<string, IssuanceWindow> _issuanceWindows = new(StringComparer.Ordinal);

    /// <summary>Создаёт проверочный сеанс для указанного номера телефона и отправляет код.</summary>
    /// <param name="phone">Номер телефона в поддерживаемом отображаемом формате.</param>
    /// <param name="cancellationToken">Токен отмены отправки.</param>
    /// <returns>Идентификатор проверочного сеанса и время его истечения.</returns>
    /// <exception cref="DomainValidationException">Номер телефона недопустим или превышено ограничение частоты выдачи кодов.</exception>
    public async Task<PhoneChallenge> StartAsync(string phone, CancellationToken cancellationToken = default)
    {
        var normalizedPhone = PhoneNumber.Normalize(phone);
        if (!_issuanceWindows.ContainsKey(normalizedPhone) && _issuanceWindows.Count >= 10_000)
        {
            throw new DomainValidationException("phone.rateLimited");
        }

        var issuanceWindow = _issuanceWindows.GetOrAdd(normalizedPhone, _ => new IssuanceWindow());
        if (!issuanceWindow.TryRecord(timeProvider.GetUtcNow()))
        {
            throw new DomainValidationException("phone.rateLimited");
        }

        var challengeId = Guid.NewGuid();
        var code = options.DemoModeEnabled
            ? "0000"
            : RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var expiresAt = timeProvider.GetUtcNow().AddMinutes(Math.Clamp(options.LifetimeMinutes, 1, 15));

        await sender.SendAsync(normalizedPhone, code, cancellationToken);
        _sessions[challengeId] = new VerificationSession(
            normalizedPhone,
            Hash(challengeId, code),
            expiresAt,
            Math.Clamp(options.MaximumAttempts, 1, 10));

        foreach (var expired in _sessions.Where(session => session.Value.IsExpired(timeProvider.GetUtcNow()))
                     .Select(session => session.Key))
        {
            _sessions.TryRemove(expired, out _);
        }

        return new PhoneChallenge(challengeId, expiresAt);
    }

    /// <summary>Проверяет введённый код и завершает успешные, истёкшие или исчерпавшие попытки сеансы.</summary>
    /// <param name="challengeId">Идентификатор, возвращённый при создании проверочного сеанса.</param>
    /// <param name="code">Код, введённый пользователем.</param>
    /// <returns>Результат проверки; нормализованный номер телефона возвращается только при успехе.</returns>
    public PhoneVerificationResult Verify(Guid challengeId, string code)
    {
        if (!_sessions.TryGetValue(challengeId, out var session))
        {
            return new PhoneVerificationResult(false, null);
        }

        var result = session.Verify(Hash(challengeId, code), timeProvider.GetUtcNow());
        if (result.IsConsumed)
        {
            _sessions.TryRemove(challengeId, out _);
        }

        return new PhoneVerificationResult(result.IsVerified, result.IsVerified ? session.NormalizedPhone : null);
    }

    /// <summary>Вычисляет хеш кода вместе с идентификатором сеанса для хранения.</summary>
    /// <param name="challengeId">Идентификатор сеанса, к которому привязывается хеш кода.</param>
    /// <param name="code">Одноразовый код для хеширования.</param>
    /// <returns>SHA-256 хэш идентификатором сеанса и проверочного кода.</returns>
    private static byte[] Hash(Guid challengeId, string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{challengeId:N}:{code}"));

    /// <summary>Хранит идентификатор отдельного сеанса, время истечения, число попыток и хеш кода.</summary>
    /// <param name="normalizedPhone">Канонический номер телефона, связанный с этим сеансом.</param>
    /// <param name="codeHash">Хеш, привязанный к сеансу и используемый для сравнения введённых кодов.</param>
    /// <param name="expiresAtUtc">Момент времени, после которого проверка отклоняется.</param>
    /// <param name="maximumAttempts">Максимальное число неудачных попыток до завершения сеанса.</param>
    private sealed class VerificationSession(
        string normalizedPhone,
        byte[] codeHash,
        DateTimeOffset expiresAtUtc,
        int maximumAttempts)
    {
        private readonly Lock _sync = new();
        
        /// <summary>Хранит число неудачных попыток.</summary>
        private int _attempts;
        
        /// <summary>Показывает, можно ли ещё использовать этот проверочный сеанс.</summary>
        private bool _consumed;

        /// <summary>Возвращает нормализованный номер, связанный с этим проверочным сеансом.</summary>
        public string NormalizedPhone { get; } = normalizedPhone;

        /// <summary>Проверяет, наступил ли срок истечения проверочного сеанса.</summary>
        /// <param name="now">Текущий момент времени, полученный от часов сервиса.</param>
        /// <returns><see langword="true"/>, если срок действия сеанса истёк.</returns>
        public bool IsExpired(DateTimeOffset now) => now >= expiresAtUtc;

        /// <summary>Атомарно проверяет хеш кода и обновляет состояние проверочного сеанса.</summary>
        /// <param name="suppliedHash">Хеш введённого кода.</param>
        /// <param name="now">Текущий момент времени, полученный от часов сервиса.</param>
        /// <returns>Признаки успешной проверки и необходимости удалить сеанс.</returns>
        public SessionVerificationResult Verify(byte[] suppliedHash, DateTimeOffset now)
        {
            lock (_sync)
            {
                if (_consumed || IsExpired(now))
                {
                    _consumed = true;
                    return new SessionVerificationResult(false, true);
                }

                if (!CryptographicOperations.FixedTimeEquals(codeHash, suppliedHash))
                {
                    _attempts++;
                    _consumed = _attempts >= maximumAttempts;
                    return new SessionVerificationResult(false, _consumed);
                }

                _consumed = true;
                return new SessionVerificationResult(true, true);
            }
        }
    }

    /// <summary>Отслеживает время недавней выдачи кодов для одного нормализованного номера телефона.</summary>
    private sealed class IssuanceWindow
    {
        /// <summary>Хранит моменты недавней выдачи кодов в хронологическом порядке.</summary>
        private readonly Queue<DateTimeOffset> _requests = new();
        private readonly Lock _sync = new();

        /// <summary>Регистрирует выдачу кода, если за последний час поступило менее трёх запросов.</summary>
        /// <param name="now">Текущий момент времени, полученный от часов сервиса.</param>
        /// <returns><see langword="true"/>, если запрос зарегистрирован; иначе <see langword="false"/>.</returns>
        public bool TryRecord(DateTimeOffset now)
        {
            lock (_sync)
            {
                while (_requests.TryPeek(out var request) && now - request >= TimeSpan.FromHours(1))
                {
                    _requests.Dequeue();
                }

                if (_requests.Count >= 3)
                {
                    return false;
                }

                _requests.Enqueue(now);
                return true;
            }
        }
    }

    /// <summary>Содержит результат проверки и признак завершения проверочного сеанса.</summary>
    /// <param name="IsVerified">Совпал ли введённый код и не истёк ли срок его действия.</param>
    /// <param name="IsConsumed">Нужно ли удалить сеанс после этой попытки.</param>
    private sealed record SessionVerificationResult(bool IsVerified, bool IsConsumed);
}