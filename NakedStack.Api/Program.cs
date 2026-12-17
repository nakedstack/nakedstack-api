using NakedStack.Api.Ai;
using NakedStack.Api.Configuration;
using NakedStack.Api.Data;
using NakedStack.Api.Endpoints;
using NakedStack.Api.Rag;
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
builder.Services.AddSingleton<PageAiDecider>();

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
app.MapAiEndpoints();
app.MapConceptMapEndpoints();
app.MapRagEndpoints();

app.Run();
