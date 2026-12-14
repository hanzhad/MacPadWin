using MacPadWin.Models;

namespace MacPadWin.Driver;

public interface IAmtPtpController
{
    bool IsElevated { get; }

    TrackpadDeviceStatus GetStatus();

    int? GetBatteryLevel(out string? source);

    AmtPtpSettings LoadSettings();

    Task<bool> ApplySettingsAsync(AmtPtpSettings settings);

    bool TryActuateHaptic(int feedbackClick);

    bool RestartTrackpadDevice(string? instanceId);
}

internal sealed record PnpNodeInfo(
    string InstanceId,
    string? DriverInfPath,
    string? DriverProvider,
    string? DriverVersion,
    IReadOnlyList<string> HardwareIds,
    IReadOnlyList<string> CompatibleIds,
    bool IsPresent,
    bool IsStarted,
    uint ProblemCode);

internal sealed record PnpClassificationResult(
    TrackpadDeviceStatus Status,
    RecoveryState RecoveryState,
    IReadOnlyList<string> RestartTargetInstanceIds);

internal readonly record struct PnpUtilRestartResult(
    bool Success,
    bool NeedsReboot,
    int ExitCode);
