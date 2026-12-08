using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.AI;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OllamaSharp;
using Pgvector.EntityFrameworkCore;
using NuRavenCorpLLM.Application.Algtorithms;
using NuRavenCorpLLM.Application.Services.Ai;
using NuRavenCorpLLM.Application.Services.Ai.Repositories;
using NuRavenCorpLLM.Application.Services;
using NuRavenCorpLLM.Application.Services.Journalism;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Application.Services.Learning;
using NuRavenCorpLLM.Application.Services.AgentMemory;
using NuRavenCorpLLM.Core.Interfaces.Repositories.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Entities.Ai.DataSources;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.External;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Infrastructure.Security;
using NuRavenCorpLLM.Infrastructure.Vector;
using NuRavenCorpLLM.Services;
using NuRavenCorpLLM.Server.Data.Repositories.Assistant;
using NuRavenCorpLLM.Infrastructure.Observability;
using NeurocentricAI.Api.Observability;
using System.Security.Claims;
using System.Text;
using System.Net;
using System.IO.Compression;
var builder = WebApplication.CreateBuilder(args);

var jwtSettings = JwtAuthSettings.Create(builder.Configuration, builder.Environment.IsDevelopment());

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SigningKey)),
            ValidateIssuer = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtSettings.Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var path = context.HttpContext.Request.Path;
                if (path.StartsWithSegments("/hubs/assistant")
                    || path.StartsWithSegments("/hubs/ai-data")
                    || path.StartsWithSegments("/hubs/agency")
                    || path.StartsWithSegments("/hubs/agent")
                    || path.StartsWithSegments("/hubs/media-agent")
                    || path.StartsWithSegments("/hubs/notifications")
                    || path.StartsWithSegments("/hubs/media")
                    || path.StartsWithSegments("/hubs/ai-control")
                    || path.StartsWithSegments("/hubs/chat")
                    || path.StartsWithSegments("/hubs/ingestion"))
                {
                    // SignalR JS client sends the token as a query param for
                    // WebSocket transport and as a Bearer header for HTTP transports.
                    var accessToken = context.Request.Query["access_token"].ToString();
                    if (string.IsNullOrWhiteSpace(accessToken))
                    {
                        // Fall back to Authorization header (long-polling / SSE transport).
                        var authHeader = context.Request.Headers.Authorization.ToString();
                        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                            accessToken = authHeader["Bearer ".Length..].Trim();
                    }
                    if (!string.IsNullOrWhiteSpace(accessToken))
                        context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IRoutePerformanceCollector, RoutePerformanceCollector>();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.AddResponseCaching();
builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendDev", policy =>
        policy
            .WithOrigins(
                "http://localhost:5173",
                "http://127.0.0.1:5173",
                "http://localhost:3000",
                "http://127.0.0.1:3000",
                "https://wise-ravens.com",
                "https://www.wise-ravens.com",
                "https://wiseravenstream.com",
                "https://www.wiseravenstream.com",
                "https://wiseravenstream-7gnwq.ondigitalocean.app",
                "https://gideon.wiserraven.org",
                "https://wiseravenshare.com",
                "https://www.wiseravenshare.com",
                "https://wiseravenshare-hlklu.ondigitalocean.app",
                "https://voters-alliance-f3g7c.ondigitalocean.app",
                "https://voteralliance.com",
                "https://www.voteralliance.com",
                "https://voters-alliance.com",
                "https://www.voters-alliance.com",
                "https://voterallianceus.com",
                "https://www.voterallianceus.com")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi


builder.Services.AddScoped<ILlmIntentRouter, LlmIntentRouter>();
builder.Services.AddScoped<IAiDataOrchestrator, AiDataOrchestrator>();
builder.Services.AddScoped<IJournalismBiasDetectionService, JournalismBiasDetectionService>();
builder.Services.AddScoped<IAssistantOrchestrator, AssistantOrchestrator>();
builder.Services.AddScoped<IRagRetriever, RagRetriever>();
builder.Services.AddScoped<IAssistantSafetyService, AssistantSafetyService>();
builder.Services.AddScoped<IAssistantPersonaService, AssistantPersonaService>();
builder.Services.AddScoped<PromptBuilder>();
builder.Services.Configure<FolderKnowledgeOptions>(builder.Configuration.GetSection("FolderKnowledge"));
builder.Services.Configure<OpenAiOptions>(builder.Configuration.GetSection("OpenAI"));
builder.Services.Configure<NuRavenCorpLLM.Services.ImageGenerationOptions>(builder.Configuration.GetSection("AI:ImageGeneration"));
builder.Services.PostConfigure<NuRavenCorpLLM.Services.ImageGenerationOptions>(opts =>
{
    var explicitProvider = builder.Configuration["AI:ImageGenerationProvider"];
    if (!string.IsNullOrWhiteSpace(explicitProvider))
    {
        opts.Provider = explicitProvider!;
    }

    if (bool.TryParse(builder.Configuration["AI:ImageGenerationLocalFallbackEnabled"], out var localFallbackEnabled))
    {
        opts.LocalFallbackEnabled = localFallbackEnabled;
    }
});
static bool IsOllamaAvailable(string? ollamaBaseUrl, int timeoutSeconds = 2)
{
    if (string.IsNullOrWhiteSpace(ollamaBaseUrl))
    {
        return false;
    }

    try
    {
        var baseUri = new Uri(ollamaBaseUrl, UriKind.Absolute);
        var healthUri = new Uri(baseUri, "../api/tags");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 10)) };
        var response = http.GetAsync(healthUri).GetAwaiter().GetResult();
        return response.IsSuccessStatusCode;
    }
    catch
    {
        return false;
    }
}

builder.Services.PostConfigure<OpenAiOptions>(opts =>
{
    var useOllama = builder.Configuration.GetValue<bool>("AI:UseOllama");
    if (useOllama)
    {
        var ollamaBaseUrl = builder.Configuration["AI:OllamaBaseUrl"] ?? opts.BaseUrl;
        var openAiBaseUrl = builder.Configuration["AI:OpenAIBaseUrl"];
        var openAiModel = builder.Configuration["AI:OpenAIModel"];
        var openAiKey = builder.Configuration["AI:OpenAIKey"];
        var hasOpenAiFallback = !string.IsNullOrWhiteSpace(openAiKey);
        var ollamaUp = IsOllamaAvailable(ollamaBaseUrl);

        if (!ollamaUp && hasOpenAiFallback)
        {
            opts.ChatModel = openAiModel ?? opts.ChatModel;
            opts.ImageModel = builder.Configuration["AI:OpenAIImageModel"] ?? opts.ImageModel;
            if (!string.IsNullOrWhiteSpace(openAiBaseUrl))
            {
                opts.BaseUrl = openAiBaseUrl!;
            }
            opts.ApiKey = openAiKey!;
            return;
        }

        opts.BaseUrl = ollamaBaseUrl;
        opts.ChatModel = builder.Configuration["AI:OllamaModel"] ?? opts.ChatModel;
        opts.EmbeddingModel = builder.Configuration["AI:OllamaEmbeddingModel"] ?? opts.EmbeddingModel;
        opts.ApiKey = builder.Configuration["AI:OllamaApiKey"] ?? "local";
        return;
    }

    // Primary OpenAI-style config from AI:* overrides.
    opts.ChatModel = builder.Configuration["AI:OpenAIModel"] ?? opts.ChatModel;
    opts.ImageModel = builder.Configuration["AI:OpenAIImageModel"] ?? opts.ImageModel;
    if (!string.IsNullOrWhiteSpace(builder.Configuration["AI:OpenAIBaseUrl"]))
    {
        opts.BaseUrl = builder.Configuration["AI:OpenAIBaseUrl"]!;
    }
    if (!string.IsNullOrWhiteSpace(builder.Configuration["AI:OpenAIKey"]))
    {
        opts.ApiKey = builder.Configuration["AI:OpenAIKey"]!;
    }

    // Backward compatibility for older deployments using OpenAI__Model.
    if (!string.IsNullOrWhiteSpace(builder.Configuration["OpenAI:Model"]))
    {
        opts.ChatModel = builder.Configuration["OpenAI:Model"]!;
    }

    // Local/self-hosted OpenAI-compatible gateways often don't require a secret key.
    // If no key is configured and the endpoint isn't api.openai.com, default to "local".
    var baseUrl = opts.BaseUrl ?? string.Empty;
    var isOpenAiCloud = baseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase);
    if (string.IsNullOrWhiteSpace(opts.ApiKey) && !isOpenAiCloud)
    {
        opts.ApiKey = "local";
    }
});
builder.Services.Configure<AssistantOptions>(builder.Configuration.GetSection("Assistant"));
builder.Services.Configure<WebGroundingOptions>(builder.Configuration.GetSection("WebGrounding"));
builder.Services.Configure<WhisperOptions>(builder.Configuration.GetSection("Whisper"));
builder.Services.Configure<TtsOptions>(builder.Configuration.GetSection("Tts"));
builder.Services.Configure<BootstrapLoginOptions>(builder.Configuration.GetSection("BootstrapLogin"));
builder.Services.Configure<JournalismBotSimulationOptions>(builder.Configuration.GetSection("JournalismBotSimulation"));
builder.Services.Configure<JournalismAutoApprovalOptions>(builder.Configuration.GetSection("JournalismAutoApproval"));
builder.Services.AddSingleton(jwtSettings);
builder.Services.AddSingleton<IJwtTokenFactory, JwtTokenFactory>();
builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // Convert postgresql:// URI -> Npgsql Host=;Port=;... key-value format.
    // Some Npgsql versions do not accept URI format directly.
    static string NormalizeCs(string s)
    {
        s = s.Trim('\'', '"').Trim();
        if (!s.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
            return s;
        var uri = new Uri(s);
        var parts = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(parts[0]);
        var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
        var db   = uri.AbsolutePath.TrimStart('/');
        var ssl  = "Require";
        foreach (var kv in uri.Query.TrimStart('?').Split('&'))
        {
            var p2 = kv.Split('=', 2);
            if (p2.Length == 2 && p2[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                ssl = p2[1] == "disable" ? "Disable" : "Require";
        }
        return $"Host={uri.Host};Port={uri.Port};Database={db};Username={user};Password={pass};SSL Mode={ssl};Trust Server Certificate=true;";
    }

    var raw =
        NonEmpty(builder.Configuration.GetConnectionString("DatabaseConnection"))
        ?? NonEmpty(builder.Configuration.GetConnectionString("DefaultConnection"))
        ?? NonEmpty(builder.Configuration["ConnectionStrings:DatabaseConnection"])
        ?? NonEmpty(builder.Configuration["ConnectionStrings:DefaultConnection"])
        ?? NonEmpty(Environment.GetEnvironmentVariable("DATABASE_URL"))
        ?? "Host=localhost;Port=5432;Database=NuRavenCorpLLM;Username=postgres;Password=postgres";

    options.UseNpgsql(NormalizeCs(raw));
});

builder.Services.AddDbContext<NeurocentricAI.Api.Data.AppDbContext>(options =>
{
    static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    static string NormalizeCs(string s)
    {
        s = s.Trim('\'', '"').Trim();
        if (!s.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
            return s;
        var uri = new Uri(s);
        var parts = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(parts[0]);
        var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
        var db = uri.AbsolutePath.TrimStart('/');
        var ssl = "Require";
        foreach (var kv in uri.Query.TrimStart('?').Split('&'))
        {
            var p2 = kv.Split('=', 2);
            if (p2.Length == 2 && p2[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                ssl = p2[1] == "disable" ? "Disable" : "Require";
        }
        return $"Host={uri.Host};Port={uri.Port};Database={db};Username={user};Password={pass};SSL Mode={ssl};Trust Server Certificate=true;";
    }

    var raw =
        NonEmpty(builder.Configuration.GetConnectionString("Postgres"))
        ?? NonEmpty(builder.Configuration.GetConnectionString("DatabaseConnection"))
        ?? NonEmpty(builder.Configuration.GetConnectionString("DefaultConnection"))
        ?? NonEmpty(builder.Configuration["ConnectionStrings:Postgres"])
        ?? NonEmpty(builder.Configuration["ConnectionStrings:DatabaseConnection"])
        ?? NonEmpty(builder.Configuration["ConnectionStrings:DefaultConnection"])
        ?? NonEmpty(Environment.GetEnvironmentVariable("DATABASE_URL"))
        ?? "Host=localhost;Port=5432;Database=NuRavenCorpLLM;Username=postgres;Password=postgres";

    options.UseNpgsql(NormalizeCs(raw), np => np.UseVector());
});

builder.Services.AddSingleton<IDataQueryRepository, InMemoryDataQueryRepository>();
builder.Services.AddSingleton<IDataSourceRegistryRepository, InMemoryDataSourceRegistryRepository>();
builder.Services.AddSingleton<IDataQueryTemplateRepository, InMemoryDataQueryTemplateRepository>();

// Read-only access to the WiseRavenShare PostgreSQL database.
// Falls back gracefully when the connection string is not configured.
builder.Services.AddSingleton<IWiseRavenShareDb, WiseRavenShareDb>();
builder.Services.AddSingleton<IWiseRavenStreamDb, WiseRavenStreamDb>();

builder.Services.AddHttpClient<OpenAiClient>();
builder.Services.AddSingleton<ILlmGateway>(sp => sp.GetRequiredService<OpenAiClient>());
builder.Services.AddSingleton<IImageGenerationService, ImageGenerationService>();
builder.Services.AddScoped<IPgVectorStore, PgVectorStore>();
builder.Services.AddScoped<IEmbeddingService, EmbeddingService>();
builder.Services.AddSingleton<ITrainingCorpusMirrorService, TrainingCorpusMirrorService>();

// ── Native LLM router + cross-site chain coordinator ─────────────────────────
// NativeLlmRouterService wraps the existing ILlmGateway today.
// When LLamaSharp is confirmed .NET 10-compatible (see DISCUSSION notes),
// it will swap to native GGUF inference via the cached GBNF grammar.
builder.Services.AddSingleton<NuRavenCorpLLM.Application.Services.AI.NativeLlmRouterService>();
builder.Services.AddSingleton<NuRavenCorpLLM.Application.Services.AI.AiChainCoordinator>();
builder.Services.AddScoped<IAssistantKnowledgeRepository, AssistantKnowledgeRepository>();
builder.Services.AddScoped<IAssistantConversationRepository, AssistantConversationRepository>();
builder.Services.AddScoped<IAssistantMessageRepository, AssistantMessageRepository>();
builder.Services.AddScoped<IAssistantFeedbackRepository, AssistantFeedbackRepository>();
builder.Services.AddScoped<IAssistantLearningSampleRepository, AssistantLearningSampleRepository>();
builder.Services.AddHttpClient<ISpeechToTextService, SpeechToTextService>();
builder.Services.AddHttpClient<ITextToSpeechService, TextToSpeechService>();
builder.Services.AddTransient<ResilientHttpHandler>();
builder.Services.AddHttpClient<IWebGroundingService, WebGroundingService>()
    .AddHttpMessageHandler<ResilientHttpHandler>();
builder.Services.AddHttpClient("SiteCrawler", c =>
{
    c.DefaultRequestHeaders.UserAgent.ParseAdd("NuRavenCrawler/1.0 (+https://nuravencorp.com/bot)");
    c.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*;q=0.8");
    c.Timeout = TimeSpan.FromSeconds(35);
})
    .AddHttpMessageHandler<ResilientHttpHandler>();
builder.Services.AddScoped<NuRavenCorpLLM.Application.Services.Diagnostics.SiteCrawlerService>();

builder.Services.AddScoped<IDataSourceAdapter, PostsDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, VideosDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, RadioDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, PodcastsDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, PlannerDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, CurrencyDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, TruthDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, CollaborationDataSource>();
builder.Services.AddScoped<IDataSourceAdapter, UsersDataSource>();builder.Services.AddScoped<IChatterLearningService, ChatterLearningService>();
builder.Services.AddSingleton<LearningPipelineConduit>();
builder.Services.AddSingleton<ILearningPipelineConduit>(sp => sp.GetRequiredService<LearningPipelineConduit>());
builder.Services.AddSingleton<ILearningPipelineConduitReader>(sp => sp.GetRequiredService<LearningPipelineConduit>());
builder.Services.AddScoped<IFeedbackLearningService, FeedbackLearningService>();
builder.Services.AddScoped<NuRavenCorpLLM.Application.Services.WiseRaven.WiseRavenTools>();

builder.Services.AddSingleton<NeurocentricAI.Api.Routing.MlModelRouter>();
builder.Services.AddSingleton<NeurocentricAI.Api.Routing.IModelRouter>(sp =>
    sp.GetRequiredService<NeurocentricAI.Api.Routing.MlModelRouter>());
builder.Services.AddSingleton<IChatClient>(sp =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
    var router = sp.GetRequiredService<NeurocentricAI.Api.Routing.IModelRouter>();

    var ollamaUrl = configuration["Ollama:Url"] ?? "http://localhost:11434";
    var generalModel = configuration["Ollama:GeneralModel"] ?? configuration["Ollama:Model"] ?? "qwen2.5:7b-instruct";
    var codeModel = configuration["Ollama:CodeModel"] ?? "qwen2.5-coder:7b";

    var general = ((IChatClient)new OllamaApiClient(new Uri(ollamaUrl), generalModel))
        .AsBuilder()
        .UseLogging(loggerFactory)
        .UseFunctionInvocation()
        .Build();

    var code = ((IChatClient)new OllamaApiClient(new Uri(ollamaUrl), codeModel))
        .AsBuilder()
        .UseLogging(loggerFactory)
        .UseFunctionInvocation()
        .Build();

    return new NeurocentricAI.Api.Routing.RoutingChatClient(router, general, code);
});

builder.Services.AddSingleton<NeurocentricAI.Api.Ingestion.IngestionQueue>();
builder.Services.AddSingleton<NeurocentricAI.Api.Ingestion.IDocumentParser, NeurocentricAI.Api.Ingestion.PlainTextParser>();
builder.Services.AddSingleton<NeurocentricAI.Api.Ingestion.IDocumentParser, NeurocentricAI.Api.Ingestion.PdfParser>();
builder.Services.AddScoped<NeurocentricAI.Api.Ingestion.IChunker, NeurocentricAI.Api.Ingestion.TokenChunker>();
builder.Services.AddHttpClient<NeurocentricAI.Api.Ingestion.IEmbedder, NeurocentricAI.Api.Ingestion.OllamaEmbedder>();
builder.Services.AddHttpClient<NeurocentricAI.Api.Retrieval.IReranker, NeurocentricAI.Api.Retrieval.BatchReranker>();
builder.Services.AddScoped<NeurocentricAI.Api.Retrieval.IRetriever, NeurocentricAI.Api.Retrieval.HybridRetriever>();
builder.Services.AddScoped<NeurocentricAI.Api.Retrieval.AgenticRetriever>();
builder.Services.AddScoped<NeurocentricAI.Api.Retrieval.RetrieveTool>();
builder.Services.AddSingleton<NeurocentricAI.Api.Conversations.TitleGenerator>();
builder.Services.AddHostedService<NeurocentricAI.Api.Routing.CentroidRefresher>();
builder.Services.AddHostedService<LearningPipelineConduitWorker>();
builder.Services.AddHostedService<NeurocentricAI.Api.Ingestion.IngestionWorker>();

// Media agent services
builder.Services.AddSingleton<NuRavenCorpLLM.Application.Services.MediaAgent.IAgentToolRegistry,
    NuRavenCorpLLM.Application.Services.MediaAgent.AgentToolRegistry>();
builder.Services.AddSingleton<NuRavenCorpLLM.Application.Services.MediaAgent.IMediaAgentService,
    NuRavenCorpLLM.Application.Services.MediaAgent.MediaAgentService>();
builder.Services.AddHttpClient<NuRavenCorpLLM.Application.Services.MediaAgent.IAgentToolExecutor,
    NuRavenCorpLLM.Application.Services.MediaAgent.AgentToolExecutor>();
builder.Services.AddHttpClient<NuRavenCorpLLM.Application.Services.Contracts.IShareStreamContractService,
    NuRavenCorpLLM.Application.Services.Contracts.ShareStreamContractService>()
    .AddHttpMessageHandler<ResilientHttpHandler>();
builder.Services.AddHttpClient<NuRavenCorpLLM.Application.Services.Moderation.IContentModerationAgent,
    NuRavenCorpLLM.Application.Services.Moderation.ContentModerationAgent>()
    .AddHttpMessageHandler<ResilientHttpHandler>();
builder.Services.AddHttpClient<NuRavenCorpLLM.Application.Services.Contracts.INeurocentricPipelineService,
    NuRavenCorpLLM.Application.Services.Contracts.NeurocentricPipelineService>()
    .AddHttpMessageHandler<ResilientHttpHandler>();
builder.Services.AddSingleton<NuRavenCorpLLM.Controllers.SpacesMediaRetentionService>();
builder.Services.AddHttpClient<NuRavenCorpLLM.Application.Services.PasswordAgent.IPasswordEncryptionAgent,
    NuRavenCorpLLM.Application.Services.PasswordAgent.PasswordEncryptionAgentService>();
builder.Services.AddHttpClient<NuRavenCorpLLM.Application.Services.CrossSiteHub.ICrossSiteHubService,
    NuRavenCorpLLM.Application.Services.CrossSiteHub.CrossSiteHubService>()
    .AddHttpMessageHandler<ResilientHttpHandler>();
builder.Services.AddScoped<NuRavenCorpLLM.Controllers.MediaPipelineService>();
builder.Services.AddScoped<NuRavenCorpLLM.Application.Services.WiseravenshareControl.IWiseravenshareInputLayer,
    NuRavenCorpLLM.Application.Services.WiseravenshareControl.WiseravenshareInputLayer>();
builder.Services.AddScoped<NuRavenCorpLLM.Application.Services.WiseravenshareControl.IWiseravenshareReasoningLayer,
    NuRavenCorpLLM.Application.Services.WiseravenshareControl.WiseravenshareReasoningLayer>();
builder.Services.AddScoped<NuRavenCorpLLM.Application.Services.WiseravenshareControl.IWiseravenshareExecutionLayer,
    NuRavenCorpLLM.Application.Services.WiseravenshareControl.WiseravenshareExecutionLayer>();

builder.Services.AddHostedService<AiDataSeedService>();
builder.Services.AddHostedService<FolderKnowledgeIngestionService>();
builder.Services.AddHostedService<ChatterLearningBackgroundService>();
builder.Services.AddHostedService<JournalismAutoApprovalService>();
builder.Services.AddHostedService<JournalismBotSimulationService>();
builder.Services.AddSingleton<IMemoryWorkQueue, MemoryWorkQueue>();
builder.Services.AddSingleton<ToolApprovalService>();
builder.Services.AddScoped<MemoryContextBuilder>();
builder.Services.AddHostedService<MemoryExtractionWorker>();
builder.Services.AddTelemetry(builder.Configuration);

var app = builder.Build();

if (jwtSettings.IsEphemeralKey)
{
    app.Logger.LogWarning(
        "Authentication:Jwt:Key is not set. Using an ephemeral development signing key; active sessions will be invalid after restart.");
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.EnsureCreated();
    EnsureAssistantSchema(db);
    EnsureAgentMemorySchema(db);

    var nc = scope.ServiceProvider.GetRequiredService<NeurocentricAI.Api.Data.AppDbContext>();
    EnsureNeurocentricSchema(nc);
}

app.UseDefaultFiles();
app.MapStaticAssets();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    // Build a simple HTTP request pipeline (omitting OpenAI).
    // - Creates an HttpClient with sensible defaults
    // - Performs a test request to the configured GenerativeAI endpoint (fallback to example URL)
    var endpoint = app.Configuration["GenerativeAI:Endpoint"] ?? "https://example.com/api/health";

    object value = Task.Run(async () =>
    {
        using var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NuRavenCorpLLM/Dev");
        http.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

        async Task<HttpResponseMessage> SendWithRetriesAsync(HttpRequestMessage req, int maxRetries = 3)
        {
            var delay = TimeSpan.FromSeconds(1);
            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    var resp = await http.SendAsync(req);
                    if (resp.IsSuccessStatusCode || (int)resp.StatusCode < 500) return resp;
                }
                catch (HttpRequestException) when (i < maxRetries - 1)
                {
                    // transient network error - retry
                }

                await Task.Delay(delay);
                delay = delay * 2;
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            {
                ReasonPhrase = "Retries exhausted"
            };
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        var response = await SendWithRetriesAsync(request);
        var content = await response.Content.ReadAsStringAsync();

        app.Logger.LogInformation("Dev HTTP pipeline test to {Endpoint} returned {StatusCode}", endpoint, response.StatusCode);

        return new
        {
            Endpoint = endpoint,
            StatusCode = response.StatusCode,
            BodySnippet = content?.Length > 200 ? content.Substring(0, 200) : content
        };
    }).GetAwaiter().GetResult();
}

app.UseHttpsRedirection();
app.UseResponseCompression();
app.UseResponseCaching();
app.UseMiddleware<RoutePerformanceMiddleware>();

app.Use(async (context, next) =>
{
    await next();

    if (context.Response.StatusCode != StatusCodes.Status200OK || context.Response.Headers.ContainsKey("Cache-Control"))
    {
        return;
    }

    var path = context.Request.Path.Value ?? string.Empty;
    if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Headers["Cache-Control"] = "public,max-age=86400";
    }
});

app.UseCors("FrontendDev");

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<NeurocentricAI.Api.Observability.AuditMiddleware>();

app.MapControllers();
app.MapHub<AssistantHub>("/hubs/assistant");
app.MapHub<AiDataHub>("/hubs/ai-data");
app.MapHub<AgencyHub>("/hubs/agency");
app.MapHub<AgentHub>("/hubs/agent");
app.MapHub<NuRavenCorpLLM.Hubs.MediaAgentHub>("/hubs/media-agent");
app.MapHub<NuRavenCorpLLM.Hubs.NotificationHub>("/hubs/notifications");
app.MapHub<NuRavenCorpLLM.Hubs.MediaHub>("/hubs/media");
app.MapHub<NuRavenCorpLLM.Hubs.AiControlHub>("/hubs/ai-control");
app.MapHub<NeurocentricAI.Api.Chat.ChatHub>("/hubs/chat");
app.MapHub<NeurocentricAI.Api.Ingestion.IngestionHub>("/hubs/ingestion");
NeurocentricAI.Api.Ingestion.IngestionEndpoints.MapIngestionEndpoints(app);
NeurocentricAI.Api.Conversations.ConversationEndpoints.MapConversationEndpoints(app);
NeurocentricAI.Api.KnowledgeBases.KnowledgeBaseEndpoints.MapKnowledgeBaseEndpoints(app);
NeurocentricAI.Api.Chunks.ChunkEndpoints.MapChunkEndpoints(app);
NeurocentricAI.Api.Feedback.RoutingFeedbackEndpoints.MapRoutingFeedbackEndpoints(app);

app.MapFallbackToFile("/index.html");

app.Run();

static void ExecuteSqlScript(DbContext db, string sql)
{
    var connection = db.Database.GetDbConnection();
    var shouldClose = connection.State != System.Data.ConnectionState.Open;
    if (shouldClose)
    {
        connection.Open();
    }

    try
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
    finally
    {
        if (shouldClose)
        {
            connection.Close();
        }
    }
}

static void EnsureAssistantSchema(ApplicationDbContext db)
{
    const string sql = """
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS assistant_conversations (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL,
    "Title" character varying(255) NOT NULL DEFAULT '',
    "Channel" integer NOT NULL DEFAULT 0,
    "Persona" integer NOT NULL DEFAULT 0,
    "IsVoiceEnabled" boolean NOT NULL DEFAULT true,
    "IsWebGroundingEnabled" boolean NOT NULL DEFAULT true,
    "IsLearningEnabled" boolean NOT NULL DEFAULT true,
    "VoiceId" text NULL,
    "SystemPromptOverride" text NULL,
    "MessageCount" integer NOT NULL DEFAULT 0,
    "TokenUsage" integer NOT NULL DEFAULT 0,
    "LastMessageAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS assistant_messages (
    "Id" uuid PRIMARY KEY,
    "ConversationId" uuid NOT NULL,
    "UserId" uuid NULL,
    "Role" integer NOT NULL DEFAULT 0,
    "Content" text NOT NULL DEFAULT '',
    "AudioUrl" text NULL,
    "AudioDurationMs" integer NULL,
    "Transcript" text NULL,
    "PromptTokens" integer NOT NULL DEFAULT 0,
    "CompletionTokens" integer NOT NULL DEFAULT 0,
    "LatencyMs" integer NOT NULL DEFAULT 0,
    "Citations" jsonb NULL,
    "ToolCalls" jsonb NULL,
    "Metadata" jsonb NULL,
    "Status" integer NOT NULL DEFAULT 1,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM information_schema.table_constraints
        WHERE constraint_name = 'FK_assistant_messages_conv'
          AND table_name = 'assistant_messages'
    ) THEN
        ALTER TABLE assistant_messages
            ADD CONSTRAINT "FK_assistant_messages_conv"
            FOREIGN KEY ("ConversationId")
            REFERENCES assistant_conversations ("Id")
            ON DELETE CASCADE;
    END IF;
END $$;

CREATE TABLE IF NOT EXISTS assistant_knowledge (
    "Id" uuid PRIMARY KEY,
    "Title" character varying(500) NOT NULL DEFAULT '',
    "Content" text NOT NULL DEFAULT '',
    "ContentHash" text NOT NULL DEFAULT '',
    "Source" character varying(100) NOT NULL DEFAULT 'wiseravenshare',
    "SourceUrl" character varying(2000) NULL,
    "SourceId" character varying(500) NULL,
    "Category" character varying(100) NULL,
    "Tags" text[] NULL,
    "IsPublic" boolean NOT NULL DEFAULT true,
    "IsApproved" boolean NOT NULL DEFAULT false,
    "ApprovedBy" uuid NULL,
    "Metadata" jsonb NULL,
    "TokenCount" integer NOT NULL DEFAULT 0,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

ALTER TABLE assistant_knowledge ADD COLUMN IF NOT EXISTS embedding vector(1536);

CREATE TABLE IF NOT EXISTS assistant_learning_samples (
    "Id" uuid PRIMARY KEY,
    "Source" integer NOT NULL DEFAULT 0,
    "Status" integer NOT NULL DEFAULT 0,
    "UserPrompt" text NOT NULL DEFAULT '',
    "AssistantResponse" text NULL,
    "IdealResponse" text NULL,
    "Context" text NULL,
    "Metadata" jsonb NULL,
    "ContentHash" text NULL,
    "QualityScore" real NULL,
    "ConversationId" uuid NULL,
    "MessageId" uuid NULL,
    "SourceUserId" uuid NULL,
    "UsedInTrainingAt" timestamp with time zone NULL,
    "TrainingBatchId" text NULL,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS assistant_preference_samples (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NULL,
    "ConversationId" uuid NULL,
    "MessageId" uuid NULL,
    "Prompt" text NOT NULL DEFAULT '',
    "ChosenResponse" text NOT NULL DEFAULT '',
    "RejectedResponse" text NOT NULL DEFAULT '',
    "Source" character varying(80) NOT NULL DEFAULT 'feedback',
    "PreferenceStrength" real NULL,
    "IsUsedInTraining" boolean NOT NULL DEFAULT false,
    "UsedInTrainingAt" timestamp with time zone NULL,
    "TrainingBatchId" text NULL,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS assistant_feedback (
    "Id" uuid PRIMARY KEY,
    "MessageId" uuid NOT NULL,
    "UserId" uuid NULL,
    "Vote" integer NOT NULL DEFAULT 0,
    "Rating" integer NULL,
    "Comment" character varying(2000) NULL,
    "CorrectedResponse" text NULL,
    "IsUsedInTraining" boolean NOT NULL DEFAULT false,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

ALTER TABLE assistant_feedback ADD COLUMN IF NOT EXISTS "IsUsedInTraining" boolean NOT NULL DEFAULT false;

CREATE TABLE IF NOT EXISTS agency_extensions (
    "Id" uuid PRIMARY KEY,
    "Key" character varying(80) NOT NULL,
    "DisplayName" character varying(120) NOT NULL DEFAULT '',
    "BaseUrl" character varying(2000) NULL,
    "RouterPath" character varying(200) NOT NULL DEFAULT '/agent/router/execute',
    "SchemaPath" character varying(200) NOT NULL DEFAULT '/agent/tools/schema',
    "MetadataJson" character varying(4000) NULL,
    "IsEnabled" boolean NOT NULL DEFAULT true,
    "IsAgencyExtension" boolean NOT NULL DEFAULT true,
    "LastHealthyAt" timestamp with time zone NULL,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_agency_extensions_key" ON agency_extensions ("Key");
CREATE INDEX IF NOT EXISTS "IX_agency_extensions_enabled_key" ON agency_extensions ("IsEnabled", "Key");

CREATE TABLE IF NOT EXISTS user_identity_profiles (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL,
    "PreferredName" character varying(120) NULL,
    "LegalName" character varying(120) NULL,
    "Alias" character varying(120) NULL,
    "Notes" character varying(2000) NULL,
    "UsePreferredName" boolean NOT NULL DEFAULT true,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_user_identity_profiles_userid" ON user_identity_profiles ("UserId");

CREATE TABLE IF NOT EXISTS system_identity_records (
    "Id" uuid PRIMARY KEY,
    "Key" character varying(120) NOT NULL,
    "Value" character varying(2000) NOT NULL DEFAULT '',
    "Description" character varying(500) NULL,
    "IsLocked" boolean NOT NULL DEFAULT false,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_system_identity_records_key" ON system_identity_records ("Key");
CREATE INDEX IF NOT EXISTS "IX_assistant_conversations_user_deleted_lastmessage"
    ON assistant_conversations ("UserId", "IsDeleted", "LastMessageAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_messages_conversation_deleted_created"
    ON assistant_messages ("ConversationId", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_messages_conversation_role_deleted_created"
    ON assistant_messages ("ConversationId", "Role", "IsDeleted", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_feedback_training_queue"
    ON assistant_feedback ("IsUsedInTraining", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_learning_samples_status_deleted_created"
    ON assistant_learning_samples ("Status", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_learning_samples_message_deleted_created"
    ON assistant_learning_samples ("MessageId", "IsDeleted", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_preference_samples_training_queue"
    ON assistant_preference_samples ("IsUsedInTraining", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_preference_samples_conversation_deleted_created"
    ON assistant_preference_samples ("ConversationId", "IsDeleted", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_preference_samples_user_deleted_created"
    ON assistant_preference_samples ("UserId", "IsDeleted", "CreatedAt" DESC);

CREATE TABLE IF NOT EXISTS media_agent_sessions (
    "Id"                uuid PRIMARY KEY,
    "SessionRef"        character varying(80) NOT NULL,
    "Platform"          integer NOT NULL DEFAULT 0,
    "UserId"            uuid NOT NULL,
    "ExternalSessionRef" character varying(200) NULL,
    "ExtensionKey"      character varying(80) NOT NULL DEFAULT 'wiseravenshare',
    "Status"            integer NOT NULL DEFAULT 0,
    "TurnCount"         integer NOT NULL DEFAULT 0,
    "HistoryJson"       text NOT NULL DEFAULT '[]',
    "EndedAt"           timestamp with time zone NULL,
    "CreatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"         boolean NOT NULL DEFAULT false,
    "DeletedAt"         timestamp with time zone NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_media_agent_sessions_sessionref"
    ON media_agent_sessions ("SessionRef");
CREATE INDEX IF NOT EXISTS "IX_media_agent_sessions_user_status_created"
    ON media_agent_sessions ("UserId", "Status", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_media_agent_sessions_externalref_extension"
    ON media_agent_sessions ("ExternalSessionRef", "ExtensionKey")
    WHERE "ExternalSessionRef" IS NOT NULL;

CREATE TABLE IF NOT EXISTS media_agent_turns (
    "Id"              uuid PRIMARY KEY,
    "SessionId"       uuid NOT NULL,
    "TurnIndex"       integer NOT NULL DEFAULT 0,
    "UserInput"       text NOT NULL DEFAULT '',
    "AssistantText"   text NULL,
    "ToolCallsJson"   jsonb NULL,
    "ToolResultsJson" jsonb NULL,
    "HasError"        boolean NOT NULL DEFAULT false,
    "ErrorMessage"    character varying(2000) NULL,
    "LatencyMs"       integer NOT NULL DEFAULT 0,
    "CreatedAt"       timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"       timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"       boolean NOT NULL DEFAULT false,
    "DeletedAt"       timestamp with time zone NULL,
    CONSTRAINT "FK_media_agent_turns_session" FOREIGN KEY ("SessionId")
        REFERENCES media_agent_sessions ("Id") ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS "IX_media_agent_turns_session_index"
    ON media_agent_turns ("SessionId", "TurnIndex");

CREATE TABLE IF NOT EXISTS karaoke_tracks (
    "Id"        uuid PRIMARY KEY,
    "Title"     character varying(160)  NOT NULL DEFAULT '',
    "Artist"    character varying(160)  NULL,
    "TrackUrl"  character varying(2000) NULL,
    "Source"    character varying(80)   NOT NULL DEFAULT 'karaoke_tracks',
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS karaoke_song_files (
    "Id"          uuid PRIMARY KEY,
    "OwnerUserId" uuid NOT NULL,
    "Title"       character varying(160)  NOT NULL DEFAULT '',
    "Artist"      character varying(160)  NULL,
    "FileUrl"     character varying(2000) NOT NULL DEFAULT '',
    "IsPublic"    boolean NOT NULL DEFAULT false,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS live_stream_sessions (
    "Id"          uuid PRIMARY KEY,
    "OwnerUserId" uuid NOT NULL,
    "StreamTitle" character varying(160) NOT NULL DEFAULT '',
    "Scene"       character varying(80)  NOT NULL DEFAULT 'default',
    "IsLive"      boolean NOT NULL DEFAULT false,
    "MicMuted"    boolean NOT NULL DEFAULT false,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS podcast_session_members (
    "Id"          uuid PRIMARY KEY,
    "OwnerUserId" uuid NOT NULL,
    "SessionRef"  character varying(120) NOT NULL DEFAULT 'default',
    "DisplayName" character varying(140) NOT NULL DEFAULT '',
    "Role"        integer NOT NULL DEFAULT 1,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone NULL
);

CREATE TABLE IF NOT EXISTS podcast_writer_ai_script_sessions (
    "Id"                      uuid PRIMARY KEY,
    "OwnerUserId"             uuid NOT NULL,
    "SessionRef"              character varying(120) NOT NULL DEFAULT 'default',
    "MemberId"                uuid NULL,
    "WriterDisplayName"       character varying(140) NOT NULL DEFAULT '',
    "Subject"                 character varying(280) NOT NULL DEFAULT '',
    "Audience"                character varying(140) NULL,
    "Objective"               character varying(140) NULL,
    "Tone"                    character varying(80) NOT NULL DEFAULT 'conversational',
    "DeliveryIntervalMinutes" integer NOT NULL DEFAULT 15,
    "Status"                  integer NOT NULL DEFAULT 0,
    "QuestionsJson"           character varying(8000) NOT NULL DEFAULT '[]',
    "AnswersJson"             character varying(12000) NOT NULL DEFAULT '{}',
    "DraftScript"             text NULL,
    "ApprovedScript"          text NULL,
    "LastDeliveredAt"         timestamp with time zone NULL,
    "NextDeliveryAt"          timestamp with time zone NULL,
    "DeliveryCount"           integer NOT NULL DEFAULT 0,
    "CreatedAt"               timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"               timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"               boolean NOT NULL DEFAULT false,
    "DeletedAt"               timestamp with time zone NULL
);

CREATE INDEX IF NOT EXISTS "IX_karaoke_tracks_title" ON karaoke_tracks ("Title");
CREATE INDEX IF NOT EXISTS "IX_karaoke_tracks_artist" ON karaoke_tracks ("Artist");
CREATE INDEX IF NOT EXISTS "IX_karaoke_song_files_owner_public_created"
    ON karaoke_song_files ("OwnerUserId", "IsPublic", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_karaoke_song_files_title"
    ON karaoke_song_files ("Title");
CREATE INDEX IF NOT EXISTS "IX_live_stream_sessions_owner_live_updated"
    ON live_stream_sessions ("OwnerUserId", "IsLive", "UpdatedAt" DESC);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_podcast_session_members_owner_session_display"
    ON podcast_session_members ("OwnerUserId", "SessionRef", "DisplayName");
CREATE INDEX IF NOT EXISTS "IX_podcast_session_members_owner_session_role_created"
    ON podcast_session_members ("OwnerUserId", "SessionRef", "Role", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_podcast_writer_ai_owner_session_status_created"
    ON podcast_writer_ai_script_sessions ("OwnerUserId", "SessionRef", "Status", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_podcast_writer_ai_owner_next_delivery"
    ON podcast_writer_ai_script_sessions ("OwnerUserId", "NextDeliveryAt");
""";

    ExecuteSqlScript(db, sql);

    if (!db.SystemIdentityRecords.Any(x => x.Key == "creator.primary_name"))
    {
        db.SystemIdentityRecords.Add(new SystemIdentityRecord
        {
            Key = "creator.primary_name",
            Value = "Arnold Spence",
            Description = "Primary creator identity used in highest-priority memory.",
            IsLocked = true
        });
    }

    if (!db.SystemIdentityRecords.Any(x => x.Key == "creator.role"))
    {
        db.SystemIdentityRecords.Add(new SystemIdentityRecord
        {
            Key = "creator.role",
            Value = "Creator",
            Description = "Role label for the creator identity.",
            IsLocked = true
        });
    }

    if (!db.AgencyExtensions.Any(x => x.Key == "wiseravenshare"))
    {
        db.AgencyExtensions.Add(new AgencyExtension
        {
            Key = "wiseravenshare",
            DisplayName = "Wiseravenshare",
            BaseUrl = "https://wiseravenshare.com",
            RouterPath = "/agent/router/execute",
            SchemaPath = "/agent/tools/schema",
            IsEnabled = true,
            IsAgencyExtension = true,
            MetadataJson = """{"description":"Primary Wiseravenshare agency extension","platforms":["podcast","karaoke","golive"]}"""
        });
    }

    if (!db.AgencyExtensions.Any(x => x.Key == "wiseravenstream"))
    {
        db.AgencyExtensions.Add(new AgencyExtension
        {
            Key = "wiseravenstream",
            DisplayName = "Wiseravenstream",
            BaseUrl = "https://wiseravenstream.com",
            RouterPath = "/agent/router/execute",
            SchemaPath = "/agent/router/schemas",
            IsEnabled = true,
            IsAgencyExtension = true,
            MetadataJson = """{"description":"Primary Wiseravenstream streaming extension","platforms":["golive","library","pages"]}"""
        });
    }

    // Platform-specific extension registrations so each platform is independently addressable
    var platformExtensions = new[]
    {
        ("wiseravenshare-podcast", "Wiseravenshare Podcast", "/agent/podcast/execute",  "/agent/podcast/schemas",  """{"platform":"podcast","capabilities":["chapter_markers","research_notes","clip_highlights","co_host","audience_qa","member_roles","writer_ai_help"]}"""),
        ("wiseravenshare-karaoke", "Wiseravenshare Karaoke", "/agent/karaoke/execute",  "/agent/karaoke/schemas",  """{"platform":"karaoke","capabilities":["tempo","lyric_speed","queue","vocal_key","audio_effects","scoring","transcribe_and_play_instrumental"]}"""),
        ("wiseravenshare-golive",  "Wiseravenshare Go Live", "/agent/golive/execute",   "/agent/golive/schemas",   """{"platform":"golive","capabilities":["overlays","camera","mute","blur","chat_moderation","audience_summary"]}"""),
        ("wiseravenstream-golive", "Wiseravenstream Go Live", "/agent/router/execute",   "/agent/router/schemas",   """{"platform":"golive","capabilities":["overlay","camera","mute","containers","publish","move_content"]}"""),
    };

    foreach (var (key, name, routerPath, schemaPath, meta) in platformExtensions)
    {
        if (!db.AgencyExtensions.Any(x => x.Key == key))
        {
            var baseUrl = key.StartsWith("wiseravenstream", StringComparison.Ordinal)
                ? "https://wiseravenstream.com"
                : "https://wiseravenshare.com";

            db.AgencyExtensions.Add(new AgencyExtension
            {
                Key = key,
                DisplayName = name,
                BaseUrl = baseUrl,
                RouterPath = routerPath,
                SchemaPath = schemaPath,
                IsEnabled = true,
                IsAgencyExtension = true,
                MetadataJson = meta
            });
        }
    }

    // Wiseravenshare integration identity records
    var identitySeeds = new[]
    {
        ("integration.wiseravenshare.name",    "Wiseravenshare",             "Display name of the primary Wiseravenshare extension."),
        ("integration.wiseravenshare.base_url", "https://wiseravenshare.com", "Base URL for Wiseravenshare API calls."),
        ("integration.wiseravenshare.platforms","podcast,karaoke,golive",     "Comma-separated media platforms enabled on Wiseravenshare."),
        ("integration.wiseravenstream.name",    "Wiseravenstream",             "Display name of the primary Wiseravenstream extension."),
        ("integration.wiseravenstream.base_url","https://wiseravenstream.com", "Base URL for Wiseravenstream API calls."),
        ("integration.wiseravenstream.platforms","golive,library,pages",       "Comma-separated media platforms enabled on Wiseravenstream."),
        ("agent.max_tools_per_turn",            "5",                          "Maximum tool calls the media agent may make in one turn."),
        ("agent.max_history_messages",          "24",                         "Sliding context window size for media agent sessions."),
    };

    foreach (var (key, value, description) in identitySeeds)
    {
        if (!db.SystemIdentityRecords.Any(x => x.Key == key))
        {
            db.SystemIdentityRecords.Add(new SystemIdentityRecord
            {
                Key = key,
                Value = value,
                Description = description,
                IsLocked = false
            });
        }
    }

    if (db.ChangeTracker.HasChanges())
    {
        db.SaveChanges();
    }
}

static void EnsureAgentMemorySchema(ApplicationDbContext db)
{
    const string sql = """
    CREATE EXTENSION IF NOT EXISTS vector;

    CREATE TABLE IF NOT EXISTS agent_chat_sessions (
        "SessionId" uuid PRIMARY KEY,
        "UserId" uuid NOT NULL,
        "AgentId" character varying(120) NOT NULL,
        "Title" character varying(160) NOT NULL DEFAULT 'New Conversation',
        "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
        "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS "IX_agent_chat_sessions_user_agent_updated"
        ON agent_chat_sessions ("UserId", "AgentId", "UpdatedAt" DESC);

    CREATE TABLE IF NOT EXISTS agent_chat_messages (
        "Id" uuid PRIMARY KEY,
        "SessionId" uuid NOT NULL,
        "UserId" uuid NOT NULL,
        "AgentId" character varying(120) NOT NULL,
        "Role" character varying(24) NOT NULL,
        "Content" text NOT NULL,
        "IsSummarized" boolean NOT NULL DEFAULT false,
        "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS "IX_agent_chat_messages_session_summary_created"
        ON agent_chat_messages ("SessionId", "IsSummarized", "CreatedAt");
    CREATE INDEX IF NOT EXISTS "IX_agent_chat_messages_user_agent_created"
        ON agent_chat_messages ("UserId", "AgentId", "CreatedAt" DESC);

    CREATE TABLE IF NOT EXISTS agent_session_summaries (
        "SessionId" uuid PRIMARY KEY,
        "SummaryText" text NOT NULL DEFAULT '',
        "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS agent_user_memories (
        "Id" uuid PRIMARY KEY,
        "UserId" uuid NOT NULL,
        "AgentId" character varying(120) NULL,
        "Fact" text NOT NULL,
        "Category" character varying(48) NOT NULL DEFAULT 'general',
        "Embedding" vector(1536) NOT NULL,
        "IsPinned" boolean NOT NULL DEFAULT false,
        "AccessCount" integer NOT NULL DEFAULT 1,
        "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
        "LastAccessedAt" timestamp with time zone NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS "IX_agent_user_memories_user_agent"
        ON agent_user_memories ("UserId", "AgentId");
    CREATE INDEX IF NOT EXISTS "IX_agent_user_memories_embedding_hnsw"
        ON agent_user_memories USING hnsw ("Embedding" vector_cosine_ops);

    CREATE TABLE IF NOT EXISTS agent_knowledge_chunks (
        "Id" uuid PRIMARY KEY,
        "UserId" uuid NOT NULL,
        "AgentId" character varying(120) NULL,
        "FileName" character varying(260) NOT NULL,
        "ChunkIndex" integer NOT NULL,
        "Content" text NOT NULL,
        "Embedding" vector(1536) NOT NULL,
        "UploadedAt" timestamp with time zone NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_user_agent"
        ON agent_knowledge_chunks ("UserId", "AgentId");
    CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_user_file"
        ON agent_knowledge_chunks ("UserId", "FileName");
    CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_embedding_hnsw"
        ON agent_knowledge_chunks USING hnsw ("Embedding" vector_cosine_ops);
    """;

    ExecuteSqlScript(db, sql);
}

static void EnsureNeurocentricSchema(NeurocentricAI.Api.Data.AppDbContext db)
{
    const string sql = """
CREATE EXTENSION IF NOT EXISTS vector;
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

CREATE TABLE IF NOT EXISTS nc_knowledge_bases (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    "Name" character varying(200) NOT NULL DEFAULT '',
    "CreatedUtc" timestamp with time zone NOT NULL DEFAULT NOW()
);

ALTER TABLE nc_knowledge_bases
    ADD COLUMN IF NOT EXISTS "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000';

CREATE TABLE IF NOT EXISTS nc_conversations (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    "KnowledgeBaseId" uuid NULL,
    "Title" character varying(200) NOT NULL DEFAULT '',
    "CreatedUtc" timestamp with time zone NOT NULL DEFAULT NOW()
);

ALTER TABLE nc_conversations
    ADD COLUMN IF NOT EXISTS "KnowledgeBaseId" uuid NULL;
ALTER TABLE nc_conversations
    ADD COLUMN IF NOT EXISTS "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000';

CREATE TABLE IF NOT EXISTS nc_messages (
    "Id" uuid PRIMARY KEY,
    "ConversationId" uuid NOT NULL,
    "Role" character varying(16) NOT NULL DEFAULT '',
    "Text" text NOT NULL DEFAULT '',
    "CitationsJson" text NULL,
    "CreatedUtc" timestamp with time zone NOT NULL DEFAULT NOW()
);

ALTER TABLE nc_messages
    ADD COLUMN IF NOT EXISTS "CitationsJson" text NULL;

CREATE TABLE IF NOT EXISTS nc_documents (
    "Id" uuid PRIMARY KEY,
    "KnowledgeBaseId" uuid NULL,
    "FileName" character varying(260) NOT NULL DEFAULT '',
    "ContentType" character varying(200) NULL,
    "StoragePath" character varying(1200) NOT NULL DEFAULT '',
    "Status" character varying(32) NOT NULL DEFAULT 'pending',
    "Error" text NULL,
    "CreatedUtc" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS nc_chunks (
    "Id" uuid PRIMARY KEY,
    "DocumentId" uuid NOT NULL,
    "KnowledgeBaseId" uuid NULL,
    "Text" text NOT NULL DEFAULT '',
    "Embedding" vector(768) NOT NULL
);

ALTER TABLE nc_documents
    ADD COLUMN IF NOT EXISTS "KnowledgeBaseId" uuid NULL;
ALTER TABLE nc_chunks
    ADD COLUMN IF NOT EXISTS "KnowledgeBaseId" uuid NULL;

UPDATE nc_documents
SET "KnowledgeBaseId" = '00000000-0000-0000-0000-000000000001'
WHERE "KnowledgeBaseId" IS NULL;

UPDATE nc_chunks c
SET "KnowledgeBaseId" = COALESCE(d."KnowledgeBaseId", '00000000-0000-0000-0000-000000000001')
FROM nc_documents d
WHERE c."DocumentId" = d."Id"
  AND c."KnowledgeBaseId" IS NULL;

ALTER TABLE nc_documents
    ALTER COLUMN "KnowledgeBaseId" SET NOT NULL;
ALTER TABLE nc_chunks
    ALTER COLUMN "KnowledgeBaseId" SET NOT NULL;

ALTER TABLE nc_chunks
    ADD COLUMN IF NOT EXISTS "SearchVector" tsvector
    GENERATED ALWAYS AS (to_tsvector('english', COALESCE("Text", ''))) STORED;

CREATE TABLE IF NOT EXISTS nc_routing_feedback (
    "Id" uuid PRIMARY KEY,
    "QueryText" text NOT NULL DEFAULT '',
    "ChosenTarget" character varying(64) NOT NULL DEFAULT '',
    "Accepted" boolean NOT NULL DEFAULT FALSE,
    "CreatedUtc" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS "IX_nc_messages_conversation_created"
    ON nc_messages ("ConversationId", "CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_chunks_document"
    ON nc_chunks ("DocumentId");
CREATE INDEX IF NOT EXISTS "IX_nc_conversations_kb"
    ON nc_conversations ("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_conversations_user"
    ON nc_conversations ("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_documents_kb"
    ON nc_documents ("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_chunks_kb"
    ON nc_chunks ("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_knowledge_bases_user"
    ON nc_knowledge_bases ("UserId");
CREATE INDEX IF NOT EXISTS "ix_nc_chunks_search"
    ON nc_chunks USING GIN ("SearchVector");
CREATE INDEX IF NOT EXISTS "IX_nc_routing_feedback_created"
    ON nc_routing_feedback ("CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_routing_feedback_target_accepted"
    ON nc_routing_feedback ("ChosenTarget", "Accepted");

CREATE TABLE IF NOT EXISTS nc_audit_entries (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NULL,
    "Path" character varying(500) NOT NULL DEFAULT '',
    "Method" character varying(10) NOT NULL DEFAULT '',
    "StatusCode" integer NOT NULL DEFAULT 0,
    "Ip" character varying(64) NULL,
    "Timestamp" timestamp with time zone NOT NULL DEFAULT NOW()
);

ALTER TABLE nc_audit_entries ADD COLUMN IF NOT EXISTS "UserId" uuid NULL;
ALTER TABLE nc_audit_entries ADD COLUMN IF NOT EXISTS "StatusCode" integer NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS nc_query_logs (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    "ConversationId" uuid NOT NULL,
    "Query" text NOT NULL DEFAULT '',
    "KnowledgeBaseId" uuid NULL,
    "RetrievedChunkIdsJson" text NULL,
    "CitedChunkIdsJson" text NULL,
    "ModelTarget" character varying(64) NOT NULL DEFAULT '',
    "UserRating" integer NULL,
    "CreatedUtc" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS "IX_nc_audit_entries_user"
    ON nc_audit_entries ("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_audit_entries_timestamp"
    ON nc_audit_entries ("Timestamp");
CREATE INDEX IF NOT EXISTS "IX_nc_query_logs_user_created"
    ON nc_query_logs ("UserId", "CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_query_logs_conversation"
    ON nc_query_logs ("ConversationId");

CREATE TABLE IF NOT EXISTS cross_site_journal_log (
    id uuid PRIMARY KEY DEFAULT uuid_generate_v4(),
    source_site character varying(80) NOT NULL,
    event_type character varying(120) NOT NULL,
    payload_json text NOT NULL DEFAULT '{}',
    created_at timestamp with time zone NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS "IX_cross_site_journal_site_type"
    ON cross_site_journal_log (source_site, event_type, created_at DESC);
""";
    ExecuteSqlScript(db, sql);
}
