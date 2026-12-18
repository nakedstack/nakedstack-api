using System.Globalization;
using System.Text;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Data;

/// <summary>Persistenza della memoria vettoriale (pgvector) e ricerca per similarita coseno.</summary>
public static class RagRepository
{
    /// <summary>Dimensione degli embedding (cohere/embed-multilingual-v3.0 = 1024).</summary>
    public const int EmbeddingDimensions = 1024;

    public static string ToVectorLiteral(float[] embedding)
    {
        var sb = new StringBuilder(embedding.Length * 10);
        sb.Append('[');
        for (var i = 0; i < embedding.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(embedding[i].ToString("R", CultureInfo.InvariantCulture));
        }
        sb.Append(']');
        return sb.ToString();
    }

    public static async Task UpsertChunkAsync(
        string sourceType, string sourceId, string? pageId, string title, string content, float[] embedding, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            INSERT INTO rag_chunks (source_type, source_id, page_id, title, content, embedding, updated_at)
            VALUES ($1, $2, $3, $4, $5, $6::vector, NOW())
            ON CONFLICT (source_type, source_id)
            DO UPDATE SET page_id = EXCLUDED.page_id, title = EXCLUDED.title, content = EXCLUDED.content,
                          embedding = EXCLUDED.embedding, updated_at = NOW()
            """);
        cmd.Parameters.AddWithValue(sourceType);
        cmd.Parameters.AddWithValue(sourceId);
        cmd.Parameters.AddWithValue(Guid.TryParse(pageId, out var guid) ? guid : DBNull.Value);
        cmd.Parameters.AddWithValue(title);
        cmd.Parameters.AddWithValue(content);
        cmd.Parameters.AddWithValue(ToVectorLiteral(embedding));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task DeleteBySourceAsync(string sourceType, string sourceId, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("DELETE FROM rag_chunks WHERE source_type = $1 AND source_id = $2");
        cmd.Parameters.AddWithValue(sourceType);
        cmd.Parameters.AddWithValue(sourceId);
        await cmd.ExecuteNonQueryAsync(ct);
    }


    /// <summary>Elimina solo i chunk di tipo page di una pagina e dei suoi discendenti, mantenendo chat e memory per il ripristino.</summary>
    public static async Task DeletePageChunksBySubtreeAsync(string pageId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            DELETE FROM rag_chunks WHERE source_type = 'page' AND page_id IN (SELECT id FROM subtree)
            """);
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task DeleteBySourcePrefixAsync(string sourceType, string sourceIdPrefix, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("DELETE FROM rag_chunks WHERE source_type = $1 AND source_id LIKE $2");
        cmd.Parameters.AddWithValue(sourceType);
        cmd.Parameters.AddWithValue(sourceIdPrefix + "%");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Ricerca vettoriale: i topK passaggi piu simili alla query (similarita coseno 0..1).</summary>
    public static async Task<List<RagChunk>> SearchAsync(float[] queryEmbedding, int topK, CancellationToken ct = default)
    {
        var result = new List<RagChunk>();
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT c.id, c.source_type, c.source_id, c.page_id, c.title, c.content,
                   1 - (c.embedding <=> $1::vector) AS score
            FROM rag_chunks c
            LEFT JOIN pages p ON p.id = c.page_id
            LEFT JOIN concept_maps cm ON c.source_type = 'node' AND cm.id::text = split_part(c.source_id, ':', 1)
            WHERE (c.page_id IS NULL OR (p.id IS NOT NULL AND p.deleted_at IS NULL))
              AND (c.source_type <> 'node' OR (cm.id IS NOT NULL AND cm.deleted_at IS NULL AND cm.version = (
                 SELECT MAX(cm2.version) FROM concept_maps cm2
                 WHERE cm2.topic_id = cm.topic_id AND cm2.language = cm.language AND cm2.deleted_at IS NULL
              ) AND (cm.parent_page_id IS NULL OR NOT EXISTS (
                 SELECT 1 FROM pages pp WHERE pp.id = cm.parent_page_id AND pp.deleted_at IS NULL
              ))))
            ORDER BY c.embedding <=> $1::vector
            LIMIT $2
            """);
        cmd.Parameters.AddWithValue(ToVectorLiteral(queryEmbedding));
        cmd.Parameters.AddWithValue(topK);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new RagChunk
            {
                Id = reader.Long("id"),
                SourceType = reader.Str("source_type"),
                SourceId = reader.Str("source_id"),
                PageId = reader.NullableUuid("page_id")?.ToString(),
                Title = reader.Str("title"),
                Content = reader.Str("content"),
                Score = Math.Round(reader.GetDouble(reader.GetOrdinal("score")), 4),
            });
        }
        return result;
    }

    /// <summary>Elenco dei contenuti indicizzati nella memoria vettoriale, con la pagina collegata.</summary>
    public static async Task<List<RagMemoryItem>> ListMemoryAsync(string? sourceType, int limit, int offset, CancellationToken ct = default)
    {
        var result = new List<RagMemoryItem>();
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT c.id, c.source_type, c.source_id, c.page_id, c.title, c.content, c.created_at, c.updated_at,
                   p.title AS page_title, p.deleted_at AS page_deleted_at
            FROM rag_chunks c
            LEFT JOIN pages p ON p.id = c.page_id
            WHERE ($1 = '' OR c.source_type = $1)
            ORDER BY c.updated_at DESC
            LIMIT $2 OFFSET $3
            """);
        cmd.Parameters.AddWithValue(sourceType ?? string.Empty);
        cmd.Parameters.AddWithValue(Math.Clamp(limit, 1, 500));
        cmd.Parameters.AddWithValue(Math.Max(0, offset));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(ReadMemoryItem(reader));
        }
        return result;
    }

    /// <summary>Legge un singolo contenuto della memoria vettoriale per id.</summary>
    public static async Task<RagMemoryItem?> GetMemoryItemAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT c.id, c.source_type, c.source_id, c.page_id, c.title, c.content, c.created_at, c.updated_at,
                   p.title AS page_title, p.deleted_at AS page_deleted_at
            FROM rag_chunks c
            LEFT JOIN pages p ON p.id = c.page_id
            WHERE c.id = $1
            """);
        cmd.Parameters.AddWithValue(id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadMemoryItem(reader) : null;
    }

    private static RagMemoryItem ReadMemoryItem(Npgsql.NpgsqlDataReader reader) => new()
    {
        Id = reader.Long("id"),
        SourceType = reader.Str("source_type"),
        SourceId = reader.Str("source_id"),
        PageId = reader.NullableUuid("page_id")?.ToString(),
        PageTitle = reader.NullableStr("page_title"),
        PageDeleted = reader.NullableTimestampMs("page_deleted_at") is not null,
        Title = reader.Str("title"),
        Content = reader.Str("content"),
        CreatedAt = reader.GetDateTime(reader.GetOrdinal("created_at")).ToString("O"),
        UpdatedAt = reader.GetDateTime(reader.GetOrdinal("updated_at")).ToString("O"),
    };

    public static async Task<long> CountMemoryAsync(string? sourceType, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT COUNT(*) FROM rag_chunks WHERE ($1 = '' OR source_type = $1)");
        cmd.Parameters.AddWithValue(sourceType ?? string.Empty);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is long count ? count : 0;
    }

    public static async Task<bool> DeleteChunkAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("DELETE FROM rag_chunks WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Elimina i chunk orfani: pagine eliminate o mancanti e descrizioni di mappe eliminate o mancanti.</summary>
    public static async Task<int> DeleteOrphansAsync(CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            DELETE FROM rag_chunks AS c
            WHERE
              (c.page_id IS NOT NULL AND NOT EXISTS (
                 SELECT 1 FROM pages p WHERE p.id = c.page_id
              ))
              OR
              (c.source_type = 'page' AND c.page_id IS NULL)
              OR
              (c.source_type = 'node' AND NOT EXISTS (
                 SELECT 1 FROM concept_maps cm
                 WHERE cm.id::text = split_part(c.source_id, ':', 1)
                   AND (
                     (cm.deleted_at IS NULL
                      AND cm.version = (
                        SELECT MAX(cm2.version) FROM concept_maps cm2
                        WHERE cm2.topic_id = cm.topic_id AND cm2.language = cm.language AND cm2.deleted_at IS NULL
                      )
                      AND (cm.parent_page_id IS NULL OR NOT EXISTS (
                        SELECT 1 FROM pages pp WHERE pp.id = cm.parent_page_id AND pp.deleted_at IS NULL
                      )))
                     OR
                     (cm.deleted_with_page = true AND cm.parent_page_id IS NOT NULL AND EXISTS (
                        SELECT 1 FROM pages pp WHERE pp.id = cm.parent_page_id
                     ))
                   )
              ))
            """);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<(long Chunks, long Pages)> StatsAsync(CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT (SELECT COUNT(*) FROM rag_chunks) AS chunks, (SELECT COUNT(DISTINCT page_id) FROM rag_chunks WHERE page_id IS NOT NULL) AS pages");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.Long("chunks"), reader.Long("pages"));
    }
}
