using MacPadWin.Gestures;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class SmartZoomEngineTests
{
    private static readonly GestureContext DefaultContext = new("chrome.exe", 1.0);

    private static TouchContact Finger(int id, double xMm, double yMm) =>
        new(id, true, true, xMm / 160.0, yMm / 114.9, xMm, yMm, -1, -1);

    private static TouchFrame TwoFingerFrame(long tsMs, double x0, double y0, double x1, double y1, bool buttonDown = false) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, buttonDown, [Finger(0, x0, y0), Finger(1, x1, y1)]);

    private static TouchFrame OneFingerFrame(long tsMs, double x0, double y0) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, false, [Finger(0, x0, y0)]);

    private static TouchFrame ThreeFingerFrame(long tsMs) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, false, [Finger(0, 40, 50), Finger(1, 55, 50), Finger(2, 70, 50)]);

    private static TouchFrame EmptyFrame(long tsMs) =>
        new(tsMs, (uint)tsMs, 160.0, 114.9, false, Array.Empty<TouchContact>());

    [Fact]
    public void RapidTwoFingerDoubleTap_TogglesSmartZoomInThenSmartZoomReset()
    {
        var engine = new SmartZoomEngine(new AppConfig { SmartZoomEnabled = true });
        var actions = new List<GestureAction>();

        // First double-tap -> SmartZoomIn
        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), DefaultContext, actions);
        Assert.Equal(SmartZoomState.FirstDown, engine.State);

        engine.ProcessFrame(EmptyFrame(60), DefaultContext, actions);
        Assert.Equal(SmartZoomState.FirstUp, engine.State);

        engine.ProcessFrame(TwoFingerFrame(160, 61, 51, 76, 51), DefaultContext, actions);
        Assert.Equal(SmartZoomState.SecondDown, engine.State);

        engine.ProcessFrame(EmptyFrame(220), DefaultContext, actions);
        Assert.Equal(SmartZoomState.Idle, engine.State);
        Assert.True(engine.IsZoomed);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.SmartZoomIn, actions[0].Kind);

        // Wait past 400 ms post-zoom cooldown, then second double-tap -> SmartZoomReset
        actions.Clear();
        engine.ProcessFrame(TwoFingerFrame(700, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(750), DefaultContext, actions);
        engine.ProcessFrame(TwoFingerFrame(850, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(900), DefaultContext, actions);

        Assert.False(engine.IsZoomed);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.SmartZoomReset, actions[0].Kind);
    }

    [Fact]
    public void BriefOneFingerLiftStagger_Within60Ms_IsTolerated_Exceeding60MsCancels()
    {
        var engine = new SmartZoomEngine(new AppConfig { SmartZoomEnabled = true });
        var actions = new List<GestureAction>();

        // First tap with 30 ms 1-finger lift stagger
        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(OneFingerFrame(40, 60, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(70), DefaultContext, actions);
        Assert.Equal(SmartZoomState.FirstUp, engine.State);

        // Second tap clean
        engine.ProcessFrame(TwoFingerFrame(140, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(190), DefaultContext, actions);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.SmartZoomIn, actions[0].Kind);

        // Exceeding 60 ms stagger cancels
        actions.Clear();
        engine.ProcessFrame(TwoFingerFrame(700, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(OneFingerFrame(720, 60, 50), DefaultContext, actions);
        engine.ProcessFrame(OneFingerFrame(790, 60, 50), DefaultContext, actions); // 70 ms > 60 ms
        Assert.Equal(SmartZoomState.Idle, engine.State);
    }

    [Fact]
    public void ExcessiveMovement_SlowGap_SlowTap_ButtonDown_OrThreeFingers_DoNotTrigger()
    {
        var engine = new SmartZoomEngine(new AppConfig
        {
            SmartZoomEnabled = true,
            SmartZoomMaxMovementMm = 3.0,
            SmartZoomMaxDoubleTapMs = 320
        });
        var actions = new List<GestureAction>();

        // 1. Excessive movement (> 3 mm)
        engine.ProcessFrame(TwoFingerFrame(0, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(TwoFingerFrame(30, 64, 50, 79, 50), DefaultContext, actions);
        Assert.Equal(SmartZoomState.Idle, engine.State);
        Assert.Empty(actions);

        // 2. Slow gap between taps (> 320 ms)
        engine.ProcessFrame(TwoFingerFrame(100, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(150), DefaultContext, actions);
        Assert.Equal(SmartZoomState.FirstUp, engine.State);
        engine.ProcessFrame(TwoFingerFrame(500, 60, 50, 75, 50), DefaultContext, actions); // 350 ms > 320 ms
        Assert.Equal(SmartZoomState.Idle, engine.State);
        Assert.Empty(actions);

        // 3. Slow tap held > 240 ms
        engine.ProcessFrame(TwoFingerFrame(600, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(850), DefaultContext, actions);
        Assert.Equal(SmartZoomState.Idle, engine.State);
        Assert.Empty(actions);

        // 4. Physical click (ButtonDown == true)
        engine.ProcessFrame(TwoFingerFrame(1000, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(EmptyFrame(1050), DefaultContext, actions);
        engine.ProcessFrame(TwoFingerFrame(1120, 60, 50, 75, 50, buttonDown: true), DefaultContext, actions);
        Assert.Equal(SmartZoomState.Idle, engine.State);
        Assert.Empty(actions);

        // 5. > 2 fingers cancels
        engine.ProcessFrame(TwoFingerFrame(1300, 60, 50, 75, 50), DefaultContext, actions);
        engine.ProcessFrame(ThreeFingerFrame(1320), DefaultContext, actions);
        Assert.Equal(SmartZoomState.Idle, engine.State);
        Assert.Empty(actions);
    }
}
