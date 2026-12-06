using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace KeyFlow;

public partial class MainWindow : Window
{
    private sealed record DemoEdit(int Start, string Before, string After, Alphabet RestoreLayout, Alphabet AppliedLayout);

    private static readonly IReadOnlyDictionary<ActionId, string> ActionNames = new Dictionary<ActionId, string>
    {
        [ActionId.Convert] = "Сменить раскладку выделения или последнего слова",
        [ActionId.ChangeCase] = "Изменить регистр выделения или последнего слова",
        [ActionId.Undo] = "Отменить последнюю замену",
        [ActionId.Pause] = "Приостановить или возобновить Слог"
    };

    private readonly TextRules rules;
    private readonly SettingsStore storage;
    private readonly InputService input;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ToolStripMenuItem pauseItem;
    private readonly Icon trayIcon;
    private readonly DispatcherTimer layoutTimer;
    private readonly DispatcherTimer updateTimer;
    private readonly UpdateSession update = new(UpdatePlatform.WindowsX64);
    private Icon? badge;
    private string layoutLabel = "";
    private Preferences settings;
    private DemoEdit? demoEdit;
    private bool exiting;

    internal MainWindow(TextRules rules, SettingsStore storage, bool testInput = false)
    {
        this.rules = rules;
        this.storage = storage;
        settings = LicenseGate.StartTrialIfNeeded(storage, storage.Load());
        InitializeComponent();

        input = new InputService(rules, settings, testInput);
        input.Status += SetStatus;
        input.ToggleRequested += ToggleEnabled;
        input.LocalShortcut = ApplyDemoShortcut;
        Demo.PreviewKeyDown += DemoKeyDown;
        Demo.TextChanged += (_, _) =>
        {
            if (demoEdit is { } edit && (edit.Start > Demo.Text.Length ||
                !Demo.Text.AsSpan(edit.Start).StartsWith(edit.After, StringComparison.Ordinal))) demoEdit = null;
        };
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFlow.Data.KeyFlow.ico")!;
        using var embedded = new Icon(stream);
        trayIcon = (Icon)embedded.Clone();
        pauseItem = new Forms.ToolStripMenuItem();
        pauseItem.Click += (_, _) => ToggleEnabled();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Слог", null, (_, _) => ShowFromTray());
        menu.Items.Add(pauseItem);
        menu.Items.Add("Обновления", null, (_, _) => ShowUpdates());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitApplication());
        tray = new Forms.NotifyIcon { Icon = trayIcon, ContextMenuStrip = menu, Visible = !testInput };
        tray.DoubleClick += (_, _) => ShowFromTray();
        tray.BalloonTipClicked += (_, _) => ShowUpdates();
        layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        layoutTimer.Tick += (_, _) => UpdateLayoutBadge();
        if (!testInput) layoutTimer.Start();

        update.Changed += RefreshUpdate;
        update.FoundAutomatically += version => tray.ShowBalloonTip(5000, "Обновление Слога",
            $"Доступна версия {version}.", Forms.ToolTipIcon.Info);
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            if (settings.AutoCheckUpdates) await update.CheckAsync(automatic: true);
        };
        if (!testInput) updateTimer.Start();
        InstalledVersion.Text = $"Установленная версия {GitHubUpdates.CurrentVersion}";
        RefreshUpdate();

        MyWords.Text = settings.Words;
        ReplacementEditor.Text = settings.Replacements;
        ExcludedApps.Text = settings.Exclusions;
        string? hotkeys = input.Configure(settings);
        RefreshOptions();
        UpdateLayoutBadge();
        SetStatus(StartupStatus(hotkeys));
        ShowLicense();
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        string? page = (sender as RadioButton)?.Tag as string;
        SelectPage(page);
        if (page == nameof(License)) ShowLicense();
    }

    private void SelectPage(string? page)
    {
        foreach (StackPanel panel in new[] { Overview, Dictionaries, Replacements, Shortcuts, Exclusions, License, Updates })
            panel.Visibility = panel.Name == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowUpdates()
    {
        ShowFromTray();
        UpdateNav.IsChecked = true;
        SelectPage(nameof(Updates));
    }

    private async void CheckForUpdate(object sender, RoutedEventArgs e) => await update.CheckAsync(automatic: false);

    private async void ApplyUpdate(object sender, RoutedEventArgs e) => await update.DownloadAsync((path, version) =>
    {
        using var installer = WindowsUpdateInstaller.Start(path, version);
        ExitApplication();
    }, "Пакет проверен. Запускаю установщик…");

    private void OpenGitHubRelease(object sender, RoutedEventArgs e)
    {
        string url = update.Release?.Page.AbsoluteUri ?? GitHubUpdates.Repository + "/releases";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { SetStatus("Не удалось открыть страницу релизов."); }
    }

    private void RefreshUpdate()
    {
        UpdateMessage.Text = update.Message;
        CheckUpdate.IsEnabled = !update.Busy;
        InstallUpdate.IsEnabled = !update.Busy;
        InstallUpdate.Visibility = update.Release?.Package is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Toggle(object sender, RoutedEventArgs e) => ToggleEnabled();

    private bool DemoExcluded => input.IsExcluded("Slog") || input.IsExcluded("KeyFlow");

    private void RunDemo(object sender, RoutedEventArgs e)
    {
        if (!settings.Enabled || !settings.AutoLayout || DemoExcluded)
        {
            SetStatus("Для проверки включите Слог и автосмену раскладки. Проверьте исключения.");
            return;
        }

        Demo.Focus();
        Demo.Text = "ghbdtn";
        Demo.CaretIndex = Demo.Text.Length;
        if (!CorrectDemoWord())
            SetStatus("Автозамена пропущена. Проверьте, есть ли ghbdtn в списке «Мои слова».");
    }

    private void DemoKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && CorrectDemoWord())
            e.Handled = true;
    }

    internal bool CorrectDemoWord()
    {
        if (!settings.Enabled || DemoExcluded || Demo.SelectionLength != 0) return false;
        var focus = Win32.Focus();
        int end = Demo.CaretIndex;
        int start = DemoWordStart(end);
        if (end - start is 0 or > 64) return false;
        string word = Demo.Text[start..end];
        var alphabet = TextRules.DominantAlphabet(word);
        if (alphabet == Alphabet.Other) alphabet = focus.Alphabet;
        int previousEnd = start;
        while (previousEnd > 0 && Demo.Text[previousEnd - 1] == ' ') previousEnd--;
        int previousStart = DemoWordStart(previousEnd);
        string context = Demo.Text[previousStart..previousEnd];
        var correction = rules.Correct(word, alphabet, settings, context);
        string original = word;
        if (correction is null && previousEnd < start && rules.CorrectPrecedingLetter(context, word, settings) is { } first)
        {
            correction = (first + Demo.Text[previousEnd..end], Alphabet.Other);
            start = previousStart;
            original = Demo.Text[start..end];
        }
        if (correction is not { } result || result.Text == original) return false;
        ReplaceDemoText(start, end - start, result.Text + " ");
        demoEdit = new(start, original + " ", result.Text + " ", focus.Alphabet, result.Layout);
        bool switched = focus.Process != Environment.ProcessId || Win32.SwitchLayout(focus, result.Layout);
        SetStatus(switched
            ? $"Исправлено «{original}» → «{result.Text}»."
            : $"Исправлено «{original}» → «{result.Text}». Раскладка не переключилась: добавьте русскую и английскую раскладки Windows.");
        return true;
    }

    private void ApplyDemoShortcut(ActionId action)
    {
        if (!Demo.IsKeyboardFocused || DemoExcluded) return;
        if (action == ActionId.Undo)
        {
            UndoDemo();
            return;
        }

        var focus = Win32.Focus();
        int start = Demo.SelectionStart;
        int length = Demo.SelectionLength;

        string tail = "";
        if (length == 0)
        {
            int end = start;
            while (end > 0 && Demo.Text[end - 1] == ' ') end--;
            tail = Demo.Text[end..start];
            start = DemoWordStart(end);
            length = end - start;
        }

        if (length is 0 or > 4000) return;
        string word = Demo.Text.Substring(start, length);
        string replacement = action == ActionId.ChangeCase ? TextRules.ToggleCase(word) :
            TextRules.Convert(word, TextRules.DominantAlphabet(word));
        if (replacement == word) return;
        ReplaceDemoText(start, length + tail.Length, replacement + tail);
        Alphabet layout = action == ActionId.Convert ? TextRules.DominantAlphabet(replacement) : Alphabet.Other;
        demoEdit = new(start, word + tail, replacement + tail, focus.Alphabet, layout);
        if (Win32.SwitchLayout(focus, layout))
            SetStatus(action == ActionId.Convert ? "Раскладка текста исправлена." : "Регистр текста изменён.");
        else SetStatus("Текст исправлен, но раскладка не переключилась. Добавьте русскую и английскую раскладки Windows.");
    }

    internal bool UndoDemo()
    {
        int caret = Demo.CaretIndex;
        if (demoEdit is not { } edit || Demo.SelectionLength != 0 || caret < edit.Start + edit.After.Length ||
            !Demo.Text.AsSpan(edit.Start).StartsWith(edit.After, StringComparison.Ordinal)) return false;
        ReplaceDemoText(edit.Start, edit.After.Length, edit.Before);
        Demo.CaretIndex = caret - edit.After.Length + edit.Before.Length;
        demoEdit = null;
        var focus = Win32.Focus();
        bool restored = focus.Process != Environment.ProcessId || focus.Alphabet != edit.AppliedLayout ||
            Win32.SwitchLayout(focus, edit.RestoreLayout);
        SetStatus(restored
            ? "Последнее исправление отменено."
            : "Замена отменена, но раскладка не переключилась. Добавьте русскую и английскую раскладки Windows.");
        return true;
    }

    private int DemoWordStart(int end)
    {
        int start = end;
        while (start > 0 && !char.IsWhiteSpace(Demo.Text[start - 1])) start--;
        return start;
    }

    private void ReplaceDemoText(int start, int length, string replacement)
    {
        Demo.Select(start, length);
        Demo.SelectedText = replacement;
        Demo.CaretIndex = start + replacement.Length;
    }

    private void ToggleEnabled() =>
        Save(settings with { Enabled = !settings.Enabled }, settings.Enabled ? "Слог на паузе." : "Слог снова активен.");

    private void OptionsChanged(object sender, RoutedEventArgs e) =>
        Save(settings with
        {
            AutoLayout = AutoLayout.IsChecked == true,
            AutoTypos = AutoTypos.IsChecked == true,
            ContextualTypos = ContextTypos.IsChecked == true,
            AutoCheckUpdates = AutoCheckUpdates.IsChecked == true,
            FixShift = FixShift.IsChecked == true,
            Expand = Expand.IsChecked == true
        }, "Настройки сохранены.");

    private void SaveWords(object sender, RoutedEventArgs e)
    {
        string[] words = MyWords.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(word => word.Length > 60 || TextRules.GetAlphabet(word) == Alphabet.Other))
        {
            SetStatus("Словарь принимает русские и английские слова длиной до 60 символов.");
            return;
        }
        string text = string.Join(Environment.NewLine, words.Distinct(StringComparer.OrdinalIgnoreCase));
        if (Save(settings with { Words = text }, "Пользовательский словарь сохранён.")) MyWords.Text = text;
    }

    private void ImportWords(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Импорт слов из TXT", Filter = "Текстовые файлы (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 4_000_000)
            {
                SetStatus("Размер файла словаря превышает 4 МБ.");
                return;
            }
            string[] words = File.ReadAllText(dialog.FileName)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var valid = words.Where(word => word.Length <= 60 && TextRules.GetAlphabet(word) != Alphabet.Other);
            string[] merged = MyWords.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Concat(valid).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            MyWords.Text = string.Join(Environment.NewLine, merged);
            SetStatus("Слова добавлены в редактор. Нажмите «Сохранить», чтобы применить словарь.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetStatus("Файл словаря не удалось прочитать.");
        }
    }

    private void SaveRules(object sender, RoutedEventArgs e)
    {
        foreach (string line in TextRules.Lines(ReplacementEditor.Text))
        {
            if (TextRules.TryReadRule(line, out _, out _)) continue;
            SetStatus("Проверьте формат правил: короткий ключ без пробелов, знак = и текст замены.");
            return;
        }
        Save(settings with { Replacements = ReplacementEditor.Text }, "Правила сохранены.");
    }

    private void PickProgram(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Добавить программу в исключения", Filter = "Программы (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) != true) return;
        var names = TextRules.Lines(ExcludedApps.Text).Append(Path.GetFileName(dialog.FileName));
        ExcludedApps.Text = string.Join(Environment.NewLine, names.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private void SaveExclusions(object sender, RoutedEventArgs e)
    {
        string[] list = TextRules.Lines(ExcludedApps.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (list.Any(name => name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            SetStatus("Укажите имя программы без пути к файлу.");
            return;
        }
        Save(settings with { Exclusions = string.Join(Environment.NewLine, list) }, "Исключения сохранены.");
    }

    private void RestoreShortcuts(object sender, RoutedEventArgs e) =>
        Save(settings with { Shortcuts = Preferences.DefaultShortcuts() }, "Сочетания по умолчанию восстановлены.");

    private void ChangeShortcut(ActionId id)
    {
        var modal = new Window
        {
            Title = "Горячая клавиша", Owner = this, SizeToContent = SizeToContent.Height,
            Width = 470, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = ActionNames[id], FontSize = 18, TextWrapping = TextWrapping.Wrap });
        var hint = new TextBlock
        {
            Text = "Нажмите Ctrl или Alt вместе с буквой, цифрой или F1–F11. Можно добавить Shift.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 12)
        };
        panel.Children.Add(hint);
        var cancel = new Button { Content = "Отмена", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(cancel);
        modal.Content = panel;
        Shortcut? result = null;
        modal.PreviewKeyDown += (_, keyEvent) =>
        {
            var key = keyEvent.Key == Key.System ? keyEvent.SystemKey : keyEvent.Key;
            if (key == Key.Escape) { modal.DialogResult = false; return; }
            var shortcut = new Shortcut(Win32.Modifiers(), (uint)KeyInterop.VirtualKeyFromKey(key));
            if (!shortcut.Valid) return;
            keyEvent.Handled = true;
            if (settings.Shortcuts.Any(pair => pair.Key != id && pair.Value == shortcut))
            {
                hint.Text = $"Сочетание {shortcut} уже назначено внутри KeyFlow.";
                return;
            }
            result = shortcut;
            modal.DialogResult = true;
        };

        input.BeginShortcutCapture();
        try { modal.ShowDialog(); }
        finally { input.EndShortcutCapture(); }
        if (result is not { } binding) return;

        var newShortcuts = new Dictionary<ActionId, Shortcut>(settings.Shortcuts) { [id] = binding };
        Save(settings with { Shortcuts = newShortcuts }, $"Назначено сочетание {binding}.");
    }

    private bool Save(Preferences updated, string message)
    {
        try
        {
            storage.Save(updated);
            settings = updated;
            string? hotkeys = input.Configure(updated);
            RefreshOptions();
            SetStatus(input.HookWarning ?? LicenseGate.Evaluate(settings, DateTime.UtcNow).BlockMessage ?? hotkeys ?? message);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RefreshOptions();
            SetStatus("Windows не разрешила сохранить настройки.");
            return false;
        }
    }

    private void RefreshOptions()
    {
        RunState.Text = settings.Enabled ? "Слог активен" : "Слог на паузе";
        RunDescription.Text = settings.Enabled ? "Исправления в поддерживаемых текстовых полях включены." : "Возобновите, чтобы снова применять исправления.";
        ToggleButton.Content = settings.Enabled ? "Приостановить" : "Возобновить";
        pauseItem.Text = (string)ToggleButton.Content;
        UndoHint.Text = $"Отмена замены — {settings.Shortcuts[ActionId.Undo]}";
        UpdateTrayText();
        AutoLayout.IsChecked = settings.AutoLayout;
        AutoTypos.IsChecked = settings.AutoTypos;
        ContextTypos.IsChecked = settings.ContextualTypos;
        AutoCheckUpdates.IsChecked = settings.AutoCheckUpdates;
        ContextTypos.IsEnabled = settings.AutoTypos;
        FixShift.IsChecked = settings.FixShift;
        Expand.IsChecked = settings.Expand;
        var locale = CultureInfo.GetCultureInfo("ru-RU");
        RuCount.Text = rules.RussianCount.ToString("N0", locale);
        EnCount.Text = rules.EnglishCount.ToString("N0", locale);
        RuCorrections.Text = $"Правила для опечаток · {rules.RussianCorrectionCount.ToString("N0", locale)}";
        EnCorrections.Text = $"Правила для опечаток · {rules.EnglishCorrectionCount.ToString("N0", locale)}";
        ContextSummary.Text = $"Локальная языковая модель · {rules.ContextPairCount.ToString("N0", locale)} сочетаний слов";
        WordsCount.Text = $"Мои слова · {rules.PersonalCount:N0}";
        HotkeyRows.Children.Clear();
        foreach (var (id, title) in ActionNames)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var button = new Button { Content = settings.Shortcuts[id].ToString(), MinWidth = 122 };
            AutomationProperties.SetName(button, $"{title}. {button.Content}");
            button.Click += (_, _) => ChangeShortcut(id);
            Grid.SetColumn(button, 1);
            grid.Children.Add(label);
            grid.Children.Add(button);
            HotkeyRows.Children.Add(grid);
        }
    }

    private void UpdateLayoutBadge()
    {
        string language = LayoutBadge.Label(Win32.ForegroundLayout());
        if (language == layoutLabel) return;
        layoutLabel = language;
        if (tray.Visible)
        {
            var previous = badge;
            badge = LayoutBadge.Create(language);
            tray.Icon = badge;
            previous?.Dispose();
        }
        UpdateTrayText();
    }

    private void UpdateTrayText() =>
        tray.Text = $"Слог · {layoutLabel} · Отмена {settings.Shortcuts[ActionId.Undo]}";

    private string StartupStatus(string? hotkeys)
    {
        var access = LicenseGate.Evaluate(settings, DateTime.UtcNow);
        if (storage.Warning is { } warning) return warning;
        if (access.BlockMessage is { } blocked) return blocked;
        if (input.HookWarning is { } hook) return hook;
        if (hotkeys is not null) return hotkeys;
        string shortcut = $"Смена раскладки — {settings.Shortcuts[ActionId.Convert]}.";
        return access.Title == "Пробный период" ? access.Detail + " " + shortcut : shortcut;
    }

    private void ActivateLicense(object sender, RoutedEventArgs e)
    {
        string key = LicenseKeyBox.Text.Trim();
        if (!LicenseKeys.TryRead(key, DateTime.UtcNow, out string detail))
        {
            SetStatus("Ключ не подошёл. Проверьте строку. Ключи разработки выпускает tools/IssueLicense.cs.");
            return;
        }
        if (Save(settings with { LicenseKey = key }, detail)) ShowLicense();
    }

    private void ShowLicense()
    {
        var access = LicenseGate.Evaluate(settings, DateTime.UtcNow);
        LicenseTitle.Text = access.Title;
        LicenseDetail.Text = access.Detail;
        if (LicenseKeyBox.Text.Length == 0) LicenseKeyBox.Text = settings.LicenseKey;
    }

    private void SetStatus(string message) => StatusText.Text = message;

    internal void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!exiting)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    internal void ExitApplication()
    {
        if (exiting) return;
        exiting = true;
        Close();
        Application.Current.Shutdown();
    }

    internal void AllowClose() => exiting = true;

    protected override void OnClosed(EventArgs e)
    {
        layoutTimer.Stop();
        updateTimer.Stop();
        update.Dispose();
        input.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        badge?.Dispose();
        trayIcon.Dispose();
        base.OnClosed(e);
    }

#if DEBUG
    internal void TestSettings(Preferences settingsForTest) => Save(settingsForTest, "Тестовый профиль.");
#endif
}
