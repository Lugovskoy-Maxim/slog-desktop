using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KeyFlow;

namespace Slog.Mac;

internal static class MacNative
{
    private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Accessibility = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string InputSources = "/System/Library/Frameworks/Carbon.framework/Frameworks/HIToolbox.framework/HIToolbox";
    internal const long Marker = 0x534C4F47;
    internal const uint KeyDown = 10, KeyUp = 11, ModifierChange = 12, LeftDown = 1, RightDown = 3, OtherDown = 25;
    internal const ulong Shift = 0x20000, Control = 0x40000, Option = 0x80000, Command = 0x100000;
    internal const ulong KeyboardModifiers = Shift | Control | Option | Command;
    private const int UserData = 42, KeyCode = 9, Autorepeat = 8;
    private const uint Utf8 = 0x08000100;
    private const uint CfRangeType = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextRange { public nint Start, Length; }

    internal delegate nint EventCallback(nint proxy, uint type, nint value, nint userData);

    [DllImport(Graphics)] internal static extern nint CGEventTapCreate(uint location, uint placement, uint options, ulong mask, EventCallback callback, nint userData);
    [DllImport(Graphics)] internal static extern void CGEventTapEnable(nint tap, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Graphics)] internal static extern ulong CGEventGetFlags(nint value);
    [DllImport(Graphics)] private static extern void CGEventSetFlags(nint value, ulong flags);
    [DllImport(Graphics)] private static extern long CGEventGetIntegerValueField(nint value, int field);
    [DllImport(Graphics)] private static extern void CGEventSetIntegerValueField(nint value, int field, long setting);
    [DllImport(Graphics)] private static extern void CGEventKeyboardGetUnicodeString(nint value, nuint capacity, out nuint length, [Out] ushort[] text);
    [DllImport(Graphics)] private static extern void CGEventKeyboardSetUnicodeString(nint value, nuint length, ushort[] text);
    [DllImport(Graphics)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, [MarshalAs(UnmanagedType.I1)] bool pressed);
    [DllImport(Graphics)] private static extern void CGEventPost(uint location, nint value);
    [DllImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPreflightListenEventAccess();
    [DllImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGRequestListenEventAccess();
    [DllImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPreflightPostEventAccess();

    [DllImport(Foundation)] internal static extern void CFRelease(nint value);
    [DllImport(Foundation)] internal static extern nint CFRunLoopGetMain();
    [DllImport(Foundation)] internal static extern void CFRunLoopAddSource(nint loop, nint source, nint mode);
    [DllImport(Foundation)] internal static extern void CFRunLoopRemoveSource(nint loop, nint source, nint mode);
    [DllImport(Foundation)] internal static extern nint CFMachPortCreateRunLoopSource(nint allocator, nint port, nint order);
    [DllImport(Foundation)] internal static extern void CFMachPortInvalidate(nint port);
    [DllImport(Foundation)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFEqual(nint left, nint right);
    [DllImport(Foundation)] private static extern nint CFStringGetLength(nint text);
    [DllImport(Foundation)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(Foundation)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(nint text, byte[] destination, nint capacity, uint encoding);
    [DllImport(Foundation)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(Foundation)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(Foundation)] private static extern nint CFGetTypeID(nint value);
    [DllImport(Foundation)] private static extern nint CFStringGetTypeID();

    [DllImport(Accessibility)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool AXIsProcessTrusted();
    [DllImport(Accessibility)] internal static extern nint AXUIElementCreateSystemWide();
    [DllImport(Accessibility)] internal static extern int AXUIElementSetMessagingTimeout(nint element, float seconds);
    [DllImport(Accessibility)] internal static extern int AXUIElementGetPid(nint element, out int pid);
    [DllImport(Accessibility)] private static extern int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint result);
    [DllImport(Accessibility)] private static extern int AXUIElementCopyParameterizedAttributeValue(nint element, nint attribute, nint parameter, out nint result);
    [DllImport(Accessibility)] private static extern nint AXValueCreate(uint type, ref TextRange value);
    [DllImport(Accessibility)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXValueGetValue(nint value, uint type, out TextRange range);
    [DllImport(Accessibility)] internal static extern int AXUIElementIsAttributeSettable(nint element, nint attribute, out byte settable);

    [DllImport(InputSources)] private static extern nint TISCopyCurrentKeyboardInputSource();
    [DllImport(InputSources)] private static extern nint TISCreateInputSourceList(nint properties, [MarshalAs(UnmanagedType.I1)] bool includeInstalled);
    [DllImport(InputSources)] private static extern nint TISGetInputSourceProperty(nint source, nint name);
    [DllImport(InputSources)] private static extern int TISSelectInputSource(nint source);
    [DllImport("/usr/lib/libproc.dylib")] private static extern int proc_name(int pid, byte[] buffer, uint capacity);

    internal static nint Constant(string name) => CFStringCreateWithCString(0, name, Utf8);
    internal static nint CommonModes() => ExportedConstant(Foundation, "kCFRunLoopCommonModes");
    internal static nint InputSourceConstant(string name) => ExportedConstant(InputSources, name);
    private static nint ExportedConstant(string library, string name) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(library), name));
    internal static bool IsOwnEvent(nint value) => CGEventGetIntegerValueField(value, UserData) == Marker;
    internal static ushort Key(nint value) => (ushort)CGEventGetIntegerValueField(value, KeyCode);
    internal static bool IsRepeat(nint value) => CGEventGetIntegerValueField(value, Autorepeat) != 0;

    internal static char ReadCharacter(nint value)
    {
        var chars = new ushort[4];
        CGEventKeyboardGetUnicodeString(value, (nuint)chars.Length, out nuint length, chars);
        return length == 1 ? (char)chars[0] : '\0';
    }

    internal static nint Copy(nint element, nint attribute) =>
        AXUIElementCopyAttributeValue(element, attribute, out nint value) == 0 ? value : 0;

    internal static string? ReadAttribute(nint element, nint attribute, int max = 160)
    {
        nint value = Copy(element, attribute);
        if (value == 0) return null;
        try { return StringValue(value, max); }
        finally { CFRelease(value); }
    }

    internal static bool MatchesBeforeCaret(nint element, nint selectedRange, nint stringForRange, string expected)
    {
        nint selection = Copy(element, selectedRange);
        if (selection == 0) return false;
        TextRange range;
        try
        {
            if (!AXValueGetValue(selection, CfRangeType, out range) || range.Length != 0 || range.Start < expected.Length)
                return false;
        }
        finally { CFRelease(selection); }

        range.Start -= expected.Length;
        range.Length = expected.Length;
        nint parameter = AXValueCreate(CfRangeType, ref range);
        if (parameter == 0) return false;
        try
        {
            if (AXUIElementCopyParameterizedAttributeValue(element, stringForRange, parameter, out nint result) != 0 || result == 0)
                return false;
            try { return StringValue(result, expected.Length) == expected; }
            finally { CFRelease(result); }
        }
        finally { CFRelease(parameter); }
    }

    private static string? StringValue(nint value, int max)
    {
        if (value == 0 || CFGetTypeID(value) != CFStringGetTypeID()) return null;
        int length = (int)CFStringGetLength(value);
        if (length > max) return null;
        if (length == 0) return "";
        var data = new byte[length * 4 + 1];
        return CFStringGetCString(value, data, data.Length, Utf8)
            ? Encoding.UTF8.GetString(data, 0, Array.IndexOf(data, (byte)0)) : null;
    }

    internal static string ProcessName(int pid)
    {
        var buffer = new byte[256];
        int length = proc_name(pid, buffer, (uint)buffer.Length);
        if (length > 0) return Encoding.UTF8.GetString(buffer, 0, length).TrimEnd('\0');
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch (ArgumentException) { return ""; }
    }

    internal static bool Replace(int remove, string insertion)
    {
        for (int index = 0; index < remove; index++) if (!PostKey(51, null)) return false;
        foreach (var rune in insertion.EnumerateRunes())
        {
            string text = rune.ToString();
            if (!PostKey(text == "\n" ? (ushort)36 : (ushort)0, text == "\n" ? null : text)) return false;
        }
        return true;
    }

    private static bool PostKey(ushort key, string? text)
    {
        nint down = CGEventCreateKeyboardEvent(0, key, true);
        nint up = CGEventCreateKeyboardEvent(0, key, false);
        try
        {
            if (down == 0 || up == 0) return false;
            if (text is not null) CGEventKeyboardSetUnicodeString(down, (nuint)text.Length, text.Select(ch => (ushort)ch).ToArray());
            foreach (nint value in new[] { down, up })
            {
                CGEventSetFlags(value, 0);
                CGEventSetIntegerValueField(value, UserData, Marker);
                CGEventPost(0, value);
            }
            return true;
        }
        finally
        {
            if (down != 0) CFRelease(down);
            if (up != 0) CFRelease(up);
        }
    }

    internal static Alphabet Layout(nint languagesProperty)
    {
        nint current = TISCopyCurrentKeyboardInputSource();
        if (current == 0) return Alphabet.Other;
        try { return Language(current, languagesProperty); }
        finally { CFRelease(current); }
    }

    internal static void SwitchLayout(Alphabet target, nint languagesProperty, nint sourceTypeProperty, nint keyboardLayoutType)
    {
        if (target == Alphabet.Other || Layout(languagesProperty) == target) return;
        nint sources = TISCreateInputSourceList(0, false);
        if (sources == 0) return;
        try
        {
            for (nint index = 0; index < CFArrayGetCount(sources); index++)
            {
                nint source = CFArrayGetValueAtIndex(sources, index);
                nint type = TISGetInputSourceProperty(source, sourceTypeProperty);
                if (type != 0 && CFEqual(type, keyboardLayoutType) &&
                    Language(source, languagesProperty) == target && TISSelectInputSource(source) == 0) return;
            }
        }
        finally { CFRelease(sources); }
    }

    private static Alphabet Language(nint source, nint property)
    {
        nint languages = TISGetInputSourceProperty(source, property);
        if (languages == 0 || CFArrayGetCount(languages) == 0) return Alphabet.Other;
        string? tag = StringValue(CFArrayGetValueAtIndex(languages, 0), 24);
        return tag?.Split('-', '_')[0] switch { "en" => Alphabet.English, "ru" => Alphabet.Russian, _ => Alphabet.Other };
    }
}
