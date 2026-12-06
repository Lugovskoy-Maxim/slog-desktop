using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KeyFlow;

internal enum MacInputSourceKind { Other, KeyboardLayout, KeyboardInputMode }

/// <summary>
/// One selectable input source. On macOS 26/27 the menu-bar source for English and
/// Russian is usually a keyboard input mode; a keyboard layout with the same language
/// can be selected without becoming the active source.
/// </summary>
internal readonly record struct MacInputSource(string Language, MacInputSourceKind Kind, bool SelectCapable, bool Enabled);

internal static class MacInputSourceSelection
{
    public static int Choose(IReadOnlyList<MacInputSource> sources, string language)
    {
        if (language.Length == 0) return -1;
        int mode = -1, layout = -1, modeFallback = -1, layoutFallback = -1;
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (!string.Equals(source.Language, language, StringComparison.Ordinal)) continue;
            bool ready = source.SelectCapable && source.Enabled;
            switch (source.Kind)
            {
                case MacInputSourceKind.KeyboardInputMode when ready && mode < 0:
                    mode = i;
                    break;
                case MacInputSourceKind.KeyboardInputMode when modeFallback < 0:
                    modeFallback = i;
                    break;
                case MacInputSourceKind.KeyboardLayout when ready && layout < 0:
                    layout = i;
                    break;
                case MacInputSourceKind.KeyboardLayout when layoutFallback < 0:
                    layoutFallback = i;
                    break;
            }
        }

        // Prefer the input mode. Selecting only the layout leaves the active source unchanged.
        if (mode >= 0) return mode;
        if (layout >= 0) return layout;
        if (modeFallback >= 0) return modeFallback;
        return layoutFallback;
    }
}

internal static class MacTextInjection
{
    internal readonly record struct Removal(int Utf16Units, int Keystrokes);

    internal readonly record struct Step(ushort Key, string? Unicode)
    {
        public bool RepeatsUnicodeOnKeyUp => Unicode is not null;
    }

    public static Removal Measure(string? text) =>
        string.IsNullOrEmpty(text)
            ? new Removal(0, 0)
            : new Removal(text.Length, StringInfo.ParseCombiningCharacters(text).Length);

    public static List<Step> Steps(int remove, string? insertion)
    {
        var steps = new List<Step>();
        if (remove < 0 || insertion is null) return steps;
        for (int index = 0; index < remove; index++) steps.Add(new Step(51, null));
        foreach (var rune in insertion.EnumerateRunes())
        {
            string text = rune.ToString();
            steps.Add(text == "\n" ? new Step(36, null) : new Step(0, text));
        }
        return steps;
    }

    public static string JoinedText(IReadOnlyList<Step> steps)
    {
        var text = new StringBuilder();
        foreach (var step in steps)
            if (step.Unicode is not null) text.Append(step.Unicode);
        return text.ToString();
    }
}
