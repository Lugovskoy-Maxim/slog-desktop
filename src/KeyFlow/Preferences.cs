using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KeyFlow;

internal enum ActionId { Convert, ChangeCase, Undo, Pause }

internal sealed record Preferences
{
    public bool Enabled { get; set; } = true;
    public bool AutoLayout { get; set; } = true;
    public bool AutoTypos { get; set; } = true;
    public bool ContextualTypos { get; set; } = true;
    public bool FixShift { get; set; } = true;
    public bool Expand { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string Words { get; set; } = "";
    public string Replacements { get; set; } = "(c) = ©\n(r) = ®\n<< = «\n>> = »\n-- = —";
    public string Exclusions { get; set; } = "";
    public string LicenseKey { get; set; } = "";
    public DateTime? TrialStartedUtc { get; set; }
    public Dictionary<ActionId, Shortcut> Shortcuts { get; set; } = DefaultShortcuts();

    public static Dictionary<ActionId, Shortcut> DefaultShortcuts() => new()
    {
        [ActionId.Convert] = new(3, 0x78),
        [ActionId.ChangeCase] = new(3, 0x79),
        [ActionId.Undo] = new(3, 0x7A),
        [ActionId.Pause] = new(3, 0x77)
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
    private readonly string path = Path.Combine(directory, "settings.json");
    public string? Warning { get; private set; }

    public Preferences Load()
    {
        try
        {
            if (!File.Exists(path)) return new();
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path));
            if (value is null || value.Words is null || value.Replacements is null ||
                value.Exclusions is null || value.Shortcuts is null ||
                Enum.GetValues<ActionId>().Any(id => !value.Shortcuts.TryGetValue(id, out var key) || !key.Valid) ||
                value.Shortcuts.Values.Distinct().Count() != value.Shortcuts.Count)
                throw new InvalidDataException();
            value.LicenseKey ??= "";
            return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Warning = "Настройки не удалось прочитать. Загружены значения по умолчанию.";
            return new();
        }
    }

    public void Save(Preferences settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(pending, path, overwrite: true);
        Warning = null;
    }
}
