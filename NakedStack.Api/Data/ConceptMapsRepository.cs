using System.Text.Json;
using NakedStack.Contracts;
using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.Data;

/// <summary>Persistenza delle mappe concettuali versionate.</summary>
public static class ConceptMapsRepository
{
    public sealed record StoredConceptMap(long Id, string TopicId, string? ParentPageId, int Version, ConceptMapPayload Payload);

    public static async Task<StoredConceptMap?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT id, topic_id, parent_page_id, version, payload FROM concept_maps WHERE id = $1 AND deleted_at IS NULL");
        cmd.Parameters.AddWithValue(id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new StoredConceptMap(
            reader.Long("id"),
            reader.Str("topic_id"),
            reader.NullableUuid("parent_page_id")?.ToString(),
            reader.Int("version"),
            JsonSerializer.Deserialize<ConceptMapPayload>(reader.Str("payload"), NakedStackJson.Options) ?? new ConceptMapPayload());
    }

    public static async Task<StoredConceptMap?> GetLatestAsync(string topicId, string language, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT id, topic_id, parent_page_id, version, payload FROM concept_maps WHERE topic_id = $1 AND language = $2 AND deleted_at IS NULL ORDER BY version DESC LIMIT 1");
        cmd.Parameters.AddWithValue(topicId);
        cmd.Parameters.AddWithValue(language);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new StoredConceptMap(
            reader.Long("id"),
            reader.Str("topic_id"),
            reader.NullableUuid("parent_page_id")?.ToString(),
            reader.Int("version"),
            JsonSerializer.Deserialize<ConceptMapPayload>(reader.Str("payload"), NakedStackJson.Options) ?? new ConceptMapPayload());
    }

    public static async Task<List<ConceptMapVersion>> GetVersionsAsync(string topicId, string language, CancellationToken ct = default)
    {
        var result = new List<ConceptMapVersion>();
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT id, version, created_at FROM concept_maps WHERE topic_id = $1 AND language = $2 AND deleted_at IS NULL ORDER BY version DESC");
        cmd.Parameters.AddWithValue(topicId);
        cmd.Parameters.AddWithValue(language);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new ConceptMapVersion
            {
                Id = reader.Long("id"),
                Version = reader.Int("version"),
                CreatedAt = reader.GetDateTime(reader.GetOrdinal("created_at")).ToString("O"),
            });
        }
        return result;
    }

    public static async Task<List<ConceptMapSummary>> GetListAsync(string language, CancellationToken ct = default)
    {
        var result = new List<ConceptMapSummary>();
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT DISTINCT ON (topic_id) id, topic_id, parent_page_id, version, payload, favorite, created_at
            FROM concept_maps
            WHERE language = $1 AND deleted_at IS NULL
            ORDER BY topic_id, version DESC
            """);
        cmd.Parameters.AddWithValue(language);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var payload = JsonSerializer.Deserialize<ConceptMapPayload>(reader.Str("payload"), NakedStackJson.Options) ?? new ConceptMapPayload();
            result.Add(new ConceptMapSummary
            {
                TopicId = reader.Str("topic_id"),
                Topic = payload.Topic,
                ConceptMapId = reader.Long("id"),
                Version = reader.Int("version"),
                ParentPageId = reader.NullableUuid("parent_page_id")?.ToString(),
                IsFavorite = reader.GetBoolean(reader.GetOrdinal("favorite")),
                CreatedAt = reader.GetDateTime(reader.GetOrdinal("created_at")).ToString("O"),
            });
        }
        return result.OrderByDescending(x => x.CreatedAt).ToList();
    }

    public static async Task<(long Id, int Version)> SaveAsync(
        string topicId, string language, ConceptMapPayload payload, string? parentPageId = null, CancellationToken ct = default)
    {
        // Recupera gli id delle versioni precedenti per rimuovere i loro chunk RAG dei nodi.
        var oldIds = new List<long>();
        await using (var oldCmd = Db.DataSource.CreateCommand(
            "SELECT id FROM concept_maps WHERE topic_id = $1 AND language = $2"))
        {
            oldCmd.Parameters.AddWithValue(topicId);
            oldCmd.Parameters.AddWithValue(language);
            await using var oldReader = await oldCmd.ExecuteReaderAsync(ct);
            while (await oldReader.ReadAsync(ct)) oldIds.Add(oldReader.Long("id"));
        }

        long newId;
        int newVersion;
        await using (var cmd = Db.DataSource.CreateCommand("""
            INSERT INTO concept_maps (topic_id, language, version, payload, parent_page_id)
            VALUES ($1, $2, (SELECT COALESCE(MAX(version), 0) + 1 FROM concept_maps WHERE topic_id = $1 AND language = $2), $3::jsonb, $4)
            RETURNING id, version
            """))
        {
            cmd.Parameters.AddWithValue(topicId);
            cmd.Parameters.AddWithValue(language);
            cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, NakedStackJson.Options));
            cmd.Parameters.AddWithValue(Guid.TryParse(parentPageId, out var parentGuid) ? parentGuid : DBNull.Value);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            newId = reader.Long("id");
            newVersion = reader.Int("version");
        }

        foreach (var oldId in oldIds)
        {
            await RagRepository.DeleteBySourcePrefixAsync("node", $"{oldId}:", ct);
        }

        return (newId, newVersion);
    }

    public static async Task<List<ConceptMapSummary>> GetDeletedListAsync(string language, CancellationToken ct = default)
    {
        var result = new List<ConceptMapSummary>();
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT DISTINCT ON (topic_id) id, topic_id, parent_page_id, version, payload, favorite, deleted_at
            FROM concept_maps
            WHERE language = $1 AND deleted_at IS NOT NULL AND deleted_with_page = false
              AND NOT EXISTS (
                SELECT 1 FROM concept_maps active
                WHERE active.topic_id = concept_maps.topic_id
                  AND active.language = concept_maps.language
                  AND active.deleted_at IS NULL
              )
            ORDER BY topic_id, version DESC
            """);
        cmd.Parameters.AddWithValue(language);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var payload = JsonSerializer.Deserialize<ConceptMapPayload>(reader.Str("payload"), NakedStackJson.Options) ?? new ConceptMapPayload();
            result.Add(new ConceptMapSummary
            {
                TopicId = reader.Str("topic_id"),
                Topic = payload.Topic,
                ConceptMapId = reader.Long("id"),
                Version = reader.Int("version"),
                ParentPageId = reader.NullableUuid("parent_page_id")?.ToString(),
                IsFavorite = reader.GetBoolean(reader.GetOrdinal("favorite")),
                DeletedAt = reader.GetDateTime(reader.GetOrdinal("deleted_at")).ToString("O"),
            });
        }
        return result.OrderByDescending(x => x.DeletedAt).ToList();
    }

    public static async Task<bool> SoftDeleteAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE concept_maps SET deleted_at = NOW(), deleted_with_page = false WHERE id = $1 AND deleted_at IS NULL");
        cmd.Parameters.AddWithValue(id);
        var deleted = await cmd.ExecuteNonQueryAsync(ct) > 0;
        if (deleted)
        {
            await RagRepository.DeleteBySourcePrefixAsync("node", $"{id}:", ct);
        }
        return deleted;
    }

    public static async Task<bool> RestoreAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE concept_maps SET deleted_at = NULL, deleted_with_page = false WHERE id = $1 AND deleted_at IS NOT NULL");
        cmd.Parameters.AddWithValue(id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Soft delete delle mappe collegate a una pagina o a un suo discendente.</summary>
    public static async Task SoftDeleteByParentPageSubtreeAsync(string pageId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            UPDATE concept_maps SET deleted_at = NOW(), deleted_with_page = true
            WHERE deleted_at IS NULL AND parent_page_id IN (SELECT id FROM subtree)
            """);
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Ripristina le mappe eliminate insieme a una pagina o a un suo discendente.</summary>
    public static async Task RestoreByParentPageSubtreeAsync(string pageId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            UPDATE concept_maps SET deleted_at = NULL, deleted_with_page = false
            WHERE deleted_with_page = true AND parent_page_id IN (SELECT id FROM subtree)
            """);
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Id delle mappe collegate a una pagina o a un suo discendente.</summary>
    public static async Task<List<long>> GetIdsByParentPageSubtreeAsync(string pageId, CancellationToken ct = default)
    {
        var result = new List<long>();
        if (!Guid.TryParse(pageId, out var guid)) return result;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            SELECT id FROM concept_maps WHERE parent_page_id IN (SELECT id FROM subtree)
            """);
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.Long("id"));
        return result;
    }

    /// <summary>Elimina definitivamente le mappe indicate e i relativi chunk dei nodi.</summary>
    public static async Task DeleteByIdsAsync(List<long> ids, CancellationToken ct = default)
    {
        foreach (var id in ids)
        {
            await using var cmd = Db.DataSource.CreateCommand("DELETE FROM concept_maps WHERE id = $1");
            cmd.Parameters.AddWithValue(id);
            await cmd.ExecuteNonQueryAsync(ct);
            await RagRepository.DeleteBySourcePrefixAsync("node", $"{id}:", ct);
        }
    }

    /// <summary>Restituisce la pagina/cartella che contiene il grafico, anche se il grafico e eliminato.</summary>
    public static async Task<string?> GetParentPageIdAsync(long conceptMapId, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("SELECT parent_page_id FROM concept_maps WHERE id = $1");
        cmd.Parameters.AddWithValue(conceptMapId);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is Guid guid ? guid.ToString() : null;
    }

    /// <summary>Sposta un grafico in una pagina/cartella o in radice (parentPageId null).</summary>
    public static async Task<bool> UpdateParentPageAsync(long conceptMapId, string? parentPageId, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE concept_maps SET parent_page_id = $1 WHERE id = $2 AND deleted_at IS NULL");
        cmd.Parameters.AddWithValue(Guid.TryParse(parentPageId, out var parentGuid) ? parentGuid : DBNull.Value);
        cmd.Parameters.AddWithValue(conceptMapId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public static async Task<bool> UpdateTopicAsync(long id, string topic, CancellationToken ct = default)
    {
        var map = await GetByIdAsync(id, ct);
        if (map is null) return false;
        map.Payload.Topic = topic;
        await UpdatePayloadAsync(id, map.Payload, ct);
        return true;
    }

    public static async Task<bool?> ToggleFavoriteAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE concept_maps SET favorite = NOT favorite WHERE id = $1 AND deleted_at IS NULL RETURNING favorite");
        cmd.Parameters.AddWithValue(id);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is bool favorite ? favorite : null;
    }

    public static async Task<bool> DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("DELETE FROM concept_maps WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        var deleted = await cmd.ExecuteNonQueryAsync(ct) > 0;
        if (deleted)
        {
            await RagRepository.DeleteBySourcePrefixAsync("node", $"{id}:", ct);
        }
        return deleted;
    }

    public static async Task UpdatePayloadAsync(long conceptMapId, ConceptMapPayload payload, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE concept_maps SET payload = $1::jsonb, created_at = NOW() WHERE id = $2");
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, NakedStackJson.Options));
        cmd.Parameters.AddWithValue(conceptMapId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
