using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace KeyFlow;

internal sealed class CaretIndicator : Window
{
    private readonly Border plate;
    private readonly TextBlock label;
    private readonly DispatcherTimer flash;
    private Brush resting = Brushes.Transparent;

    public CaretIndicator()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 34;
        Height = 20;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        IsHitTestVisible = false;
        label = new TextBlock
        {
            Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        plate = new Border
        {
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Brushes.White, Child = label
        };
        Content = plate;
        flash = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        flash.Tick += (_, _) =>
        {
            flash.Stop();
            plate.Background = resting;
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    // Caret and monitor bounds are in physical pixels, including negative monitor origins.
    internal static void Place(Window window, Win32.CaretPoint caret, bool above)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(caret.X, caret.Y)).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        int width = (int)Math.Ceiling(window.Width * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(window.Height * dpi.DpiScaleY);
        int gap = (int)Math.Ceiling(6 * dpi.DpiScaleY);
        int top = caret.Y - height - gap, bottom = caret.Y + caret.Height + gap;
        int y = (above || bottom + height > area.Bottom) && top >= area.Top ? top : bottom;
        int x = caret.X + (above ? gap : -gap);
        SetWindowPos(handle, 0, Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height)), 0, 0, 0x15); // no resize, activation or z-order change
        if (!window.IsVisible) window.Show();
    }

    public void Move(string text, Win32.CaretPoint caret, bool dark)
    {
        if (label.Text != text || !IsVisible)
        {
            label.Text = text;
            resting = new SolidColorBrush(text == "RU" ? Color.FromRgb(25, 99, 73) : Color.FromRgb(50, 67, 144));
            if (!flash.IsEnabled) plate.Background = resting;
        }
        plate.BorderBrush = dark ? Brushes.LightGray : Brushes.White;
        Place(this, caret, true);
    }

    public void HideBadge()
    {
        if (IsVisible) Hide();
    }

    public void Flash()
    {
        plate.Background = new SolidColorBrush(Color.FromRgb(51, 144, 236));
        flash.Stop();
        flash.Start();
    }
}
