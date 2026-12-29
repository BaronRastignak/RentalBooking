using System.Net;

namespace RentalBooking.Web;

/// <summary>Проверяет доступность HTTP endpoint готовности текущего web-процесса.</summary>
public static class HealthProbe
{
    private static readonly Uri ReadinessEndpoint = new("http://127.0.0.1:8080/health/ready");

    /// <summary>Проверяет, что endpoint готовности вернул HTTP 200 без перехода по перенаправлению.</summary>
    /// <param name="client">HTTP-клиент, используемый для запроса.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><see langword="true"/>, если endpoint готов; иначе <see langword="false"/>.</returns>
    public static async Task<bool> IsReadyAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await client.GetAsync(ReadinessEndpoint, cancellationToken);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Выполняет изолированную проверку web endpoint и возвращает код процесса для Docker.</summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Ноль при готовности приложения; ненулевой код при ошибке проверки.</returns>
    public static async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        using var handler = new SocketsHttpHandler();
        handler.AllowAutoRedirect = false;
        handler.UseProxy = false;
        using var client = new HttpClient(handler);
        client.Timeout = TimeSpan.FromSeconds(2);

        var isReady = await IsReadyAsync(client, cancellationToken);
        if (!isReady)
        {
            await Console.Error.WriteLineAsync("Web readiness probe failed.");
        }

        return isReady ? 0 : 1;
    }
}