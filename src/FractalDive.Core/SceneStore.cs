using Microsoft.Data.Sqlite;

namespace FractalDive.Core;

/// <summary>
/// One immutable camera/scene snapshot. Center and span are stored as
/// round-trip-safe decimal TEXT — never as binary floating point — so a
/// 10^100-class location survives the store bit-for-bit (Astra review §5).
/// <see cref="Zoom"/> is a derived display value only; the canonical
/// precision lives in the TEXT fields.
/// </summary>
public sealed record SceneSnapshot(
    string CenterX,
    string CenterY,
    string HorizontalSpan,
    double Zoom,
    string FractalId,
    string PaletteId,
    string IterationPolicy,
    int SceneVersion);

/// <summary>
/// Minimal scene-store prototype for the Round 2 recovery spike.
/// SQLite with WAL + synchronous=FULL. A scene save is a single transaction:
/// insert the snapshot row and move the session pointer atomically, so a
/// crash mid-save can never leave the pointer aimed at a half-written scene.
/// Preferences (e.g. wheel speed) live in a separate table, outside the
/// scene/history chain, so Undo can never change them.
/// </summary>
public sealed class SceneStore : IDisposable
{
    private readonly SqliteConnection _connection;

    public SceneStore(string databasePath)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = databasePath };
        _connection = new SqliteConnection(builder.ToString());
        _connection.Open();
        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA synchronous=FULL;");
        Execute("""
            CREATE TABLE IF NOT EXISTS snapshots (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                center_x        TEXT    NOT NULL,
                center_y        TEXT    NOT NULL,
                horizontal_span TEXT    NOT NULL,
                zoom            REAL    NOT NULL,
                fractal_id      TEXT    NOT NULL,
                palette_id      TEXT    NOT NULL,
                iter_policy     TEXT    NOT NULL,
                scene_version   INTEGER NOT NULL,
                created_utc     TEXT    NOT NULL
            );
            CREATE TABLE IF NOT EXISTS session (
                id                  INTEGER PRIMARY KEY CHECK (id = 1),
                current_snapshot_id INTEGER NOT NULL REFERENCES snapshots(id)
            );
            CREATE TABLE IF NOT EXISTS preferences (
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """);
    }

    public string JournalMode
    {
        get
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode;";
            return (string)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Insert a snapshot and point the session at it, atomically.</summary>
    public long SaveScene(SceneSnapshot scene)
    {
        using var tx = _connection.BeginTransaction();
        long id;
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO snapshots (center_x, center_y, horizontal_span, zoom,
                                       fractal_id, palette_id, iter_policy, scene_version, created_utc)
                VALUES ($x, $y, $span, $zoom, $fractal, $palette, $policy, $version, $utc);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$x", scene.CenterX);
            cmd.Parameters.AddWithValue("$y", scene.CenterY);
            cmd.Parameters.AddWithValue("$span", scene.HorizontalSpan);
            cmd.Parameters.AddWithValue("$zoom", scene.Zoom);
            cmd.Parameters.AddWithValue("$fractal", scene.FractalId);
            cmd.Parameters.AddWithValue("$palette", scene.PaletteId);
            cmd.Parameters.AddWithValue("$policy", scene.IterationPolicy);
            cmd.Parameters.AddWithValue("$version", scene.SceneVersion);
            cmd.Parameters.AddWithValue("$utc", DateTime.UtcNow.ToString("o"));
            id = (long)cmd.ExecuteScalar()!;
        }
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO session (id, current_snapshot_id) VALUES (1, $id)
                ON CONFLICT(id) DO UPDATE SET current_snapshot_id = excluded.current_snapshot_id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return id;
    }

    /// <summary>The last committed scene the session points at, or null.</summary>
    public SceneSnapshot? LoadCurrent()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.center_x, s.center_y, s.horizontal_span, s.zoom,
                   s.fractal_id, s.palette_id, s.iter_policy, s.scene_version
            FROM session JOIN snapshots s ON s.id = session.current_snapshot_id
            WHERE session.id = 1;
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new SceneSnapshot(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetDouble(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetInt32(7));
    }

    public int SnapshotCount
    {
        get
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM snapshots;";
            return (int)(long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Preferences are deliberately NOT part of scene history.</summary>
    public void SetPreference(string key, string value)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO preferences (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    public string? GetPreference(string key)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    private void Execute(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>Shared scenes for the crash-recovery test (writer + test).</summary>
public static class CrashTestScenes
{
    public static readonly SceneSnapshot A = new(
        CenterX: "-0." + string.Concat(Enumerable.Repeat("1234567890", 12)),
        CenterY: "0." + string.Concat(Enumerable.Repeat("9876543210", 12)),
        HorizontalSpan: "0." + new string('0', 99) + "12345678901234567890",
        Zoom: 1e100,
        FractalId: "mandelbrot",
        PaletteId: "rainbow-1",
        IterationPolicy: "auto",
        SceneVersion: 1);

    public static readonly SceneSnapshot B = new(
        CenterX: "-0.5",
        CenterY: "0.5",
        HorizontalSpan: "3.0",
        Zoom: 1.0,
        FractalId: "mandelbrot",
        PaletteId: "ocean-1",
        IterationPolicy: "manual",
        SceneVersion: 1);
}
