using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace BotPlus.Hotkeys;

internal sealed class KeyboardInput : IDisposable
{
    const int WmKeyDown = 0x100, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
    const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkRightMenu = 0xA5;
    readonly nint mainWindow;
    readonly Func<Shortcut, bool, bool> dispatch;
    readonly Action cancelSequence;
    readonly HookProcedure callback;
    nint hook;
    bool handledAlt;
    nint handledKey;

    internal KeyboardInput(nint mainWindow, Func<Shortcut, bool, bool> dispatch, Action cancelSequence)
    {
        this.mainWindow = mainWindow;
        this.dispatch = dispatch;
        this.cancelSequence = cancelSequence;
        callback = OnMessage;
    }

    internal void Attach()
    {
        if (hook != 0) return;
        // A thread-local hook sees Revit's native messages as well as WPF input.
        hook = SetWindowsHookEx(3 /* WH_GETMESSAGE */, callback, 0, GetCurrentThreadId());
        if (hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    nint OnMessage(int code, nuint remove, nint messagePointer)
    {
        try
        {
            if (code >= 0 && remove == 1 /* PM_REMOVE */)
            {
                var message = Marshal.PtrToStructure<MSG>(messagePointer);
                if (ShouldConsume(message))
                    Marshal.WriteInt32(messagePointer, IntPtr.Size, 0); // WM_NULL prevents TranslateMessage from generating text.
            }
        }
        catch (Exception error) { Trace.WriteLine(error); }
        return CallNextHookEx(hook, code, remove, messagePointer);
    }

    bool ShouldConsume(MSG message)
    {
        if (message.message == WmSysKeyUp && message.wParam == VkMenu)
        {
            bool consume = handledAlt && CanReceive();
            handledAlt = false;
            return consume;
        }
        if (message.message is not (WmKeyDown or WmSysKeyDown)) return false;
        if (message.wParam == VkMenu)
        {
            if ((message.lParam & (1 << 30)) == 0) handledAlt = false;
            return false;
        }
        if (message.wParam is VkControl or VkShift) return false;
        if ((message.lParam & (1 << 30)) != 0)
            return handledKey == message.wParam && CanReceive();

        handledKey = 0;
        handledAlt = false;
        if (!TryRead((uint)message.wParam, ((uint)message.lParam >> 16) & 0xff, out var shortcut, out bool russian) || !CanReceive())
        {
            cancelSequence();
            return false;
        }
        if (!dispatch(shortcut, russian)) return false;
        handledKey = message.wParam;
        handledAlt = shortcut.Modifiers.HasFlag(ShortcutModifiers.Alt);
        return true;
    }

    internal bool CanReceive()
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (mainWindow == 0 || !GetGUIThreadInfo(GetCurrentThreadId(), ref info) || GetForegroundWindow() != mainWindow ||
            info.Active != mainWindow || (info.Flags & 0x1e) != 0 || info.Caret != 0 || info.Capture != 0 ||
            info.Focus == 0 || !IsWindowEnabled(mainWindow) ||
            (info.Focus != mainWindow && !IsChild(mainWindow, info.Focus))) return false;

        if (Keyboard.FocusedElement is Visual visual && PresentationSource.FromVisual(visual) is HwndSource source &&
            source.Handle == info.Focus)
        {
            for (DependencyObject? element = visual; element != null; element = VisualTreeHelper.GetParent(element))
                if (element is TextBoxBase or System.Windows.Controls.PasswordBox or System.Windows.Controls.Primitives.Popup)
                    return false;
        }
        return true;
    }

    internal static bool TryRead(uint key, uint scan, out Shortcut shortcut, out bool russian)
    {
        shortcut = default;
        nint layout = GetKeyboardLayout(0);
        int language = (int)layout & 0x3ff;
        russian = language == 0x19;
        if (!russian && language != 0x09) return false;
        var modifiers = ShortcutModifiers.None;
        if (Pressed(VkControl)) modifiers |= ShortcutModifiers.Ctrl;
        if (Pressed(VkMenu)) modifiers |= ShortcutModifiers.Alt;
        if ((modifiers.HasFlag(ShortcutModifiers.Ctrl) && Pressed(VkRightMenu)) ||
            Pressed(0x5b) || Pressed(0x5c)) return false;
        if (Pressed(VkShift)) modifiers |= ShortcutModifiers.Shift;

        if (key == 0x20) // VK_SPACE
        {
            shortcut = new(modifiers, Shortcut.Space.ToString());
            return true;
        }
        if (key is >= 0x70 and <= 0x7b)
        {
            shortcut = new(modifiers, $"F{key - 0x6f}");
            return true;
        }

        // Ask Windows for the base symbol without Ctrl, Shift or Caps Lock.
        if (scan == 0) scan = MapVirtualKeyEx(key, 0, layout);
        var chars = new char[8];
        if (ToUnicodeEx(key, scan, new byte[256], chars, chars.Length, 4, layout) != 1) return false;
        char symbol = Shortcut.ToEnglish(char.ToUpperInvariant(chars[0]));
        if (modifiers == ShortcutModifiers.None ? !Shortcut.IsSequenceKey(symbol) : !Shortcut.IsChordKey(symbol)) return false;
        shortcut = new Shortcut(modifiers, symbol.ToString());
        return true;
    }

    static bool Pressed(int key) => GetKeyState(key) < 0;

    public void Dispose()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
        handledKey = 0;
        handledAlt = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    delegate nint HookProcedure(int code, nuint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
    static extern nint SetWindowsHookEx(int id, HookProcedure procedure, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint handle);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint handle, int code, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    static extern uint MapVirtualKeyEx(uint key, uint mapType, nint layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int ToUnicodeEx(uint key, uint scan, byte[] keyState, [Out] char[] buffer, int length, uint flags, nint layout);
}
