using System.Diagnostics;
using MacPadWin.Models;
using Microsoft.Win32;

namespace MacPadWin.Driver;

public sealed class RecoveryStatusEventArgs : EventArgs
{
    public RecoveryStatusEventArgs(TrackpadDeviceStatus status, RecoveryState recoveryState)
    {
        Status = status;
        RecoveryState = recoveryState;
    }

    public TrackpadDeviceStatus Status { get; }

    public RecoveryState RecoveryState { get; }
}

public sealed class BluetoothRecoveryMonitor : IDisposable
{
    private readonly IAmtPtpController _controller;
    private readonly Func<AppConfig> _getConfig;
    private readonly object _sync = new();
    private CancellationTokenSource? _resumeCts;
    private bool _disposed;

    public event EventHandler<RecoveryStatusEventArgs>? StatusUpdated;

    public BluetoothRecoveryMonitor(IAmtPtpController controller, Func<AppConfig> getConfig)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _getConfig = getConfig ?? throw new ArgumentNullException(nameof(getConfig));

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public async Task<(TrackpadDeviceStatus Status, RecoveryState RecoveryState)> CheckNowAsync(
        bool allowRestart = false,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(BluetoothRecoveryMonitor));
        }

        TrackpadDeviceStatus status;
        RecoveryState recoveryState;
        IReadOnlyList<string> restartTargets;

        if (_controller is AmtPtpController concrete)
        {
            PnpClassificationResult classification = concrete.GetClassification();
            status = _controller.GetStatus();
            recoveryState = classification.RecoveryState;
            restartTargets = classification.RestartTargetInstanceIds;
        }
        else
        {
            status = _controller.GetStatus();
            recoveryState = !status.IsConnected
                ? RecoveryState.Unknown
                : status.IsPrecisionDriverActive
                    ? RecoveryState.Healthy
                    : RecoveryState.NeedsRecovery;
            restartTargets = string.IsNullOrWhiteSpace(status.InstanceId) ? [] : [status.InstanceId];
        }

        if (recoveryState == RecoveryState.NeedsRecovery && allowRestart && _controller.IsElevated && restartTargets.Count > 0)
        {
            bool restarted = true;
            foreach (string id in restartTargets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_controller.RestartTrackpadDevice(id))
                {
                    restarted = false;
                }
            }

            if (restarted)
            {
                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                status = _controller.GetStatus();
                recoveryState = status.IsConnected && status.IsPrecisionDriverActive
                    ? RecoveryState.Recovered
                    : RecoveryState.Failed;
            }
            else
            {
                recoveryState = RecoveryState.Failed;
            }
        }

        StatusUpdated?.Invoke(this, new RecoveryStatusEventArgs(status, recoveryState));
        return (status, recoveryState);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_disposed || e.Mode != PowerModes.Resume)
        {
            return;
        }

        AppConfig config = _getConfig().Sanitized();
        CancellationTokenSource nextCts = new();
        CancellationTokenSource? previousCts;

        lock (_sync)
        {
            if (_disposed)
            {
                nextCts.Dispose();
                return;
            }

            previousCts = _resumeCts;
            _resumeCts = nextCts;
        }

        previousCts?.Cancel();
        previousCts?.Dispose();

        _ = RunDelayedResumeCheckAsync(config.BluetoothResumeDelayMs, config.AutoRecoverBluetooth, nextCts.Token);
    }

    private async Task RunDelayedResumeCheckAsync(int delayMs, bool autoRecover, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Math.Clamp(delayMs, 500, 15000), cancellationToken).ConfigureAwait(false);
            await CheckNowAsync(allowRestart: autoRecover, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer resume event or disposal
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Bluetooth resume check failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _resumeCts;
            _resumeCts = null;
        }

        cts?.Cancel();
        cts?.Dispose();
    }
}
