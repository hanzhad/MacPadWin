using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using MacPadWin.Config;
using MacPadWin.Driver;
using MacPadWin.Gestures;
using MacPadWin.Input;
using MacPadWin.Interop;
using MacPadWin.Models;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace MacPadWin.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    public const string ExitSignalEventName = @"Local\MacPadWin_ExitSignal";
    private const string EmbeddedIconResourceName = "MacPadWin.Assets.AppIcon.ico";
    private const int DragTickIntervalMs = 50;
    private const int StuckFrameWatchdogMs = 1500;
    private const int BatteryRefreshIntervalMs = 60_000;
    private const int MaxTooltipLength = 63;

    private readonly IConfigStore _configStore;
    private readonly IAmtPtpController _controller;
    private readonly RawInputPtpSource _inputSource;
    private readonly GestureCoordinator _coordinator;
    private readonly BluetoothRecoveryMonitor _recoveryMonitor;

    private readonly Control _uiMarshalControl;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _baseIcon;
    private Icon? _dynamicTrayIcon;

    private readonly ContextMenuStrip _contextMenu;
    private readonly ToolStripMenuItem _statusMenuItem;
    private readonly ToolStripMenuItem _threeFingerDragItem;
    private readonly ToolStripMenuItem _twoFingerSwipeItem;
    private readonly ToolStripMenuItem _smartZoomItem;
    private readonly ToolStripMenuItem _startWithWindowsItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _restartDriverItem;
    private readonly ToolStripMenuItem _exitItem;

    private readonly Timer _dragTickTimer;
    private readonly Timer _batteryRefreshTimer;
    private readonly EventWaitHandle _exitSignalHandle;
    private readonly RegisteredWaitHandle _exitSignalWait;

    private AppConfig _config;
    private TrackpadDeviceStatus _currentStatus;
    private RecoveryState _currentRecoveryState = RecoveryState.Unknown;
    private SettingsForm? _settingsForm;
    private long _lastFrameTickMs;
    private int _isShuttingDown;
    private bool _disposed;

    public TrayApplicationContext(
        IConfigStore configStore,
        IAmtPtpController controller,
        IInputInjector injector,
        RawInputPtpSource inputSource)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        ArgumentNullException.ThrowIfNull(injector);
        _inputSource = inputSource ?? throw new ArgumentNullException(nameof(inputSource));

        _uiMarshalControl = new Control();
        _ = _uiMarshalControl.Handle;

        _config = _configStore.Load().Sanitized();
        _coordinator = new GestureCoordinator(_config, injector);
        _recoveryMonitor = new BluetoothRecoveryMonitor(_controller, () => _config);
        _currentStatus = _controller.GetStatus();
        _currentRecoveryState = InferRecoveryState(_currentStatus);

        _baseIcon = LoadEmbeddedIcon();

        _statusMenuItem = new ToolStripMenuItem("Trackpad: Checking...") { Enabled = false };
        _threeFingerDragItem = new ToolStripMenuItem("Three-Finger Drag") { Checked = _config.ThreeFingerDragEnabled };
        _twoFingerSwipeItem = new ToolStripMenuItem("Two-Finger Swipe (Back/Forward)") { Checked = _config.TwoFingerSwipeEnabled };
        _smartZoomItem = new ToolStripMenuItem("Smart Zoom (2-Finger Double-Tap)") { Checked = _config.SmartZoomEnabled };
        _startWithWindowsItem = new ToolStripMenuItem("Start with Windows") { Checked = _configStore.IsAutostartEnabled() };
        _settingsItem = new ToolStripMenuItem("Settings...");
        _restartDriverItem = new ToolStripMenuItem("Restart Trackpad Driver (Admin)...");
        _exitItem = new ToolStripMenuItem("Exit");

        _threeFingerDragItem.Click += (_, _) => ToggleThreeFingerDrag();
        _twoFingerSwipeItem.Click += (_, _) => ToggleTwoFingerSwipe();
        _smartZoomItem.Click += (_, _) => ToggleSmartZoom();
        _startWithWindowsItem.Click += (_, _) => ToggleStartWithWindows();
        _settingsItem.Click += (_, _) => ShowSettings();
        _restartDriverItem.Click += async (_, _) => await RestartTrackpadDriverAsync();
        _exitItem.Click += (_, _) => ShutdownCleanly();

        _contextMenu = new ContextMenuStrip();
        _contextMenu.Items.AddRange(
        [
            _statusMenuItem,
            new ToolStripSeparator(),
            _threeFingerDragItem,
            _twoFingerSwipeItem,
            _smartZoomItem,
            new ToolStripSeparator(),
            _startWithWindowsItem,
            _settingsItem,
            _restartDriverItem,
            new ToolStripSeparator(),
            _exitItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _baseIcon,
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ShowSettings();

        _dragTickTimer = new Timer { Interval = DragTickIntervalMs, Enabled = false };
        _dragTickTimer.Tick += OnDragTick;

        _batteryRefreshTimer = new Timer { Interval = BatteryRefreshIntervalMs, Enabled = true };
        _batteryRefreshTimer.Tick += (_, _) => RefreshStatusAndBattery();

        _exitSignalHandle = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, ExitSignalEventName);
        _exitSignalWait = ThreadPool.RegisterWaitForSingleObject(
            _exitSignalHandle,
            static (state, _) =>
            {
                if (state is TrayApplicationContext ctx)
                {
                    ctx.InvokeOnUiThread(ctx.ShutdownCleanly);
                }
            },
            this,
            Timeout.Infinite,
            executeOnlyOnce: true);

        _inputSource.FrameReceived += OnFrameReceived;
        _inputSource.CloseRequested += OnInputSourceCloseRequested;
        _recoveryMonitor.StatusUpdated += OnRecoveryStatusUpdated;
        Application.ApplicationExit += OnApplicationExit;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.SessionEnding += OnSessionEnding;

        UpdateStatusUi(_currentStatus, _currentRecoveryState);

        try
        {
            _inputSource.Start();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"RawInput startup failed: {ex.Message}");
            _notifyIcon.ShowBalloonTip(
                4000,
                "MacPadWin",
                $"RawInput registration warning: {ex.Message}",
                ToolTipIcon.Warning);
        }

        _ = CheckStatusAsync();
    }

    private void OnFrameReceived(object? sender, TouchFrame frame)
    {
        if (_disposed || Volatile.Read(ref _isShuttingDown) != 0)
        {
            return;
        }

        Volatile.Write(ref _lastFrameTickMs, Environment.TickCount64);
        _coordinator.ProcessFrame(frame);

        if (_coordinator.IsThreeFingerDragActiveOrHeld && !_dragTickTimer.Enabled)
        {
            _dragTickTimer.Start();
        }
    }

    private void OnDragTick(object? sender, EventArgs e)
    {
        if (_disposed || Volatile.Read(ref _isShuttingDown) != 0)
        {
            _dragTickTimer.Stop();
            return;
        }

        long nowMs = Environment.TickCount64;
        _coordinator.Tick(nowMs);

        long lastFrameMs = Volatile.Read(ref _lastFrameTickMs);
        if (_coordinator.IsThreeFingerDragActiveOrHeld && lastFrameMs > 0 && nowMs - lastFrameMs >= StuckFrameWatchdogMs)
        {
            Trace.TraceWarning("Three-finger drag frame watchdog expired; forcing safety mouse-up.");
            _coordinator.Reset();
        }

        if (!_coordinator.IsThreeFingerDragActiveOrHeld)
        {
            _dragTickTimer.Stop();
        }
    }

    private void OnInputSourceCloseRequested(object? sender, EventArgs e) =>
        InvokeOnUiThread(ShutdownCleanly);

    private void OnRecoveryStatusUpdated(object? sender, RecoveryStatusEventArgs e) =>
        InvokeOnUiThread(() =>
        {
            RecoveryState previous = _currentRecoveryState;
            UpdateStatusUi(e.Status, e.RecoveryState);

            if (e.RecoveryState == RecoveryState.NeedsRecovery && previous != RecoveryState.NeedsRecovery)
            {
                _notifyIcon.ShowBalloonTip(
                    4000,
                    "MacPadWin — Recovery Needed",
                    "Apple Magic Trackpad is using a fallback driver. Click 'Restart Trackpad Driver (Admin)...' in the tray menu.",
                    ToolTipIcon.Warning);
            }
            else if (e.RecoveryState == RecoveryState.Recovered && previous != RecoveryState.Recovered)
            {
                _notifyIcon.ShowBalloonTip(
                    3000,
                    "MacPadWin",
                    "Bluetooth trackpad driver recovered.",
                    ToolTipIcon.Info);
            }
        });

    private void OnApplicationExit(object? sender, EventArgs e) => SafeResetGestures();

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or
            SessionSwitchReason.ConsoleDisconnect or
            SessionSwitchReason.RemoteDisconnect)
        {
            InvokeOnUiThread(SafeResetGestures);
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) =>
        SafeResetGestures();

    private void SafeResetGestures()
    {
        try
        {
            _coordinator.Reset();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"SafeResetGestures failed: {ex.Message}");
        }
    }

    private void ToggleThreeFingerDrag()
    {
        bool next = !_config.ThreeFingerDragEnabled;
        if (!next)
        {
            SafeResetGestures();
        }

        ApplyConfigUpdate(_config with { ThreeFingerDragEnabled = next });
    }

    private void ToggleTwoFingerSwipe() =>
        ApplyConfigUpdate(_config with { TwoFingerSwipeEnabled = !_config.TwoFingerSwipeEnabled });

    private void ToggleSmartZoom() =>
        ApplyConfigUpdate(_config with { SmartZoomEnabled = !_config.SmartZoomEnabled });

    private void ToggleStartWithWindows()
    {
        bool next = !_configStore.IsAutostartEnabled();
        try
        {
            _configStore.SetAutostart(next);
            ApplyConfigUpdate(_config with { StartWithWindows = next });
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to toggle Start with Windows: {ex.Message}");
        }
    }

    private void ApplyConfigUpdate(AppConfig updated)
    {
        AppConfig sanitized = updated.Sanitized();
        _config = sanitized;
        _coordinator.UpdateConfig(sanitized);
        _configStore.Save(sanitized);
        SyncMenuChecks();
        _settingsForm?.UpdateConfigView(sanitized);
    }

    private void SyncMenuChecks()
    {
        _threeFingerDragItem.Checked = _config.ThreeFingerDragEnabled;
        _twoFingerSwipeItem.Checked = _config.TwoFingerSwipeEnabled;
        _smartZoomItem.Checked = _config.SmartZoomEnabled;
        _startWithWindowsItem.Checked = _configStore.IsAutostartEnabled();
    }

    private void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.UpdateConfigView(_config);
            _settingsForm.UpdateLiveStatus(_currentStatus, _currentRecoveryState);
            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }
            _settingsForm.Show();
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(
            _config,
            _configStore,
            _controller,
            _currentStatus,
            _currentRecoveryState,
            updated =>
            {
                _config = updated.Sanitized();
                _coordinator.UpdateConfig(_config);
                SyncMenuChecks();
            },
            RefreshStatusAndBattery,
            _baseIcon);

        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    private async Task RestartTrackpadDriverAsync()
    {
        _restartDriverItem.Enabled = false;
        try
        {
            bool ok;
            if (_controller is AmtPtpController concrete)
            {
                ok = await concrete.RequestElevatedRestartAsync();
            }
            else
            {
                ok = _controller.RestartTrackpadDevice(_currentStatus.InstanceId);
            }

            await Task.Delay(800);
            await CheckStatusAsync();

            if (!ok)
            {
                _notifyIcon.ShowBalloonTip(
                    3000,
                    "MacPadWin",
                    "Trackpad driver restart was cancelled or no matching device was found.",
                    ToolTipIcon.Info);
            }
        }
        finally
        {
            if (!_disposed)
            {
                _restartDriverItem.Enabled = true;
            }
        }
    }

    private void RefreshStatusAndBattery()
    {
        if (_disposed || Volatile.Read(ref _isShuttingDown) != 0)
        {
            return;
        }

        TrackpadDeviceStatus status = _controller.GetStatus();
        RecoveryState recovery = InferRecoveryState(status);
        if (!status.IsConnected && _coordinator.IsButtonHeld)
        {
            SafeResetGestures();
        }

        UpdateStatusUi(status, recovery);
    }

    private async Task CheckStatusAsync()
    {
        try
        {
            await _recoveryMonitor.CheckNowAsync(allowRestart: false);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Initial status check failed: {ex.Message}");
        }
    }

    private void UpdateStatusUi(TrackpadDeviceStatus status, RecoveryState recoveryState)
    {
        _currentStatus = status;
        _currentRecoveryState = recoveryState;

        string batteryPart = status.BatteryPercent.HasValue ? $"{status.BatteryPercent.Value}%" : "N/A";

        string menuText = !status.IsConnected
            ? "Trackpad: Disconnected"
            : recoveryState == RecoveryState.NeedsRecovery
                ? $"Trackpad: Recovery Needed ({status.Transport})"
                : $"Trackpad: {status.Transport} | Battery: {batteryPart}";
        _statusMenuItem.Text = menuText;

        string tooltip = !status.IsConnected
            ? "MacPadWin — Trackpad Disconnected"
            : recoveryState == RecoveryState.NeedsRecovery
                ? "MacPadWin — Driver Recovery Needed"
                : status.BatteryPercent.HasValue
                    ? $"MacPadWin — Active | Battery: {status.BatteryPercent.Value}%"
                    : $"MacPadWin — Active ({status.Transport})";

        _notifyIcon.Text = TruncateTooltip(tooltip);
        _restartDriverItem.Text = recoveryState == RecoveryState.NeedsRecovery
            ? "Restart Trackpad Driver (Recommended)..."
            : "Restart Trackpad Driver (Admin)...";

        UpdateDynamicTrayIcon(status, recoveryState);
        _settingsForm?.UpdateLiveStatus(status, recoveryState);
    }

    private void UpdateDynamicTrayIcon(TrackpadDeviceStatus status, RecoveryState recoveryState)
    {
        try
        {
            using Bitmap baseBmp = _baseIcon.ToBitmap();
            using var canvas = new Bitmap(baseBmp.Width, baseBmp.Height);
            using (Graphics g = Graphics.FromImage(canvas))
            {
                g.DrawImage(baseBmp, 0, 0, canvas.Width, canvas.Height);

                if (recoveryState == RecoveryState.NeedsRecovery || !status.IsConnected)
                {
                    Color badgeColor = recoveryState == RecoveryState.NeedsRecovery
                        ? Color.FromArgb(230, 140, 0)
                        : Color.FromArgb(140, 140, 140);
                    int dotSize = Math.Max(6, canvas.Width / 3);
                    using var brush = new SolidBrush(badgeColor);
                    using var border = new Pen(Color.White, 1.5f);
                    var rect = new Rectangle(canvas.Width - dotSize - 1, canvas.Height - dotSize - 1, dotSize, dotSize);
                    g.FillEllipse(brush, rect);
                    g.DrawEllipse(border, rect);
                }
                else if (status.BatteryPercent.HasValue)
                {
                    Color barColor = status.BatteryPercent.Value <= 15
                        ? Color.FromArgb(220, 50, 50)
                        : Color.FromArgb(46, 204, 113);
                    int barHeight = Math.Max(3, canvas.Height / 7);
                    int barWidth = (int)Math.Round((canvas.Width - 2) * (status.BatteryPercent.Value / 100.0));
                    using var bgBrush = new SolidBrush(Color.FromArgb(180, 30, 30, 30));
                    using var fgBrush = new SolidBrush(barColor);
                    g.FillRectangle(bgBrush, 1, canvas.Height - barHeight - 1, canvas.Width - 2, barHeight);
                    if (barWidth > 0)
                    {
                        g.FillRectangle(fgBrush, 1, canvas.Height - barHeight - 1, barWidth, barHeight);
                    }
                }
            }

            IntPtr hIcon = canvas.GetHicon();
            Icon cloned;
            try
            {
                using Icon temp = Icon.FromHandle(hIcon);
                cloned = (Icon)temp.Clone();
            }
            finally
            {
                _ = DestroyIcon(hIcon);
            }

            Icon? previous = _dynamicTrayIcon;
            _dynamicTrayIcon = cloned;
            _notifyIcon.Icon = cloned;
            previous?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Dynamic tray icon update failed: {ex.Message}");
            _notifyIcon.Icon = _baseIcon;
        }
    }

    private static string TruncateTooltip(string text) =>
        text.Length <= MaxTooltipLength ? text : text[..(MaxTooltipLength - 3)] + "...";

    private static RecoveryState InferRecoveryState(TrackpadDeviceStatus status) =>
        !status.IsConnected
            ? RecoveryState.Unknown
            : status.IsPrecisionDriverActive
                ? RecoveryState.Healthy
                : RecoveryState.NeedsRecovery;

    private static Icon LoadEmbeddedIcon()
    {
        Assembly asm = typeof(TrayApplicationContext).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(EmbeddedIconResourceName);
        if (stream is not null)
        {
            return new Icon(stream);
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    private void InvokeOnUiThread(Action action)
    {
        if (_disposed || !_uiMarshalControl.IsHandleCreated)
        {
            return;
        }

        try
        {
            if (_uiMarshalControl.InvokeRequired)
            {
                _uiMarshalControl.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch (ObjectDisposedException)
        {
            // Ignore during teardown
        }
        catch (InvalidOperationException)
        {
            // Handle not created / shutting down
        }
    }

    public void ShutdownCleanly()
    {
        if (Interlocked.Exchange(ref _isShuttingDown, 1) != 0)
        {
            return;
        }

        _dragTickTimer.Stop();
        _batteryRefreshTimer.Stop();
        SafeResetGestures();

        try
        {
            _inputSource.Stop();
        }
        catch
        {
            // Best-effort
        }

        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Close();
        }

        _notifyIcon.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            base.Dispose(disposing);
            return;
        }

        _disposed = true;

        if (disposing)
        {
            Application.ApplicationExit -= OnApplicationExit;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _recoveryMonitor.StatusUpdated -= OnRecoveryStatusUpdated;
            _inputSource.FrameReceived -= OnFrameReceived;
            _inputSource.CloseRequested -= OnInputSourceCloseRequested;

            SafeResetGestures();

            _dragTickTimer.Dispose();
            _batteryRefreshTimer.Dispose();
            _exitSignalWait.Unregister(null);
            _exitSignalHandle.Dispose();
            _recoveryMonitor.Dispose();
            _inputSource.Dispose();

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _contextMenu.Dispose();
            _dynamicTrayIcon?.Dispose();
            _baseIcon.Dispose();
            _uiMarshalControl.Dispose();
        }

        base.Dispose(disposing);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
