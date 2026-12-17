namespace TouristAgentBot;

public sealed class TelegramOptions { public string BotToken { get; set; } = ""; public string? Proxy { get; set; } }
public sealed class GigaChatOptions
{
    public string AuthorizationKey { get; set; } = "";
    public string AuthUrl { get; set; } = "https://ngw.devices.sberbank.ru:9443/api/v2/oauth";
    public string BaseUrl { get; set; } = "https://api.giga.chat/";
    public string Model { get; set; } = "GigaChat";
}
public sealed class PricingOptions { public decimal MarkupPercent { get; set; } = 20; }
public sealed record TelegramUpdate(long UpdateId, TelegramMessage? Message);
public sealed record TelegramMessage(long MessageId, TelegramChat Chat, string? Text);
public sealed record TelegramChat(long Id);
public sealed record GigaTokenResponse([property: System.Text.Json.Serialization.JsonPropertyName("access_token")] string AccessToken);
public sealed record GigaChoice(GigaMessage Message);
public sealed record GigaMessage(string Role, string Content);
public sealed record GigaResponse(List<GigaChoice> Choices);
