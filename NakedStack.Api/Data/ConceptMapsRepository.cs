using System.Text.Json;
using NakedStack.Contracts;
using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.Data;

/// <summary>Persistenza delle mappe concettuali versionate.</summary>
public static class ConceptMapsRepository
{
    public sealed record StoredConceptMap(long Id, int Version, ConceptMapPayload Payload);

    public static async Task<StoredConceptMap?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT id, version, payload FROM concept_maps WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new StoredConceptMap(
            reader.Long("id"),
            reader.Int("version"),
            JsonSerializer.Deserialize<ConceptMapPayload>(reader.Str("payload"), NakedStackJson.Options) ?? new ConceptMapPayload());
    }

    public static async Task<StoredConceptMap?> GetLatestAsync(string topicId, string language, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT id, version, payload FROM concept_maps WHERE topic_id = $1 AND language = $2 ORDER BY version DESC LIMIT 1");
        cmd.Parameters.AddWithValue(topicId);
        cmd.Parameters.AddWithValue(language);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new StoredConceptMap(
            reader.Long("id"),
            reader.Int("version"),
            JsonSerializer.Deserialize<ConceptMapPayload>(reader.Str("payload"), NakedStackJson.Options) ?? new ConceptMapPayload());
    }

    public static async Task<List<ConceptMapVersion>> GetVersionsAsync(string topicId, string language, CancellationToken ct = default)
    {
        var result = new List<ConceptMapVersion>();
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT id, version, created_at FROM concept_maps WHERE topic_id = $1 AND language = $2 ORDER BY version DESC");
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

    public static async Task<(long Id, int Version)> SaveAsync(
        string topicId, string language, ConceptMapPayload payload, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            INSERT INTO concept_maps (topic_id, language, version, payload)
            VALUES ($1, $2, (SELECT COALESCE(MAX(version), 0) + 1 FROM concept_maps WHERE topic_id = $1 AND language = $2), $3::jsonb)
            RETURNING id, version
            """);
        cmd.Parameters.AddWithValue(topicId);
        cmd.Parameters.AddWithValue(language);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, NakedStackJson.Options));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.Long("id"), reader.Int("version"));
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
