using System.Diagnostics;
using MacPadWin.Config;
using MacPadWin.Driver;
using MacPadWin.Models;

namespace MacPadWin.UI;

public sealed class SettingsForm : Form
{
    private readonly IConfigStore _configStore;
    private readonly IAmtPtpController _controller;
    private readonly Action<AppConfig> _onConfigSaved;
    private readonly Action? _onDeviceStatusRefreshed;

    private AppConfig _config;
    private AmtPtpSettings _driverSettings;

    // Tab 1: Gestures
    private readonly CheckBox _chkThreeFingerDrag = new() { Text = "Enable Three-Finger Drag", AutoSize = true };
    private readonly NumericUpDown _numReleaseDelay = new() { Minimum = 0, Maximum = 2000, Increment = 50, Width = 90 };
    private readonly NumericUpDown _numSensitivity = new() { Minimum = 0.20m, Maximum = 4.00m, DecimalPlaces = 2, Increment = 0.10m, Width = 90 };
    private readonly NumericUpDown _numActivationMm = new() { Minimum = 0.5m, Maximum = 8.0m, DecimalPlaces = 1, Increment = 0.2m, Width = 90 };
    private readonly CheckBox _chkAllowReposition = new() { Text = "Allow finger reposition during release delay", AutoSize = true };

    private readonly CheckBox _chkTwoFingerSwipe = new() { Text = "Enable Two-Finger Swipe (Back / Forward)", AutoSize = true };
    private readonly NumericUpDown _numSwipeThresholdMm = new() { Minimum = 6.0m, Maximum = 50.0m, DecimalPlaces = 1, Increment = 1.0m, Width = 90 };
    private readonly NumericUpDown _numSwipeCooldownMs = new() { Minimum = 100, Maximum = 2000, Increment = 50, Width = 90 };
    private readonly ComboBox _cmbSwipeMethod = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _chkInvertSwipe = new() { Text = "Invert swipe direction (Windows-style instead of macOS natural)", AutoSize = true };
    private readonly TextBox _txtSwipeProcesses = new() { Multiline = true, Height = 56, Width = 360, ScrollBars = ScrollBars.Vertical };

    private readonly CheckBox _chkSmartZoom = new() { Text = "Enable Smart Zoom (2-Finger Double-Tap -> Ctrl++ / Ctrl+0)", AutoSize = true };
    private readonly NumericUpDown _numSmartZoomGapMs = new() { Minimum = 150, Maximum = 600, Increment = 10, Width = 90 };
    private readonly NumericUpDown _numSmartZoomMoveMm = new() { Minimum = 0.5m, Maximum = 10.0m, DecimalPlaces = 1, Increment = 0.5m, Width = 90 };

    // Tab 2: Driver & Taptic
    private readonly ComboBox _cmbClickStrength = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _chkSilentClick = new() { Text = "Silent clicking (reduce haptic click acoustics)", AutoSize = true };
    private readonly CheckBox _chkPalmRejection = new() { Text = "Driver-level palm rejection (PalmRejection)", AutoSize = true };
    private readonly CheckBox _chkIgnoreNearFingers = new() { Text = "Ignore near fingers (IgnoreNearFingers)", AutoSize = true };
    private readonly CheckBox _chkIgnoreButtonFinger = new() { Text = "Ignore button finger (IgnoreButtonFinger)", AutoSize = true };
    private readonly CheckBox _chkInvertMovement = new() { Text = "Invert cursor movement (InvertMovement)", AutoSize = true };
    private readonly Button _btnTestHaptic = new() { Text = "Test Haptic Click", AutoSize = true };
    private readonly Button _btnApplyDriver = new() { Text = "Apply Driver Settings (UAC if needed)", AutoSize = true };
    private readonly Label _lblDriverFeedback = new() { AutoSize = true, MaximumSize = new Size(520, 0) };

    // Tab 3: Device & Windows PTP
    private readonly Label _lblConnValue = new() { AutoSize = true };
    private readonly Label _lblModelValue = new() { AutoSize = true };
    private readonly Label _lblTransportValue = new() { AutoSize = true };
    private readonly Label _lblDriverValue = new() { AutoSize = true };
    private readonly Label _lblBatteryValue = new() { AutoSize = true };
    private readonly Label _lblRecoveryValue = new() { AutoSize = true };
    private readonly CheckBox _chkAutoRecoverBt = new() { Text = "Auto-recover Bluetooth trackpad after sleep/resume (when elevated)", AutoSize = true };
    private readonly NumericUpDown _numBtResumeDelay = new() { Minimum = 500, Maximum = 15000, Increment = 250, Width = 90 };
    private readonly CheckBox _chkStartWithWindows = new() { Text = "Start MacPadWin with Windows", AutoSize = true };
    private readonly Button _btnRefreshStatus = new() { Text = "Refresh Status", AutoSize = true };
    private readonly Button _btnRestartDriver = new() { Text = "Restart Trackpad Driver", AutoSize = true };
    private readonly Button _btnApplyPtp = new() { Text = "Apply Recommended Windows PTP Settings", AutoSize = true };
    private readonly Button _btnRestorePtp = new() { Text = "Restore Original PTP Backup", AutoSize = true };
    private readonly Label _lblPtpFeedback = new() { AutoSize = true, MaximumSize = new Size(520, 0) };

    private readonly Button _btnSaveConfig = new() { Text = "Save & Apply", AutoSize = true };
    private readonly Button _btnClose = new() { Text = "Close", AutoSize = true };

    public SettingsForm(
        AppConfig currentConfig,
        IConfigStore configStore,
        IAmtPtpController controller,
        TrackpadDeviceStatus currentStatus,
        RecoveryState currentRecoveryState,
        Action<AppConfig> onConfigSaved,
        Action? onDeviceStatusRefreshed = null,
        Icon? appIcon = null)
    {
        _config = (currentConfig ?? throw new ArgumentNullException(nameof(currentConfig))).Sanitized();
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _onConfigSaved = onConfigSaved ?? throw new ArgumentNullException(nameof(onConfigSaved));
        _onDeviceStatusRefreshed = onDeviceStatusRefreshed;
        _driverSettings = _controller.LoadSettings();

        Text = "MacPadWin Settings";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Control.DefaultFont;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(640, 580);
        Size = new Size(680, 620);
        MaximizeBox = false;
        if (appIcon is not null)
        {
            Icon = (Icon)appIcon.Clone();
        }

        BuildLayout();
        LoadConfigIntoControls();
        LoadDriverSettingsIntoControls();
        UpdateLiveStatus(currentStatus, currentRecoveryState);
    }

    public void UpdateConfigView(AppConfig config)
    {
        _config = config.Sanitized();
        LoadConfigIntoControls();
    }

    public void UpdateLiveStatus(TrackpadDeviceStatus status, RecoveryState recoveryState)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateLiveStatus(status, recoveryState));
            return;
        }

        _lblConnValue.Text = status.IsConnected
            ? (status.IsPrecisionDriverActive ? "Connected (Precision Driver Active)" : "Connected (Fallback Driver — Recovery Needed)")
            : "Disconnected";
        _lblModelValue.Text = status.ModelName;
        _lblTransportValue.Text = status.Transport;
        _lblDriverValue.Text = string.IsNullOrWhiteSpace(status.DriverInfPath)
            ? "Unavailable"
            : $"{status.DriverInfPath} (v{status.DriverVersion})";
        _lblBatteryValue.Text = status.BatteryPercent.HasValue
            ? $"{status.BatteryPercent.Value}% ({status.BatterySource ?? "Sensor"})"
            : "Unavailable";
        _lblRecoveryValue.Text = recoveryState.ToString();
        _btnRestorePtp.Enabled = _configStore.HasPrecisionTouchPadBackup();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(10)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildGesturesTab());
        tabs.TabPages.Add(BuildDriverTab());
        tabs.TabPages.Add(BuildDeviceTab());

        var bottomBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(0, 8, 0, 0)
        };
        _btnClose.Click += (_, _) => Close();
        _btnSaveConfig.Click += (_, _) => SaveAppConfig();
        bottomBar.Controls.Add(_btnClose);
        bottomBar.Controls.Add(_btnSaveConfig);

        root.Controls.Add(tabs, 0, 0);
        root.Controls.Add(bottomBar, 0, 1);
        Controls.Add(root);
    }

    private TabPage BuildGesturesTab()
    {
        var page = new TabPage("Gestures") { AutoScroll = true, Padding = new Padding(8) };
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Top
        };

        // 3-Finger Drag
        var grpDrag = CreateGroup("Three-Finger Drag");
        var tblDrag = CreateTwoColumnGrid();
        AddFullRow(tblDrag, _chkThreeFingerDrag);
        AddLabeledRow(tblDrag, "Release delay (ms):", _numReleaseDelay);
        AddLabeledRow(tblDrag, "Drag sensitivity:", _numSensitivity);
        AddLabeledRow(tblDrag, "Activation distance (mm):", _numActivationMm);
        AddFullRow(tblDrag, _chkAllowReposition);
        grpDrag.Controls.Add(tblDrag);
        stack.Controls.Add(grpDrag);

        // 2-Finger Swipe
        var grpSwipe = CreateGroup("Two-Finger Swipe (Back / Forward)");
        var tblSwipe = CreateTwoColumnGrid();
        _cmbSwipeMethod.Items.AddRange([SwipeActionMethod.AppCommand, SwipeActionMethod.AltArrowKeys]);
        AddFullRow(tblSwipe, _chkTwoFingerSwipe);
        AddLabeledRow(tblSwipe, "Swipe threshold (mm):", _numSwipeThresholdMm);
        AddLabeledRow(tblSwipe, "Cooldown (ms):", _numSwipeCooldownMs);
        AddLabeledRow(tblSwipe, "Action method:", _cmbSwipeMethod);
        AddFullRow(tblSwipe, _chkInvertSwipe);
        AddLabeledRow(tblSwipe, "Allowed processes\n(comma-separated):", _txtSwipeProcesses);
        grpSwipe.Controls.Add(tblSwipe);
        stack.Controls.Add(grpSwipe);

        // Smart Zoom
        var grpZoom = CreateGroup("Smart Zoom (Two-Finger Double-Tap)");
        var tblZoom = CreateTwoColumnGrid();
        AddFullRow(tblZoom, _chkSmartZoom);
        var lblZoomNote = new Label
        {
            Text = "Note: When Windows 'Two-finger tap to right-click' (TwoFingerTapEnabled=1) is enabled, the first tap of a 2-finger double-tap opens a context menu unless Windows 2-finger tap is disabled.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            MaximumSize = new Size(540, 0),
            Margin = new Padding(3, 2, 3, 6)
        };
        AddFullRow(tblZoom, lblZoomNote);
        AddLabeledRow(tblZoom, "Max double-tap gap (ms):", _numSmartZoomGapMs);
        AddLabeledRow(tblZoom, "Max finger drift (mm):", _numSmartZoomMoveMm);
        grpZoom.Controls.Add(tblZoom);
        stack.Controls.Add(grpZoom);

        page.Controls.Add(stack);
        return page;
    }

    private TabPage BuildDriverTab()
    {
        var page = new TabPage("Driver & Taptic") { AutoScroll = true, Padding = new Padding(8) };
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Top
        };

        var grpTaptic = CreateGroup("AmtPtp Driver & Taptic Engine");
        var tblTaptic = CreateTwoColumnGrid();
        _cmbClickStrength.Items.AddRange([
            ClickStrengthPreset.Light,
            ClickStrengthPreset.Medium,
            ClickStrengthPreset.Firm,
            ClickStrengthPreset.Maximum,
            ClickStrengthPreset.Disabled
        ]);

        AddLabeledRow(tblTaptic, "Click strength preset:", _cmbClickStrength);
        AddFullRow(tblTaptic, _chkSilentClick);
        AddFullRow(tblTaptic, _chkPalmRejection);
        AddFullRow(tblTaptic, _chkIgnoreNearFingers);
        AddFullRow(tblTaptic, _chkIgnoreButtonFinger);
        AddFullRow(tblTaptic, _chkInvertMovement);

        var btnFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 8, 0, 4) };
        _btnTestHaptic.Click += (_, _) => TestHaptic();
        _btnApplyDriver.Click += async (_, _) => await ApplyDriverSettingsAsync();
        btnFlow.Controls.Add(_btnTestHaptic);
        btnFlow.Controls.Add(_btnApplyDriver);
        AddFullRow(tblTaptic, btnFlow);
        AddFullRow(tblTaptic, _lblDriverFeedback);

        grpTaptic.Controls.Add(tblTaptic);
        stack.Controls.Add(grpTaptic);
        page.Controls.Add(stack);
        return page;
    }

    private TabPage BuildDeviceTab()
    {
        var page = new TabPage("Device & Windows PTP") { AutoScroll = true, Padding = new Padding(8) };
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Top
        };

        var grpStatus = CreateGroup("Trackpad & Driver Status");
        var tblStatus = CreateTwoColumnGrid();
        AddLabeledRow(tblStatus, "Status:", _lblConnValue);
        AddLabeledRow(tblStatus, "Model:", _lblModelValue);
        AddLabeledRow(tblStatus, "Transport:", _lblTransportValue);
        AddLabeledRow(tblStatus, "Driver:", _lblDriverValue);
        AddLabeledRow(tblStatus, "Battery:", _lblBatteryValue);
        AddLabeledRow(tblStatus, "Recovery state:", _lblRecoveryValue);

        var statusBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 6, 0, 2) };
        _btnRefreshStatus.Click += (_, _) => RefreshDeviceStatus();
        _btnRestartDriver.Click += async (_, _) => await RestartDriverAsync();
        statusBtns.Controls.Add(_btnRefreshStatus);
        statusBtns.Controls.Add(_btnRestartDriver);
        AddFullRow(tblStatus, statusBtns);
        grpStatus.Controls.Add(tblStatus);
        stack.Controls.Add(grpStatus);

        var grpRecovery = CreateGroup("Bluetooth Sleep Recovery & Startup");
        var tblRecovery = CreateTwoColumnGrid();
        AddFullRow(tblRecovery, _chkAutoRecoverBt);
        AddLabeledRow(tblRecovery, "Resume check delay (ms):", _numBtResumeDelay);
        AddFullRow(tblRecovery, _chkStartWithWindows);
        grpRecovery.Controls.Add(tblRecovery);
        stack.Controls.Add(grpRecovery);

        var grpPtp = CreateGroup("Windows Precision Touchpad Registry (HKCU)");
        var tblPtp = CreateTwoColumnGrid();
        var lblPtpNote = new Label
        {
            Text = "Note: Windows 11 may require restarting Explorer or signing out for 3-finger / 4-finger OS swipe registry changes to take effect immediately.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            MaximumSize = new Size(540, 0),
            Margin = new Padding(3, 2, 3, 6)
        };
        AddFullRow(tblPtp, lblPtpNote);

        var ptpBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        _btnApplyPtp.Click += (_, _) => ApplyRecommendedPtp();
        _btnRestorePtp.Click += (_, _) => RestorePtpBackup();
        ptpBtns.Controls.Add(_btnApplyPtp);
        ptpBtns.Controls.Add(_btnRestorePtp);
        AddFullRow(tblPtp, ptpBtns);
        AddFullRow(tblPtp, _lblPtpFeedback);
        grpPtp.Controls.Add(tblPtp);
        stack.Controls.Add(grpPtp);

        page.Controls.Add(stack);
        return page;
    }

    private static GroupBox CreateGroup(string title) => new()
    {
        Text = title,
        AutoSize = true,
        MinimumSize = new Size(590, 0),
        Padding = new Padding(10),
        Margin = new Padding(3, 3, 3, 8)
    };

    private static TableLayoutPanel CreateTwoColumnGrid()
    {
        var tbl = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            Dock = DockStyle.Fill
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return tbl;
    }

    private static void AddFullRow(TableLayoutPanel table, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Margin = new Padding(3, 3, 3, 3);
        table.Controls.Add(control, 0, row);
        table.SetColumnSpan(control, 2);
    }

    private static void AddLabeledRow(TableLayoutPanel table, string labelText, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var lbl = new Label
        {
            Text = labelText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 10, 6)
        };
        control.Margin = new Padding(3, 3, 3, 3);
        control.Anchor = AnchorStyles.Left;
        table.Controls.Add(lbl, 0, row);
        table.Controls.Add(control, 1, row);
    }

    private void LoadConfigIntoControls()
    {
        _chkThreeFingerDrag.Checked = _config.ThreeFingerDragEnabled;
        _numReleaseDelay.Value = _config.ThreeFingerDragReleaseDelayMs;
        _numSensitivity.Value = (decimal)_config.ThreeFingerDragSensitivity;
        _numActivationMm.Value = (decimal)_config.ThreeFingerDragActivationMm;
        _chkAllowReposition.Checked = _config.ThreeFingerDragAllowReposition;

        _chkTwoFingerSwipe.Checked = _config.TwoFingerSwipeEnabled;
        _numSwipeThresholdMm.Value = (decimal)_config.TwoFingerSwipeThresholdMm;
        _numSwipeCooldownMs.Value = _config.TwoFingerSwipeCooldownMs;
        _cmbSwipeMethod.SelectedItem = _config.TwoFingerSwipeMethod;
        _chkInvertSwipe.Checked = _config.InvertTwoFingerSwipeDirection;
        _txtSwipeProcesses.Text = string.Join(", ", _config.TwoFingerSwipeProcesses);

        _chkSmartZoom.Checked = _config.SmartZoomEnabled;
        _numSmartZoomGapMs.Value = _config.SmartZoomMaxDoubleTapMs;
        _numSmartZoomMoveMm.Value = (decimal)_config.SmartZoomMaxMovementMm;

        _chkAutoRecoverBt.Checked = _config.AutoRecoverBluetooth;
        _numBtResumeDelay.Value = _config.BluetoothResumeDelayMs;
        _chkStartWithWindows.Checked = _configStore.IsAutostartEnabled();
    }

    private void LoadDriverSettingsIntoControls()
    {
        (ClickStrengthPreset preset, bool silent) = _driverSettings.ToPresetAndSilent();
        _cmbClickStrength.SelectedItem = preset;
        _chkSilentClick.Checked = silent;
        _chkPalmRejection.Checked = _driverSettings.PalmRejection != 0;
        _chkIgnoreNearFingers.Checked = _driverSettings.IgnoreNearFingers != 0;
        _chkIgnoreButtonFinger.Checked = _driverSettings.IgnoreButtonFinger != 0;
        _chkInvertMovement.Checked = _driverSettings.InvertMovement != 0;
    }

    private AmtPtpSettings BuildDriverSettingsFromControls()
    {
        ClickStrengthPreset preset = _cmbClickStrength.SelectedItem is ClickStrengthPreset p
            ? p
            : ClickStrengthPreset.Firm;
        bool silent = _chkSilentClick.Checked;

        AmtPtpSettings updated = AmtPtpSettings.WithPreset(_driverSettings, preset, silent);
        return updated with
        {
            PalmRejection = _chkPalmRejection.Checked ? 1 : 0,
            IgnoreNearFingers = _chkIgnoreNearFingers.Checked ? 1 : 0,
            IgnoreButtonFinger = _chkIgnoreButtonFinger.Checked ? 1 : 0,
            InvertMovement = _chkInvertMovement.Checked ? 1 : 0,
            AllowNonAdminAccess = 1
        };
    }

    private void SaveAppConfig()
    {
        List<string> processes = _txtSwipeProcesses.Text
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var updated = (_config with
        {
            ThreeFingerDragEnabled = _chkThreeFingerDrag.Checked,
            ThreeFingerDragReleaseDelayMs = (int)_numReleaseDelay.Value,
            ThreeFingerDragSensitivity = (double)_numSensitivity.Value,
            ThreeFingerDragActivationMm = (double)_numActivationMm.Value,
            ThreeFingerDragAllowReposition = _chkAllowReposition.Checked,
            TwoFingerSwipeEnabled = _chkTwoFingerSwipe.Checked,
            TwoFingerSwipeThresholdMm = (double)_numSwipeThresholdMm.Value,
            TwoFingerSwipeCooldownMs = (int)_numSwipeCooldownMs.Value,
            TwoFingerSwipeMethod = _cmbSwipeMethod.SelectedItem is SwipeActionMethod m ? m : SwipeActionMethod.AppCommand,
            InvertTwoFingerSwipeDirection = _chkInvertSwipe.Checked,
            TwoFingerSwipeProcesses = processes,
            SmartZoomEnabled = _chkSmartZoom.Checked,
            SmartZoomMaxDoubleTapMs = (int)_numSmartZoomGapMs.Value,
            SmartZoomMaxMovementMm = (double)_numSmartZoomMoveMm.Value,
            AutoRecoverBluetooth = _chkAutoRecoverBt.Checked,
            BluetoothResumeDelayMs = (int)_numBtResumeDelay.Value,
            StartWithWindows = _chkStartWithWindows.Checked
        }).Sanitized();

        try
        {
            _configStore.SetAutostart(_chkStartWithWindows.Checked);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to update autostart: {ex.Message}");
        }

        _config = updated;
        _configStore.Save(updated);
        _onConfigSaved(updated);
        _lblPtpFeedback.Text = "Gesture and recovery settings saved.";
    }

    private void TestHaptic()
    {
        AmtPtpSettings candidate = BuildDriverSettingsFromControls();
        int feedback = candidate.ButtonDisabled != 0 || candidate.FeedbackClick == 0
            ? 0x060617
            : candidate.FeedbackClick;

        bool ok = _controller.TryActuateHaptic(feedback);
        _lblDriverFeedback.Text = ok
            ? "Haptic test click actuated."
            : "Haptic actuation unavailable (connect Apple Magic Trackpad with AmtPtp driver and AllowNonAdminAccess=1).";
    }

    private async Task ApplyDriverSettingsAsync()
    {
        _btnApplyDriver.Enabled = false;
        _lblDriverFeedback.Text = "Applying driver settings...";
        try
        {
            AmtPtpSettings settings = BuildDriverSettingsFromControls();
            bool ok = await _controller.ApplySettingsAsync(settings);
            if (ok)
            {
                _driverSettings = _controller.LoadSettings();
                LoadDriverSettingsIntoControls();
                _lblDriverFeedback.Text = "Driver settings applied and reloaded.";
            }
            else
            {
                _lblDriverFeedback.Text = "Driver settings were not applied (elevation cancelled or driver unavailable).";
            }
        }
        finally
        {
            _btnApplyDriver.Enabled = true;
        }
    }

    private void RefreshDeviceStatus()
    {
        TrackpadDeviceStatus status = _controller.GetStatus();
        RecoveryState state = !status.IsConnected
            ? RecoveryState.Unknown
            : status.IsPrecisionDriverActive
                ? RecoveryState.Healthy
                : RecoveryState.NeedsRecovery;
        UpdateLiveStatus(status, state);
        _onDeviceStatusRefreshed?.Invoke();
    }

    private async Task RestartDriverAsync()
    {
        _btnRestartDriver.Enabled = false;
        _lblPtpFeedback.Text = "Restarting trackpad PnP device...";
        try
        {
            bool ok;
            if (_controller is AmtPtpController concrete)
            {
                ok = await concrete.RequestElevatedRestartAsync();
            }
            else
            {
                TrackpadDeviceStatus current = _controller.GetStatus();
                ok = _controller.RestartTrackpadDevice(current.InstanceId);
            }

            await Task.Delay(800);
            RefreshDeviceStatus();
            _lblPtpFeedback.Text = ok
                ? "Trackpad device restarted."
                : "Unable to restart trackpad device (elevation cancelled or no matching device).";
        }
        finally
        {
            _btnRestartDriver.Enabled = true;
        }
    }

    private void ApplyRecommendedPtp()
    {
        try
        {
            _configStore.SetupPrecisionTouchPadDefaults();
            _btnRestorePtp.Enabled = _configStore.HasPrecisionTouchPadBackup();
            _lblPtpFeedback.Text = "Recommended Windows PTP settings applied. Restart Explorer or sign out if 3/4-finger OS swipes do not update immediately.";
        }
        catch (Exception ex)
        {
            _lblPtpFeedback.Text = $"Failed to apply PTP settings: {ex.Message}";
        }
    }

    private void RestorePtpBackup()
    {
        try
        {
            bool restored = _configStore.RestorePrecisionTouchPadBackup();
            _lblPtpFeedback.Text = restored
                ? "Original Windows PTP settings restored from backup."
                : "No PTP backup file found to restore.";
        }
        catch (Exception ex)
        {
            _lblPtpFeedback.Text = $"Failed to restore PTP backup: {ex.Message}";
        }
    }
}
