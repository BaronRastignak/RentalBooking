namespace RentalBooking.ExternalDemo;

/// <summary>Синхронизированно задаёт и расходует число искусственных HTTP-ошибок.</summary>
public sealed class FailureSwitch
{
    private readonly Lock _lock = new();
    private int _remainingFailures;

    /// <summary>Возвращает число запросов, которые ещё будут отклонены.</summary>
    public int RemainingFailures
    {
        get
        {
            lock (_lock)
            {
                return _remainingFailures;
            }
        }
    }

    /// <summary>Устанавливает число следующих запросов, которые ответят временной ошибкой.</summary>
    /// <param name="count">Количество запросов от нуля до ста.</param>
    public void SetFailures(int count)
    {
        lock (_lock)
        {
            _remainingFailures = Math.Clamp(count, 0, 100);
        }
    }

    /// <summary>Уменьшает счётчик и сообщает, следует ли вернуть временную ошибку.</summary>
    /// <returns><see langword="true"/>, если текущий запрос должен завершиться ошибкой.</returns>
    public bool TryConsumeFailure()
    {
        lock (_lock)
        {
            if (_remainingFailures == 0)
            {
                return false;
            }

            _remainingFailures--;
            return true;
        }
    }
}