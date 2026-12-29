using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RentalBooking.Core.Integrations;
using RentalBooking.Worker;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет HTTP-повторы worker без реального внешнего адреса.</summary>
public sealed class OutboxDispatcherTests
{
    /// <summary>Повторяет HTTP 503 с задержкой и фиксирует успешный ответ без утечки заголовка секрета.</summary>
    [Fact]
    public async Task HttpFailureIsRetriedAndThenAcknowledged()
    {
        var store = new RetryOnceOutboxStore();
        using var handler = new FailOnceHandler();
        using var httpClient = new HttpClient(handler);
        httpClient.Timeout = Timeout.InfiniteTimeSpan;
        await using var services = new ServiceCollection()
            .AddSingleton<IOutboxStore>(store)
            .BuildServiceProvider();
        var options = new DispatcherOptions(
            new Uri("http://receiver.test/webhooks"),
            "unit-test-secret",
            1,
            3,
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(20));
        var dispatcher = new OutboxDispatcher(
            services.GetRequiredService<IServiceScopeFactory>(),
            httpClient,
            options,
            TimeProvider.System,
            NullLogger<OutboxDispatcher>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        await dispatcher.StartAsync(timeout.Token);
        try
        {
            await store.Delivered.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }

        Assert.Equal(2, handler.RequestCount);
        Assert.True(handler.SecretHeaderObserved);
        Assert.Equal(2, store.AttemptCount);
    }

    /// <summary>Ограничивает зависший HTTP-вызов настроенным таймаутом и отправляет событие повторно.</summary>
    [Fact]
    public async Task HttpTimeoutIsRetriedAndThenAcknowledged()
    {
        var store = new RetryOnceOutboxStore();
        using var handler = new TimeoutOnceHandler();
        using var httpClient = new HttpClient(handler);
        httpClient.Timeout = Timeout.InfiniteTimeSpan;
        await using var services = new ServiceCollection()
            .AddSingleton<IOutboxStore>(store)
            .BuildServiceProvider();
        var options = new DispatcherOptions(
            new Uri("http://receiver.test/webhooks"),
            "unit-test-secret",
            1,
            3,
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(20));
        var dispatcher = new OutboxDispatcher(
            services.GetRequiredService<IServiceScopeFactory>(),
            httpClient,
            options,
            TimeProvider.System,
            NullLogger<OutboxDispatcher>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        await dispatcher.StartAsync(timeout.Token);
        try
        {
            await store.Delivered.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }

        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(2, store.AttemptCount);
    }

    /// <summary>Эмулирует HTTP 503 на первой отправке и успешный HTTP 200 на повторе.</summary>
    private sealed class FailOnceHandler : HttpMessageHandler
    {
        private int _requestCount;

        /// <summary>Возвращает число HTTP-запросов.</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <summary>Возвращает признак наличия корректного секрета в заголовке.</summary>
        public bool SecretHeaderObserved { get; private set; }

        /// <summary>Формирует заданный тестом ответ, не выполняя сетевой запрос.</summary>
        /// <param name="request">HTTP-запрос worker.</param>
        /// <param name="cancellationToken">Токен отмены отправки.</param>
        /// <returns>Ответ сервера на текущую попытку.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SecretHeaderObserved = request.Headers.TryGetValues("X-Integration-Secret", out var values) &&
                                  values.Contains("unit-test-secret", StringComparer.Ordinal);
            var attempt = Interlocked.Increment(ref _requestCount);
            var statusCode = attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }

    /// <summary>Эмулирует зависший первый HTTP-запрос и успешный ответ на повторе.</summary>
    private sealed class TimeoutOnceHandler : HttpMessageHandler
    {
        private int _requestCount;

        /// <summary>Возвращает число HTTP-запросов.</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <summary>Задерживает первую отправку до таймаута и отвечает успехом на повтор.</summary>
        /// <param name="request">HTTP-запрос worker.</param>
        /// <param name="cancellationToken">Токен заданного worker таймаута.</param>
        /// <returns>Ответ сервера на повторной попытке.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _requestCount) == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>Хранит одно сообщение и применяет результат аренды, ошибки и успешной доставки.</summary>
    private sealed class RetryOnceOutboxStore : IOutboxStore
    {
        private readonly Lock _lock = new();
        private readonly Guid _eventId = Guid.NewGuid();
        private readonly Guid _leaseToken = Guid.NewGuid();
        private DateTimeOffset _availableAtUtc = DateTimeOffset.MinValue;
        private bool _pending = true;
        private int _attemptCount;

        /// <summary>Сигнализирует тесту об успешной доставке.</summary>
        public TaskCompletionSource Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Возвращает число выданных попыток.</summary>
        public int AttemptCount
        {
            get
            {
                lock (_lock)
                {
                    return _attemptCount;
                }
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<OutboxDeliverySummary>> GetForAdministratorAsync(
            Guid userId,
            Guid businessId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<OutboxDeliverySummary>>([]);
        }

        /// <inheritdoc />
        public Task RetryDeadLetterForAdministratorAsync(
            Guid userId,
            Guid businessId,
            Guid eventId,
            DateTimeOffset availableAtUtc,
            CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<OutboxLease>> LeaseBatchAsync(
            int batchSize,
            DateTimeOffset nowUtc,
            TimeSpan leaseDuration,
            CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (!_pending || _availableAtUtc > nowUtc)
                {
                    return Task.FromResult<IReadOnlyList<OutboxLease>>([]);
                }

                _pending = false;
                _attemptCount++;
                IReadOnlyList<OutboxLease> leases =
                [
                    new(_eventId, Guid.NewGuid(), Guid.NewGuid(), 1, "{}", _leaseToken, _attemptCount)
                ];
                return Task.FromResult(leases);
            }
        }

        /// <inheritdoc />
        public Task<bool> MarkDeliveredAsync(
            Guid eventId,
            Guid leaseToken,
            DateTimeOffset deliveredAtUtc,
            CancellationToken cancellationToken)
        {
            if (eventId != _eventId || leaseToken != _leaseToken)
            {
                return Task.FromResult(false);
            }

            Delivered.TrySetResult();
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task<bool> MarkFailedAsync(
            Guid eventId,
            Guid leaseToken,
            DateTimeOffset availableAtUtc,
            bool deadLetter,
            string safeError,
            CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (eventId != _eventId || leaseToken != _leaseToken)
                {
                    return Task.FromResult(false);
                }

                _availableAtUtc = availableAtUtc;
                _pending = !deadLetter;
                return Task.FromResult(true);
            }
        }
    }
}