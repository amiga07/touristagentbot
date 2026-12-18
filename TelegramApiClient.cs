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
        foreach (var chunk in SplitMessage(text))
        {
            using var response = await _http.PostAsJsonAsync("sendMessage", new { chat_id = chatId, text = MarkdownToHtml(chunk), parse_mode = "HTML" }, ct);
            var envelope = await response.Content.ReadFromJsonAsync<TelegramEnvelope<object>>(cancellationToken: ct);
            if (envelope is null) throw new InvalidOperationException("Telegram returned an empty sendMessage response.");
            if (!envelope.Ok) throw new InvalidOperationException($"Telegram sendMessage failed: {envelope.Description ?? "unknown error"}");
        }
    }

    public async Task SendPhotoAsync(long chatId, string photoPath, string caption, CancellationToken ct)
    {
        await using var photo = File.OpenRead(photoPath);
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(chatId.ToString()), "chat_id");
        content.Add(new StringContent(MarkdownToHtml(caption)), "caption");
        content.Add(new StringContent("HTML"), "parse_mode");
        var photoContent = new StreamContent(photo);
        var photoMediaType = Path.GetExtension(photoPath).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => "image/png"
        };
        photoContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(photoMediaType);
        content.Add(photoContent, "photo", Path.GetFileName(photoPath));
        using var response = await _http.PostAsync("sendPhoto", content, ct);
        var envelope = await response.Content.ReadFromJsonAsync<TelegramEnvelope<object>>(cancellationToken: ct);
        if (envelope is null) throw new InvalidOperationException("Telegram returned an empty sendPhoto response.");
        if (!envelope.Ok) throw new InvalidOperationException($"Telegram sendPhoto failed: {envelope.Description ?? "unknown error"}");
    }

    private static IEnumerable<string> SplitMessage(string text)
    {
        const int telegramLimit = 4096;
        text = string.IsNullOrWhiteSpace(text) ? "Не удалось сформировать ответ." : text.Trim();
        for (var start = 0; start < text.Length; start += telegramLimit)
            yield return text.Substring(start, Math.Min(telegramLimit, text.Length - start));
    }

    private static string MarkdownToHtml(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Не удалось сформировать ответ.";

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var formatted = new StringBuilder();
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (Regex.IsMatch(line, @"^:?-{3,}:?$")) continue;
            if (line.StartsWith("### ")) { formatted.Append("<b>").Append(Inline(line[4..])).Append("</b>\n"); continue; }
            if (line.StartsWith("## ")) { formatted.Append("<b>").Append(Inline(line[3..])).Append("</b>\n"); continue; }
            if (line.StartsWith("# ")) { formatted.Append("<b>").Append(Inline(line[2..])).Append("</b>\n"); continue; }
            if (Regex.IsMatch(line, @"^[-*+]\s+")) { formatted.Append("• ").Append(Inline(line.Substring(line.IndexOf(' ') + 1))).Append('\n'); continue; }
            if (Regex.IsMatch(line, @"^\d+\.\s+")) { formatted.Append(Inline(line)).Append('\n'); continue; }
            if (line.StartsWith('|') && line.EndsWith('|'))
            {
                var cells = line.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()).ToArray();
                if (cells.All(cell => Regex.IsMatch(cell, @"^:?-{3,}:?$"))) continue;
                formatted.Append(Inline(string.Join(" — ", cells))).Append('\n');
                continue;
            }
            if (line.Length == 0) { formatted.Append('\n'); continue; }
            formatted.Append(Inline(line)).Append('\n');
        }
        return formatted.ToString().Trim();
    }

    private static string Inline(string text)
    {
        var parts = Regex.Split(text, @"(\*\*[^*]+\*\*|\[[^\]]+\]\([^)]+\)|\*[^*]+\*)");
        var output = new StringBuilder();
        foreach (var part in parts)
        {
            var link = Regex.Match(part, @"^\[([^\]]+)\]\(([^)]+)\)$");
            if (link.Success)
            {
                output.Append("<a href=\"").Append(WebUtility.HtmlEncode(link.Groups[2].Value)).Append("\">")
                    .Append(WebUtility.HtmlEncode(link.Groups[1].Value)).Append("</a>");
            }
            else if (part.StartsWith("**") && part.EndsWith("**"))
                output.Append("<b>").Append(WebUtility.HtmlEncode(part[2..^2])).Append("</b>");
            else if (part.StartsWith('*') && part.EndsWith('*'))
                output.Append("<i>").Append(WebUtility.HtmlEncode(part[1..^1])).Append("</i>");
            else
                output.Append(WebUtility.HtmlEncode(part.Replace("`", "")));
        }
        return output.ToString();
    }

    private sealed record TelegramEnvelope<T>(bool Ok, T? Result, string? Description);
}
