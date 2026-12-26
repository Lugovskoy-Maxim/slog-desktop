using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KeyFlow;

internal enum ActionId { Convert, ChangeCase, Undo, Pause, Keep }

internal sealed record Preferences
{
    public bool Enabled { get; set; } = true;
    public bool AutoLayout { get; set; } = true;
    public bool AutoTypos { get; set; } = true;
    public bool ContextualTypos { get; set; } = true;
    public bool FixShift { get; set; } = true;
    public bool FixCapsLock { get; set; } = true;
    public bool FixDoubleSpace { get; set; } = true;
    public bool RussianTypography { get; set; } = true;
    public bool PhraseLayout { get; set; } = true;
    public bool OfferChoices { get; set; } = true;
    public bool SignalReplacements { get; set; } = true;
    public bool ShowCaretBadge { get; set; } = true;
    public bool StartHiddenOnMac { get; set; }
    public bool CompactMode { get; set; } = false;
    public bool FollowSystemTheme { get; set; } = true;
    public bool WizardCompleted { get; set; } = true;
    public bool Expand { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string Words { get; set; } = "";
    public string Replacements { get; set; } = "(c) = ©\n(r) = ®\n<< = «\n>> = »\n-- = —";
    public string Exclusions { get; set; } = "";
    public string LicenseKey { get; set; } = "";
    public string MachineId { get; set; } = "";
    public DateTime? TrialStartedUtc { get; set; }
    public Dictionary<ActionId, Shortcut> Shortcuts { get; set; } = DefaultShortcuts();

    public static Dictionary<ActionId, Shortcut> DefaultShortcuts() => new()
    {
        [ActionId.Convert] = new(3, 0x78),
        [ActionId.ChangeCase] = new(3, 0x79),
        [ActionId.Undo] = new(3, 0x7A),
        [ActionId.Pause] = new(3, 0x77),
        [ActionId.Keep] = new(3, 0x76)
    };
}

internal readonly record struct Shortcut(uint Modifiers, uint Key)
{
    public bool Valid => Modifiers is > 0 and <= 7 && (Modifiers & 3) != 0 &&
        (Key is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x70 and <= 0x7A);

    public override string ToString() => string.Concat(
        (Modifiers & 2) != 0 ? "Ctrl + " : "",
        (Modifiers & 1) != 0 ? "Alt + " : "",
        (Modifiers & 4) != 0 ? "Shift + " : "",
        Key >= 0x70 ? $"F{Key - 0x6F}" : ((char)Key).ToString());
}

internal sealed class SettingsStore(string directory)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string path = Path.Combine(directory, "settings.json");
    public string? Warning { get; private set; }
    public bool FirstRun { get; private set; }

    public Preferences Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                FirstRun = true;
                return new() { WizardCompleted = false };
            }
            using var input = File.OpenRead(path);
            var value = JsonSerializer.Deserialize<Preferences>(input, JsonOptions);
            if (value is null || value.Words is null || value.Replacements is null ||
                value.Exclusions is null || value.Shortcuts is null)
                throw new InvalidDataException();
            RepairShortcuts(value);
            value.LicenseKey ??= "";
            value.MachineId ??= "";
            return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Warning = "Настройки не удалось прочитать. Загружены значения по умолчанию.";
            return new();
        }
    }

    private static void RepairShortcuts(Preferences value)
    {
        Dictionary<ActionId, Shortcut> defaults = Preferences.DefaultShortcuts();
        foreach (ActionId id in Enum.GetValues<ActionId>())
            if (!value.Shortcuts.TryGetValue(id, out Shortcut key) || !key.Valid)
                value.Shortcuts[id] = defaults[id];
        var used = new HashSet<Shortcut>();
        foreach (ActionId id in Enum.GetValues<ActionId>())
        {
            if (used.Add(value.Shortcuts[id])) continue;
            Shortcut free = defaults[id];
            for (uint key = 0x70; key <= 0x7A; key++)
            {
                var candidate = new Shortcut(3, key);
                if (used.Contains(candidate)) continue;
                free = candidate;
                break;
            }
            value.Shortcuts[id] = free;
            used.Add(free);
        }
    }

    public void Save(Preferences settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".tmp";
        using (var output = File.Create(pending))
            JsonSerializer.Serialize(output, settings, JsonOptions);
        File.Move(pending, path, overwrite: true);
        Warning = null;
    }
}

internal static class FieldSensitivity
{
    private static readonly string[] Markers =
    [
        "password", "passwd", "secret", "pin", "cvv", "cvc", "ssn", "creditcard", "cardnumber", "otp"
    ];

    public static bool IsSensitive(bool isPassword, string? subrole, params string?[] labels)
    {
        if (isPassword || subrole == "AXSecureTextField") return true;
        foreach (string? label in labels)
        {
            if (string.IsNullOrWhiteSpace(label)) continue;
            string value = label.ToLowerInvariant();
            foreach (string marker in Markers)
                if (value.Contains(marker, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}

internal static class SettingsImport
{
    internal readonly record struct WordImport(string Text, int Added, int Duplicates, int Invalid)
    {
        public string Summary => $"Добавлено {Added:N0}, повторов {Duplicates:N0}, некорректных записей {Invalid:N0}." +
            (Added > 0 ? " Нажмите «Сохранить»." : "");
    }

    public static WordImport MergeWords(string draft, string incoming)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in Tokens(draft)) known.Add(word.Replace('’', '\''));
        var result = new System.Text.StringBuilder();
        int added = 0, duplicates = 0, invalid = 0;
        foreach (var word in Tokens(incoming))
        {
            if (word.Length > 60 || TextRules.GetAlphabet(word) == Alphabet.Other) { invalid++; continue; }
            if (!known.Add(word.Replace('’', '\''))) { duplicates++; continue; }
            if (added++ == 0) result.Append(draft);
            if (result.Length > 0 && result[^1] != '\n') result.AppendLine();
            result.Append(word);
        }
        return new(added == 0 ? draft : result.ToString(), added, duplicates, invalid);
    }

    private static IEnumerable<string> Tokens(string text)
    {
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !char.IsWhiteSpace(text[i])) continue;
            if (i > start) yield return text[start..i];
            start = i + 1;
        }
    }

    public static Preferences Merge(Preferences current, string fileText)
    {
        var exclusions = new List<string>(TextRules.Lines(current.Exclusions));
        var rules = new List<string>(TextRules.Lines(current.Replacements));
        string section = "";
        foreach (string raw in fileText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('#'))
            {
                string title = raw.TrimStart('#').Trim().ToLowerInvariant();
                if (title.Contains("excl") || title.Contains("исключ")) section = "exclusions";
                else if (title.Contains("replace") || title.Contains("замен")) section = "replacements";
                continue;
            }
            if (TextRules.TryReadRule(raw, out string trigger, out string value))
                rules.Add(trigger + " = " + value);
            else if (section == "replacements")
                continue;
            else if (raw.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !raw.Contains(' '))
                exclusions.Add(raw);
        }
        return current with
        {
            Exclusions = string.Join('\n', exclusions.Distinct(StringComparer.OrdinalIgnoreCase)),
            Replacements = string.Join('\n', rules.Distinct(StringComparer.Ordinal))
        };
    }
}
