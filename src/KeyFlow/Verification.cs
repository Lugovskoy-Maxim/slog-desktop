#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KeyFlow;

internal sealed class Verification(TextRules rules)
{
    private readonly List<string> report = [];
    private bool passed = true;

    public async Task<int> VerifyDesktopEditor(string path, bool browser)
    {
        string folder = Path.Combine(Path.GetTempPath(), "Slog-test", Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(folder);
        store.Save(new Preferences { SignalReplacements = false, ShowCaretBadge = false });
        var window = new MainWindow(rules, store, testInput: true);
        window.Show();
        string name = browser ? "Chrome" : "Notepad";
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
        if (browser)
        {
            string page = Path.Combine(folder, "input.html");
            File.WriteAllText(page, "<title>Slog editor test</title><textarea aria-label='Slog test' autofocus></textarea>");
            start.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"Google\Chrome\Application\chrome.exe");
            start.ArgumentList.Add("--user-data-dir=" + Path.Combine(folder, "profile"));
            start.ArgumentList.Add("--no-first-run");
            start.ArgumentList.Add("--no-default-browser-check");
            start.ArgumentList.Add("--force-renderer-accessibility");
            start.ArgumentList.Add("--app=" + new Uri(page).AbsoluteUri);
        }
        using var editor = Process.Start(start)!;
        try
        {
            for (int i = 0; i < 100 && Win32.Focus().Process != editor.Id; i++) await Task.Delay(100);
            await Task.Delay(browser ? 3000 : 800);
            if (Win32.Focus().Process == editor.Id && Win32.Focus().Alphabet != Alphabet.English)
            {
                Win32.SwitchLayout(Win32.Focus(), Alphabet.English);
                await Task.Delay(600);
            }
            var focus = Win32.Focus();
            if (editor.HasExited || focus.Process != editor.Id || focus.Alphabet != Alphabet.English)
                throw new InvalidOperationException($"{name} requires foreground and English input. PID {focus.Process}/{editor.Id}, layout {focus.Alphabet}");
            if (browser && !await Task.Run(() => AutomationElement.FocusedElement.Current.Name == "Slog test"))
                throw new InvalidOperationException("Chrome textarea is not focused");
            string expected = "";
            foreach (var (typed, result) in new[] {
                ("recieve", "receive"), ("black", "black"), ("teaa", "tea"),
                ("ghbdtn", "привет"), ("hfcrklfrf", "раскладка"), ("z|yt gjybvf.", "я не понимаю") })
            {
                if (typed.Contains('|'))
                {
                    if (!focus.SameControl(Win32.Focus()) || !Win32.SwitchLayout(Win32.Focus(), Alphabet.English))
                        throw new InvalidOperationException("Failed to prepare mixed layout test");
                    await Task.Delay(600);
                }
                foreach (char ch in typed + " ")
                {
                    if (!focus.SameControl(Win32.Focus())) throw new InvalidOperationException("Editor lost focus");
                    if (ch == '|')
                    {
                        if (!Win32.InjectTestKeys([.. Tap(0x20)])) throw new InvalidOperationException("Space failed");
                        await Task.Delay(200);
                        if (!focus.SameControl(Win32.Focus()) || !Win32.SwitchLayout(Win32.Focus(), Alphabet.Russian))
                            throw new InvalidOperationException("Failed to switch to Russian");
                        await Task.Delay(600);
                        continue;
                    }
                    ushort key = ch == '.' ? (ushort)0xBE : char.ToUpperInvariant(ch);
                    if (!Win32.InjectTestKeys([.. Tap(key)]))
                        throw new InvalidOperationException($"{name} lost focus or input failed");
                    await Task.Delay(75);
                }
                expected += result + " ";
                await Task.Delay(650);
                string actual = await Task.Run(() =>
                {
                    var element = AutomationElement.FocusedElement;
                    if (element.Current.ProcessId != editor.Id) throw new InvalidOperationException("Unexpected foreground");
                    if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value)) return ((ValuePattern)value).Current.Value;
                    return ((TextPattern)element.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1).TrimEnd('\r', '\n');
                });
                var layout = Win32.Focus().Alphabet;
                var expectedLayout = result is "привет" or "раскладка" or "я не понимаю" ? Alphabet.Russian : Alphabet.English;
                Check($"{name} {typed}: expected [{expected}], got [{actual}], layout {layout}",
                    actual == expected && layout == expectedLayout);
            }
        }
        catch (Exception ex) { Check(ex.ToString(), false); }
        finally
        {
            if (!editor.HasExited) editor.Kill(entireProcessTree: true);
            File.WriteAllLines(path, report);
            window.AllowClose();
            window.Close();
        }
        return passed ? 0 : 1;
    }

    public int RunDictionaries(string path)
    {
        CheckDictionaries(new Preferences { AutoTypos = true });
        File.WriteAllLines(path, report);
        return passed ? 0 : 1;
    }

    public int VerifyDemo(string path)
    {
        var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "Slog-test", Guid.NewGuid().ToString("N")));
        store.Save(new Preferences());
        var window = new MainWindow(rules, store, testInput: true) { ShowActivated = false };
        window.Show();
        try
        {
            window.Demo.Text = "Z хочу";
            window.Demo.CaretIndex = window.Demo.Text.Length;
            Check("mixed layout in the real demo editor", window.CorrectDemoWord() && window.Demo.Text == "Я хочу ");
            window.Demo.AppendText("чтобы ты все исправил");
            window.Demo.CaretIndex = window.Demo.Text.Length;
            Check("undo preserves the rest of the sentence", window.UndoDemo() && window.Demo.Text == "Z хочу чтобы ты все исправил");
            Check("edit can only be undone once", !window.UndoDemo());
            window.Demo.Text = "z не понимаю";
            window.Demo.CaretIndex = window.Demo.Text.Length;
            Check("pasted mixed sentence", window.CorrectDemoWord() && window.Demo.Text == "я не понимаю ");
            Check("undo mixed sentence", window.UndoDemo() && window.Demo.Text == "z не понимаю ");
            window.Demo.Clear();
            var sample = window.DemoExamples.Children.OfType<Button>().Single(b => b.Content as string == "z не понимаю");
            sample.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("sample shows correction and undo", window.Demo.Text == "я не понимаю " &&
                window.UndoDemoButton.IsVisible && !window.DemoExamples.IsVisible);
            window.Width = 620;
            window.UpdateLayout();
            Check("narrow window preserves example and page", window.MenuWidth.ActualWidth == 68 &&
                window.Overview.IsVisible && window.Demo.Text == "я не понимаю " && window.Demo.ActualWidth > 200);
            window.UndoDemoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("inline undo restores input", window.Demo.Text == "z не понимаю " && !window.UndoDemoButton.IsVisible);
            window.Width = 1020;
            window.UpdateLayout();
            Check("expanded navigation preserves text", window.MenuWidth.ActualWidth == 218 && window.Demo.Text == "z не понимаю ");
            window.ToggleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.CheckDemo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("paused demo leaves text untouched", window.Demo.Text == "z не понимаю " &&
                window.DemoFeedback.Text.Contains("Возобновите", StringComparison.Ordinal));
        }
        finally { window.AllowClose(); window.Close(); }
        File.WriteAllLines(path, report);
        return passed ? 0 : 1;
    }

    public void RenderPreview(string path)
    {
        var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "Slog-preview", Guid.NewGuid().ToString("N")));
        store.Save(new Preferences());
        var window = new MainWindow(rules, store, testInput: true) { ShowActivated = false };
        window.Show();
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                window.Paint(dark);
                window.UpdateLayout();
                Capture(window, dark ? Path.ChangeExtension(path, "dark.png") : path);
            }
            window.Width = 620;
            window.Height = 690;
            window.Demo.Text = "z не понимаю";
            window.Demo.CaretIndex = window.Demo.Text.Length;
            window.CorrectDemoWord();
            window.UpdateLayout();
            Capture(window, Path.ChangeExtension(path, "narrow.png"));
        }
        finally { window.AllowClose(); window.Close(); }
    }

    public async Task<int> Run(string path)
    {
        var store = new SettingsStore(Path.Combine(Path.GetDirectoryName(path)!, "test-profile"));
        var settings = new Preferences
        {
            AutoTypos = true,
            Shortcuts = new()
            {
                [ActionId.Convert] = new(6, 0x71),
                [ActionId.ChangeCase] = new(6, 0x72),
                [ActionId.Undo] = new(6, 0x73),
                [ActionId.Pause] = new(6, 0x74)
            }
        };

        try
        {
            CheckDictionaries(settings);
            store.Save(settings with { Words = "тестослов\nmyterm", Exclusions = "sample.exe" });
            var reloaded = store.Load();
            Check("saved settings roundtrip", reloaded.Words == "тестослов\nmyterm" &&
                reloaded.Exclusions == "sample.exe" && reloaded.Shortcuts[ActionId.ChangeCase].Key == 0x72);

            var window = new MainWindow(rules, store, testInput: true)
            {
                Title = "KeyFlow — интеграционная проверка", Topmost = true
            };
            window.Show();
            window.Activate();
            window.Demo.Focus();
            for (int i = 0; i < 160 && Win32.Focus().Process != Environment.ProcessId; i++)
                await Task.Delay(100);
            await Task.Delay(300);
            Check("editor window foreground", Win32.Focus().Process == Environment.ProcessId);
            if (Win32.Focus().Process != Environment.ProcessId) return 1;
            Capture(window, Path.ChangeExtension(path, ".png"));

            await Prepare("");
            Win32.InjectTestKeys([.. Tap(0x47, 0x48, 0x42, 0x44, 0x54, 0x4E, 0x20)]);
            await WaitFor("привет ", "automatic correction");
            Check("Windows layout switched to Russian", Win32.Focus().Alphabet == Alphabet.Russian);
            Hotkey(0x73);
            await WaitFor("ghbdtn ", "global undo");
            Check("undo restored input layout", Win32.Focus().Alphabet == Alphabet.English);

            await Prepare("ghbdtn");
            Win32.InjectTestKeys([.. Tap(0x20)]);
            await WaitFor("привет ", "space corrects text already present in the demo field");

            await Prepare("black teaa");
            Win32.InjectTestKeys([.. Tap(0x20)]);
            await WaitFor("black tea ", "demo uses the model for text already in the field");

            await Prepare("Z хочу");
            Win32.InjectTestKeys([.. Tap(0x20)]);
            await WaitFor("Я хочу ", "demo fixes a preceding wrong-layout letter");
            window.Demo.AppendText("всё исправить");
            window.Demo.CaretIndex = window.Demo.Text.Length;
            Hotkey(0x73);
            await WaitFor("Z хочу всё исправить", "demo undo preserves text typed after the replacement");

            await Prepare("");
            Win32.InjectTestKeys([.. Tap(0x47, 0x48, 0x42, 0x44, 0x54, 0x4E)]);
            Hotkey(0x71);
            await WaitFor("привет", "global hotkey converts last word");

            await Prepare("ghbdtn");
            window.Demo.SelectAll();
            Hotkey(0x71);
            await WaitFor("привет", "global hotkey converts selection");

            await Prepare("привет");
            window.Demo.SelectAll();
            Hotkey(0x72);
            await WaitFor("ПРИВЕТ", "global hotkey toggles case");

            await Prepare("");
            Win32.InjectTestKeys([.. Tap(0xBD, 0xBD, 0x20)]);
            await WaitFor("— ", "custom replacement");

            await Prepare("");
            Hotkey(0x74);
            await Task.Delay(200);
            Win32.InjectTestKeys([.. Tap(0x47, 0x48, 0x42, 0x44, 0x54, 0x4E, 0x20)]);
            await WaitFor("ghbdtn ", "paused input unchanged");
            Hotkey(0x74);
            await Task.Delay(200);

            var password = new PasswordBox();
            var passwordWindow = new Window { Owner = window, Content = password, Width = 320, Height = 140, Topmost = true };
            AutomationProperties.SetAutomationId(password, "KeyFlowDemo");
            passwordWindow.Show();
            passwordWindow.Activate();
            password.Focus();
            await Task.Delay(250);
            Win32.SwitchLayout(Win32.Focus(), Alphabet.English);
            await Task.Delay(150);
            Win32.InjectTestKeys([.. Tap(0x47, 0x48, 0x42, 0x44, 0x54, 0x4E, 0x20)]);
            await Task.Delay(200);
            Check("password left untouched", password.Password == "ghbdtn ");
            passwordWindow.Close();

            window.TestSettings(settings with { Exclusions = "keyflow.exe" });
            await Prepare("");
            Win32.InjectTestKeys([.. Tap(0x47, 0x48, 0x42, 0x44, 0x54, 0x4E, 0x20)]);
            await WaitFor("ghbdtn ", "excluded app left untouched");
            window.TestSettings(settings);
            await VerifyExternalEditor();
            window.Hide();

            async Task Prepare(string value)
            {
                window.Activate();
                window.Demo.Focus();
                Win32.SwitchLayout(Win32.Focus(), Alphabet.English);
                Win32.InjectTestKeys([.. Tap(0x1B)]);
                await Task.Delay(260);
                window.Demo.Text = value;
                window.Demo.CaretIndex = value.Length;
            }

            async Task WaitFor(string value, string step)
            {
                for (int i = 0; i < 30 && window.Demo.Text != value; i++) await Task.Delay(35);
                await Task.Delay(180);
                Check(step + $" (got [{window.Demo.Text}])", window.Demo.Text == value);
            }
        }
        catch (Exception error) { Check(error.ToString(), false); }
        finally
        {
            File.WriteAllLines(path, report);
        }
        return passed ? 0 : 1;

    }

    private void CheckDictionaries(Preferences settings)
    {
        rules.Configure(settings);
        Check($"dictionary sizes (RU {rules.RussianCount:N0}, EN {rules.EnglishCount:N0})",
            rules.EnglishCount > 160_000 && rules.RussianCount > 1_400_000);
        Check($"typo table sizes (RU {rules.RussianCorrectionCount:N0}, EN {rules.EnglishCorrectionCount:N0})",
            rules.RussianCorrectionCount > 400 && rules.EnglishCorrectionCount > 50_000);
        Check($"context model size ({rules.ContextPairCount:N0})", rules.ContextPairCount > 100_000);

        Expected("ghbdtn", Alphabet.English, "привет");
        Expected("Ghbdtn!", Alphabet.English, "Привет!");
        Expected("руддщ", Alphabet.Russian, "hello");
        Expected("yt", Alphabet.English, "не");
        Expected("ПРивет", Alphabet.Russian, "Привет");
        Expected("thannk", Alphabet.English, "thank");
        Expected("Teh", Alphabet.English, "The");
        Expected("recieve", Alphabet.English, "receive");
        Expected("definately.", Alphabet.English, "definitely.");
        Expected("Пожалуста", Alphabet.Russian, "Пожалуйста");
        Expected("вобщем", Alphabet.Russian, "в общем");
        Expected("Комисия", Alphabet.Russian, "Комиссия");
        Expected("Приложние", Alphabet.Russian, "Приложение");
        Expected("расклдака", Alphabet.Russian, "раскладка");
        Expected("изза", Alphabet.Russian, "из-за");

        foreach (string word in new[] { "переосвидетельствования", "высокопроизводительных", "маркетплейсами", "кешированием" })
        {
            Expected(TextRules.Convert(word, Alphabet.Russian), Alphabet.English, word);
            Expected(word, Alphabet.Russian, null);
        }
        foreach (string word in new[] { "electroencephalography", "normalisation", "hydrodynamically", "codebase", "can't" })
        {
            Expected(TextRules.Convert(word, Alphabet.English), Alphabet.Russian, word);
            Expected(word, Alphabet.English, null);
        }

        rules.Configure(settings with { Words = "ghbdtn почта Редкотестарь" });
        Expected("ghbdtn", Alphabet.English, null);
        Expected("редкотстарь", Alphabet.Russian, "редкотестарь");
        Expected("редкотесттарь", Alphabet.Russian, "редкотестарь");
        Expected("редкотестирь", Alphabet.Russian, "редкотестарь");
        Expected("редкотестраь", Alphabet.Russian, "редкотестарь");
        Expected(TextRules.Convert("Редкотестарь", Alphabet.Russian), Alphabet.English, "Редкотестарь");
        rules.Configure(settings);
        Check("typo toggle respected", rules.Correct("вобщем", Alphabet.Russian, settings with { AutoTypos = false }) is null);
        Check("layout toggle respected", rules.Correct("ghbdtn", Alphabet.English, settings with { AutoLayout = false }) is null);
        Check("custom expansion priority", rules.Correct("--", Alphabet.English, settings)?.Text == "—");
        Expected("teaa", Alphabet.English, "tea", "black");
        Expected("teaa", Alphabet.English, "team", "football");
        Expected("доом", Alphabet.Russian, "дом", "новый");
        Check("capital letter corrected by the following Russian word", rules.CorrectPrecedingLetter("Z", "хочу", settings) == "Я");
        Check("lowercase and punctuation preserved by context", rules.CorrectPrecedingLetter("z", "хочу!", settings) == "я");
        Check("English pronoun corrected by the following English word", rules.CorrectPrecedingLetter("ш", "want", settings) == "I");
        Check("same-language initials and mathematical variables stay intact",
            rules.CorrectPrecedingLetter("Z", "axis", settings) is null && rules.CorrectPrecedingLetter("x", "равно", settings) is null);
        rules.Configure(settings with { Words = "Z" });
        Check("personal dictionary protects a single-letter token", rules.CorrectPrecedingLetter("Z", "хочу", settings) is null);
        rules.Configure(settings);
        Check("layout badges identify RU and EN", LayoutBadge.Label(0x0419) == "RU" && LayoutBadge.Label(0x0409) == "EN");
        Check("disabling contextual model keeps a four-letter ambiguous typo unchanged",
            rules.Correct("teaa", Alphabet.English, settings with { ContextualTypos = false }, "black") is null);

        void Expected(string input, Alphabet alphabet, string? expected, string previous = "")
        {
            string? actual = rules.Correct(input, alphabet, settings, previous)?.Text;
            Check($"{previous} {input} → {expected ?? "unchanged"} (got {actual ?? "unchanged"})".TrimStart(), actual == expected);
        }
    }

    public static void ShowExternalEditor()
    {
        var editor = new TextBox { Margin = new Thickness(16), AcceptsReturn = true };
        var window = new Window
        {
            Title = "KeyFlow — проверка внешнего редактора", Width = 490, Height = 170,
            Content = editor, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Closed += (_, _) => Application.Current.Shutdown();
        window.Show();
        window.Activate();
        editor.Focus();
    }

    private async Task VerifyExternalEditor()
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--verify-editor")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            for (int i = 0; i < 36 && Win32.Focus().Process != child.Id; i++) await Task.Delay(50);
            bool focused = Win32.Focus().Process == child.Id;
            Check("external editor foreground", focused);
            if (!focused) return;

            Win32.SwitchLayout(Win32.Focus(), Alphabet.English);
            await Task.Delay(450);
            Check("external editor layout ready", Win32.Focus().Alphabet == Alphabet.English);
            Win32.InjectTestKeys([.. Tap(0x47, 0x48, 0x42, 0x44, 0x54, 0x4E, 0x20)]);
            await Task.Delay(500);
            string corrected = await ReadExternalText();
            Check($"automatic correction in separate process (got [{corrected}])", corrected == "привет ");

            Win32.InjectTestKeys(0x11, 0x41, 0x141, 0x111);
            await Task.Delay(220);
            Hotkey(0x72);
            await Task.Delay(500);
            string uppercase = await ReadExternalText();
            Check($"hotkey alters selection in separate process (got [{uppercase}])", uppercase == "ПРИВЕТ ");

            Win32.SwitchLayout(Win32.Focus(), Alphabet.English);
            Win32.InjectTestKeys(0x11, 0x41, 0x141, 0x111);
            await Task.Delay(220);
            Win32.InjectTestKeys([.. Tap(0x42, 0x4C, 0x41, 0x43, 0x4B, 0x20, 0x54, 0x45, 0x41, 0x41, 0x20)]);
            await Task.Delay(550);
            string context = await ReadExternalText();
            Check($"model correction in separate process (got [{context}])", context == "black tea ");

            Win32.InjectTestKeys(0x11, 0x41, 0x141, 0x111);
            await Task.Delay(220);
            Win32.InjectTestKeys(0x10, 0x5A, 0x15A, 0x110, 0x20, 0x120);
            await Task.Delay(220);
            Check("single letter stays unchanged until next word", await ReadExternalText() == "Z ");
            Win32.SwitchLayout(Win32.Focus(), Alphabet.Russian);
            await Task.Delay(300);
            Win32.InjectTestKeys([.. Tap(0xDB, 0x4A, 0x58, 0x45, 0x20)]);
            await Task.Delay(450);
            string mixed = await ReadExternalText();
            Check($"correction survives a layout switch in separate process (got [{mixed}])", mixed == "Я хочу ");

            Win32.InjectTestKeys([.. Tap(0x44, 0x43, 0x54, 0x20)]);
            await Task.Delay(180);
            Hotkey(0x73);
            await Task.Delay(440);
            string undone = await ReadExternalText();
            Check($"undo retains words typed later in separate process (got [{undone}])", undone == "Z хочу все ");
        }
        finally
        {
            if (!child.HasExited) child.CloseMainWindow();
        }

        async Task<string> ReadExternalText() => await Task.Run(() =>
        {
            var element = AutomationElement.FocusedElement;
            return element.Current.ProcessId == child.Id &&
                element.TryGetCurrentPattern(ValuePattern.Pattern, out var state)
                ? ((ValuePattern)state).Current.Value : "";
        });
    }

    private void Check(string name, bool success)
    {
        report.Add((success ? "PASS " : "FAIL ") + name);
        passed &= success;
    }

    private static IEnumerable<ushort> Tap(params ushort[] keys) =>
        keys.SelectMany(key => new[] { key, (ushort)(key | 0x100) });

    private static void Hotkey(ushort key) => Win32.InjectTestKeys(0x11, 0x10, key,
        (ushort)(key | 0x100), 0x110, 0x111);

    private static void Capture(Window window, string file)
    {
        var surface = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight,
            96, 96, PixelFormats.Pbgra32);
        var preview = new DrawingVisual();
        var bounds = new Rect(0, 0, surface.ActualWidth, surface.ActualHeight);
        using (var drawing = preview.RenderOpen())
        {
            drawing.DrawRectangle(window.Background, null, bounds);
            // Exclude off-screen ScrollViewer content from the preview scale.
            drawing.DrawRectangle(new VisualBrush(surface)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = bounds
            }, null, bounds);
        }
        image.Render(preview);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
}
#endif
