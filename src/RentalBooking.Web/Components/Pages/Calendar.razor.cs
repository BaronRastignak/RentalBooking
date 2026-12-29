using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using RentalBooking.Core;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Pricing;

namespace RentalBooking.Web.Components.Pages;

/// <summary>Загружает календарь компании и выполняет администраторские операции над бронированиями.</summary>
public partial class Calendar : IAsyncDisposable
{
    /// <summary>Возвращает или задаёт идентификатор компании из маршрута.</summary>
    [Parameter]
    public Guid BusinessId { get; set; }

    /// <summary>Хранит активные залы компании.</summary>
    private readonly List<RoomSummary> _rooms = [];

    /// <summary>Хранит состояние фильтров залов.</summary>
    private readonly List<RoomFilter> _roomFilters = [];

    /// <summary>Хранит бронирования текущего календарного диапазона.</summary>
    private readonly List<BookingCalendarItem> _bookings = [];

    /// <summary>Возвращает или задаёт компанию, для которой отображается календарь.</summary>
    private BusinessSummary? _business;

    /// <summary>Возвращает или задаёт часовой пояс компании.</summary>
    private TimeZoneInfo? _timeZone;

    /// <summary>Возвращает или задаёт модель формы создания или переноса бронирования.</summary>
    private CalendarEditor _editor = new();

    /// <summary>Возвращает или задаёт рассчитанную сумму, показанную администратору до фиксации.</summary>
    private PriceQuote? _priceQuote;

    /// <summary>Хранит параметры формы, для которых было рассчитано текущее предложение.</summary>
    private QuoteDraft? _quotedDraft;

    /// <summary>Возвращает или задаёт текущую локальную дату начала календаря.</summary>
    private DateOnly _fromDate;

    /// <summary>Возвращает или задаёт видимую длительность календаря: один или семь дней.</summary>
    private int _days = 7;

    /// <summary>Возвращает или задаёт идентификатор редактируемой брони либо <see langword="null"/> при создании.</summary>
    private Guid? _editingBookingId;

    /// <summary>Возвращает или задаёт признак отображения редактора бронирования.</summary>
    private bool _showEditor;

    /// <summary>Возвращает или задаёт признак наличия прав администратора для выбранной компании.</summary>
    private bool _isAdministrator;

    /// <summary>Возвращает или задаёт код локализуемой ошибки.</summary>
    private string? _error;

    /// <summary>Хранит идентификатор пользователя из аутентифицированного серверного principal.</summary>
    private Guid _userId;

    /// <summary>Ограничивает фоновое обновление календаря сроком жизни компонента.</summary>
    private CancellationTokenSource? _refreshCancellation;

    /// <summary>Хранит фоновую задачу периодического обновления календаря.</summary>
    private Task? _refreshTask;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        var state = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        if (!Guid.TryParse(state.User.FindFirstValue(ClaimTypes.NameIdentifier), out _userId))
        {
            NavigationManager.NavigateTo("/login", forceLoad: true);
            return;
        }

        try
        {
            IReadOnlyList<BusinessSummary> businesses = await BusinessManagement.GetBusinessesAsync(_userId);
            _business = businesses.SingleOrDefault(business => business.Id == BusinessId);
            if (_business is null)
            {
                return;
            }

            _timeZone = TimeZoneInfo.FindSystemTimeZoneById(_business.TimeZoneId);
            var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _timeZone).DateTime;
            _fromDate = StartOfWeek(DateOnly.FromDateTime(localNow));
            _rooms.AddRange(await BusinessManagement.GetRoomsAsync(_userId, BusinessId));
            _roomFilters.AddRange(_rooms.Select(room => new RoomFilter(room.Id, room.Name)));
            _isAdministrator = true;
            await RefreshCalendarAsync();

            _refreshCancellation = new CancellationTokenSource();
            _refreshTask = RefreshLoopAsync(_refreshCancellation.Token);
        }
        catch (BusinessAccessDeniedException)
        {
            _isAdministrator = false;
        }
    }

    /// <summary>Переключает календарь между дневным и недельным диапазоном.</summary>
    /// <param name="days">Количество дней для отображения.</param>
    private async Task SetPeriodAsync(int days)
    {
        _days = days is 1 or 7 ? days : 7;
        await RefreshCalendarAsync();
    }

    /// <summary>Сдвигает локальный диапазон календаря на заданное количество дней.</summary>
    /// <param name="days">Количество дней сдвига.</param>
    private async Task ChangePeriodAsync(int days)
    {
        _fromDate = _fromDate.AddDays(days);
        await RefreshCalendarAsync();
    }

    /// <summary>Обновляет календарь с учётом выбранных залов и текущей даты.</summary>
    private Task RefreshCalendarAsync() => RefreshCalendarCoreAsync(CancellationToken.None);

    /// <summary>Загружает данные текущего диапазона из серверного сценария бронирования.</summary>
    /// <param name="cancellationToken">Токен отмены фонового обновления или запроса компонента.</param>
    private async Task RefreshCalendarCoreAsync(CancellationToken cancellationToken)
    {
        if (!_isAdministrator || _business is null)
        {
            return;
        }

        try
        {
            IReadOnlyCollection<Guid>? selectedRoomIds = _roomFilters.All(filter => filter.IsEnabled)
                ? null
                : [.. _roomFilters.Where(filter => filter.IsEnabled).Select(filter => filter.RoomId)];
            IReadOnlyList<BookingCalendarItem> bookings = await Bookings.GetCalendarAsync(
                _userId,
                BusinessId,
                _fromDate,
                _days,
                selectedRoomIds,
                cancellationToken);
            _bookings.Clear();
            _bookings.AddRange(bookings);
        }
        catch (BusinessAccessDeniedException)
        {
            _isAdministrator = false;
            _error = "businesses.accessDenied";
        }
    }

    /// <summary>Открывает форму новой брони для выбранных зала и локального дня.</summary>
    /// <param name="roomId">Идентификатор выбранного зала.</param>
    /// <param name="date">Локальная дата компании.</param>
    private void BeginCreate(Guid roomId, DateOnly date)
    {
        _editingBookingId = null;
        _priceQuote = null;
        _quotedDraft = null;
        _editor = new CalendarEditor
        {
            RoomId = roomId,
            LocalStart = date.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Unspecified),
            LocalEnd = date.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Unspecified),
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        _showEditor = true;
        _error = null;
    }

    /// <summary>Открывает форму переноса брони, сохраняя актуальную версию и UTC-смещения.</summary>
    /// <param name="booking">Бронь, выбранная в календаре.</param>
    private void BeginMove(BookingCalendarItem booking)
    {
        var localStart = TimeZoneInfo.ConvertTime(booking.StartUtc, _timeZone!);
        var localEnd = TimeZoneInfo.ConvertTime(booking.EndUtc, _timeZone!);
        _editingBookingId = booking.Id;
        _priceQuote = null;
        _quotedDraft = null;
        _editor = new CalendarEditor
        {
            ClientName = booking.ClientName,
            RoomId = booking.RoomId,
            LocalStart = localStart.DateTime,
            LocalEnd = localEnd.DateTime,
            StartOffsetText = localStart.Offset.ToString("c", CultureInfo.InvariantCulture),
            EndOffsetText = localEnd.Offset.ToString("c", CultureInfo.InvariantCulture),
            ExpectedVersion = booking.Version,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        _showEditor = true;
        _error = null;
    }

    /// <summary>Рассчитывает актуальное предложение для текущих параметров формы.</summary>
    private async Task PreviewQuoteAsync()
    {
        _error = null;
        try
        {
            var localStart = _editor.LocalStart ?? throw new DomainValidationException("booking.localDateTimeInvalid");
            var localEnd = _editor.LocalEnd ?? throw new DomainValidationException("booking.localDateTimeInvalid");
            if (_editor.RoomId == Guid.Empty)
            {
                throw new DomainValidationException("booking.roomInactive");
            }

            var range = BookingTimeRules.ResolveRange(
                localStart,
                localEnd,
                GetSelectedOffset(localStart, _editor.StartOffsetText),
                GetSelectedOffset(localEnd, _editor.EndOffsetText),
                _timeZone!);
            _priceQuote = await Pricing.GetQuoteAsync(
                _userId,
                BusinessId,
                _editor.RoomId,
                range.StartUtc,
                range.EndUtc);
            _quotedDraft = CurrentQuoteDraft();
        }
        catch (DomainValidationException exception)
        {
            _priceQuote = null;
            _quotedDraft = null;
            _error = exception.Code;
        }
        catch (PricingValidationException exception)
        {
            _priceQuote = null;
            _quotedDraft = null;
            _error = exception.Code;
        }
        catch (BusinessAccessDeniedException)
        {
            _isAdministrator = false;
            _error = "businesses.accessDenied";
        }
    }

    /// <summary>Сохраняет новую бронь или переносит выбранную бронь с проверкой серверных правил и цены.</summary>
    private async Task SaveBookingAsync()
    {
        _error = null;
        try
        {
            if (!IsQuoteCurrent() || _priceQuote is null)
            {
                _error = "pricing.quoteRequired";
                return;
            }

            var localStart = _editor.LocalStart ?? throw new DomainValidationException("booking.localDateTimeInvalid");
            var localEnd = _editor.LocalEnd ?? throw new DomainValidationException("booking.localDateTimeInvalid");
            var startOffset = GetSelectedOffset(_editor.LocalStart, _editor.StartOffsetText);
            var endOffset = GetSelectedOffset(_editor.LocalEnd, _editor.EndOffsetText);
            if (_editor.RoomId == Guid.Empty)
            {
                throw new DomainValidationException("booking.roomInactive");
            }

            if (_editingBookingId is null)
            {
                var command = new CreateBookingCommand(
                    BusinessId,
                    _editor.RoomId,
                    _editor.ClientName,
                    localStart,
                    localEnd,
                    startOffset,
                    endOffset,
                    _editor.IdempotencyKey,
                    _priceQuote.TariffVersion);
                await Bookings.CreateAsync(_userId, command);
            }
            else
            {
                var command = new MoveBookingCommand(
                    BusinessId,
                    _editingBookingId.Value,
                    _editor.RoomId,
                    localStart,
                    localEnd,
                    startOffset,
                    endOffset,
                    _editor.ExpectedVersion,
                    _priceQuote.TariffVersion);
                await Bookings.MoveAsync(_userId, command);
            }

            _showEditor = false;
            _priceQuote = null;
            _quotedDraft = null;
            await RefreshCalendarAsync();
        }
        catch (PriceConfirmationRequiredException exception)
        {
            _priceQuote = exception.Quote;
            _quotedDraft = CurrentQuoteDraft();
            _error = "pricing.priceChanged";
        }
        catch (DomainValidationException exception)
        {
            _error = exception.Code;
        }
        catch (BookingConflictException exception)
        {
            _error = exception.Code;
        }
        catch (PricingValidationException exception)
        {
            _priceQuote = null;
            _quotedDraft = null;
            _error = exception.Code;
        }
        catch (BusinessAccessDeniedException)
        {
            _isAdministrator = false;
            _error = "businesses.accessDenied";
        }
    }

    /// <summary>Отменяет бронь, используя версию, показанную администратору в календаре.</summary>
    /// <param name="booking">Бронь, которую необходимо отменить.</param>
    private async Task CancelBookingAsync(BookingCalendarItem booking)
    {
        _error = null;
        try
        {
            await Bookings.CancelAsync(_userId, new CancelBookingCommand(BusinessId, booking.Id, booking.Version));
            await RefreshCalendarAsync();
        }
        catch (BookingConflictException exception)
        {
            _error = exception.Code;
        }
        catch (BusinessAccessDeniedException)
        {
            _isAdministrator = false;
            _error = "businesses.accessDenied";
        }
    }

    /// <summary>Закрывает форму и сбрасывает состояние выбранной брони.</summary>
    private void CloseEditor()
    {
        _showEditor = false;
        _editingBookingId = null;
        _priceQuote = null;
        _quotedDraft = null;
    }

    /// <summary>Проверяет, что предложение соответствует всем влияющим на цену полям формы.</summary>
    /// <returns><see langword="true"/>, если рассчитанное предложение остаётся актуальным.</returns>
    private bool IsQuoteCurrent()
    {
        return _priceQuote is not null && _quotedDraft == CurrentQuoteDraft();
    }

    /// <summary>Возвращает актуальное состояние текущего интервала бронирования, влияющее на ставку.</summary>
    /// <returns>Параметры, влияющие на расчёт ставки.</returns>
    private QuoteDraft CurrentQuoteDraft()
    {
        return new QuoteDraft(
            _editor.RoomId,
            _editor.LocalStart,
            _editor.LocalEnd,
            _editor.StartOffsetText,
            _editor.EndOffsetText);
    }

    /// <summary>Форматирует сумму с фиксированной валютой российского рубля.</summary>
    /// <param name="amount">Сумма в рублях.</param>
    /// <returns>Сумма с двумя десятичными знаками.</returns>
    private static string FormatPrice(decimal amount)
    {
        return amount.ToString("N2", CultureInfo.CurrentCulture);
    }

    /// <summary>Форматирует локальный интервал, ставку и сумму одного сегмента предложения.</summary>
    /// <param name="segment">Сегмент актуального предложения.</param>
    /// <returns>Строка для отображения администратору.</returns>
    private string FormatPriceSegment(PriceSegment segment)
    {
        var start = TimeZoneInfo.ConvertTime(segment.StartUtc, _timeZone!);
        var end = TimeZoneInfo.ConvertTime(segment.EndUtc, _timeZone!);
        return $"{start:dd.MM HH:mm}–{end:dd.MM HH:mm} · {FormatPrice(segment.HourlyRate)} ₽/ч · {FormatPrice(segment.Amount)} ₽";
    }

    /// <summary>Возвращает даты, попадающие в видимый дневной или недельный диапазон.</summary>
    /// <returns>Даты в часовом поясе компании.</returns>
    private IReadOnlyList<DateOnly> VisibleDates() =>
        [.. Enumerable.Range(0, _days).Select(offset => _fromDate.AddDays(offset))];

    /// <summary>Возвращает активные залы, не скрытые фильтром текущего календаря.</summary>
    /// <returns>Залы, отображаемые строками календаря.</returns>
    private IEnumerable<RoomSummary> VisibleRooms()
    {
        HashSet<Guid> visibleRoomIds = [.. _roomFilters.Where(filter => filter.IsEnabled).Select(filter => filter.RoomId)];
        return _rooms.Where(room => visibleRoomIds.Contains(room.Id));
    }

    /// <summary>Возвращает все брони зала, пересекающие локальный день.</summary>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="date">Локальная дата отображения.</param>
    /// <returns>Брони дня в порядке начала UTC-интервала.</returns>
    private IEnumerable<BookingCalendarItem> BookingsForDay(Guid roomId, DateOnly date)
    {
        var startUtc = BookingTimeRules.GetDateStartUtc(date, _timeZone!);
        var endUtc = BookingTimeRules.GetDateStartUtc(date.AddDays(1), _timeZone!);
        return _bookings
            .Where(booking => booking.RoomId == roomId && booking.StartUtc < endUtc && booking.EndUtc > startUtc)
            .OrderBy(booking => booking.StartUtc);
    }

    /// <summary>Форматирует локальный диапазон брони в часовом поясе компании.</summary>
    /// <param name="booking">Бронь календаря.</param>
    /// <returns>Текстовый диапазон времени.</returns>
    private string FormatBookingTime(BookingCalendarItem booking)
    {
        var start = TimeZoneInfo.ConvertTime(booking.StartUtc, _timeZone!);
        var end = TimeZoneInfo.ConvertTime(booking.EndUtc, _timeZone!);
        return $"{start:HH:mm}–{end:HH:mm}";
    }

    /// <summary>Форматирует одну дату согласно выбранной культуре интерфейса.</summary>
    /// <param name="date">Дата в часовом поясе компании.</param>
    /// <returns>Локализованное название даты.</returns>
    private static string FormatDate(DateOnly date) => date.ToString("ddd, d MMM", CultureInfo.CurrentCulture);

    /// <summary>Форматирует границы видимого периода.</summary>
    /// <returns>Заголовок локального календарного периода.</returns>
    private string FormatPeriod() => _days == 1
        ? _fromDate.ToString("D", CultureInfo.CurrentCulture)
        : $"{_fromDate.ToString("d MMM", CultureInfo.CurrentCulture)} – {_fromDate.AddDays(6).ToString("d MMM yyyy", CultureInfo.CurrentCulture)}";

    /// <summary>Возвращает допустимые варианты смещения для неоднозначного локального значения.</summary>
    /// <param name="value">Текст даты и времени из HTML-поля.</param>
    /// <returns>Список вариантов смещения; пустой список для обычного времени.</returns>
    private IReadOnlyList<UtcOffsetOption> GetOffsetChoices(DateTime? value)
    {
        if (_timeZone is null || value is not { Kind: DateTimeKind.Unspecified } local || !_timeZone.IsAmbiguousTime(local))
        {
            return [];
        }

        return
        [
            .. _timeZone.GetAmbiguousTimeOffsets(local)
                .OrderDescending()
                .Select(offset => new UtcOffsetOption(offset.ToString("c", CultureInfo.InvariantCulture), FormatOffset(offset)))
        ];
    }

    /// <summary>Преобразует выбранное смещение только для неоднозначного локального времени.</summary>
    /// <param name="localText">Текст локального времени.</param>
    /// <param name="offsetText">Текст выбранного UTC-смещения.</param>
    /// <returns>Выбранное UTC-смещение или <see langword="null"/>.</returns>
    private TimeSpan? GetSelectedOffset(DateTime? local, string offsetText)
    {
        if (_timeZone is null || local is not { Kind: DateTimeKind.Unspecified } || !_timeZone.IsAmbiguousTime(local.Value))
        {
            return null;
        }

        if (TimeSpan.TryParseExact(offsetText, "c", CultureInfo.InvariantCulture, out var offset))
        {
            return offset;
        }

        return null;
    }

    /// <summary>Форматирует числовое UTC-смещение для выбора при повторяющемся времени.</summary>
    /// <param name="offset">Смещение от UTC.</param>
    /// <returns>Подписанное значение смещения.</returns>
    private static string FormatOffset(TimeSpan offset)
    {
        var minutes = (int) offset.TotalMinutes;
        var magnitude = Math.Abs(minutes);
        return $"UTC{(minutes < 0 ? "-" : "+")}{magnitude / 60:00}:{magnitude % 60:00}";
    }


    /// <summary>Возвращает понедельник недели, содержащей указанную локальную дату.</summary>
    /// <param name="date">Локальная дата компании.</param>
    /// <returns>Дата начала недели.</returns>
    private static DateOnly StartOfWeek(DateOnly date) => date.AddDays(-(((int) date.DayOfWeek + 6) % 7));

    /// <summary>Периодически перечитывает видимый календарь, пока существует компонент.</summary>
    /// <param name="cancellationToken">Токен остановки фонового обновления.</param>
    private async Task RefreshLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await InvokeAsync(async () =>
                {
                    await RefreshCalendarCoreAsync(cancellationToken);
                    StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_refreshCancellation is null)
        {
            return;
        }

        await _refreshCancellation.CancelAsync();
        if (_refreshTask is not null)
        {
            await _refreshTask;
        }

        _refreshCancellation.Dispose();
    }

    /// <summary>Хранит выбранный статус фильтра для одного зала.</summary>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="name">Название зала.</param>
    private sealed class RoomFilter(Guid roomId, string name)
    {
        /// <summary>Возвращает идентификатор фильтруемого зала.</summary>
        public Guid RoomId { get; } = roomId;

        /// <summary>Возвращает название фильтруемого зала.</summary>
        public string Name { get; } = name;

        /// <summary>Показывает, включён ли зал в календарь.</summary>
        public bool IsEnabled { get; set; } = true;
    }

    /// <summary>Содержит данные формы бронирования, включая версию при переносе.</summary>
    private sealed class CalendarEditor
    {
        /// <summary>Возвращает или задаёт имя клиента.</summary>
        [Required, StringLength(160, MinimumLength = 1)]
        public string ClientName { get; set; } = string.Empty;

        /// <summary>Возвращает или задаёт целевой зал.</summary>
        public Guid RoomId { get; set; }

        /// <summary>Возвращает или задаёт локальное начало бронирования в форме.</summary>
        [Required]
        public DateTime? LocalStart { get; set; }

        /// <summary>Возвращает или задаёт локальный конец бронирования в форме.</summary>
        [Required]
        public DateTime? LocalEnd { get; set; }

        /// <summary>Возвращает или задаёт выбранное смещение начала неоднозначного локального времени.</summary>
        public string StartOffsetText { get; set; } = string.Empty;

        /// <summary>Возвращает или задаёт выбранное смещение конца неоднозначного локального времени.</summary>
        public string EndOffsetText { get; set; } = string.Empty;

        /// <summary>Возвращает или задаёт версию брони, показанную перед переносом.</summary>
        public long ExpectedVersion { get; set; }

        /// <summary>Возвращает или задаёт уникальный ключ запроса создания.</summary>
        public string IdempotencyKey { get; set; } = string.Empty;
    }

    /// <summary>Хранит значение UTC-смещения и его отображаемую подпись.</summary>
    /// <param name="Value">Значение смещения для отправки форме.</param>
    /// <param name="Label">Локализуемая числовая подпись смещения.</param>
    private sealed record UtcOffsetOption(string Value, string Label);

    /// <summary>Хранит параметры интервала, использованные для получения предложения цены.</summary>
    /// <param name="RoomId">Идентификатор выбранного зала.</param>
    /// <param name="LocalStart">Локальное начало бронирования.</param>
    /// <param name="LocalEnd">Локальное окончание бронирования.</param>
    /// <param name="StartOffsetText">Выбранное смещение начала неоднозначного времени.</param>
    /// <param name="EndOffsetText">Выбранное смещение окончания неоднозначного времени.</param>
    private sealed record QuoteDraft(
        Guid RoomId,
        DateTime? LocalStart,
        DateTime? LocalEnd,
        string StartOffsetText,
        string EndOffsetText);
}