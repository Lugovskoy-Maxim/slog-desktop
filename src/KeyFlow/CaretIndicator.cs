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
        Width = 48;
        Height = 26;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        IsHitTestVisible = false;
        label = new TextBlock
        {
            Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        plate = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2), Child = label
        };
        Content = plate;
        flash = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        flash.Tick += (_, _) =>
        {
            flash.Stop();
            plate.Background = resting;
        };
    }

    public void Move(string text, int x, int y, bool dark)
    {
        label.Text = text;
        resting = new SolidColorBrush(text == "RU"
            ? Color.FromRgb(36, 91, 66)
            : dark ? Color.FromRgb(70, 110, 150) : Color.FromRgb(41, 66, 93));
        if (!flash.IsEnabled) plate.Background = resting;
        Left = x + 8;
        Top = Math.Max(0, y - 28);
        if (!IsVisible) Show();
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
