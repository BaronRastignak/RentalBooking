using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RentalBooking.Core.Identity;

public sealed record PhoneVerificationOptions(bool DemoModeEnabled, int LifetimeMinutes = 5, int MaximumAttempts = 5);

public sealed record PhoneChallenge(Guid Id, DateTimeOffset ExpiresAtUtc);

public sealed record PhoneVerificationResult(bool IsVerified, string? NormalizedPhone);

public interface IPhoneCodeSender
{
    Task SendAsync(string normalizedPhone, string code, CancellationToken cancellationToken);
}

public sealed class PhoneVerificationService(
    PhoneVerificationOptions options,
    IPhoneCodeSender sender,
    TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, VerificationSession> _sessions = new();
    private readonly ConcurrentDictionary<string, IssuanceWindow> _issuanceWindows = new(StringComparer.Ordinal);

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

    private static byte[] Hash(Guid challengeId, string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{challengeId:N}:{code}"));

    private sealed class VerificationSession(
        string normalizedPhone,
        byte[] codeHash,
        DateTimeOffset expiresAtUtc,
        int maximumAttempts)
    {
        private readonly Lock _sync = new();
        private int _attempts;
        private bool _consumed;

        public string NormalizedPhone { get; } = normalizedPhone;

        public bool IsExpired(DateTimeOffset now) => now >= expiresAtUtc;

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

    private sealed class IssuanceWindow
    {
        private readonly Queue<DateTimeOffset> _requests = new();
        private readonly Lock _sync = new();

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

    private sealed record SessionVerificationResult(bool IsVerified, bool IsConsumed);
}