# Интерфейсы интеграций и аутентификация

Документ описывает реализованный прототип. Локальные адреса и запуск всех компонентов приведены в [README](../README.md); архитектура — в [architecture.md](architecture.md). Идентификаторы в примерах иллюстративные.

## Аутентификация пользователя

Вход клиента и администратора общий: браузерные формы запрашивают подтверждение телефона, а не JSON bearer-токен. Сервер нормализует номер, создаёт одноразовый challenge и после проверки кода находит или создаёт пользователя. Доступ администратора к конкретной компании проверяется отдельно по членству; кабинет клиента показывает только брони пользователя из текущей сессии, в том числе в разных компаниях.

| Метод и путь | Поля формы и результат |
| --- | --- |
| `POST /auth/challenge` | `phone`, необязательный `returnUrl` и antiforgery-токен. Ответ — redirect на диалог с `challenge` либо с кодом ошибки `phone.invalid`, `phone.rateLimited` или `login.deliveryUnavailable`. |
| `POST /auth/verify` | `challenge` (GUID), `code`, `returnUrl` и antiforgery-токен. При успехе выдаётся cookie и выполняется redirect на локальный `returnUrl`; ошибка обозначается `login.codeInvalid`. Внешний или недопустимый `returnUrl` заменяется на `/onboarding`. |
| `POST /auth/logout` | Требует авторизации и antiforgery-токен; завершает сессию и перенаправляет на `/`. |

Для POST нужны токен формы и соответствующая antiforgery-cookie; ошибка проверки возвращает `400`. Cookie `.RentalBooking.Auth` имеет `HttpOnly`, `SameSite=Lax`, срок восемь часов и sliding expiration; `.RentalBooking.Antiforgery` имеет `HttpOnly`, `SameSite=Strict`. По умолчанию обе требуют secure-транспорт; Compose отключает это только для локального HTTP.

Challenge действует пять минут и допускает пять неверных попыток; на нормализованный номер разрешено три запроса кода за час. Состояние challenge и лимиты хранятся в памяти процесса, не разделяются между экземплярами и теряются при перезапуске. Код `0000` доступен только при явно включённом `DemoMode:Enabled`; реальный SMS-провайдер не подключён и вне деморежима доставка кода недоступна.

## Входящий API интеграции Web

Базовый адрес локального Compose — `http://localhost:8080`. Все запросы требуют `X-Integration-Secret`: администратор компании создаёт секрет в разделе «Интеграции», копирует при единственном показе и передаёт внешней системе по защищённому каналу. В БД хранится только хеш. Перевыпуск заменяет секрет, сохраняет идентификатор подключения и историю inbox; старый секрет больше не действует. Отдельного API выпуска секрета нет.

Секрет определяет компанию на сервере. Cookie пользователя для этих маршрутов не нужна; бронь другой компании не раскрывается. Для `POST` antiforgery не используется, поскольку это серверный API с секретом, а не браузерная форма. Используйте HTTPS вне локального demo и не передавайте секрет в URL или журнале. Не используйте вместо него конфигурационный секрет исходящего webhook.

### Чтение брони

`GET /api/v1/bookings/{bookingId}` с `X-Integration-Secret`. Параметр пути — GUID. Ответ `200` не содержит имени и других данных клиента:

```json
{
  "id": "11111111-1111-1111-1111-111111111111",
  "roomName": "Зал",
  "startUtc": "2026-12-30T09:00:00+00:00",
  "endUtc": "2026-12-30T10:00:00+00:00",
  "status": "Confirmed",
  "version": 1,
  "totalPrice": 1200.00,
  "priceCurrency": "RUB"
}
```

Время — UTC, конец интервала исключён. `status` — `Pending`, `Confirmed` или `Cancelled`; `version` — целое 64-битное число. `totalPrice` и `priceCurrency` могут быть `null` у старых броней. Пустой GUID возвращает `400` (`integration.bookingIdInvalid`), неверный секрет — `401` (`integration.invalidSecret`), отсутствующая или чужая бронь — `404` (`integration.bookingNotFound`). Некорректный GUID в пути не соответствует маршруту.

### Приём события

`POST /api/v1/integrations/events` с `Content-Type: application/json` и `X-Integration-Secret`. Все поля обязательны: непустые GUID `eventId` и `bookingId`, `expectedVersion` не меньше 1, `type` и объект `payload`. Пример изменения статуса:

```json
{
  "eventId": "22222222-2222-2222-2222-222222222222",
  "bookingId": "11111111-1111-1111-1111-111111111111",
  "expectedVersion": 1,
  "type": "booking.status_changed",
  "payload": { "status": "Pending" }
}
```

Для `booking.status_changed` используйте строковый `payload.status` со значением `Pending` или `Confirmed` с учётом регистра. Для отмены используйте `"type": "booking.cancelled"` и `"payload": {}`; объект обязателен. Отмена окончательная. Версия должна соответствовать текущей, новый статус — отличаться от текущего. При успехе версия увеличивается на единицу:

```json
{
  "eventId": "22222222-2222-2222-2222-222222222222",
  "bookingId": "11111111-1111-1111-1111-111111111111",
  "bookingVersion": 2,
  "status": "Pending",
  "duplicate": false
}
```

Ошибки приложения возвращаются как `{"code":"..."}`:

| HTTP | Код и причина |
| --- | --- |
| `400` | `integration.eventInvalid`: некорректный JSON, конверт, тип или статус; `integration.payloadInvalid`: payload не объект. |
| `401` | `integration.invalidSecret`. |
| `404` | `integration.bookingNotFound`, включая бронь другой компании. |
| `409` | `integration.versionConflict`, `integration.bookingCancelled`, `integration.statusUnchanged`, `integration.eventIdContentConflict` или `integration.eventResultUnavailable`. |
| `415` | `integration.contentTypeInvalid`. |

Проверки типа содержимого, JSON и части полей происходят до проверки секрета, поэтому некорректный неавторизованный запрос не обязательно получает `401`.

Ключ дедупликации inbox — `(integrationConnectionId, eventId)`. При успехе изменение брони и результат сохраняются в одной транзакции. Точный повтор возвращает сохранённые статус и версию с `duplicate: true`; тот же ID с другим хешем сериализованного конверта даёт `409`. При повторе отправляйте исходный конверт, включая представление и порядок свойств внутри `payload`: семантическая эквивалентность произвольного JSON не гарантирует совпадение хеша. Ошибки применения не сохраняются как успешный результат. Входящая операция не порождает исходящий webhook echo.

Пример вызова из PowerShell: перед запуском получите `$integrationSecret` безопасным способом, а в `$bookingId` подставьте ID существующей брони этой компании. Не сохраняйте реальные секреты в скриптах или истории команд.

```powershell
$headers = @{ 'X-Integration-Secret' = $integrationSecret }
$booking = Invoke-RestMethod -Uri "http://localhost:8080/api/v1/bookings/$bookingId" -Headers $headers
$body = @{
    eventId = [Guid]::NewGuid().ToString()
    bookingId = $bookingId
    expectedVersion = $booking.version
    type = 'booking.cancelled'
    payload = @{}
} | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri 'http://localhost:8080/api/v1/integrations/events' -Headers $headers -ContentType 'application/json' -Body $body
# Повторите POST с тем же $body, чтобы получить duplicate: true.
```

## Исходящие webhook-события

Worker отправляет `POST` на полный `Integrations:WebhookUrl` с `Content-Type: application/json; charset=utf-8` и заголовком `X-Integration-Secret` из `Integrations:Secret`. В Compose URL и общий секрет настроены для ExternalDemo; для HTTPS и управления секретом в другом развёртывании отвечает оператор. Любой ответ `2xx` считается успехом, тело не анализируется.

Схема версии `1`; типы — `booking.created`, `booking.updated`, `booking.cancelled`. Конверт, сформированный приложением:

```json
{
  "schemaVersion": 1,
  "eventId": "22222222-2222-2222-2222-222222222222",
  "eventType": "booking.created",
  "occurredAt": "2026-12-29T10:00:00+00:00",
  "bookingId": "11111111-1111-1111-1111-111111111111",
  "bookingVersion": 1,
  "payload": {
    "businessId": "33333333-3333-3333-3333-333333333333",
    "roomId": "44444444-4444-4444-4444-444444444444",
    "startUtc": "2026-12-30T09:00:00+00:00",
    "endUtc": "2026-12-30T10:00:00+00:00",
    "status": "Confirmed",
    "totalPrice": 1200.00,
    "currency": "RUB"
  }
}
```

Идентификаторы — GUID, `bookingVersion` — целое 64-битное число, даты — моменты UTC; цена и валюта могут быть `null` для исторических броней. Локальное изменение брони и запись outbox фиксируются в одной транзакции.

Доставка **at least once**: таймаут, ошибка сети или ответ не `2xx` вызывают повтор с тем же `eventId` и конвертом, экспоненциальной задержкой и jitter. После заданного числа попыток событие переходит в `DeadLetter`; администратор может поставить его в очередь снова. Более поздние версии той же брони ожидают доставки предыдущих, включая dead-letter. Получатель обязан атомарно дедуплицировать события и не рассчитывать на exactly-once.

### Демо-получатель

`POST http://localhost:8081/webhooks/bookings` принимает исходящий webhook с тем же заголовком `X-Integration-Secret`, что настроен для worker и ExternalDemo. Неверный секрет возвращает `401`; некорректный JSON, версия схемы, тип или идентификаторы — `400`. Получатель проверяет основные поля конверта, но не выполняет полную валидацию `payload` и `occurredAt`.

При первом успешном приёме ответ `200 {"accepted":true,"duplicate":false}`; точный повтор возвращает `duplicate: true`, а тот же `eventId` с иным содержимым — `409 {"accepted":false,"error":"event_id_content_conflict"}`. Демо может намеренно ответить `503` заданное число раз. Управление и ручные входящие запросы доступны на `GET /`; браузерные формы `POST /demo/failures` и `POST /demo/incoming` проверяют antiforgery, но не требуют входа, поэтому ExternalDemo не следует публиковать как production-сервис. Для повтора входящего события в форме нужно явно сохранить и повторно указать `eventId`.