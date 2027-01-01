using FractalDive.Core;
using Microsoft.Data.Sqlite;

// Crash-simulation helper for SceneStoreTests. NOT product code.
// Usage: SceneStoreCrashWriter <dbPath> <markerBase>
//   1. Commits scene A through SceneStore (the safe path).
//   2. Writes "<markerBase>.a".
//   3. Opens a RAW transaction that inserts scene B and moves the session
//      pointer — and never commits.
//   4. Writes "<markerBase>.b" and sleeps. The test then kills this process
//      mid-transaction and verifies the store still returns A intact.
if (args.Length != 2)
{
    Console.Error.WriteLine("usage: SceneStoreCrashWriter <dbPath> <markerBase>");
    return 2;
}
var dbPath = args[0];
var markerBase = args[1];

using (var store = new SceneStore(dbPath))
{
    store.SaveScene(CrashTestScenes.A);
}
File.WriteAllText(markerBase + ".a", "A-committed");

var builder = new SqliteConnectionStringBuilder { DataSource = dbPath };
using var raw = new SqliteConnection(builder.ToString());
raw.Open();
using var tx = raw.BeginTransaction();
using (var cmd = raw.CreateCommand())
{
    cmd.Transaction = tx;
    cmd.CommandText = """
        INSERT INTO snapshots (center_x, center_y, horizontal_span, zoom,
                               fractal_id, palette_id, iter_policy, scene_version, created_utc)
        VALUES ($x, $y, $span, $zoom, $fractal, $palette, $policy, $version, $utc);
        """;
    var b = CrashTestScenes.B;
    cmd.Parameters.AddWithValue("$x", b.CenterX);
    cmd.Parameters.AddWithValue("$y", b.CenterY);
    cmd.Parameters.AddWithValue("$span", b.HorizontalSpan);
    cmd.Parameters.AddWithValue("$zoom", b.Zoom);
    cmd.Parameters.AddWithValue("$fractal", b.FractalId);
    cmd.Parameters.AddWithValue("$palette", b.PaletteId);
    cmd.Parameters.AddWithValue("$policy", b.IterationPolicy);
    cmd.Parameters.AddWithValue("$version", b.SceneVersion);
    cmd.Parameters.AddWithValue("$utc", DateTime.UtcNow.ToString("o"));
    cmd.ExecuteNonQuery();
}
long bId;
using (var cmd = raw.CreateCommand())
{
    cmd.Transaction = tx;
    cmd.CommandText = "SELECT MAX(id) FROM snapshots;";
    bId = (long)cmd.ExecuteScalar()!;
}
using (var cmd = raw.CreateCommand())
{
    cmd.Transaction = tx;
    cmd.CommandText = """
        INSERT INTO session (id, current_snapshot_id) VALUES (1, $id)
        ON CONFLICT(id) DO UPDATE SET current_snapshot_id = excluded.current_snapshot_id;
        """;
    cmd.Parameters.AddWithValue("$id", bId);
    cmd.ExecuteNonQuery();
}
File.WriteAllText(markerBase + ".b", "B-in-uncommitted-transaction");
Thread.Sleep(TimeSpan.FromSeconds(120));
return 0;
