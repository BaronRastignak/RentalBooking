# Шестой baseline: защищённые входящие интеграции

## Унаследованный продуктовый baseline

- Blazor Web App с Interactive Server и общими прикладными сценариями в Core.
- PostgreSQL 17 через Npgsql/EF Core; миграция применяется перед запуском Web.
- Вход по телефону с одноразовыми challenge, ограничением срока/попыток и частоты запросов.
- `0000` принимается только при явно включённом `DemoMode:Enabled`.
- Onboarding компаний, часовой пояс бизнеса, список/создание/изменение/деактивация залов и недельное расписание.
- Дневной и недельный календарь с фильтром залов и обновлением каждые 30 секунд; администратор может создавать, переносить и отменять брони.
- Редактор тарифов на каждый зал: категории выбираются по полной фактической длительности брони, ставки задаются по локальному дню недели и интервалу времени.
- Предварительное предложение разбивается по локальным границам ставок, полуночи и переходам смещения; стоимость вычисляется по фактическим UTC-минутах и округляется до копеек один раз.
- Создание и перенос требуют явного подтверждения версии тарифа; если сетка успела измениться, сервер возвращает обновлённое предложение и требует подтвердить его повторно.
- Сумма, валюта RUB, версия тарифа и детализация сегментов сохраняются вместе с бронью в одной транзакции; тарифные правки не изменяют исторические снимки.
- Брони хранят локальное имя клиента, создателя, статус и версию; интервалы записываются в UTC с границами `[start, end)`.
- Повтор запроса создания защищён уникальным idempotency key. Операции блокируют строки зала; PostgreSQL `btree_gist` exclusion constraint остаётся финальным барьером пересечений активных броней.
- Изменение расписания блокирует тот же зал и отклоняется, если исключит действующую бронь. Закрытая бронь не занимает интервал.
- Время интерпретируется по часовому поясу бизнеса: несуществующие значения при переходе часов запрещаются, для повторяющихся локальных значений требуется выбрать UTC-смещение.
- Русский язык используется по умолчанию; язык можно переключить на английский. Валюта бизнеса фиксирована в RUB.
- Все операции с залами проверяют membership администратора в прикладном хранилище; клиентский `businessId` сам по себе не даёт доступ.
- Seed создаёт две демо-компании, двух администраторов, 15 залов на компанию, расписание и базовые/длительные категории со ставками. Повторный запуск добавляет тарифы только залам без категорий и не перезаписывает пользовательские тарифы.
- Публичная страница `/b/{slug}` показывает активные залы, расписание и обезличенные занятые интервалы, рассчитывает цену и после входа создаёт бронирование с подтверждённой версией тарифа.
- Кабинет `/my-bookings` отображает бронирования текущего пользователя во всех компаниях и позволяет отменить только собственную запись. Старые административные брони не назначаются автору как клиенту.
- Изменение формы сбрасывает предложение; конфликт занятого интервала или изменившийся тариф требуют повторного действия и подтверждения цены. Создание использует ключ идемпотентности и те же блокировки, что административный календарь.

## Пятый baseline: исходящие интеграционные события

- Создание, перенос и отмена административных и клиентских бронирований добавляют версионированный снимок события в transactional outbox в той же транзакции. Повтор идемпотентного создания не добавляет вторую запись.
- PostgreSQL worker берёт lease для записи событий через `FOR UPDATE SKIP LOCKED`, использует уникальные fencing-токены, восстанавливает просроченную аренду записей, сохраняет порядок версий брони и переводит исчерпавшие попытки записи в dead-letter.
- HTTP-доставка использует серверную конфигурацию webhook URL и секрета, таймаут, экспоненциальный backoff с jitter и безопасные диагностические сообщения без URL, секретов и клиентских данных.
- Отдельный `RentalBooking.ExternalDemo` принимает только известные версии схемы, атомарно дедуплицирует по event ID с SHA-256 сверкой содержимого, сохраняет журнал в PostgreSQL и может имитировать заданное число HTTP 503.
- `/businesses/{businessId}/integrations` проверяет членство администратора в хранилище, показывает состояние последней доставки и разрешает ручной повтор только dead-letter сообщений этой компании.
- Входящий API добавлен в шестом baseline; production-провайдеры остаются вне текущего прототипа.

## Шестой baseline: входящее API и inbox

- Администратор может выпустить или перевыпустить секрет для любой компании в `/businesses/{businessId}/integrations`; он показывается только на текущей странице после выпуска, а в базе остаётся только SHA-256 secret hash. Ротация сохраняет ID подключения и историю inbox.
- `GET /api/v1/bookings/{bookingId}` возвращает безопасный снимок брони только при совпадении секрета и tenant; имя клиента и другие клиентские данные не раскрываются.
- `POST /api/v1/integrations/events` принимает `booking.status_changed` и окончательный `booking.cancelled` с обязательными event ID и expected booking version. Отклоняются неизвестные статусы, устаревшие версии и попытка восстановить отменённую бронь.
- Inbox использует уникальный ключ `(IntegrationConnectionId, EventId)` и content hash: точный повтор возвращает сохранённый результат, повтор с другим телом получает `409`. Изменение брони и результат inbox сохраняются одной PostgreSQL-транзакцией.
- Входящая операция блокирует сначала бронь, затем зал, как остальные write-сценарии. Она не добавляет outgoing outbox event, поэтому webhook-имитатор не получает echo того же изменения.
- ExternalDemo показывает локализованные формы чтения/изменения/отмены; секрет остаётся в password-поле и header-запросе, не включается в HTML-ответ. Browser POST явно проверяет antiforgery token.

## Запуск через Docker Compose

Требуются Docker Desktop/Docker Engine и Compose plugin. В PowerShell из корня репозитория:

```powershell
$env:INTEGRATION_SECRET = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
docker compose up --build --wait --detach
```

Web доступен на <http://localhost:8080>; webhook-имитатор — на <http://localhost:8081>. `INTEGRATION_SECRET` используется только для исходящего webhook между worker и ExternalDemo. Входящий секрет создаётся администратором в разделе «Интеграции» и не поступает из конфигурации окружения. Readiness endpoint Web — `/health/ready`; Compose ждёт PostgreSQL, применения миграций/seed Web и готовности схемы до запуска интеграционного worker. Порты demo привязаны к loopback.

Телефоны для входа: `+70000000001` и `+70000000002`; код — `0000`. Демо-профили имеют доступ только к собственной компании. Образ PostgreSQL не публикует порт на хост, а Compose использует `trust` только в изолированной локальной сети для запуска без сохранённых паролей. Не переносите эти настройки в production.

Для входящего сценария войдите по телефону как администратор компании, откройте раздел «Интеграции» и нажмите «Создать или перевыпустить секрет». Скопируйте значение из поля, пока оно показано; оно не сохраняется в открытом виде и после ухода со страницы не восстанавливается. Введите его в форме ExternalDemo на <http://localhost:8081>, чтобы читать и менять принадлежащие компании брони.

Для клиентского сценария откройте `/b/demo-studio-one`, выберите свободное время и подтвердите рассчитанную цену. После входа по телефону проверьте предложение и подтвердите создание, затем аналогично забронируйте `/b/demo-studio-two`; обе записи появятся на `/my-bookings`, где их можно отменить. Публичная страница показывает занятость без имён и идентификаторов чужих броней.

`docker compose down` останавливает контейнеры, но оставляет volume. Команда `docker compose down --volumes` необратимо удаляет локальную БД и пользовательские данные.

## Проверки

Установите локальный EF tool и восстановите зависимости:

```powershell
dotnet tool restore
dotnet restore RentalBooking.slnx
dotnet build RentalBooking.slnx --no-restore
```

EF-проверка модели и миграций запускается с настроенной `ConnectionStrings__Database` (для проверки без подключения достаточно валидной строки подключения):

```powershell
$env:ConnectionStrings__Database = 'Host=127.0.0.1;Port=5432;Database=rental_booking;Username=rental_booking;Password=design-time'
dotnet ef migrations has-pending-model-changes --project src\RentalBooking.Infrastructure\RentalBooking.Infrastructure.csproj --startup-project src\RentalBooking.Web\RentalBooking.Web.csproj
Remove-Item Env:\ConnectionStrings__Database
```

Unit tests используют xUnit:

```powershell
dotnet test tests\RentalBooking.UnitTests\RentalBooking.UnitTests.csproj
```

Persistence, ограничения, изоляция и idempotent seed проверяются на настоящем PostgreSQL 17 через Testcontainers:

```powershell
dotnet test tests\RentalBooking.IntegrationTests\RentalBooking.IntegrationTests.csproj
```

Для Playwright сначала запустите Compose, затем один раз установите Chromium после сборки и запустите browser flow против локального Web:

```powershell
dotnet build tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj
& .\tests\RentalBooking.E2ETests\bin\Debug\net10.0\playwright.ps1 install chromium
dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --no-build
```

Для другого адреса Web задайте `RENTAL_BOOKING_E2E_BASE_URL`, а для ExternalDemo — `RENTAL_BOOKING_EXTERNAL_DEMO_URL` перед `dotnet test`.

Административная очередь и форма переключателя ExternalDemo проверяются отдельно:

```powershell
dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --filter FullyQualifiedName~AdminIntegrationsPageTest
dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --filter FullyQualifiedName~ExternalDemoFailureSwitchTest
```

Административная страница очереди проверяется отдельным browser flow `AdminIntegrationsPageTest`; клиентский сценарий можно запускать отдельно:

```powershell
dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --filter FullyQualifiedName~CustomerBookingFlowTest
```

### Результаты проверки 2026-12-29

- `dotnet build RentalBooking.slnx --no-restore` — успешно, 0 предупреждений и 0 ошибок; `dotnet ef migrations has-pending-model-changes` — изменений модели после миграции нет.
- `dotnet test tests\RentalBooking.UnitTests\RentalBooking.UnitTests.csproj` — 29/29; `dotnet test tests\RentalBooking.IntegrationTests\RentalBooking.IntegrationTests.csproj` — 26/26 на Testcontainers PostgreSQL 17.
- Шестой baseline: `dotnet test tests\RentalBooking.UnitTests\RentalBooking.UnitTests.csproj` — 35/35; `dotnet test tests\RentalBooking.IntegrationTests\RentalBooking.IntegrationTests.csproj` — 30/30 на PostgreSQL Testcontainers; новые ExternalDemo browser flows — 2/2.
- `dotnet ef migrations has-pending-model-changes` — модель совпадает с миграцией `IncomingIntegrations`; `docker compose up --build --wait --detach` — PostgreSQL, Web, ExternalDemo и Worker достигли healthy.
- `dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --no-build --filter 'FullyQualifiedName~AdminIntegrationsPageTest|FullyQualifiedName~CustomerBookingFlowTest'` — оба существующих regression flow прошли (2/2).
- `dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --filter FullyQualifiedName~AdminIntegrationsPageTest` и `...ExternalDemoFailureSwitchTest` — оба новых browser flow прошли; `CustomerBookingFlowTest` отдельно прошёл 1/1.
- Входящий integration API проверяется `dotnet test tests\RentalBooking.IntegrationTests\RentalBooking.IntegrationTests.csproj --filter FullyQualifiedName~IncomingIntegrationEndpointTests`; форма ExternalDemo проверяется `dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --filter FullyQualifiedName~ExternalDemoIncomingIntegrationTest`.
- После добавления административного управления секретами: `dotnet build RentalBooking.slnx --no-restore` — успешно, 0 предупреждений и ошибок; Unit — 35/35, PostgreSQL Integration — 33/33. Фильтр `FullyQualifiedName~AdminIntegrationSecretTest|FullyQualifiedName~AdminIntegrationsPageTest|FullyQualifiedName~CustomerBookingFlowTest|FullyQualifiedName~ExternalDemo` — 5/5 browser tests; Compose пересобран, все сервисы healthy.
- Полный исходный Web Playwright-набор (9 тестов, до добавления отдельной формы ExternalDemo) дважды дал 8/9: существующий `CustomerBookingFlowTest` нестабилен в параллельном запуске и один раз проверяет английский текст, пока страница ещё показывает `Loading…`; при отдельном запуске он проходит. Текущие новые browser flows проверены отдельно, существующий тест не менялся; полный набор после добавления ExternalDemo отдельно не перезапускался.
- `docker compose up --build --wait --detach` — образы всех трёх .NET-процессов собраны, PostgreSQL, Web, ExternalDemo и Worker достигли готовности. Временный smoke test отправил три версии события по порядку; после двух искусственных HTTP 503 первое событие было доставлено на третьей попытке, все три получили `Delivered` и появились в журнале имитатора.

Проверка уязвимостей зависимостей:

```powershell
dotnet list RentalBooking.slnx package --vulnerable --include-transitive
```

## Настройки и ограничения

- `DemoMode:Enabled` по умолчанию выключен; только Compose включает его явно. Без интеграции реального SMS-провайдера отправка кода вне demo-режима недоступна.
- `Authentication:SecureCookies` и `Web:RequireHttps` по умолчанию включены вне Development. Compose отключает HTTPS и secure-cookie только для локального HTTP demo.
- Production webhook-провайдеры не реализованы; бизнес-операции и просмотр outbox доступны только проверенному администратору компании. Входящий API предназначен для локального демонстрационного подключения, а Compose публикует демо-порты только на loopback.
- Новые брони без полного покрытия тарифом отклоняются; брони предыдущего baseline сохраняются с `null` в полях стоимости, без фиктивной нулевой цены.
- Тарифный интервал хранится как локальный диапазон минут, исключая конец диапазона `[start, end)`; для одной категории и дня недели PostgreSQL запрещает пересечения с помощью exclusion constraint.
- Схема расписания хранит день недели и `TimeOnly` локального времени бизнеса; закрытый день имеет пустые времена, обычный интервал требует `открытие < закрытие`, `00:00` может обозначать закрытие в полночь.
- Телефоны хранятся нормализованными. Коды, телефоны и тело POST-запросов не записываются приложением в логи.