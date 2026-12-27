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
using System.Windows.Media;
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
        [ActionId.Pause] = "Приостановить или возобновить Слог",
        [ActionId.Keep] = "Это не ошибка: запомнить последнее слово"
    };

    private readonly TextRules rules;
    private readonly SettingsStore storage;
    private readonly InputService input;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ToolStripMenuItem pauseItem;
    private readonly Forms.ToolStripMenuItem compactItem;
    private readonly CaretIndicator caretBadge = new();
    private readonly Icon trayIcon;
    private readonly DispatcherTimer layoutTimer;
    private readonly DispatcherTimer updateTimer;
    private readonly UpdateSession update = new(UpdatePlatform.WindowsX64);
    private Icon? badge;
    private string layoutLabel = "";
    private bool? appliedDark;
    private long nextThemeCheck;
    private Preferences settings;
    private DemoEdit? demoEdit;
    private bool exiting;

    internal MainWindow(TextRules rules, SettingsStore storage, bool testInput = false)
    {
        this.rules = rules;
        this.storage = storage;
        settings = storage.Load();
        InitializeComponent();
        AdaptLayout(Width, Height);
        SizeChanged += (_, e) => AdaptLayout(e.NewSize.Width, e.NewSize.Height);
        SourceInitialized += (_, _) => MatchTitleBar(appliedDark == true);

        input = new InputService(rules, settings, testInput);
        input.Status += SetStatus;
        input.ToggleRequested += ToggleEnabled;
        input.Replaced += SignalReplacement;
        input.ChoiceRequested += (word, first, second) => Dispatcher.BeginInvoke(() => OfferChoice(word, first, second));
        input.KeepWord += RememberWord;
        input.LocalShortcut = ApplyDemoShortcut;
        Demo.PreviewKeyDown += DemoKeyDown;
        Demo.TextChanged += (_, _) =>
        {
            if (demoEdit is { } edit && (edit.Start > Demo.Text.Length ||
                !Demo.Text.AsSpan(edit.Start).StartsWith(edit.After, StringComparison.Ordinal))) demoEdit = null;
            RefreshDemoFeedback();
        };
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFlow.Data.KeyFlow.ico")!;
        using var embedded = new Icon(stream);
        trayIcon = (Icon)embedded.Clone();
        pauseItem = new Forms.ToolStripMenuItem();
        pauseItem.Click += (_, _) => ToggleEnabled();
        compactItem = new Forms.ToolStripMenuItem("Компактный режим");
        compactItem.Click += (_, _) => Save(settings with { CompactMode = !settings.CompactMode },
            settings.CompactMode ? "Обычное окно." : "Компактный режим: трей и строка состояния.");
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Слог", null, (_, _) => ShowFromTray());
        menu.Items.Add(pauseItem);
        menu.Items.Add(compactItem);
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
        update.FoundAutomatically += version => SetStatus(
            $"Доступна версия {version}. Слог ничего не устанавливает, пока не нажата кнопка.");
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            if (settings.AutoCheckUpdates) await update.CheckAsync(automatic: true);
        };
#if !SLOG_STORE
        if (!testInput) updateTimer.Start();
#endif
        InstalledVersion.Text = $"Установленная версия {GitHubUpdates.CurrentVersion}";
        RefreshUpdate();

        MyWords.Text = settings.Words;
        ReplacementEditor.Text = settings.Replacements;
        ReplacementEditor.TextChanged += (_, _) => RulePreview.Text = TextRules.PreviewReplacements(ReplacementEditor.Text);
        RulePreview.Text = TextRules.PreviewReplacements(ReplacementEditor.Text);
        ExcludedApps.Text = settings.Exclusions;
        string? hotkeys = input.Configure(settings);
        RefreshOptions();
        ApplyChrome();
        UpdateLayoutBadge();
        SetStatus(StartupStatus(hotkeys));
        if (!settings.WizardCompleted) ShowWizard();
    }

    private void AdaptLayout(double width, double height)
    {
        bool narrow = width < 840;
        if (!settings.CompactMode) MenuWidth.Width = new GridLength(narrow ? 68 : 218);
        var details = narrow ? Visibility.Collapsed : Visibility.Visible;
        if (!Equals(Resources["NavDetails"], details))
        {
            Resources["NavDetails"] = details;
            Resources["SidebarInset"] = narrow ? new Thickness(10, 20, 10, 12) : new Thickness(12, 24, 12, 16);
            Resources["BrandInset"] = new Thickness(narrow ? 1 : 9, 0, 0, 24);
            Resources["TileGap"] = new Thickness(0, 0, narrow ? 0 : 10, 0);
            Resources["ContentInset"] = narrow ? new Thickness(16, 16, 16, 4) : new Thickness(30, 16, 30, 4);
        }
        Visibility artwork = width >= 940 ? Visibility.Visible : Visibility.Collapsed;
        if (!Equals(Resources["ShowArtwork"], artwork)) Resources["ShowArtwork"] = artwork;
        Visibility hint = !narrow && height >= 610 ? Visibility.Visible : Visibility.Collapsed;
        if (!Equals(Resources["ShowUndoHint"], hint)) Resources["ShowUndoHint"] = hint;
        double rowHeight = height < 830 ? 31 : height < 880 ? 34 : 37;
        if (Resources["SettingHeight"] is double current && current == rowHeight) return;
        Resources["SettingHeight"] = rowHeight;
        Resources["CardGap"] = new Thickness(0, 0, 0, height < 830 ? 8 : 14);
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        string? page = (sender as RadioButton)?.Tag as string;
        SelectPage(page);
    }

    private void SelectPage(string? page)
    {
        Pages.ScrollToTop();
        Wizard.Visibility = Visibility.Collapsed;
        foreach (StackPanel panel in new[] { Overview, Dictionaries, Replacements, Shortcuts, Exclusions, About, Updates })
            panel.Visibility = panel.Name == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowUpdates()
    {
        ShowFromTray();
        UpdateNav.IsChecked = true;
        SelectPage(nameof(Updates));
    }

#if SLOG_STORE
    private void CheckForUpdate(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-windows-store://downloadsandupdates") { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { SetStatus("Откройте раздел обновлений в Microsoft Store."); }
    }

    private void ApplyUpdate(object sender, RoutedEventArgs e) => CheckForUpdate(sender, e);
    private void OpenGitHubRelease(object sender, RoutedEventArgs e) => CheckForUpdate(sender, e);

    private void RefreshUpdate()
    {
        UpdateMessage.Text = "Эту версию Слога обновляет Microsoft Store.";
        UpdateInfo.Visibility = AutoCheckUpdates.Visibility = InstallUpdate.Visibility = GitHubRelease.Visibility = Visibility.Collapsed;
        CheckUpdate.Content = "Открыть Microsoft Store";
    }
#else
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

#endif

    private void Toggle(object sender, RoutedEventArgs e) => ToggleEnabled();

    private bool DemoExcluded => input.IsExcluded("Slog") || input.IsExcluded("KeyFlow");

    private void UseExample(object sender, RoutedEventArgs e)
    {
        if (Demo.Text.Length != 0 || sender is not Button { Content: string sample }) return;
        Demo.Text = sample;
        RunDemo(sender, e);
    }

    private void UndoDemoClick(object sender, RoutedEventArgs e)
    {
        Demo.Focus();
        if (demoEdit is not { } edit) return;
        Demo.Select(Math.Max(Demo.CaretIndex, edit.Start + edit.After.Length), 0);
        UndoDemo();
    }

    private void RefreshDemoFeedback(string? message = null)
    {
        bool empty = Demo.Text.Length == 0;
        bool undo = demoEdit != null;
        DemoExamples.Visibility = empty && message == null ? Visibility.Visible : Visibility.Collapsed;
        DemoResult.Visibility = DemoExamples.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UndoDemoButton.Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
        DemoFeedback.Text = message ?? (demoEdit is { } edit
            ? $"{edit.Before.TrimEnd()} → {edit.After.TrimEnd()}"
            : "Нажмите пробел или Ctrl + Enter для проверки.");
    }

    private void RunDemo(object sender, RoutedEventArgs e)
    {
        if (!settings.Enabled || DemoExcluded || (!settings.AutoLayout && string.IsNullOrWhiteSpace(Demo.Text)))
        {
            string reason = !settings.Enabled ? "Возобновите работу Слога." :
                DemoExcluded ? "Слог добавлен в исключения." : "Включите смену раскладки или введите свой текст.";
            RefreshDemoFeedback(reason);
            SetStatus(reason);
            return;
        }

        Demo.Focus();
        if (string.IsNullOrWhiteSpace(Demo.Text)) Demo.Text = "ghbdtn";
        Demo.Select(Demo.Text.TrimEnd(' ').Length, 0);
        if (!CorrectDemoWord())
        {
            RefreshDemoFeedback("Нет уверенного исправления.");
            SetStatus("Для этого текста нет уверенного исправления.");
        }
    }

    private void DemoKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            RunDemo(sender, e);
            e.Handled = true;
            return;
        }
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
        if (correction is null && previousEnd > previousStart)
        {
            int beforeEnd = previousStart;
            while (beforeEnd > 0 && Demo.Text[beforeEnd - 1] == ' ') beforeEnd--;
            int beforeStart = DemoWordStart(beforeEnd);
            string before = Demo.Text[beforeStart..beforeEnd];
            if (before.Length > 0 && rules.CorrectInPhrase(before, context, word, alphabet, settings) is { } fixedPrior)
            {
                correction = (fixedPrior + Demo.Text[previousEnd..end], Alphabet.Other);
                start = previousStart;
                original = Demo.Text[start..end];
            }
        }
        if (rules.LeadingLayoutFix(Demo.Text, end, settings) is { } lead && lead.Start < start)
        {
            correction = (lead.Letter + Demo.Text[(lead.Start + 1)..start] + (correction?.Text ?? original),
                correction?.Layout ?? Alphabet.Other);
            start = lead.Start;
            original = Demo.Text[start..end];
        }
        if (correction is null && rules.LowConfidenceChoice(word, alphabet, settings, context) is { } choice)
        {
            ReplaceDemoText(start, end - start, word + " ");
            OfferChoice(word, choice.First, choice.Second, start);
            return true;
        }
        if (correction is not { } result || result.Text == original) return false;
        int consume = end < Demo.Text.Length && Demo.Text[end] == ' ' ? 1 : 0;
        ReplaceDemoText(start, end - start + consume, result.Text + " ");
        demoEdit = new(start, original + " ", result.Text + " ", focus.Alphabet, result.Layout);
        RefreshDemoFeedback();
        bool switched = focus.Process != Environment.ProcessId || Win32.SwitchLayout(focus, result.Layout);
        SetStatus(switched
            ? $"Отмена замены — {settings.Shortcuts[ActionId.Undo]}."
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
        if (action == ActionId.Keep)
        {
            int caret = Demo.CaretIndex;
            while (caret > 0 && Demo.Text[caret - 1] == ' ') caret--;
            int keepStart = DemoWordStart(caret);
            if (caret > keepStart) RememberWord(Demo.Text[keepStart..caret]);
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
        RefreshDemoFeedback();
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
        RefreshDemoFeedback("Исправление отменено.");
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
            FixCapsLock = FixCapsLock.IsChecked == true,
            FixDoubleSpace = FixDoubleSpace.IsChecked == true,
            PhraseLayout = PhraseLayout.IsChecked == true,
            RussianTypography = RussianTypography.IsChecked == true,
            OfferChoices = OfferChoices.IsChecked == true,
            SignalReplacements = SignalReplacements.IsChecked == true,
            ShowCaretBadge = ShowCaretBadge.IsChecked == true,
            Expand = Expand.IsChecked == true
        }, "Настройки сохранены.");

    private void SaveWords(object sender, RoutedEventArgs e)
    {
        var result = SettingsImport.MergeWords("", MyWords.Text);
        if (result.Invalid > 0)
        {
            SetStatus("Словарь принимает русские и английские слова длиной до 60 символов.");
            return;
        }
        if (Save(settings with { Words = result.Text }, $"Сохранено слов — {result.Added:N0}. Удалено повторов — {result.Duplicates:N0}."))
            MyWords.Text = result.Text;
    }

    private async void ExportWords(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Экспорт словаря", FileName = "Slog.txt", Filter = "Текстовые файлы (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, MyWords.Text);
            SetStatus("Содержимое редактора сохранено в TXT.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetStatus("Не удалось записать файл словаря.");
        }
    }

    private async void ImportWords(object sender, RoutedEventArgs e)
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
            string text = await File.ReadAllTextAsync(dialog.FileName);
            string draft = MyWords.Text;
            var merged = await System.Threading.Tasks.Task.Run(() => SettingsImport.MergeWords(draft, text));
            if ((MyWords.Text) != draft)
            {
                SetStatus("Словарь изменён. Повторите импорт.");
                return;
            }
            if (merged.Added > 0) MyWords.Text = merged.Text;
            SetStatus(merged.Summary);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetStatus("Файл словаря не удалось прочитать.");
        }
    }

    private void SaveRules(object sender, RoutedEventArgs e)
    {
        if (TextRules.FirstInvalidRule(ReplacementEditor.Text) is { } error)
        {
            SetStatus($"Ошибка в строке {error.Number}. Используйте формат «ключ = текст» без пробелов в ключе.");
            ReplacementEditor.Focus();
            ReplacementEditor.Select(error.Start, error.Length);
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
            ApplyChrome();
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
        string? blocked = input.HookWarning;
        bool active = settings.Enabled && blocked is null;
        RunState.Text = !settings.Enabled ? "Слог на паузе" : active ? "Слог активен" : "Ввод недоступен";
        if (active) RunIndicator.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SwitchOn");
        else RunIndicator.Fill = System.Windows.Media.Brushes.DarkOrange;
        RunDescription.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        RefreshDemoFeedback();
        RunDescription.Text = !settings.Enabled ? "Возобновите, чтобы снова применять исправления." :
            blocked ?? "Исправления в поддерживаемых текстовых полях включены.";
        ToggleButton.Content = settings.Enabled ? "Приостановить" : "Возобновить";
        pauseItem.Text = (string)ToggleButton.Content;
        UndoHint.Text = settings.Shortcuts[ActionId.Undo].ToString();
        UpdateTrayText();
        AutoLayout.IsChecked = settings.AutoLayout;
        AutoTypos.IsChecked = settings.AutoTypos;
        ContextTypos.IsChecked = settings.ContextualTypos;
        AutoCheckUpdates.IsChecked = settings.AutoCheckUpdates;
        ContextTypos.IsEnabled = settings.AutoTypos;
        FixShift.IsChecked = settings.FixShift;
        FixCapsLock.IsChecked = settings.FixCapsLock;
        FixDoubleSpace.IsChecked = settings.FixDoubleSpace;
        PhraseLayout.IsChecked = settings.PhraseLayout;
        RussianTypography.IsChecked = settings.RussianTypography;
        OfferChoices.IsChecked = settings.OfferChoices;
        SignalReplacements.IsChecked = settings.SignalReplacements;
        ShowCaretBadge.IsChecked = settings.ShowCaretBadge;
        Expand.IsChecked = settings.Expand;
        compactItem.Checked = settings.CompactMode;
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
        if (Environment.TickCount64 >= nextThemeCheck)
        {
            ApplyTheme();
            nextThemeCheck = Environment.TickCount64 + 3000;
        }
        string language = LayoutBadge.Label(Win32.ForegroundLayout());
        MoveCaretBadge(language);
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
        if (storage.Warning is { } warning) return warning;
        if (input.HookWarning is { } hook) return hook;
        if (hotkeys is not null) return hotkeys;
        string shortcut = $"Смена раскладки — {settings.Shortcuts[ActionId.Convert]}.";
        return shortcut;
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void ShowWizard()
    {
        foreach (StackPanel panel in new[] { Overview, Dictionaries, Replacements, Shortcuts, Exclusions, About, Updates })
            panel.Visibility = Visibility.Collapsed;
        Wizard.Visibility = Visibility.Visible;
    }

    private void FinishWizard(object sender, RoutedEventArgs e)
    {
        if (!Save(settings with { WizardCompleted = true }, "Слог готов.")) return;
        SelectPage(nameof(Overview));
    }

    private void ApplyChrome()
    {
        ApplyTheme();
        if (settings.CompactMode)
        {
            MenuWidth.Width = new GridLength(0);
            Navigation.Visibility = Visibility.Collapsed;
            Pages.Visibility = Visibility.Collapsed;
            MinWidth = 360;
            MinHeight = 72;
            Width = 480;
            Height = 88;
            ResizeMode = ResizeMode.NoResize;
        }
        else if (Navigation.Visibility != Visibility.Visible)
        {
            MenuWidth.Width = new GridLength(218);
            Navigation.Visibility = Visibility.Visible;
            Pages.Visibility = Visibility.Visible;
            MinWidth = 620;
            MinHeight = 560;
            Width = 1020;
            Height = 890;
            ResizeMode = ResizeMode.CanResize;
        }
    }

    private void ApplyTheme()
    {
        if (!settings.FollowSystemTheme)
        {
            if (appliedDark == false) return;
            appliedDark = false;
            Paint(false);
            return;
        }
        bool dark = SystemIsDark();
        if (appliedDark == dark) return;
        appliedDark = dark;
        Paint(dark);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    private void MatchTitleBar(bool dark)
    {
        nint handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        int value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20, ref value, sizeof(int));
    }

    internal void Paint(bool dark)
    {
        MatchTitleBar(dark);
        SetBrush("Canvas", dark ? "#1D1D20" : "#F6F6F9");
        SetBrush("Sidebar", dark ? "#27272B" : "#EDEEF3");
        SetBrush("CardBrush", dark ? "#2B2B2F" : "#FFFFFF");
        SetBrush("Field", dark ? "#3B3B40" : "#F3F4F7");
        SetBrush("Ink", dark ? "#F5F5F7" : "#1D1D20");
        SetBrush("Stroke", dark ? "#404044" : "#E2E2E7");
        SetBrush("NavOn", dark ? "#0B6ED5" : "#096BDE");
        SetBrush("Hover", dark ? "#16FFFFFF" : "#10000000");
        SetBrush("SwitchOn", dark ? "#30C65B" : "#2FBA56");
        SetBrush("SwitchOff", dark ? "#606066" : "#B9BBC2");
        SetBrush("LinkInk", dark ? "#68B5FF" : "#0063CD");
        SetBrush("Muted", dark ? "#B7B7C1" : "#60616C");
        Resources["HeroStart"] = System.Windows.Media.ColorConverter.ConvertFromString(dark ? "#21344D" : "#E1EFFF");
        Resources["HeroEnd"] = System.Windows.Media.ColorConverter.ConvertFromString(dark ? "#33304A" : "#EBE7FF");
    }

    private void SetBrush(string key, string hex)
    {
        if (Resources[key] is SolidColorBrush brush && !brush.IsFrozen)
            brush.Color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        else
            Resources[key] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
    }

    private static bool SystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void MoveCaretBadge(string language)
    {
        if (choiceDialog != null || !settings.Enabled || !settings.ShowCaretBadge || language is not ("RU" or "EN") || !Win32.TryGetCaret(out var caret))
        {
            caretBadge.HideBadge();
            return;
        }
        caretBadge.Move(language, caret, appliedDark == true);
    }

    private void SignalReplacement()
    {
        if (!settings.SignalReplacements) return;
        caretBadge.Flash();
        try { System.Media.SystemSounds.Asterisk.Play(); }
        catch (InvalidOperationException) { }
    }

    private Window? choiceDialog;

    private void OfferChoice(string original, string first, string second, int? demoStart = null)
    {
        if (demoStart is null && input?.HasChoice(original) != true) return;
        choiceDialog?.Close();
        Win32.CaretPoint caret;
        if (demoStart != null)
        {
            var rect = Demo.GetRectFromCharacterIndex(Demo.CaretIndex);
            if (rect.IsEmpty) return;
            var point = Demo.PointToScreen(rect.TopLeft);
            caret = new((int)point.X, (int)point.Y, (int)(Demo.PointToScreen(rect.BottomLeft).Y - point.Y));
        }
        else if (!Win32.TryGetCaret(out caret))
        {
            input?.CancelChoice();
            return;
        }
        caretBadge.HideBadge();
        var foreground = Win32.GetForegroundWindow();
        var dialog = new Window
        {
            Title = "Варианты замены", ShowActivated = false, Width = 280, Height = 48,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent,
            WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true, ShowInTaskbar = false
        };
        // Keep the editor focused while the user clicks a suggestion (WM_MOUSEACTIVATE).
        dialog.SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(dialog) is System.Windows.Interop.HwndSource source)
                source.AddHook(KeepEditorActive);
        };
        static nint KeepEditorActive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message != 0x0021) return 0;
            handled = true;
            return 3; // MA_NOACTIVATE
        }
        var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 2 };
        Button Suggestion(string word)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = word, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = word, Focusable = false, Margin = new Thickness(2), Padding = new Thickness(5, 0, 5, 0),
                Foreground = (System.Windows.Media.Brush)Resources["Ink"],
                Background = (System.Windows.Media.Brush)Resources["Field"], BorderThickness = new Thickness(0)
            };
            AutomationProperties.SetName(button, word);
            return button;
        }
        var left = Suggestion(first);
        var right = Suggestion(second);
        var dismiss = Suggestion("×");
        dismiss.ToolTip = "Закрыть";
        AutomationProperties.SetName(dismiss, "Закрыть");
        dismiss.Width = 32;
        dismiss.Click += (_, _) => dialog.Close();
        var panel = new DockPanel();
        DockPanel.SetDock(dismiss, Dock.Right);
        panel.Children.Add(dismiss);
        choiceDialog = dialog;
        bool selecting = false;
        var started = Environment.TickCount64;
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        timeout.Tick += (_, _) =>
        {
            if (Win32.GetForegroundWindow() != foreground || !settings.Enabled || !settings.OfferChoices ||
                (demoStart is int start ? !Demo.IsKeyboardFocused || Demo.CaretIndex != start + original.Length + 1
                                       : input?.HasChoice(original) != true) ||
                (!dialog.IsMouseOver && Environment.TickCount64 - started >= 4000))
                dialog.Close();
        };
        dialog.Closed += (_, _) =>
        {
            timeout.Stop();
            if (!selecting && demoStart is null && input?.HasChoice(original) == true) input.CancelChoice();
            choiceDialog = null;
        };
        timeout.Start();
        left.Click += async (_, _) => await Choose(first);
        right.Click += async (_, _) => await Choose(second);

        async System.Threading.Tasks.Task Choose(string chosen)
        {
            selecting = true;
            dialog.Close();
            if (demoStart is int start)
            {
                string expected = original + " ";
                if (!settings.Enabled || DemoExcluded || Demo.SelectionLength != 0 ||
                    Demo.CaretIndex != start + expected.Length || !Demo.Text.AsSpan(start).StartsWith(expected)) return;
                ReplaceDemoText(start, expected.Length, chosen + " ");
                demoEdit = new(start, expected, chosen + " ", Alphabet.Other, Alphabet.Other);
                RefreshDemoFeedback();
                Demo.Focus();
            }
            else if (!await input.ApplyChoiceAsync(original, chosen))
                SetStatus("Текст или поле ввода изменились. Замена пропущена.");
        }
        row.Children.Add(left);
        row.Children.Add(right);
        panel.Children.Add(row);
        dialog.Content = new Border
        {
            Child = panel, Padding = new Thickness(3), CornerRadius = new CornerRadius(10),
            Background = (System.Windows.Media.Brush)Resources["CardBrush"],
            BorderBrush = (System.Windows.Media.Brush)Resources["Stroke"], BorderThickness = new Thickness(1)
        };
        CaretIndicator.Place(dialog, caret, false);
    }

    private void RememberWord(string word)
    {
        string token = word.Trim().TrimEnd('.', ',', '!', '?', ';', ':');
        if (token.Length is 0 or > 60 || TextRules.GetAlphabet(token) == Alphabet.Other)
        {
            SetStatus("Это слово нельзя добавить в исключения.");
            return;
        }
        var saved = SettingsImport.MergeWords(settings.Words, token);
        if (saved.Added == 0)
        {
            SetStatus($"«{token}» уже в списке «Мои слова».");
            return;
        }
        string draft = MyWords.Text;
        string updated = draft == settings.Words ? saved.Text : SettingsImport.MergeWords(draft, token).Text;
        if (Save(settings with { Words = saved.Text }, $"«{token}» больше не считается ошибкой.")) MyWords.Text = updated;
    }

    private void ImportLists(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Импорт исключений и автозамен", Filter = "Текстовые файлы (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 1_000_000)
            {
                SetStatus("Файл больше 1 МБ.");
                return;
            }
            var merged = SettingsImport.Merge(settings with
            {
                Exclusions = ExcludedApps.Text,
                Replacements = ReplacementEditor.Text
            }, File.ReadAllText(dialog.FileName));
            ExcludedApps.Text = merged.Exclusions;
            ReplacementEditor.Text = merged.Replacements;
            SetStatus("Строки добавлены в редактор. Нажмите «Сохранить», чтобы применить их.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetStatus("Файл не удалось прочитать.");
        }
    }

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
        choiceDialog?.Close();
        layoutTimer.Stop();
        updateTimer.Stop();
        update.Dispose();
        input.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        badge?.Dispose();
        trayIcon.Dispose();
        caretBadge.Close();
        base.OnClosed(e);
    }

#if DEBUG
    internal void TestSettings(Preferences settingsForTest) => Save(settingsForTest, "Тестовый профиль.");
#endif
}
