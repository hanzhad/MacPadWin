namespace MacPadWin.Models;

public enum RecoveryState
{
    Unknown,
    Healthy,
    NeedsRecovery,
    Recovered,
    Failed
}

public sealed record TrackpadDeviceStatus(
    bool IsConnected,
    bool IsPrecisionDriverActive,
    string Transport,
    string ModelName,
    string DriverInfPath,
    string DriverVersion,
    string? InstanceId,
    int? BatteryPercent,
    string? BatterySource);

public sealed record PtpRegistrySnapshot
{
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Map of PrecisionTouchPad registry value name to its original DWORD value,
    /// or null if the value did not exist prior to MacPadWin configuration.
    /// </summary>
    public Dictionary<string, int?> Values { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, int> RecommendedMacOsValues { get; } =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ScrollDirection"] = 0,
            ["TapsEnabled"] = 1,
            ["TwoFingerTapEnabled"] = 1,
            ["ZoomEnabled"] = 1,
            ["RightClickZoneEnabled"] = 0,
            ["ThreeFingerSlideEnabled"] = 0,
            ["ThreeFingerTapEnabled"] = 0,
            ["FourFingerSlideEnabled"] = 2,
            ["FourFingerTapEnabled"] = 0
        };
}
