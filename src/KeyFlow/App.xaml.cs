using System;
using System.IO;
using System.Threading;
using System.Windows;

namespace KeyFlow;

public partial class App : Application
{
    private const string MutexName = @"Local\KeyFlow.Desktop";
    private const string ShowEventName = @"Local\Slog.Desktop.Show";
    private const string ExitEventName = @"Local\Slog.Desktop.Exit";
    private Mutex? instance;
    private EventWaitHandle? showEvent;
    private EventWaitHandle? exitEvent;
    private RegisteredWaitHandle? showWait;
    private RegisteredWaitHandle? exitWait;
    private bool ownsInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
#if DEBUG
            if (e.Args is [var editorCase, var reportFile] && editorCase is "--verify-notepad" or "--verify-chrome" &&
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Shutdown(await new Verification(new TextRules()).VerifyDesktopEditor(reportFile, editorCase == "--verify-chrome"));
                return;
            }
            if (e.Args is ["--verify-updater", var updaterReport])
            {
                Shutdown(await UpdateVerification.VerifyAsync(updaterReport));
                return;
            }
            if (e.Args is ["--verify-live-upgrade", var upgradeReport])
            {
                Shutdown(await UpdateVerification.VerifyLiveUpgradeAsync(upgradeReport));
                return;
            }
            if (e.Args is ["--verify-demo", var demoReport])
            {
                Shutdown(new Verification(new TextRules()).VerifyDemo(demoReport));
                return;
            }
            if (e.Args is ["--render-preview", var imagePath])
            {
                new Verification(new TextRules()).RenderPreview(imagePath);
                Shutdown();
                return;
            }
            if (e.Args is ["--verify-words", var dictionaryReport])
            {
                Shutdown(new Verification(new TextRules()).RunDictionaries(dictionaryReport));
                return;
            }
            if (e.Args is ["--verify-editor"])
            {
                Verification.ShowExternalEditor();
                return;
            }
            if (e.Args is ["--verify", var reportPath])
            {
                var test = new Verification(new TextRules());
                int result = await test.Run(reportPath);
                Shutdown(result);
                return;
            }
#endif
            if (Array.Exists(e.Args, value => value == "--exit"))
            {
                if (Signal(ExitEventName)) WaitForInstanceExit();
                Shutdown();
                return;
            }

            bool background = Array.Exists(e.Args, value => value == "--background");
            instance = new Mutex(true, MutexName, out bool created);
            ownsInstance = created;
            if (!created)
            {
                if (!background && !Signal(ShowEventName))
                    MessageBox.Show("Слог уже запущен. Откройте окно из области уведомлений Windows.", "Слог");
                Shutdown();
                return;
            }

            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            var storage = new SettingsStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyFlow"));
            var window = new MainWindow(new TextRules(), storage);
            MainWindow = window;
            showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
                (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
            exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent,
                (_, _) => Dispatcher.BeginInvoke(window.ExitApplication), null, Timeout.Infinite, true);
            if (!background) window.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show("Не удалось запустить Слог. " + error.Message, "Слог", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        showWait?.Unregister(null);
        exitWait?.Unregister(null);
        showEvent?.Dispose();
        exitEvent?.Dispose();
        if (ownsInstance) instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow window) window.AllowClose();
        base.OnSessionEnding(e);
    }

    private static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return false;
        using (handle) return handle.Set();
    }

    private static void WaitForInstanceExit()
    {
        if (!Mutex.TryOpenExisting(MutexName, out var mutex)) return;
        using (mutex)
        {
            try { if (mutex.WaitOne(TimeSpan.FromSeconds(5))) mutex.ReleaseMutex(); }
            catch (AbandonedMutexException) { mutex.ReleaseMutex(); }
        }
    }
}
