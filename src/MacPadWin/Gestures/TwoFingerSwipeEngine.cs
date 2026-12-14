using MacPadWin.Models;

namespace MacPadWin.Gestures;

public enum TwoFingerSwipeState
{
    Idle,
    Tracking,
    LockedOut,
    Triggered
}

public sealed class TwoFingerSwipeEngine : IGestureEngine
{
    private const int MaxGestureDurationMs = 450;
    private const double PinchGuardDeltaMm = 6.0;
    private const double VerticalGuardDeltaMm = 6.0;
    private const double DiagonalGuardMinDistanceMm = 4.0;
    private const double DiagonalGuardHorizontalRatio = 2.5;

    private readonly List<TouchContact> _activeScratch = new(8);

    private double _startXMm;
    private double _startYMm;
    private double _startSpanMm;
    private long _startTimeMs;
    private bool _hasTriggered;
    private long _lastTriggerMs;

    public TwoFingerSwipeEngine(AppConfig config)
    {
        Config = (config ?? throw new ArgumentNullException(nameof(config))).Sanitized();
    }

    public AppConfig Config { get; set; }

    public TwoFingerSwipeState State { get; private set; } = TwoFingerSwipeState.Idle;

    public void ProcessFrame(TouchFrame frame, GestureContext context, IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(actions);

        CollectValidTouches(frame.Contacts, _activeScratch);
        int count = _activeScratch.Count;

        switch (State)
        {
            case TwoFingerSwipeState.Idle:
                if (count == 2 && !frame.ButtonDown)
                {
                    TouchContact a = _activeScratch[0];
                    TouchContact b = _activeScratch[1];
                    _startXMm = (a.XMm + b.XMm) * 0.5;
                    _startYMm = (a.YMm + b.YMm) * 0.5;
                    _startSpanMm = Hypot(a.XMm - b.XMm, a.YMm - b.YMm);
                    _startTimeMs = frame.TimestampMs;
                    State = TwoFingerSwipeState.Tracking;
                }
                break;

            case TwoFingerSwipeState.Tracking:
                if (count == 0)
                {
                    State = TwoFingerSwipeState.Idle;
                    return;
                }

                if (count != 2 || frame.ButtonDown)
                {
                    State = TwoFingerSwipeState.LockedOut;
                    return;
                }

                TouchContact c0 = _activeScratch[0];
                TouchContact c1 = _activeScratch[1];
                double cxMm = (c0.XMm + c1.XMm) * 0.5;
                double cyMm = (c0.YMm + c1.YMm) * 0.5;
                double spanMm = Hypot(c0.XMm - c1.XMm, c0.YMm - c1.YMm);

                double dxMm = cxMm - _startXMm;
                double dyMm = cyMm - _startYMm;
                double absDx = Math.Abs(dxMm);
                double absDy = Math.Abs(dyMm);
                double spanDeltaMm = Math.Abs(spanMm - _startSpanMm);
                double dist = Hypot(dxMm, dyMm);

                if (spanDeltaMm > PinchGuardDeltaMm ||
                    absDy > VerticalGuardDeltaMm ||
                    (dist >= DiagonalGuardMinDistanceMm && absDx < DiagonalGuardHorizontalRatio * absDy))
                {
                    State = TwoFingerSwipeState.LockedOut;
                    return;
                }

                long elapsedMs = frame.TimestampMs - _startTimeMs;
                if (elapsedMs > MaxGestureDurationMs)
                {
                    State = TwoFingerSwipeState.LockedOut;
                    return;
                }

                if (absDx >= Config.TwoFingerSwipeThresholdMm)
                {
                    bool cooldownSatisfied = !_hasTriggered ||
                                             (frame.TimestampMs - _lastTriggerMs >= Config.TwoFingerSwipeCooldownMs);
                    if (!cooldownSatisfied || !IsProcessAllowed(context.ForegroundProcessName))
                    {
                        State = TwoFingerSwipeState.LockedOut;
                        return;
                    }

                    bool goBack = dxMm > 0;
                    if (Config.InvertTwoFingerSwipeDirection)
                    {
                        goBack = !goBack;
                    }

                    GestureActionKind kind = goBack
                        ? GestureActionKind.BrowserBack
                        : GestureActionKind.BrowserForward;

                    actions.Add(new GestureAction(kind, SwipeMethod: Config.TwoFingerSwipeMethod));
                    _hasTriggered = true;
                    _lastTriggerMs = frame.TimestampMs;
                    State = TwoFingerSwipeState.Triggered;
                }
                break;

            case TwoFingerSwipeState.LockedOut:
            case TwoFingerSwipeState.Triggered:
                if (count == 0)
                {
                    State = TwoFingerSwipeState.Idle;
                }
                break;
        }
    }

    public void Tick(long nowMs, IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
    }

    public void Reset(IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        State = TwoFingerSwipeState.Idle;
    }

    private bool IsProcessAllowed(string processName)
    {
        IReadOnlyList<string> allowlist = Config.TwoFingerSwipeProcesses;
        if (allowlist is null || allowlist.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        for (int i = 0; i < allowlist.Count; i++)
        {
            string? entry = allowlist[i];
            if (!string.IsNullOrWhiteSpace(entry) &&
                string.Equals(entry.Trim(), processName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectValidTouches(IReadOnlyList<TouchContact> contacts, List<TouchContact> destination)
    {
        destination.Clear();
        for (int i = 0; i < contacts.Count; i++)
        {
            TouchContact c = contacts[i];
            if (c.IsValidTouch)
            {
                destination.Add(c);
            }
        }
    }

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
}
