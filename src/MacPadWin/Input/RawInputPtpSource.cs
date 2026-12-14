using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MacPadWin.Models;

namespace MacPadWin.Input;

public sealed class RawInputPtpSource : IPtpInputSource
{
    private const uint RidevRemove = 0x00000001;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private readonly HiddenRawInputForm _hostForm;
    private readonly Dictionary<IntPtr, HidPtpParser?> _deviceParsers = new();
    private readonly object _syncLock = new();
    private bool _running;
    private bool _disposed;

    public event EventHandler<TouchFrame>? FrameReceived;
    public event EventHandler? CloseRequested;

    public bool IsRunning => _running;

    public RawInputPtpSource()
    {
        _hostForm = new HiddenRawInputForm(this);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running)
        {
            return;
        }

        _hostForm.EnsureCreated();

        var devices = new[]
        {
            new HidNative.RAWINPUTDEVICE
            {
                usUsagePage = HidNative.UsagePageDigitizer,
                usUsage = HidNative.UsageDigitizerTouchpad,
                dwFlags = HidNative.RidevInputSink,
                hwndTarget = _hostForm.Handle
            }
        };

        if (!HidNative.RegisterRawInputDevices(
                devices,
                (uint)devices.Length,
                (uint)Marshal.SizeOf<HidNative.RAWINPUTDEVICE>()))
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"RegisterRawInputDevices failed with error {err}.");
        }

        _running = true;
    }

    public void Stop()
    {
        if (!_running)
        {
            return;
        }

        _running = false;

        try
        {
            var devices = new[]
            {
                new HidNative.RAWINPUTDEVICE
                {
                    usUsagePage = HidNative.UsagePageDigitizer,
                    usUsage = HidNative.UsageDigitizerTouchpad,
                    dwFlags = RidevRemove,
                    hwndTarget = IntPtr.Zero
                }
            };

            _ = HidNative.RegisterRawInputDevices(
                devices,
                (uint)devices.Length,
                (uint)Marshal.SizeOf<HidNative.RAWINPUTDEVICE>());
        }
        catch
        {
            // Best-effort unregister on shutdown
        }

        ClearParsers();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();

        if (!_hostForm.IsDisposed)
        {
            _hostForm.Dispose();
        }
    }

    private void ClearParsers()
    {
        lock (_syncLock)
        {
            foreach (HidPtpParser? parser in _deviceParsers.Values)
            {
                parser?.Dispose();
            }
            _deviceParsers.Clear();
        }
    }

    private void OnHostCloseRequested()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ProcessRawInput(IntPtr hRawInput)
    {
        if (!_running || _disposed || hRawInput == IntPtr.Zero)
        {
            return;
        }

        uint headerSize = (uint)Marshal.SizeOf<HidNative.RAWINPUTHEADER>();
        uint size = 0;

        if (HidNative.GetRawInputData(hRawInput, HidNative.RidInput, IntPtr.Zero, ref size, headerSize) != 0 ||
            size < headerSize + (uint)Marshal.SizeOf<HidNative.RAWHID_HEADER>())
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)size);
        try
        {
            uint copied;
            unsafe
            {
                fixed (byte* pBuffer = buffer)
                {
                    uint bufSize = size;
                    copied = HidNative.GetRawInputData(
                        hRawInput,
                        HidNative.RidInput,
                        (IntPtr)pBuffer,
                        ref bufSize,
                        headerSize);
                }
            }

            if (copied == uint.MaxValue || copied < headerSize + (uint)Marshal.SizeOf<HidNative.RAWHID_HEADER>())
            {
                return;
            }

            HidNative.RAWINPUTHEADER header;
            HidNative.RAWHID_HEADER rawHid;
            unsafe
            {
                fixed (byte* pBuffer = buffer)
                {
                    header = Marshal.PtrToStructure<HidNative.RAWINPUTHEADER>((IntPtr)pBuffer);
                    if (header.dwType != HidNative.RimTypeHid)
                    {
                        return;
                    }

                    rawHid = Marshal.PtrToStructure<HidNative.RAWHID_HEADER>((IntPtr)(pBuffer + headerSize));
                }
            }

            if (rawHid.dwSizeHid == 0 || rawHid.dwCount == 0)
            {
                return;
            }

            int payloadOffset = (int)headerSize + Marshal.SizeOf<HidNative.RAWHID_HEADER>();
            long totalPayloadBytes = (long)rawHid.dwSizeHid * rawHid.dwCount;
            if (payloadOffset + totalPayloadBytes > copied)
            {
                return;
            }

            HidPtpParser? parser = GetOrCreateParser(header.hDevice);
            if (parser is null)
            {
                return;
            }

            int reportLen = (int)rawHid.dwSizeHid;
            byte[] report = new byte[reportLen];
            long nowMs = Environment.TickCount64;

            for (uint i = 0; i < rawHid.dwCount; i++)
            {
                int srcOffset = payloadOffset + (int)(i * rawHid.dwSizeHid);
                Buffer.BlockCopy(buffer, srcOffset, report, 0, reportLen);

                TouchFrame? frame = parser.ParseReport(report, nowMs);
                if (frame is not null)
                {
                    FrameReceived?.Invoke(this, frame);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private HidPtpParser? GetOrCreateParser(IntPtr hDevice)
    {
        if (hDevice == IntPtr.Zero)
        {
            return null;
        }

        lock (_syncLock)
        {
            if (_deviceParsers.TryGetValue(hDevice, out HidPtpParser? cached))
            {
                return cached;
            }

            HidPtpParser? created = CreateParserForDevice(hDevice);
            _deviceParsers[hDevice] = created;
            return created;
        }
    }

    private static HidPtpParser? CreateParserForDevice(IntPtr hDevice)
    {
        uint preparsedSize = 0;
        uint queryResult = HidNative.GetRawInputDeviceInfo(
            hDevice,
            HidNative.RidiPreparsedData,
            IntPtr.Zero,
            ref preparsedSize);

        if (queryResult == uint.MaxValue || preparsedSize == 0)
        {
            return null;
        }

        byte[] preparsed = new byte[preparsedSize];
        unsafe
        {
            fixed (byte* pData = preparsed)
            {
                uint actual = preparsedSize;
                uint readResult = HidNative.GetRawInputDeviceInfo(
                    hDevice,
                    HidNative.RidiPreparsedData,
                    (IntPtr)pData,
                    ref actual);

                if (readResult == uint.MaxValue)
                {
                    return null;
                }
            }
        }

        return HidPtpParser.TryCreate(preparsed);
    }

    private sealed class HiddenRawInputForm : Form
    {
        private readonly RawInputPtpSource _owner;

        public HiddenRawInputForm(RawInputPtpSource owner)
        {
            _owner = owner;
            Text = "MacPadWinRawInputHost";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(0, 0);
            Opacity = 0.0;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WsExToolWindow | WsExNoActivate;
                return cp;
            }
        }

        public void EnsureCreated()
        {
            if (!IsHandleCreated)
            {
                CreateHandle();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == HidNative.WmInput)
            {
                try
                {
                    _owner.ProcessRawInput(m.LParam);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"RawInput processing error: {ex.Message}");
                }
            }
            else if (m.Msg == HidNative.WmClose)
            {
                try
                {
                    _owner.OnHostCloseRequested();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"RawInput host close handler error: {ex.Message}");
                }
            }

            base.WndProc(ref m);
        }
    }
}
