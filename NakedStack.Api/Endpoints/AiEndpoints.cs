using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Chat;
using NakedStack.Contracts.Legacy;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint AI: pannello pagina, chat, ricerca, expand, suggerimenti, titolo.</summary>
public static class AiEndpoints
{
    public static void MapAiEndpoints(this WebApplication app)
    {
        app.MapPost("/api/pages/{id}/ai", async (string id, PageAiRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message)) return ApiResults.BadRequest("message is required");

            var page = await PagesRepository.GetPageAsync(id, ct);
            var blocks = await BlocksRepository.GetBlocksAsync(id, ct);
            var systemPrompt = BlockPrompts.BuildPrompt(body.Action, body.Language, body.DetailLevel, page?.Title ?? string.Empty, blocks);

            var messages = new List<DeepSeekClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new DeepSeekClient.Message(m.Role, m.Content)));
            messages.Add(new DeepSeekClient.Message("user", body.Message));

            var raw = await client.CompleteAsync(messages, new DeepSeekClient.CompletionOptions
            {
                Temperature = body.Action == AiActions.Chat ? 0.7 : 0.4,
                MaxTokens = 4096,
            }, ct);

            return Results.Ok(BlockPrompts.ParseResponse(raw));
        });

        app.MapPost("/api/pages/{id}/chat", async (string id, PageChatRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message)) return ApiResults.BadRequest("message is required");

            var systemPrompt = Prompts.BuildChatSystemPrompt(body.Language, body.DetailLevel, $"Page: \"{body.PageTitle}\" (id: {id})");
            var messages = new List<DeepSeekClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new DeepSeekClient.Message(m.Role, m.Content)));
            messages.Add(new DeepSeekClient.Message("user", body.Message));

            var reply = await client.CompleteAsync(messages, new DeepSeekClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
            return Results.Ok(new PageChatResponse { Reply = reply });
        });

        app.MapPost("/api/pages/{id}/enrich", () =>
            ApiResults.Gone("Gone. Use POST /api/pages/[id]/ai with action=append instead."));

        app.MapPost("/api/chat", async (ChatRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Question)) return ApiResults.BadRequest("Question is required");

            var systemPrompt = Prompts.BuildChatSystemPrompt(body.Language, body.DetailLevel, body.Context);
            var messages = new List<DeepSeekClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new DeepSeekClient.Message(m.Role, m.Content)));
            messages.Add(new DeepSeekClient.Message("user", body.Question));

            var answer = await client.CompleteAsync(messages, new DeepSeekClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
            return Results.Ok(new ChatResponse { Question = body.Question, Answer = answer });
        });

        app.MapPost("/api/search", async (SearchRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Query)) return ApiResults.BadRequest("Query is required");

            var systemPrompt = Prompts.BuildSystemPrompt(body.Language, body.DetailLevel);
            var raw = await client.CompleteAsync(new[]
            {
                new DeepSeekClient.Message("system", systemPrompt),
                new DeepSeekClient.Message("user", body.Query),
            }, new DeepSeekClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);

            return Results.Ok(ResponseParser.Parse(raw));
        });

        app.MapPost("/api/expand", async (ExpandRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Paragraph) || string.IsNullOrWhiteSpace(body.Term))
                return ApiResults.BadRequest("paragraph and term are required");

            var prompt = Prompts.BuildExpandPrompt(body.Paragraph, body.Term, body.Language, body.DetailLevel, body.CustomInstruction);
            var expanded = (await client.CompleteAsync(new[] { new DeepSeekClient.Message("user", prompt) },
                new DeepSeekClient.CompletionOptions { Temperature = 0.6, MaxTokens = 2048 }, ct)).Trim();
            if (expanded.Length == 0) expanded = body.Paragraph;

            return Results.Ok(new ExpandResponse { Term = body.Term, Original = body.Paragraph, Expanded = expanded });
        });

        app.MapPost("/api/suggestions", async (SuggestionsRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Topic)) return ApiResults.BadRequest("Topic is required");

            var prompt = Prompts.BuildSuggestionsPrompt(body.Topic, body.Context, body.Language);
            var raw = await client.CompleteAsync(new[] { new DeepSeekClient.Message("user", prompt) },
                new DeepSeekClient.CompletionOptions { Temperature = 0.8, MaxTokens = 512 }, ct);

            var suggestions = raw
                .Split('\n')
                .Select(line => System.Text.RegularExpressions.Regex.Replace(line, @"^[-*\d.]\s*", string.Empty).Trim())
                .Where(line => line.Length > 0 && line.EndsWith('?'))
                .Take(3)
                .ToList();

            return Results.Ok(new SuggestionsResponse { Topic = body.Topic, Suggestions = suggestions });
        });

        app.MapPost("/api/title", async (TitleRequest body, DeepSeekClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Query)) return ApiResults.BadRequest("Query is required");

            var prompt = Prompts.BuildTitlePrompt(body.Query, body.Context);
            var title = (await client.CompleteAsync(new[]
            {
                new DeepSeekClient.Message("system", "Sei un assistente che genera titoli concisi per argomenti di studio. Rispondi SOLO con il titolo."),
                new DeepSeekClient.Message("user", prompt),
            }, new DeepSeekClient.CompletionOptions { Temperature = 0.5, MaxTokens = 60 }, ct)).Trim();
            if (title.Length == 0) title = body.Query;

            return Results.Ok(new TitleResponse { Title = title });
        });
    }
}
