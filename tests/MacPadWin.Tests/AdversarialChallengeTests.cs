using System.Diagnostics;
using MacPadWin.Config;
using MacPadWin.Driver;
using MacPadWin.Gestures;
using MacPadWin.Input;
using MacPadWin.Interop;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class AdversarialChallengeTests
{
    private sealed class ThreadSafeRecordingInjector : IInputInjector
    {
        private readonly object _lock = new();
        public List<GestureAction> Actions { get; } = [];
        public GestureContext Context { get; set; } = new("chrome.exe", 1.0);

        public void Execute(GestureAction action)
        {
            lock (_lock)
            {
                Actions.Add(action);
            }
        }

        public GestureContext GetGestureContext() => Context;
    }

    private sealed class FakeHidReportReader : IHidReportReader
    {
        private readonly Func<byte[], (Dictionary<(ushort, ushort, ushort), uint> Values, Dictionary<(ushort, ushort), ushort[]> Usages)?> _decoder;

        public FakeHidReportReader(
            Func<byte[], (Dictionary<(ushort, ushort, ushort), uint> Values, Dictionary<(ushort, ushort), ushort[]> Usages)?> decoder)
        {
            _decoder = decoder;
        }

        public bool TryGetUsageValue(ushort usagePage, ushort linkCollection, ushort usage, byte[] report, out uint value)
        {
            var data = _decoder(report);
            if (data is not null && data.Value.Values.TryGetValue((usagePage, linkCollection, usage), out value))
            {
                return true;
            }

            value = 0;
            return false;
        }

        public bool TryGetUsages(ushort usagePage, ushort linkCollection, byte[] report, out ushort[] activeUsages)
        {
            var data = _decoder(report);
            if (data is not null && data.Value.Usages.TryGetValue((usagePage, linkCollection), out ushort[]? usages))
            {
                activeUsages = usages;
                return true;
            }

            activeUsages = [];
            return true;
        }

        public void Dispose() { }
    }

    private static TouchContact Finger(int id, double xMm, double yMm, bool tip = true, bool confidence = true, int fingerType = -1) =>
        new(id, tip, confidence, xMm / 160.0, yMm / 114.9, xMm, yMm, -1, fingerType);

    private static TouchFrame Frame(long tsMs, bool buttonDown = false, params TouchContact[] contacts) =>
        new(tsMs, unchecked((uint)tsMs), 160.0, 114.9, buttonDown, contacts);

    // =========================================================================
    // 1. Gesture State Machine Adversarial Probes
    // =========================================================================

    [Fact]
    public void ThreeFingerDrag_RapidChatter_3To2To1To3_WithinReleaseDelay_KeepsButtonDown()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig { ThreeFingerDragReleaseDelayMs = 500 });
        var actions = new List<GestureAction>();

        // Activate drag
        engine.ProcessFrame(Frame(0, false, Finger(0, 40, 40), Finger(1, 55, 40), Finger(2, 70, 40)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(10, false, Finger(0, 43, 40), Finger(1, 58, 40), Finger(2, 73, 40)), new("chrome.exe", 1.0), actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        actions.Clear();

        // Rapid chatter: 3 -> 2 -> 1 -> 3 -> 2 -> 3 within 100 ms
        engine.ProcessFrame(Frame(20, false, Finger(0, 44, 40), Finger(1, 59, 40)), new("chrome.exe", 1.0), actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);

        engine.ProcessFrame(Frame(30, false, Finger(0, 45, 40)), new("chrome.exe", 1.0), actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);

        engine.ProcessFrame(Frame(40, false, Finger(0, 46, 40), Finger(1, 61, 40), Finger(2, 76, 40)), new("chrome.exe", 1.0), actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.DoesNotContain(actions, a => a.Kind == GestureActionKind.MouseLeftUp);

        engine.ProcessFrame(Frame(50, false, Finger(0, 47, 40), Finger(1, 62, 40)), new("chrome.exe", 1.0), actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);

        engine.ProcessFrame(Frame(60, false, Finger(0, 48, 40), Finger(1, 63, 40), Finger(2, 78, 40)), new("chrome.exe", 1.0), actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.DoesNotContain(actions, a => a.Kind == GestureActionKind.MouseLeftUp);
    }

    [Fact]
    public void ThreeFingerDrag_PalmEnteringMidDrag_IsIgnoredAndDoesNotCancelDrag()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();
        var ctx = new GestureContext("chrome.exe", 1.0);

        engine.ProcessFrame(Frame(0, false, Finger(0, 40, 40), Finger(1, 55, 40), Finger(2, 70, 40)), ctx, actions);
        engine.ProcessFrame(Frame(10, false, Finger(0, 43, 40), Finger(1, 58, 40), Finger(2, 73, 40)), ctx, actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);

        // Palm via Confidence=false AND Palm via FingerType=6 enter simultaneously mid-drag
        actions.Clear();
        engine.ProcessFrame(
            Frame(20, false,
                Finger(0, 45, 40), Finger(1, 60, 40), Finger(2, 75, 40),
                Finger(3, 120, 95, confidence: false),
                Finger(4, 15, 95, fingerType: 6)),
            ctx,
            actions);

        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(new GestureAction(GestureActionKind.MouseLeftMove, 24, 0), actions[0]);

        // If one of the 3 fingers itself turns into a palm (FingerType=6), active count drops to 2 -> ReleaseDelay
        actions.Clear();
        engine.ProcessFrame(
            Frame(30, false,
                Finger(0, 46, 40), Finger(1, 61, 40), Finger(2, 76, 40, fingerType: 6)),
            ctx,
            actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        Assert.True(engine.IsButtonHeld);
    }

    [Fact]
    public void ThreeFingerDrag_ReleaseDelayBoundary_DeadlineMinusOneVsDeadline()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig { ThreeFingerDragReleaseDelayMs = 500 });
        var actions = new List<GestureAction>();
        var ctx = new GestureContext("chrome.exe", 1.0);

        engine.ProcessFrame(Frame(0, false, Finger(0, 40, 40), Finger(1, 55, 40), Finger(2, 70, 40)), ctx, actions);
        engine.ProcessFrame(Frame(10, false, Finger(0, 43, 40), Finger(1, 58, 40), Finger(2, 73, 40)), ctx, actions);
        engine.ProcessFrame(Frame(100, false), ctx, actions); // deadline = 600
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);
        actions.Clear();

        // At deadline - 1 (599): 3 fingers re-landing resumes Dragging without MouseLeftUp
        engine.ProcessFrame(Frame(599, false, Finger(3, 40, 40), Finger(4, 55, 40), Finger(5, 70, 40)), ctx, actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Lift again at t=700 -> deadline = 1200
        engine.ProcessFrame(Frame(700, false), ctx, actions);
        Assert.Equal(ThreeFingerDragState.ReleaseDelay, engine.State);

        // ProcessFrame at exact deadline (1200) even with 3 fingers must emit MouseLeftUp
        engine.ProcessFrame(Frame(1200, false, Finger(6, 40, 40), Finger(7, 55, 40), Finger(8, 70, 40)), ctx, actions);
        Assert.Equal(ThreeFingerDragState.Idle, engine.State);
        Assert.False(engine.IsButtonHeld);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.MouseLeftUp, actions[0].Kind);
    }

    [Fact]
    public void ThreeFingerDrag_ContactIdWrapAcrossFrames_SkipsGlitchAndPreservesHold()
    {
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();
        var ctx = new GestureContext("chrome.exe", 1.0);

        engine.ProcessFrame(Frame(0, false, Finger(0, 40, 40), Finger(1, 55, 40), Finger(2, 70, 40)), ctx, actions);
        engine.ProcessFrame(Frame(10, false, Finger(0, 43, 40), Finger(1, 58, 40), Finger(2, 73, 40)), ctx, actions);
        actions.Clear();

        // All 3 contact IDs wrap to new IDs (10, 11, 12) at new coordinates -> skipped as glitch, LMB stays held
        engine.ProcessFrame(Frame(20, false, Finger(10, 80, 80), Finger(11, 95, 80), Finger(12, 110, 80)), ctx, actions);
        Assert.Equal(ThreeFingerDragState.Dragging, engine.State);
        Assert.True(engine.IsButtonHeld);
        Assert.Empty(actions);

        // Next frame moves +2 mm with wrapped IDs -> resumes moving cleanly
        engine.ProcessFrame(Frame(30, false, Finger(10, 82, 80), Finger(11, 97, 80), Finger(12, 112, 80)), ctx, actions);
        Assert.Single(actions);
        Assert.Equal(new GestureAction(GestureActionKind.MouseLeftMove, 24, 0), actions[0]);
    }

    [Fact]
    public void REGRESSION_ThreeFingerDrag_DuplicateContactIds_ShouldNotProduceSpuriousReverseJump()
    {
        // When a descriptor lacks ContactId (all contacts get Id=0) or contact IDs collide in one frame,
        // UpdateLastContacts overwrites _lastContacts[0] with the last finger, causing all 3 contacts
        // to diff against the 3rd finger and produce a large negative jump even on rightward/zero movement.
        var engine = new ThreeFingerDragEngine(new AppConfig());
        var actions = new List<GestureAction>();
        var ctx = new GestureContext("chrome.exe", 1.0);

        engine.ProcessFrame(Frame(0, false, Finger(0, 40, 40), Finger(0, 55, 40), Finger(0, 70, 40)), ctx, actions);
        engine.ProcessFrame(Frame(10, false, Finger(0, 43, 40), Finger(0, 58, 40), Finger(0, 73, 40)), ctx, actions);

        var moves = actions.Where(a => a.Kind == GestureActionKind.MouseLeftMove).ToList();
        Assert.NotEmpty(moves);
        Assert.All(moves, m => Assert.True(m.Dx >= 0, $"Expected non-negative Dx for rightward move, got Dx={m.Dx}"));
    }

    [Fact]
    public void TwoFingerSwipe_ZeroAndNegativeTimestampDeltas_AndProcessCasing()
    {
        var engine = new TwoFingerSwipeEngine(new AppConfig { TwoFingerSwipeCooldownMs = 450 });
        var actions = new List<GestureAction>();

        // Zero timestamp delta from start (t=100 -> t=100) with mixed-case process name
        engine.ProcessFrame(Frame(100, false, Finger(0, 50, 50), Finger(1, 65, 50)), new("ChRoMe.ExE", 1.0), actions);
        engine.ProcessFrame(Frame(100, false, Finger(0, 72, 50), Finger(1, 87, 50)), new("ChRoMe.ExE", 1.0), actions);
        Assert.Single(actions);
        Assert.Equal(GestureActionKind.BrowserBack, actions[0].Kind);
        engine.ProcessFrame(Frame(110, false), new("chrome.exe", 1.0), actions);

        // Negative timestamp delta relative to _lastTriggerMs (t=50 < 100) -> blocked by cooldown without overflow/crash
        actions.Clear();
        engine.ProcessFrame(Frame(40, false, Finger(0, 50, 50), Finger(1, 65, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(50, false, Finger(0, 72, 50), Finger(1, 87, 50)), new("chrome.exe", 1.0), actions);
        Assert.Equal(TwoFingerSwipeState.LockedOut, engine.State);
        Assert.Empty(actions);
    }

    [Fact]
    public void SmartZoom_OneFingerStagger_60MsBoundary_ToleratedAt60_CancelledAt61()
    {
        var engine = new SmartZoomEngine(new AppConfig { SmartZoomEnabled = true });
        var actions = new List<GestureAction>();

        // Exact 60 ms 1-finger stagger is tolerated (total stagger 20..80 ms == 60 ms)
        engine.ProcessFrame(Frame(0, false, Finger(0, 60, 50), Finger(1, 75, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(20, false, Finger(0, 60, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(79, false, Finger(0, 60, 50)), new("chrome.exe", 1.0), actions);
        Assert.Equal(SmartZoomState.FirstDown, engine.State);

        engine.ProcessFrame(Frame(80, false), new("chrome.exe", 1.0), actions); // 80 - 20 == 60 ms == MaxLiftStaggerMs
        Assert.Equal(SmartZoomState.FirstUp, engine.State);

        // 61 ms with repeated 1-finger frame cancels
        engine.Reset(actions);
        engine.ProcessFrame(Frame(200, false, Finger(0, 60, 50), Finger(1, 75, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(220, false, Finger(0, 60, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(281, false, Finger(0, 60, 50)), new("chrome.exe", 1.0), actions); // 61 ms > 60 ms
        Assert.Equal(SmartZoomState.Idle, engine.State);
    }

    [Fact]
    public void REGRESSION_SmartZoom_OneFingerStaggerExceeding60Ms_FollowedDirectlyByZeroContacts_MustCancel()
    {
        // When finger 1 lifts at t=20 and finger 2 remains stationary until t=100 then lifts (count==0),
        // the 1-finger stagger lasted 80 ms (> 60 ms) and must NOT transition to FirstUp.
        var engine = new SmartZoomEngine(new AppConfig { SmartZoomEnabled = true });
        var actions = new List<GestureAction>();

        engine.ProcessFrame(Frame(0, false, Finger(0, 60, 50), Finger(1, 75, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(20, false, Finger(0, 60, 50)), new("chrome.exe", 1.0), actions);
        engine.ProcessFrame(Frame(100, false), new("chrome.exe", 1.0), actions); // 80 ms > 60 ms stagger!

        Assert.Equal(SmartZoomState.Idle, engine.State);
    }

    [Fact]
    public async Task GestureCoordinator_ConcurrentProcessFrameTickUpdateConfigReset_PreservesButtonInvariant()
    {
        var injector = new ThreadSafeRecordingInjector();
        var coordinator = new GestureCoordinator(
            new AppConfig { ThreeFingerDragEnabled = true, TwoFingerSwipeEnabled = true, SmartZoomEnabled = true },
            injector);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        long ts = 0;

        Task tFrames = Task.Run(() =>
        {
            var rng = new Random(1);
            while (!cts.IsCancellationRequested)
            {
                long now = Interlocked.Add(ref ts, 8);
                int mode = rng.Next(4);
                TouchFrame f = mode switch
                {
                    0 => Frame(now, false, Finger(0, 40, 40), Finger(1, 55, 40), Finger(2, 70, 40)),
                    1 => Frame(now, false, Finger(0, 45, 42), Finger(1, 60, 42), Finger(2, 75, 42)),
                    2 => Frame(now, false, Finger(0, 40, 50), Finger(1, 55, 50)),
                    _ => Frame(now, false)
                };
                coordinator.ProcessFrame(f);
            }
        });

        Task tTick = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                coordinator.Tick(Interlocked.Read(ref ts) + 600);
            }
        });

        Task tConfig = Task.Run(() =>
        {
            bool toggle = false;
            while (!cts.IsCancellationRequested)
            {
                toggle = !toggle;
                coordinator.UpdateConfig(new AppConfig
                {
                    ThreeFingerDragEnabled = toggle,
                    TwoFingerSwipeEnabled = true,
                    SmartZoomEnabled = !toggle,
                    ThreeFingerDragReleaseDelayMs = 100
                });
            }
        });

        Task tReset = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                coordinator.Reset();
            }
        });

        await Task.WhenAll(tFrames, tTick, tConfig, tReset);
        coordinator.Reset();

        Assert.False(coordinator.IsButtonHeld);

        // Verify strict MouseLeftDown / MouseLeftUp pairing invariant
        bool held = false;
        foreach (GestureAction action in injector.Actions)
        {
            if (action.Kind == GestureActionKind.MouseLeftDown)
            {
                Assert.False(held, "MouseLeftDown emitted twice without MouseLeftUp");
                held = true;
            }
            else if (action.Kind == GestureActionKind.MouseLeftUp)
            {
                Assert.True(held, "MouseLeftUp emitted without active MouseLeftDown");
                held = false;
            }
        }
        Assert.False(held, "Button remained held after final Reset()");
    }

    // =========================================================================
    // 2. HID Parser Adversarial Probes
    // =========================================================================

    private static HidPtpDescriptor BuildMinimalDescriptor(
        bool includeOptionalCaps = false,
        bool includeUnits = false,
        ushort inputReportByteLength = 32)
    {
        var valueCaps = new List<HidValueCapInfo>
        {
            new(HidNative.UsagePageDigitizer, 0, 1, HidNative.UsageDigitizerContactCount, HidNative.UsageDigitizerContactCount, 0, 255, 0, 0, 0, 0),
            new(HidNative.UsagePageDigitizer, 0, 1, HidNative.UsageDigitizerScanTime, HidNative.UsageDigitizerScanTime, 0, 65535, 0, 0, 0, 0)
        };

        uint units = includeUnits ? 0x11u : 0u;
        uint unitsExp = includeUnits ? 0x0Eu : 0u;

        for (ushort lc = 1; lc <= 5; lc++)
        {
            valueCaps.Add(new(HidNative.UsagePageGenericDesktop, lc, 1, HidNative.UsageGenericDesktopX, HidNative.UsageGenericDesktopX, 0, 2000, 0, includeUnits ? 1000 : 0, units, unitsExp));
            valueCaps.Add(new(HidNative.UsagePageGenericDesktop, lc, 1, HidNative.UsageGenericDesktopY, HidNative.UsageGenericDesktopY, 0, 1000, 0, includeUnits ? 500 : 0, units, unitsExp));
            valueCaps.Add(new(HidNative.UsagePageDigitizer, lc, 1, HidNative.UsageDigitizerContactId, HidNative.UsageDigitizerContactId, 0, 15, 0, 0, 0, 0));
            if (includeOptionalCaps)
            {
                valueCaps.Add(new(HidNative.UsagePageDigitizer, lc, 1, HidNative.UsageDigitizerTipPressure, HidNative.UsageDigitizerTipPressure, 0, 255, 0, 0, 0, 0));
                valueCaps.Add(new(HidNative.UsagePageVendorAmt, lc, 1, HidNative.UsageVendorFingerType, HidNative.UsageVendorFingerType, 0, 15, 0, 0, 0, 0));
            }
        }

        var buttonCaps = new List<HidButtonCapInfo>();
        for (ushort lc = 1; lc <= 5; lc++)
        {
            buttonCaps.Add(new(HidNative.UsagePageDigitizer, lc, 1, HidNative.UsageDigitizerTipSwitch, HidNative.UsageDigitizerTipSwitch));
            buttonCaps.Add(new(HidNative.UsagePageDigitizer, lc, 1, HidNative.UsageDigitizerConfidence, HidNative.UsageDigitizerConfidence));
        }

        return HidPtpDescriptor.TryCreate(
            HidNative.UsagePageDigitizer,
            HidNative.UsageDigitizerTouchpad,
            inputReportByteLength,
            valueCaps,
            buttonCaps)!;
    }

    [Fact]
    public void HidPtpParser_ContactCount255_AndUnits0Fallback_AndMissingOptionalUsages()
    {
        HidPtpDescriptor desc = BuildMinimalDescriptor(includeOptionalCaps: false, includeUnits: false);
        Assert.Equal(100.0, desc.SurfaceWidthMm, precision: 3);
        Assert.Equal(50.0, desc.SurfaceHeightMm, precision: 3);

        using var parser = new HidPtpParser(desc, new FakeHidReportReader(report =>
        {
            if (report.Length < 8) return null;
            uint cc = BitConverter.ToUInt32(report, 1);
            uint st = BitConverter.ToUInt32(report, 5);
            var vals = new Dictionary<(ushort, ushort, ushort), uint>
            {
                [(HidNative.UsagePageDigitizer, 0, HidNative.UsageDigitizerContactCount)] = cc,
                [(HidNative.UsagePageDigitizer, 0, HidNative.UsageDigitizerScanTime)] = st
            };
            var usg = new Dictionary<(ushort, ushort), ushort[]>();
            for (ushort lc = 1; lc <= 5; lc++)
            {
                vals[(HidNative.UsagePageGenericDesktop, lc, HidNative.UsageGenericDesktopX)] = 1000;
                vals[(HidNative.UsagePageGenericDesktop, lc, HidNative.UsageGenericDesktopY)] = 500;
                vals[(HidNative.UsagePageDigitizer, lc, HidNative.UsageDigitizerContactId)] = (uint)(lc - 1);
                usg[(HidNative.UsagePageDigitizer, lc)] = [HidNative.UsageDigitizerTipSwitch, HidNative.UsageDigitizerConfidence];
            }
            return (vals, usg);
        }));

        // Zero-length & truncated buffers
        Assert.Null(parser.ParseReport([]));
        Assert.Null(parser.ParseReport(new byte[31]));

        // ContactCount = 255 malicious packet
        byte[] malicious = new byte[32];
        malicious[0] = 1;
        BitConverter.TryWriteBytes(malicious.AsSpan(1), 255u);
        BitConverter.TryWriteBytes(malicious.AsSpan(5), 100u);
        Assert.Null(parser.ParseReport(malicious, timestampMs: 10));

        // Interrupted by ScanTime jump with ContactCount = 0 -> discards stale 255-contact frame and emits clean 0-contact frame
        byte[] jump = new byte[32];
        jump[0] = 1;
        BitConverter.TryWriteBytes(jump.AsSpan(1), 0u);
        BitConverter.TryWriteBytes(jump.AsSpan(5), 200u);
        TouchFrame? recovered = parser.ParseReport(jump, timestampMs: 20);
        Assert.NotNull(recovered);
        Assert.Empty(recovered!.Contacts);

        // Normal 1-contact packet with missing Pressure & FingerType
        byte[] one = new byte[32];
        one[0] = 1;
        BitConverter.TryWriteBytes(one.AsSpan(1), 1u);
        BitConverter.TryWriteBytes(one.AsSpan(5), 300u);
        TouchFrame? frame = parser.ParseReport(one, timestampMs: 30);
        Assert.NotNull(frame);
        Assert.Single(frame!.Contacts);
        Assert.Equal(-1, frame.Contacts[0].Pressure);
        Assert.Equal(-1, frame.Contacts[0].FingerType);
        Assert.True(frame.Contacts[0].IsValidTouch);
    }

    [Fact]
    public void REGRESSION_HidPtpParser_OverflowContactCount_MustReturnNullInsteadOfThrowingOverflowException()
    {
        HidPtpDescriptor desc = BuildMinimalDescriptor();
        using var parser = new HidPtpParser(desc, new FakeHidReportReader(report =>
        {
            var vals = new Dictionary<(ushort, ushort, ushort), uint>
            {
                [(HidNative.UsagePageDigitizer, 0, HidNative.UsageDigitizerContactCount)] = uint.MaxValue,
                [(HidNative.UsagePageDigitizer, 0, HidNative.UsageDigitizerScanTime)] = 100u
            };
            return (vals, new Dictionary<(ushort, ushort), ushort[]>());
        }));

        byte[] report = new byte[32];
        report[0] = 1;

        TouchFrame? result = parser.ParseReport(report, timestampMs: 10);
        Assert.Null(result);
    }

    // =========================================================================
    // 3. Config & Driver Classifier Probes
    // =========================================================================

    [Fact]
    public void Config_OutOfRangeNegativeAndExtremeValues_AndNullOrEmptyProcessList_AreSanitizedSafely()
    {
        string extremeJson = """
        {
          "threeFingerDragSensitivity": -999,
          "threeFingerDragReleaseDelayMs": 999999,
          "threeFingerDragActivationMm": -50,
          "threeFingerDragStaggerCancelMm": 999,
          "twoFingerSwipeThresholdMm": -10,
          "twoFingerSwipeCooldownMs": 999999,
          "smartZoomMaxDoubleTapMs": -5,
          "smartZoomMaxMovementMm": 999,
          "bluetoothResumeDelayMs": -100,
          "twoFingerSwipeProcesses": null
        }
        """;

        AppConfig cfg = JsonConfigStore.DeserializeConfig(extremeJson);
        Assert.Equal(0.2, cfg.ThreeFingerDragSensitivity);
        Assert.Equal(2000, cfg.ThreeFingerDragReleaseDelayMs);
        Assert.Equal(0.5, cfg.ThreeFingerDragActivationMm);
        Assert.Equal(10.0, cfg.ThreeFingerDragStaggerCancelMm);
        Assert.Equal(6.0, cfg.TwoFingerSwipeThresholdMm);
        Assert.Equal(2000, cfg.TwoFingerSwipeCooldownMs);
        Assert.Equal(150, cfg.SmartZoomMaxDoubleTapMs);
        Assert.Equal(10.0, cfg.SmartZoomMaxMovementMm);
        Assert.Equal(500, cfg.BluetoothResumeDelayMs);
        Assert.NotNull(cfg.TwoFingerSwipeProcesses);
        Assert.Empty(cfg.TwoFingerSwipeProcesses);

        // Empty array in JSON also deserializes to empty (allowing all processes)
        AppConfig emptyListCfg = JsonConfigStore.DeserializeConfig("""{"twoFingerSwipeProcesses": []}""");
        Assert.Empty(emptyListCfg.TwoFingerSwipeProcesses);
    }

    [Fact]
    public void ClassifyPnpNodes_MixedBtUsbSdpAndDuplicateNodes_DoesNotCrashAndExcludesSdp()
    {
        var nodes = new[]
        {
            new PnpNodeInfo(@"BTHENUM\{00001200-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324\1", "bth.inf", "Microsoft", "1.0", [], [], true, true, 0),
            new PnpNodeInfo(@"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324\1", "hidbth.inf", "Microsoft", "1.0", [], [], true, true, 0),
            new PnpNodeInfo(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&COL01\1", "amtptpdevice.inf", "Vito Plantamura", "2026.3983.1.1000", [], [], true, true, 0),
            new PnpNodeInfo(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&COL01\1", "amtptpdevice.inf", "Vito Plantamura", "2026.3983.1.1000", [], [], true, true, 0),
            new PnpNodeInfo(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&COL02\1", "amtptpdevice.inf", "Vito Plantamura", "2026.3983.1.1000", [], [], true, true, 0),
            new PnpNodeInfo(@"USB\VID_05AC&PID_0324&MI_01\1", "amtptpdevice.inf", "Vito Plantamura", "2026.3983.1.1000", [], [], true, true, 0)
        };

        PnpClassificationResult result = AmtPtpController.ClassifyPnpNodes(nodes);
        Assert.True(result.Status.IsConnected);
        Assert.Equal("USB + Bluetooth", result.Status.Transport);
        Assert.Equal(RecoveryState.Healthy, result.RecoveryState);
        Assert.DoesNotContain(result.RestartTargetInstanceIds, id => id.Contains("00001200-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AmtPtpController_ReadOnlyNonElevatedPaths_DoNotCrashWhenDriverNotInstalled()
    {
        var controller = new AmtPtpController();
        TrackpadDeviceStatus status = controller.GetStatus();
        Assert.NotNull(status);

        _ = controller.GetBatteryLevel(out _);
        AmtPtpSettings settings = controller.LoadSettings();
        Assert.NotNull(settings);
    }
}
