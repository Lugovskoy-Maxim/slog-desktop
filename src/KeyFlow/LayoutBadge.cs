using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace KeyFlow;

internal static class LayoutBadge
{
    public static string Label(nint keyboardLayout)
    {
        if (keyboardLayout == 0) return "—";
        try
        {
            string language = CultureInfo.GetCultureInfo((int)((long)keyboardLayout & 0xFFFF)).TwoLetterISOLanguageName;
            return language.Length == 2 && language != "iv" ? language.ToUpperInvariant() : "—";
        }
        catch (CultureNotFoundException) { return "—"; }
    }

    public static Icon Create(string label)
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var fill = new SolidBrush(label == "RU" ? Color.FromArgb(36, 91, 66) : Color.FromArgb(41, 66, 93));
        graphics.FillRectangle(fill, 1, 2, 30, 28);
        using var font = new Font("Segoe UI", 16, FontStyle.Bold, GraphicsUnit.Pixel);
        using var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        graphics.DrawString(label, font, Brushes.White, new RectangleF(0, 0, 32, 32), align);

        nint handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
