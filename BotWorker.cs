namespace TouristAgentBot;

public sealed class BotWorker : BackgroundService
{
    private readonly TelegramApiClient _telegram;
    private readonly GigaChatClient _giga;
    private readonly HotelSearchService _hotels;
    private readonly TripEconomicsService _economics;
    private readonly ILogger<BotWorker> _logger;
    private readonly HashSet<long> _processedUpdates = [];
    private readonly Dictionary<long, string> _conversationContext = [];
    private readonly Dictionary<long, HotelSearchState> _hotelSearches = [];
    private long _offset;

    public BotWorker(TelegramApiClient telegram, GigaChatClient giga, HotelSearchService hotels, TripEconomicsService economics, ILogger<BotWorker> logger)
        => (_telegram, _giga, _hotels, _economics, _logger) = (telegram, giga, hotels, economics, logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("TouristAgentBot started");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var updates = await _telegram.GetUpdatesAsync(_offset, stoppingToken);
                foreach (var update in updates)
                {
                    // Advance before processing so a failed request cannot replay the same update forever.
                    _offset = Math.Max(_offset, update.UpdateId + 1);
                    if (!_processedUpdates.Add(update.UpdateId)) continue;
                    if (update.Message?.Text is not { Length: > 0 } text) continue;
                    var chatId = update.Message.Chat.Id;
                    if (text.Trim().Split(' ')[0].Split('@')[0].Equals("/start", StringComparison.OrdinalIgnoreCase))
                    {
                        _conversationContext.Remove(chatId);
                        _hotelSearches.Remove(chatId);
                        var welcome = "Здравствуйте! Я туристический бот по Северной Осетии. Напишите запрос о маршруте в регионе, а для расчёта экономики укажите расходы: проживание, гид, транспорт, питание, активности и желаемую наценку.";
                        var welcomePhoto = FindWelcomePhoto();
                        if (welcomePhoto is not null)
                            await _telegram.SendPhotoAsync(chatId, welcomePhoto, welcome, stoppingToken);
                        else
                            await _telegram.SendMessageAsync(chatId, welcome, stoppingToken);
                        continue;
                    }

                    var requestedLocation = FindNorthOssetiaLocation(text);
                    var lowerText = text.ToLowerInvariant();
                    if (IsHotelRequest(lowerText) && requestedLocation is not null)
                    {
                        var dates = ExtractDates(text);
                        var guests = ExtractGuests(text);
                        if (dates.Count < 2 || guests is null)
                        {
                            _hotelSearches[chatId] = new HotelSearchState(requestedLocation, dates.ElementAtOrDefault(0),
                                dates.ElementAtOrDefault(1), guests);
                            await _telegram.SendMessageAsync(chatId,
                                $"Сохранено: отели в {requestedLocation}. Укажите даты заезда и выезда в формате ДД.MM.ГГГГ — ДД.MM.ГГГГ и количество гостей, например: «12.06.2026 — 15.06.2026, 2 взрослых».",
                                stoppingToken);
                            continue;
                        }

                        await _telegram.SendMessageAsync(chatId, "AI анализирует сайты и управляет браузером для поиска актуальных вариантов размещения…", stoppingToken);
                        var liveResults = await _hotels.SearchAsync(requestedLocation, dates[0], dates[1], guests.Value, stoppingToken);
                        await _telegram.SendMessageAsync(chatId, liveResults, stoppingToken);
                        _conversationContext[chatId] = $"Предыдущий запрос: {text}\nПредыдущий ответ live-поиска отелей по месту {requestedLocation}: {liveResults}\nИспользуй найденные реальные цены и источники при расчёте стоимости тура.";
                        continue;
                    }

                    if (_hotelSearches.TryGetValue(chatId, out var pendingHotelSearch))
                    {
                        var dates = ExtractDates(text);
                        var guests = ExtractGuests(text) ?? pendingHotelSearch.Guests;
                        var checkIn = dates.Count > 0 ? dates[0] : pendingHotelSearch.CheckIn;
                        var checkOut = dates.Count > 1 ? dates[1] : pendingHotelSearch.CheckOut;
                        if (checkIn is null || checkOut is null || guests is null)
                        {
                            await _telegram.SendMessageAsync(chatId,
                                $"Продолжаем поиск в {pendingHotelSearch.Location}. Сообщите недостающие данные: даты заезда и выезда ДД.MM.ГГГГ — ДД.MM.ГГГГ и количество взрослых.",
                                stoppingToken);
                            _hotelSearches[chatId] = pendingHotelSearch with { CheckIn = checkIn, CheckOut = checkOut, Guests = guests };
                            continue;
                        }

                        await _telegram.SendMessageAsync(chatId, "AI анализирует сайты и управляет браузером для поиска актуальных вариантов размещения…", stoppingToken);
                        var liveResults = await _hotels.SearchAsync(pendingHotelSearch.Location, checkIn.Value, checkOut.Value, guests.Value, stoppingToken);
                        await _telegram.SendMessageAsync(chatId, liveResults, stoppingToken);
                        _hotelSearches.Remove(chatId);
                        _conversationContext[chatId] = $"Предыдущий запрос отеля: {pendingHotelSearch.Location}\nПредыдущий ответ live-поиска отелей: {liveResults}\nИспользуй найденные реальные цены и источники при расчёте стоимости тура.";
                        continue;
                    }

                    var isContinuation = IsContinuation(text, _conversationContext.ContainsKey(chatId));
                    if (_conversationContext.TryGetValue(chatId, out var existingContext)
                        && existingContext.Contains("ждём название населённого пункта", StringComparison.Ordinal)
                        && !IsNorthOssetiaRequest(text))
                    {
                        await _telegram.SendMessageAsync(chatId,
                            "Продолжаем тот же запрос, но сначала нужен город или населённый пункт Северной Осетии. Например: Владикавказ, Алагир, Цей или Даргавс.",
                            stoppingToken);
                        continue;
                    }
                    var incompleteTopic = text.Trim().Trim('.', '!', '?').ToLowerInvariant()
                        is "отель" or "отели" or "гостиница" or "гостиницы" or "город";
                    var wantsRoute = WantsRoute(text);
                    if (incompleteTopic && !_conversationContext.ContainsKey(chatId))
                    {
                        _conversationContext[chatId] = $"Предыдущий запрос пользователя: {text}";
                        await _telegram.SendMessageAsync(chatId,
                            "Уточните название города или объекта в Северной Осетии. Например: «Отели во Владикавказе» или «Отели в Цее». Я сохраню тему запроса и дам варианты по регионам.",
                            stoppingToken);
                        continue;
                    }

                    if (FindNorthOssetiaLocation(text) is null
                        && IsNorthOssetiaRequest(text)
                        && (IsTourismTopic(text) || wantsRoute)
                        && !isContinuation)
                    {
                        _conversationContext[chatId] = $"Предыдущий запрос: {text}\nКонтекст: ждём название населённого пункта Северной Осетии";
                        await _telegram.SendMessageAsync(chatId,
                            "Запрос по Северной Осетии понятен, но не указан конкретный город или населённый пункт. Напишите, например: «Владикавказ», «Алагир», «Цей» или «Даргавс».",
                            stoppingToken);
                        continue;
                    }

                    var isOnTopic = IsTourismTopic(text) || isContinuation;
                    if (!IsNorthOssetiaRequest(text) && !isContinuation && isOnTopic)
                    {
                        _conversationContext[chatId] = $"Предыдущий запрос: {text}\nКонтекст: ждём название населённого пункта Северной Осетии";
                        await _telegram.SendMessageAsync(chatId,
                            "Запрос понятен. Уточните название города или населённого пункта Северной Осетии, чтобы я привязал ответ к конкретному месту. Например: Владикавказ, Алагир, Цей, Даргавс или Моздок.",
                            stoppingToken);
                        continue;
                    }

                    if (!IsNorthOssetiaRequest(text) && !isContinuation)
                    {
                        await _telegram.SendMessageAsync(chatId,
                            "Я отвечаю только на туристические запросы о Северной Осетии. Укажите тему и название города или населённого пункта региона.",
                            stoppingToken);
                        continue;
                    }

                    try
                    {
                        if (!isContinuation && TryBuildEconomicsAnswer(text, out var economicsAnswer))
                        {
                            await _telegram.SendMessageAsync(chatId, economicsAnswer, stoppingToken);
                            _conversationContext[chatId] = $"Предыдущий запрос: {text}\nПредыдущий ответ: {economicsAnswer}";
                            continue;
                        }

                        if (wantsRoute)
                            await _telegram.SendMessageAsync(chatId, "Составляю маршрут, пожалуйста, подождите…", stoppingToken);
                        var gigaRequest = isContinuation
                            ? $"Продолжи предыдущий разговор и ответь на уточнение: {text}"
                            : text;
                        var answer = await _giga.GenerateTripAsync(gigaRequest, stoppingToken,
                            isContinuation ? _conversationContext.GetValueOrDefault(chatId) : null);
                        await _telegram.SendMessageAsync(chatId, answer, stoppingToken);
                        _conversationContext[chatId] = $"Предыдущий запрос: {text}\nПредыдущий ответ: {answer}";
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "Failed to answer update {UpdateId}", update.UpdateId);
                        await _telegram.SendMessageAsync(chatId,
                            "Не удалось сформировать маршрут. Проверьте подключение и настройки GigaChat API, затем отправьте запрос ещё раз.",
                            stoppingToken);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Telegram polling failed; retrying in 5 seconds");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private static string? FindWelcomePhoto()
    {
        var candidates = new List<string?>
        {
            Path.Combine(Environment.CurrentDirectory, "pictures"),
            Path.Combine(AppContext.BaseDirectory, "pictures")
        };

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && directory is not null; i++, directory = directory.Parent)
            candidates.Add(directory.FullName is { } path ? Path.Combine(path, "pictures") : null);

        foreach (var folder in candidates.Where(folder => !string.IsNullOrWhiteSpace(folder)).Distinct())
        {
            var image = Directory.Exists(folder)
                ? Directory.GetFiles(folder!, "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(file => new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(
                        Path.GetExtension(file).ToLowerInvariant()))
                : null;
            if (image is not null) return image;
        }
        return null;
    }

    private sealed record HotelSearchState(string Location, DateOnly? CheckIn, DateOnly? CheckOut, int? Guests);

    private static List<DateOnly> ExtractDates(string text)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(text,
            @"(?<!\d)(\d{1,2})[./](\d{1,2})(?:[./](\d{4}))?(?!\d)");
        var result = new List<DateOnly>();
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            var year = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : DateTime.Today.Year;
            if (DateOnly.TryParseExact($"{match.Groups[1].Value}.{match.Groups[2].Value}.{year}", "d.M.yyyy",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
                result.Add(date);
        }
        return result;
    }

    private static int? ExtractGuests(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text,
            @"(\d{1,2})\s*(?:взросл|человек|гост)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var guests) ? guests : null;
    }

    private static bool IsHotelRequest(string lowerText)
        => lowerText.Contains("отел") || lowerText.Contains("гостиниц");

    private static bool WantsRoute(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("маршрут")
            || lower.Contains("план поезд")
            || lower.Contains("план тура")
            || lower.Contains("куда поехать")
            || lower.Contains("составь тур")
            || lower.Contains("составить тур");
    }

    private static bool IsTourismTopic(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("отел") || lower.Contains("гостиниц") || lower.Contains("мест")
            || lower.Contains("экскурс") || lower.Contains("тур") || lower.Contains("поезд")
            || lower.Contains("маршрут") || lower.Contains("стоим") || lower.Contains("прибыл")
            || lower.Contains("ресторан") || lower.Contains("кафе") || lower.Contains("интерес")
            || lower.Contains("достопримеч") || lower.Contains("активност");
    }

    private static string? FindNorthOssetiaLocation(string text)
    {
        var locations = new[] { "Владикавказ", "Алагир", "Ардон", "Беслан", "Моздок", "Даргавс", "Цей", "Фиагдон", "Куртат", "Дигора", "Эльхотово" };
        foreach (var location in locations)
            if (text.Contains(location, StringComparison.OrdinalIgnoreCase)) return location;
        return null;
    }

    private static bool IsContinuation(string text, bool hasContext)
    {
        if (!hasContext) return false;
        var normalized = text.Trim().Trim('.', '!', '?').ToLowerInvariant();
        if (normalized is "да" or "нет" or "подробнее" or "расскажи подробнее" or "ещё" or "еще"
            or "продолжи" or "покажи отели" or "отели" or "стоимость" or "рассчитай"
            or "расчет" or "расчёт" or "прибыль" or "конкуренты")
            return true;
        if (normalized.Contains("отел") || normalized.Contains("гостиниц")
            || normalized.Contains("город") || normalized.Contains("мест") || normalized.Contains("маршрут")
            || normalized.Contains("стоим") || normalized.Contains("прибыл")
            || normalized.Contains("конкурент"))
            return true;
        return IsNorthOssetiaRequest(normalized);
    }

    private static bool IsNorthOssetiaRequest(string text)
    {
        var normalized = text.ToLowerInvariant();
        return normalized.Contains("северн") && normalized.Contains("осет")
            || normalized.Contains("осетия")
            || normalized.Contains("осетии")
            || normalized.Contains("рсо")
            || normalized.Contains("алани")
            || normalized.Contains("владикавказ")
            || normalized.Contains("даргавс")
            || normalized.Contains("цее")
            || normalized.Contains("цей")
            || normalized.Contains("фиагдон")
            || normalized.Contains("куртат")
            || normalized.Contains("алагир")
            || normalized.Contains("ардон")
            || normalized.Contains("беслан")
            || normalized.Contains("моздок");
    }

    private bool TryBuildEconomicsAnswer(string text, out string answer)
    {
        answer = "";
        var normalized = text.ToLowerInvariant();
        var isEconomicsRequest = normalized.Contains("себестоим")
            || normalized.Contains("расход")
            || normalized.Contains("окупаем")
            || normalized.Contains("прибыл")
            || normalized.Contains("наценк")
            || normalized.Contains("экономик");
        if (!isEconomicsRequest) return false;

        var hotels = ExtractAmount(text, "проживан|отел|гостиниц");
        var guides = ExtractAmount(text, "гид|экскурс");
        var transport = ExtractAmount(text, "транспорт|трансфер|проезд");
        var meals = ExtractAmount(text, "питан|еда");
        var activities = ExtractAmount(text, "активност|мероприяти");
        var markup = ExtractAmount(text, "наценк") ?? 20m;
        var targetProfit = ExtractAmount(text, "желаем.*прибыл|целев.*прибыл|прибыл");

        if (hotels is null && guides is null && transport is null && meals is null && activities is null)
        {
            answer = "Для расчёта укажите суммы расходов: проживание, гид, транспорт, питание и активности (например: «Северная Осетия: себестоимость — проживание 10000, гид 3000, транспорт 5000, питание 2000, активности 1500, наценка 20%»).";
            return true;
        }

        var result = _economics.Calculate(
            hotels ?? 0m,
            guides ?? 0m,
            transport ?? 0m,
            meals ?? 0m,
            activities ?? 0m,
            targetProfit is null ? markup : 0m);

        var cost = result.Cost;
        if (targetProfit is not null && cost > 0)
        {
            var requiredMarkup = targetProfit.Value / cost * 100m;
            var target = _economics.Calculate(hotels ?? 0m, guides ?? 0m, transport ?? 0m, meals ?? 0m, activities ?? 0m, requiredMarkup);
            var margin = _economics.CalculateMargin(cost, target.Price);
            answer = $"Себестоимость тура: {cost:N2} ₽.\nЖелаемая прибыль компании: {targetProfit.Value:N2} ₽.\nРасчётная цена продажи: {target.Price:N2} ₽.\nНаценка к себестоимости: {requiredMarkup:N2}%.\nФактическая маржа компании: {margin.MarginPercent:N2}%.\nРассчитанная прибыль: {margin.Profit:N2} ₽.";
            return true;
        }

        var marginForMarkup = _economics.CalculateMargin(cost, result.Price);
        var marginExamples = new[] { 15m, 20m, 25m, 30m }
            .Select(percent =>
            {
                var calculated = _economics.CalculateForMargin(cost, percent);
                return $"{percent:N0}% маржи: цена {calculated.Price:N2} ₽, прибыль {calculated.Profit:N2} ₽";
            });
        answer = $"Себестоимость тура: {cost:N2} ₽.\nМинимальная цена для окупаемости: {cost:N2} ₽.\nПри указанной наценке {markup:N2}% цена продажи: {result.Price:N2} ₽.\nПрибыль компании: {marginForMarkup.Profit:N2} ₽.\nРасчётная маржа: {marginForMarkup.MarginPercent:N2}%.\nВарианты для планирования:\n{string.Join("\n", marginExamples)}.";
        return true;
    }

    private static decimal? ExtractAmount(string text, string keywordPattern)
    {
        var pattern = $@"(?is)(?:{keywordPattern})[^\d]{{0,35}}(\d[\d\s]*(?:[,.]\d+)?)";
        var match = System.Text.RegularExpressions.Regex.Match(text, pattern);
        if (!match.Success) return null;
        var number = match.Groups[1].Value.Replace(" ", "").Replace(',', '.');
        if (number.Contains('.') && number.Split('.')[0].Length > 3)
            number = number.Replace(".", "");
        return decimal.TryParse(number, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
