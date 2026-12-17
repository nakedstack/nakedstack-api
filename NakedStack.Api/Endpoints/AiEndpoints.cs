using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Api.Rendering;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Chat;
using NakedStack.Contracts.ConceptMap;
using NakedStack.Contracts.Legacy;
using NakedStack.Contracts.Pages;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint AI: pannello pagina, chat, ricerca, expand, suggerimenti, titolo, descrizioni e chat dei nodi.</summary>
public static class AiEndpoints
{
    public static void MapAiEndpoints(this WebApplication app)
    {
        // Pannello AI della pagina. JEV decide l'operazione: chat, append, rewrite o generate (nuova pagina).
        app.MapPost("/api/pages/{id}/ai", async (string id, PageAiRequest body, LlmClient client, PageAiDecider decider, RagService rag, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message)) return ApiResults.BadRequest("message is required");

            var page = await PagesRepository.GetPageAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Page not found");
            var blocks = await BlocksRepository.GetBlocksAsync(id, ct);

            // JEV decide sempre l'operazione (la UI non espone piu la scelta manuale).
            var decision = await decider.DecideAsync(page, blocks, body.Message, ct);
            var action = decision.Action;

            var systemPrompt = action == AiActions.Generate
                ? BlockPrompts.BuildNewPagePrompt(body.Language, body.DetailLevel, page.Title, blocks, decision.ParentPageTitle)
                : BlockPrompts.BuildPrompt(action, body.Language, body.DetailLevel, page.Title, blocks);

            // RAG: recupera dalla memoria vettoriale i passaggi pertinenti alla richiesta.
            var (_, ragContext) = await rag.RetrieveContextAsync(body.Message, 5, ct);
            if (ragContext.Length > 0)
            {
                systemPrompt += $"\n\n{ragContext}";
            }

            var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
            messages.Add(new LlmClient.Message("user", body.Message));

            var raw = await client.CompleteAsync(messages, new LlmClient.CompletionOptions
            {
                Temperature = action == AiActions.Chat ? 0.7 : 0.4,
                MaxTokens = 4096,
                Role = LlmRoles.Chat,
            }, ct);

            var response = BlockPrompts.ParseResponse(raw);
            response.DecidedAction = action;
            response.Decision = decision;
            if (action == AiActions.Generate)
            {
                response.PageTitle = string.IsNullOrWhiteSpace(response.PageTitle) ? page.Title : response.PageTitle!.Trim();
            }
            // Gli alias b1, b2, ... usati dal modello diventano gli id reali dei blocchi esistenti.
            BlockPrompts.ResolveAliases(response.BlockOps, blocks);
            response.HasBlockChanges = response.BlockOps.Count > 0 && response.BlockOps.Any(op => op.Blocks.Count > 0);
            response.Preview = BuildPreview(blocks, response.BlockOps, action, response.PageTitle);
            return Results.Ok(response);
        });

        // Applica le operazioni proposte dall'AI. Se la decisione prevede una nuova pagina, la crea
        // (sotto la pagina genitore scelta da JEV) e vi inserisce i blocchi.
        app.MapPost("/api/pages/{id}/ai/apply", async (string id, ApplyAiOpsRequest body, RagService rag, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(id) || !Guid.TryParse(id, out _))
                return ApiResults.BadRequest("page id is required");
            if (body.BlockOps is null || body.BlockOps.Count == 0)
                return ApiResults.BadRequest("block_ops are required");

            var targetPageId = id;
            var pageCreated = false;

            if (body.Decision?.Action == AiActions.Generate)
            {
                var title = string.IsNullOrWhiteSpace(body.Decision.NewPageTitle) ? "Nuova pagina" : body.Decision.NewPageTitle!.Trim();
                var created = await PagesRepository.CreatePageAsync(new CreatePageRequest
                {
                    Title = title,
                    ParentId = body.Decision.ParentPageId,
                }, ct);
                targetPageId = created.Id;
                pageCreated = true;
            }

            var all = await BlocksRepository.ApplyOpsAsync(targetPageId, body.BlockOps, ct);
            await rag.IndexPageSafeAsync(targetPageId);

            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new ApplyAiResponse
            {
                Blocks = all,
                IsEmpty = BlocksRepository.IsEmptyPage(all),
                PageId = targetPageId,
                PageCreated = pageCreated,
                Tree = tree,
                Favorites = favorites,
            });
        });

        // Rielaborazione inline del testo selezionato: restituisce il solo testo rielaborato.
        app.MapPost("/api/pages/{id}/ai/inline", async (string id, InlineAiRequest body, LlmClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.BlockId) || string.IsNullOrWhiteSpace(body.SelectedText))
                return ApiResults.BadRequest("block_id and selected_text are required");

            var page = await PagesRepository.GetPageAsync(id, ct);
            var systemPrompt = BlockPrompts.BuildRewriteSelectionPrompt("it", "base", page?.Title ?? string.Empty);
            var instruction = body.Action switch
            {
                "improve" => "Migliora questo testo: mantieni il significato ma rendi la scrittura più chiara e precisa.",
                "summarize" => "Riassumi questo testo in modo conciso.",
                "continue" => "Continua questo testo in modo coerente con stile e contenuto esistenti.",
                "ask" => body.CustomPrompt ?? string.Empty,
                _ => body.CustomPrompt ?? string.Empty,
            };
            var message = $"{instruction}\n\nTesto: \"{body.SelectedText}\"";

            var raw = await client.CompleteAsync(new[]
            {
                new LlmClient.Message("system", systemPrompt),
                new LlmClient.Message("user", message),
            }, new LlmClient.CompletionOptions { Temperature = 0.4, MaxTokens = 2048 }, ct);

            var parsed = BlockPrompts.ParseResponse(raw);
            var text = parsed.InlineResult ?? parsed.Reply;
            return Results.Ok(new InlineAiResponse { Text = text });
        });

        // Chat sulla pagina: contesto pagina + conoscenza recuperata dalla memoria vettoriale.
        app.MapPost("/api/pages/{id}/chat", async (string id, PageChatRequest body, LlmClient client, RagService rag, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message)) return ApiResults.BadRequest("message is required");

            var (sources, ragContext) = await rag.RetrieveContextAsync(body.Message, 5, ct);
            var context = $"Page: \"{body.PageTitle}\" (id: {id})";
            if (ragContext.Length > 0) context += $"\n\n{ragContext}";
            var systemPrompt = Prompts.BuildChatSystemPrompt(body.Language, body.DetailLevel, context);

            var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
            messages.Add(new LlmClient.Message("user", body.Message));

            var reply = await client.CompleteAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
            await rag.IndexChatAnswerSafeAsync(id, body.Message, reply);
            return Results.Ok(new PageChatResponse { Reply = reply, ReplyBlocks = MarkdownRenderer.RenderDocument(reply), Sources = sources });
        });

        app.MapPost("/api/pages/{id}/enrich", () =>
            ApiResults.Gone("Gone. Use POST /api/pages/[id]/ai with action=append instead."));

        // Chat libera: contesto esplicito + conoscenza recuperata dalla memoria vettoriale.
        app.MapPost("/api/chat", async (ChatRequest body, LlmClient client, RagService rag, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Question)) return ApiResults.BadRequest("Question is required");

            var (sources, ragContext) = await rag.RetrieveContextAsync(body.Question, 5, ct);
            var context = string.Join("\n\n", new[] { body.Context ?? string.Empty, ragContext }.Where(s => s.Length > 0));
            var systemPrompt = Prompts.BuildChatSystemPrompt(body.Language, body.DetailLevel, context);

            var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
            messages.Add(new LlmClient.Message("user", body.Question));

            var answer = await client.CompleteAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
            await rag.IndexChatAnswerSafeAsync(null, body.Question, answer);
            return Results.Ok(new ChatResponse { Question = body.Question, Answer = answer, AnswerBlocks = MarkdownRenderer.RenderDocument(answer), Sources = sources });
        });

        // Ricerca: la risposta viene indicizzata nella memoria vettoriale come conoscenza acquisita.
        app.MapPost("/api/search", async (SearchRequest body, LlmClient client, RagService rag, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Query)) return ApiResults.BadRequest("Query is required");

            var systemPrompt = Prompts.BuildSystemPrompt(body.Language, body.DetailLevel);
            var raw = await client.CompleteAsync(new[]
            {
                new LlmClient.Message("system", systemPrompt),
                new LlmClient.Message("user", body.Query),
            }, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);

            var parsed = ResponseParser.Parse(raw);
            await rag.IndexChatAnswerSafeAsync(null, body.Query, parsed.Text);
            return Results.Ok(parsed);
        });

        app.MapPost("/api/expand", async (ExpandRequest body, LlmClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Paragraph) || string.IsNullOrWhiteSpace(body.Term))
                return ApiResults.BadRequest("paragraph and term are required");

            var prompt = Prompts.BuildExpandPrompt(body.Paragraph, body.Term, body.Language, body.DetailLevel, body.CustomInstruction);
            var expanded = (await client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
                new LlmClient.CompletionOptions { Temperature = 0.6, MaxTokens = 2048 }, ct)).Trim();
            if (expanded.Length == 0) expanded = body.Paragraph;

            return Results.Ok(new ExpandResponse { Term = body.Term, Original = body.Paragraph, Expanded = expanded });
        });

        app.MapPost("/api/suggestions", async (SuggestionsRequest body, LlmClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Topic)) return ApiResults.BadRequest("Topic is required");

            var prompt = Prompts.BuildSuggestionsPrompt(body.Topic, body.Context, body.Language);
            var raw = await client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
                new LlmClient.CompletionOptions { Temperature = 0.8, MaxTokens = 512 }, ct);

            var suggestions = raw
                .Split('\n')
                .Select(line => System.Text.RegularExpressions.Regex.Replace(line, @"^[-*\d.]\s*", string.Empty).Trim())
                .Where(line => line.Length > 0 && line.EndsWith('?'))
                .Take(3)
                .ToList();

            return Results.Ok(new SuggestionsResponse { Topic = body.Topic, Suggestions = suggestions });
        });

        app.MapPost("/api/title", async (TitleRequest body, LlmClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Query)) return ApiResults.BadRequest("Query is required");

            var prompt = Prompts.BuildTitlePrompt(body.Query, body.Context);
            var title = (await client.CompleteAsync(new[]
            {
                new LlmClient.Message("system", "Sei un assistente che genera titoli concisi per argomenti di studio. Rispondi SOLO con il titolo."),
                new LlmClient.Message("user", prompt),
            }, new LlmClient.CompletionOptions { Temperature = 0.5, MaxTokens = 60 }, ct)).Trim();
            if (title.Length == 0) title = body.Query;

            return Results.Ok(new TitleResponse { Title = title });
        });

        // Descrizione AI di un nodo della mappa concettuale, con cache su DB e indicizzazione RAG.
        app.MapPost("/api/node-description", async (NodeDescriptionRequest body, LlmClient client, RagService rag, CancellationToken ct) =>
        {
            if (body.ConceptMapId <= 0 || string.IsNullOrWhiteSpace(body.NodeId))
                return ApiResults.BadRequest("conceptMapId and nodeId are required for caching");

            var map = await ConceptMapsRepository.GetByIdAsync(body.ConceptMapId, ct);
            if (map is null) return ApiResults.NotFound("Concept map not found");
            var node = map.Payload.Nodes.FirstOrDefault(n => n.Id == body.NodeId);
            if (node is null) return ApiResults.NotFound("Node not found");

            if (!body.Regenerate)
            {
                var cached = await NodeDescriptionsRepository.GetAsync(body.ConceptMapId, body.NodeId, ct);
                if (cached is not null)
                {
                    return Results.Ok(new NodeDescriptionResponse { Description = cached, DescriptionBlocks = MarkdownRenderer.RenderDocument(cached), Cached = true });
                }
            }

            var langName = Prompts.LanguageName(body.Language);
            var detailInst = body.DetailLevel switch
            {
                "intermedio" => "Spiega con dettaglio tecnico moderato, per persone con conoscenze informatiche di base.",
                "avanzato" => "Spiega in profondità, includendo dettagli implementativi, casi limite, e considerazioni architetturali.",
                _ => "Spiega in modo semplice e accessibile, adatto a un pubblico generico. Usa analogie quotidiane.",
            };
            var parents = map.Payload.Edges
                .Where(e => e.Target == node.Id)
                .Select(e => map.Payload.Nodes.FirstOrDefault(n => n.Id == e.Source))
                .Where(n => n is not null)
                .Select(n => $"- \"{n!.Label}\" (relazione: {map.Payload.Edges.First(e => e.Target == node.Id && e.Source == n.Id).Relation})")
                .ToList();
            var parentContext = parents.Count > 0 ? string.Join('\n', parents) : "Nessun nodo collegato.";

            var systemPrompt = $"""
                Sei un esperto che genera descrizioni concise e dettagliate di singoli concetti all'interno di una mappa concettuale.

                REGOLE:
                1. Rispondi ESCLUSIVAMENTE in {langName}.
                2. {detailInst}
                3. Scrivi 2-3 paragrafi brevi (massimo 200 parole totali).
                4. NON usare elenchi puntati. Usa prosa fluida.
                5. NON usare emoji.
                6. NON menzionare la chat o il contesto — descrivi solo il concetto.
                7. Riferisciti al concetto nel contesto dell'argomento principale "{map.Payload.Topic}".
                8. Usa i nodi collegati come spunti per approfondire il concetto in relazione ad essi.
                """;
            var userPrompt = $"""
                Argomento principale: "{map.Payload.Topic}"

                Concetto da descrivere: "{node.Label}"
                Categoria: {node.Group}

                Nodi collegati (relazioni in entrata):
                {parentContext}

                Genera una descrizione dettagliata del concetto "{node.Label}" nel contesto di "{map.Payload.Topic}".
                """;

            var description = (await client.CompleteAsync(new[]
            {
                new LlmClient.Message("system", systemPrompt),
                new LlmClient.Message("user", userPrompt),
            }, new LlmClient.CompletionOptions { Temperature = 0.5, MaxTokens = 512 }, ct)).Trim();

            if (description.Length > 0)
            {
                await NodeDescriptionsRepository.SaveAsync(body.ConceptMapId, body.NodeId, node.Label, node.Group, description, ct);
                await rag.IndexNodeDescriptionSafeAsync(body.ConceptMapId, body.NodeId, node.Label, description);
            }
            return Results.Ok(new NodeDescriptionResponse { Description = description, DescriptionBlocks = MarkdownRenderer.RenderDocument(description), Cached = false });
        });

        // Chat dedicata a un nodo: contesto dalla mappa salvata + conoscenza recuperata dalla memoria vettoriale.
        app.MapPost("/api/node-chat", async (NodeChatRequest body, LlmClient client, RagService rag, CancellationToken ct) =>
        {
            if (body.ConceptMapId <= 0 || string.IsNullOrWhiteSpace(body.NodeId))
                return ApiResults.BadRequest("conceptMapId and nodeId are required");
            if (string.IsNullOrWhiteSpace(body.Message)) return ApiResults.BadRequest("message is required");

            var map = await ConceptMapsRepository.GetByIdAsync(body.ConceptMapId, ct);
            if (map is null) return ApiResults.NotFound("Concept map not found");
            var node = map.Payload.Nodes.FirstOrDefault(n => n.Id == body.NodeId);
            if (node is null) return ApiResults.NotFound("Node not found");

            var description = await NodeDescriptionsRepository.GetAsync(body.ConceptMapId, body.NodeId, ct);
            var parents = map.Payload.Edges
                .Where(e => e.Target == node.Id)
                .Select(e => map.Payload.Nodes.FirstOrDefault(n => n.Id == e.Source))
                .Where(n => n is not null)
                .Select(n => $"\"{n!.Label}\" ({map.Payload.Edges.First(e => e.Target == node.Id && e.Source == n.Id).Relation})")
                .ToList();

            var (sources, ragContext) = await rag.RetrieveContextAsync($"{node.Label}: {body.Message}", 5, ct);
            var context = string.Join('\n', new[]
            {
                $"Stai rispondendo a una domanda di approfondimento sul concetto \"{node.Label}\" (categoria: {node.Group}) nell'ambito dell'argomento \"{map.Payload.Topic}\".",
                description is not null ? $"Descrizione del concetto: {description}" : string.Empty,
                parents.Count > 0 ? $"Collegato a: {string.Join(", ", parents)}." : string.Empty,
                ragContext,
                "Rispondi in modo conciso e pertinente al concetto specifico, non alla piattaforma in generale.",
            }.Where(s => s.Length > 0));

            var systemPrompt = Prompts.BuildChatSystemPrompt(body.Language, body.DetailLevel, context);
            var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
            messages.AddRange(body.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
            messages.Add(new LlmClient.Message("user", body.Message));

            var reply = await client.CompleteAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
            await rag.IndexChatAnswerSafeAsync(null, $"{node.Label}: {body.Message}", reply);
            return Results.Ok(new NodeChatResponse { Reply = reply, ReplyBlocks = MarkdownRenderer.RenderDocument(reply), Sources = sources });
        });
    }

    /// <summary>
    /// Anteprima pronta alla UI: la pagina completa come sara dopo l'apply, con ogni blocco
    /// marcato come invariato, aggiunto o modificato. Le aggiunte possono stare in qualsiasi punto.
    /// </summary>
    private static AiPreview? BuildPreview(List<Block> existingBlocks, List<AiBlockOp> ops, string action, string? pageTitle)
    {
        if (ops.Count == 0 || !ops.Any(op => op.Blocks.Count > 0)) return null;

        var result = new List<AiPreviewBlock>();
        if (action != AiActions.Generate)
        {
            foreach (var block in existingBlocks.OrderBy(b => b.Position))
            {
                result.Add(new AiPreviewBlock
                {
                    Id = block.Id,
                    Type = block.Type,
                    Content = block.Content,
                    Text = block.Text,
                    Change = AiPreviewChanges.Unchanged,
                });
            }
        }

        foreach (var op in ops)
        {
            if (op.Blocks is null || op.Blocks.Count == 0) continue;

            if (op.Type == AiBlockOpTypes.ReplaceAll)
            {
                result.Clear();
                result.AddRange(op.Blocks.Select(ToAdded));
                continue;
            }

            if (op.Type == AiBlockOpTypes.UpdateBlock)
            {
                var index = result.FindIndex(b => b.Id == op.BlockId);
                if (index < 0) continue;
                var current = result[index];
                var draft = op.Blocks[0];
                var merged = BlocksRepository.MergeContent(current.Content, BlocksRepository.NormalizeDraft(draft));
                result[index] = new AiPreviewBlock
                {
                    Id = current.Id,
                    Type = current.Type,
                    Content = merged,
                    Text = string.Concat(merged.RichText?.Select(s => s.Text) ?? Enumerable.Empty<string>()),
                    Change = AiPreviewChanges.Modified,
                };
                continue;
            }

            if (op.Type == AiBlockOpTypes.InsertAfter && op.AfterId is not null)
            {
                var index = result.FindIndex(b => b.Id == op.AfterId);
                if (index >= 0)
                {
                    result.InsertRange(index + 1, op.Blocks.Select(ToAdded));
                    continue;
                }
            }

            result.AddRange(op.Blocks.Select(ToAdded));
        }

        return new AiPreview
        {
            Action = action,
            Title = action == AiActions.Generate ? pageTitle : null,
            Blocks = result,
        };
    }

    private static AiPreviewBlock ToAdded(BlockDraft draft)
    {
        var content = BlocksRepository.NormalizeDraft(draft);
        return new AiPreviewBlock
        {
            Id = null,
            Type = draft.Type,
            Content = content,
            Text = string.Concat(content.RichText?.Select(s => s.Text) ?? Enumerable.Empty<string>()),
            Change = AiPreviewChanges.Added,
        };
    }
}
