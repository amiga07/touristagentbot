using Microsoft.Playwright;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TouristAgentBot;

public sealed class HotelSearchService
{
    private readonly ILogger<HotelSearchService> _logger;

    public HotelSearchService(ILogger<HotelSearchService> logger)
    {
        _logger = logger;
    }

    public async Task<string> SearchAsync(string location, DateOnly checkIn, DateOnly checkOut, int guests, CancellationToken ct)
    {
        var checkInText = checkIn.ToString("yyyy-MM-dd");
        var checkOutText = checkOut.ToString("yyyy-MM-dd");
        var providers = new[]
        {
            ("Яндекс Путешествия", $"https://travel.yandex.ru/hotels/{Uri.EscapeDataString(location)}?checkin={checkInText}&checkout={checkOutText}&adults={guests}"),
            ("Островок", $"https://ostrovok.ru/search/?q={Uri.EscapeDataString(location)}&dates={checkInText},{checkOutText}&guests={guests}"),
            ("Booking.com", $"https://www.booking.com/searchresults.html?ss={Uri.EscapeDataString(location)}&checkin={checkInText}&checkout={checkOutText}&group_adults={guests}&no_rooms=1"),
            ("Суточно.ру", $"https://www.sutochno.ru/search?query={Uri.EscapeDataString(location)}&checkin={checkInText}&checkout={checkOutText}&guests={guests}")
        };

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var result = new List<string> { $"Live-поиск отелей: {location}, Северная Осетия. Заезд {checkIn:dd.MM.yyyy}, выезд {checkOut:dd.MM.yyyy}, гостей: {guests}." };

        foreach (var (name, url) in providers)
        {
            ct.ThrowIfCancellationRequested();
            var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "ru-RU",
                IgnoreHTTPSErrors = true,
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136 Safari/537.36"
            });
            var page = await context.NewPageAsync();

            try
            {
                await page.GotoAsync(url, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 30_000
                });
                await page.WaitForTimeoutAsync(2500);

                var text = await page.Locator("body").InnerTextAsync();
                if (IsBlocked(text))
                {
                    result.Add($"{name}: доступ заблокирован/CAPTCHA или требуется вход. Ссылка: {url}");
                    continue;
                }

                var cards = await ExtractHotelCardsAsync(page);
                result.Add(cards.Count == 0
                    ? $"{name}: конкретные карточки отелей с подтвержденной ценой не найдены. Поисковая страница: {url}"
                    : $"{name}:\n" + string.Join("\n", cards));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Hotel search failed for {Provider}", name);
                result.Add($"{name}: не удалось загрузить страницу. Ссылка: {url}");
            }
            finally
            {
                await context.CloseAsync();
            }
        }

        result.Add("Цены взяты со страниц в момент поиска и могут измениться при бронировании.");
        return string.Join("\n\n", result);
    }

    private static bool IsBlocked(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("captcha")
            || lower.Contains("подтвердите, что вы не робот")
            || lower.Contains("доступ ограничен")
            || lower.Contains("проверка безопасности")
            || lower.Contains("robot")
            || lower.Contains("авторизуйтесь");
    }

    private static async Task<List<string>> ExtractHotelCardsAsync(IPage page)
    {
        const string script = """
            () => {
              const out = [];
              const links = Array.from(document.querySelectorAll('a[href]'));
              for (const a of links) {
                let card = a.closest('article')
                  || a.closest('[data-testid*="property"]')
                  || a.closest('[class*="hotel"]')
                  || a.closest('[class*="Hotel"]');
                if (!card) {
                  let parent = a.parentElement;
                  for (let i = 0; i < 6 && parent; i++, parent = parent.parentElement) {
                    const candidate = (parent.innerText || '').replace(/\s+/g, ' ').trim();
                    if (/₽|руб/i.test(candidate) && candidate.length < 3000) {
                      card = parent;
                      break;
                    }
                  }
                }
                if (!card) continue;
                const cardText = (card.innerText || '').replace(/[ \t]+/g, ' ').trim().slice(0, 1600);
                if (!/₽|руб/i.test(cardText) || cardText.length < 10) continue;
                out.push({ href: a.href, anchorText: (a.innerText || '').trim().slice(0, 200), text: cardText });
                if (out.length >= 60) break;
              }
              return JSON.stringify(out);
            }
        """;

        var json = await page.EvaluateAsync<string>(script);
        using var document = JsonDocument.Parse(json);
        var found = new List<string>();
        var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in document.RootElement.EnumerateArray())
        {
            var href = item.GetProperty("href").GetString();
            var anchorText = item.GetProperty("anchorText").GetString() ?? "";
            var cardText = item.GetProperty("text").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(href) || !LooksLikeHotelCardLink(href, page.Url)) continue;
            if (!seenLinks.Add(href)) continue;

            var price = ExtractPrice(cardText);
            var name = ExtractHotelName(anchorText, cardText);
            if (name is null || price is null) continue;

            found.Add($"{name}, цена {price}. Источник: {href}");
            if (found.Count == 10) break;
        }
        return found;
    }

    private static bool LooksLikeHotelCardLink(string href, string pageUrl)
    {
        var lower = href.ToLowerInvariant();
        if (lower.Contains("/search") || lower.Contains("searchresults") || lower.Contains("?text=")
            || lower == pageUrl.ToLowerInvariant()) return false;

        return lower.Contains("/hotel")
            || lower.Contains("/hotels/")
            || lower.Contains("hotel.")
            || lower.Contains("/rooms/")
            || lower.Contains("/apart")
            || lower.Contains("/object")
            || lower.Contains("ostrovok.ru/hotel")
            || lower.Contains("/prokat/")
            || lower.Contains("/kvart");
    }

    private static string? ExtractPrice(string cardText)
    {
        var match = Regex.Match(cardText,
            @"(?:от\s*)?(\d[\d\s.,]{2,}\s*(?:₽|руб(?:лей|ля|ль)?))",
            RegexOptions.IgnoreCase);
        return match.Success ? Regex.Replace(match.Groups[1].Value, @"\s+", " ").Trim() : null;
    }

    private static string? ExtractHotelName(string anchorText, string cardText)
    {
        if (IsUsableName(anchorText))
            return CleanName(anchorText);

        foreach (var line in cardText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IsUsableName(line))
                return CleanName(line);
        }

        var firstChunk = cardText.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (!IsUsableName(firstChunk)) return null;
        return CleanName(firstChunk!);
    }

    private static bool IsUsableName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var lower = name.ToLowerInvariant();
        if (name.Length > 140 || Regex.IsMatch(name, @"₽|руб", RegexOptions.IgnoreCase)) return false;
        if (lower.Contains("показать") || lower.Contains("фильтр") || lower.Contains("цена")
            || lower.Contains("найти") || lower.Contains("выбрать")) return false;
        return true;
    }

    private static string CleanName(string name)
    {
        name = Regex.Replace(name, @"\s+", " ").Trim();
        return name.Length > 120 ? name[..120].Trim() : name;
    }
}
