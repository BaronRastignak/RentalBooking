# Agent guidelines

Follow `.junie/plans/rental-booking-saas-prototype.md` for architecture, product rules, delivery stages, and acceptance criteria. Check which planned projects and commands exist before using them.

## Architecture and code

- Use C# and .NET 10 LTS, Blazor Web App with Interactive Server, PostgreSQL 17, EF Core 10, and Npgsql 10. Keep the application a modular monolith; integration delivery runs in a separate worker.
- Keep domain and application rules in Core, independent of UI and EF Core. UI and HTTP APIs must share application scenarios. Do not introduce microservices, a separate SPA, or a required Node.js toolchain.
- Follow established C# conventions, use nullable reference types and async I/O, and pass cancellation tokens where appropriate. Create Blazor `DbContext` instances per operation using a factory, not per circuit.
- Use collection expressions and `GeneratedRegex` attributes.
- Use `System.Threading.Lock` for synchronization.
- Use statement bodies for single-expression methods. Use expression bodies for properties.
- Add documentation comments in Russian to all types, methods, and properties.
- Add Russian and English resources with each screen; Russian is the default. Keep currency in RUB regardless of UI language.
- Use latest stable versions of added NuGet packages.

## Safety and correctness

- Enforce tenant authorization and data isolation server-side; never trust a client-supplied business or user identity. The customer account may query only that user's bookings across businesses.
- Restrict the `0000` phone code to explicitly enabled demo mode. Do not commit secrets or log phone numbers and verification codes; protect state-changing browser requests against CSRF.
- Preserve booking atomicity and concurrency guarantees: use `[start, end)` intervals and PostgreSQL exclusion constraints, not availability checks alone. Store instants in UTC and interpret schedules and tariffs in the business time zone.
- Calculate prices using `decimal`, the category selected by total duration, and the plan's rounding and snapshot rules. Never substitute a zero price for an uncovered tariff.
- When integrations are implemented, persist booking changes and outgoing events in one transaction. Use at-least-once outbox delivery and atomic inbox deduplication; do not assume exactly-once delivery.

## Verification and delivery

- Add tests with each stage: xUnit for domain rules, real PostgreSQL via Testcontainers for persistence, concurrency, and isolation, and Playwright for key browser flows. Do not substitute EF InMemory for PostgreSQL integration tests.
- Never change previously added tests if they begin to fail after changes are made. Fix changes to make them pass. If tests become out-of-date, ask to update them, suggest updates, but never update them without approval.
- Keep each delivered baseline runnable with Docker Compose, migrations, idempotent demo data, and passing regression checks. Do not present future-stage functionality as complete.
- Document actual setup and verification commands as they become available; report checks not run and why.