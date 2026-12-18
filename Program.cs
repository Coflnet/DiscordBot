
using Coflnet.Core;
using Coflnet.DiscordBot.Moderation;
using Coflnet.Discord;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.McConnect.Api;
using Coflnet.Sky.PlayerName.Client.Api;
using Octokit;
using StackExchange.Redis;
using Coflnet.Sky.ModCommands.Client.Extensions;
using Coflnet.Sky.ModCommands.Client.Client;
using Coflnet.Core.Tracing;
using Coflnet.Security.OpenBao;
using Coflnet.DiscordBot.Phone;
using Coflnet.DiscordBot.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddOpenBaoFromEnvironment();

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<DiscordHandler>();
builder.Services.AddHostedService(di=> di.GetRequiredService<DiscordHandler>());
builder.Services.AddSingleton<IssueEvidenceService>();
builder.Services.AddSingleton<IssueDraftService>();
builder.Services.AddSingleton<Coflnet.DiscordBot.ScreenshotSearch.ScreenshotSearchService>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient(Coflnet.DiscordBot.ScreenshotSearch.ScreenshotSearchService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddHttpClient<CreatorOnboardingClient>();
builder.Services.AddHttpClient<RewardLedgerClient>();
builder.Services.AddHttpClient("discord-evidence-images")
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<IPlayerNameApi, PlayerNameApi>(di => new PlayerNameApi(builder.Configuration["PLAYERNAME_BASE_URL"]));
builder.Services.AddSingleton<IConnectApi, ConnectApi>(di => new ConnectApi(builder.Configuration["MCCONNECT_BASE_URL"]));
builder.Services.AddSingleton<Coflnet.Payments.Client.Api.IUserApi, Coflnet.Payments.Client.Api.UserApi>(di => new Coflnet.Payments.Client.Api.UserApi(builder.Configuration["PAYMENTS_BASE_URL"]));
builder.Services.AddSingleton<Coflnet.Payments.Client.Api.ITransactionApi, Coflnet.Payments.Client.Api.TransactionApi>(di => new Coflnet.Payments.Client.Api.TransactionApi(builder.Configuration["PAYMENTS_BASE_URL"]));
builder.Services.AddSingleton<Coflnet.Payments.Client.Api.ITierSlotsApi, Coflnet.Payments.Client.Api.TierSlotsApi>(di => new Coflnet.Payments.Client.Api.TierSlotsApi(builder.Configuration["PAYMENTS_BASE_URL"]));
builder.Services.AddSingleton<Coflnet.Payments.Client.Api.ITopUpApi, Coflnet.Payments.Client.Api.TopUpApi>(di => new Coflnet.Payments.Client.Api.TopUpApi(builder.Configuration["PAYMENTS_BASE_URL"]));
builder.Services.AddSingleton<Coflnet.Payments.Client.Api.IProductsApi, Coflnet.Payments.Client.Api.ProductsApi>(di => new Coflnet.Payments.Client.Api.ProductsApi(builder.Configuration["PAYMENTS_BASE_URL"]));
builder.Services.AddSingleton<ChatService>();
builder.Services.AddSingleton<Persistence>();
builder.Services.AddSingleton<IRetainedMessageStore>(di => CreateRetentionStore(di, builder.Configuration));
builder.Services.AddHostedService<RetentionInitializer>();
builder.Services.AddSingleton<FaqService>();
builder.Host.ConfigureApi((context, s, options) =>
{
    options.AddApiHttpClients(c =>
    {
        c.BaseAddress = new Uri(builder.Configuration["MOD_BASE_URL"]);
    });
});
builder.Services.AddSingleton<ProfileClient>();
builder.Services.AddSingleton<UserInfoUpdater>();
builder.Services.AddSingleton<GitHubClient>(di =>
{
    // Still required with GitHubTokens set: /issue assigns, adds to the board and autocompletes with this bot token.
    var token = builder.Configuration["GitHubToken"];
    if (string.IsNullOrWhiteSpace(token))
        throw new InvalidOperationException("GitHubToken is not set. /issue needs this bot token even when GitHubTokens has per-user tokens.");
    var github = new GitHubClient(new ProductHeaderValue("CoflnetBot"))
    {
        Credentials = new Credentials(token)
    };
    return github;
});
builder.Services.AddSingleton<GitHubClientProvider>();
builder.Services.AddResponseCaching();
builder.Services.AddSingleton<Octokit.GraphQL.Connection>(di =>
{
    var productInformation = new Octokit.GraphQL.ProductHeaderValue("CoflnetBot", "1");
    var connection = new Octokit.GraphQL.Connection(productInformation,builder.Configuration["GitHubToken"]);
    return connection;
});
builder.Services.AddCoflnetCore();
// Core 0.7.3 does not register OTLP logging itself; this also keeps the console logger (see TelemetrySetup).
builder.Logging.AddBotLogging(builder.Configuration);
// Core only exports the sources it knows (ASP.NET, HttpClient, ...); without AddSource no
// interaction span is ever exported. Runs after Core's setup so the sampler below wins.
builder.Services.AddBotTracing();
builder.Services.AddControllers();
builder.Services.AddSingleton<ISearchApi>(di => new SearchApi(builder.Configuration["API_BASE_URL"]));
builder.Services.AddSingleton<IConnectionMultiplexer>(s => ConnectionMultiplexer.Connect(builder.Configuration["CHAT_REDIS_HOST"]));
builder.Services.AddOptions<TwilioVoiceOptions>()
    .Bind(builder.Configuration.GetSection(TwilioVoiceOptions.SectionName))
    .Validate(TwilioVoiceOptions.IsValid, "Enabled Twilio voice configuration is incomplete or contains non-public URLs")
    .ValidateOnStart();
builder.Services.AddSingleton<TwilioRequestValidator>();
builder.Services.AddSingleton<TwilioCallGate>();
builder.Services.AddSingleton<TwilioMediaBridge>();
builder.Services.AddSingleton<TwilioVoicemailService>();
builder.Services.AddHostedService(services => services.GetRequiredService<TwilioVoicemailService>());
builder.Services.AddHttpClient<DiscordCallHandoff>();

var app = builder.Build();

app.UseCoflnetCore();

app.UseResponseCaching();
app.UseHttpsRedirection();
app.UseWebSockets();

app.MapControllers();

app.Run();

// Without a valid dedicated key nothing is stored (no plaintext fallback) but the bot keeps working.
static IRetainedMessageStore CreateRetentionStore(IServiceProvider services, IConfiguration configuration)
{
    var crypto = RetentionCrypto.TryCreate(configuration[RetainedMessageStore.ConfigKey], out var reason);
    if (crypto == null)
    {
        services.GetRequiredService<ILogger<RetainedMessageStore>>().LogWarning(
            "Message retention is disabled: {key} is {reason}", RetainedMessageStore.ConfigKey, reason);
        return new DisabledRetainedMessageStore();
    }
    return new RetainedMessageStore(services.GetRequiredService<Cassandra.ISession>(), crypto,
        services.GetRequiredService<ILogger<RetainedMessageStore>>());
}
