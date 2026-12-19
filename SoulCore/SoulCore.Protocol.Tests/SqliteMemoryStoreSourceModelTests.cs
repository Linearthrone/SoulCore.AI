using Microsoft.Data.Sqlite;
using SoulCore.Memory;

namespace SoulCore.Protocol.Tests;

/// <summary>
/// ISSUE-20260726-002 / TASK-157 — source='model' via migration 005
/// (003/004 reserved by BED-140/141).
/// </summary>
public class SqliteMemoryStoreSourceModelTests
{
    [Fact]
    public async Task WriteEpisodic_SourceModel_PersistsLiterally()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-src-model-{Guid.NewGuid():N}.db");
        try
        {
            long id;
            await using (var store = new SqliteMemoryStore(path))
            {
                id = await store.WriteEpisodicAsync("store_memory authored row", "model");
                Assert.True(id > 0);
            }

            await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path
            }.ToString());
            await conn.OpenAsync();

            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT source FROM episodic_memories WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                var source = (string?)await cmd.ExecuteScalarAsync();
                Assert.Equal("model", source);
            }

            await using (var ledger = conn.CreateCommand())
            {
                ledger.CommandText =
                    "SELECT name FROM schema_migrations WHERE version = '005';";
                var name = (string?)await ledger.ExecuteScalarAsync();
                Assert.Equal("episodic_source_model", name);
            }
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public async Task WriteEpisodic_UnknownSource_StillCoercesToSystem()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-src-unk-{Guid.NewGuid():N}.db");
        try
        {
            long id;
            await using (var store = new SqliteMemoryStore(path))
            {
                id = await store.WriteEpisodicAsync("unknown label", "not-a-real-source");
            }

            await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path
            }.ToString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT source FROM episodic_memories WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            Assert.Equal("system", (string?)await cmd.ExecuteScalarAsync());
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }
}
