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
    private const int UserData = 42, KeyCode = 9, Autorepeat = 8, KeyboardType = 10;
    private const uint Utf8 = 0x08000100;
    private const uint CfRangeType = 4;
    private const uint SessionTap = 1;
    private static nint injectionSource;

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
    [DllImport(Graphics)] private static extern void CGEventTapPostEvent(nint proxy, nint value);
    [DllImport(Graphics)] private static extern nint CGEventSourceCreate(int state);
    [DllImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPreflightListenEventAccess();
    [DllImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGRequestListenEventAccess();
    [DllImport(Graphics)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPreflightPostEventAccess();

    [DllImport(Foundation)] internal static extern void CFRelease(nint value);
    [DllImport(Foundation)] internal static extern nint CFRetain(nint value);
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
    [DllImport(Foundation)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFBooleanGetValue(nint value);
    [DllImport(Foundation)] private static extern nint CFStringCreateWithCharacters(nint allocator, ushort[] characters, nint length);

    [DllImport(Accessibility)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool AXIsProcessTrusted();
    [DllImport(Accessibility)] internal static extern nint AXUIElementCreateSystemWide();
    [DllImport(Accessibility)] internal static extern int AXUIElementSetMessagingTimeout(nint element, float seconds);
    [DllImport(Accessibility)] internal static extern int AXUIElementGetPid(nint element, out int pid);
    [DllImport(Accessibility)] private static extern int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint result);
    [DllImport(Accessibility)] private static extern int AXUIElementCopyParameterizedAttributeValue(nint element, nint attribute, nint parameter, out nint result);
    [DllImport(Accessibility)] private static extern nint AXValueCreate(uint type, ref TextRange value);
    [DllImport(Accessibility)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXValueGetValue(nint value, uint type, out TextRange range);

    [StructLayout(LayoutKind.Sequential)]
    private struct AxPoint { public double X, Y; }

    [DllImport(Accessibility, EntryPoint = "AXValueGetValue")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool ReadPoint(nint value, uint type, out AxPoint point);

    internal static bool TryElementOrigin(nint element, nint positionAttribute, out int x, out int y)
    {
        x = y = 0;
        nint value = Copy(element, positionAttribute);
        if (value == 0) return false;
        try
        {
            if (!ReadPoint(value, 1, out AxPoint point)) return false;
            x = (int)point.X;
            y = (int)point.Y;
            return true;
        }
        finally { CFRelease(value); }
    }
    [DllImport(Accessibility)] internal static extern int AXUIElementIsAttributeSettable(nint element, nint attribute, out byte settable);
    [DllImport(Accessibility)] private static extern int AXUIElementSetAttributeValue(nint element, nint attribute, nint value);

    [DllImport(InputSources)] private static extern nint TISCopyCurrentKeyboardInputSource();
    [DllImport(InputSources)] private static extern nint TISCreateInputSourceList(nint properties, [MarshalAs(UnmanagedType.I1)] bool includeInstalled);
    [DllImport(InputSources)] private static extern nint TISGetInputSourceProperty(nint source, nint name);
    [DllImport(InputSources)] private static extern int TISSelectInputSource(nint source);
    [DllImport(InputSources)] private static extern byte LMGetKbdType();
    [DllImport("/usr/lib/libproc.dylib")] private static extern int proc_name(int pid, byte[] buffer, uint capacity);

    internal readonly struct SourceQuery
    {
        internal readonly nint Languages, Type, LayoutKind, ModeKind, SelectCapable, Enabled;
        internal SourceQuery(nint languages, nint type, nint layoutKind, nint modeKind, nint selectCapable, nint enabled)
        {
            Languages = languages;
            Type = type;
            LayoutKind = layoutKind;
            ModeKind = modeKind;
            SelectCapable = selectCapable;
            Enabled = enabled;
        }
    }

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

    internal static bool ReplaceText(nint element, nint rangeAttribute, nint textAttribute, int utf16Remove, int keyRemove, string insertion, nint tapProxy)
    {
        bool staged = false;
        if (element != 0 && TryAccessibilityReplace(element, rangeAttribute, textAttribute, utf16Remove, insertion, out staged))
            return true;
        // Accessibility ranges are UTF-16. Backspace deletes a grapheme, so the key fallback uses keyRemove.
        return Replace(staged ? 0 : keyRemove, insertion, tapProxy);
    }

    internal static bool Replace(int remove, string insertion, nint tapProxy = 0)
    {
        long keyboardType = LMGetKbdType();
        if (keyboardType == 0) keyboardType = 44;
        foreach (var step in MacTextInjection.Steps(remove, insertion))
            if (!PostKey(step.Key, step.Unicode, tapProxy, keyboardType)) return false;
        return true;
    }

    private static bool TryAccessibilityReplace(nint element, nint rangeAttribute, nint textAttribute, int utf16Remove, string insertion, out bool staged)
    {
        staged = false;
        nint selection = Copy(element, rangeAttribute);
        if (selection == 0) return false;
        TextRange range;
        try
        {
            if (!AXValueGetValue(selection, CfRangeType, out range)) return false;
        }
        finally { CFRelease(selection); }

        if (utf16Remove > 0)
        {
            if (range.Length != 0 || range.Start < utf16Remove) return false;
            var span = new TextRange { Start = range.Start - utf16Remove, Length = utf16Remove };
            if (!SetRange(element, rangeAttribute, span)) return false;
            staged = true;
        }

        var units = insertion.Select(ch => (ushort)ch).ToArray();
        nint text = CFStringCreateWithCharacters(0, units, units.Length);
        if (text == 0) return false;
        try
        {
            if (AXUIElementSetAttributeValue(element, textAttribute, text) == 0) return true;
        }
        finally { CFRelease(text); }

        if (staged && SetRange(element, rangeAttribute, new TextRange { Start = range.Start, Length = 0 })) staged = false;
        return false;
    }

    private static bool SetRange(nint element, nint attribute, TextRange range)
    {
        nint value = AXValueCreate(CfRangeType, ref range);
        if (value == 0) return false;
        try { return AXUIElementSetAttributeValue(element, attribute, value) == 0; }
        finally { CFRelease(value); }
    }

    private static bool PostKey(ushort key, string? text, nint tapProxy, long keyboardType)
    {
        if (injectionSource == 0) injectionSource = CGEventSourceCreate(1);
        nint down = CGEventCreateKeyboardEvent(injectionSource, key, true);
        nint up = CGEventCreateKeyboardEvent(injectionSource, key, false);
        try
        {
            if (down == 0 || up == 0) return false;
            ushort[]? units = text is null ? null : text.Select(ch => (ushort)ch).ToArray();
            foreach (nint value in new[] { down, up })
            {
                CGEventSetFlags(value, 0);
                CGEventSetIntegerValueField(value, KeyboardType, keyboardType);
                // macOS 15 and later, including 26/27, drop the character unless key-up carries it too.
                if (units is not null) CGEventKeyboardSetUnicodeString(value, (nuint)units.Length, units);
                CGEventSetIntegerValueField(value, UserData, Marker);
                if (tapProxy != 0) CGEventTapPostEvent(tapProxy, value);
                else CGEventPost(SessionTap, value);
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

    internal static bool SwitchLayout(Alphabet target, SourceQuery query)
    {
        if (target == Alphabet.Other || Layout(query.Languages) == target) return true;
        string language = target == Alphabet.English ? "en" : "ru";
        nint sources = TISCreateInputSourceList(0, false);
        if (sources == 0) return false;
        try
        {
            int count = (int)CFArrayGetCount(sources);
            var described = new MacInputSource[count];
            var handles = new nint[count];
            for (int index = 0; index < count; index++)
            {
                nint source = CFArrayGetValueAtIndex(sources, index);
                handles[index] = source;
                described[index] = Describe(source, query);
            }

            int chosen = MacInputSourceSelection.Choose(described, language);
            if (chosen < 0) return false;
            return TISSelectInputSource(handles[chosen]) == 0;
        }
        finally { CFRelease(sources); }
    }

    private static MacInputSource Describe(nint source, SourceQuery query)
    {
        nint type = TISGetInputSourceProperty(source, query.Type);
        var kind = MacInputSourceKind.Other;
        if (type != 0 && query.LayoutKind != 0 && CFEqual(type, query.LayoutKind)) kind = MacInputSourceKind.KeyboardLayout;
        else if (type != 0 && query.ModeKind != 0 && CFEqual(type, query.ModeKind)) kind = MacInputSourceKind.KeyboardInputMode;
        return new MacInputSource(LanguageCode(source, query.Languages), kind,
            Flag(source, query.SelectCapable, true), Flag(source, query.Enabled, true));
    }

    private static bool Flag(nint source, nint property, bool fallback)
    {
        if (property == 0) return fallback;
        nint value = TISGetInputSourceProperty(source, property);
        return value == 0 ? fallback : CFBooleanGetValue(value);
    }

    private static string LanguageCode(nint source, nint property)
    {
        nint languages = TISGetInputSourceProperty(source, property);
        if (languages == 0 || CFArrayGetCount(languages) == 0) return "";
        string? tag = StringValue(CFArrayGetValueAtIndex(languages, 0), 24);
        return tag?.Split('-', '_')[0] switch { "en" => "en", "ru" => "ru", _ => "" };
    }

    private static Alphabet Language(nint source, nint property)
    {
        nint languages = TISGetInputSourceProperty(source, property);
        if (languages == 0 || CFArrayGetCount(languages) == 0) return Alphabet.Other;
        string? tag = StringValue(CFArrayGetValueAtIndex(languages, 0), 24);
        return tag?.Split('-', '_')[0] switch { "en" => Alphabet.English, "ru" => Alphabet.Russian, _ => Alphabet.Other };
    }
}
