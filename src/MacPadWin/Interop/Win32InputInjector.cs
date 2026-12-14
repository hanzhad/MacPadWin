using System.Diagnostics;
using System.Runtime.InteropServices;
using MacPadWin.Models;

namespace MacPadWin.Interop;

public sealed class Win32InputInjector : IInputInjector
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;

    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;

    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;       // Alt
    private const ushort VkLeft = 0x25;
    private const ushort VkRight = 0x27;
    private const ushort Vk0 = 0x30;
    private const ushort VkBrowserBack = 0xA6;
    private const ushort VkBrowserForward = 0xA7;
    private const ushort VkOemPlus = 0xBB;

    private const uint WmAppCommand = 0x0319;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint AppCommandBrowserBackward = 1;
    private const uint AppCommandBrowserForward = 2;

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint MapVkToVsc = 0;

    public void Execute(GestureAction action)
    {
        switch (action.Kind)
        {
            case GestureActionKind.MouseLeftDown:
                SendMouseInput(MouseEventFLeftDown, 0, 0);
                break;

            case GestureActionKind.MouseLeftUp:
                SendMouseInput(MouseEventFLeftUp, 0, 0);
                break;

            case GestureActionKind.MouseLeftMove:
                if (action.Dx != 0 || action.Dy != 0)
                {
                    SendMouseInput(MouseEventFMove, action.Dx, action.Dy);
                }
                break;

            case GestureActionKind.BrowserBack:
                SendNavigation(isBack: true, action.SwipeMethod);
                break;

            case GestureActionKind.BrowserForward:
                SendNavigation(isBack: false, action.SwipeMethod);
                break;

            case GestureActionKind.SmartZoomIn:
                SendKeyChord(VkControl, VkOemPlus, extendedKey: false);
                break;

            case GestureActionKind.SmartZoomReset:
                SendKeyChord(VkControl, Vk0, extendedKey: false);
                break;
        }
    }

    public GestureContext GetGestureContext()
    {
        IntPtr fgHwnd = GetForegroundWindow();
        string processName = GetProcessFileName(fgHwnd);
        double dpiScale = GetWindowDpiScale(fgHwnd);
        return new GestureContext(processName, dpiScale);
    }

    private static void SendNavigation(bool isBack, SwipeActionMethod method)
    {
        if (method == SwipeActionMethod.AltArrowKeys)
        {
            SendKeyChord(VkMenu, isBack ? VkLeft : VkRight, extendedKey: true);
            return;
        }

        IntPtr fgHwnd = GetForegroundWindow();
        if (fgHwnd != IntPtr.Zero)
        {
            uint cmd = isBack ? AppCommandBrowserBackward : AppCommandBrowserForward;
            IntPtr lParam = new(unchecked((int)(cmd << 16)));
            IntPtr sent = SendMessageTimeout(
                fgHwnd,
                WmAppCommand,
                fgHwnd,
                lParam,
                SmtoAbortIfHung,
                200,
                out IntPtr result);

            if (sent != IntPtr.Zero && result != IntPtr.Zero)
            {
                return;
            }
        }

        string processName = GetProcessFileName(fgHwnd);
        if (string.Equals(processName, "explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            SendKeyChord(VkMenu, isBack ? VkLeft : VkRight, extendedKey: true);
            return;
        }

        SendSingleKey(isBack ? VkBrowserBack : VkBrowserForward, extendedKey: true);
    }

    private static void SendMouseInput(uint flags, int dx, int dy)
    {
        var input = new INPUT
        {
            type = InputMouse,
            u = new INPUTUNION
            {
                mi = new MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        SendInputs(new[] { input });
    }

    private static void SendSingleKey(ushort vk, bool extendedKey)
    {
        uint extFlag = extendedKey ? KeyEventFExtendedKey : 0;
        ushort scan = (ushort)MapVirtualKey(vk, MapVkToVsc);

        var inputs = new INPUT[]
        {
            CreateKeyInput(vk, scan, extFlag),
            CreateKeyInput(vk, scan, extFlag | KeyEventFKeyUp)
        };

        SendInputs(inputs);
    }

    private static void SendKeyChord(ushort modifierVk, ushort keyVk, bool extendedKey)
    {
        uint keyExtFlag = extendedKey ? KeyEventFExtendedKey : 0;
        ushort modScan = (ushort)MapVirtualKey(modifierVk, MapVkToVsc);
        ushort keyScan = (ushort)MapVirtualKey(keyVk, MapVkToVsc);

        var inputs = new INPUT[]
        {
            CreateKeyInput(modifierVk, modScan, 0),
            CreateKeyInput(keyVk, keyScan, keyExtFlag),
            CreateKeyInput(keyVk, keyScan, keyExtFlag | KeyEventFKeyUp),
            CreateKeyInput(modifierVk, modScan, KeyEventFKeyUp)
        };

        SendInputs(inputs);
    }

    private static INPUT CreateKeyInput(ushort vk, ushort scan, uint flags) =>
        new()
        {
            type = InputKeyboard,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

    private static void SendInputs(INPUT[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            int err = Marshal.GetLastWin32Error();
            Trace.TraceWarning($"SendInput sent {sent}/{inputs.Length} events (Win32 error {err}).");
        }
    }

    private static string GetProcessFileName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return string.Empty;
        }

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return string.Empty;
        }

        IntPtr hProcess = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (hProcess == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            char[] buffer = new char[1024];
            uint len = (uint)buffer.Length;
            if (!QueryFullProcessImageName(hProcess, 0, buffer, ref len) || len == 0)
            {
                return string.Empty;
            }

            string fullPath = new(buffer, 0, (int)len);
            return Path.GetFileName(fullPath).ToLowerInvariant();
        }
        finally
        {
            _ = CloseHandle(hProcess);
        }
    }

    private static double GetWindowDpiScale(IntPtr hwnd)
    {
        uint dpi = 0;
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                dpi = GetDpiForWindow(hwnd);
            }
            catch
            {
                dpi = 0;
            }
        }

        if (dpi == 0)
        {
            try
            {
                dpi = GetDpiForSystem();
            }
            catch
            {
                dpi = 96;
            }
        }

        return dpi > 0 ? Math.Max(1.0, dpi / 96.0) : 1.0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;

        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
