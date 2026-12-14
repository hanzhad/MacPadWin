using MacPadWin.Models;

namespace MacPadWin.Config;

public interface IConfigStore
{
    string ConfigFilePath { get; }
    string PtpBackupFilePath { get; }

    AppConfig Load();
    void Save(AppConfig config);

    bool IsAutostartEnabled();
    void SetAutostart(bool enabled);

    bool SetupPrecisionTouchPadDefaults();
    bool RestorePrecisionTouchPadBackup();
    bool HasPrecisionTouchPadBackup();
}
