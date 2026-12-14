using MacPadWin.Config;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class ConfigAndSettingsTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigAndSettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MacPadWinTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient file lock in temp cleanup
        }
    }

    [Fact]
    public void AppConfig_DefaultsAndSanitizedClamping_MatchSpecification()
    {
        var defaults = new AppConfig();
        Assert.True(defaults.ThreeFingerDragEnabled);
        Assert.Equal(500, defaults.ThreeFingerDragReleaseDelayMs);
        Assert.Equal(1.0, defaults.ThreeFingerDragSensitivity);
        Assert.Equal(1.8, defaults.ThreeFingerDragActivationMm);
        Assert.True(defaults.ThreeFingerDragAllowReposition);
        Assert.Equal(2.5, defaults.ThreeFingerDragStaggerCancelMm);
        Assert.True(defaults.TwoFingerSwipeEnabled);
        Assert.Equal(18.0, defaults.TwoFingerSwipeThresholdMm);
        Assert.Equal(450, defaults.TwoFingerSwipeCooldownMs);
        Assert.Equal(SwipeActionMethod.AppCommand, defaults.TwoFingerSwipeMethod);
        Assert.False(defaults.InvertTwoFingerSwipeDirection);
        Assert.Contains("chrome.exe", defaults.TwoFingerSwipeProcesses);
        Assert.Contains("explorer.exe", defaults.TwoFingerSwipeProcesses);
        Assert.False(defaults.SmartZoomEnabled);
        Assert.Equal(320, defaults.SmartZoomMaxDoubleTapMs);
        Assert.Equal(3.0, defaults.SmartZoomMaxMovementMm);
        Assert.True(defaults.AutoRecoverBluetooth);
        Assert.Equal(3000, defaults.BluetoothResumeDelayMs);
        Assert.True(defaults.StartWithWindows);

        var outOfRange = new AppConfig
        {
            ThreeFingerDragReleaseDelayMs = 9999,
            ThreeFingerDragSensitivity = 0.01,
            ThreeFingerDragActivationMm = 99.0,
            ThreeFingerDragStaggerCancelMm = 0.1,
            TwoFingerSwipeThresholdMm = 100.0,
            TwoFingerSwipeCooldownMs = 5,
            SmartZoomMaxDoubleTapMs = 50,
            SmartZoomMaxMovementMm = 50.0,
            BluetoothResumeDelayMs = 99999
        }.Sanitized();

        Assert.Equal(2000, outOfRange.ThreeFingerDragReleaseDelayMs);
        Assert.Equal(0.2, outOfRange.ThreeFingerDragSensitivity);
        Assert.Equal(8.0, outOfRange.ThreeFingerDragActivationMm);
        Assert.Equal(1.0, outOfRange.ThreeFingerDragStaggerCancelMm);
        Assert.Equal(50.0, outOfRange.TwoFingerSwipeThresholdMm);
        Assert.Equal(100, outOfRange.TwoFingerSwipeCooldownMs);
        Assert.Equal(150, outOfRange.SmartZoomMaxDoubleTapMs);
        Assert.Equal(10.0, outOfRange.SmartZoomMaxMovementMm);
        Assert.Equal(15000, outOfRange.BluetoothResumeDelayMs);
    }

    [Fact]
    public void JsonConfigStore_RoundTripsInTempDirectory_AndFallsBackOnMissingOrCorruptJson()
    {
        var warnings = new List<string>();
        var store = new JsonConfigStore(_tempDir, msg => warnings.Add(msg));

        // Missing config file -> returns defaults without error
        AppConfig initial = store.Load();
        Assert.False(initial.SmartZoomEnabled);
        Assert.Empty(warnings);

        // Save and reload custom config
        var custom = new AppConfig
        {
            ThreeFingerDragReleaseDelayMs = 750,
            ThreeFingerDragSensitivity = 1.6,
            TwoFingerSwipeMethod = SwipeActionMethod.AltArrowKeys,
            InvertTwoFingerSwipeDirection = true,
            SmartZoomEnabled = true,
            TwoFingerSwipeProcesses = ["chrome.exe", "msedge.exe"]
        };
        store.Save(custom);
        Assert.True(File.Exists(store.ConfigFilePath));

        AppConfig reloaded = store.Load();
        Assert.Equal(750, reloaded.ThreeFingerDragReleaseDelayMs);
        Assert.Equal(1.6, reloaded.ThreeFingerDragSensitivity);
        Assert.Equal(SwipeActionMethod.AltArrowKeys, reloaded.TwoFingerSwipeMethod);
        Assert.True(reloaded.InvertTwoFingerSwipeDirection);
        Assert.True(reloaded.SmartZoomEnabled);
        Assert.Equal(new[] { "chrome.exe", "msedge.exe" }, reloaded.TwoFingerSwipeProcesses);

        // Corrupt JSON -> falls back to defaults and logs warning
        File.WriteAllText(store.ConfigFilePath, "{ not valid json !!!");
        AppConfig fallback = store.Load();
        Assert.False(fallback.SmartZoomEnabled);
        Assert.Equal(500, fallback.ThreeFingerDragReleaseDelayMs);
        Assert.Single(warnings);
    }

    [Fact]
    public void PtpRegistrySnapshot_PureBackupAndRestoreLogic_PreservesOriginalValuesAndNullDeletions()
    {
        var simulatedRegistry = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ScrollDirection"] = 1,
            ["ThreeFingerSlideEnabled"] = 1,
            ["RightClickZoneEnabled"] = null // absent before MacPadWin
        };

        PtpRegistrySnapshot snapshot = JsonConfigStore.BuildBackupSnapshot(name =>
            simulatedRegistry.TryGetValue(name, out int? val) ? val : null);

        string json = JsonConfigStore.SerializeSnapshot(snapshot);
        PtpRegistrySnapshot? roundTripped = JsonConfigStore.DeserializeSnapshot(json);

        Assert.NotNull(roundTripped);
        var ops = JsonConfigStore.ComputeRestoreOperations(roundTripped!).ToDictionary(x => x.Name, x => x.ValueToRestore);

        Assert.Equal(1, ops["ScrollDirection"]);
        Assert.Equal(1, ops["ThreeFingerSlideEnabled"]);
        Assert.Null(ops["RightClickZoneEnabled"]);

        Assert.Equal(0, PtpRegistrySnapshot.RecommendedMacOsValues["ScrollDirection"]);
        Assert.Equal(0, PtpRegistrySnapshot.RecommendedMacOsValues["ThreeFingerSlideEnabled"]);
        Assert.Equal(2, PtpRegistrySnapshot.RecommendedMacOsValues["FourFingerSlideEnabled"]);
        Assert.Equal("\"C:\\Program Files\\MacPadWin\\MacPadWin.exe\"",
            JsonConfigStore.FormatAutostartCommand(@"C:\Program Files\MacPadWin\MacPadWin.exe"));
    }

    [Theory]
    [InlineData(ClickStrengthPreset.Light, false, 0, 0x040415, 0x000010)]
    [InlineData(ClickStrengthPreset.Light, true, 0, 0x000015, 0x000010)]
    [InlineData(ClickStrengthPreset.Medium, false, 0, 0x060617, 0x000014)]
    [InlineData(ClickStrengthPreset.Medium, true, 0, 0x000017, 0x000014)]
    [InlineData(ClickStrengthPreset.Firm, false, 0, 0x08081E, 0x020218)]
    [InlineData(ClickStrengthPreset.Firm, true, 0, 0x00001E, 0x000018)]
    [InlineData(ClickStrengthPreset.Maximum, false, 0, 0xFFFFFF, 0xFFFFFF)]
    [InlineData(ClickStrengthPreset.Disabled, false, 1, 0x000000, 0x000000)]
    public void AmtPtpSettings_WithPresetAndToPresetAndSilent_MatchDriverBitmasks(
        ClickStrengthPreset preset,
        bool silent,
        int expectedButtonDisabled,
        int expectedClick,
        int expectedRelease)
    {
        var baseSettings = new AmtPtpSettings();
        AmtPtpSettings updated = AmtPtpSettings.WithPreset(baseSettings, preset, silent);

        Assert.Equal(expectedButtonDisabled, updated.ButtonDisabled);
        Assert.Equal(expectedClick, updated.FeedbackClick);
        Assert.Equal(expectedRelease, updated.FeedbackRelease);

        (ClickStrengthPreset decodedPreset, bool decodedSilent) = updated.ToPresetAndSilent();
        Assert.Equal(preset, decodedPreset);
        Assert.Equal(preset is ClickStrengthPreset.Light or ClickStrengthPreset.Medium or ClickStrengthPreset.Firm && silent, decodedSilent);
    }
}
