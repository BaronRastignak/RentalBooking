extern alias RentalBookingWeb;

using System.Net;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет результат встроенного HTTP probe web readiness.</summary>
public sealed class HealthProbeTests
{
    /// <summary>Считает приложение готовым только при успешном ответе health endpoint.</summary>
    [Fact]
    public async Task ReadinessProbeAcceptsHttpOk()
    {
        using var handler = new StubHttpMessageHandler(HttpStatusCode.OK);
        using var client = new HttpClient(handler);

        var isReady = await RentalBookingWeb::RentalBooking.Web.HealthProbe.IsReadyAsync(client);

        Assert.True(isReady);
        Assert.Equal("http://127.0.0.1:8080/health/ready", handler.RequestedUri?.ToString());
    }

    /// <summary>Считает приложение неготовым при ответе health endpoint с ошибочным HTTP-кодом.</summary>
    [Fact]
    public async Task ReadinessProbeRejectsHttpError()
    {
        using var client = new HttpClient(new StubHttpMessageHandler(HttpStatusCode.ServiceUnavailable));

        var isReady = await RentalBookingWeb::RentalBooking.Web.HealthProbe.IsReadyAsync(client);

        Assert.False(isReady);
    }

    /// <summary>Считает приложение неготовым, если HTTP endpoint недоступен.</summary>
    [Fact]
    public async Task ReadinessProbeRejectsUnavailableEndpoint()
    {
        using var client = new HttpClient(new StubHttpMessageHandler(exception: new HttpRequestException("Connection refused.")));

        var isReady = await RentalBookingWeb::RentalBooking.Web.HealthProbe.IsReadyAsync(client);

        Assert.False(isReady);
    }

    /// <summary>Подменяет HTTP-ответ probe или моделирует сетевую ошибку.</summary>
    /// <param name="statusCode">HTTP-код ответа, если запрос должен завершиться успешно.</param>
    /// <param name="exception">Ошибка, которую следует выбросить вместо ответа.</param>
    private sealed class StubHttpMessageHandler(HttpStatusCode? statusCode = null, Exception? exception = null)
        : HttpMessageHandler
    {
        /// <summary>Возвращает URI, запрошенный тестируемым probe.</summary>
        public Uri? RequestedUri { get; private set; }

        /// <summary>Отправляет подменённый HTTP-ответ или возвращает сетевую ошибку.</summary>
        /// <param name="request">HTTP-запрос probe.</param>
        /// <param name="cancellationToken">Токен отмены операции.</param>
        /// <returns>Ответ сервера или задачу с имитированной сетевой ошибкой.</returns>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestedUri = request.RequestUri;
            return exception is not null
                ? Task.FromException<HttpResponseMessage>(exception)
                : Task.FromResult(new HttpResponseMessage(statusCode!.Value));
        }
    }
}