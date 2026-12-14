using MacPadWin.Gestures;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class TwoFingerSwipeEngineTests
{
    private static readonly GestureContext ChromeContext = new("chrome.exe", 1.0);

    private static TouchContact Finger(int id, double xMm, double yMm) =>
        new(id, true, true, xMm / 160.0, yMm / 114.9, xMm, yMm, -1, -1);

    private static TouchFrame TwoFingerFrame(long tsMs, double x0, double y0, double x1, double y1, bool buttonDown = false) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, buttonDown, [Finger(0, x0, y0), Finger(1, x1, y1)]);

    private static TouchFrame EmptyFrame(long tsMs) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, false, Array.Empty<TouchContact>());

    [Theory]
    [InlineData(20.0, false, SwipeActionMethod.AppCommand, GestureActionKind.BrowserBack)]
    [InlineData(-20.0, false, SwipeActionMethod.AppCommand, GestureActionKind.BrowserForward)]
    [InlineData(20.0, true, SwipeActionMethod.AltArrowKeys, GestureActionKind.BrowserForward)]
    [InlineData(-20.0, true, SwipeActionMethod.AltArrowKeys, GestureActionKind.BrowserBack)]
    public void HorizontalSwipeAboveThreshold_InAllowlistedProcess_EmitsExpectedNavigation(
        double dxMm,
        bool invertDirection,
        SwipeActionMethod method,
        GestureActionKind expectedKind)
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig
        {
            InvertTwoFingerSwipeDirection = invertDirection,
            TwoFingerSwipeMethod = method
        });
        var actions = new List<GestureAction>();

        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.Tracking, engine.State);

        engine.ProcessFrame(TwoFingerFrame(80, 60 + dxMm, 50, 75 + dxMm, 50), ChromeContext, actions);

        Assert.Equal(TwoFingerSwipeState.Triggered, engine.State);
        Assert.Single(actions);
        Assert.Equal(new GestureAction(expectedKind, SwipeMethod: method), actions[0]);

        // Continuing to slide while fingers remain down does not re-trigger
        actions.Clear();
        engine.ProcessFrame(TwoFingerFrame(120, 60 + dxMm * 1.5, 50, 75 + dxMm * 1.5, 50), ChromeContext, actions);
        Assert.Empty(actions);

        // Lifting all fingers resets back to Idle
        engine.ProcessFrame(EmptyFrame(150), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.Idle, engine.State);
    }

    [Fact]
    public void VerticalScroll_LocksOutSwipeUntilLift()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig());
        var actions = new List<GestureAction>();

        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), ChromeContext, actions);

        // Vertical scroll > 6 mm locks out
        engine.ProcessFrame(TwoFingerFrame(30, 60, 57, 75, 57), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);

        // Even a subsequent large horizontal movement does not trigger before lifting
        engine.ProcessFrame(TwoFingerFrame(80, 90, 57, 105, 57), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);

        engine.ProcessFrame(EmptyFrame(100), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.Idle, engine.State);
    }

    [Fact]
    public void DiagonalScroll_LocksOutSwipeUntilLift()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig());
        var actions = new List<GestureAction>();

        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), ChromeContext, actions);

        // dx = 5 mm, dy = 3 mm -> dist >= 4 mm and |dx| (5) < 2.5 * |dy| (7.5)
        engine.ProcessFrame(TwoFingerFrame(30, 65, 53, 80, 53), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);
    }

    [Fact]
    public void Pinch_LocksOutSwipeUntilLift()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig());
        var actions = new List<GestureAction>();

        // Initial span = 15 mm
        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), ChromeContext, actions);

        // Span grows to 22 mm -> spanDelta = 7 mm (> 6 mm)
        engine.ProcessFrame(TwoFingerFrame(40, 56.5, 50, 78.5, 50), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);
    }

    [Fact]
    public void Cooldown_SuppressesRapidDoubleTrigger_AndAllowsAfterExpiry()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig { TwoFingerSwipeCooldownMs = 450 });
        var actions = new List<GestureAction>();

        // First swipe at t=100
        engine.ProcessFrame(TwoFingerFrame(50, 60, 50, 75, 50), ChromeContext, actions);
        engine.ProcessFrame(TwoFingerFrame(100, 80, 50, 95, 50), ChromeContext, actions);
        engine.ProcessFrame(EmptyFrame(120), ChromeContext, actions);
        Assert.Single(actions);

        // Second swipe completes at t=400 (300ms < 450ms cooldown) -> locked out
        actions.Clear();
        engine.ProcessFrame(TwoFingerFrame(300, 60, 50, 75, 50), ChromeContext, actions);
        engine.ProcessFrame(TwoFingerFrame(400, 80, 50, 95, 50), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);
        engine.ProcessFrame(EmptyFrame(420), ChromeContext, actions);

        // Third swipe completes at t=600 (500ms >= 450ms cooldown) -> triggers
        engine.ProcessFrame(TwoFingerFrame(550, 60, 50, 75, 50), ChromeContext, actions);
        engine.ProcessFrame(TwoFingerFrame(600, 80, 50, 95, 50), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.Triggered, engine.State);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.BrowserBack, actions[0].Kind);
    }

    [Fact]
    public void ProcessAllowlist_BlocksUnlistedAndEmptyProcess_AllowsEmptyAllowlist()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig());
        var actions = new List<GestureAction>();

        // notepad.exe not in default allowlist
        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), new GestureContext("notepad.exe", 1.0), actions);
        engine.ProcessFrame(TwoFingerFrame(60, 80, 50, 95, 50), new GestureContext("notepad.exe", 1.0), actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);

        engine.ProcessFrame(EmptyFrame(80), ChromeContext, actions);

        // Case-insensitive match works
        engine.ProcessFrame(TwoFingerFrame(100, 60, 50, 75, 50), new GestureContext("CHROME.EXE", 1.0), actions);
        engine.ProcessFrame(TwoFingerFrame(160, 80, 50, 95, 50), new GestureContext("CHROME.EXE", 1.0), actions);
        Assert.Single(actions);

        // Empty allowlist allows any process
        var openEngine = new TwoFingerSwipeEngine(new AppConfig { TwoFingerSwipeProcesses = [] });
        actions.Clear();
        openEngine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), new GestureContext("notepad.exe", 1.0), actions);
        openEngine.ProcessFrame(TwoFingerFrame(60, 80, 50, 95, 50), new GestureContext("notepad.exe", 1.0), actions);
        Assert.Single(actions);
    }

    [Fact]
    public void SlowSwipeOrPhysicalClick_LocksOut()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig());
        var actions = new List<GestureAction>();

        // Duration > 450 ms locks out
        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), ChromeContext, actions);
        engine.ProcessFrame(TwoFingerFrame(500, 85, 50, 100, 50), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);

        engine.Reset(actions);
        Assert.Equal(TwoFingerSwipeState.Idle, engine.State);

        // Physical click locks out
        engine.ProcessFrame(TwoFingerFrame(600, 60, 50, 75, 50), ChromeContext, actions);
        engine.ProcessFrame(TwoFingerFrame(640, 85, 50, 100, 50, buttonDown: true), ChromeContext, actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);
    }
}
