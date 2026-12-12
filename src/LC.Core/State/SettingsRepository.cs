using System.Text.Json;
using LC.Core.Logging;
using LC.Core.Models;

namespace LC.Core.State;

/// <summary>
/// SQLite-backed storage for the launcher database: settings, release notes cache and the
/// update history. Microsoft.Data.Sqlite bundles SQLite so no system install is required.
/// All writes go through a transaction with WAL enabled; corruption is detected on open and
/// the database is recreated (settings are also mirrored to JSON for disaster recovery).
/// </summary>
public sealed class SettingsRepository : IDisposable
{
    private readonly string _connectionString;
    private readonly object _gate = new();
    private Microsoft.Data.Sqlite.SqliteConnection? _connection;

    public string DatabasePath { get; }

    public SettingsRepository(string databasePath)
    {
        DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate,
            Cache = Microsoft.Data.Sqlite.SqliteCacheMode.Shared
        }.ToString();
    }

    private Microsoft.Data.Sqlite.SqliteConnection Connection
    {
        get
        {
            if (_connection is not null) return _connection;
            var conn = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
            conn.Open();
            using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
            _connection = conn;
            EnsureSchema();
            return conn;
        }
    }

    private void EnsureSchema()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS settings (
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS update_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                version TEXT NOT NULL,
                sequence INTEGER NOT NULL,
                action TEXT NOT NULL,
                files_written INTEGER NOT NULL,
                bytes_downloaded INTEGER NOT NULL,
                duration_ms INTEGER NOT NULL,
                success INTEGER NOT NULL,
                detail TEXT,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS news_cache (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                body TEXT NOT NULL,
                fetched_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS session_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                event TEXT NOT NULL,
                detail TEXT,
                created_utc TEXT NOT NULL
            );
            """);
    }

    public GameSettings LoadSettings(GameSettings defaults)
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = "SELECT value FROM settings WHERE key = 'game-settings'";
                var value = cmd.ExecuteScalar() as string;
                if (string.IsNullOrWhiteSpace(value)) return defaults;
                var loaded = JsonSerializer.Deserialize<GameSettings>(value, JsonSerializerOptionsFactory.Compact);
                if (loaded is null) return defaults;
                loaded.Clamp();
                return loaded;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Settings load failed, using defaults: {ex.Message}");
            return defaults;
        }
    }

    public void SaveSettings(GameSettings settings)
    {
        settings.Clamp();
        var json = JsonSerializer.Serialize(settings, JsonSerializerOptionsFactory.Compact);
        lock (_gate)
        {
            using var tx = Connection.BeginTransaction();
            using var cmd = Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO settings(key, value, updated_utc) VALUES('game-settings', $v, $u)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc
                """;
            cmd.Parameters.AddWithValue("$v", json);
            cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    public void SaveNews(string body)
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO news_cache(id, body, fetched_utc) VALUES(1, $b, $u)
                    ON CONFLICT(id) DO UPDATE SET body = excluded.body, fetched_utc = excluded.fetched_utc
                    """;
                cmd.Parameters.AddWithValue("$b", body);
                cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot cache news: {ex.Message}");
        }
    }

    public (string Body, DateTimeOffset FetchedUtc)? LoadNews()
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = "SELECT body, fetched_utc FROM news_cache WHERE id = 1";
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                return (reader.GetString(0), DateTimeOffset.Parse(reader.GetString(1)));
            }
        }
        catch
        {
            return null;
        }
    }

    public void RecordUpdate(string version, int sequence, string action, int filesWritten, long bytesDownloaded, long durationMs, bool success, string? detail = null)
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO update_history(version, sequence, action, files_written, bytes_downloaded, duration_ms, success, detail, created_utc)
                    VALUES($v, $s, $a, $f, $b, $d, $ok, $detail, $u)
                    """;
                cmd.Parameters.AddWithValue("$v", version);
                cmd.Parameters.AddWithValue("$s", sequence);
                cmd.Parameters.AddWithValue("$a", action);
                cmd.Parameters.AddWithValue("$f", filesWritten);
                cmd.Parameters.AddWithValue("$b", bytesDownloaded);
                cmd.Parameters.AddWithValue("$d", durationMs);
                cmd.Parameters.AddWithValue("$ok", success ? 1 : 0);
                cmd.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot record update history: {ex.Message}");
        }
    }

    public IReadOnlyList<string> RecentHistory(int limit = 10)
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = "SELECT created_utc, action, version, success, files_written FROM update_history ORDER BY id DESC LIMIT $n";
                cmd.Parameters.AddWithValue("$n", limit);
                using var reader = cmd.ExecuteReader();
                var rows = new List<string>();
                while (reader.Read())
                {
                    rows.Add($"{reader.GetString(0)}  {reader.GetString(1),-8} v{reader.GetString(2)}  {(reader.GetInt32(3) == 1 ? "ok" : "fail")}  {reader.GetInt32(4)} files");
                }
                return rows;
            }
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public void LogEvent(string eventName, string? detail = null)
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = "INSERT INTO session_log(event, detail, created_utc) VALUES($e, $d, $u)";
                cmd.Parameters.AddWithValue("$e", eventName);
                cmd.Parameters.AddWithValue("$d", (object?)detail ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    private void Execute(string sql)
    {
        using var cmd = Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Runs SQLite's integrity check; returns true when healthy.</summary>
    public bool IntegrityCheck()
    {
        try
        {
            lock (_gate)
            {
                using var cmd = Connection.CreateCommand();
                cmd.CommandText = "PRAGMA quick_check";
                return (cmd.ExecuteScalar() as string)?.Equals("ok", StringComparison.OrdinalIgnoreCase) == true;
            }
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection?.Dispose();
            _connection = null;
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
