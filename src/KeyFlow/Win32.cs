using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace KeyFlow;

internal readonly record struct WindowFocus(nint Foreground, nint Control, uint Process, nint Layout)
{
    public Alphabet Alphabet => ((long)Layout & 0x3FF) switch
    {
        0x09 => Alphabet.English,
        0x19 => Alphabet.Russian,
        _ => Alphabet.Other
    };

    public bool SameControl(WindowFocus other) =>
        Foreground == other.Foreground && Control == other.Control && Process == other.Process;
}

internal static class Win32
{
    internal const int KeyboardHook = 13, MouseHook = 14, HotkeyMessage = 0x312;
    internal const uint Injected = 0x10, KeyUpFlag = 0x80;
    internal static readonly nuint Marker = 0x4B46574C;
    internal static readonly nuint TestMarker = 0x4B465754;

    internal delegate nint HookProc(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardEvent
    {
        public uint Key, Scan, Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    // The INPUT union must retain the size and alignment of MOUSEINPUT.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Key, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint SetWindowsHookExW(int id, HookProc callback, nint instance, uint thread);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] input, int size);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint thread);

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int size, [Out] nint[] layouts);

    [DllImport("user32.dll")]
    internal static extern bool PostMessageW(nint window, uint message, nint wparam, nint lparam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern nint SetFocus(nint window);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int capacity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static extern int GetWindowStyle(nint hwnd, int index = -16);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint virtualKey, uint scan, byte[] state,
        StringBuilder buffer, int length, uint flags, nint keyboardLayout);

    internal static WindowFocus Focus()
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0) return default;
        uint thread = GetWindowThreadProcessId(foreground, out uint process);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.Focus == 0 ||
            (info.Flags & 0x1E) != 0) return default;
        return new(foreground, info.Focus, process, GetKeyboardLayout(thread));
    }

    internal readonly record struct CaretPoint(int X, int Y, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);

    internal static bool TryGetCaret(out CaretPoint caret)
    {
        caret = default;
        nint foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        uint thread = GetWindowThreadProcessId(foreground, out _);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info)) return false;
        int height = info.Bottom - info.Top;
        if (height is <= 0 or > 400) return false;
        nint window = info.Caret != 0 ? info.Caret : info.Focus;
        if (window == 0) return false;
        var point = new NativePoint { X = info.Left, Y = info.Top };
        if (!ClientToScreen(window, ref point)) return false;
        caret = new CaretPoint(point.X, point.Y, height);
        return true;
    }

    internal static nint ForegroundLayout()
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0) return 0;
        uint thread = GetWindowThreadProcessId(foreground, out _);
        return thread != 0 ? GetKeyboardLayout(thread) : 0;
    }

    internal static string WindowClass(nint hwnd)
    {
        var buffer = new StringBuilder(128);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    internal static uint Modifiers() => (Held(0x12) ? 1u : 0) | (Held(0x11) ? 2u : 0) | (Held(0x10) ? 4u : 0);

    internal static bool WindowsHeld() => Held(0x5B) || Held(0x5C);

    internal static char Character(KeyboardEvent key, nint layout)
    {
        var state = new byte[256];
        if (Held(0x10)) state[0x10] = 0x80;
        state[0x14] = (byte)(GetKeyState(0x14) & 1);
        state[0x90] = (byte)(GetKeyState(0x90) & 1);
        var text = new StringBuilder(8);
        return ToUnicodeEx(key.Key, key.Scan, state, text, text.Capacity, 4, layout) == 1 ? text[0] : '\0';
    }

    internal static bool SwitchLayout(WindowFocus focus, Alphabet target)
    {
        if (target == Alphabet.Other || focus.Alphabet == target) return true;
        int language = target == Alphabet.English ? 0x09 : 0x19;
        int count = GetKeyboardLayoutList(0, []);
        if (count <= 0) return false;
        var layouts = new nint[count];
        count = GetKeyboardLayoutList(layouts.Length, layouts);
        if (count <= 0) return false;
        if (count < layouts.Length) Array.Resize(ref layouts, count);
        int index = LayoutSwitch.ChooseLanguage(layouts, language);
        if (index < 0) return false;
        bool posted = false;
        foreach (nint window in LayoutSwitch.Targets(focus.Foreground, focus.Control))
            posted |= PostMessageW(window, 0x50, 0, layouts[index]);
        return posted;
    }

    internal static bool Replace(int deleteCount, string text, bool space)
    {
        var planned = ReplacementKeys.Plan(deleteCount, text, space, static key => (ushort)MapVirtualKeyW(key, 0));
        if (planned.Count == 0) return false;
        var input = new Input[planned.Count];
        for (int index = 0; index < planned.Count; index++)
        {
            var key = planned[index];
            input[index] = new Input
            {
                Type = 1,
                Data = new InputData
                {
                    Keyboard = new KeyboardInput { Key = key.Key, Scan = key.Scan, Flags = key.Flags, Extra = Marker }
                }
            };
        }
        return SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) == input.Length;
    }

    internal static bool InjectTestKeys(params ushort[] keys)
    {
        var input = new List<Input>();
        foreach (ushort key in keys) AddKey(input, (ushort)(key & 0xFF), 0, (key & 0x100) != 0 ? 2u : 0u, TestMarker, pair: false);
        return Send(input);
    }

    private static bool Send(List<Input> input) =>
        input.Count > 0 && SendInput((uint)input.Count, input.ToArray(), Marshal.SizeOf<Input>()) == input.Count;

    private static void AddKey(List<Input> input, ushort key, ushort scan, uint flags, nuint marker, bool pair = true)
    {
        var value = new Input { Type = 1, Data = new InputData
        {
            Keyboard = new KeyboardInput { Key = key, Scan = scan, Flags = flags, Extra = marker }
        }};
        input.Add(value);
        if (!pair) return;
        value.Data.Keyboard.Flags |= 2;
        input.Add(value);
    }

    internal static string ProcessName(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "";
        }
    }
}
