using NakedStack.Api.Agents;
using NakedStack.Api.Ai;
using NakedStack.Api.ConceptMap;
using NakedStack.Api.Configuration;
using NakedStack.Api.Data;
using NakedStack.Api.Endpoints;
using NakedStack.Api.Rag;
using NakedStack.Api.Skills;
using NakedStack.Contracts;

// Carica .env come fallback (chiave LLM, DATABASE_URL, CORS) prima di costruire l'applicazione.
EnvFile.Load(AppContext.BaseDirectory);
EnvFile.Load(Directory.GetCurrentDirectory());

var builder = WebApplication.CreateBuilder(args);

Db.Configure(builder.Configuration);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = NakedStackJson.Options.PropertyNamingPolicy;
    options.SerializerOptions.DefaultIgnoreCondition = NakedStackJson.Options.DefaultIgnoreCondition;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});

builder.Services.AddHttpClient<LlmClient>();
builder.Services.AddHttpClient<EmbeddingsClient>();
builder.Services.AddHttpClient<JevClient>();
builder.Services.AddSingleton<RagService>();

// Agenti e skill della biblioteca: aggiungere un agente significa registrare un nuovo IAgent.
builder.Services.AddTransient<PagePlacementDecider>();
builder.Services.AddTransient<PageTopicMatcher>();
builder.Services.AddTransient<ContentProfileService>();
builder.Services.AddTransient<DetailLevelDecider>();
builder.Services.AddTransient<MessageIntentDecider>();
builder.Services.AddTransient<TopicScopeDecider>();
builder.Services.AddTransient<PageLinkService>();
builder.Services.AddTransient<ParentPageIntegrationDecider>();
builder.Services.AddTransient<RelatedPageContentDecider>();
builder.Services.AddTransient<PageContentIntegrator>();
builder.Services.AddTransient<PageAiDecider>();
builder.Services.AddTransient<ConceptMapGenerator>();
builder.Services.AddTransient<SearchLibrarySkill>();
builder.Services.AddTransient<CreatePageSkill>();
builder.Services.AddTransient<CreateFolderSkill>();
builder.Services.AddTransient<MoveItemSkill>();
builder.Services.AddTransient<ReorganizeLibrarySkill>();
builder.Services.AddTransient<UpdatePageSkill>();
builder.Services.AddTransient<CreateGraphSkill>();
builder.Services.AddTransient<UpdateGraphSkill>();
builder.Services.AddTransient<ClarificationSkill>();
builder.Services.AddTransient<StoreInformationSkill>();
// Gli agenti sono registrati sia per tipo concreto (usato dagli endpoint dedicati) sia come IAgent (catalogo e router).
builder.Services.AddTransient<LibrarianAgent>();
builder.Services.AddTransient<ClarificationAgent>();
builder.Services.AddTransient<GuardianAgent>();
builder.Services.AddTransient<MemoryAgent>();
builder.Services.AddTransient<TutorAgent>();
builder.Services.AddTransient<WriterAgent>();
builder.Services.AddTransient<OrganizerAgent>();
builder.Services.AddTransient<ResearcherAgent>();
builder.Services.AddTransient<ResumeAgent>();
builder.Services.AddTransient<CartographerAgent>();
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<LibrarianAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<ClarificationAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<GuardianAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<MemoryAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<TutorAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<WriterAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<OrganizerAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<ResearcherAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<ResumeAgent>());
builder.Services.AddTransient<IAgent>(sp => sp.GetRequiredService<CartographerAgent>());
builder.Services.AddTransient<AgentRegistry>();
builder.Services.AddTransient<AgentRouter>();
builder.Services.AddTransient<AskService>();

var allowedOrigins = (ConfigValue.FirstNonEmpty(builder.Configuration, "CORS_ORIGINS") ?? "http://localhost:3000")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();

app.UseCors();

// Gestione errori uniforme: risponde sempre con { error: "..." }.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Unhandled error on {Path}", context.Request.Path);
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new NakedStack.Contracts.Legacy.ErrorResponse { Error = ex.Message });
        }
    }
});

await SchemaInitializer.InitializeAsync();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapPagesEndpoints();
app.MapBlocksEndpoints();
app.MapAgentsEndpoints();
app.MapAiEndpoints();
app.MapConceptMapEndpoints();
app.MapRagEndpoints();

app.Run();
