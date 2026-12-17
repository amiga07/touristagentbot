# TouristAgentBot

Прототип Telegram-бота туристической фирмы на .NET 8.

## Запуск

Задайте секреты через переменные окружения:

```powershell
$env:Telegram__BotToken = "новый токен Telegram"
$env:GigaChat__AuthorizationKey = "новый ключ GigaChat"
# Если Telegram доступен только через Hiddify:
$env:Telegram__Proxy = "http://127.0.0.1:порт"
dotnet run
```

Telegram использует отдельный HTTP-клиент и может идти через Hiddify. GigaChat использует другой клиент без этого прокси. Для GigaChat требуется российский исходящий IP или российский VPS.
