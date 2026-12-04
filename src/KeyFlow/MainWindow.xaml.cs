using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace KeyFlow;

public partial class MainWindow : Window
{
    private sealed record DemoEdit(int Start, string Before, string After, Alphabet Layout);

    private static readonly IReadOnlyDictionary<ActionId, string> ActionNames = new Dictionary<ActionId, string>
    {
        [ActionId.Convert] = "Сменить раскладку выделения или последнего слова",
        [ActionId.ChangeCase] = "Изменить регистр выделения или последнего слова",
        [ActionId.Undo] = "Отменить последнее исправление",
        [ActionId.Pause] = "Приостановить или возобновить Слог"
    };

    private readonly TextRules rules;
    private readonly SettingsStore storage;
    private readonly InputService input;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ToolStripMenuItem pauseItem;
    private readonly Icon trayIcon;
    private Preferences settings;
    private DemoEdit? demoEdit;
    private bool exiting;

    internal MainWindow(TextRules rules, SettingsStore storage, bool testInput = false)
    {
        this.rules = rules;
        this.storage = storage;
        settings = storage.Load();
        InitializeComponent();

        input = new InputService(rules, settings, testInput);
        input.Status += SetStatus;
        input.ToggleRequested += ToggleEnabled;
        input.LocalShortcut = ApplyDemoShortcut;
        Demo.PreviewKeyDown += DemoKeyDown;
        Demo.TextChanged += (_, _) => demoEdit = null;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFlow.Data.KeyFlow.ico")!;
        using var embedded = new Icon(stream);
        trayIcon = (Icon)embedded.Clone();
        pauseItem = new Forms.ToolStripMenuItem();
        pauseItem.Click += (_, _) => ToggleEnabled();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Слог", null, (_, _) => ShowFromTray());
        menu.Items.Add(pauseItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitApplication());
        tray = new Forms.NotifyIcon { Icon = trayIcon, ContextMenuStrip = menu, Visible = !testInput };
        tray.DoubleClick += (_, _) => ShowFromTray();

        MyWords.Text = settings.Words;
        ReplacementEditor.Text = settings.Replacements;
        ExcludedApps.Text = settings.Exclusions;
        string? hotkeys = input.Configure(settings);
        RefreshOptions();
        SetStatus(storage.Warning ?? input.HookWarning ?? hotkeys ?? $"Смена раскладки — {settings.Shortcuts[ActionId.Convert]}.");
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        string? page = (sender as RadioButton)?.Tag as string;
        foreach (StackPanel panel in new[] { Overview, Dictionaries, Replacements, Shortcuts, Exclusions })
            panel.Visibility = panel.Name == page ? Visibility.Visible : Visibility.Collapsed;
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

    private bool CorrectDemoWord()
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
        string context = Demo.Text[DemoWordStart(previousEnd)..previousEnd];
        if (rules.Correct(word, alphabet, settings, context) is not { } result || result.Text == word) return false;
        ReplaceDemoText(start, end - start, result.Text + " ");
        demoEdit = new(start, word + " ", result.Text + " ", focus.Alphabet);
        Win32.SwitchLayout(focus, result.Layout);
        SetStatus($"Исправлено «{word}» → «{result.Text}».");
        return true;
    }

    private void ApplyDemoShortcut(ActionId action)
    {
        if (!Demo.IsKeyboardFocused || DemoExcluded) return;
        var focus = Win32.Focus();
        int start = Demo.SelectionStart;
        int length = Demo.SelectionLength;
        if (action == ActionId.Undo)
        {
            if (demoEdit is not { } edit || length != 0 || start != edit.Start + edit.After.Length) return;
            ReplaceDemoText(edit.Start, edit.After.Length, edit.Before);
            Win32.SwitchLayout(focus, edit.Layout);
            SetStatus("Последнее исправление отменено.");
            return;
        }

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
        demoEdit = new(start, word + tail, replacement + tail, focus.Alphabet);
        if (action == ActionId.Convert) Win32.SwitchLayout(focus, TextRules.DominantAlphabet(replacement));
        SetStatus(action == ActionId.Convert ? "Раскладка текста исправлена." : "Регистр текста изменён.");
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
            SetStatus(input.HookWarning ?? hotkeys ?? message);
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
        tray.Text = RunState.Text;
        AutoLayout.IsChecked = settings.AutoLayout;
        AutoTypos.IsChecked = settings.AutoTypos;
        ContextTypos.IsChecked = settings.ContextualTypos;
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
        input.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        trayIcon.Dispose();
        base.OnClosed(e);
    }

#if DEBUG
    internal void TestSettings(Preferences settingsForTest) => Save(settingsForTest, "Тестовый профиль.");
#endif
}
