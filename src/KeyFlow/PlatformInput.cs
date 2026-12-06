using System;
using System.Collections.Generic;

namespace KeyFlow;

internal readonly record struct PlannedKey(ushort Key, ushort Scan, uint Flags);

internal static class ReplacementKeys
{
    public const uint Unicode = 4;
    public const uint KeyUp = 2;

    public static List<PlannedKey> Plan(int deleteCount, string? text, bool space, Func<ushort, ushort>? scanOf = null)
    {
        scanOf ??= static _ => 0;
        var keys = new List<PlannedKey>();
        if (deleteCount < 0 || text is null) return keys;
        for (int index = 0; index < deleteCount; index++) Pair(keys, 0x08, scanOf(0x08), 0);
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n') Pair(keys, 0x0D, scanOf(0x0D), 0);
            else if (ch == '\t') Pair(keys, 0x09, scanOf(0x09), 0);
            else Pair(keys, 0, ch, Unicode);
        }
        if (space) Pair(keys, 0x20, scanOf(0x20), 0);
        return keys;
    }

    private static void Pair(List<PlannedKey> keys, ushort key, ushort scan, uint flags)
    {
        keys.Add(new PlannedKey(key, scan, flags));
        keys.Add(new PlannedKey(key, scan, flags | KeyUp));
    }
}

internal static class LayoutSwitch
{
    public static int ChooseLanguage(IReadOnlyList<nint> layouts, int languageId)
    {
        if (languageId is not (0x09 or 0x19)) return -1;
        for (int index = 0; index < layouts.Count; index++)
            if (((long)layouts[index] & 0x3FF) == languageId) return index;
        return -1;
    }

    public static IReadOnlyList<nint> Targets(nint foreground, nint control)
    {
        if (foreground == 0 && control == 0) return [];
        if (foreground == 0) return [control];
        if (control == 0 || control == foreground) return [foreground];
        return [foreground, control];
    }
}
