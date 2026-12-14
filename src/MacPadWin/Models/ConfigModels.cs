namespace MacPadWin.Models;

public enum SwipeActionMethod
{
    AppCommand = 0,
    AltArrowKeys = 1
}

public enum ClickStrengthPreset
{
    Light = 0,
    Medium = 1,
    Firm = 2,
    Maximum = 3,
    Disabled = 4
}

public sealed record AppConfig
{
    public bool ThreeFingerDragEnabled { get; init; } = true;
    public int ThreeFingerDragReleaseDelayMs { get; init; } = 500;       // [0..2000]
    public double ThreeFingerDragSensitivity { get; init; } = 1.0;       // [0.2..4.0]
    public double ThreeFingerDragActivationMm { get; init; } = 1.8;      // [0.5..8.0]
    public bool ThreeFingerDragAllowReposition { get; init; } = true;
    public double ThreeFingerDragStaggerCancelMm { get; init; } = 2.5;   // [1.0..10.0]

    public bool TwoFingerSwipeEnabled { get; init; } = true;
    public double TwoFingerSwipeThresholdMm { get; init; } = 18.0;       // [6.0..50.0]
    public int TwoFingerSwipeCooldownMs { get; init; } = 450;            // [100..2000]
    public SwipeActionMethod TwoFingerSwipeMethod { get; init; } = SwipeActionMethod.AppCommand;
    public bool InvertTwoFingerSwipeDirection { get; init; } = false;
    public IReadOnlyList<string> TwoFingerSwipeProcesses { get; init; } =
    [
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe",
        "opera.exe", "vivaldi.exe", "explorer.exe"
    ];

    public bool SmartZoomEnabled { get; init; } = false;                 // Off by default; 2-finger tap triggers OS right-click when TwoFingerTapEnabled=1
    public int SmartZoomMaxDoubleTapMs { get; init; } = 320;             // [150..600]
    public double SmartZoomMaxMovementMm { get; init; } = 3.0;           // [0.5..10.0]

    public bool AutoRecoverBluetooth { get; init; } = true;
    public int BluetoothResumeDelayMs { get; init; } = 3000;             // [500..15000]
    public bool StartWithWindows { get; init; } = true;

    public AppConfig Sanitized() => this with
    {
        ThreeFingerDragReleaseDelayMs = Math.Clamp(ThreeFingerDragReleaseDelayMs, 0, 2000),
        ThreeFingerDragSensitivity = Math.Clamp(ThreeFingerDragSensitivity, 0.2, 4.0),
        ThreeFingerDragActivationMm = Math.Clamp(ThreeFingerDragActivationMm, 0.5, 8.0),
        ThreeFingerDragStaggerCancelMm = Math.Clamp(ThreeFingerDragStaggerCancelMm, 1.0, 10.0),
        TwoFingerSwipeThresholdMm = Math.Clamp(TwoFingerSwipeThresholdMm, 6.0, 50.0),
        TwoFingerSwipeCooldownMs = Math.Clamp(TwoFingerSwipeCooldownMs, 100, 2000),
        TwoFingerSwipeProcesses = TwoFingerSwipeProcesses ?? [],
        SmartZoomMaxDoubleTapMs = Math.Clamp(SmartZoomMaxDoubleTapMs, 150, 600),
        SmartZoomMaxMovementMm = Math.Clamp(SmartZoomMaxMovementMm, 0.5, 10.0),
        BluetoothResumeDelayMs = Math.Clamp(BluetoothResumeDelayMs, 500, 15000)
    };
}

public sealed record AmtPtpSettings
{
    public int ButtonDisabled { get; init; } = 0;
    public int FeedbackClick { get; init; } = 0x08081E;
    public int FeedbackRelease { get; init; } = 0x020218;
    public int StopPressure { get; init; } = -1;
    public int StopSize { get; init; } = -1;
    public int IgnoreButtonFinger { get; init; } = 0;
    public int IgnoreNearFingers { get; init; } = 1;
    public int PalmRejection { get; init; } = 0;
    public int InvertMovement { get; init; } = 0;
    public int AllowNonAdminAccess { get; init; } = 1;

    public static AmtPtpSettings WithPreset(AmtPtpSettings current, ClickStrengthPreset preset, bool silent) => preset switch
    {
        ClickStrengthPreset.Disabled => current with { ButtonDisabled = 1, FeedbackClick = 0x000000, FeedbackRelease = 0x000000 },
        ClickStrengthPreset.Maximum  => current with { ButtonDisabled = 0, FeedbackClick = 0xFFFFFF, FeedbackRelease = 0xFFFFFF },
        ClickStrengthPreset.Light    => current with { ButtonDisabled = 0, FeedbackClick = silent ? 0x000015 : 0x040415, FeedbackRelease = 0x000010 },
        ClickStrengthPreset.Medium   => current with { ButtonDisabled = 0, FeedbackClick = silent ? 0x000017 : 0x060617, FeedbackRelease = 0x000014 },
        _                            => current with { ButtonDisabled = 0, FeedbackClick = silent ? 0x00001E : 0x08081E, FeedbackRelease = silent ? 0x000018 : 0x020218 }
    };

    public (ClickStrengthPreset Preset, bool Silent) ToPresetAndSilent()
    {
        if (ButtonDisabled != 0 || FeedbackClick == 0x000000)
        {
            return (ClickStrengthPreset.Disabled, false);
        }

        if (FeedbackClick == 0xFFFFFF)
        {
            return (ClickStrengthPreset.Maximum, false);
        }

        bool isSilent = (FeedbackClick & 0xFFFF00) == 0;
        int lowByte = FeedbackClick & 0xFF;

        if (lowByte <= 0x15)
        {
            return (ClickStrengthPreset.Light, isSilent);
        }

        if (lowByte <= 0x17)
        {
            return (ClickStrengthPreset.Medium, isSilent);
        }

        return (ClickStrengthPreset.Firm, isSilent);
    }
}
