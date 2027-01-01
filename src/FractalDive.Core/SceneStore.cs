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

/// <summary>One visible history entry (filmstrip item): a scene plus its thumbnail.</summary>
public sealed record HistoryEntry(
    long Id,
    SceneSnapshot Scene,
    string Kind,
    byte[]? ThumbnailPng,
    string CreatedUtc);

/// <summary>A named, user-saved spot. Spots are never pruned by history maintenance.</summary>
public sealed record SavedSpot(
    long Id,
    string Name,
    SceneSnapshot Scene,
    byte[]? ThumbnailPng,
    string CreatedUtc);

/// <summary>
/// Product state store (Round 2 spike, promoted in Round 3). SQLite with
/// WAL + synchronous=FULL. Three layers over one snapshots table:
///   - session pointer: the scene the app reopens on (checkpoints move it);
///   - history entries: one per meaningful gesture, with thumbnails —
///     Undo/Redo/JumpTo move within them; a new commit truncates the redo
///     tail; amending rewrites the current entry in place (palette changes);
///   - named spots: permanent until the user deletes them.
/// Preferences live in their own table, outside history, so Undo can never
/// change wheel speed. Every public method is serialized on one lock; the
/// single connection is never used concurrently.
/// </summary>
public sealed class SceneStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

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
            CREATE TABLE IF NOT EXISTS history_entries (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                snapshot_id INTEGER NOT NULL REFERENCES snapshots(id),
                kind        TEXT    NOT NULL,
                thumbnail   BLOB    NULL,
                created_utc TEXT    NOT NULL
            );
            CREATE TABLE IF NOT EXISTS history_state (
                id               INTEGER PRIMARY KEY CHECK (id = 1),
                current_entry_id INTEGER NULL REFERENCES history_entries(id)
            );
            CREATE TABLE IF NOT EXISTS spots (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                name        TEXT    NOT NULL,
                snapshot_id INTEGER NOT NULL REFERENCES snapshots(id),
                thumbnail   BLOB    NULL,
                created_utc TEXT    NOT NULL
            );
            """);
    }

    public string JournalMode
    {
        get
        {
            lock (_gate)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode;";
                return (string)cmd.ExecuteScalar()!;
            }
        }
    }

    // ---------- session layer ----------

    /// <summary>Insert a snapshot and point the session at it, atomically.</summary>
    public long SaveScene(SceneSnapshot scene)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            long id = InsertSnapshot(tx, scene);
            MoveSessionPointer(tx, id);
            tx.Commit();
            return id;
        }
    }

    /// <summary>The last committed scene the session points at, or null.</summary>
    public SceneSnapshot? LoadCurrent()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT s.center_x, s.center_y, s.horizontal_span, s.zoom,
                       s.fractal_id, s.palette_id, s.iter_policy, s.scene_version
                FROM session JOIN snapshots s ON s.id = session.current_snapshot_id
                WHERE session.id = 1;
                """;
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadScene(reader) : null;
        }
    }

    public int SnapshotCount
    {
        get
        {
            lock (_gate)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM snapshots;";
                return (int)(long)cmd.ExecuteScalar()!;
            }
        }
    }

    // ---------- history layer ----------

    public long? CurrentHistoryEntryId
    {
        get
        {
            lock (_gate)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT current_entry_id FROM history_state WHERE id = 1;";
                return cmd.ExecuteScalar() as long?;
            }
        }
    }

    public int HistoryCount
    {
        get
        {
            lock (_gate)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM history_entries;";
                return (int)(long)cmd.ExecuteScalar()!;
            }
        }
    }

    /// <summary>
    /// Push a new history entry for a completed gesture. Any redo tail
    /// (entries after the current one) is truncated first. Moves the
    /// session pointer to the new scene. Returns the entry id.
    /// </summary>
    public long CommitHistoryEntry(SceneSnapshot scene, string kind, byte[]? thumbnailPng)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            long? current = GetCurrentEntryId();
            if (current is not null)
            {
                using var del = _connection.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM history_entries WHERE id > $cur;";
                del.Parameters.AddWithValue("$cur", current.Value);
                del.ExecuteNonQuery();
            }
            long snapshotId = InsertSnapshot(tx, scene);
            long entryId;
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO history_entries (snapshot_id, kind, thumbnail, created_utc)
                    VALUES ($snap, $kind, $thumb, $utc);
                    SELECT last_insert_rowid();
                    """;
                cmd.Parameters.AddWithValue("$snap", snapshotId);
                cmd.Parameters.AddWithValue("$kind", kind);
                cmd.Parameters.AddWithValue("$thumb", (object?)thumbnailPng ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$utc", UtcNow());
                entryId = (long)cmd.ExecuteScalar()!;
            }
            SetCurrentEntry(tx, entryId);
            MoveSessionPointer(tx, snapshotId);
            tx.Commit();
            return entryId;
        }
    }

    /// <summary>
    /// Rewrite the current history entry's scene in place (e.g. a palette
    /// change — not a gesture, so no new entry). Falls back to a plain
    /// session save when there is no history yet. The session pointer moves
    /// with it. A non-null thumbnail replaces the entry's thumbnail.
    /// </summary>
    public void AmendCurrentHistoryEntry(SceneSnapshot scene, byte[]? thumbnailPng)
    {
        lock (_gate)
        {
            long? current = GetCurrentEntryId();
            if (current is null)
            {
                using var tx0 = _connection.BeginTransaction();
                MoveSessionPointer(tx0, InsertSnapshot(tx0, scene));
                tx0.Commit();
                return;
            }
            using var tx = _connection.BeginTransaction();
            long snapshotId = InsertSnapshot(tx, scene);
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = thumbnailPng is null
                    ? "UPDATE history_entries SET snapshot_id = $snap WHERE id = $id;"
                    : "UPDATE history_entries SET snapshot_id = $snap, thumbnail = $thumb WHERE id = $id;";
                cmd.Parameters.AddWithValue("$snap", snapshotId);
                if (thumbnailPng is not null)
                    cmd.Parameters.AddWithValue("$thumb", thumbnailPng);
                cmd.Parameters.AddWithValue("$id", current.Value);
                cmd.ExecuteNonQuery();
            }
            MoveSessionPointer(tx, snapshotId);
            tx.Commit();
        }
    }

    /// <summary>Replace only the current entry's thumbnail (e.g. when the refined frame lands).</summary>
    public void UpdateCurrentEntryThumbnail(byte[] thumbnailPng)
    {
        lock (_gate)
        {
            long? current = GetCurrentEntryId();
            if (current is null) return;
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE history_entries SET thumbnail = $thumb WHERE id = $id;";
            cmd.Parameters.AddWithValue("$thumb", thumbnailPng);
            cmd.Parameters.AddWithValue("$id", current.Value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Move one step back in history; returns the scene there, or null if at the start.</summary>
    public SceneSnapshot? Undo()
    {
        lock (_gate)
        {
            long? current = GetCurrentEntryId();
            if (current is null) return null;
            return MoveToEntry(RelativeEntryId(current.Value, older: true));
        }
    }

    /// <summary>Move one step forward in history; returns the scene there, or null if at the head.</summary>
    public SceneSnapshot? Redo()
    {
        lock (_gate)
        {
            long? current = GetCurrentEntryId();
            if (current is null) return null;
            return MoveToEntry(RelativeEntryId(current.Value, older: false));
        }
    }

    /// <summary>Jump straight to a history entry (filmstrip click). Returns its scene, or null.</summary>
    public SceneSnapshot? JumpToHistory(long entryId)
    {
        lock (_gate) return MoveToEntry(entryId);
    }

    /// <summary>All history entries, oldest first, with scenes and thumbnails.</summary>
    public IReadOnlyList<HistoryEntry> GetHistory()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT e.id, e.kind, e.thumbnail, e.created_utc,
                       s.center_x, s.center_y, s.horizontal_span, s.zoom,
                       s.fractal_id, s.palette_id, s.iter_policy, s.scene_version
                FROM history_entries e JOIN snapshots s ON s.id = e.snapshot_id
                ORDER BY e.id ASC;
                """;
            var entries = new List<HistoryEntry>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                entries.Add(new HistoryEntry(
                    reader.GetInt64(0),
                    ReadScene(reader, 4),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : (byte[])reader[2],
                    reader.GetString(3)));
            }
            return entries;
        }
    }

    /// <summary>The scene of the current history entry, or null if history is empty.</summary>
    public SceneSnapshot? LoadCurrentHistoryScene()
    {
        lock (_gate)
        {
            long? current = GetCurrentEntryId();
            if (current is null) return null;
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT s.center_x, s.center_y, s.horizontal_span, s.zoom,
                       s.fractal_id, s.palette_id, s.iter_policy, s.scene_version
                FROM history_entries e JOIN snapshots s ON s.id = e.snapshot_id
                WHERE e.id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", current.Value);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadScene(reader) : null;
        }
    }

    /// <summary>
    /// Delete every history entry (and any snapshot left unreferenced),
    /// leaving the session pointer and named spots untouched. Used by the
    /// Equation Lab (Round 6): applying a new equation starts a fresh Lab
    /// history, because history entries are views of one equation.
    /// </summary>
    public void ClearHistory()
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM history_state;
                    DELETE FROM history_entries;
                    DELETE FROM snapshots
                    WHERE id NOT IN (SELECT current_snapshot_id FROM session)
                      AND id NOT IN (SELECT snapshot_id FROM spots);
                    """;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>
    /// Bound history growth: drop the oldest entries beyond
    /// <paramref name="maxEntries"/>, never the current entry. Spots and
    /// the session pointer are unaffected (their snapshots stay referenced).
    /// </summary>
    public void PruneHistory(int maxEntries)
    {
        lock (_gate)
        {
            int count = HistoryCountUnlocked();
            if (count <= maxEntries) return;
            long? current = GetCurrentEntryId();
            int toDelete = count - maxEntries;
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                DELETE FROM history_entries
                WHERE id IN (SELECT id FROM history_entries
                             WHERE id != $cur ORDER BY id ASC LIMIT $n);
                """;
            cmd.Parameters.AddWithValue("$cur", (object?)current ?? -1L);
            cmd.Parameters.AddWithValue("$n", toDelete);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------- spots ----------

    public long SaveSpot(string name, SceneSnapshot scene, byte[]? thumbnailPng)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            long snapshotId = InsertSnapshot(tx, scene);
            long id;
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO spots (name, snapshot_id, thumbnail, created_utc)
                    VALUES ($name, $snap, $thumb, $utc);
                    SELECT last_insert_rowid();
                    """;
                cmd.Parameters.AddWithValue("$name", name);
                cmd.Parameters.AddWithValue("$snap", snapshotId);
                cmd.Parameters.AddWithValue("$thumb", (object?)thumbnailPng ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$utc", UtcNow());
                id = (long)cmd.ExecuteScalar()!;
            }
            tx.Commit();
            return id;
        }
    }

    public IReadOnlyList<SavedSpot> ListSpots()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT p.id, p.name, p.thumbnail, p.created_utc,
                       s.center_x, s.center_y, s.horizontal_span, s.zoom,
                       s.fractal_id, s.palette_id, s.iter_policy, s.scene_version
                FROM spots p JOIN snapshots s ON s.id = p.snapshot_id
                ORDER BY p.id ASC;
                """;
            var spots = new List<SavedSpot>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                spots.Add(new SavedSpot(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    ReadScene(reader, 4),
                    reader.IsDBNull(2) ? null : (byte[])reader[2],
                    reader.GetString(3)));
            }
            return spots;
        }
    }

    public void DeleteSpot(long spotId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM spots WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", spotId);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------- maintenance ----------

    /// <summary>
    /// Delete snapshot rows nothing references (session, history, spots),
    /// keeping the newest <paramref name="keepUnreferenced"/> of them
    /// (recent checkpoints are useful crash forensics).
    /// </summary>
    public void PruneOrphanSnapshots(int keepUnreferenced = 100)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id FROM snapshots
                WHERE id NOT IN (SELECT current_snapshot_id FROM session)
                  AND id NOT IN (SELECT snapshot_id FROM history_entries)
                  AND id NOT IN (SELECT snapshot_id FROM spots)
                ORDER BY id DESC;
                """;
            var orphans = new List<long>();
            using (var reader = cmd.ExecuteReader())
                while (reader.Read()) orphans.Add(reader.GetInt64(0));
            foreach (long id in orphans.Skip(keepUnreferenced))
            {
                using var del = _connection.CreateCommand();
                del.CommandText = "DELETE FROM snapshots WHERE id = $id;";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// Write a consistent copy of the database to <paramref name="path"/>
    /// using SQLite's VACUUM INTO (safe against a live WAL database,
    /// unlike copying the file). An existing file at the path is replaced.
    /// </summary>
    public void BackupTo(string path)
    {
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (dir is not null) Directory.CreateDirectory(dir);
            if (File.Exists(path)) File.Delete(path);
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "VACUUM INTO $path;";
            cmd.Parameters.AddWithValue("$path", path);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------- preferences (outside history) ----------

    /// <summary>Preferences are deliberately NOT part of scene history.</summary>
    public void SetPreference(string key, string value)
    {
        lock (_gate)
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
    }

    public string? GetPreference(string key)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT value FROM preferences WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    // ---------- internals (call with _gate held) ----------

    private int HistoryCountUnlocked()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM history_entries;";
        return (int)(long)cmd.ExecuteScalar()!;
    }

    private long? GetCurrentEntryId()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT current_entry_id FROM history_state WHERE id = 1;";
        return cmd.ExecuteScalar() as long?;
    }

    private long? RelativeEntryId(long currentId, bool older)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = older
            ? "SELECT id FROM history_entries WHERE id < $cur ORDER BY id DESC LIMIT 1;"
            : "SELECT id FROM history_entries WHERE id > $cur ORDER BY id ASC LIMIT 1;";
        cmd.Parameters.AddWithValue("$cur", currentId);
        return cmd.ExecuteScalar() as long?;
    }

    private SceneSnapshot? MoveToEntry(long? entryId)
    {
        if (entryId is null) return null;
        using var tx = _connection.BeginTransaction();
        long? snapshotId;
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT snapshot_id FROM history_entries WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", entryId.Value);
            snapshotId = cmd.ExecuteScalar() as long?;
        }
        if (snapshotId is null) { tx.Rollback(); return null; }
        SetCurrentEntry(tx, entryId.Value);
        MoveSessionPointer(tx, snapshotId.Value);
        tx.Commit();
        return LoadSceneById(snapshotId.Value);
    }

    private SceneSnapshot? LoadSceneById(long snapshotId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT center_x, center_y, horizontal_span, zoom,
                   fractal_id, palette_id, iter_policy, scene_version
            FROM snapshots WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", snapshotId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadScene(reader) : null;
    }

    private long InsertSnapshot(SqliteTransaction tx, SceneSnapshot scene)
    {
        using var cmd = _connection.CreateCommand();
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
        cmd.Parameters.AddWithValue("$utc", UtcNow());
        return (long)cmd.ExecuteScalar()!;
    }

    private void MoveSessionPointer(SqliteTransaction tx, long snapshotId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO session (id, current_snapshot_id) VALUES (1, $id)
            ON CONFLICT(id) DO UPDATE SET current_snapshot_id = excluded.current_snapshot_id;
            """;
        cmd.Parameters.AddWithValue("$id", snapshotId);
        cmd.ExecuteNonQuery();
    }

    private void SetCurrentEntry(SqliteTransaction tx, long entryId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO history_state (id, current_entry_id) VALUES (1, $id)
            ON CONFLICT(id) DO UPDATE SET current_entry_id = excluded.current_entry_id;
            """;
        cmd.Parameters.AddWithValue("$id", entryId);
        cmd.ExecuteNonQuery();
    }

    private static SceneSnapshot ReadScene(SqliteDataReader reader, int offset = 0) => new(
        reader.GetString(offset + 0), reader.GetString(offset + 1), reader.GetString(offset + 2),
        reader.GetDouble(offset + 3), reader.GetString(offset + 4), reader.GetString(offset + 5),
        reader.GetString(offset + 6), reader.GetInt32(offset + 7));

    private static string UtcNow() => DateTime.UtcNow.ToString("o");

    private void Execute(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        lock (_gate) _connection.Dispose();
    }
}

/// <summary>Default on-disk locations for the product state store.</summary>
public static class StatePaths
{
    public static string StateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FractalDive");

    public static string StateDbPath => Path.Combine(StateDirectory, "state.db");

    /// <summary>
    /// The Equation Lab's own store file (Round 6). A separate database is
    /// the Lab's isolation boundary: Lab work can never touch the main
    /// explorer's state, and the main app never opens this file.
    /// </summary>
    public static string LabDbPath => Path.Combine(StateDirectory, "lab-state.db");

    /// <summary>Portable backup outside package-managed storage (Astra §5.4).</summary>
    public static string BackupDbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "FractalDive", "state-backup.db");

    public static SceneStore OpenDefault()
    {
        Directory.CreateDirectory(StateDirectory);
        return new SceneStore(StateDbPath);
    }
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
        PaletteId: "rainbow",
        IterationPolicy: "auto",
        SceneVersion: 1);

    public static readonly SceneSnapshot B = new(
        CenterX: "-0.5",
        CenterY: "0.5",
        HorizontalSpan: "3.0",
        Zoom: 1.0,
        FractalId: "mandelbrot",
        PaletteId: "ocean",
        IterationPolicy: "manual",
        SceneVersion: 1);
}
