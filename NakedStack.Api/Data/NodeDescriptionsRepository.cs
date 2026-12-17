namespace NakedStack.Api.Data;

/// <summary>Cache su database delle descrizioni AI per i nodi della mappa concettuale.</summary>
public static class NodeDescriptionsRepository
{
    public static async Task<string?> GetAsync(long conceptMapId, string nodeId, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand(
            "SELECT description FROM node_descriptions WHERE concept_map_id = $1 AND node_id = $2 ORDER BY version DESC LIMIT 1");
        cmd.Parameters.AddWithValue(conceptMapId);
        cmd.Parameters.AddWithValue(nodeId);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public sealed record StoredNodeDescription(string NodeId, string NodeLabel, string Description);

    /// <summary>Restituisce l'ultima descrizione salvata per ogni nodo della mappa.</summary>
    public static async Task<List<StoredNodeDescription>> GetAllAsync(long conceptMapId, CancellationToken ct = default)
    {
        var result = new List<StoredNodeDescription>();
        await using var cmd = Db.DataSource.CreateCommand("""
            SELECT DISTINCT ON (node_id) node_id, node_label, description
            FROM node_descriptions
            WHERE concept_map_id = $1
            ORDER BY node_id, version DESC
            """);
        cmd.Parameters.AddWithValue(conceptMapId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new StoredNodeDescription(
                reader.Str("node_id"),
                reader.Str("node_label"),
                reader.Str("description")));
        }
        return result;
    }

    public static async Task SaveAsync(long conceptMapId, string nodeId, string nodeLabel, string nodeGroup, string description, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            INSERT INTO node_descriptions (concept_map_id, node_id, version, node_label, node_group, description)
            VALUES ($1, $2, (SELECT COALESCE(MAX(version), 0) + 1 FROM node_descriptions WHERE concept_map_id = $1 AND node_id = $2), $3, $4, $5)
            """);
        cmd.Parameters.AddWithValue(conceptMapId);
        cmd.Parameters.AddWithValue(nodeId);
        cmd.Parameters.AddWithValue(nodeLabel);
        cmd.Parameters.AddWithValue(nodeGroup);
        cmd.Parameters.AddWithValue(description);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
