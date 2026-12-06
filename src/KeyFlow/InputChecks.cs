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

        Check("selected text converts as a whole", TextRules.Convert("ghbdtn rfr ltkf", Alphabet.English) == "привет как дела");
        Check("russian quotes and a dash", TextRules.ApplyTypography("\"поиск\"") == "«поиск»" &&
            TextRules.ApplyTypography("уже -- готово") == "уже — готово" &&
            TextRules.ApplyTypography("а - б") == "а — б" &&
            TextRules.ApplyTypography("как-нибудь") == "как-нибудь");
        Check("a second space is swallowed", TextRules.SwallowExtraSpace(true, true) &&
            !TextRules.SwallowExtraSpace(true, false) && !TextRules.SwallowExtraSpace(false, true));
        Check("a phrase hotkey keeps the trailing space",
            LayoutRun.TryPlanHotkey("ghbdtn rfr ", "", out string removing, out string insertion) &&
            removing == "ghbdtn rfr " && insertion == "привет как ");
        Check("a phrase hotkey keeps the unfinished word in the suffix",
            LayoutRun.TryPlanHotkey("ghbdtn rfr ", "lt", out string withToken, out string withInsertion) &&
            withToken == "ghbdtn rfr lt" && withInsertion == "привет как де");

        var rules = new TextRules();
        var typing = new Preferences();
        rules.Configure(typing);
        Check("a wrong-layout phrase converts together",
            rules.ConvertPhrase("ghbdtn rfr ltkf", Alphabet.English, typing) == "привет как дела");
        Check("a real English phrase stays", rules.ConvertPhrase("hello world", Alphabet.English, typing) is null);
        Check("one word is not a phrase", rules.ConvertPhrase("ghbdtn", Alphabet.English, typing) is null);
        Check("accidental caps lock", rules.Correct("пРИВЕТ", Alphabet.Russian, typing)?.Text == "Привет" &&
            rules.Correct("hELLO", Alphabet.English, typing)?.Text == "Hello");
        Check("a shouted common word is lowered", rules.Correct("ПРИВЕТ", Alphabet.Russian, typing)?.Text == "привет");
        Check("names are not corrected", rules.IsName("максим") && rules.NameCount > 40 &&
            rules.Correct("Максим", Alphabet.Russian, typing) is null);
        Check("a name typed in the other layout is converted",
            rules.Correct("fyyf", Alphabet.English, typing)?.Text == "анна");
        Check("context prefers нужен in тут нежен поиск",
            rules.CorrectInPhrase("тут", "нежен", "поиск", Alphabet.Russian, typing) == "нужен");
        Check("тут нежен waits for the next word",
            rules.Correct("нежен", Alphabet.Russian, typing, "тут") is null);
        Check("a nominative pronoun keeps нежен",
            rules.CorrectInPhrase("он", "нежен", "поиск", Alphabet.Russian, typing) is null);
        Check("мне нежен is нужен from the previous word",
            rules.Correct("нежен", Alphabet.Russian, typing, "мне")?.Text == "нужен");
        var quoted = new TextRules();
        Check("quotes alternate", quoted.TypographyToken("\"") == "«" && quoted.TypographyToken("\"") == "»");

        var imported = SettingsImport.Merge(new Preferences { Exclusions = "old.exe", Replacements = "(c) = ©" },
            "# exclusions\nnotepad.exe\n# replacements\naddr = улица\n");
        Check("a file imports exclusions and replacements",
            imported.Exclusions.Contains("notepad.exe", StringComparison.Ordinal) &&
            imported.Exclusions.Contains("old.exe", StringComparison.Ordinal) &&
            imported.Replacements.Contains("addr = улица", StringComparison.Ordinal) &&
            imported.Replacements.Contains("(c) = ©", StringComparison.Ordinal));

        string family = LicenseKeys.Issue("family");
        const string machineA = "aaaaaaaaaaaaaaaa";
        const string machineB = "bbbbbbbbbbbbbbbb";
        const string machineC = "cccccccccccccccc";
        const string machineD = "dddddddddddddddd";
        Check("the first family computer is counted",
            LicenseKeys.TryClaim(family, machineA, now, out string one, out string firstDetail) &&
            firstDetail.Contains("1 из 3", StringComparison.Ordinal) && one != family);
        Check("the second computer is appended to the same key",
            LicenseKeys.TryClaim(one, machineB, now, out string two, out string secondDetail) &&
            secondDetail.Contains("2 из 3", StringComparison.Ordinal));
        Check("the same computer does not take another seat",
            LicenseKeys.TryClaim(two, machineB, now, out string same, out _) && same == two);
        Check("the third computer fills the family key",
            LicenseKeys.TryClaim(two, machineC, now, out string three, out string thirdDetail) &&
            thirdDetail.Contains("3 из 3", StringComparison.Ordinal));
        Check("a fourth computer is refused", !LicenseKeys.TryClaim(three, machineD, now, out _, out _));
        var familySettings = new Preferences { LicenseKey = two, MachineId = machineB, TrialStartedUtc = now.AddDays(-40) };
        Check("a listed family computer may type after the trial", LicenseGate.Evaluate(familySettings, now).AllowsInput);
        var outsider = familySettings with { MachineId = machineD, LicenseKey = three };
        Check("a computer outside the family key is blocked", !LicenseGate.Evaluate(outsider, now).AllowsInput);
        Check("a personal key still works beside family keys", LicenseKeys.TryRead(perpetual, now, out _));
        string brokenFamily = family[..^1] + (family[^1] == 'a' ? "b" : "a");
        Check("a changed family key is refused", !LicenseKeys.TryClaim(brokenFamily, machineA, now, out _, out _));
        Check("a password field is sensitive", FieldSensitivity.IsSensitive(true, null) &&
            FieldSensitivity.IsSensitive(false, "AXSecureTextField") &&
            FieldSensitivity.IsSensitive(false, null, "CardNumber") &&
            !FieldSensitivity.IsSensitive(false, null, "Search"));
        return failed;
    }
}
