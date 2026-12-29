using System.Text;
using RentalBooking.Core.Integrations;

namespace RentalBooking.Worker;

/// <summary>Хранит параметры обработки очереди исходящих интеграционных событий.</summary>
/// <param name="WebhookUrl">Доверенный адрес получателя, заданный конфигурацией процесса.</param>
/// <param name="Secret">Секрет заголовка авторизации, заданный конфигурацией процесса.</param>
/// <param name="BatchSize">Максимальный размер арендуемой партии.</param>
/// <param name="MaxAttempts">Максимум автоматических попыток доставки.</param>
/// <param name="HttpTimeout">Таймаут одного HTTP-запроса.</param>
/// <param name="LeaseDuration">Срок аренды каждой записи.</param>
/// <param name="PollInterval">Период опроса очереди.</param>
public sealed record DispatcherOptions(
    Uri WebhookUrl,
    string Secret,
    int BatchSize,
    int MaxAttempts,
    TimeSpan HttpTimeout,
    TimeSpan LeaseDuration,
    TimeSpan PollInterval);

/// <summary>Доставляет outbox-события с повторными попытками и безопасной арендой записей.</summary>
/// <param name="scopeFactory">Фабрика областей для короткоживущих адаптеров хранения.</param>
/// <param name="httpClient">HTTP-клиент для webhook-вызовов.</param>
/// <param name="options">Параметры доставки.</param>
/// <param name="timeProvider">Источник времени для сроков аренды и повторов.</param>
/// <param name="logger">Структурированный журнал без содержимого секретов и тел событий.</param>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    HttpClient httpClient,
    DispatcherOptions options,
    TimeProvider timeProvider,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.PollInterval);
        do
        {
            try
            {
                await DispatchBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Outbox dispatch cycle failed with {ExceptionType}.", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Арендует одну партию и обрабатывает записи по очереди.</summary>
    /// <param name="cancellationToken">Токен завершения процесса.</param>
    private async Task DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        IReadOnlyList<OutboxLease> leases = await store.LeaseBatchAsync(
            options.BatchSize,
            timeProvider.GetUtcNow(),
            options.LeaseDuration,
            cancellationToken);
        await Task.WhenAll(leases.Select(lease => DispatchAsync(store, lease, cancellationToken)));
    }

    /// <summary>Отправляет событие и атомарно фиксирует результат при совпадении fencing-токена.</summary>
    /// <param name="store">Хранилище текущей аренды.</param>
    /// <param name="lease">Арендованное событие.</param>
    /// <param name="stoppingToken">Токен остановки worker.</param>
    private async Task DispatchAsync(IOutboxStore store, OutboxLease lease, CancellationToken stoppingToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(options.HttpTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, options.WebhookUrl);
            request.Content = new StringContent(lease.EventJson, Encoding.UTF8, "application/json");
            request.Headers.Add("X-Integration-Secret", options.Secret);
            using var response = await httpClient.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                await RecordFailureAsync(store, lease, $"HTTP {(int)response.StatusCode}", stoppingToken);
                return;
            }

            var completed = await store.MarkDeliveredAsync(
                lease.EventId,
                lease.LeaseToken,
                timeProvider.GetUtcNow(),
                stoppingToken);
            if (!completed)
            {
                logger.LogWarning("Delivery acknowledgement rejected for event {EventId}; lease was replaced.", lease.EventId);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            await RecordFailureAsync(store, lease, "HTTP request timed out", stoppingToken);
        }
        catch (HttpRequestException)
        {
            await RecordFailureAsync(store, lease, "HTTP transport failure", stoppingToken);
        }
    }

    /// <summary>Фиксирует безопасную ошибку, рассчитывая экспоненциальную задержку с jitter.</summary>
    /// <param name="store">Хранилище очереди.</param>
    /// <param name="lease">Арендованное событие.</param>
    /// <param name="safeError">Диагностика, не содержащая запроса или секрета.</param>
    /// <param name="cancellationToken">Токен остановки worker.</param>
    private async Task RecordFailureAsync(
        IOutboxStore store,
        OutboxLease lease,
        string safeError,
        CancellationToken cancellationToken)
    {
        var deadLetter = lease.Attempt >= options.MaxAttempts;
        var backoffSeconds = Math.Min(300, Math.Pow(2, lease.Attempt - 1));
        var jitter = 0.8 + Random.Shared.NextDouble() * 0.4;
        var availableAt = deadLetter
            ? timeProvider.GetUtcNow()
            : timeProvider.GetUtcNow().AddSeconds(backoffSeconds * jitter);
        var recorded = await store.MarkFailedAsync(
            lease.EventId,
            lease.LeaseToken,
            availableAt,
            deadLetter,
            safeError,
            cancellationToken);
        if (recorded)
        {
            logger.LogWarning(
                "Delivery attempt {Attempt} for event {EventId} failed ({Failure}); dead-letter={DeadLetter}.",
                lease.Attempt,
                lease.EventId,
                safeError,
                deadLetter);
        }
        else
        {
            logger.LogWarning("Failure acknowledgement rejected for event {EventId}; lease was replaced.", lease.EventId);
        }
    }
}