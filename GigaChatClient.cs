namespace TouristAgentBot;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

public sealed class GigaChatClient
{
    private readonly HttpClient _http = new();
    private readonly GigaChatOptions _options;
    private string? _token;
    private DateTimeOffset _expiresAt;
    public GigaChatClient(IOptions<GigaChatOptions> options) => _options = options.Value;

    public async Task<string> GenerateTripAsync(string request, CancellationToken ct)
    {
        var token = await GetTokenAsync(ct);
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(_options.BaseUrl), "api/v1/chat/completions"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Content = JsonContent.Create(new
        {
            model = _options.Model,
            temperature = 0.3,
            messages = new[] { new { role = "system", content = "Ты консультант туристической фирмы. Составляй реалистичный маршрут, учитывай переезды, бюджет и свободное время. Отвечай на русском языке." }, new { role = "user", content = request } }
        });
        using var response = await _http.SendAsync(message, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<GigaResponse>(cancellationToken: ct);
        return result?.Choices.FirstOrDefault()?.Message.Content ?? "Не удалось получить маршрут.";
    }
    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_token is not null && _expiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return _token;
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.AuthUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _options.AuthorizationKey);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["scope"] = "GIGACHAT_API_PERS" });
        using var response = await _http.SendAsync(request, ct); response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<GigaTokenResponse>(cancellationToken: ct) ?? throw new InvalidOperationException("GigaChat token is empty");
        _token = token.AccessToken; _expiresAt = DateTimeOffset.UtcNow.AddMinutes(25); return _token;
    }
}
