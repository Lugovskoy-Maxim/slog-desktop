using System;
using System.Collections.Generic;
using System.Linq;

namespace KeyFlow;

internal static class InputChecks
{
    public static List<string> Failures()
    {
        var failed = new List<string>();
        void Check(string name, bool ok)
        {
            if (!ok) failed.Add(name);
        }

        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        string perpetual = LicenseKeys.Issue("perpetual");
        string dated = LicenseKeys.Issue("2026-12-31");
        Check("a perpetual development key is accepted", LicenseKeys.TryRead(perpetual, now, out string perpetualDetail) && perpetualDetail.Contains("не ограничен", StringComparison.Ordinal));
        Check("a dated development key is accepted through its day", LicenseKeys.TryRead(dated, now, out _));
        Check("a dated key is refused after its day", !LicenseKeys.TryRead(dated, now.AddDays(40), out _));
        string tampered = perpetual[..^1] + (perpetual[^1] == 'a' ? "b" : "a");
        Check("a changed license key is refused", !LicenseKeys.TryRead(tampered, now, out _));
        Check("an empty license key is refused", !LicenseKeys.TryRead("  ", now, out _));
        var trial = new Preferences { TrialStartedUtc = now.AddDays(-1) };
        var trialStatus = LicenseGate.Evaluate(trial, now);
        Check("an open trial allows the input hook", trialStatus.AllowsInput && trialStatus.BlockMessage is null);
        var expired = new Preferences { TrialStartedUtc = now.AddDays(-LicenseKeys.TrialDays) };
        var expiredStatus = LicenseGate.Evaluate(expired, now);
        Check("a finished trial blocks the input hook", !expiredStatus.AllowsInput && expiredStatus.BlockMessage is not null);
        var licensed = new Preferences { LicenseKey = perpetual, TrialStartedUtc = now.AddDays(-40) };
        Check("a valid key allows input after the trial", LicenseGate.Evaluate(licensed, now).AllowsInput);

        var tahoe = new MacInputSource[]
        {
            new("en", MacInputSourceKind.KeyboardLayout, true, true),
            new("ru", MacInputSourceKind.KeyboardLayout, true, true),
            new("en", MacInputSourceKind.KeyboardInputMode, true, true),
            new("ru", MacInputSourceKind.KeyboardInputMode, true, true)
        };
        Check("macOS 26/27 prefers the Russian input mode over the layout", MacInputSourceSelection.Choose(tahoe, "ru") == 3);
        Check("macOS 26/27 prefers the English input mode over the earlier layout", MacInputSourceSelection.Choose(tahoe, "en") == 2);

        var legacy = new MacInputSource[]
        {
            new("en", MacInputSourceKind.KeyboardLayout, true, true),
            new("ru", MacInputSourceKind.KeyboardLayout, true, true)
        };
        Check("older macOS still selects the Russian layout", MacInputSourceSelection.Choose(legacy, "ru") == 1);
        Check("older macOS still selects the English layout", MacInputSourceSelection.Choose(legacy, "en") == 0);

        var modeListedFirst = new MacInputSource[]
        {
            new("ru", MacInputSourceKind.KeyboardInputMode, true, true),
            new("ru", MacInputSourceKind.KeyboardLayout, true, true)
        };
        Check("a listed input mode stays selected", MacInputSourceSelection.Choose(modeListedFirst, "ru") == 0);

        var layoutOnlyReady = new MacInputSource[]
        {
            new("ru", MacInputSourceKind.KeyboardInputMode, false, false),
            new("ru", MacInputSourceKind.KeyboardLayout, true, true)
        };
        Check("a ready layout is used when the input mode cannot be selected", MacInputSourceSelection.Choose(layoutOnlyReady, "ru") == 1);

        var onlyMode = new MacInputSource[] { new("ru", MacInputSourceKind.KeyboardInputMode, false, false) };
        Check("an input mode is still tried when it is the only source", MacInputSourceSelection.Choose(onlyMode, "ru") == 0);
        Check("a missing language selects nothing", MacInputSourceSelection.Choose(tahoe, "ru") == 3 && MacInputSourceSelection.Choose(legacy, "de") == -1);
        Check("an empty language selects nothing", MacInputSourceSelection.Choose(tahoe, "") == -1);

        var steps = MacTextInjection.Steps(7, "привет ");
        Check("replacement deletes the typed word", steps.Take(7).All(step => step.Key == 51 && step.Unicode is null));
        Check("replacement types the corrected word and the space", steps.Count == 14 && MacTextInjection.JoinedText(steps) == "привет ");
        Check("each inserted character is repeated on key up", steps.Skip(7).All(step => step.Key == 0 && step.RepeatsUnicodeOnKeyUp));
        var newline = MacTextInjection.Steps(0, "a\nb");
        Check("a newline is the Return key", newline.Count == 3 && newline[1].Key == 36 && newline[1].Unicode is null);
        Check("negative deletes produce no events", MacTextInjection.Steps(-1, "a").Count == 0);
        var emoji = MacTextInjection.Measure("😀 ");
        Check("emoji undo uses a UTF-16 range and grapheme backspaces", emoji.Utf16Units == 3 && emoji.Keystrokes == 2);
        Check("emoji key fallback deletes one cluster and the space", MacTextInjection.Steps(emoji.Keystrokes, "x").Count(step => step.Key == 51) == 2);
        var mark = MacTextInjection.Measure("e\u0301");
        Check("a combining mark is one backspace and two UTF-16 units", mark.Utf16Units == 2 && mark.Keystrokes == 1);
        var plain = MacTextInjection.Measure("привет ");
        Check("plain text uses one count for the range and the backspaces", plain.Utf16Units == 7 && plain.Keystrokes == 7);

        var keys = ReplacementKeys.Plan(2, "©", true, static key => (ushort)(key + 1));
        Check("Windows sends a key-up for every backspace", keys.Count(key => key.Key == 0x08) == 4);
        Check("Windows backspace keeps the scan code", keys[0].Scan == 0x09 && keys[0].Flags == 0 && keys[1].Flags == ReplacementKeys.KeyUp);
        Check("Windows unicode key-up keeps the unicode flag", keys.Any(key => key.Key == 0 && key.Scan == '©' && key.Flags == (ReplacementKeys.Unicode | ReplacementKeys.KeyUp)));
        Check("Windows space is released after the replacement", keys[^1].Key == 0x20 && (keys[^1].Flags & ReplacementKeys.KeyUp) != 0);
        Check("Windows skips a bare CR and still sends the line break", ReplacementKeys.Plan(0, "a\r\nb", false).Count(key => key.Key == 0x0D) == 2);
        Check("an empty Windows plan is rejected", ReplacementKeys.Plan(0, "", false).Count == 0);

        Check("Windows notifies the top-level window and a different focused control",
            LayoutSwitch.Targets(10, 20).SequenceEqual(new nint[] { 10, 20 }));
        Check("Windows posts once when the focused control is the top-level window",
            LayoutSwitch.Targets(10, 10).SequenceEqual(new nint[] { 10 }));
        Check("Windows can notify a focused control without a foreground window",
            LayoutSwitch.Targets(0, 20).SequenceEqual(new nint[] { 20 }));
        Check("Windows posts nowhere when both windows are missing", LayoutSwitch.Targets(0, 0).Count == 0);

        var layouts = new nint[] { 0x0409, 0x0419, 0x0809 };
        Check("Windows chooses the Russian layout", LayoutSwitch.ChooseLanguage(layouts, 0x19) == 1);
        Check("Windows chooses the first English layout", LayoutSwitch.ChooseLanguage(layouts, 0x09) == 0);
        Check("Windows reports when the requested layout is not installed", LayoutSwitch.ChooseLanguage(new nint[] { 0x0409 }, 0x19) == -1);
        Check("Windows ignores an unknown language id", LayoutSwitch.ChooseLanguage(layouts, 0x07) == -1);
        return failed;
    }
}
