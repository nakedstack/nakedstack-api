using System.Text.Json;
using NakedStack.Contracts;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Data;

/// <summary>Query sulle pagine (albero, cestino, preferiti).</summary>
public static class PagesRepository
{
    private const string Columns = "id, title, kind, parent_id, icon, cover, is_favorite, folder_profile, created_at, updated_at, deleted_at";

    private static readonly System.Globalization.CultureInfo Italian = new("it-IT");

    private static Page ReadPage(Npgsql.NpgsqlDataReader reader)
    {
        var deletedAt = reader.NullableTimestampMs("deleted_at");
        return new Page
        {
            Id = reader.Uuid("id").ToString(),
            Title = reader.Str("title"),
            Kind = reader.Str("kind"),
            ParentId = reader.NullableUuid("parent_id")?.ToString(),
            Icon = reader.NullableStr("icon"),
            Cover = reader.NullableStr("cover"),
            IsFavorite = reader.Bool("is_favorite"),
            Profile = reader.NullableStr("folder_profile") is { } profileJson
                ? JsonSerializer.Deserialize<ContentProfile>(profileJson, NakedStackJson.Options)
                : null,
            CreatedAt = reader.TimestampMs("created_at"),
            UpdatedAt = reader.TimestampMs("updated_at"),
            DeletedAt = deletedAt,
            DeletedAtLabel = deletedAt is null
                ? null
                : DateTimeOffset.FromUnixTimeMilliseconds(deletedAt.Value).ToOffset(TimeSpan.FromHours(1)).ToString("d MMMM yyyy", Italian),
        };
    }

    /// <summary>Albero completo e preferiti (gia separati) per la sidebar.</summary>
    public static async Task<(List<PageTreeNode> Tree, List<PageTreeNode> Favorites)> GetTreeAndFavoritesAsync(CancellationToken ct = default)
    {
        var tree = await GetPageTreeAsync(ct);
        var favorites = Flatten(tree).Where(p => p.IsFavorite).ToList();
        return (tree, favorites);
    }

    public static async Task<List<Page>> GetPagesAsync(CancellationToken ct = default)
    {
        var result = new List<Page>();
        await using var cmd = Db.DataSource.CreateCommand(
            $"SELECT {Columns} FROM pages WHERE deleted_at IS NULL ORDER BY created_at ASC");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(ReadPage(reader));
        return result;
    }

    public static async Task<List<PageTreeNode>> GetPageTreeAsync(CancellationToken ct = default)
    {
        var pages = await GetPagesAsync(ct);
        var map = pages.ToDictionary(p => p.Id, p => new PageTreeNode
        {
            Id = p.Id, Title = p.Title, Kind = p.Kind, ParentId = p.ParentId, Icon = p.Icon, Cover = p.Cover,
            IsFavorite = p.IsFavorite, Profile = p.Profile, CreatedAt = p.CreatedAt, UpdatedAt = p.UpdatedAt, DeletedAt = p.DeletedAt,
        });

        var roots = new List<PageTreeNode>();
        foreach (var node in map.Values)
        {
            if (node.ParentId is not null && map.TryGetValue(node.ParentId, out var parent))
            {
                parent.Children.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }
        return roots;
    }

    public static async Task<Page?> GetPageAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        await using var cmd = Db.DataSource.CreateCommand(
            $"SELECT {Columns} FROM pages WHERE id = $1 AND deleted_at IS NULL");
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadPage(reader) : null;
    }

    /// <summary>Antenati dalla radice al genitore diretto (CTE ricorsiva).</summary>
    public static async Task<List<Page>> GetPageAncestorsAsync(string id, CancellationToken ct = default)
    {
        var result = new List<Page>();
        if (!Guid.TryParse(id, out var guid)) return result;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE ancestors AS (
              SELECT *, 0 AS depth FROM pages WHERE id = $1 AND deleted_at IS NULL
              UNION ALL
              SELECT p.*, a.depth + 1
              FROM pages p
              JOIN ancestors a ON p.id = a.parent_id
              WHERE p.deleted_at IS NULL
            )
            SELECT * FROM ancestors WHERE id <> $1 ORDER BY depth DESC
            """);
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(ReadPage(reader));
        return result;
    }

    public static async Task<Page> CreatePageAsync(CreatePageRequest data, CancellationToken ct = default)
    {
        await using var cmd = Db.DataSource.CreateCommand("""
            INSERT INTO pages (title, kind, parent_id, icon)
            VALUES ($1, $2, $3, $4)
            RETURNING *
            """);
        cmd.Parameters.AddWithValue(data.Title ?? "Nuova pagina");
        cmd.Parameters.AddWithValue(string.IsNullOrWhiteSpace(data.Kind) ? PageKinds.Page : data.Kind);
        cmd.Parameters.AddWithValue(ParseNullableGuid(data.ParentId) is { } parent ? parent : DBNull.Value);
        cmd.Parameters.AddWithValue((object?)data.Icon ?? DBNull.Value);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return ReadPage(reader);
    }

    public static async Task<Page?> UpdatePageAsync(string id, UpdatePageRequest data, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return null;

        var fields = new List<string>();
        var values = new List<object?>();
        var index = 1;

        if (data.Title is not null) { fields.Add($"title = ${index++}"); values.Add(data.Title); }
        if (data.ParentId.IsSet) { fields.Add($"parent_id = ${index++}"); values.Add(ParseNullableGuid(data.ParentId.Value) is { } parent ? parent : DBNull.Value); }
        if (data.Icon.IsSet) { fields.Add($"icon = ${index++}"); values.Add(data.Icon.Value); }
        if (data.Cover.IsSet) { fields.Add($"cover = ${index++}"); values.Add(data.Cover.Value); }
        if (data.IsFavorite.IsSet) { fields.Add($"is_favorite = ${index++}"); values.Add(data.IsFavorite.Value); }

        if (fields.Count == 0) return await GetPageAsync(id, ct);

        fields.Add("updated_at = now()");
        values.Add(guid);

        await using var cmd = Db.DataSource.CreateCommand(
            $"UPDATE pages SET {string.Join(", ", fields)} WHERE id = ${index} AND deleted_at IS NULL RETURNING *");
        for (var i = 0; i < values.Count; i++) cmd.Parameters.AddWithValue(values[i] ?? DBNull.Value);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadPage(reader) : null;
    }

    /// <summary>Salva il profilo di una pagina o cartella (sintesi, tag, temi, toni, riflessioni e altri tratti).</summary>
    public static async Task UpdateContentProfileAsync(string pageId, ContentProfile? profile, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE pages SET folder_profile = $1::jsonb, updated_at = now() WHERE id = $2 AND deleted_at IS NULL");
        cmd.Parameters.AddWithValue(profile is null ? DBNull.Value : JsonSerializer.Serialize(profile, NakedStackJson.Options));
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Marca come non aggiornato il profilo di una pagina o cartella.</summary>
    public static async Task ClearContentProfileAsync(string pageId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pageId, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE pages SET folder_profile = NULL WHERE id = $1 AND deleted_at IS NULL");
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Soft-delete: marca la pagina e tutti i discendenti come eliminati.</summary>
    public static async Task DeletePageAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            UPDATE pages SET deleted_at = now(), updated_at = now()
            WHERE id IN (SELECT id FROM subtree)
            """);
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);

        // Rimuove dalla memoria vettoriale i chunk di pagina della pagina e dei suoi discendenti.
        // I chunk chat e memory collegati restano per il ripristino e sono esclusi dalla ricerca.
        await RagRepository.DeletePageChunksBySubtreeAsync(id, ct);
        await ConceptMapsRepository.SoftDeleteByParentPageSubtreeAsync(id, ct);
    }

    public static async Task<List<Page>> GetDeletedPagesAsync(CancellationToken ct = default)
    {
        var result = new List<Page>();
        await using var cmd = Db.DataSource.CreateCommand(
            $"SELECT {Columns} FROM pages WHERE deleted_at IS NOT NULL ORDER BY deleted_at DESC");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(ReadPage(reader));
        return result;
    }

    /// <summary>Ripristina la pagina e tutti i suoi discendenti.</summary>
    public static async Task<Page?> RestorePageAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            UPDATE pages SET deleted_at = NULL, updated_at = now()
            WHERE id IN (SELECT id FROM subtree)
            RETURNING *
            """);
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Page? restored = null;
        while (await reader.ReadAsync(ct))
        {
            var page = ReadPage(reader);
            if (page.Id == id) restored = page;
        }
        await ConceptMapsRepository.RestoreByParentPageSubtreeAsync(id, ct);
        return restored;
    }

    /// <summary>Elimina definitivamente la pagina e tutti i suoi discendenti.</summary>
    public static async Task PermanentDeletePageAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return;
        var mapIds = await ConceptMapsRepository.GetIdsByParentPageSubtreeAsync(id, ct);
        if (mapIds.Count > 0)
        {
            await ConceptMapsRepository.DeleteByIdsAsync(mapIds, ct);
        }
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            DELETE FROM pages WHERE id IN (SELECT id FROM subtree)
            """);
        cmd.Parameters.AddWithValue(guid);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>True se candidateId e la pagina stessa o un suo discendente.</summary>
    public static async Task<bool> IsInSubtreeAsync(string rootId, string candidateId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(rootId, out var rootGuid) || !Guid.TryParse(candidateId, out var candidateGuid)) return false;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            SELECT 1 FROM subtree WHERE id = $2 LIMIT 1
            """);
        cmd.Parameters.AddWithValue(rootGuid);
        cmd.Parameters.AddWithValue(candidateGuid);
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>Id della pagina e di tutti i suoi discendenti.</summary>
    public static async Task<List<string>> GetSubtreeIdsAsync(string id, CancellationToken ct = default)
    {
        var result = new List<string>();
        if (!Guid.TryParse(id, out var guid)) return result;
        await using var cmd = Db.DataSource.CreateCommand("""
            WITH RECURSIVE subtree AS (
              SELECT id FROM pages WHERE id = $1
              UNION ALL
              SELECT p.id FROM pages p JOIN subtree s ON p.parent_id = s.id
            )
            SELECT id FROM subtree
            """);
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.Uuid("id").ToString());
        return result;
    }

    public static async Task<Page?> ToggleFavoriteAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        await using var cmd = Db.DataSource.CreateCommand(
            "UPDATE pages SET is_favorite = NOT is_favorite, updated_at = now() WHERE id = $1 AND deleted_at IS NULL RETURNING *");
        cmd.Parameters.AddWithValue(guid);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadPage(reader) : null;
    }

    /// <summary>
    /// Sceglie la pagina su cui navigare dopo l'eliminazione di deletedId:
    /// preferisce la precedente nell'albero piatto, poi la successiva fuori dal sottoalbero eliminato.
    /// </summary>
    public static string FindNextPageId(List<PageTreeNode> tree, string deletedId)
    {
        var flat = Flatten(tree);
        var index = flat.FindIndex(p => p.Id == deletedId);
        if (flat.Count <= 1 || index == -1) return string.Empty;

        var deletedIds = new HashSet<string> { deletedId };
        foreach (var child in Flatten(flat[index].Children)) deletedIds.Add(child.Id);

        for (var i = index - 1; i >= 0; i--)
        {
            if (!deletedIds.Contains(flat[i].Id)) return flat[i].Id;
        }
        for (var i = index + 1; i < flat.Count; i++)
        {
            if (!deletedIds.Contains(flat[i].Id)) return flat[i].Id;
        }
        return string.Empty;
    }

    public static List<PageTreeNode> Flatten(IEnumerable<PageTreeNode> nodes)
        => nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children))).ToList();

    private static Guid? ParseNullableGuid(string? value)
        => Guid.TryParse(value, out var guid) ? guid : null;
}
