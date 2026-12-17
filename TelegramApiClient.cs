namespace TouristAgentBot;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

public sealed class TelegramApiClient
{
    private readonly HttpClient _http;
    public TelegramApiClient(IOptions<TelegramOptions> options)
    {
        var value = options.Value;
        if (string.IsNullOrWhiteSpace(value.BotToken)) throw new InvalidOperationException("Telegram:BotToken is missing");
        var handler = new HttpClientHandler();
        if (!string.IsNullOrWhiteSpace(value.Proxy)) { handler.Proxy = new WebProxy(value.Proxy); handler.UseProxy = true; }
        _http = new HttpClient(handler) { BaseAddress = new Uri($"https://api.telegram.org/bot{value.BotToken}/") };
    }
    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, CancellationToken ct)
    {
        var response = await _http.GetFromJsonAsync<TelegramEnvelope<List<TelegramUpdate>>>($"getUpdates?timeout=25&offset={offset}", ct);
        return response?.Result ?? [];
    }
    public async Task SendMessageAsync(long chatId, string text, CancellationToken ct)
    { using var response = await _http.PostAsJsonAsync("sendMessage", new { chat_id = chatId, text }, ct); response.EnsureSuccessStatusCode(); }
    private sealed record TelegramEnvelope<T>(bool Ok, T? Result);
}
