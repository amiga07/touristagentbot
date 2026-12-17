namespace TouristAgentBot;

using System.Text;
using System.Text.Json;

public sealed class BotWorker : BackgroundService
{
    private readonly TelegramApiClient _telegram;
    private readonly GigaChatClient _giga;
    private readonly ILogger<BotWorker> _logger;
    private long _offset;

    public BotWorker(TelegramApiClient telegram, GigaChatClient giga, ILogger<BotWorker> logger)
        => (_telegram, _giga, _logger) = (telegram, giga, logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("TouristAgentBot started");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var update in await _telegram.GetUpdatesAsync(_offset, stoppingToken))
                {
                    _offset = update.UpdateId + 1;
                    if (update.Message?.Text is not { Length: > 0 } text) continue;
                    var chatId = update.Message.Chat.Id;
                    await _telegram.SendMessageAsync(chatId, "Планирую маршрут, пожалуйста, подождите…", stoppingToken);
                    var answer = await _giga.GenerateTripAsync(text, stoppingToken);
                    await _telegram.SendMessageAsync(chatId, answer, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Update processing failed");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}
