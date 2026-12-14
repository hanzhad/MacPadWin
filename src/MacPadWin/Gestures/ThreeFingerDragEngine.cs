using MacPadWin.Models;

namespace MacPadWin.Gestures;

public enum ThreeFingerDragState
{
    Idle,
    ThreeFingerPending,
    Dragging,
    ReleaseDelay
}

public sealed class ThreeFingerDragEngine : IGestureEngine
{
    private const double BasePixelsPerMm = 12.0;
    private const double GlitchThresholdMm = 35.0;

    private readonly Dictionary<int, TouchContact> _lastContacts = new(4);
    private readonly List<TouchContact> _activeScratch = new(8);

    private (double X, double Y) _pendingCentroidMm;
    private (double X, double Y) _lastCentroidMm;
    private bool _lastHadDistinctIds;
    private (double X, double Y) _reTouchAnchorMm;
    private int _reTouchAnchorCount;
    private bool _hasReTouchAnchor;
    private bool _liftedAllInReleaseDelay;
    private long _releaseDeadlineMs;
    private double _remX;
    private double _remY;

    public ThreeFingerDragEngine(AppConfig config)
    {
        Config = (config ?? throw new ArgumentNullException(nameof(config))).Sanitized();
    }

    public AppConfig Config { get; set; }

    public ThreeFingerDragState State { get; private set; } = ThreeFingerDragState.Idle;

    public bool IsButtonHeld { get; private set; }

    public bool IsActiveOrHeld => IsButtonHeld || State != ThreeFingerDragState.Idle;

    public void ProcessFrame(TouchFrame frame, GestureContext context, IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(actions);

        CollectValidTouches(frame.Contacts, _activeScratch);
        int count = _activeScratch.Count;

        switch (State)
        {
            case ThreeFingerDragState.Idle:
                if (count == 3 && !frame.ButtonDown)
                {
                    _pendingCentroidMm = ComputeCentroid(_activeScratch);
                    UpdateLastContacts(_activeScratch);
                    State = ThreeFingerDragState.ThreeFingerPending;
                }
                break;

            case ThreeFingerDragState.ThreeFingerPending:
                if (count != 3 || frame.ButtonDown)
                {
                    State = ThreeFingerDragState.Idle;
                    _lastContacts.Clear();
                    return;
                }

                (double cx, double cy) = ComputeCentroid(_activeScratch);
                double activationDist = Hypot(cx - _pendingCentroidMm.X, cy - _pendingCentroidMm.Y);
                if (activationDist >= Config.ThreeFingerDragActivationMm)
                {
                    State = ThreeFingerDragState.Dragging;
                    _remX = 0.0;
                    _remY = 0.0;
                    EmitMouseLeftDown(actions);

                    (double dxMm, double dyMm, bool isGlitch) = ComputeMatchedDeltaAndUpdate(_activeScratch);
                    if (!isGlitch)
                    {
                        EmitScaledMoveIfNonZero(dxMm, dyMm, context.DpiScale, actions);
                    }
                }
                break;

            case ThreeFingerDragState.Dragging:
                if (frame.ButtonDown || count >= 4)
                {
                    TransitionToIdleWithMouseUp(actions);
                    return;
                }

                if (count <= 2)
                {
                    if (Config.ThreeFingerDragReleaseDelayMs <= 0 || !Config.ThreeFingerDragAllowReposition)
                    {
                        TransitionToIdleWithMouseUp(actions);
                    }
                    else
                    {
                        _releaseDeadlineMs = frame.TimestampMs + Config.ThreeFingerDragReleaseDelayMs;
                        _liftedAllInReleaseDelay = count == 0;
                        _hasReTouchAnchor = false;
                        _reTouchAnchorCount = 0;
                        State = ThreeFingerDragState.ReleaseDelay;
                    }
                    return;
                }

                if (count == 3)
                {
                    (double dxMm, double dyMm, bool isGlitch) = ComputeMatchedDeltaAndUpdate(_activeScratch);
                    if (!isGlitch)
                    {
                        EmitScaledMoveIfNonZero(dxMm, dyMm, context.DpiScale, actions);
                    }
                }
                break;

            case ThreeFingerDragState.ReleaseDelay:
                if (frame.TimestampMs >= _releaseDeadlineMs || frame.ButtonDown || count >= 4)
                {
                    TransitionToIdleWithMouseUp(actions);
                    return;
                }

                if (count == 0)
                {
                    _liftedAllInReleaseDelay = true;
                    _hasReTouchAnchor = false;
                    _reTouchAnchorCount = 0;
                    return;
                }

                if (count is 1 or 2)
                {
                    if (_liftedAllInReleaseDelay)
                    {
                        (double rx, double ry) = ComputeCentroid(_activeScratch);
                        if (!_hasReTouchAnchor || _reTouchAnchorCount != count)
                        {
                            _reTouchAnchorMm = (rx, ry);
                            _reTouchAnchorCount = count;
                            _hasReTouchAnchor = true;
                        }
                        else
                        {
                            double reTouchMoveMm = Hypot(rx - _reTouchAnchorMm.X, ry - _reTouchAnchorMm.Y);
                            if (reTouchMoveMm > Config.ThreeFingerDragStaggerCancelMm)
                            {
                                TransitionToIdleWithMouseUp(actions);
                            }
                        }
                    }
                    return;
                }

                if (count == 3)
                {
                    _liftedAllInReleaseDelay = false;
                    _hasReTouchAnchor = false;
                    _reTouchAnchorCount = 0;
                    UpdateLastContacts(_activeScratch);
                    State = ThreeFingerDragState.Dragging;
                }
                break;
        }
    }

    public void Tick(long nowMs, IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        if (State == ThreeFingerDragState.ReleaseDelay && nowMs >= _releaseDeadlineMs)
        {
            TransitionToIdleWithMouseUp(actions);
        }
    }

    public void Reset(IList<GestureAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        TransitionToIdleWithMouseUp(actions);
    }

    private void TransitionToIdleWithMouseUp(IList<GestureAction> actions)
    {
        State = ThreeFingerDragState.Idle;
        _liftedAllInReleaseDelay = false;
        _hasReTouchAnchor = false;
        _reTouchAnchorCount = 0;
        _remX = 0.0;
        _remY = 0.0;
        _lastContacts.Clear();
        _lastHadDistinctIds = false;
        EmitMouseLeftUp(actions);
    }

    private void EmitMouseLeftDown(IList<GestureAction> actions)
    {
        if (!IsButtonHeld)
        {
            IsButtonHeld = true;
            actions.Add(new GestureAction(GestureActionKind.MouseLeftDown));
        }
    }

    private void EmitMouseLeftUp(IList<GestureAction> actions)
    {
        if (IsButtonHeld)
        {
            IsButtonHeld = false;
            actions.Add(new GestureAction(GestureActionKind.MouseLeftUp));
        }
    }

    private (double DxMm, double DyMm, bool IsGlitch) ComputeMatchedDeltaAndUpdate(IReadOnlyList<TouchContact> active)
    {
        bool currDistinct = AreAllIdsDistinct(active);
        (double currCx, double currCy) = ComputeCentroid(active);

        double dxMm;
        double dyMm;

        if (_lastHadDistinctIds && currDistinct)
        {
            double sumDx = 0.0;
            double sumDy = 0.0;
            int matchedCount = 0;

            for (int i = 0; i < active.Count; i++)
            {
                TouchContact current = active[i];
                if (_lastContacts.TryGetValue(current.Id, out TouchContact previous))
                {
                    sumDx += current.XMm - previous.XMm;
                    sumDy += current.YMm - previous.YMm;
                    matchedCount++;
                }
            }

            if (matchedCount < 2)
            {
                UpdateLastContacts(active);
                return (0.0, 0.0, true);
            }

            dxMm = sumDx / matchedCount;
            dyMm = sumDy / matchedCount;
        }
        else
        {
            dxMm = currCx - _lastCentroidMm.X;
            dyMm = currCy - _lastCentroidMm.Y;
        }

        UpdateLastContacts(active);

        if (Hypot(dxMm, dyMm) > GlitchThresholdMm)
        {
            return (0.0, 0.0, true);
        }

        return (dxMm, dyMm, false);
    }

    private void EmitScaledMoveIfNonZero(double dxMm, double dyMm, double dpiScale, IList<GestureAction> actions)
    {
        double effectiveDpi = Math.Max(1.0, dpiScale);
        double scale = BasePixelsPerMm * Config.ThreeFingerDragSensitivity * effectiveDpi;

        double rawDx = dxMm * scale + _remX;
        double rawDy = dyMm * scale + _remY;

        int ix = (int)Math.Truncate(rawDx);
        int iy = (int)Math.Truncate(rawDy);

        _remX = rawDx - ix;
        _remY = rawDy - iy;

        if (ix != 0 || iy != 0)
        {
            actions.Add(new GestureAction(GestureActionKind.MouseLeftMove, Dx: ix, Dy: iy));
        }
    }

    private void UpdateLastContacts(IReadOnlyList<TouchContact> active)
    {
        _lastContacts.Clear();
        _lastCentroidMm = ComputeCentroid(active);
        _lastHadDistinctIds = AreAllIdsDistinct(active);
        for (int i = 0; i < active.Count; i++)
        {
            TouchContact c = active[i];
            _lastContacts[c.Id] = c;
        }
    }

    private static bool AreAllIdsDistinct(IReadOnlyList<TouchContact> contacts)
    {
        for (int i = 0; i < contacts.Count; i++)
        {
            int id = contacts[i].Id;
            for (int j = i + 1; j < contacts.Count; j++)
            {
                if (contacts[j].Id == id)
                {
                    return false;
                }
            }
        }

        return true;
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
