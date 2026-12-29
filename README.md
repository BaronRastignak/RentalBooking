# Прототип SaaS для аренды залов

Модульный монолит на .NET 10: Blazor Web App с Interactive Server, PostgreSQL 17, EF Core и Npgsql. Поддерживаются управление компаниями, залами и тарифами, публичное бронирование, кабинет клиента и двусторонняя демонстрационная интеграция. Доставка исходящих событий выполняется отдельным worker.

Это демонстрационный прототип, не production-конфигурация: реальные SMS, платежи и подключения к промышленным CRM не реализованы.

## Запуск всех компонентов

Требуются Docker Desktop либо Docker Engine с Docker Compose plugin. SDK и Node.js для запуска через Compose не нужны. В PowerShell из корня проекта задайте уникальный секрет для исходящего webhook и запустите все сервисы:

```powershell
$env:INTEGRATION_SECRET = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
docker compose up --build --wait --detach
docker compose ps
```

Вместо переменной сессии можно скопировать `.env.example` в `.env` и задать там `INTEGRATION_SECRET`. Заполненный `.env` и значения секретов нельзя коммитить. Сохраняйте один и тот же секрет между командами Compose; если он изменён, пересоздайте worker и ExternalDemo вместе через `docker compose up --build --wait --detach`.

| Компонент | Назначение и доступ |
| --- | --- |
| `database` | PostgreSQL 17, порт на хост не опубликован; данные сохраняются в volume `rental-booking-postgres-data`. |
| `web` | Интерфейс и входящий API: <http://localhost:8080>; readiness: <http://localhost:8080/health/ready>. |
| `external-demo` | Получатель webhook и имитатор внешней системы: <http://localhost:8081>. |
| `worker` | Фоновая доставка outbox в `external-demo`; отдельного HTTP-порта нет. |

Web при запуске применяет миграции и в деморежиме идемпотентно добавляет демонстрационные данные. Compose дожидается готовности базы и Web, а перед запуском worker — готовности ExternalDemo. `docker compose ps` показывает состояние и healthcheck; диагностировать ошибки можно через `docker compose logs web`, `docker compose logs worker` и `docker compose logs external-demo`.

### Настройки и безопасность

| Настройка | Применение |
| --- | --- |
| `ConnectionStrings__Database` | Строка подключения к PostgreSQL для Web, worker и ExternalDemo; в Compose задана для внутренней сети. |
| `DemoMode__Enabled` | Только Web; Compose явно устанавливает `true`, по умолчанию режим выключен. Тестовый код `0000` и демонстрационный seed доступны только при включённом режиме. Без него отправитель SMS отсутствует. |
| `Web__RequireHttps`, `Authentication__SecureCookies` | Compose задаёт `false` для локального HTTP. Для защищённого развёртывания необходимы HTTPS и secure-cookie. |
| `INTEGRATION_SECRET` | Секрет исходящего webhook: Compose передаёт одинаковое значение как `Integrations__Secret` worker и ExternalDemo. Это не секрет входящего API. |
| `Integrations__WebhookUrl` | URL получателя исходящих событий для worker; в Compose — внутренний адрес ExternalDemo. |
| `Integrations__ApiBaseUrl` | Адрес Web API для ExternalDemo; в Compose — внутренний адрес Web. |
| `Integrations__HttpTimeoutSeconds`, `Integrations__LeaseSeconds`, `Integrations__MaxAttempts` | Параметры доставки worker; значения Compose — `10`, `30`, `5`. |

Compose предназначен только для локального demo: порты Web и ExternalDemo привязаны к loopback, PostgreSQL использует `trust`, HTTPS отключён. Перед внешним развёртыванием необходимы защищённая БД и сеть, HTTPS, управление секретами, постоянное защищённое хранилище ключей Data Protection и реальный провайдер подтверждения телефона.

### Демонстрационные учётные записи

Откройте <http://localhost:8080> и войдите по телефону; код подтверждения в Compose — `0000`.

| Телефон | Компания |
| --- | --- |
| `+70000000001` | Демо-студия 1 |
| `+70000000002` | Демо-студия 2 |

У каждой демо-компании создано 15 залов с расписанием и тарифами. Можно войти под другим номером и создать собственную компанию. Русский язык используется по умолчанию, доступен английский; валюта остаётся RUB.

**Ограничение первого запуска с пустой БД:** текущий seed создаёт демо-компании без связей с администраторами. Если после первого входа демо-компании не отображаются, выполните `docker compose restart web` и дождитесь `healthy` в `docker compose ps`: повторный seed добавит эти связи. Данные volume удалять не нужно.

## Основные сценарии

1. **Администратор.** После входа выберите или создайте компанию, настройте залы, недельное расписание и тарифы. В календаре создавайте, переносите и отменяйте бронирования; изменение тарифа требует повторного подтверждения цены.
2. **Клиент.** Откройте <http://localhost:8080/b/demo-studio-one> или <http://localhost:8080/b/demo-studio-two>, выберите дату, зал и время, рассчитайте и подтвердите цену. При необходимости войдите по телефону и после возвращения повторно подтвердите предложение. На <http://localhost:8080/my-bookings> доступны собственные бронирования во всех компаниях и их отмена; старые административные брони автоматически клиенту не назначаются.
3. **Исходящие события.** На <http://localhost:8081> задайте число следующих webhook-запросов с ответом `503`, затем создайте или измените бронь. Worker повторит доставку, а раздел «Интеграции» компании покажет её состояние; исчерпавшее попытки событие можно отправить повторно вручную. Имитатор показывает принятые события без дубликатов.
4. **Входящая интеграция.** Войдите администратором нужной компании, откройте «Интеграции» и создайте секрет. Скопируйте его при показе: открытое значение повторно недоступно, перевыпуск заменяет старый секрет. В ExternalDemo введите секрет и ID брони из журнала, прочитайте бронь, затем измените статус или отмените её, передав полученную версию. Повтор с тем же ID и содержимым дедуплицируется; другое содержимое с тем же ID вызывает конфликт. Входящая операция не создаёт исходящего webhook echo.

## Диагностика и остановка

Если после пересоздания web-контейнера форма сообщает, что antiforgery token не удалось расшифровать или ключ не найден, браузер сохранил cookie от старого набора Data Protection keys. Очистите cookie `.RentalBooking.Antiforgery` для `localhost`, перезагрузите страницу и при необходимости войдите снова. Текущая конфигурация Compose не сохраняет ключи Data Protection вне контейнера; это предупреждение не означает отказ readiness — состояние web проверяется через `docker compose ps` или <http://localhost:8080/health/ready>.

Остановка без удаления данных:

```powershell
docker compose down
```

Чтобы удалить и демонстрационную БД, включая все созданные данные:

```powershell
docker compose down --volumes
```

## Разработка и проверки

Для сборки и тестов на хосте нужны .NET 10 SDK и доступ к NuGet; для интеграционных тестов — работающий Docker Engine. Из корня проекта:

```powershell
dotnet tool restore
dotnet restore RentalBooking.slnx
dotnet build RentalBooking.slnx --no-restore
dotnet test tests\RentalBooking.UnitTests\RentalBooking.UnitTests.csproj
dotnet test tests\RentalBooking.IntegrationTests\RentalBooking.IntegrationTests.csproj
```

Интеграционные тесты запускают настоящий PostgreSQL 17 через Testcontainers. Для браузерных тестов сначала запустите Compose, затем установите Chromium и выполните Playwright:

```powershell
dotnet build tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj
& .\tests\RentalBooking.E2ETests\bin\Debug\net10.0\playwright.ps1 install chromium
dotnet test tests\RentalBooking.E2ETests\RentalBooking.E2ETests.csproj --no-build
```

Браузерные тесты создают и изменяют данные в запущенной демо-БД; не направляйте их на среду с ценными данными. Адреса можно переопределить переменными `RENTAL_BOOKING_E2E_BASE_URL` и `RENTAL_BOOKING_EXTERNAL_DEMO_URL`.

## Дополнительная документация

- [Интерфейсы интеграций и аутентификация](docs/api.md).
- [Архитектура решения](docs/architecture.md).
- [История baseline, дополнительные проверки и ограничения](docs/demo-baselines.md).