using MacPadWin.Gestures;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class ThreeFingerDragEngineTests
{
    private static readonly GestureContext DefaultContext = new("chrome.exe", 1.0);

    private static TouchContact Finger(int id, double xMm, double yMm, bool tip = true, bool confidence = true, int fingerType = -1) =>
        new(id, tip, confidence, xMm / 160.0, yMm / 114.9, xMm, yMm, -1, fingerType);

    private static TouchFrame Frame(long tsMs, bool buttonDown = false, params TouchContact[] contacts) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, buttonDown, contacts);

    private static void StartDrag(ThreeFingerDragEngine engine, List<GestureAction> actions, long startMs = 0, double baseX = 40.0, double baseY = 40.0)
    {
        engine.ProcessFrame(
            Frame(startMs, false, Finger(0, baseX, baseY), Finger(1, baseX + 15, baseY), Finger(2, baseX + 30, baseY)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.ThreeFingerPending, engine.State);

        // Move centroid by 3.0 mm (>= 1.8 mm default activation)
        engine.ProcessFrame(
            Frame(startMs + 10, false, Finger(0, baseX + 3.0, baseY), Finger(1, baseX + 18.0, baseY), Finger(2, baseX + 33.0, baseY)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
    }

    [Fact]
    public void FullLifecycle_IdlePendingDraggingReleaseDelayIdle()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();

        StartDrag(engine, actions, startMs: 100);

        Assert.Equal(2, actions.Count);
        Assert.Equal(GestureActionKind.MouseLeftDown, actions[0].Kind);
        Assert.Equal(GestureActionKind.MouseLeftMove, actions[1].Kind);
        Assert.Equal(36, actions[1].Dx); // 3.0 mm * 12 px/mm * 1.0 * 1.0
        Assert.Equal(0, actions[1].Dy);

        // Continue dragging
        actions.Clear();
        engine.ProcessFrame(
            Frame(120, false, Finger(0, 44.0, 41.0), Finger(1, 59.0, 41.0), Finger(2, 74.0, 41.0)),
            DefaultContext,
            actions);
        Assert.Single(actions);
        Assert.Equal(new GestureAction(GestureActionKind.MouseLeftMove, 12, 12), actions[0]);

        // Lift all fingers -> ReleaseDelay with LMB still held
        actions.Clear();
        engine.ProcessFrame(Frame(130, false), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Tick before deadline -> still ReleaseDelay
        engine.Tick(629, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Tick at deadline (130 + 500 = 630) -> MouseLeftUp
        engine.Tick(630, actions);
        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, actions[0].Kind);
    }

    [Fact]
    public void SubThresholdMicroJitter_DoesNotEmitMouseLeftDown()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig { ThreeFingerDragActivationMm = 1.8 });
        var actions = new List<GestureAction>();

        engine.ProcessFrame(
            Frame(0, false, Finger(0, 50, 50), Finger(1, 65, 50), Finger(2, 80, 50)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.ThreeFingerPending, engine.State);

        // Move 1.5 mm (< 1.8 mm)
        engine.ProcessFrame(
            Frame(16, false, Finger(0, 51.5, 50), Finger(1, 66.5, 50), Finger(2, 81.5, 50)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.ThreeFingerPending, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Lift fingers before threshold -> returns to Idle without ever pressing LMB
        engine.ProcessFrame(Frame(32, false), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Empty(actions);
    }

    [Fact]
    public void FingerLiftAndReplaceWithinReleaseDelay_KeepsButtonDownWithoutJump()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig { ThreeFingerDragReleaseDelayMs = 500 });
        var actions = new List<GestureAction>();

        StartDrag(engine, actions, startMs: 0, baseX: 40.0, baseY: 40.0);
        actions.Clear();

        // Lift all fingers at t=100
        engine.ProcessFrame(Frame(100, false), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Re-land 3 fingers at completely new trackpad location (e.g., 10mm, 10mm) at t=300 (< 600ms)
        engine.ProcessFrame(
            Frame(300, false, Finger(3, 10, 10), Finger(4, 25, 10), Finger(5, 40, 10)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions); // No cursor jump on re-land!

        // Subsequent 2 mm move resumes smoothly from new anchor
        engine.ProcessFrame(
            Frame(316, false, Finger(3, 12, 10), Finger(4, 27, 10), Finger(5, 42, 10)),
            DefaultContext,
            actions);
        Assert.Single(actions);
        Assert.Equal(new GestureAction(GestureActionKind.MouseLeftMove, 24, 0), actions[0]);
    }

    [Fact]
    public void EarlyCancelInReleaseDelay_WhenOneOrTwoFingersLandAndMoveBeyondStaggerCancel()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig
        {
            ThreeFingerDragReleaseDelayMs = 500,
            ThreeFingerDragStaggerCancelMm = 2.5
        });
        var actions = new List<GestureAction>();

        StartDrag(engine, actions, startMs: 0);
        actions.Clear();

        // Lift all fingers -> 0 fingers in ReleaseDelay
        engine.ProcessFrame(Frame(50, false), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);

        // Re-land 1 finger -> sets anchor, keeps LMB down
        engine.ProcessFrame(Frame(100, false, Finger(9, 80, 80)), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Move 1 finger by 2.0 mm (<= 2.5 mm) -> stays in ReleaseDelay
        engine.ProcessFrame(Frame(110, false, Finger(9, 82.0, 80)), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Move 1 finger further to 3.0 mm from anchor (> 2.5 mm) -> cancels drag immediately with MouseLeftUp
        engine.ProcessFrame(Frame(120, false, Finger(9, 83.0, 80)), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, actions[0].Kind);
    }

    [Theory]
    [InlineData(true, false)]  // 4 fingers
    [InlineData(false, true)]  // Physical ButtonDown
    public void FourFingersOrPhysicalClickDuringDrag_ImmediatelyEmitsMouseLeftUp(bool fourFingers, bool buttonDown)
    {
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();

        StartDrag(engine, actions, startMs: 0);
        actions.Clear();

        TouchContact[] contacts = fourFingers
            ? [Finger(0, 44, 40), Finger(1, 59, 40), Finger(2, 74, 40), Finger(3, 89, 40)]
            : [Finger(0, 44, 40), Finger(1, 59, 40), Finger(2, 74, 40)];

        engine.ProcessFrame(Frame(30, buttonDown, contacts), DefaultContext, actions);

        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, actions[0].Kind);
    }

    [Fact]
    public void ReleaseDelayDisabledOrRepositionDisabled_EmitsMouseLeftUpImmediatelyOnLift()
    {
        var noDelayEngine = new ThreeFingerDragEngine(new AppConfig { ThreeFingerDragReleaseDelayMs = 0 });
        var actions = new List<GestureAction>();
        StartDrag(noDelayEngine, actions);
        actions.Clear();

        noDelayEngine.ProcessFrame(Frame(50, false, Finger(0, 43, 40), Finger(1, 58, 40)), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.Idle, noDelayEngine.State);
        Assert.False(noDelayEngine.IsButtonHeld);
        Assert.Single(actions, a => a.Kind == GestureActionKind.MouseLeftUp);

        var noRepositionEngine = new ThreeFingerDragEngine(new AppConfig { ThreeFingerDragAllowReposition = false });
        actions.Clear();
        StartDrag(noRepositionEngine, actions);
        actions.Clear();

        noRepositionEngine.ProcessFrame(Frame(50, false), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.Idle, noRepositionEngine.State);
        Assert.False(noRepositionEngine.IsButtonHeld);
        Assert.Single(actions, a => a.Kind == GestureActionKind.MouseLeftUp);
    }

    [Fact]
    public void Reset_WhileDraggingOrReleaseDelay_GuaranteesSingleMouseLeftUpAndIsIdempotent()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();

        // Reset during Dragging
        StartDrag(engine, actions);
        actions.Clear();
        engine.Reset(actions);
        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, actions[0].Kind);

        // Second Reset must be a no-op (never emits duplicate MouseLeftUp)
        actions.Clear();
        engine.Reset(actions);
        Assert.Empty(actions);

        // Reset during ReleaseDelay
        StartDrag(engine, actions, startMs: 100);
        actions.Clear();
        engine.ProcessFrame(Frame(120, false), DefaultContext, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);

        engine.Reset(actions);
        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, actions[0].Kind);
    }

    [Fact]
    public void GlitchAndScaling_SkipsGlitchJumpAndAccumulatesSubPixelRemainder()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig
        {
            ThreeFingerDragActivationMm = 1.0,
            ThreeFingerDragSensitivity = 0.5
        });
        var dpiContext = new GestureContext("chrome.exe", 1.5); // scale = 12 * 0.5 * 1.5 = 9 px/mm
        var actions = new List<GestureAction>();

        StartDrag(engine, actions, startMs: 0);
        actions.Clear();

        // Move 0.06 mm -> 0.54 px (truncated to 0, remainder 0.54)
        engine.ProcessFrame(
            Frame(20, false, Finger(0, 43.06, 40), Finger(1, 58.06, 40), Finger(2, 73.06, 40)),
            dpiContext,
            actions);
        Assert.Empty(actions);

        // Move another 0.06 mm -> 0.54 + 0.54 = 1.08 px -> emits Dx = 1
        engine.ProcessFrame(
            Frame(30, false, Finger(0, 43.12, 40), Finger(1, 58.12, 40), Finger(2, 73.12, 40)),
            dpiContext,
            actions);
        Assert.Single(actions);
        Assert.Equal(new GestureAction(GestureActionKind.MouseLeftMove, 1, 0), actions[0]);

        // Glitch jump > 35 mm in one frame -> skipped without moving cursor
        actions.Clear();
        engine.ProcessFrame(
            Frame(40, false, Finger(0, 90.0, 40), Finger(1, 105.0, 40), Finger(2, 120.0, 40)),
            dpiContext,
            actions);
        Assert.Empty(actions);
        Assert.True(engine.IsButtonHeld);
    }

    [Fact]
    public void PalmContacts_AreIgnoredDuringThreeFingerDrag()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();

        // 3 real fingers + 1 palm (FingerType=6) -> treated as 3 contacts
        engine.ProcessFrame(
            Frame(0, false, Finger(0, 40, 40), Finger(1, 55, 40), Finger(2, 70, 40), Finger(3, 120, 90, fingerType: 6)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.ThreeFingerPending, engine.State);

        engine.ProcessFrame(
            Frame(10, false, Finger(0, 43, 40), Finger(1, 58, 40), Finger(2, 73, 40), Finger(3, 120, 90, confidence: false)),
            DefaultContext,
            actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
    }
}
