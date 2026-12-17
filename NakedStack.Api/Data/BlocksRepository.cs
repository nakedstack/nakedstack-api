using System.Text.Json;
using NakedStack.Contracts;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Data;

/// <summary>Query sui blocchi delle pagine.</summary>
public static class BlocksRepository
{
    private static Block ReadBlock(Npgsql.NpgsqlDataReader reader)
    {
        var content = JsonSerializer.Deserialize<BlockContent>(reader.Str("content"), NakedStackJson.Options) ?? new BlockContent();
        return new Block
        {
            Id = reader.Uuid("id").ToString(),
            PageId = reader.Uuid("page_id").ToString(),
            ParentBlockId = reader.NullableUuid("parent_block_id")?.ToString(),
            Type = reader.Str("type"),
            Content = content,
            Text = content.Table is { Count: > 0 }
                ? string.Join(" ", content.Table.SelectMany(row => row))
                : string.Concat(content.RichText?.Select(s => s.Text) ?? Enumerable.Empty<string>()),
            Position = reader.Int("position"),
            CreatedAt = reader.TimestampMs("created_at"),
            UpdatedAt = reader.TimestampMs("updated_at"),
        };
    }

    /// <summary>True quando la pagina contiene solo un paragrafo vuoto (mostra i suggerimenti di avvio).</summary>
    public static bool IsEmptyPage(IReadOnlyList<Block> blocks)
        => blocks.Count == 1 && blocks[0].Type == BlockTypes.Paragraph && string.IsNullOrEmpty(blocks[0].Text);

    public static async Task<List<Block>> GetBlocksAsync(string pageId, CancellationToken ct = default)
    {
        var result = new List<Block>();
        if (!Guid.TryParse(pageId, out var guid)) return result;
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT * FROM blocks WHERE page_id = $1 ORDER BY position ASC");
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(ReadBlock(reader));
        return result;
    }

    public static async Task<Block> CreateBlockAsync(CreateBlockRequest data, CancellationToken ct = default)
    {
        var pageId = Guid.Parse(data.PageId);
        Guid? parentId = Guid.TryParse(data.ParentBlockId, out var parsedParent) ? parsedParent : null;
        var position = data.Position ?? await NextPositionAsync(pageId, parentId, ct);

        await using var cmd = Db.DataSource.CreateCommand("""
            INSERT INTO blocks (page_id, parent_block_id, type, content, position)
            VALUES ($1, $2, $3, $4::jsonb, $5)
            RETURNING *
            """);
        cmd.Parameters.AddWithValue(pageId);
        cmd.Parameters.AddWithValue((object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue(data.Type);
        var content = data.Content ?? new BlockContent();
        if (data.Text is not null)
        {
            content.RichText = new List<RichTextSpan> { new() { Text = data.Text, Annotations = new RichTextAnnotations() } };
        }
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(content, NakedStackJson.Options));
        cmd.Parameters.AddWithValue(position);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return ReadBlock(reader);
    }

    public static async Task<Block?> UpdateBlockAsync(string id, UpdateBlockRequest data, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return null;

        var fields = new List<string>();
        var values = new List<object>();
        var index = 1;

        BlockContent? content = data.Content;
        if (data.Text is not null || data.Expanded is not null)
        {
            content = await GetContentAsync(guid, ct) ?? new BlockContent();
            if (data.Text is not null)
            {
                content.RichText = new List<RichTextSpan> { new() { Text = data.Text, Annotations = new RichTextAnnotations() } };
            }
            if (data.Expanded is not null)
            {
                content.Expanded = data.Expanded;
            }
        }

        if (content is not null)
        {
            fields.Add($"content = ${index++}::jsonb");
            values.Add(JsonSerializer.Serialize(content, NakedStackJson.Options));
        }
        if (data.Type is not null)
        {
            fields.Add($"type = ${index++}");
            values.Add(data.Type);
        }

        fields.Add("updated_at = now()");
        values.Add(guid);

        await using var cmd = Db.DataSource.CreateCommand(
            $"UPDATE blocks SET {string.Join(", ", fields)} WHERE id = ${index} RETURNING *");
        foreach (var value in values) cmd.Parameters.AddWithValue(value);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadBlock(reader) : null;
    }

    public static async Task DeleteBlockAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand("DELETE FROM blocks WHERE id = $1");
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Riassegna posizioni sequenziali secondo l'ordine fornito, in transazione.</summary>
    public static async Task ReorderBlocksAsync(string pageId, List<string> orderedIds, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var pageGuid)) return;
        await using var connection = await Db.DataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            for (var i = 0; i < orderedIds.Count; i++)
            {
                if (!Guid.TryParse(orderedIds[i], out var blockGuid)) continue;
                await using var cmd = new Npgsql.NpgsqlCommand("""
                    UPDATE blocks SET position = $1, updated_at = now()
                    WHERE id = $2 AND page_id = $3
                    """, connection, transaction);
                cmd.Parameters.AddWithValue(i);
                cmd.Parameters.AddWithValue(blockGuid);
                cmd.Parameters.AddWithValue(pageGuid);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    public static async Task<string?> GetPageIdAsync(string blockId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(blockId, out var guid)) return null;
        await using var cmd = Db.DataSource.CreateCommand("SELECT page_id FROM blocks WHERE id = $1");
        cmd.Parameters.AddWithValue(guid);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is Guid pageId ? pageId.ToString() : null;
    }

    /// <summary>Inserisce bozze (es. output AI) dopo afterId o in fondo, in transazione. Restituisce i blocchi creati e lo stato completo.</summary>
    public static async Task<(List<Block> Created, List<Block> All)> InsertDraftsAsync(string pageId, List<BlockDraft> drafts, string? afterId, CancellationToken ct = default)
    {
        var pageGuid = Guid.Parse(pageId);
        var createdIds = new List<Guid>();
        await using var connection = await Db.DataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            var existing = await GetBlocksAsync(pageId, ct);
            var after = afterId is null ? null : existing.FirstOrDefault(b => b.Id == afterId);
            var start = after is not null ? after.Position + 1 : (existing.Count == 0 ? 0 : existing.Max(b => b.Position) + 1);

            // Sposta in basso i blocchi successivi per fare spazio.
            await using (var shift = new Npgsql.NpgsqlCommand(
                "UPDATE blocks SET position = position + $1 WHERE page_id = $2 AND position >= $3", connection, transaction))
            {
                shift.Parameters.AddWithValue(drafts.Count);
                shift.Parameters.AddWithValue(pageGuid);
                shift.Parameters.AddWithValue(start);
                await shift.ExecuteNonQueryAsync(ct);
            }

            var position = start;
            foreach (var draft in drafts)
            {
                await using var insert = new Npgsql.NpgsqlCommand("""
                    INSERT INTO blocks (page_id, type, content, position)
                    VALUES ($1, $2, $3::jsonb, $4)
                    RETURNING id
                    """, connection, transaction);
                insert.Parameters.AddWithValue(pageGuid);
                insert.Parameters.AddWithValue(draft.Type);
                insert.Parameters.AddWithValue(JsonSerializer.Serialize(NormalizeDraft(draft), NakedStackJson.Options));
                insert.Parameters.AddWithValue(position++);
                createdIds.Add((Guid)(await insert.ExecuteScalarAsync(ct))!);
            }

            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
        var all = await GetBlocksAsync(pageId, ct);
        return (all.Where(b => createdIds.Contains(Guid.Parse(b.Id))).ToList(), all);
    }

    /// <summary>Se la bozza ha solo testo semplice, lo converte in rich_text.</summary>
    public static BlockContent NormalizeDraft(BlockDraft draft)
    {
        var content = draft.Content ?? new BlockContent();
        if (content.Table is { Count: > 0 }) return content;
        if (content.RichText is null && !string.IsNullOrEmpty(draft.Text))
        {
            content.RichText = new List<RichTextSpan> { new() { Text = draft.Text, Annotations = new RichTextAnnotations() } };
        }
        return content;
    }

    /// <summary>Unisce il contenuto proposto con quello esistente: il testo viene sostituito, i metadati non forniti restano.</summary>
    public static BlockContent MergeContent(BlockContent existing, BlockContent draft)
    {
        return new BlockContent
        {
            RichText = draft.RichText ?? existing.RichText,
            Language = draft.Language ?? existing.Language,
            Url = draft.Url ?? existing.Url,
            Caption = draft.Caption ?? existing.Caption,
            Icon = draft.Icon ?? existing.Icon,
            PageId = draft.PageId ?? existing.PageId,
            Expanded = draft.Expanded ?? existing.Expanded,
            Table = draft.Table ?? existing.Table,
        };
    }

    /// <summary>Sostituisce il contenuto di un blocco esistente con la bozza proposta dall'AI, mantenendo tipo e metadati non testuali.</summary>
    public static async Task UpdateDraftAsync(string pageId, AiBlockOp op, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var pageGuid) || !Guid.TryParse(op.BlockId, out var blockGuid)) return;
        var draft = op.Blocks?.FirstOrDefault();
        if (draft is null) return;

        await using var connection = await Db.DataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            BlockContent existing;
            await using (var read = new Npgsql.NpgsqlCommand("SELECT content FROM blocks WHERE id = $1 AND page_id = $2", connection, transaction))
            {
                read.Parameters.AddWithValue(blockGuid);
                read.Parameters.AddWithValue(pageGuid);
                var raw = await read.ExecuteScalarAsync(ct) as string;
                if (raw is null)
                {
                    await transaction.RollbackAsync(ct);
                    return;
                }
                existing = JsonSerializer.Deserialize<BlockContent>(raw, NakedStackJson.Options) ?? new BlockContent();
            }

            var merged = MergeContent(existing, NormalizeDraft(draft));
            await using (var update = new Npgsql.NpgsqlCommand(
                "UPDATE blocks SET content = $1::jsonb, updated_at = now() WHERE id = $2 AND page_id = $3", connection, transaction))
            {
                update.Parameters.AddWithValue(JsonSerializer.Serialize(merged, NakedStackJson.Options));
                update.Parameters.AddWithValue(blockGuid);
                update.Parameters.AddWithValue(pageGuid);
                await update.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    /// <summary>Sostituisce tutti i blocchi della pagina con le bozze fornite, in transazione.</summary>
    public static async Task<List<Block>> ReplaceAllAsync(string pageId, List<BlockDraft> drafts, CancellationToken ct = default)
    {
        var pageGuid = Guid.Parse(pageId);
        await using var connection = await Db.DataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            await using (var delete = new Npgsql.NpgsqlCommand("DELETE FROM blocks WHERE page_id = $1", connection, transaction))
            {
                delete.Parameters.AddWithValue(pageGuid);
                await delete.ExecuteNonQueryAsync(ct);
            }

            var position = 0;
            foreach (var draft in drafts)
            {
                await using var insert = new Npgsql.NpgsqlCommand("""
                    INSERT INTO blocks (page_id, type, content, position)
                    VALUES ($1, $2, $3::jsonb, $4)
                    """, connection, transaction);
                insert.Parameters.AddWithValue(pageGuid);
                insert.Parameters.AddWithValue(draft.Type);
                insert.Parameters.AddWithValue(JsonSerializer.Serialize(NormalizeDraft(draft), NakedStackJson.Options));
                insert.Parameters.AddWithValue(position++);
                await insert.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
        return await GetBlocksAsync(pageId, ct);
    }

    /// <summary>Applica le operazioni AI (append, insert_after, replace_all) e restituisce lo stato aggiornato.</summary>
    public static async Task<List<Block>> ApplyOpsAsync(string pageId, List<AiBlockOp> ops, CancellationToken ct = default)
    {
        foreach (var op in ops)
        {
            if (op.Type == AiBlockOpTypes.UpdateBlock)
            {
                await UpdateDraftAsync(pageId, op, ct);
                continue;
            }
            if (op.Blocks is null || op.Blocks.Count == 0) continue;
            if (op.Type == AiBlockOpTypes.ReplaceAll)
            {
                await ReplaceAllAsync(pageId, op.Blocks, ct);
            }
            else
            {
                await InsertDraftsAsync(pageId, op.Blocks, op.AfterId, ct);
            }
        }
        return await GetBlocksAsync(pageId, ct);
    }

    /// <summary>Sposta activeId nella posizione di overId e normalizza le posizioni.</summary>
    public static async Task<List<Block>> MoveAsync(string pageId, string activeId, string overId, CancellationToken ct = default)
    {
        var blocks = await GetBlocksAsync(pageId, ct);
        var oldIndex = blocks.FindIndex(b => b.Id == activeId);
        var newIndex = blocks.FindIndex(b => b.Id == overId);
        if (oldIndex == -1 || newIndex == -1 || oldIndex == newIndex) return blocks;

        var moved = blocks[oldIndex];
        blocks.RemoveAt(oldIndex);
        blocks.Insert(newIndex, moved);
        await ReorderBlocksAsync(pageId, blocks.Select(b => b.Id).ToList(), ct);
        return await GetBlocksAsync(pageId, ct);
    }

    private static async Task<BlockContent?> GetContentAsync(Guid blockId, CancellationToken ct)
    {
        await using var cmd = Db.DataSource.CreateCommand("SELECT content FROM blocks WHERE id = $1");
        cmd.Parameters.AddWithValue(blockId);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return raw is null ? null : JsonSerializer.Deserialize<BlockContent>(raw, NakedStackJson.Options);
    }

    private static async Task<int> NextPositionAsync(Guid pageId, Guid? parentId, CancellationToken ct)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT COALESCE(MAX(position), -1) + 1 AS next
            FROM blocks
            WHERE page_id = $1 AND parent_block_id IS NOT DISTINCT FROM $2
            """);
        cmd.Parameters.AddWithValue(pageId);
        cmd.Parameters.AddWithValue((object?)parentId ?? DBNull.Value);
        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(result);
    }
}
