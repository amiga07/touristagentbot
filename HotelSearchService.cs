using Microsoft.Playwright;
using System.Text.Json;
using System.Text;

namespace TouristAgentBot;

public sealed class HotelSearchService
{
    private readonly ILogger<HotelSearchService> _logger;
    private readonly GigaChatClient _giga;

    public HotelSearchService(ILogger<HotelSearchService> logger, GigaChatClient giga)
    {
        _logger = logger;
        _giga = giga;
    }

    public async Task<string> SearchAsync(string location, DateOnly checkIn, DateOnly checkOut, int guests, CancellationToken ct)
    {
        using var overallTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overallTimeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Timeout = 30_000
            });
            await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "ru-RU",
                IgnoreHTTPSErrors = true,
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136 Safari/537.36"
            });
            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(15_000);

            var goal = $"Найди реальные актуальные варианты размещения в населённом пункте «{location}», Северная Осетия, на даты заезда {checkIn:dd.MM.yyyy} — выезда {checkOut:dd.MM.yyyy}, гостей: {guests}. Сам выбери сайты, заполнение и действия. Собери до 10 вариантов с названием, общей или ночной ценой, условиями проживания и прямой ссылкой на источник; проверь, что цена относится к указанным датам.";
            var history = new StringBuilder();
            const int maxActions = 12;
            string? finishJson = null;

            for (var step = 1; step <= maxActions; step++)
            {
                overallTimeout.Token.ThrowIfCancellationRequested();
                var snapshot = await CaptureSnapshotAsync(page);
                history.AppendLine($"Шаг {step}. Наблюдение браузера:\n{snapshot}");
                if (history.Length > 20_000)
                    history.Remove(0, history.Length - 20_000);

                var answer = await _giga.BrowserAgentStepAsync(goal, history.ToString(), overallTimeout.Token);
                using var action = ParseAction(answer);
                var actionRoot = action.RootElement;
                var actionName = actionRoot.TryGetProperty("action", out var actionProperty)
                    ? actionProperty.GetString()?.Trim().ToLowerInvariant()
                    : null;

                if (actionName == "finish")
                {
                    finishJson = answer;
                    break;
                }

                var result = await ExecuteActionAsync(page, actionRoot, overallTimeout.Token);
                history.AppendLine($"Команда нейросети: {actionName}; результат: {result}");
            }

            if (finishJson is null)
                finishJson = """{"action":"finish","summary":"Лимит действий браузерного агента исчерпан.","hotels":[]}""";
            return FormatSearchResult(location, checkIn, checkOut, guests, finishJson);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return "Live-поиск отелей превысил лимит времени. Попробуйте повторить запрос позже или сузить место.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI browser hotel search failed");
            return "Не удалось запустить или завершить live-поиск отелей. Проверьте установку Chromium и повторите запрос.";
        }
    }

    private static JsonDocument ParseAction(string answer)
    {
        var json = answer.Trim();
        if (json.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = json.IndexOf('\n');
            if (firstNewLine >= 0) json = json[(firstNewLine + 1)..];
            var fence = json.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) json = json[..fence];
        }

        var start = json.IndexOf('{');
        var end = json.LastIndexOf('}');
        if (start >= 0 && end > start)
            json = json[start..(end + 1)];

        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("""{"action":"finish","summary":"Нейросеть вернула ответ вне JSON-формата.","hotels":[]}""");
        }
    }

    private static async Task<string> CaptureSnapshotAsync(IPage page)
    {
        const string script = """
            async () => {
              document.querySelectorAll('[data-tourist-agent-index]').forEach(el => el.removeAttribute('data-tourist-agent-index'));
              const elements = Array.from(document.querySelectorAll('a[href],button,input,textarea,select,[role="button"],[role="link"],[tabindex]:not([tabindex="-1"])'))
                .filter(el => {
                  const style = getComputedStyle(el);
                  const rect = el.getBoundingClientRect();
                  return style.display !== 'none' && style.visibility !== 'hidden' && rect.width > 2 && rect.height > 2;
                })
                .slice(0, 60);
              const items = elements.map((el, index) => {
                el.setAttribute('data-tourist-agent-index', String(index));
                const text = (el.innerText || el.value || el.placeholder || el.getAttribute('aria-label') || '').replace(/\s+/g,' ').trim();
                return { index, tag: el.tagName.toLowerCase(), text: text.slice(0,180), href: el.href || el.getAttribute('href') || '', type: el.type || '' };
              });
              return JSON.stringify({
                title: document.title,
                url: location.href,
                text: (document.body?.innerText || '').replace(/\s+/g,' ').trim().slice(0,12000),
                elements: items
              });
            }
        """;
        try
        {
            var json = await page.EvaluateAsync<string>(script);
            using var snapshot = JsonDocument.Parse(json);
            var root = snapshot.RootElement;
            var output = new StringBuilder();
            output.AppendLine($"URL: {root.GetProperty("url").GetString()}");
            output.AppendLine($"Заголовок: {root.GetProperty("title").GetString()}");
            output.AppendLine("Элементы:");
            foreach (var element in root.GetProperty("elements").EnumerateArray())
            {
                var index = element.GetProperty("index").GetInt32();
                var tag = element.GetProperty("tag").GetString();
                var text = element.GetProperty("text").GetString();
                var href = element.GetProperty("href").GetString();
                var type = element.GetProperty("type").GetString();
                output.Append(index).Append(") ").Append(tag);
                if (!string.IsNullOrWhiteSpace(type)) output.Append('[').Append(type).Append(']');
                if (!string.IsNullOrWhiteSpace(text)) output.Append(": ").Append(text);
                if (!string.IsNullOrWhiteSpace(href)) output.Append(" -> ").Append(href);
                output.AppendLine();
            }
            var textContent = root.GetProperty("text").GetString();
            output.AppendLine("Текст страницы:");
            output.Append(textContent);
            return output.ToString();
        }
        catch (Exception ex)
        {
            return $"Не удалось снять наблюдение страницы: {ex.Message}";
        }
    }

    private static async Task<string> ExecuteActionAsync(IPage page, JsonElement action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var actionName = action.TryGetProperty("action", out var actionProperty)
            ? actionProperty.GetString()?.Trim().ToLowerInvariant()
            : null;
        try
        {
            switch (actionName)
            {
                case "navigate":
                    var url = action.GetProperty("url").GetString();
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        return "Навигация отклонена: разрешены только абсолютные HTTP(S)-адреса.";
                    await page.GotoAsync(uri.AbsoluteUri, new PageGotoOptions
                    {
                        WaitUntil = WaitUntilState.DOMContentLoaded,
                        Timeout = 30_000
                    });
                    await page.WaitForTimeoutAsync(1200);
                    return $"Открыта страница {page.Url}.";

                case "click":
                    var clickIndex = action.GetProperty("index").GetInt32();
                    var clickLocator = page.Locator($"[data-tourist-agent-index=\"{clickIndex}\"]").First;
                    await clickLocator.ScrollIntoViewIfNeededAsync();
                    await clickLocator.ClickAsync(new LocatorClickOptions { Timeout = 15_000 });
                    await page.WaitForTimeoutAsync(1500);
                    return $"Нажат элемент {clickIndex}; текущий URL: {page.Url}.";

                case "fill":
                    var fillIndex = action.GetProperty("index").GetInt32();
                    var fillText = action.GetProperty("text").GetString() ?? "";
                    var fillLocator = page.Locator($"[data-tourist-agent-index=\"{fillIndex}\"]").First;
                    await fillLocator.ScrollIntoViewIfNeededAsync();
                    await fillLocator.FillAsync(fillText);
                    await page.WaitForTimeoutAsync(600);
                    return $"Поле {fillIndex} заполнено.";

                case "scroll":
                    var direction = action.TryGetProperty("direction", out var directionProperty)
                        ? directionProperty.GetString()?.ToLowerInvariant()
                        : "down";
                    var y = direction == "up" ? -900 : 900;
                    await page.EvaluateAsync($"window.scrollBy(0, {y})");
                    await page.WaitForTimeoutAsync(700);
                    return $"Страница прокручена {(y < 0 ? "вверх" : "вниз")}.";

                case "extract":
                    await page.WaitForTimeoutAsync(1200);
                    return $"Извлечено текущее наблюдение страницы {page.Url}.";

                default:
                    return $"Неизвестная или отсутствующая команда браузерного агента: {actionName ?? "пусто"}.";
            }
        }
        catch (Exception ex)
        {
            return $"Действие не выполнено: {ex.Message}";
        }
    }

    private static string FormatSearchResult(string location, DateOnly checkIn, DateOnly checkOut, int guests, string finishJson)
    {
        var output = new StringBuilder();
        output.Append($"Live-поиск отелей с AI+Playwright: {location}, Северная Осетия. Заезд {checkIn:dd.MM.yyyy}, выезд {checkOut:dd.MM.yyyy}, гостей: {guests}. ");

        try
        {
            using var document = ParseAction(finishJson);
            var root = document.RootElement;
            if (root.TryGetProperty("summary", out var summary))
                output.Append(summary.GetString()).Append('\n');
            if (root.TryGetProperty("hotels", out var hotels) && hotels.ValueKind == JsonValueKind.Array)
            {
                foreach (var hotel in hotels.EnumerateArray())
                {
                    var name = hotel.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                    var price = hotel.TryGetProperty("price", out var priceElement) ? priceElement.GetString() : null;
                    var currency = hotel.TryGetProperty("currency", out var currencyElement) ? currencyElement.GetString() : null;
                    var conditions = hotel.TryGetProperty("conditions", out var conditionsElement) ? conditionsElement.GetString() : null;
                    var source = hotel.TryGetProperty("source_url", out var sourceElement) ? sourceElement.GetString() : null;
                    output.Append("- ").Append(string.IsNullOrWhiteSpace(name) ? "Без названия" : name);
                    if (!string.IsNullOrWhiteSpace(price))
                        output.Append(", цена ").Append(price).Append(' ').Append(currency);
                    if (!string.IsNullOrWhiteSpace(conditions))
                        output.Append(". Условия: ").Append(conditions);
                    if (!string.IsNullOrWhiteSpace(source))
                        output.Append(". Источник: ").Append(source);
                    output.Append('\n');
                }
            }
        }
        catch (Exception ex)
        {
            output.Append("\nНе удалось структурировать ответ нейросети: ").Append(ex.Message);
        }
        output.Append("\nЦены и условия нужно перепроверить на момент бронирования.");
        return output.ToString();
    }

}
