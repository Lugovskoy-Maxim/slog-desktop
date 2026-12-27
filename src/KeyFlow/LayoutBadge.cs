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
        using var fill = new SolidBrush(label == "RU" ? Color.FromArgb(176, 249, 203) : Color.FromArgb(193, 212, 255));
        using var shape = new GraphicsPath();
        shape.AddArc(0, 1, 12, 12, 180, 90);
        shape.AddArc(19, 1, 12, 12, 270, 90);
        shape.AddArc(19, 18, 12, 12, 0, 90);
        shape.AddArc(0, 18, 12, 12, 90, 90);
        shape.CloseFigure();
        graphics.FillPath(fill, shape);
        using var font = new Font("Arial", 19, FontStyle.Bold, GraphicsUnit.Pixel);
        using var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        graphics.DrawString(label, font, Brushes.Black, new RectangleF(-2, 0, 36, 32), align);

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
