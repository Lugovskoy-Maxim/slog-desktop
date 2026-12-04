using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KeyFlow;

internal static class WindowsUpdateInstaller
{
    private static readonly Guid UpgradeCode = new("4FA99D57-7CF8-4B44-9C54-6A7037DF3701");

    public static Process Start(string path, Version expected)
    {
        Validate(path, expected);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
        {
            UseShellExecute = false
        };
        foreach (string argument in new[] { "/i", path, "/passive", "/norestart", "SLOG_RESTART=1" })
            start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("Windows не запустила установщик Слога.");
    }

    public static void Validate(string path, Version expected)
    {
        if (MsiOpenDatabase(path, 0, out uint database) != 0)
            throw new InvalidDataException("Windows не смогла открыть пакет обновления MSI.");
        try
        {
            if (!Guid.TryParse(Property(database, "UpgradeCode"), out Guid family) || family != UpgradeCode ||
                !Version.TryParse(Property(database, "ProductVersion"), out Version? package) ||
                package.Build < 0 || package.ToString(3) != expected.ToString(3))
                throw new InvalidDataException("Установщик не соответствует продукту или версии Слога в релизе.");
        }
        finally { MsiCloseHandle(database); }
    }

    private static string? Property(uint database, string name)
    {
        string sql = $"SELECT `Value` FROM `Property` WHERE `Property` = '{name}'";
        if (MsiDatabaseOpenView(database, sql, out uint view) != 0) return null;
        try
        {
            if (MsiViewExecute(view, 0) != 0 || MsiViewFetch(view, out uint record) != 0) return null;
            try
            {
                uint size = 128;
                var result = new StringBuilder((int)size);
                return MsiRecordGetString(record, 1, result, ref size) == 0 ? result.ToString() : null;
            }
            finally { MsiCloseHandle(record); }
        }
        finally { MsiCloseHandle(view); }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, nint persist, out uint database);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint database, string query, out uint view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder value, ref uint size);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);
}
