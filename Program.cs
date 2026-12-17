using TouristAgentBot;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<TelegramOptions>(builder.Configuration.GetSection("Telegram"));
builder.Services.Configure<GigaChatOptions>(builder.Configuration.GetSection("GigaChat"));
builder.Services.Configure<PricingOptions>(builder.Configuration.GetSection("Pricing"));
builder.Services.AddSingleton<TelegramApiClient>();
builder.Services.AddSingleton<GigaChatClient>();
builder.Services.AddSingleton<HotelSearchService>();
builder.Services.AddSingleton<TripEconomicsService>();
builder.Services.AddHostedService<BotWorker>();
await builder.Build().RunAsync();
