namespace TouristAgentBot;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

public sealed class GigaChatClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private readonly GigaChatOptions _options;
    private string? _token;
    private DateTimeOffset _expiresAt;
    public GigaChatClient(IOptions<GigaChatOptions> options) => _options = options.Value;

    public async Task<string> GenerateTripAsync(string request, CancellationToken ct, string? conversationContext = null)
    {
        if (string.IsNullOrWhiteSpace(_options.AuthorizationKey)) throw new InvalidOperationException("GigaChat:AuthorizationKey is missing");
        var token = await GetTokenAsync(ct);
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(_options.BaseUrl), "api/v1/chat/completions"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.Add("RqUID", Guid.NewGuid().ToString());
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var userContent = string.IsNullOrWhiteSpace(conversationContext)
            ? request
            : $"Контекст предыдущего диалога:\n{conversationContext}\n\nНовый запрос пользователя:\n{request}";
        message.Content = JsonContent.Create(new
        {
            model = _options.Model,
            temperature = 0.3,
            messages = new[]
            {
                new { role = "system", content = "Ты консультант туристической фирмы только по Северной Осетии (РСО-Алания). Не предлагай места вне региона. Не связывай конкретный отель прямой ссылкой, если не можешь подтвердить его существование проверяемыми данными: у тебя нет гарантии актуальности бронирования. Не называй вымышленные отели и не придумывай прямые ссылки на объекты. Для отелей предлагай проверочные поисковые ссылки сервисов Яндекс Путешествия, Островок, Booking.com, Суточно.ру и крупных сервисов бронирования. Для достопримечательностей не придумывай прямые URL конкретных объектов: давай название и предложи поиск на Яндекс.Картах. Всегда давай полный ответ даже при неполном запросе: если деталей недостаточно, укажи разумные допущения и план на основе них, а затем перечисли минимум данных для точного расчёта. Никогда не требуй уточнение вместо полезного ответа. Для тура отдельно дай общую стоимость для туриста, примерную себестоимость компании по категориям, цену окупаемости, прибыль компании и формулу расчёта. Все суммы помечай как ориентировочные до подтверждения прайсами. Не выдумывай актуальные цены конкурентов. Отвечай на русском языке и форматируй ответ для удобного чтения Markdown-разметкой: заголовки начинай с # или ##, важные названия выделяй **жирным**, пункты оформляй маркированными или нумерованными списками. Таблицы делай простыми со столбцами через |." },
                new { role = "user", content = userContent }
            }
        });
        using var response = await _http.SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
        {
            var details = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                throw new InvalidOperationException("GigaChat отклонил запрос (403). Проверьте доступ проекта/API, регион исходящего IP и что BaseUrl указан как https://gigachat.devices.sberbank.ru/");
            throw new InvalidOperationException($"GigaChat chat request failed ({(int)response.StatusCode}): {details}");
        }
        var result = await response.Content.ReadFromJsonAsync<GigaResponse>(cancellationToken: ct);
        var content = result?.Choices.FirstOrDefault()?.Message.Content?.Trim();
        return string.IsNullOrWhiteSpace(content) ? "Не удалось получить маршрут. Попробуйте сформулировать запрос подробнее." : content;
    }

    public async Task<string> BrowserAgentStepAsync(string goal, string observations, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.AuthorizationKey)) throw new InvalidOperationException("GigaChat:AuthorizationKey is missing");
        var token = await GetTokenAsync(ct);
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(_options.BaseUrl), "api/v1/chat/completions"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.Add("RqUID", Guid.NewGuid().ToString());
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Content = JsonContent.Create(new
        {
            model = _options.Model,
            temperature = 0.1,
            messages = new[]
            {
                new { role = "system", content = "Ты управляешь браузером для поиска актуальных отелей в Северной Осетии. Самостоятельно анализируй наблюдения и выбирай следующий шаг. Не используй фиксированный сценарий и не ограничивайся заранее известными сайтами: можешь открыть поисковик или бронирование, заполнить поля, нажать кнопки, прокрутить страницу и перейти по ссылкам. Возвращай только один JSON-объект без Markdown и пояснений. Допустимые действия: navigate (url), click (index), fill (index,text), scroll (direction), extract, finish. Для finish дай hotels — массив объектов name, price, conditions, source_url, currency и summary. Индексы берутся только из последнего наблюдения. Не взаимодействуй с рекламой, не обходи CAPTCHA и не выдавай недоверенные цены за реальные." },
                new { role = "user", content = $"Цель: {goal}\n\nИстория действий и наблюдения браузера:\n{observations}" }
            }
        });
        using var response = await _http.SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
        {
            var details = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"GigaChat browser-agent request failed ({(int)response.StatusCode}): {details}");
        }
        var result = await response.Content.ReadFromJsonAsync<GigaResponse>(cancellationToken: ct);
        var content = result?.Choices.FirstOrDefault()?.Message.Content?.Trim();
        return string.IsNullOrWhiteSpace(content) ? """{"action":"finish","summary":"Не удалось получить решение нейросети.","hotels":[]}""" : content;
    }

    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_token is not null && _expiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return _token;
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.AuthUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _options.AuthorizationKey);
        request.Headers.Add("RqUID", Guid.NewGuid().ToString());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["scope"] = "GIGACHAT_API_PERS" });
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var details = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"GigaChat authorization failed ({(int)response.StatusCode}): {details}");
        }
        var token = await response.Content.ReadFromJsonAsync<GigaTokenResponse>(cancellationToken: ct) ?? throw new InvalidOperationException("GigaChat token is empty");
        if (string.IsNullOrWhiteSpace(token.AccessToken)) throw new InvalidOperationException("GigaChat token is empty");
        _token = token.AccessToken; _expiresAt = DateTimeOffset.UtcNow.AddMinutes(25); return _token;
    }
}
