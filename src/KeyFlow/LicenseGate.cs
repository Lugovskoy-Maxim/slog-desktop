using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KeyFlow;

internal readonly record struct LicenseStatus(bool AllowsInput, string Title, string Detail, string? BlockMessage);

internal static class LicenseKeys
{
    public const int TrialDays = 14;

    public static string Issue(string term)
    {
        string payload = term.Equals("perpetual", StringComparison.OrdinalIgnoreCase)
            ? "slog|perpetual"
            : "slog|until|" + ParseDay(term).ToString("yyyy-MM-dd");
        return "SLOG1." + Base64Url(Encoding.UTF8.GetBytes(payload)) + "." + Base64Url(Sign(payload));
    }

    public static bool TryRead(string? key, DateTime utcNow, out string detail)
    {
        detail = "";
        if (string.IsNullOrWhiteSpace(key)) return false;
        string[] parts = key.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "SLOG1") return false;
        string payload;
        byte[] signature;
        try
        {
            payload = Encoding.UTF8.GetString(FromBase64Url(parts[1]));
            signature = FromBase64Url(parts[2]);
        }
        catch (FormatException) { return false; }
        byte[] expected = Sign(payload);
        if (signature.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(signature, expected))
            return false;
        if (payload == "slog|perpetual")
        {
            detail = "Ключ принят. Срок не ограничен.";
            return true;
        }
        const string prefix = "slog|until|";
        if (!payload.StartsWith(prefix, StringComparison.Ordinal) || !TryDay(payload[prefix.Length..], out DateOnly day))
            return false;
        if (DateOnly.FromDateTime(utcNow) > day) return false;
        detail = $"Ключ принят. Действует до {day:yyyy-MM-dd}.";
        return true;
    }

    private static DateOnly ParseDay(string term)
    {
        if (!TryDay(term, out DateOnly day))
            throw new FormatException("Укажите perpetual или дату ГГГГ-ММ-ДД.");
        return day;
    }

    private static bool TryDay(string text, out DateOnly day) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static byte[] Sign(string payload)
    {
        byte[] full = HMACSHA256.HashData(Encoding.UTF8.GetBytes(LicenseSecret.DevelopmentHmac), Encoding.UTF8.GetBytes(payload));
        return full.AsSpan(0, 16).ToArray();
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return Convert.FromBase64String(padded);
    }
}

internal static class LicenseGate
{
    public static Preferences StartTrialIfNeeded(SettingsStore store, Preferences settings)
    {
        settings.LicenseKey ??= "";
        if (settings.TrialStartedUtc is not null) return settings;
        var started = settings with { TrialStartedUtc = DateTime.UtcNow };
        try { store.Save(started); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return started;
    }

    public static LicenseStatus Evaluate(Preferences settings, DateTime utcNow)
    {
        if (LicenseKeys.TryRead(settings.LicenseKey, utcNow, out string licensed))
            return new LicenseStatus(true, "Лицензия активна", licensed, null);
        if (settings.TrialStartedUtc is not { } started)
            return new LicenseStatus(false, "Пробный период не начат", "Слог не смог записать дату начала пробного периода.",
                "Пробный период не начат. Перезапустите Слог.");
        DateTime start = started.Kind == DateTimeKind.Utc ? started : DateTime.SpecifyKind(started, DateTimeKind.Utc);
        DateTime end = start.AddDays(LicenseKeys.TrialDays);
        if (utcNow < end)
        {
            int days = Math.Max(1, (int)Math.Ceiling((end - utcNow).TotalDays));
            return new LicenseStatus(true, "Пробный период",
                $"Осталось {days} из {LicenseKeys.TrialDays} дн. Исправление ввода включено.", null);
        }
        return new LicenseStatus(false, "Нужна лицензия",
            "Пробный период закончился. Введите ключ, чтобы Слог снова исправлял ввод в других приложениях.",
            "Пробный период закончился. Откройте «Лицензия» и введите ключ.");
    }
}
