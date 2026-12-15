using Ventrail.Models;
using Ventrail.Services.Contracts;

namespace Ventrail.Services.Mock;

/// <summary>Demo mode and tests: settings last only while the app runs (nothing is written to disk).</summary>
public class InMemoryAppSettingsStore : IAppSettingsStore
{
    private AppSettings _settings;

    public InMemoryAppSettingsStore(AppSettings? initial = null)
    {
        _settings = initial?.Copy() ?? new AppSettings();
    }

    public int SaveCount { get; private set; }

    public AppSettings Load() => _settings.Copy();

    public void Save(AppSettings settings)
    {
        _settings = settings.Copy();
        SaveCount++;
    }
}
