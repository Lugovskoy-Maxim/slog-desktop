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

    internal static void SwitchLayout(WindowFocus focus, Alphabet target)
    {
        if (target == Alphabet.Other || focus.Alphabet == target) return;
        var layouts = new nint[GetKeyboardLayoutList(0, [])];
        int length = GetKeyboardLayoutList(layouts.Length, layouts);
        for (int i = 0; i < length; i++)
        {
            if ((focus with { Layout = layouts[i] }).Alphabet != target) continue;
            PostMessageW(focus.Control, 0x50, 0, layouts[i]);
            return;
        }
    }

    internal static bool Replace(int deleteCount, string text, bool space)
    {
        var input = new List<Input>();
        for (int i = 0; i < deleteCount; i++) AddKey(input, 0x08, 0, 0, Marker);
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n') AddKey(input, 0x0D, 0, 0, Marker);
            else if (ch == '\t') AddKey(input, 0x09, 0, 0, Marker);
            else AddKey(input, 0, ch, 4, Marker);
        }
        if (space) AddKey(input, 0x20, 0, 0, Marker);
        return Send(input);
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
