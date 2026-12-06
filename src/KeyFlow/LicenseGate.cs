using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KeyFlow;

internal readonly record struct LicenseStatus(bool AllowsInput, string Title, string Detail, string? BlockMessage);

internal static class LicenseKeys
{
    public const int TrialDays = 14;

    public const int FamilySeats = 3;

    public static string Issue(string term)
    {
        string payload = term.Equals("perpetual", StringComparison.OrdinalIgnoreCase) ? "slog|perpetual"
            : term.Equals("family", StringComparison.OrdinalIgnoreCase) ? FamilyPayload(null, [])
            : term.StartsWith("family:", StringComparison.OrdinalIgnoreCase)
                ? FamilyPayload(ParseDay(term[7..]), [])
                : "slog|until|" + ParseDay(term).ToString("yyyy-MM-dd");
        return Pack(payload);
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

    public readonly record struct FamilyLicense(DateOnly? Until, string[] Machines)
    {
        public int Used => Machines.Length;
        public bool Includes(string machineId) =>
            Machines.Any(id => id.Equals(machineId, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryClaim(string? key, string machineId, DateTime utcNow, out string updatedKey, out string detail)
    {
        updatedKey = "";
        detail = "";
        if (!MachineIds.IsValid(machineId))
        {
            detail = "Не удалось определить этот компьютер.";
            return false;
        }
        if (TryReadFamily(key, utcNow, out FamilyLicense family, out detail, out bool familyShaped))
        {
            string id = machineId.ToLowerInvariant();
            if (family.Includes(id))
            {
                updatedKey = key!.Trim();
                detail = FamilyText(family);
                return true;
            }
            if (family.Used >= FamilySeats)
            {
                detail = "Семейный ключ уже записан на 3 компьютера. Этот компьютер в список не входит.";
                return false;
            }
            string[] machines = family.Machines.Append(id).ToArray();
            updatedKey = Pack(FamilyPayload(family.Until, machines));
            detail = FamilyText(new FamilyLicense(family.Until, machines));
            return true;
        }
        if (familyShaped) return false;
        if (!TryRead(key, utcNow, out detail)) return false;
        updatedKey = key!.Trim();
        return true;
    }

    public static bool TryReadFamily(string? key, DateTime utcNow, out FamilyLicense license, out string detail, out bool familyShaped)
    {
        license = default;
        detail = "";
        familyShaped = false;
        if (!TryPayload(key, out string payload, out bool signed) || !payload.StartsWith("slog|family|", StringComparison.Ordinal))
            return false;
        familyShaped = true;
        if (!signed)
        {
            detail = "Подпись семейного ключа не совпала.";
            return false;
        }
        string[] parts = payload.Split('|');
        if (parts.Length < 4 || parts[2] != FamilySeats.ToString(CultureInfo.InvariantCulture))
        {
            detail = "Семейный ключ должен быть на 3 компьютера.";
            return false;
        }
        int machineAt;
        DateOnly? until = null;
        if (parts[3] == "perpetual") machineAt = 4;
        else if (parts[3] == "until" && parts.Length >= 5 && TryDay(parts[4], out DateOnly day))
        {
            until = day;
            machineAt = 5;
            if (DateOnly.FromDateTime(utcNow) > day)
            {
                detail = "Срок семейного ключа закончился.";
                return false;
            }
        }
        else
        {
            detail = "Семейный ключ повреждён.";
            return false;
        }
        if (parts.Length - machineAt > FamilySeats)
        {
            detail = "В семейном ключе больше трёх компьютеров.";
            return false;
        }
        var machines = new string[parts.Length - machineAt];
        for (int index = 0; index < machines.Length; index++)
        {
            if (!MachineIds.IsValid(parts[machineAt + index]))
            {
                detail = "В семейном ключе повреждён идентификатор компьютера.";
                return false;
            }
            machines[index] = parts[machineAt + index].ToLowerInvariant();
        }
        if (machines.Distinct(StringComparer.Ordinal).Count() != machines.Length)
        {
            detail = "Семейный ключ повторяет один и тот же компьютер.";
            return false;
        }
        license = new FamilyLicense(until, machines);
        detail = FamilyText(license);
        return true;
    }

    private static string FamilyPayload(DateOnly? until, string[] machines)
    {
        string head = until is { } day
            ? "slog|family|3|until|" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "slog|family|3|perpetual";
        return machines.Length == 0 ? head : head + "|" + string.Join('|', machines);
    }

    private static string FamilyText(FamilyLicense license)
    {
        string term = license.Until is { } day ? $" до {day:yyyy-MM-dd}" : "";
        return $"Семейная лицензия{term}: {license.Used} из {FamilySeats}. " +
            "Второй компьютер учитывается, когда на нём активируют уже обновлённый ключ: " +
            "идентификатор этого компьютера дописывается в ключ и подписывается тем же HMAC. " +
            "Скопируйте ключ с экрана «Лицензия» на следующий компьютер.";
    }

    private static string Pack(string payload) =>
        "SLOG1." + Base64Url(Encoding.UTF8.GetBytes(payload)) + "." + Base64Url(Sign(payload));

    private static bool TryPayload(string? key, out string payload, out bool signed)
    {
        payload = "";
        signed = false;
        if (string.IsNullOrWhiteSpace(key)) return false;
        string[] parts = key.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "SLOG1") return false;
        byte[] signature;
        try
        {
            payload = Encoding.UTF8.GetString(FromBase64Url(parts[1]));
            signature = FromBase64Url(parts[2]);
        }
        catch (FormatException) { return false; }
        byte[] expected = Sign(payload);
        signed = signature.Length == expected.Length && CryptographicOperations.FixedTimeEquals(signature, expected);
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
        bool save = false;
        if (!MachineIds.IsValid(settings.MachineId))
        {
            settings = settings with { MachineId = MachineIds.Create() };
            save = true;
        }
        if (settings.TrialStartedUtc is null)
        {
            settings = settings with { TrialStartedUtc = DateTime.UtcNow };
            save = true;
        }
        if (!save) return settings;
        try { store.Save(settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return settings;
    }

    public static LicenseStatus Evaluate(Preferences settings, DateTime utcNow)
    {
        if (LicenseKeys.TryReadFamily(settings.LicenseKey, utcNow, out LicenseKeys.FamilyLicense family, out string familyDetail, out bool familyShaped))
        {
            if (MachineIds.IsValid(settings.MachineId) && family.Includes(settings.MachineId))
                return new LicenseStatus(true, "Семейная лицензия", familyDetail, null);
            if (TrialAllows(settings, utcNow, out LicenseStatus trial)) return trial;
            string blocked = family.Used >= LicenseKeys.FamilySeats
                ? "Семейный ключ уже используется на 3 компьютерах."
                : "Активируйте семейный ключ на этом компьютере. Место записывается в ключ при активации.";
            return new LicenseStatus(false, "Нужна лицензия", blocked, "Семейный ключ не включает этот компьютер.");
        }
        if (familyShaped)
            return new LicenseStatus(false, "Нужна лицензия", familyDetail, "Семейный ключ не подошёл.");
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

    private static bool TrialAllows(Preferences settings, DateTime utcNow, out LicenseStatus status)
    {
        status = default;
        if (settings.TrialStartedUtc is not { } started) return false;
        DateTime start = started.Kind == DateTimeKind.Utc ? started : DateTime.SpecifyKind(started, DateTimeKind.Utc);
        DateTime end = start.AddDays(LicenseKeys.TrialDays);
        if (utcNow >= end) return false;
        int days = Math.Max(1, (int)Math.Ceiling((end - utcNow).TotalDays));
        status = new LicenseStatus(true, "Пробный период",
            $"Осталось {days} из {LicenseKeys.TrialDays} дн. Исправление ввода включено.", null);
        return true;
    }
}

internal static class MachineIds
{
    public static bool IsValid(string? id) =>
        id is { Length: 16 } && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    public static string Create() => Guid.NewGuid().ToString("N")[..16];
}
