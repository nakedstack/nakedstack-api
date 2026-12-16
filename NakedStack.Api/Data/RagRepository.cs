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

    public static async Task DeleteByPageAsync(string pageId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand("DELETE FROM rag_chunks WHERE page_id = $1");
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
            SELECT id, source_type, source_id, page_id, title, content,
                   1 - (embedding <=> $1::vector) AS score
            FROM rag_chunks
            ORDER BY embedding <=> $1::vector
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

    public static async Task<(long Chunks, long Pages)> StatsAsync(CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT (SELECT COUNT(*) FROM rag_chunks) AS chunks, (SELECT COUNT(DISTINCT page_id) FROM rag_chunks WHERE page_id IS NOT NULL) AS pages");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.Long("chunks"), reader.Long("pages"));
    }
}
