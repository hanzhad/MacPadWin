using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using MacPadWin.Models;
using Microsoft.Win32;

namespace MacPadWin.Config;

public sealed class JsonConfigStore : IConfigStore
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "MacPadWin";
    private const string PrecisionTouchPadRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";

    private const uint SpiSetTouchpadParameters = 0x00AF;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Action<string>? _warn;

    public string ConfigFilePath { get; }
    public string PtpBackupFilePath { get; }

    public JsonConfigStore(string? baseDirectory = null, Action<string>? warn = null)
    {
        string appDataDir = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MacPadWin");

        ConfigFilePath = Path.Combine(appDataDir, "config.json");
        PtpBackupFilePath = Path.Combine(appDataDir, "ptp-backup.json");
        _warn = warn;
    }

    public AppConfig Load() => LoadFromFile(ConfigFilePath, _warn);

    public void Save(AppConfig config) => SaveToFile(ConfigFilePath, config);

    public static AppConfig LoadFromFile(string filePath, Action<string>? warn = null)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return new AppConfig();
            }

            string json = File.ReadAllText(filePath);
            return DeserializeConfig(json, warn);
        }
        catch (Exception ex)
        {
            string msg = $"Failed to load config from '{filePath}': {ex.Message}. Using defaults.";
            Trace.TraceWarning(msg);
            warn?.Invoke(msg);
            return new AppConfig();
        }
    }

    public static void SaveToFile(string filePath, AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = SerializeConfig(config.Sanitized());
        WriteAtomicUtf8(filePath, json);
    }

    public static string SerializeConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public static AppConfig DeserializeConfig(string? json, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AppConfig();
        }

        try
        {
            AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            return (parsed ?? new AppConfig()).Sanitized();
        }
        catch (Exception ex)
        {
            string msg = $"Corrupt config JSON detected: {ex.Message}. Falling back to defaults.";
            Trace.TraceWarning(msg);
            warn?.Invoke(msg);
            return new AppConfig();
        }
    }

    public static string FormatAutostartCommand(string? processPath = null)
    {
        string path = processPath ?? Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Environment.ProcessPath is unavailable for autostart registration.");
        }

        return $"\"{path}\"";
    }

    public bool IsAutostartEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
        object? value = key?.GetValue(RunValueName);
        return value is string s && !string.IsNullOrWhiteSpace(s);
    }

    public void SetAutostart(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
        if (key is null)
        {
            throw new InvalidOperationException($"Unable to open HKCU\\{RunRegistryPath}");
        }

        if (enabled)
        {
            key.SetValue(RunValueName, FormatAutostartCommand(), RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    public bool HasPrecisionTouchPadBackup() => File.Exists(PtpBackupFilePath);

    public bool SetupPrecisionTouchPadDefaults()
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(PrecisionTouchPadRegistryPath, writable: true)
            ?? throw new InvalidOperationException($"Unable to open HKCU\\{PrecisionTouchPadRegistryPath}");

        if (!File.Exists(PtpBackupFilePath))
        {
            PtpRegistrySnapshot snapshot = BuildBackupSnapshot(name =>
            {
                object? raw = key.GetValue(name);
                return raw is int i ? i : raw is uint u ? unchecked((int)u) : null;
            });

            string? dir = Path.GetDirectoryName(PtpBackupFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            WriteAtomicUtf8(PtpBackupFilePath, SerializeSnapshot(snapshot));
        }

        foreach (KeyValuePair<string, int> kv in PtpRegistrySnapshot.RecommendedMacOsValues)
        {
            key.SetValue(kv.Key, kv.Value, RegistryValueKind.DWord);
        }

        NotifyPrecisionTouchPadChanged();
        return true;
    }

    public bool RestorePrecisionTouchPadBackup()
    {
        if (!File.Exists(PtpBackupFilePath))
        {
            return false;
        }

        string json = File.ReadAllText(PtpBackupFilePath);
        PtpRegistrySnapshot? snapshot = DeserializeSnapshot(json);
        if (snapshot is null)
        {
            return false;
        }

        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PrecisionTouchPadRegistryPath, writable: true);
        if (key is null)
        {
            return false;
        }

        foreach ((string name, int? value) in ComputeRestoreOperations(snapshot))
        {
            if (value.HasValue)
            {
                key.SetValue(name, value.Value, RegistryValueKind.DWord);
            }
            else
            {
                key.DeleteValue(name, throwOnMissingValue: false);
            }
        }

        NotifyPrecisionTouchPadChanged();
        return true;
    }

    public static PtpRegistrySnapshot BuildBackupSnapshot(Func<string, int?> readCurrentValue)
    {
        ArgumentNullException.ThrowIfNull(readCurrentValue);
        var values = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in PtpRegistrySnapshot.RecommendedMacOsValues.Keys)
        {
            values[name] = readCurrentValue(name);
        }

        return new PtpRegistrySnapshot
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Values = values
        };
    }

    public static IReadOnlyList<(string Name, int? ValueToRestore)> ComputeRestoreOperations(PtpRegistrySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var ops = new List<(string, int?)>(snapshot.Values.Count);
        foreach (KeyValuePair<string, int?> kv in snapshot.Values)
        {
            ops.Add((kv.Key, kv.Value));
        }

        return ops;
    }

    public static string SerializeSnapshot(PtpRegistrySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, JsonOptions);
    }

    public static PtpRegistrySnapshot? DeserializeSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PtpRegistrySnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteAtomicUtf8(string targetPath, string content)
    {
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tempPath, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (File.Exists(targetPath))
        {
            File.Replace(tempPath, targetPath, destinationBackupFileName: null);
        }
        else
        {
            File.Move(tempPath, targetPath);
        }
    }

    private static void NotifyPrecisionTouchPadChanged()
    {
        try
        {
            // Best-effort OS notification; Windows 11 may still require Explorer restart for 3/4-finger swipe keys.
            _ = SystemParametersInfo(SpiSetTouchpadParameters, 0, IntPtr.Zero, SpifUpdateIniFile | SpifSendChange);
        }
        catch
        {
            // Non-fatal
        }

        try
        {
            _ = SendMessageTimeout(
                HwndBroadcast,
                WmSettingChange,
                UIntPtr.Zero,
                "PrecisionTouchPad",
                SmtoAbortIfHung,
                500,
                out _);
        }
        catch
        {
            // Non-fatal
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);
}
