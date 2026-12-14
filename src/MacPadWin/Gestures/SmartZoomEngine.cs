using MacPadWin.Models;

namespace MacPadWin.Gestures;

public enum SmartZoomState
{
    Idle,
    FirstDown,
    FirstUp,
    SecondDown
}

public sealed class SmartZoomEngine : IGestureEngine
{
    private const int PostZoomCooldownMs = 400;
    private const int MaxTapDurationMs = 240;
    private const int MaxLiftStaggerMs = 60;

    private readonly List<TouchContact> _activeScratch = new(8);

    private bool _hasZoomedOnce;
    private long _lastZoomMs;
    private bool _isZoomed;

    private long _tapStartMs;
    private (double X, double Y) _tapStartCentroidMm;
    private double _maxDriftMm;
    private long _firstUpMs;
    private bool _inStagger;
    private long _staggerStartMs;

    public SmartZoomEngine(AppConfig config)
    {
        Config = (config ?? throw new ArgumentNullException(nameof(config))).Sanitized();
    }

    public AppConfig Config { get; set; }

    public SmartZoomState State { get; private set; } = SmartZoomState.Idle;

    public bool IsZoomed => _isZoomed;

    public void ProcessFrame(TouchFrame frame, GestureContext context, IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(actions);

        CollectValidTouches(frame.Contacts, _activeScratch);
        int count = _activeScratch.Count;
        long nowMs = frame.TimestampMs;

        switch (State)
        {
            case SmartZoomState.Idle:
                if (count == 2 && !frame.ButtonDown)
                {
                    bool cooldownElapsed = !_hasZoomedOnce || (nowMs - _lastZoomMs >= PostZoomCooldownMs);
                    if (cooldownElapsed)
                    {
                        _tapStartMs = nowMs;
                        _tapStartCentroidMm = ComputeCentroid(_activeScratch);
                        _maxDriftMm = 0.0;
                        _inStagger = false;
                        State = SmartZoomState.FirstDown;
                    }
                }
                break;

            case SmartZoomState.FirstDown:
                if (count > 2 || frame.ButtonDown || nowMs - _tapStartMs > MaxTapDurationMs)
                {
                    TransitionToIdle();
                    return;
                }

                if (count == 2)
                {
                    _inStagger = false;
                    (double cx, double cy) = ComputeCentroid(_activeScratch);
                    _maxDriftMm = Math.Max(_maxDriftMm, Hypot(cx - _tapStartCentroidMm.X, cy - _tapStartCentroidMm.Y));
                    if (_maxDriftMm > Config.SmartZoomMaxMovementMm)
                    {
                        TransitionToIdle();
                    }
                    return;
                }

                if (_inStagger && nowMs - _staggerStartMs > MaxLiftStaggerMs)
                {
                    TransitionToIdle();
                    return;
                }

                if (count == 0)
                {
                    _firstUpMs = nowMs;
                    _inStagger = false;
                    State = SmartZoomState.FirstUp;
                    return;
                }

                // count == 1: allow brief 1-finger lift stagger within 60 ms
                if (!_inStagger)
                {
                    _inStagger = true;
                    _staggerStartMs = nowMs;
                }
                else if (nowMs - _staggerStartMs > MaxLiftStaggerMs)
                {
                    TransitionToIdle();
                }
                break;

            case SmartZoomState.FirstUp:
                if (nowMs - _firstUpMs > Config.SmartZoomMaxDoubleTapMs || count > 2 || frame.ButtonDown)
                {
                    TransitionToIdle();
                    return;
                }

                if (count == 2)
                {
                    _tapStartMs = nowMs;
                    _tapStartCentroidMm = ComputeCentroid(_activeScratch);
                    _maxDriftMm = 0.0;
                    _inStagger = false;
                    State = SmartZoomState.SecondDown;
                }
                break;

            case SmartZoomState.SecondDown:
                if (count > 2 || frame.ButtonDown || nowMs - _tapStartMs > MaxTapDurationMs)
                {
                    TransitionToIdle();
                    return;
                }

                if (count == 2)
                {
                    _inStagger = false;
                    (double cx, double cy) = ComputeCentroid(_activeScratch);
                    _maxDriftMm = Math.Max(_maxDriftMm, Hypot(cx - _tapStartCentroidMm.X, cy - _tapStartCentroidMm.Y));
                    if (_maxDriftMm > Config.SmartZoomMaxMovementMm)
                    {
                        TransitionToIdle();
                    }
                    return;
                }

                if (_inStagger && nowMs - _staggerStartMs > MaxLiftStaggerMs)
                {
                    TransitionToIdle();
                    return;
                }

                if (count == 0)
                {
                    _isZoomed = !_isZoomed;
                    _hasZoomedOnce = true;
                    _lastZoomMs = nowMs;
                    TransitionToIdle();
                    actions.Add(new GestureAction(
                        _isZoomed ? GestureActionKind.SmartZoomIn : GestureActionKind.SmartZoomReset));
                    return;
                }

                // count == 1: allow brief 1-finger lift stagger within 60 ms
                if (!_inStagger)
                {
                    _inStagger = true;
                    _staggerStartMs = nowMs;
                }
                else if (nowMs - _staggerStartMs > MaxLiftStaggerMs)
                {
                    TransitionToIdle();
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
        TransitionToIdle();
    }

    private void TransitionToIdle()
    {
        State = SmartZoomState.Idle;
        _inStagger = false;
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

    private static (double X, double Y) ComputeCentroid(IReadOnlyList<TouchContact> contacts)
    {
        double sumX = 0.0;
        double sumY = 0.0;
        for (int i = 0; i < contacts.Count; i++)
        {
            sumX += contacts[i].XMm;
            sumY += contacts[i].YMm;
        }

        return (sumX / contacts.Count, sumY / contacts.Count);
    }

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
}
