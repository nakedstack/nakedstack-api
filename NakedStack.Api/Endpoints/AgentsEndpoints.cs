using System.Text.Json;
using System.Threading.Channels;
using NakedStack.Api.Agents;
using NakedStack.Contracts;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint degli agenti della biblioteca: catalogo e richiesta unificata all'assistente.</summary>
public static class AgentsEndpoints
{
    public static void MapAgentsEndpoints(this WebApplication app)
    {
        // Catalogo del personale della biblioteca: agenti e relative skill.
        app.MapGet("/api/agents", (AgentRegistry registry) =>
            Results.Ok(new AgentsResponse { Agents = registry.Describe() }));

        // Richiesta unificata: il Bibliotecario sceglie l'agente con JEV in base al contesto di vista.
        app.MapPost("/api/ai/ask", async (AskRequest body, AskService askService, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message)) return ApiResults.BadRequest("message is required");
            var response = await askService.AskAsync(body, new WorkTrace(), ct);
            return Results.Ok(response);
        });

        // Richiesta unificata con streaming delle attivita (JEV, agenti, skill) in tempo reale.
        app.MapPost("/api/ai/ask/stream", async (HttpContext http, AskRequest body, AskService askService, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message))
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                await http.Response.WriteAsJsonAsync(new { error = "message is required" }, ct);
                return;
            }

            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers.Connection = "keep-alive";

            var channel = Channel.CreateUnbounded<WorkStep>();
            var trace = new WorkTrace(step => channel.Writer.TryWrite(step));

            var writerTask = Task.Run(async () =>
            {
                await foreach (var step in channel.Reader.ReadAllAsync(ct))
                {
                    var json = JsonSerializer.Serialize(step, NakedStackJson.Options);
                    await http.Response.WriteAsync($"event: step\ndata: {json}\n\n", ct);
                    await http.Response.Body.FlushAsync(ct);
                }
            }, ct);

            try
            {
                var response = await askService.AskAsync(body, trace, ct);
                channel.Writer.Complete();
                await writerTask;

                var resultJson = JsonSerializer.Serialize(response, NakedStackJson.Options);
                await http.Response.WriteAsync($"event: result\ndata: {resultJson}\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }
            catch (Exception ex)
            {
                channel.Writer.Complete();
                try { await writerTask; } catch { /* lo stream potrebbe essere gia chiuso */ }

                var errorJson = JsonSerializer.Serialize(new { error = ex.Message }, NakedStackJson.Options);
                await http.Response.WriteAsync($"event: error\ndata: {errorJson}\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }
        });
    }
}
