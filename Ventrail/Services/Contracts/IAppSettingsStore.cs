using Ventrail.Models;

namespace Ventrail.Services.Contracts;

/// <summary>Remembers the Settings page choices. Never throws: a problem means "use the defaults".</summary>
public interface IAppSettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}
