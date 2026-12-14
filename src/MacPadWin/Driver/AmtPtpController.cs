using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MacPadWin.Models;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MacPadWin.Driver;

public sealed class AmtPtpController : IAmtPtpController
{
    private const string BtServiceKeyPath = @"SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter";
    private const string BtParametersSubKeyPath = @"SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter\Parameters";
    private const string UsbServiceKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm";
    private const string UsbParametersSubKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm\Parameters";

    private const string BtControlDevicePath = @"\\.\AmtPtpControlDeviceUm";
    private const string BtHapticDevicePath = @"\\.\AmtPtpHapticDeviceUm";
    private const string UsbPipeName = "AmtPtpControlPanelUsbUmInterface";
    private const int UsbPipeTimeoutMs = 150;

    private const uint IoctlPtpFilterReloadSettings = 0x00222000;
    private const uint IoctlPtpFilterGetBattery = 0x00222004;
    private const uint IoctlPtpFilterActuate = 0x0022A008;

    private const byte UsbCmdReloadSettings = 0x00;
    private const byte UsbCmdGetBatteryLevel = 0x01;
    private const byte UsbCmdActuate = 0x02;
    private const byte UsbStatusOk = 0x00;

    private const uint CrSuccess = 0x00000000;
    private const uint CrBufferSmall = 0x0000001A;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const uint CmLocateDevNodeNormal = 0x00000000;
    private const uint DnStarted = 0x00000008;

    private const uint DevPropTypeByte = 0x00000003;
    private const uint DevPropTypeInt32 = 0x00000006;
    private const uint DevPropTypeUInt32 = 0x00000007;
    private const uint DevPropTypeString = 0x00000012;
    private const uint DevPropTypeStringList = 0x00002012;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    private const int ErrorInvalidFunction = 1;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorNotReady = 21;
    private const int ErrorBadCommand = 22;
    private const int ErrorGenFailure = 31;
    private const int ErrorInvalidState = 5023;
    private const int ErrorCancelled = 1223;

    private static readonly DEVPROPKEY DevPkeyDeviceDriverVersion = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 3);
    private static readonly DEVPROPKEY DevPkeyDeviceDriverInfPath = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 5);
    private static readonly DEVPROPKEY DevPkeyDeviceDriverProvider = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 9);
    private static readonly DEVPROPKEY DevPkeyDeviceHardwareIds = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 3);
    private static readonly DEVPROPKEY DevPkeyDeviceCompatibleIds = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 4);

    private static readonly DEVPROPKEY PkeyDevicesBatteryLife = new(new Guid("49cd1f76-5626-4b17-a4e8-18b4aa1a2213"), 10);
    private static readonly DEVPROPKEY AmtBatteryPercentKey = new(new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private long _lastHapticTickMs;

    public bool IsElevated
    {
        get
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public TrackpadDeviceStatus GetStatus()
    {
        IReadOnlyList<PnpNodeInfo> nodes = EnumerateMatchingPnpNodes();
        PnpClassificationResult classification = ClassifyPnpNodes(nodes);

        if (!classification.Status.IsConnected)
        {
            return classification.Status;
        }

        int? battery = GetBatteryLevelCore(classification.Status.Transport, nodes, out string? batterySource);
        return classification.Status with
        {
            BatteryPercent = battery,
            BatterySource = batterySource
        };
    }

    internal PnpClassificationResult GetClassification()
    {
        IReadOnlyList<PnpNodeInfo> nodes = EnumerateMatchingPnpNodes();
        return ClassifyPnpNodes(nodes);
    }

    public int? GetBatteryLevel(out string? source)
    {
        IReadOnlyList<PnpNodeInfo> nodes = EnumerateMatchingPnpNodes();
        PnpClassificationResult classification = ClassifyPnpNodes(nodes);
        return GetBatteryLevelCore(classification.Status.Transport, nodes, out source);
    }

    public AmtPtpSettings LoadSettings()
    {
        using RegistryKey? btKey = Registry.LocalMachine.OpenSubKey(BtParametersSubKeyPath, writable: false);
        using RegistryKey? usbKey = Registry.LocalMachine.OpenSubKey(UsbParametersSubKeyPath, writable: false);

        var defaults = new AmtPtpSettings();
        return new AmtPtpSettings
        {
            ButtonDisabled = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.ButtonDisabled), defaults.ButtonDisabled),
            FeedbackClick = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.FeedbackClick), defaults.FeedbackClick),
            FeedbackRelease = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.FeedbackRelease), defaults.FeedbackRelease),
            StopPressure = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.StopPressure), defaults.StopPressure),
            StopSize = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.StopSize), defaults.StopSize),
            IgnoreButtonFinger = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.IgnoreButtonFinger), defaults.IgnoreButtonFinger),
            IgnoreNearFingers = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.IgnoreNearFingers), defaults.IgnoreNearFingers),
            PalmRejection = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.PalmRejection), defaults.PalmRejection),
            InvertMovement = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.InvertMovement), defaults.InvertMovement),
            AllowNonAdminAccess = ReadDword(btKey, usbKey, nameof(AmtPtpSettings.AllowNonAdminAccess), defaults.AllowNonAdminAccess)
        };
    }

    public async Task<bool> ApplySettingsAsync(AmtPtpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (IsElevated)
        {
            return ApplySettingsElevated(settings);
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"macpadwin-driver-{Guid.NewGuid():N}.json");
        try
        {
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, Encoding.UTF8).ConfigureAwait(false);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--apply-driver-settings \"{tempPath}\"",
                UseShellExecute = true,
                Verb = "runas"
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Elevated driver settings application failed: {ex.Message}");
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    public bool ApplySettingsElevated(AmtPtpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            WriteParametersIfServiceExists(BtServiceKeyPath, BtParametersSubKeyPath, settings);
            WriteParametersIfServiceExists(UsbServiceKeyPath, UsbParametersSubKeyPath, settings);

            bool btReloaded = TryReloadBluetoothSettings();
            bool usbReloaded = TrySendUsbPipeCommand([UsbCmdReloadSettings], out _);

            return btReloaded || usbReloaded;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"ApplySettingsElevated failed: {ex.Message}");
            return false;
        }
    }

    public bool TryActuateHaptic(int feedbackClick)
    {
        long nowMs = Environment.TickCount64;
        if (nowMs - Volatile.Read(ref _lastHapticTickMs) < 20)
        {
            return false;
        }

        Volatile.Write(ref _lastHapticTickMs, nowMs);

        if (TryActuateBluetoothHaptic(feedbackClick))
        {
            return true;
        }

        byte b0 = (byte)(feedbackClick & 0xFF);
        byte b1 = (byte)((feedbackClick >> 8) & 0xFF);
        byte b2 = (byte)((feedbackClick >> 16) & 0xFF);
        return TrySendUsbPipeCommand([UsbCmdActuate, b0, b1, b2], out _);
    }

    public bool RestartTrackpadDevice(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return false;
        }

        return ExecutePnpUtilRestart(instanceId).Success;
    }

    public bool RestartActiveTrackpadNodes()
    {
        PnpClassificationResult classification = GetClassification();
        if (classification.RestartTargetInstanceIds.Count == 0)
        {
            return false;
        }

        bool allOk = true;
        foreach (string id in classification.RestartTargetInstanceIds)
        {
            if (!RestartTrackpadDevice(id))
            {
                allOk = false;
            }
        }

        return allOk;
    }

    public async Task<bool> RequestElevatedRestartAsync()
    {
        if (IsElevated)
        {
            return RestartActiveTrackpadNodes();
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--restart-trackpad",
                UseShellExecute = true,
                Verb = "runas"
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Elevated trackpad restart failed: {ex.Message}");
            return false;
        }
    }

    internal static PnpUtilRestartResult MapPnpUtilExitCode(int exitCode) => exitCode switch
    {
        0 => new PnpUtilRestartResult(Success: true, NeedsReboot: false, ExitCode: 0),
        259 => new PnpUtilRestartResult(Success: true, NeedsReboot: false, ExitCode: 259),
        3010 => new PnpUtilRestartResult(Success: true, NeedsReboot: true, ExitCode: 3010),
        _ => new PnpUtilRestartResult(Success: false, NeedsReboot: false, ExitCode: exitCode)
    };

    internal static PnpClassificationResult ClassifyPnpNodes(IEnumerable<PnpNodeInfo> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var presentMatched = new List<PnpNodeInfo>();
        foreach (PnpNodeInfo node in nodes)
        {
            if (!node.IsPresent || !IsTrackpadInstanceId(node.InstanceId))
            {
                continue;
            }

            presentMatched.Add(node);
        }

        if (presentMatched.Count == 0)
        {
            return new PnpClassificationResult(
                new TrackpadDeviceStatus(
                    IsConnected: false,
                    IsPrecisionDriverActive: false,
                    Transport: "Disconnected",
                    ModelName: "Not Connected",
                    DriverInfPath: string.Empty,
                    DriverVersion: string.Empty,
                    InstanceId: null,
                    BatteryPercent: null,
                    BatterySource: null),
                RecoveryState.Unknown,
                []);
        }

        List<PnpNodeInfo> usbLeaves = presentMatched.Where(IsUsbLeafNode).ToList();
        List<PnpNodeInfo> btCol01 = presentMatched.Where(IsBtCol01Node).ToList();
        List<PnpNodeInfo> btCol02 = presentMatched.Where(IsBtCol02Node).ToList();
        List<PnpNodeInfo> btParents = presentMatched.Where(IsBtParentNode).ToList();

        PnpNodeInfo primary =
            btCol01.FirstOrDefault() ??
            usbLeaves.FirstOrDefault() ??
            btCol02.FirstOrDefault() ??
            btParents.FirstOrDefault() ??
            presentMatched[0];

        bool hasUsb = usbLeaves.Count > 0 || presentMatched.Any(n => n.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase));
        bool hasBt = btCol01.Count > 0 || btCol02.Count > 0 || btParents.Count > 0;
        string transport = (hasUsb, hasBt) switch
        {
            (true, true) => "USB + Bluetooth",
            (true, false) => "USB",
            (false, true) => "Bluetooth",
            _ => "HID"
        };

        string modelName = DetectModelName(presentMatched);
        bool primaryIsLeaf = IsUsbLeafNode(primary) || IsBtCol01Node(primary) || IsBtCol02Node(primary);
        bool precisionActive = primaryIsLeaf && IsPrecisionDriverActive(primary);

        var restartTargets = new List<string>();
        bool needsRecovery = false;

        if (btCol01.Count > 0)
        {
            foreach (PnpNodeInfo col01 in btCol01)
            {
                bool healthy = col01.IsStarted && col01.ProblemCode == 0 && IsPrecisionDriverActive(col01);
                if (!healthy)
                {
                    needsRecovery = true;
                }

                restartTargets.Add(col01.InstanceId);
            }

            foreach (PnpNodeInfo col02 in btCol02)
            {
                bool col02Fallback = IsFallbackMouseOrInputInf(col02.DriverInfPath);
                if (!col02.IsStarted || col02.ProblemCode != 0 || col02Fallback)
                {
                    needsRecovery = true;
                }

                restartTargets.Add(col02.InstanceId);
            }
        }
        else if (usbLeaves.Count > 0)
        {
            foreach (PnpNodeInfo usb in usbLeaves)
            {
                bool healthy = usb.IsStarted && usb.ProblemCode == 0 && IsPrecisionDriverActive(usb);
                if (!healthy)
                {
                    needsRecovery = true;
                }

                restartTargets.Add(usb.InstanceId);
            }
        }
        else
        {
            needsRecovery = true;
            foreach (PnpNodeInfo node in presentMatched)
            {
                restartTargets.Add(node.InstanceId);
            }
        }

        RecoveryState recovery = needsRecovery ? RecoveryState.NeedsRecovery : RecoveryState.Healthy;

        var status = new TrackpadDeviceStatus(
            IsConnected: true,
            IsPrecisionDriverActive: precisionActive,
            Transport: transport,
            ModelName: modelName,
            DriverInfPath: primary.DriverInfPath ?? string.Empty,
            DriverVersion: primary.DriverVersion ?? string.Empty,
            InstanceId: primary.InstanceId,
            BatteryPercent: null,
            BatterySource: null);

        return new PnpClassificationResult(status, recovery, restartTargets);
    }

    internal static bool IsTrackpadInstanceId(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return false;
        }

        // Exclude Bluetooth SDP service nodes (00001200-...)
        if (instanceId.Contains("00001200-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool hasAppleVid =
            instanceId.Contains("VID&0001004C", StringComparison.OrdinalIgnoreCase) ||
            instanceId.Contains("VID_05AC", StringComparison.OrdinalIgnoreCase);

        if (!hasAppleVid)
        {
            return false;
        }

        return instanceId.Contains("PID&0324", StringComparison.OrdinalIgnoreCase) ||
               instanceId.Contains("PID_0324", StringComparison.OrdinalIgnoreCase) ||
               instanceId.Contains("PID&0265", StringComparison.OrdinalIgnoreCase) ||
               instanceId.Contains("PID_0265", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPrecisionDriverActive(PnpNodeInfo node)
    {
        if (IsFallbackMouseOrInputInf(node.DriverInfPath))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(node.DriverProvider) &&
            (node.DriverProvider.Contains("Vito Plantamura", StringComparison.OrdinalIgnoreCase) ||
             node.DriverProvider.Contains("AmtPtp", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        string infFile = Path.GetFileName(node.DriverInfPath ?? string.Empty);
        if (infFile.StartsWith("AmtPtp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (ContainsIgnoreCase(node.HardwareIds, "HID_DEVICE_UP:000D_U:0005") ||
            ContainsIgnoreCase(node.CompatibleIds, "HID_DEVICE_UP:000D_U:0005"))
        {
            return true;
        }

        return false;
    }

    private static bool IsFallbackMouseOrInputInf(string? driverInfPath)
    {
        if (string.IsNullOrWhiteSpace(driverInfPath))
        {
            return false;
        }

        string fileName = Path.GetFileName(driverInfPath);
        return string.Equals(fileName, "msmouse.inf", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "input.inf", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBtCol01Node(PnpNodeInfo node) =>
        node.InstanceId.Contains("Col01", StringComparison.OrdinalIgnoreCase);

    private static bool IsBtCol02Node(PnpNodeInfo node) =>
        node.InstanceId.Contains("Col02", StringComparison.OrdinalIgnoreCase);

    private static bool IsUsbLeafNode(PnpNodeInfo node) =>
        node.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) &&
        node.InstanceId.Contains("MI_01", StringComparison.OrdinalIgnoreCase);

    private static bool IsBtParentNode(PnpNodeInfo node) =>
        node.InstanceId.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase);

    private static string DetectModelName(IReadOnlyList<PnpNodeInfo> nodes)
    {
        foreach (PnpNodeInfo node in nodes)
        {
            if (node.InstanceId.Contains("PID&0324", StringComparison.OrdinalIgnoreCase) ||
                node.InstanceId.Contains("PID_0324", StringComparison.OrdinalIgnoreCase))
            {
                return "Apple Magic Trackpad (USB-C, A3120)";
            }

            if (node.InstanceId.Contains("PID&0265", StringComparison.OrdinalIgnoreCase) ||
                node.InstanceId.Contains("PID_0265", StringComparison.OrdinalIgnoreCase))
            {
                return "Apple Magic Trackpad 2 (A1535)";
            }
        }

        return "Apple Magic Trackpad";
    }

    private static bool ContainsIgnoreCase(IReadOnlyList<string> items, string needle)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private int? GetBatteryLevelCore(string transport, IReadOnlyList<PnpNodeInfo> nodes, out string? source)
    {
        bool hasUsb = transport.Contains("USB", StringComparison.OrdinalIgnoreCase);
        if (hasUsb && TryGetUsbPipeBattery(out int usbPercent))
        {
            source = "USB Pipe";
            return usbPercent;
        }

        if (TryGetBluetoothPnpBattery(nodes, out int pnpPercent))
        {
            source = "Bluetooth PnP";
            return pnpPercent;
        }

        if (IsElevated && TryGetControlDeviceBattery(out int ioctlPercent))
        {
            source = "Bluetooth IOCTL";
            return ioctlPercent;
        }

        source = null;
        return null;
    }

    private static bool TryGetUsbPipeBattery(out int percent)
    {
        percent = 0;
        if (!TrySendUsbPipeCommand([UsbCmdGetBatteryLevel], out byte[] response) || response.Length < 2)
        {
            return false;
        }

        if (response[0] != UsbStatusOk || response[1] > 100)
        {
            return false;
        }

        percent = response[1];
        return true;
    }

    private static bool TryGetBluetoothPnpBattery(IReadOnlyList<PnpNodeInfo> nodes, out int percent)
    {
        percent = 0;
        IEnumerable<PnpNodeInfo> candidates = nodes
            .Where(n => n.IsPresent && (IsBtCol01Node(n) || IsBtParentNode(n)))
            .OrderByDescending(IsBtCol01Node);

        foreach (PnpNodeInfo node in candidates)
        {
            if (CM_Locate_DevNodeW(out uint devInst, node.InstanceId, CmLocateDevNodeNormal) != CrSuccess)
            {
                continue;
            }

            if (TryReadBatteryDevNodeProperties(devInst, out percent))
            {
                return true;
            }

            if (IsBtCol01Node(node) && CM_Get_Parent(out uint parentInst, devInst, 0) == CrSuccess)
            {
                if (TryReadBatteryDevNodeProperties(parentInst, out percent))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryReadBatteryDevNodeProperties(uint devInst, out int percent)
    {
        if (TryGetDevNodeByteOrIntProperty(devInst, PkeyDevicesBatteryLife, out percent) && percent is >= 0 and <= 100)
        {
            return true;
        }

        if (TryGetDevNodeByteOrIntProperty(devInst, AmtBatteryPercentKey, out percent) && percent is >= 0 and <= 100)
        {
            return true;
        }

        percent = 0;
        return false;
    }

    private static bool TryGetControlDeviceBattery(out int percent)
    {
        percent = 0;
        using SafeFileHandle handle = OpenDevice(BtControlDevicePath);
        if (handle.IsInvalid)
        {
            return false;
        }

        Span<byte> outBuf = stackalloc byte[4];
        unsafe
        {
            fixed (byte* pOut = outBuf)
            {
                if (!DeviceIoControl(
                        handle,
                        IoctlPtpFilterGetBattery,
                        IntPtr.Zero,
                        0,
                        (IntPtr)pOut,
                        (uint)outBuf.Length,
                        out uint bytesReturned,
                        IntPtr.Zero))
                {
                    return false;
                }

                if (bytesReturned < 4)
                {
                    return false;
                }
            }
        }

        uint value = BitConverter.ToUInt32(outBuf);
        if (value > 100)
        {
            return false;
        }

        percent = (int)value;
        return true;
    }

    private static bool TryReloadBluetoothSettings()
    {
        using SafeFileHandle handle = OpenDevice(BtControlDevicePath);
        if (handle.IsInvalid)
        {
            int openErr = Marshal.GetLastWin32Error();
            return openErr is ErrorFileNotFound or ErrorPathNotFound;
        }

        if (DeviceIoControl(
                handle,
                IoctlPtpFilterReloadSettings,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero))
        {
            return true;
        }

        int err = Marshal.GetLastWin32Error();
        // STATUS_INVALID_DEVICE_STATE / ERROR_BAD_COMMAND / ERROR_INVALID_STATE are benign when no BT trackpad is attached
        return err is ErrorFileNotFound or ErrorPathNotFound or ErrorBadCommand or ErrorInvalidFunction or ErrorNotReady or ErrorGenFailure or ErrorInvalidState;
    }

    private static bool TryActuateBluetoothHaptic(int feedbackClick)
    {
        using SafeFileHandle handle = OpenDevice(BtHapticDevicePath);
        if (handle.IsInvalid)
        {
            return false;
        }

        uint strength = unchecked((uint)feedbackClick);
        unsafe
        {
            return DeviceIoControl(
                handle,
                IoctlPtpFilterActuate,
                (IntPtr)(&strength),
                sizeof(uint),
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);
        }
    }

    private static bool TrySendUsbPipeCommand(byte[] command, out byte[] response)
    {
        response = [];
        try
        {
            using var pipe = new NamedPipeClientStream(".", UsbPipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(UsbPipeTimeoutMs);
            pipe.ReadMode = PipeTransmissionMode.Message;

            pipe.Write(command, 0, command.Length);
            pipe.Flush();

            byte[] buffer = new byte[2];
            int read = pipe.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                return false;
            }

            response = read == buffer.Length ? buffer : buffer[..read];
            return response[0] == UsbStatusOk;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static SafeFileHandle OpenDevice(string devicePath) =>
        CreateFileW(
            devicePath,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

    private static int ReadDword(RegistryKey? primary, RegistryKey? fallback, string name, int defaultValue)
    {
        if (TryReadDwordFromKey(primary, name, out int value))
        {
            return value;
        }

        if (TryReadDwordFromKey(fallback, name, out value))
        {
            return value;
        }

        return defaultValue;
    }

    private static bool TryReadDwordFromKey(RegistryKey? key, string name, out int value)
    {
        value = 0;
        if (key is null)
        {
            return false;
        }

        object? raw = key.GetValue(name);
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case uint u:
                value = unchecked((int)u);
                return true;
            default:
                return false;
        }
    }

    private static void WriteParametersIfServiceExists(string serviceKeyPath, string parametersSubKeyPath, AmtPtpSettings settings)
    {
        using RegistryKey? serviceKey = Registry.LocalMachine.OpenSubKey(serviceKeyPath, writable: false);
        if (serviceKey is null)
        {
            return;
        }

        using RegistryKey paramKey = Registry.LocalMachine.CreateSubKey(parametersSubKeyPath, writable: true)
            ?? throw new InvalidOperationException($"Unable to open HKLM\\{parametersSubKeyPath}");

        paramKey.SetValue(nameof(AmtPtpSettings.ButtonDisabled), settings.ButtonDisabled, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.FeedbackClick), settings.FeedbackClick, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.FeedbackRelease), settings.FeedbackRelease, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.StopPressure), settings.StopPressure, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.StopSize), settings.StopSize, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.IgnoreButtonFinger), settings.IgnoreButtonFinger, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.IgnoreNearFingers), settings.IgnoreNearFingers, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.PalmRejection), settings.PalmRejection, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.InvertMovement), settings.InvertMovement, RegistryValueKind.DWord);
        paramKey.SetValue(nameof(AmtPtpSettings.AllowNonAdminAccess), settings.AllowNonAdminAccess, RegistryValueKind.DWord);
    }

    private static PnpUtilRestartResult ExecutePnpUtilRestart(string instanceId)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "pnputil.exe",
                Arguments = $"/restart-device \"{instanceId}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return new PnpUtilRestartResult(Success: false, NeedsReboot: false, ExitCode: -1);
            }

            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
                return new PnpUtilRestartResult(Success: false, NeedsReboot: false, ExitCode: -1);
            }

            return MapPnpUtilExitCode(proc.ExitCode);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"pnputil /restart-device failed for '{instanceId}': {ex.Message}");
            return new PnpUtilRestartResult(Success: false, NeedsReboot: false, ExitCode: -1);
        }
    }

    private static IReadOnlyList<PnpNodeInfo> EnumerateMatchingPnpNodes()
    {
        var result = new List<PnpNodeInfo>();
        IReadOnlyList<string> deviceIds = GetPresentDeviceIds();

        foreach (string id in deviceIds)
        {
            if (!IsTrackpadInstanceId(id))
            {
                continue;
            }

            if (CM_Locate_DevNodeW(out uint devInst, id, CmLocateDevNodeNormal) != CrSuccess)
            {
                continue;
            }

            bool isStarted = false;
            uint problem = 0;
            if (CM_Get_DevNode_Status(out uint statusFlags, out problem, devInst, 0) == CrSuccess)
            {
                isStarted = (statusFlags & DnStarted) != 0;
            }

            string? infPath = GetDevNodeStringProperty(devInst, DevPkeyDeviceDriverInfPath);
            string? provider = GetDevNodeStringProperty(devInst, DevPkeyDeviceDriverProvider);
            string? version = GetDevNodeStringProperty(devInst, DevPkeyDeviceDriverVersion);
            IReadOnlyList<string> hwIds = GetDevNodeStringListProperty(devInst, DevPkeyDeviceHardwareIds);
            IReadOnlyList<string> compatIds = GetDevNodeStringListProperty(devInst, DevPkeyDeviceCompatibleIds);

            result.Add(new PnpNodeInfo(
                InstanceId: id,
                DriverInfPath: infPath,
                DriverProvider: provider,
                DriverVersion: version,
                HardwareIds: hwIds,
                CompatibleIds: compatIds,
                IsPresent: true,
                IsStarted: isStarted,
                ProblemCode: problem));
        }

        return result;
    }

    private static IReadOnlyList<string> GetPresentDeviceIds()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (CM_Get_Device_ID_List_SizeW(out uint len, null, CmGetIdListFilterPresent) != CrSuccess || len == 0)
            {
                return [];
            }

            char[] buffer = new char[len];
            uint cr = CM_Get_Device_ID_ListW(null, buffer, len, CmGetIdListFilterPresent);
            if (cr == CrSuccess)
            {
                return SplitMultiSz(buffer);
            }

            if (cr != CrBufferSmall)
            {
                return [];
            }
        }

        return [];
    }

    private static IReadOnlyList<string> SplitMultiSz(char[] buffer)
    {
        var list = new List<string>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0')
            {
                continue;
            }

            if (i == start)
            {
                break;
            }

            list.Add(new string(buffer, start, i - start));
            start = i + 1;
        }

        return list;
    }

    private static string? GetDevNodeStringProperty(uint devInst, in DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyBytes(devInst, key, out uint propType, out byte[] data))
        {
            return null;
        }

        if (propType != DevPropTypeString || data.Length < 2)
        {
            return null;
        }

        return Encoding.Unicode.GetString(data).TrimEnd('\0');
    }

    private static IReadOnlyList<string> GetDevNodeStringListProperty(uint devInst, in DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyBytes(devInst, key, out uint propType, out byte[] data))
        {
            return [];
        }

        if (propType != DevPropTypeStringList || data.Length < 2)
        {
            return [];
        }

        string raw = Encoding.Unicode.GetString(data);
        return raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool TryGetDevNodeByteOrIntProperty(uint devInst, in DEVPROPKEY key, out int value)
    {
        value = 0;
        if (!TryGetDevNodePropertyBytes(devInst, key, out uint propType, out byte[] data))
        {
            return false;
        }

        if (propType == DevPropTypeByte && data.Length >= 1)
        {
            value = data[0];
            return true;
        }

        if ((propType == DevPropTypeInt32 || propType == DevPropTypeUInt32) && data.Length >= 4)
        {
            value = BitConverter.ToInt32(data, 0);
            return true;
        }

        return false;
    }

    private static bool TryGetDevNodePropertyBytes(uint devInst, in DEVPROPKEY key, out uint propType, out byte[] data)
    {
        propType = 0;
        data = [];
        uint size = 0;

        uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out propType, null, ref size, 0);
        if (cr != CrBufferSmall || size == 0)
        {
            return false;
        }

        byte[] buffer = new byte[size];
        cr = CM_Get_DevNode_PropertyW(devInst, in key, out propType, buffer, ref size, 0);
        if (cr != CrSuccess)
        {
            return false;
        }

        data = buffer;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DEVPROPKEY
    {
        public readonly Guid fmtid;
        public readonly uint pid;

        public DEVPROPKEY(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        in DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
