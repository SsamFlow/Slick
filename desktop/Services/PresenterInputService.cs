using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Slick.Models;
using Slick.Native;

namespace Slick.Services;

public sealed class PresenterInputService : IDisposable
{
    private const int HotkeyToggleId = 0x5101;

    private readonly MessageOnlyWindow _messageWindow;
    private readonly NativeMethods.LowLevelKeyboardProc _hookProc;
    private IntPtr _hookHandle = IntPtr.Zero;
    private long _lastActionTickMs;

    private bool _capturingDeviceOrKey;

    public bool IsActive { get; set; } = true;
    public int DebounceMs { get; set; } = 250;
    public Dictionary<int, SlideAction> KeyMappings { get; set; } = new();

    public event Action<SlideAction, int, string?>? ActionTriggered;
    public event Action? EmergencyTogglePressed;
    public event Action<string?, int>? CaptureCompleted;
    public event Action<string?, int>? RawKeyObserved;

    public PresenterInputService()
    {
        _messageWindow = new MessageOnlyWindow(this);
        _hookProc = HookCallback;
        InstallHook();
        RegisterRawKeyboardInput();
        RegisterEmergencyHotkey();
    }

    public void BeginCapture()
    {
        _capturingDeviceOrKey = true;
    }

    public void CancelCapture()
    {
        _capturingDeviceOrKey = false;
    }

    private void InstallHook()
    {
        using Process curProcess = Process.GetCurrentProcess();
        using ProcessModule? curModule = curProcess.MainModule;
        IntPtr moduleHandle = NativeMethods.GetModuleHandle(curModule?.ModuleName);
        _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
    }

    private void RegisterRawKeyboardInput()
    {
        var rid = new NativeMethods.RAWINPUTDEVICE[]
        {
            new()
            {
                usUsagePage = 0x01,
                usUsage = 0x06,
                dwFlags = NativeMethods.RIDEV_INPUTSINK,
                hwndTarget = _messageWindow.Handle
            }
        };
        NativeMethods.RegisterRawInputDevices(rid, (uint)rid.Length, (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
    }

    private void RegisterEmergencyHotkey()
    {
        // Ctrl + Alt + P (0x50)
        NativeMethods.RegisterHotKey(
            _messageWindow.Handle,
            HotkeyToggleId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
            0x50);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == NativeMethods.WM_KEYDOWN || wParam == NativeMethods.WM_SYSKEYDOWN))
        {
            var hookStruct = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

            // Ignore injected synthetic events
            if ((hookStruct.flags & NativeMethods.LLKHF_INJECTED) != 0)
                return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);

            int vk = (int)hookStruct.vkCode;

            // Preserve Ctrl/Alt/Win shortcuts on Monitor 1 (e.g., Ctrl+PageDown, Alt+Left, Ctrl+B)
            Keys modifiers = Control.ModifierKeys;
            if ((modifiers & (Keys.Control | Keys.Alt)) != Keys.None)
                return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);

            if (_capturingDeviceOrKey)
            {
                // Let WM_INPUT receive the hardware device handle, or fallback capture VK if WM_INPUT doesn't fire
                return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            if (IsActive && KeyMappings.TryGetValue(vk, out SlideAction action) && action != SlideAction.None)
            {
                long now = Environment.TickCount64;
                if (now - _lastActionTickMs >= Math.Max(0, DebounceMs))
                {
                    _lastActionTickMs = now;
                    // Dispatch asynchronously on UI thread so hook returns immediately (<1ms)
                    _messageWindow.BeginInvokeAction(() => ActionTriggered?.Invoke(action, vk, null));
                }
                // Swallow key so Monitor 1 never receives it
                return (IntPtr)1;
            }
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void HandleRawInput(IntPtr lParam)
    {
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>();
        NativeMethods.GetRawInputData(lParam, NativeMethods.RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (NativeMethods.GetRawInputData(lParam, NativeMethods.RID_INPUT, buffer, ref size, headerSize) == unchecked((uint)-1))
                return;

            var raw = Marshal.PtrToStructure<NativeMethods.RAWINPUT>(buffer);
            if (raw.header.dwType != NativeMethods.RIM_TYPEKEYBOARD)
                return;

            // Only key-down events (RI_KEY_BREAK = 1)
            if ((raw.keyboard.Flags & 0x01) != 0)
                return;

            string? deviceName = NativeMethods.GetRawDeviceName(raw.header.hDevice);
            int vk = raw.keyboard.VKey;

            RawKeyObserved?.Invoke(deviceName, vk);

            if (_capturingDeviceOrKey)
            {
                _capturingDeviceOrKey = false;
                CaptureCompleted?.Invoke(deviceName, vk);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        NativeMethods.UnregisterHotKey(_messageWindow.Handle, HotkeyToggleId);
        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _messageWindow.DestroyHandle();
    }

    private sealed class MessageOnlyWindow : NativeWindow
    {
        private static readonly IntPtr HwndMessage = new(-3);
        private readonly PresenterInputService _owner;
        private readonly SynchronizationContext? _syncContext;

        public MessageOnlyWindow(PresenterInputService owner)
        {
            _owner = owner;
            _syncContext = SynchronizationContext.Current;
            CreateHandle(new CreateParams
            {
                Parent = HwndMessage,
                Caption = "SlickInputSink"
            });
        }

        public void BeginInvokeAction(Action action)
        {
            if (_syncContext is not null)
                _syncContext.Post(_ => action(), null);
            else
                action();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_INPUT)
            {
                _owner.HandleRawInput(m.LParam);
            }
            else if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyToggleId)
            {
                _owner.EmergencyTogglePressed?.Invoke();
            }
            base.WndProc(ref m);
        }
    }
}
