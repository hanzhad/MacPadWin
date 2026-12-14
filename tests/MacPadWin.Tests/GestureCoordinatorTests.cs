using MacPadWin.Gestures;
using MacPadWin.Interop;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class GestureCoordinatorTests
{
    private sealed class RecordingInputInjector : IInputInjector
    {
        public GestureContext Context { get; set; } = new("chrome.exe", 1.0);
        public List<GestureAction> Actions { get; } = [];

        public void Execute(GestureAction action) => Actions.Add(action);

        public GestureContext GetGestureContext() => Context;
    }

    private static TouchContact Finger(int id, double xMm, double yMm) =>
        new(id, true, true, xMm / 160.0, yMm / 114.9, xMm, yMm, -1, -1);

    private static TouchFrame Frame(long tsMs, params TouchContact[] contacts) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, false, contacts);

    [Fact]
    public void StaggeredThreeToTwoToZeroLift_WhileDraggingOrReleaseDelay_NeverTriggersTwoFingerSwipeOrSmartZoom()
    {
        var config = new AppConfig
        {
            ThreeFingerDragEnabled = true,
            TwoFingerSwipeEnabled = true,
            SmartZoomEnabled = true,
            ThreeFingerDragReleaseDelayMs = 500
        };
        var injector = new RecordingInputInjector();
        var coordinator = new GestureCoordinator(config, injector);

        // Start 3-finger drag
        coordinator.ProcessFrame(Frame(0, Finger(0, 40, 50), Finger(1, 55, 50), Finger(2, 70, 50)));
        coordinator.ProcessFrame(Frame(20, Finger(0, 43, 50), Finger(1, 58, 50), Finger(2, 73, 50)));
        Assert.True(coordinator.IsButtonHeld);
        Assert.True(coordinator.IsThreeFingerDragActiveOrHeld);

        // Staggered lift: 1 finger lifts leaving 2 fingers, which slide >= 20 mm horizontally before lifting
        coordinator.ProcessFrame(Frame(40, Finger(0, 43, 50), Finger(1, 58, 50)));
        coordinator.ProcessFrame(Frame(60, Finger(0, 68, 50), Finger(1, 83, 50)));
        coordinator.ProcessFrame(Frame(80)); // all lifted -> ReleaseDelay

        Assert.DoesNotContain(injector.Actions, a =>
            a.Kind is GestureActionKind.BrowserBack or GestureActionKind.BrowserForward or GestureActionKind.SmartZoomIn or GestureActionKind.SmartZoomReset);

        // Tick past ReleaseDelay -> emits MouseLeftUp cleanly
        coordinator.Tick(600);
        Assert.False(coordinator.IsButtonHeld);
        Assert.Contains(injector.Actions, a => a.Kind == GestureActionKind.MouseLeftUp);
    }

    [Fact]
    public void TwoFingerSwipeTrigger_ResetsSmartZoomEngine()
    {
        var config = new AppConfig
        {
            ThreeFingerDragEnabled = false,
            TwoFingerSwipeEnabled = true,
            SmartZoomEnabled = true
        };
        var injector = new RecordingInputInjector();
        var coordinator = new GestureCoordinator(config, injector);

        // Swipe right >= 18 mm -> triggers BrowserBack, which must reset SmartZoom to Idle
        coordinator.ProcessFrame(Frame(0, Finger(0, 40, 50), Finger(1, 55, 50)));
        Assert.Equal(SmartZoomState.FirstDown, coordinator.SmartZoom.State);

        coordinator.ProcessFrame(Frame(60, Finger(0, 62, 50), Finger(1, 77, 50)));
        Assert.Contains(injector.Actions, a => a.Kind == GestureActionKind.BrowserBack);
        Assert.Equal(SmartZoomState.Idle, coordinator.SmartZoom.State);
    }

    [Fact]
    public void SmartZoomTrigger_ResetsTwoFingerSwipeEngine()
    {
        var config = new AppConfig
        {
            ThreeFingerDragEnabled = false,
            TwoFingerSwipeEnabled = true,
            SmartZoomEnabled = true
        };
        var injector = new RecordingInputInjector();
        var coordinator = new GestureCoordinator(config, injector);

        // Rapid 2-finger double-tap
        coordinator.ProcessFrame(Frame(0, Finger(0, 40, 50), Finger(1, 55, 50)));
        coordinator.ProcessFrame(Frame(40));
        coordinator.ProcessFrame(Frame(110, Finger(0, 40, 50), Finger(1, 55, 50)));
        Assert.Equal(TwoFingerSwipeState.Tracking, coordinator.TwoFingerSwipe.State);

        coordinator.ProcessFrame(Frame(150));
        Assert.Contains(injector.Actions, a => a.Kind == GestureActionKind.SmartZoomIn);
        Assert.Equal(TwoFingerSwipeState.Idle, coordinator.TwoFingerSwipe.State);
    }

    [Fact]
    public void CoordinatorReset_AndDisablingThreeFingerDrag_EmitMouseLeftUpWhenButtonHeld()
    {
        var injector = new RecordingInputInjector();
        var coordinator = new GestureCoordinator(new AppConfig(), injector);

        // Hold LMB via 3-finger drag
        coordinator.ProcessFrame(Frame(0, Finger(0, 40, 50), Finger(1, 55, 50), Finger(2, 70, 50)));
        coordinator.ProcessFrame(Frame(15, Finger(0, 43, 50), Finger(1, 58, 50), Finger(2, 73, 50)));
        Assert.True(coordinator.IsButtonHeld);

        injector.Actions.Clear();
        coordinator.Reset();
        Assert.False(coordinator.IsButtonHeld);
        Assert.Single(injector.Actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, injector.Actions[0].Kind);

        // Hold LMB again, then disable ThreeFingerDrag via UpdateConfig -> must release LMB
        coordinator.ProcessFrame(Frame(100, Finger(0, 40, 50), Finger(1, 55, 50), Finger(2, 70, 50)));
        coordinator.ProcessFrame(Frame(115, Finger(0, 43, 50), Finger(1, 58, 50), Finger(2, 73, 50)));
        Assert.True(coordinator.IsButtonHeld);

        injector.Actions.Clear();
        coordinator.UpdateConfig(new AppConfig { ThreeFingerDragEnabled = false });
        Assert.False(coordinator.IsButtonHeld);
        Assert.Single(injector.Actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, injector.Actions[0].Kind);
    }
}
