namespace MacPadWin.Models;

public readonly record struct TouchContact(
    int Id,
    bool Tip,
    bool Confidence,
    double X,            // Normalized [0.0..1.0]
    double Y,            // Normalized [0.0..1.0]
    double XMm,          // Physical X in mm
    double YMm,          // Physical Y in mm
    int Pressure,        // -1 when unreported
    int FingerType)      // -1 when unreported; 6 = palm on MT2
{
    public bool IsPalm => !Confidence || FingerType == 6;
    public bool IsValidTouch => Tip && !IsPalm;
}

public sealed record TouchFrame(
    long TimestampMs,
    uint ScanTime,
    double SurfaceWidthMm,
    double SurfaceHeightMm,
    bool ButtonDown,
    IReadOnlyList<TouchContact> Contacts);

public sealed record GestureContext(
    string ForegroundProcessName, // Lowercase filename e.g. "chrome.exe", empty if unavailable
    double DpiScale);             // >= 1.0, used for cursor delta scaling

public enum GestureActionKind
{
    MouseLeftDown,
    MouseLeftMove,
    MouseLeftUp,
    BrowserBack,
    BrowserForward,
    SmartZoomIn,
    SmartZoomReset
}

public readonly record struct GestureAction(
    GestureActionKind Kind,
    int Dx = 0,
    int Dy = 0,
    SwipeActionMethod SwipeMethod = SwipeActionMethod.AppCommand);
