using MacPadWin.Driver;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class DriverAndRecoveryTests
{
    private sealed class FakeAmtPtpController : IAmtPtpController
    {
        private readonly Queue<TrackpadDeviceStatus> _statusQueue = new();

        public bool IsElevated { get; set; }
        public TrackpadDeviceStatus CurrentStatus { get; set; } = new(
            IsConnected: false,
            IsPrecisionDriverActive: false,
            Transport: "Disconnected",
            ModelName: "Not Connected",
            DriverInfPath: string.Empty,
            DriverVersion: string.Empty,
            InstanceId: null,
            BatteryPercent: null,
            BatterySource: null);

        public bool RestartReturnValue { get; set; } = true;
        public List<string?> RestartedInstanceIds { get; } = [];

        public void EnqueueStatus(params TrackpadDeviceStatus[] statuses)
        {
            foreach (TrackpadDeviceStatus s in statuses)
            {
                _statusQueue.Enqueue(s);
            }
        }

        public TrackpadDeviceStatus GetStatus() =>
            _statusQueue.Count > 0 ? _statusQueue.Dequeue() : CurrentStatus;

        public int? GetBatteryLevel(out string? source)
        {
            source = CurrentStatus.BatterySource;
            return CurrentStatus.BatteryPercent;
        }

        public AmtPtpSettings LoadSettings() => new();

        public Task<bool> ApplySettingsAsync(AmtPtpSettings settings) => Task.FromResult(true);

        public bool TryActuateHaptic(int feedbackClick) => true;

        public bool RestartTrackpadDevice(string? instanceId)
        {
            RestartedInstanceIds.Add(instanceId);
            return RestartReturnValue;
        }
    }

    private static PnpNodeInfo MakeNode(
        string instanceId,
        string? infPath,
        string? provider,
        bool isPresent = true,
        bool isStarted = true,
        uint problemCode = 0,
        IReadOnlyList<string>? hardwareIds = null,
        IReadOnlyList<string>? compatibleIds = null) =>
        new(
            InstanceId: instanceId,
            DriverInfPath: infPath,
            DriverProvider: provider,
            DriverVersion: "2026.3983.1.1000",
            HardwareIds: hardwareIds ?? [],
            CompatibleIds: compatibleIds ?? [],
            IsPresent: isPresent,
            IsStarted: isStarted,
            ProblemCode: problemCode);

    [Theory]
    [InlineData("msmouse.inf")]
    [InlineData("input.inf")]
    public void ClassifyPnpNodes_BluetoothCol01OnFallbackInf_NeedsRecoveryAndTargetsCol01(string fallbackInf)
    {
        const string col01Id = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&Col01\8&1234&0&0000";

        var result = AmtPtpController.ClassifyPnpNodes(
        [
            MakeNode(col01Id, fallbackInf, "Microsoft", hardwareIds: ["HID_DEVICE_UP:000D_U:0005"])
        ]);

        Assert.True(result.Status.IsConnected);
        Assert.False(result.Status.IsPrecisionDriverActive);
        Assert.Equal(RecoveryState.NeedsRecovery, result.RecoveryState);
        Assert.Equal("Bluetooth", result.Status.Transport);
        Assert.Equal("Apple Magic Trackpad (USB-C, A3120)", result.Status.ModelName);
        Assert.Contains(col01Id, result.RestartTargetInstanceIds);
    }

    [Theory]
    [InlineData("oem42.inf", "Vito Plantamura", new[] { "HID\\VID&0001004C" })]
    [InlineData("amtptpdevice.inf", "Unknown", new[] { "HID\\VID&0001004C" })]
    [InlineData("oem99.inf", "Other", new[] { "HID_DEVICE_UP:000D_U:0005" })]
    public void ClassifyPnpNodes_BluetoothCol01WithActiveAmtPtpAndStarted_IsHealthy(
        string infPath,
        string provider,
        string[] hardwareIds)
    {
        const string col01Id = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0265&Col01\8&abcd&0&0000";
        const string col02Id = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0265&Col02\8&abcd&0&0001";

        var result = AmtPtpController.ClassifyPnpNodes(
        [
            MakeNode(col01Id, infPath, provider, isPresent: true, isStarted: true, problemCode: 0, hardwareIds: hardwareIds),
            MakeNode(col02Id, "amtptpdevice.inf", "Vito Plantamura", isPresent: true, isStarted: true, problemCode: 0)
        ]);

        Assert.True(result.Status.IsConnected);
        Assert.True(result.Status.IsPrecisionDriverActive);
        Assert.Equal(RecoveryState.Healthy, result.RecoveryState);
        Assert.Equal("Apple Magic Trackpad 2 (A1535)", result.Status.ModelName);
        Assert.Equal(col01Id, result.Status.InstanceId);
    }

    [Theory]
    [InlineData(false, 0u)]  // !IsStarted
    [InlineData(true, 43u)]  // CM_PROB_FAILED_POST_START
    public void ClassifyPnpNodes_Col01NotStartedOrHasProblemCode_NeedsRecovery(bool isStarted, uint problemCode)
    {
        const string col01Id = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&Col01\8&1234&0&0000";

        var result = AmtPtpController.ClassifyPnpNodes(
        [
            MakeNode(col01Id, "amtptpdevice.inf", "Vito Plantamura", isPresent: true, isStarted: isStarted, problemCode: problemCode)
        ]);

        Assert.True(result.Status.IsConnected);
        Assert.Equal(RecoveryState.NeedsRecovery, result.RecoveryState);
        Assert.Contains(col01Id, result.RestartTargetInstanceIds);
    }

    [Fact]
    public void ClassifyPnpNodes_IgnoresBluetoothSdpNodeAndNonPresentNodes()
    {
        const string sdpId = @"BTHENUM\{00001200-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324\7&1234&0&AABBCCDDEEFF";
        const string offlineCol01 = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&Col01\8&1234&0&0000";

        var result = AmtPtpController.ClassifyPnpNodes(
        [
            MakeNode(sdpId, "bth.inf", "Microsoft", isPresent: true),
            MakeNode(offlineCol01, "amtptpdevice.inf", "Vito Plantamura", isPresent: false)
        ]);

        Assert.False(result.Status.IsConnected);
        Assert.False(result.Status.IsPrecisionDriverActive);
        Assert.Equal(RecoveryState.Unknown, result.RecoveryState);
        Assert.Empty(result.RestartTargetInstanceIds);
    }

    [Theory]
    [InlineData(@"USB\VID_05AC&PID_0324&MI_01\6&1234&0&0001", "amtptpdevice.inf", "Vito Plantamura", true, RecoveryState.Healthy, "Apple Magic Trackpad (USB-C, A3120)")]
    [InlineData(@"USB\VID_05AC&PID_0265&MI_01\6&1234&0&0001", "input.inf", "Microsoft", false, RecoveryState.NeedsRecovery, "Apple Magic Trackpad 2 (A1535)")]
    public void ClassifyPnpNodes_UsbLeafNodes_ClassifiedAccurately(
        string usbId,
        string infPath,
        string provider,
        bool expectedActive,
        RecoveryState expectedRecovery,
        string expectedModel)
    {
        var result = AmtPtpController.ClassifyPnpNodes(
        [
            MakeNode(usbId, infPath, provider, isPresent: true, isStarted: true, problemCode: 0)
        ]);

        Assert.True(result.Status.IsConnected);
        Assert.Equal("USB", result.Status.Transport);
        Assert.Equal(expectedActive, result.Status.IsPrecisionDriverActive);
        Assert.Equal(expectedRecovery, result.RecoveryState);
        Assert.Equal(expectedModel, result.Status.ModelName);
        Assert.Contains(usbId, result.RestartTargetInstanceIds);
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(259, true, false)]
    [InlineData(3010, true, true)]
    [InlineData(1, false, false)]
    [InlineData(-1, false, false)]
    [InlineData(1603, false, false)]
    public void MapPnpUtilExitCode_MapsStandardAndErrorCodes(int exitCode, bool expectedSuccess, bool expectedNeedsReboot)
    {
        PnpUtilRestartResult mapped = AmtPtpController.MapPnpUtilExitCode(exitCode);
        Assert.Equal(expectedSuccess, mapped.Success);
        Assert.Equal(expectedNeedsReboot, mapped.NeedsReboot);
        Assert.Equal(exitCode, mapped.ExitCode);
    }

    [Fact]
    public async Task BluetoothRecoveryMonitor_HealthyStatus_EmitsHealthyWithoutRestart()
    {
        var controller = new FakeAmtPtpController
        {
            IsElevated = true,
            CurrentStatus = new TrackpadDeviceStatus(
                true, true, "Bluetooth", "Apple Magic Trackpad (USB-C, A3120)",
                "amtptpdevice.inf", "2026.3983.1.1000", "HID\\VID&0001004C_PID&0324&Col01", 85, "Bluetooth PnP")
        };

        using var monitor = new BluetoothRecoveryMonitor(controller, () => new AppConfig());
        RecoveryStatusEventArgs? raised = null;
        monitor.StatusUpdated += (_, e) => raised = e;

        (TrackpadDeviceStatus status, RecoveryState state) = await monitor.CheckNowAsync(allowRestart: true);

        Assert.Equal(RecoveryState.Healthy, state);
        Assert.True(status.IsPrecisionDriverActive);
        Assert.Empty(controller.RestartedInstanceIds);
        Assert.NotNull(raised);
        Assert.Equal(RecoveryState.Healthy, raised!.RecoveryState);
    }

    [Fact]
    public async Task BluetoothRecoveryMonitor_NonElevatedNeedsRecovery_DoesNotCallRestart()
    {
        const string instanceId = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&Col01\1";
        var controller = new FakeAmtPtpController
        {
            IsElevated = false,
            CurrentStatus = new TrackpadDeviceStatus(
                true, false, "Bluetooth", "Apple Magic Trackpad (USB-C, A3120)",
                "msmouse.inf", "10.0.26100.1", instanceId, null, null)
        };

        using var monitor = new BluetoothRecoveryMonitor(controller, () => new AppConfig());
        RecoveryStatusEventArgs? raised = null;
        monitor.StatusUpdated += (_, e) => raised = e;

        (_, RecoveryState state) = await monitor.CheckNowAsync(allowRestart: true);

        Assert.Equal(RecoveryState.NeedsRecovery, state);
        Assert.Empty(controller.RestartedInstanceIds);
        Assert.NotNull(raised);
        Assert.Equal(RecoveryState.NeedsRecovery, raised!.RecoveryState);
    }

    [Fact]
    public async Task BluetoothRecoveryMonitor_ElevatedNeedsRecovery_RestartsAndReportsRecoveredOrFailed()
    {
        const string instanceId = @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324&Col01\1";
        var brokenStatus = new TrackpadDeviceStatus(
            true, false, "Bluetooth", "Apple Magic Trackpad (USB-C, A3120)",
            "msmouse.inf", "10.0.26100.1", instanceId, null, null);
        var healthyStatus = new TrackpadDeviceStatus(
            true, true, "Bluetooth", "Apple Magic Trackpad (USB-C, A3120)",
            "amtptpdevice.inf", "2026.3983.1.1000", instanceId, 90, "Bluetooth PnP");

        // Case 1: allowRestart = false -> stays NeedsRecovery without restart
        var controller = new FakeAmtPtpController { IsElevated = true, CurrentStatus = brokenStatus };
        using var monitor = new BluetoothRecoveryMonitor(controller, () => new AppConfig());
        (_, RecoveryState noRestartState) = await monitor.CheckNowAsync(allowRestart: false);
        Assert.Equal(RecoveryState.NeedsRecovery, noRestartState);
        Assert.Empty(controller.RestartedInstanceIds);

        // Case 2: allowRestart = true, restart succeeds and status becomes healthy -> Recovered
        controller.EnqueueStatus(brokenStatus, healthyStatus);
        controller.RestartReturnValue = true;
        RecoveryStatusEventArgs? raised = null;
        monitor.StatusUpdated += (_, e) => raised = e;

        (TrackpadDeviceStatus afterStatus, RecoveryState recoveredState) = await monitor.CheckNowAsync(allowRestart: true);
        Assert.Equal(RecoveryState.Recovered, recoveredState);
        Assert.True(afterStatus.IsPrecisionDriverActive);
        Assert.Equal(new[] { instanceId }, controller.RestartedInstanceIds);
        Assert.Equal(RecoveryState.Recovered, raised!.RecoveryState);

        // Case 3: RestartTrackpadDevice returns false -> Failed
        controller.RestartedInstanceIds.Clear();
        controller.EnqueueStatus(brokenStatus);
        controller.RestartReturnValue = false;
        (_, RecoveryState failedState) = await monitor.CheckNowAsync(allowRestart: true);
        Assert.Equal(RecoveryState.Failed, failedState);
        Assert.Single(controller.RestartedInstanceIds);
    }

    [Fact]
    public async Task BluetoothRecoveryMonitor_AfterDispose_ThrowsObjectDisposedException()
    {
        var controller = new FakeAmtPtpController();
        var monitor = new BluetoothRecoveryMonitor(controller, () => new AppConfig());
        monitor.Dispose();
        monitor.Dispose(); // Idempotent

        await Assert.ThrowsAsync<ObjectDisposedException>(() => monitor.CheckNowAsync());
    }
}
