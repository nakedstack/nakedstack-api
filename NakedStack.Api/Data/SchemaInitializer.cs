using Npgsql;

namespace NakedStack.Api.Data;

/// <summary>Crea e aggiorna lo schema del database all'avvio.</summary>
public static class SchemaInitializer
{
    private static readonly Dictionary<string, string[]> ExpectedTables = new()
    {
        ["pages"] = new[] { "id", "title", "kind", "parent_id", "icon", "cover", "is_favorite", "folder_profile", "created_at", "updated_at", "deleted_at" },
        ["blocks"] = new[] { "id", "page_id", "parent_block_id", "type", "content", "position", "created_at", "updated_at" },
        ["concept_maps"] = new[] { "id", "topic_id", "language", "version", "payload", "favorite", "parent_page_id", "deleted_at", "deleted_with_page", "created_at" },
        ["node_descriptions"] = new[] { "id", "concept_map_id", "node_id", "version", "node_label", "node_group", "description", "created_at" },
    };

    public static async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await Db.DataSource.OpenConnectionAsync(ct);

        // Estensione pgvector per la memoria vettoriale (RAG).
        await using (var vectorExtension = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS vector;", connection))
        {
            await vectorExtension.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge deleted_at senza perdere dati esistenti.
        await using (var migration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'pages'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'pages' AND column_name = 'deleted_at'
              ) THEN
                ALTER TABLE pages ADD COLUMN deleted_at TIMESTAMPTZ DEFAULT NULL;
              END IF;
            END $$;
            """, connection))
        {
            await migration.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge kind (page/folder) alle pagine esistenti.
        await using (var pageKindMigration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'pages'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'pages' AND column_name = 'kind'
              ) THEN
                ALTER TABLE pages ADD COLUMN kind TEXT NOT NULL DEFAULT 'page';
              END IF;
            END $$;
            """, connection))
        {
            await pageKindMigration.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge folder_profile alle pagine esistenti.
        await using (var ContentProfileMigration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'pages'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'pages' AND column_name = 'folder_profile'
              ) THEN
                ALTER TABLE pages ADD COLUMN folder_profile JSONB DEFAULT NULL;
              END IF;
            END $$;
            """, connection))
        {
            await ContentProfileMigration.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge parent_page_id alle mappe concettuali esistenti.
        await using (var mapParentMigration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'concept_maps'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'concept_maps' AND column_name = 'parent_page_id'
              ) THEN
                ALTER TABLE concept_maps ADD COLUMN parent_page_id UUID REFERENCES pages(id) ON DELETE SET NULL;
              END IF;
            END $$;
            """, connection))
        {
            await mapParentMigration.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge favorite alle mappe concettuali esistenti.
        await using (var mapFavoriteMigration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'concept_maps'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'concept_maps' AND column_name = 'favorite'
              ) THEN
                ALTER TABLE concept_maps ADD COLUMN favorite BOOLEAN NOT NULL DEFAULT false;
              END IF;
            END $$;
            """, connection))
        {
            await mapFavoriteMigration.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge deleted_at alle mappe concettuali esistenti.
        await using (var mapDeletedMigration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'concept_maps'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'concept_maps' AND column_name = 'deleted_at'
              ) THEN
                ALTER TABLE concept_maps ADD COLUMN deleted_at TIMESTAMPTZ DEFAULT NULL;
              END IF;
            END $$;
            """, connection))
        {
            await mapDeletedMigration.ExecuteNonQueryAsync(ct);
        }

        // Migrazione additiva: aggiunge deleted_with_page alle mappe concettuali esistenti.
        await using (var mapDeletedWithPageMigration = new NpgsqlCommand("""
            DO $$ BEGIN
              IF EXISTS (
                SELECT 1 FROM information_schema.tables WHERE table_name = 'concept_maps'
              ) AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'concept_maps' AND column_name = 'deleted_with_page'
              ) THEN
                ALTER TABLE concept_maps ADD COLUMN deleted_with_page BOOLEAN NOT NULL DEFAULT false;
              END IF;
            END $$;
            """, connection))
        {
            await mapDeletedWithPageMigration.ExecuteNonQueryAsync(ct);
        }

        foreach (var table in ExpectedTables.Keys)
        {
            await DropIfSchemaMismatchAsync(connection, table, ExpectedTables[table], ct);
        }

        await using var create = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS pages (
              id          UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
              title       TEXT        NOT NULL DEFAULT 'Untitled',
              kind           TEXT        NOT NULL DEFAULT 'page',
              folder_profile JSONB       DEFAULT NULL,
              parent_id      UUID        REFERENCES pages(id) ON DELETE SET NULL,
              icon        TEXT,
              cover       TEXT,
              is_favorite BOOLEAN     NOT NULL DEFAULT false,
              deleted_at  TIMESTAMPTZ DEFAULT NULL,
              created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
              updated_at  TIMESTAMPTZ NOT NULL DEFAULT now()
            );

            CREATE INDEX IF NOT EXISTS idx_pages_parent ON pages(parent_id);

            CREATE TABLE IF NOT EXISTS blocks (
              id              UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
              page_id         UUID        NOT NULL REFERENCES pages(id) ON DELETE CASCADE,
              parent_block_id UUID        REFERENCES blocks(id) ON DELETE CASCADE,
              type            TEXT        NOT NULL,
              content         JSONB       NOT NULL DEFAULT '{}',
              position        INTEGER     NOT NULL DEFAULT 0,
              created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
              updated_at      TIMESTAMPTZ NOT NULL DEFAULT now()
            );

            CREATE INDEX IF NOT EXISTS idx_blocks_page_id  ON blocks(page_id);
            CREATE INDEX IF NOT EXISTS idx_blocks_position ON blocks(page_id, position);

            CREATE TABLE IF NOT EXISTS concept_maps (
              id             BIGSERIAL   PRIMARY KEY,
              topic_id       TEXT        NOT NULL,
              language       TEXT        NOT NULL DEFAULT 'it',
              version        INT         NOT NULL DEFAULT 1,
              payload        JSONB       NOT NULL,
              favorite       BOOLEAN     NOT NULL DEFAULT false,
              parent_page_id UUID        REFERENCES pages(id) ON DELETE SET NULL,
              deleted_at     TIMESTAMPTZ DEFAULT NULL,
              deleted_with_page BOOLEAN  NOT NULL DEFAULT false,
              created_at     TIMESTAMPTZ DEFAULT NOW(),
              UNIQUE (topic_id, language, version)
            );

            CREATE INDEX IF NOT EXISTS idx_concept_maps_created_at ON concept_maps(created_at DESC);
            CREATE INDEX IF NOT EXISTS idx_concept_maps_parent ON concept_maps(parent_page_id);

            CREATE TABLE IF NOT EXISTS node_descriptions (
              id             BIGSERIAL PRIMARY KEY,
              concept_map_id BIGINT NOT NULL REFERENCES concept_maps(id) ON DELETE CASCADE,
              node_id        TEXT NOT NULL,
              version        INT NOT NULL DEFAULT 1,
              node_label     TEXT NOT NULL DEFAULT '',
              node_group     TEXT NOT NULL DEFAULT '',
              description    TEXT NOT NULL,
              created_at     TIMESTAMPTZ DEFAULT NOW(),
              UNIQUE (concept_map_id, node_id, version)
            );

            CREATE INDEX IF NOT EXISTS idx_node_descriptions_created_at ON node_descriptions(created_at DESC);

            CREATE TABLE IF NOT EXISTS rag_chunks (
              id          BIGSERIAL PRIMARY KEY,
              source_type TEXT NOT NULL,
              source_id   TEXT NOT NULL,
              page_id     UUID REFERENCES pages(id) ON DELETE CASCADE,
              title       TEXT NOT NULL DEFAULT '',
              content     TEXT NOT NULL,
              embedding   vector(1024) NOT NULL,
              created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
              updated_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
              UNIQUE (source_type, source_id)
            );

            CREATE INDEX IF NOT EXISTS idx_rag_chunks_page ON rag_chunks(page_id);
            CREATE INDEX IF NOT EXISTS idx_rag_chunks_embedding ON rag_chunks USING hnsw (embedding vector_cosine_ops);
            """, connection);
        await create.ExecuteNonQueryAsync(ct);
    }

    private static async Task DropIfSchemaMismatchAsync(
        NpgsqlConnection connection,
        string tableName,
        string[] expectedColumns,
        CancellationToken ct)
    {
        await using (var exists = new NpgsqlCommand(
            "SELECT 1 FROM information_schema.tables WHERE table_name = $1", connection))
        {
            exists.Parameters.AddWithValue(tableName);
            var found = await exists.ExecuteScalarAsync(ct);
            if (found is null) return;
        }

        var existing = new HashSet<string>();
        await using (var columns = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_name = $1", connection))
        {
            columns.Parameters.AddWithValue(tableName);
            await using var reader = await columns.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                existing.Add(reader.GetString(0));
            }
        }

        var missing = expectedColumns.Where(c => !existing.Contains(c)).ToArray();
        if (missing.Length == 0) return;

        Console.WriteLine($"[db] {tableName}: struttura obsoleta (mancano: {string.Join(", ", missing)}), ricreazione...");
        await using var drop = new NpgsqlCommand($"DROP TABLE IF EXISTS {tableName} CASCADE", connection);
        await drop.ExecuteNonQueryAsync(ct);
    }
}
