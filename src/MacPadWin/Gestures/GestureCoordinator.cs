using MacPadWin.Interop;
using MacPadWin.Models;

namespace MacPadWin.Gestures;

public sealed class GestureCoordinator
{
    private readonly IInputInjector _injector;
    private readonly ThreeFingerDragEngine _threeFingerDrag;
    private readonly TwoFingerSwipeEngine _twoFingerSwipe;
    private readonly SmartZoomEngine _smartZoom;
    private readonly List<GestureAction> _actionBuffer = new(8);
    private readonly object _sync = new();

    public GestureCoordinator(AppConfig config, IInputInjector injector)
    {
        ArgumentNullException.ThrowIfNull(config);
        _injector = injector ?? throw new ArgumentNullException(nameof(injector));

        AppConfig sanitized = config.Sanitized();
        Config = sanitized;
        _threeFingerDrag = new ThreeFingerDragEngine(sanitized);
        _twoFingerSwipe = new TwoFingerSwipeEngine(sanitized);
        _smartZoom = new SmartZoomEngine(sanitized);
    }

    public AppConfig Config { get; private set; }

    public bool IsButtonHeld
    {
        get
        {
            lock (_sync)
            {
                return _threeFingerDrag.IsButtonHeld;
            }
        }
    }

    public bool IsThreeFingerDragActiveOrHeld
    {
        get
        {
            lock (_sync)
            {
                return _threeFingerDrag.IsActiveOrHeld;
            }
        }
    }

    internal ThreeFingerDragEngine ThreeFingerDrag => _threeFingerDrag;

    internal TwoFingerSwipeEngine TwoFingerSwipe => _twoFingerSwipe;

    internal SmartZoomEngine SmartZoom => _smartZoom;

    public void ProcessFrame(TouchFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        GestureContext context = _injector.GetGestureContext();

        lock (_sync)
        {
            _actionBuffer.Clear();

            if (Config.ThreeFingerDragEnabled)
            {
                _threeFingerDrag.ProcessFrame(frame, context, _actionBuffer);
            }

            if (_threeFingerDrag.IsActiveOrHeld)
            {
                _twoFingerSwipe.Reset(_actionBuffer);
                _smartZoom.Reset(_actionBuffer);
                ExecuteBufferedActions();
                return;
            }

            int swipeStartIndex = _actionBuffer.Count;
            if (Config.TwoFingerSwipeEnabled)
            {
                _twoFingerSwipe.ProcessFrame(frame, context, _actionBuffer);
            }

            bool swipeTriggered = ContainsActionInRange(
                _actionBuffer,
                swipeStartIndex,
                GestureActionKind.BrowserBack,
                GestureActionKind.BrowserForward);
            if (swipeTriggered || _twoFingerSwipe.State == TwoFingerSwipeState.Triggered)
            {
                _smartZoom.Reset(_actionBuffer);
            }
            else
            {
                int zoomStartIndex = _actionBuffer.Count;
                if (Config.SmartZoomEnabled)
                {
                    _smartZoom.ProcessFrame(frame, context, _actionBuffer);
                }

                bool zoomTriggered = ContainsActionInRange(
                    _actionBuffer,
                    zoomStartIndex,
                    GestureActionKind.SmartZoomIn,
                    GestureActionKind.SmartZoomReset);
                if (zoomTriggered)
                {
                    _twoFingerSwipe.Reset(_actionBuffer);
                }
            }

            ExecuteBufferedActions();
        }
    }

    public void Tick(long nowMs)
    {
        lock (_sync)
        {
            _actionBuffer.Clear();
            _threeFingerDrag.Tick(nowMs, _actionBuffer);
            _twoFingerSwipe.Tick(nowMs, _actionBuffer);
            _smartZoom.Tick(nowMs, _actionBuffer);
            ExecuteBufferedActions();
        }
    }

    public void UpdateConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        AppConfig sanitized = config.Sanitized();

        lock (_sync)
        {
            Config = sanitized;
            _threeFingerDrag.Config = sanitized;
            _twoFingerSwipe.Config = sanitized;
            _smartZoom.Config = sanitized;

            _actionBuffer.Clear();
            if (!sanitized.ThreeFingerDragEnabled)
            {
                _threeFingerDrag.Reset(_actionBuffer);
            }

            if (!sanitized.TwoFingerSwipeEnabled)
            {
                _twoFingerSwipe.Reset(_actionBuffer);
            }

            if (!sanitized.SmartZoomEnabled)
            {
                _smartZoom.Reset(_actionBuffer);
            }

            ExecuteBufferedActions();
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _actionBuffer.Clear();
            _threeFingerDrag.Reset(_actionBuffer);
            _twoFingerSwipe.Reset(_actionBuffer);
            _smartZoom.Reset(_actionBuffer);
            ExecuteBufferedActions();
        }
    }

    private void ExecuteBufferedActions()
    {
        for (int i = 0; i < _actionBuffer.Count; i++)
        {
            _injector.Execute(_actionBuffer[i]);
        }
    }

    private static bool ContainsActionInRange(
        List<GestureAction> actions,
        int startIndex,
        GestureActionKind kindA,
        GestureActionKind kindB)
    {
        for (int i = startIndex; i < actions.Count; i++)
        {
            GestureActionKind kind = actions[i].Kind;
            if (kind == kindA || kind == kindB)
            {
                return true;
            }
        }

        return false;
    }
}
