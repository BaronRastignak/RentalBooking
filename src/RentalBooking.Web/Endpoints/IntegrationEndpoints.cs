using System.Text.Json;
using System.Text.Json.Serialization;
using RentalBooking.Core;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;

namespace RentalBooking.Web.Endpoints;

/// <summary>Публикует tenant-bound HTTP API входящих интеграционных событий.</summary>
public static class IntegrationEndpoints
{
    /// <summary>Сериализует JSON-конверты с именами полей API и текстовыми статусами.</summary>
    private static JsonSerializerOptions JsonOptions => new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    /// <summary>Добавляет чтение брони и приём интеграционных событий к маршрутам приложения.</summary>
    /// <param name="endpoints"><see cref="IEndpointRouteBuilder"/>, в котором строятся маршруты.</param>
    /// <returns><see cref="IEndpointRouteBuilder"/> для продолжения регистрации.</returns>
    public static IEndpointRouteBuilder MapIntegrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/bookings/{bookingId:guid}", GetBookingAsync).AllowAnonymous();
        endpoints.MapPost("/api/v1/integrations/events", ApplyEventAsync)
            .AllowAnonymous()
            .DisableAntiforgery();
        return endpoints;
    }

    /// <summary>Читает бронирование компании, выбранной проверенным секретом подключения.</summary>
    /// <param name="bookingId">Идентификатор брони из маршрута.</param>
    /// <param name="request">HTTP-запрос с заголовком секрета.</param>
    /// <param name="integrationService">Служба обработки входящих интеграций.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Ограниченные сведения либо безопасный HTTP-код ошибки.</returns>
    private static async Task<IResult> GetBookingAsync(
        Guid bookingId,
        HttpRequest request,
        IntegrationService integrationService,
        CancellationToken cancellationToken)
    {
        try
        {
            var booking = await integrationService.GetBookingAsync(
                request.Headers["X-Integration-Secret"].ToString(),
                bookingId,
                cancellationToken);
            return booking is null
                ? ErrorResult("integration.bookingNotFound", StatusCodes.Status404NotFound)
                : Results.Ok(booking);
        }
        catch (IntegrationAuthenticationException)
        {
            return ErrorResult("integration.invalidSecret", StatusCodes.Status401Unauthorized);
        }
        catch (DomainValidationException exception)
        {
            return ErrorResult(exception.Code, StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Проверяет JSON-событие и возвращает его первичный либо сохранённый результат.</summary>
    /// <param name="request">HTTP-запрос с заголовком секрета.</param>
    /// <param name="integrationService">Служба обработки входящих интеграций.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Результат обработки либо стабильный машинный код ошибки.</returns>
    private static async Task<IResult> ApplyEventAsync(
        HttpRequest request,
        IntegrationService integrationService,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!request.HasJsonContentType())
            {
                return ErrorResult("integration.contentTypeInvalid", StatusCodes.Status415UnsupportedMediaType);
            }

            var incomingEvent = await JsonSerializer.DeserializeAsync<IncomingIntegrationEvent>(
                request.Body,
                JsonOptions,
                cancellationToken);
            if (incomingEvent is null)
            {
                return ErrorResult("integration.eventInvalid", StatusCodes.Status400BadRequest);
            }

            var result = await integrationService.ApplyEventAsync(
                request.Headers["X-Integration-Secret"].ToString(),
                incomingEvent,
                cancellationToken);
            return Results.Ok(result);
        }
        catch (IntegrationAuthenticationException)
        {
            return ErrorResult("integration.invalidSecret", StatusCodes.Status401Unauthorized);
        }
        catch (IntegrationBookingNotFoundException)
        {
            return ErrorResult("integration.bookingNotFound", StatusCodes.Status404NotFound);
        }
        catch (BookingConflictException exception)
        {
            return ErrorResult(exception.Code, StatusCodes.Status409Conflict);
        }
        catch (DomainValidationException exception)
        {
            return ErrorResult(exception.Code, StatusCodes.Status400BadRequest);
        }
        catch (JsonException)
        {
            return ErrorResult("integration.eventInvalid", StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Создаёт самодостаточный JSON-ответ ошибки для HTTP API.</summary>
    /// <param name="code">Стабильный машинный код.</param>
    /// <param name="statusCode">HTTP status code результата.</param>
    /// <returns>JSON-ответ, не перенаправляемый middleware HTML-страницы ошибок.</returns>
    private static IResult ErrorResult(string code, int statusCode)
    {
        return Results.Json(new { code }, statusCode: statusCode);
    }
}