using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using KeyFlow;

namespace Slog.Mac;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--verify-engine"])
        {
            var rules = new TextRules();
            var settings = new Preferences();
            rules.Configure(settings);
            return rules.Correct("ghbdtn", Alphabet.English, settings)?.Text == "привет" &&
                rules.Correct("teaa", Alphabet.English, settings, "football")?.Text == "team" &&
                rules.CorrectPrecedingLetter("Z", "хочу", settings) == "Я" &&
                rules.RussianCount > 1_400_000 && rules.ContextPairCount > 500_000 &&
                InputChecks.Failures().Count == 0 ? 0 : 1;
        }
        using var instance = new Mutex(true, "Slog.Mac.Desktop", out bool created);
        if (!created) return 0;
        return AppBuilder.Configure<SlogApplication>().UseAvaloniaNative().UseSkia().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class SlogApplication : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var profile = new SettingsStore(Path.Combine(home, "Library", "Application Support", "Slog"));
            var window = new SettingsWindow(new TextRules(), profile, () => desktop.Shutdown());
            bool background = desktop.Args?.Contains("--background") == true;
            // Keep the tray and event tap alive even when there is no visible window.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => window.StartDesktop(background));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
