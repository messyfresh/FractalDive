using Velopack;
using Velopack.Sources;

namespace FractalDive.App.Updates;

public class UpdateService
{
    private readonly Lazy<UpdateManager> _manager = new(() =>
        new UpdateManager(new GithubSource("https://github.com/messyfresh/FractalDive", null, false)));

    private UpdateManager GetManager() => _manager.Value;

    private UpdateManager? TryGetManager()
    {
        try { return GetManager(); }
        catch { return null; }
    }

    public bool IsInstalled => TryGetManager()?.IsInstalled ?? false;

    public string? CurrentVersion => TryGetManager()?.CurrentVersion?.ToString();

    public async Task<UpdateInfo?> CheckAsync() => await GetManager().CheckForUpdatesAsync();

    public async Task DownloadAsync(UpdateInfo info, Action<int> progress) =>
        await GetManager().DownloadUpdatesAsync(info, progress);

    public void ApplyAndRestart(UpdateInfo info) => GetManager().ApplyUpdatesAndRestart(info);
}
