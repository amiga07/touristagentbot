namespace TouristAgentBot;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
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
        using var response = await _http.GetAsync($"getUpdates?timeout=25&offset={offset}", ct);
        var envelope = await response.Content.ReadFromJsonAsync<TelegramEnvelope<List<TelegramUpdate>>>(cancellationToken: ct);
        if (envelope is null) throw new InvalidOperationException("Telegram returned an empty response.");
        if (!envelope.Ok) throw new InvalidOperationException($"Telegram getUpdates failed: {envelope.Description ?? "unknown error"}");
        return envelope.Result ?? [];
    }
    public async Task SendMessageAsync(long chatId, string text, CancellationToken ct)
    {
        foreach (var chunk in SplitMessage(ToPlainText(text)))
        {
            using var response = await _http.PostAsJsonAsync("sendMessage", new { chat_id = chatId, text = chunk }, ct);
            var envelope = await response.Content.ReadFromJsonAsync<TelegramEnvelope<object>>(cancellationToken: ct);
            if (envelope is null) throw new InvalidOperationException("Telegram returned an empty sendMessage response.");
            if (!envelope.Ok) throw new InvalidOperationException($"Telegram sendMessage failed: {envelope.Description ?? "unknown error"}");
        }
    }

    private static IEnumerable<string> SplitMessage(string text)
    {
        const int telegramLimit = 4096;
        text = string.IsNullOrWhiteSpace(text) ? "Не удалось сформировать ответ." : text.Trim();
        for (var start = 0; start < text.Length; start += telegramLimit)
            yield return text.Substring(start, Math.Min(telegramLimit, text.Length - start));
    }

    private static string ToPlainText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Не удалось сформировать ответ.";

        var plain = text.Replace("\r\n", "\n").Replace('\r', '\n');
        plain = Regex.Replace(plain, @"\[(.*?)\]\((.*?)\)", "$1");
        plain = Regex.Replace(plain, @"^\s{0,3}#{1,6}\s*", "", RegexOptions.Multiline);
        plain = Regex.Replace(plain, @"^\s{0,3}(?:[-*_]){3,}\s*$", "", RegexOptions.Multiline);
        plain = Regex.Replace(plain, @"^\s*[-+]\s+", "", RegexOptions.Multiline);
        plain = Regex.Replace(plain, @"^\s*\*\s+", "", RegexOptions.Multiline);
        plain = Regex.Replace(plain, @"^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+\|?\s*$", "", RegexOptions.Multiline);

        var lines = plain.Split('\n');
        var formatted = new StringBuilder();
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            line = line.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "");
            line = line.Replace("*", "");
            line = line.Replace("> ", "").TrimStart('>');

            if (line.StartsWith('|') && line.EndsWith('|'))
                line = string.Join(" | ", line.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()));

            if (line.Length > 0)
                formatted.AppendLine(line);
            else if (formatted.Length > 0 && !formatted.ToString().EndsWith("\n\n"))
                formatted.AppendLine();
        }

        plain = formatted.ToString().Trim();
        plain = Regex.Replace(plain, @"[ \t]{2,}", " ");
        plain = Regex.Replace(plain, @"\n{3,}", "\n\n");
        return plain;
    }

    private sealed record TelegramEnvelope<T>(bool Ok, T? Result, string? Description);
}
