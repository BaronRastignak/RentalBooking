# Второй baseline: администраторский календарь бронирований

## Состав

- Blazor Web App с Interactive Server и общими прикладными сценариями в Core.
- PostgreSQL 17 через Npgsql/EF Core; миграция применяется перед запуском Web.
- Вход по телефону с одноразовыми challenge, ограничением срока/попыток и частоты запросов.
- `0000` принимается только при явно включённом `DemoMode:Enabled`.
- Onboarding компаний, часовой пояс бизнеса, список/создание/изменение/деактивация залов и недельное расписание.
- Дневной и недельный календарь с фильтром залов и обновлением каждые 30 секунд; администратор может создавать, переносить и отменять брони.
- Брони хранят локальное имя клиента, создателя, статус и версию; интервалы записываются в UTC с границами `[start, end)`.
- Повтор запроса создания защищён уникальным idempotency key. Операции блокируют строки зала; PostgreSQL `btree_gist` exclusion constraint остаётся финальным барьером пересечений активных броней.
- Изменение расписания блокирует тот же зал и отклоняется, если исключит действующую бронь. Закрытая бронь не занимает интервал.
- Время интерпретируется по часовому поясу бизнеса: несуществующие значения при переходе часов запрещаются, для повторяющихся локальных значений требуется выбрать UTC-смещение.
- Русский язык используется по умолчанию; язык можно переключить на английский. Валюта бизнеса фиксирована в RUB.
- Все операции с залами проверяют membership администратора в прикладном хранилище; клиентский `businessId` сам по себе не даёт доступ.
- Seed создаёт две демо-компании, двух администраторов, 15 залов на компанию и расписание, повторный запуск не добавляет дубликаты.

## Запуск через Docker Compose

Требуются Docker Desktop/Docker Engine и Compose plugin. В PowerShell из корня репозитория:

```powershell
docker compose up --build --wait
```

Web доступен на <http://localhost:8080>; readiness endpoint — `/health/ready`, liveness endpoint — `/health/live`. Compose ожидает готовности PostgreSQL 17, затем приложение применяет EF-миграции и выполняет demo seed.

Телефоны для входа: `+70000000001` и `+70000000002`; код — `0000`. Демо-профили имеют доступ только к собственной компании. Образ PostgreSQL не публикует порт на хост, а Compose использует `trust` только в изолированной локальной сети для запуска без сохранённых паролей. Не переносите эти настройки в production.

`docker compose down` останавливает контейнеры, но оставляет volume. Команда `docker compose down --volumes` необратимо удаляет локальную БД и пользовательские данные.

## Проверки

Установите локальный EF tool и восстановите зависимости:

```powershell
dotnet tool restore
dotnet restore RentalBooking.slnx
dotnet build RentalBooking.slnx --no-restore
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

Для другого адреса Web задайте переменную `RENTAL_BOOKING_E2E_BASE_URL` перед `dotnet test`.

Проверка уязвимостей зависимостей:

```powershell
dotnet list RentalBooking.slnx package --vulnerable --include-transitive
```

## Настройки и ограничения

- `DemoMode:Enabled` по умолчанию выключен; только Compose включает его явно. Без интеграции реального SMS-провайдера отправка кода вне demo-режима недоступна.
- `Authentication:SecureCookies` и `Web:RequireHttps` по умолчанию включены вне Development. Compose отключает HTTPS и secure-cookie только для локального HTTP demo.
- В этом baseline нет самостоятельного клиентского бронирования, расчёта цены/тарифов, поиска, платежей и интеграционной доставки; календарь предназначен только для администратора компании.
- Схема расписания хранит день недели и `TimeOnly` локального времени бизнеса; закрытый день имеет пустые времена, обычный интервал требует `открытие < закрытие`, `00:00` может обозначать закрытие в полночь.
- Телефоны хранятся нормализованными. Коды, телефоны и тело POST-запросов не записываются приложением в логи.