using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KeyFlow;

namespace Slog.Mac;

internal sealed class SettingsWindow : Window
{
    private static IBrush Canvas = Brush.Parse("#F2F2F7"), Sidebar = Brush.Parse("#FFFFFF"),
        Ink = Brush.Parse("#1C1C1E"), Muted = Brush.Parse("#59677B"), BorderTone = Brush.Parse("#E5E5EA"),
        Light = Brush.Parse("#E7F3FF"), Accent = Brush.Parse("#1264BA"), Field = Brush.Parse("#F2F2F7");
    private static readonly (ActionId Id, string Title)[] Actions =
    [
        (ActionId.Convert, "Исправить раскладку"), (ActionId.ChangeCase, "Изменить регистр"),
        (ActionId.Undo, "Отменить последнюю замену"), (ActionId.Pause, "Приостановить или возобновить"),
        (ActionId.Keep, "Это не ошибка")
    ];

    private readonly TextRules rules;
    private readonly SettingsStore store;
    private readonly Action exit;
    private readonly MacInput? input;
    private readonly TrayIcon tray;
    private readonly NativeMenuItem trayToggle;
    private readonly NativeMenuItem trayUpdates;
    private readonly DispatcherTimer layoutTimer;
    private readonly DispatcherTimer updateTimer;
    private readonly UpdateSession update = new(RuntimeInformation.ProcessArchitecture == Architecture.Arm64
        ? UpdatePlatform.MacAppleSilicon : UpdatePlatform.MacIntel);
    private readonly Dictionary<Alphabet, WindowIcon> layoutIcons = [];
    private readonly ContentControl page = new();
    private readonly StackPanel nav = new() { Spacing = 5 };
    private readonly TextBlock status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock rulePreview = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly Window caretBadge = new()
    {
        Width = 52, Height = 28, CanResize = false, ShowInTaskbar = false, SystemDecorations = SystemDecorations.None,
        Topmost = true, Background = Brushes.Transparent, Focusable = false
    };
    private readonly TextBlock caretLabel = new() { Foreground = Brushes.White, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Border? menuBorder, footerBorder;
    private Grid? rootGrid;
    private TextBlock? brandLabel, languagesLabel;
    private ScrollViewer? pageScroll;
    private bool compactApplied;
    private bool? appliedDark;
    private readonly TextBox demo = EditBox(64, ""), words = EditBox(200, ""), replacements = EditBox(220, ""), exclusions = EditBox(180, ""),
        licenseKey = EditBox(52, "");
    private Preferences settings;
    private TextBlock? updateMessage;
    private Button? checkUpdate, downloadUpdate;
    private (int Start, string Before, string After)? lastDemoEdit;
    private Alphabet? displayedLayout;
    private string connected = "Проверяется доступ к вводу macOS.";
    private int section;
    private bool quitting;

    public SettingsWindow(TextRules rules, SettingsStore store, Action exit)
    {
        this.rules = rules;
        this.store = store;
        this.exit = exit;
        settings = LicenseGate.StartTrialIfNeeded(store, store.Load());
        rules.Configure(settings);
        words.Text = settings.Words;
        replacements.Text = settings.Replacements;
        exclusions.Text = settings.Exclusions;
        Title = "Слог";
        Width = 1040;
        Height = 900;
        MinWidth = 840;
        MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Canvas;
        Foreground = Ink;
        FontFamily = new FontFamily(".AppleSystemUIFont, Inter, Segoe UI");
        FontSize = 14;

        using var image = AssetLoader.Open(new Uri("avares://Slog/Assets/Slog.png"));
        Icon = new WindowIcon(image);
        var show = new NativeMenuItem("Открыть Слог");
        show.Click += (_, _) => OpenWindow();
        trayToggle = new NativeMenuItem();
        trayToggle.Click += (_, _) => Toggle();
        trayUpdates = new NativeMenuItem("Обновления");
        trayUpdates.Click += (_, _) => { OpenWindow(); ShowSection(6); };
        var quit = new NativeMenuItem("Выйти из Слога");
        quit.Click += (_, _) => Quit();
        tray = new TrayIcon { Icon = Icon, IsVisible = true, ToolTipText = "Слог", Menu = new NativeMenu() };
        tray.Menu.Items.Add(show);
        tray.Menu.Items.Add(trayToggle);
        tray.Menu.Items.Add(trayUpdates);
        tray.Menu.Items.Add(new NativeMenuItemSeparator());
        tray.Menu.Items.Add(quit);
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });
        tray.Clicked += (_, _) => OpenWindow();

        update.Changed += RefreshUpdateView;
        update.FoundAutomatically += version => status.Text =
            $"Доступна версия {version}. Слог ничего не устанавливает, пока не нажата кнопка.";
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            if (settings.AutoCheckUpdates) await update.CheckAsync(automatic: true);
        };

        if (OperatingSystem.IsMacOS())
        {
            input = new MacInput(rules, settings);
            input.Pause += Toggle;
            input.LocalShortcut += DemoShortcut;
            input.Replaced += SignalReplacement;
            input.ChoiceRequested += (word, first, second) => Dispatcher.UIThread.Post(() => OfferChoice(word, first, second));
            input.KeepWord += RememberWord;
            input.Connection += message => { connected = message; status.Text = message; if (section == 0) ShowSection(0); };
        }

        layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        layoutTimer.Tick += (_, _) => UpdateLayoutBadge();
        if (input is not null)
        {
            foreach (var (layout, name) in new[] { (Alphabet.English, "en"), (Alphabet.Russian, "ru"), (Alphabet.Other, "other") })
            {
                using var stream = AssetLoader.Open(new Uri($"avares://Slog/Assets/layout-{name}.png"));
                layoutIcons[layout] = new WindowIcon(stream);
            }
        }

        ConfigureLayout();
        demo.TextChanged += (_, _) =>
        {
            string text = demo.Text ?? "";
            if (lastDemoEdit is { } edit && (edit.Start > text.Length ||
                !text.AsSpan(edit.Start).StartsWith(edit.After, StringComparison.Ordinal))) lastDemoEdit = null;
        };
        demo.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key == Key.Space && key.KeyModifiers == KeyModifiers.None && CorrectDemo()) key.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var access = LicenseGate.Evaluate(settings, DateTime.UtcNow);
        status.Text = store.Warning ?? access.BlockMessage ?? (access.Title == "Пробный период"
            ? access.Detail : "Настройки сохраняются на этом Mac.");
        UpdateTray();
        replacements.TextChanged += (_, _) => rulePreview.Text = TextRules.PreviewReplacements(replacements.Text ?? "");
        rulePreview.Text = TextRules.PreviewReplacements(replacements.Text ?? "");
        caretBadge.Content = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2), Child = caretLabel,
            Background = Brush.Parse("#29425D")
        };
        var compact = new NativeMenuItem("Компактный режим");
        compact.Click += (_, _) => Save(settings with { CompactMode = !settings.CompactMode },
            settings.CompactMode ? "Обычное окно." : "Компактный режим: меню и строка состояния.");
        tray.Menu.Items.Insert(2, compact);
        ShowSection(0);
        ApplyChrome();
        if (!settings.WizardCompleted) ShowSection(0);
        Closing += (_, args) => { if (!quitting) { args.Cancel = true; Hide(); caretBadge.Hide(); } };
        Closed += (_, _) => { choiceDialog?.Close(); layoutTimer.Stop(); updateTimer.Stop(); update.Dispose(); input?.Dispose(); tray.Dispose(); };
    }

    public void StartDesktop(bool background)
    {
        input?.Start();
        updateTimer.Start();
        if (input is not null)
        {
            UpdateLayoutBadge();
            layoutTimer.Start();
        }
        // Never hide the permissions or onboarding instructions on a broken first run.
        if (!(background || settings.StartHiddenOnMac) || !settings.WizardCompleted ||
            input?.Connected != true || store.Warning != null) OpenWindow();
    }

    private void ConfigureLayout()
    {
        var logo = new Image { Width = 36, Height = 36, Source = new Avalonia.Media.Imaging.Bitmap(
            AssetLoader.Open(new Uri("avares://Slog/Assets/Slog.png"))) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(8, 0, 0, 26) };
        brand.Children.Add(logo);
        var brandTitle = Label("Слог", 22, Ink, bold: true);
        brandLabel = brandTitle;
        brandTitle.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(brandTitle);
        var rail = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(brand, Dock.Top);
        rail.Children.Add(brand);
        DockPanel.SetDock(nav, Dock.Top);
        rail.Children.Add(nav);
        var languages = Label("Русский  ·  English", 13, Muted);
        languagesLabel = languages;
        languages.Margin = new Thickness(12, 0, 0, 4);
        DockPanel.SetDock(languages, Dock.Bottom);
        rail.Children.Add(languages);

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("236,*"), RowDefinitions = new RowDefinitions("*,Auto") };
        var menu = new Border
        {
            Background = Sidebar, Padding = new Thickness(14, 22, 12, 16), Child = rail,
            BorderBrush = BorderTone, BorderThickness = new Thickness(0, 0, 1, 0)
        };
        Grid.SetRowSpan(menu, 2);
        menuBorder = menu;
        layout.Children.Add(menu);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(32, 26, 36, 12), Child = page }
        };
        Grid.SetColumn(scroll, 1);
        pageScroll = scroll;
        layout.Children.Add(scroll);
        var footer = new Border
        {
            Padding = new Thickness(32, 10), Background = Sidebar, Child = status,
            BorderBrush = BorderTone, BorderThickness = new Thickness(0, 1, 0, 0)
        };
        rootGrid = layout;
        footerBorder = footer;
        Grid.SetColumn(footer, 1);
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);
        Content = layout;
    }

    private void ShowSection(int index)
    {
        ApplyTheme();
        section = index;
        nav.Children.Clear();
        string[] labels = ["Обзор", "Словари", "Автозамены", "Горячие клавиши", "Исключения", "Лицензия", "Обновления"];
        for (int i = 0; i < labels.Length; i++)
        {
            int target = i;
            Button tab = ActionButton(labels[i], () => ShowSection(target));
            tab.HorizontalAlignment = HorizontalAlignment.Stretch;
            tab.HorizontalContentAlignment = HorizontalAlignment.Left;
            tab.Background = i == section ? Light : Brushes.Transparent;
            tab.Foreground = i == section ? Accent : Ink;
            tab.FontWeight = i == section ? FontWeight.SemiBold : FontWeight.Normal;
            tab.Padding = new Thickness(12, 9);
            tab.CornerRadius = new CornerRadius(12);
            tab.BorderThickness = new Thickness(0);
            nav.Children.Add(tab);
        }
        // Detach the previous page before reusing a user's draft editor.
        if (page.Content is Panel old) DetachEditors(old);
        page.Content = null;
        page.Content = index switch
        {
            0 => Overview(), 1 => Dictionaries(), 2 => Replacements(), 3 => Shortcuts(), 4 => Exclusions(), 5 => LicensePage(), _ => Updates()
        };
    }

    private void DetachEditors(Control root)
    {
        if (root is Panel panel)
            foreach (Control child in panel.Children.ToArray())
            {
                if (child == demo || child == words || child == replacements || child == exclusions || child == licenseKey) panel.Children.Remove(child);
                else DetachEditors(child);
            }
        else if (root is Border { Child: { } child }) DetachEditors(child);
    }

    private StackPanel Overview()
    {
        var view = Header("Исправление ввода", "Смена раскладки и исправление опечаток в текстовых полях macOS.");
        bool active = settings.Enabled && input?.Connected == true;
        string title = !settings.Enabled ? "Слог на паузе" : active ? "Слог активен" : "Ввод недоступен";
        view.Children.Add(Card(Group(Row(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
            Background = active ? Brushes.SeaGreen : Brushes.DarkOrange, VerticalAlignment = VerticalAlignment.Center },
            Label(title, 20, Ink, true)),
            Label(connected, 14, Muted), Label($"Отмена замены — {UndoShortcut()}", 13, Muted),
            Row(ActionButton(settings.Enabled ? "Приостановить" : "Возобновить", Toggle, true),
                ActionButton("Разрешения macOS", () => input?.RequestPermissions()))), Light));
        var contextual = ToggleBox("Учитывать предыдущее слово", settings.ContextualTypos,
            enabled => settings with { ContextualTypos = enabled });
        contextual.IsEnabled = settings.AutoTypos;
        view.Children.Add(Card(Group(Label("Автоматические действия", 18, Ink, true),
            ToggleBox("При запуске оставлять Слог в строке меню", settings.StartHiddenOnMac,
                enabled => settings with { StartHiddenOnMac = enabled }),
            ToggleBox("Менять раскладку после пробела", settings.AutoLayout, enabled => settings with { AutoLayout = enabled }),
            ToggleBox("Исправлять опечатки", settings.AutoTypos, enabled => settings with { AutoTypos = enabled }),
            contextual, ToggleBox("Исправлять две заглавные буквы", settings.FixShift, enabled => settings with { FixShift = enabled }),
            ToggleBox("Исправлять случайный Caps Lock", settings.FixCapsLock, enabled => settings with { FixCapsLock = enabled }),
            ToggleBox("Убирать двойной пробел", settings.FixDoubleSpace, enabled => settings with { FixDoubleSpace = enabled }),
            ToggleBox("Исправлять всю фразу в чужой раскладке", settings.PhraseLayout, enabled => settings with { PhraseLayout = enabled }),
            ToggleBox("Русские кавычки и тире", settings.RussianTypography, enabled => settings with { RussianTypography = enabled }),
            ToggleBox("При низкой уверенности предлагать два варианта", settings.OfferChoices, enabled => settings with { OfferChoices = enabled }),
            ToggleBox("Короткий сигнал при замене", settings.SignalReplacements, enabled => settings with { SignalReplacements = enabled }),
            ToggleBox("Показывать RU/EN у курсора", settings.ShowCaretBadge, enabled => settings with { ShowCaretBadge = enabled }),
            ToggleBox("Подставлять символы и фразы", settings.Expand, enabled => settings with { Expand = enabled }))));
        if (!settings.WizardCompleted)
            view.Children.Insert(0, Card(Group(Label("Первый запуск", 18, Ink, true),
                Label("Добавьте раскладки Russian и English. 14 дней Слог работает без ключа. Для ввода в других программах нужны «Универсальный доступ» и «Мониторинг ввода».", 14, Muted),
                Row(ActionButton("Разрешения macOS", () => input?.RequestPermissions()),
                    ActionButton("Начать", () => { if (Save(settings with { WizardCompleted = true }, "Слог готов.")) ShowSection(0); }, true)))));
        view.Children.Add(Card(Group(Label("Попробуйте здесь", 16, Ink, true), Bubble("Введите ghbdtn или black teaa и нажмите пробел."),
            demo, ActionButton("Проверить", () =>
            {
                if (string.IsNullOrWhiteSpace(demo.Text)) demo.Text = "ghbdtn";
                demo.Focus();
                demo.SelectionStart = demo.SelectionEnd = demo.CaretIndex = demo.Text.TrimEnd(' ').Length;
                CorrectDemo();
            }, true))));
        return view;
    }

    private StackPanel Dictionaries()
    {
        var view = Header("Словари", "Словоформы, правила для опечаток и локальная модель доступны без интернета.");
        var totals = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        totals.Children.Add(Card(Group(Label("Русский", 15, Ink, true), Label($"{rules.RussianCount:N0}", 23, Accent),
            Label($"Правила для опечаток · {rules.RussianCorrectionCount:N0}", 13, Muted))));
        var english = Card(Group(Label("Английский", 15, Ink, true), Label($"{rules.EnglishCount:N0}", 23, Accent),
            Label($"Правила для опечаток · {rules.EnglishCorrectionCount:N0}", 13, Muted)));
        Grid.SetColumn(english, 1);
        totals.Children.Add(english);
        view.Children.Add(totals);
        view.Children.Add(Label($"Локальная модель · {rules.ContextPairCount:N0} сочетаний слов", 14, Muted));
        var import = ActionButton("Импорт TXT", () => _ = ImportWords());
        view.Children.Add(Card(Group(Label("Мои слова", 18, Ink, true), Label("Записывайте имена и термины через пробел или с новой строки.", 14, Muted),
            words, Row(import, ActionButton("Экспорт TXT", () => _ = ExportWords()), ActionButton("Сохранить", SaveWords, true)))));
        return view;
    }

    private StackPanel Replacements()
    {
        var view = Header("Автозамены", "Слог подставляет знак или фразу после пробела.");
        var saveRules = ActionButton("Сохранить", () =>
        {
            string text = replacements.Text ?? "";
            if (TextRules.FirstInvalidRule(text) is { } error)
            {
                status.Text = $"Ошибка в строке {error.Number}. Используйте формат «ключ = текст» без пробелов в ключе.";
                replacements.Focus();
                replacements.SelectionStart = error.Start;
                replacements.SelectionEnd = error.Start + error.Length;
            }
            else Save(settings with { Replacements = text }, "Правила сохранены.");
        }, true);
        view.Children.Add(Card(Group(Label("Правила замены", 16, Ink, true), Bubble("Одно правило на строку, например (c) = ©."),
            replacements, rulePreview, Row(ActionButton("Импорт файла", () => _ = ImportLists()), saveRules))));
        return view;
    }

    private StackPanel Exclusions()
    {
        var view = Header("Исключения", "Слог пропускает ввод в перечисленных приложениях.");
        view.Children.Add(Card(Group(Label("Приложения", 18, Ink, true), Label("Одно имя приложения на строку, например Terminal или Safari. Файл может содержать и исключения, и правила «ключ = значение».", 14, Muted), exclusions,
            Row(ActionButton("Импорт файла", () => _ = ImportLists()),
                ActionButton("Сохранить", () => Save(settings with { Exclusions = exclusions.Text ?? "" }, "Исключения сохранены."), true)))));
        return view;
    }

    private StackPanel LicensePage()
    {
        var access = LicenseGate.Evaluate(settings, DateTime.UtcNow);
        if (string.IsNullOrEmpty(licenseKey.Text)) licenseKey.Text = settings.LicenseKey;
        var view = Header("Лицензия", "Первые 14 дней Слог исправляет ввод без ключа. Семейный ключ один на 3 компьютера: следующий компьютер учитывается, когда на нём активируют уже обновлённый ключ.");
        view.Children.Add(Card(Group(Label(access.Title, 18, Ink, true), Label(access.Detail, 14, Muted),
            Label("Лицензионный ключ", 14, Muted), licenseKey,
            ActionButton("Активировать", ActivateLicense, true),
            Label("Ключи разработки подписывает секрет в LicenseSecret.cs. Перед продажей замените его. Платёжный сервис не подключён.", 13, Muted))));
        return view;
    }

    private void ActivateLicense()
    {
        string key = (licenseKey.Text ?? "").Trim();
        if (!LicenseKeys.TryClaim(key, settings.MachineId, DateTime.UtcNow, out string updated, out string detail))
        {
            status.Text = detail.Length == 0 ? "Ключ не подошёл. Проверьте строку." : detail;
            return;
        }
        licenseKey.Text = updated;
        if (Save(settings with { LicenseKey = updated }, detail) && section == 5) ShowSection(5);
    }

    private StackPanel Updates()
    {
        var view = Group(Label("Обновления", 28, Ink, true));
        updateMessage = Label(update.Message, 14, Muted);
        checkUpdate = ActionButton("Проверить сейчас", () => _ = update.CheckAsync(automatic: false));
        downloadUpdate = ActionButton("Скачать обновление", () => _ = update.DownloadAsync(SaveUpdateArchive,
            "Архив проверен и сохранён в папке «Загрузки»."), true);
        view.Children.Add(Card(Group(Label($"Установленная версия {GitHubUpdates.CurrentVersion}", 18, Ink, true), updateMessage,
            Label("Проверка ничего не скачивает. Файл сохраняется только по кнопке.", 13, Muted),
            ToggleBox("Автоматически проверять наличие новых версий", settings.AutoCheckUpdates,
                enabled => settings with { AutoCheckUpdates = enabled }),
            Row(checkUpdate, downloadUpdate, ActionButton("Релизы GitHub", OpenUpdateRelease)))));
        RefreshUpdateView();
        return view;
    }

    private void RefreshUpdateView()
    {
        if (section != 6 || updateMessage is null || checkUpdate is null || downloadUpdate is null) return;
        updateMessage.Text = update.Message;
        checkUpdate.IsEnabled = !update.Busy;
        downloadUpdate.IsEnabled = !update.Busy;
        downloadUpdate.IsVisible = update.Release?.Package is not null;
    }

    private void OpenUpdateRelease()
    {
        string url = update.Release?.Page.AbsoluteUri ?? GitHubUpdates.Repository + "/releases";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { status.Text = "Не удалось открыть страницу релизов."; }
    }

    private static void SaveUpdateArchive(string path, Version version)
    {
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(downloads);
        string target = Path.Combine(downloads, Path.GetFileName(path));
        if (File.Exists(target))
        {
            string newName = $"{Path.GetFileNameWithoutExtension(path)}-{Guid.NewGuid():N}.zip";
            target = Path.Combine(downloads, newName);
        }
        File.Move(path, target);
        var reveal = new ProcessStartInfo("/usr/bin/open");
        reveal.ArgumentList.Add("-R");
        reveal.ArgumentList.Add(target);
        Process.Start(reveal)?.Dispose();
    }

    private StackPanel Shortcuts()
    {
        var view = Header("Горячие клавиши", "Действуют в поддерживаемых полях ввода. Для F-клавиш на Mac может понадобиться Fn.");
        var list = new StackPanel { Spacing = 9 };
        foreach (var (id, title) in Actions)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var name = Label(title, 14, Ink);
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            var button = ActionButton(settings.Shortcuts[id].ToString().Replace("Alt", "Option"), () => _ = EditShortcut(id, title));
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
            list.Children.Add(row);
        }
        view.Children.Add(Card(list));
        view.Children.Add(ActionButton("Вернуть сочетания по умолчанию", () =>
        {
            if (Save(settings with { Shortcuts = Preferences.DefaultShortcuts() }, "Сочетания восстановлены.")) ShowSection(3);
        }));
        return view;
    }

    private async Task EditShortcut(ActionId action, string title)
    {
        var dialog = new Window { Title = "Горячая клавиша", Width = 470, Height = 180, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var hint = Label("Нажмите Control или Option вместе с буквой, цифрой или F1–F11.", 14, Muted);
        dialog.Content = new Border { Padding = new Thickness(20), Child = Group(Label(title, 18, Ink, true), hint,
            ActionButton("Отмена", () => dialog.Close(null))) };
        dialog.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key == Key.Escape) { dialog.Close(null); return; }
            uint flags = ((key.KeyModifiers & KeyModifiers.Alt) != 0 ? 1u : 0) |
                ((key.KeyModifiers & KeyModifiers.Control) != 0 ? 2u : 0) | ((key.KeyModifiers & KeyModifiers.Shift) != 0 ? 4u : 0);
            uint value = key.Key switch
            {
                >= Key.A and <= Key.Z => (uint)('A' + (key.Key - Key.A)),
                >= Key.D0 and <= Key.D9 => (uint)('0' + (key.Key - Key.D0)),
                >= Key.F1 and <= Key.F11 => (uint)(0x70 + (key.Key - Key.F1)), _ => 0
            };
            var shortcut = new Shortcut(flags, value);
            if (!shortcut.Valid || (key.KeyModifiers & KeyModifiers.Meta) != 0) return;
            key.Handled = true;
            if (settings.Shortcuts.Any(pair => pair.Key != action && pair.Value == shortcut))
                hint.Text = "Это сочетание уже используется в Слоге.";
            else dialog.Close(shortcut);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        if (input != null) input.Capturing = true;
        try
        {
            if (await dialog.ShowDialog<Shortcut?>(this) is not { } shortcut) return;
            var updated = new Dictionary<ActionId, Shortcut>(settings.Shortcuts) { [action] = shortcut };
            if (Save(settings with { Shortcuts = updated }, "Сочетание сохранено.")) ShowSection(3);
        }
        finally { if (input != null) input.Capturing = false; }
    }

    private void SaveWords()
    {
        var result = SettingsImport.MergeWords("", words.Text ?? "");
        if (result.Invalid > 0)
        { status.Text = "Введите русские или английские слова длиной до 60 символов."; return; }
        if (Save(settings with { Words = result.Text }, $"Сохранено слов — {result.Added:N0}. Удалено повторов — {result.Duplicates:N0}."))
            words.Text = result.Text;
    }

    private async Task ExportWords()
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Экспорт словаря", SuggestedFileName = "Slog.txt", DefaultExtension = "txt",
                FileTypeChoices = [new FilePickerFileType("Текстовый файл") { Patterns = ["*.txt"] }]
            });
            if (file == null) return;
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(words.Text ?? "");
            }
            status.Text = "Содержимое редактора сохранено в TXT.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { status.Text = "Не удалось записать файл словаря."; }
    }

    private async Task ImportWords()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        { Title = "Импорт словаря", FileTypeFilter = [new FilePickerFileType("Текстовый файл") { Patterns = ["*.txt"] }] });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > 4_000_000) { status.Text = "Выберите TXT-файл до 4 МБ."; return; }
            using var reader = new StreamReader(stream);
            string text = await reader.ReadToEndAsync();
            string draft = words.Text ?? "";
            var merged = await System.Threading.Tasks.Task.Run(() => SettingsImport.MergeWords(draft, text));
            if ((words.Text ?? "") != draft)
            {
                status.Text = "Словарь изменён. Повторите импорт.";
                return;
            }
            if (merged.Added > 0) words.Text = merged.Text;
            status.Text = merged.Summary;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { status.Text = "Файл не удалось прочитать."; }
    }

    private bool CorrectDemo()
    {
        if (!settings.Enabled || demo.SelectionStart != demo.SelectionEnd || demo.Text is not { } text) return false;
        int end = demo.CaretIndex;
        int start = WordStart(text, end);
        if (end == start || end - start > 64) return false;
        int previousEnd = start;
        while (previousEnd > 0 && text[previousEnd - 1] == ' ') previousEnd--;
        string token = text[start..end];
        int previousStart = WordStart(text, previousEnd);
        string context = text[previousStart..previousEnd];
        var result = rules.Correct(token, TextRules.DominantAlphabet(token), settings, context);
        if (result is null && previousEnd < start && rules.CorrectPrecedingLetter(context, token, settings) is { } first)
        {
            result = (first + text[previousEnd..end], Alphabet.Other);
            start = previousStart;
            token = text[start..end];
        }
        if (result is null && previousEnd > previousStart)
        {
            int beforeEnd = previousStart;
            while (beforeEnd > 0 && text[beforeEnd - 1] == ' ') beforeEnd--;
            int beforeStart = WordStart(text, beforeEnd);
            string before = text[beforeStart..beforeEnd];
            if (before.Length > 0 && rules.CorrectInPhrase(before, context, token, TextRules.DominantAlphabet(token), settings) is { } fixedPrior)
            {
                result = (fixedPrior + text[previousEnd..end], Alphabet.Other);
                start = previousStart;
                token = text[start..end];
            }
        }
        if (rules.LeadingLayoutFix(text, end, settings) is { } lead && lead.Start < start)
        {
            result = (lead.Letter + text[(lead.Start + 1)..start] + (result?.Text ?? token), result?.Layout ?? Alphabet.Other);
            start = lead.Start;
            token = text[start..end];
        }
        if (result is null && rules.LowConfidenceChoice(token, TextRules.DominantAlphabet(token), settings, context) is { } choice)
        {
            ReplaceDemo(start, end - start, token + " ");
            OfferChoice(token, choice.First, choice.Second, start);
            return true;
        }
        if (result is not { } correction || correction.Text == token) return false;
        int consume = end < text.Length && text[end] == ' ' ? 1 : 0;
        ReplaceDemo(start, end - start + consume, correction.Text + " ");
        lastDemoEdit = (start, token + " ", correction.Text + " ");
        input?.SwitchLayout(correction.Layout);
        status.Text = $"Исправлено «{token}» → «{correction.Text}».";
        return true;
    }

    private void DemoShortcut(ActionId action)
    {
        if (!demo.IsFocused || demo.Text is not { } text) return;
        int start = Math.Min(demo.SelectionStart, demo.SelectionEnd);
        int end = Math.Max(demo.SelectionStart, demo.SelectionEnd);
        if (action == ActionId.Keep)
        {
            int caret = demo.CaretIndex;
            while (caret > 0 && text[caret - 1] == ' ') caret--;
            int wordStart = WordStart(text, caret);
            if (caret > wordStart) RememberWord(text[wordStart..caret]);
            return;
        }
        if (action == ActionId.Undo)
        {
            if (start == end && lastDemoEdit is { } edit && end >= edit.Start + edit.After.Length &&
                text.AsSpan(edit.Start).StartsWith(edit.After, StringComparison.Ordinal))
            {
                ReplaceDemo(edit.Start, edit.After.Length, edit.Before);
                demo.CaretIndex = end - edit.After.Length + edit.Before.Length;
                demo.SelectionStart = demo.SelectionEnd = demo.CaretIndex;
                lastDemoEdit = null;
                status.Text = "Последнее исправление отменено.";
            }
            return;
        }
        int tokenEnd = end;
        if (start == end)
        {
            while (tokenEnd > 0 && text[tokenEnd - 1] == ' ') tokenEnd--;
            start = WordStart(text, tokenEnd);
        }
        if (tokenEnd == start) return;
        string original = text[start..tokenEnd];
        string replacement = action == ActionId.ChangeCase ? TextRules.ToggleCase(original) :
            TextRules.Convert(original, TextRules.DominantAlphabet(original));
        if (replacement == original) return;
        string tail = text[tokenEnd..end];
        ReplaceDemo(start, end - start, replacement + tail);
        lastDemoEdit = (start, original + tail, replacement + tail);
        if (action == ActionId.Convert) input?.SwitchLayout(TextRules.DominantAlphabet(replacement));
    }

    private static int WordStart(string text, int end)
    {
        while (end > 0 && !char.IsWhiteSpace(text[end - 1])) end--;
        return end;
    }

    private void ReplaceDemo(int start, int length, string replacement)
    {
        string text = demo.Text ?? "";
        demo.Text = text[..start] + replacement + text[(start + length)..];
        demo.CaretIndex = start + replacement.Length;
        demo.SelectionStart = demo.SelectionEnd = demo.CaretIndex;
    }

    private Control ToggleBox(string label, bool isChecked, Func<bool, Preferences> apply)
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = isChecked, OnContent = "", OffContent = "", MinWidth = 48,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.IsCheckedChanged += (_, _) =>
        {
            Save(apply(toggle.IsChecked == true), "Настройки сохранены.");
            if (label == "Исправлять опечатки") ShowSection(0);
        };
        var caption = Label(label, 15, Ink);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 36 };
        row.Children.Add(caption);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return row;
    }

    private bool Save(Preferences updated, string message)
    {
        try
        {
            store.Save(updated);
            settings = updated;
            if (input != null) input.Configure(settings);
            else rules.Configure(settings);
            status.Text = message;
            UpdateTray();
            ApplyChrome();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { status.Text = "Настройки не удалось сохранить."; return false; }
    }

    private void Toggle() { Save(settings with { Enabled = !settings.Enabled }, "Режим работы обновлён."); if (section == 0) ShowSection(0); }
    private void UpdateTray()
    {
        trayToggle.Header = settings.Enabled ? "Приостановить" : "Возобновить";
        string layout = displayedLayout switch { Alphabet.Russian => "RU", Alphabet.English => "EN", _ => "—" };
        tray.ToolTipText = $"Слог · {layout} · Отмена {UndoShortcut()}";
    }

    private string UndoShortcut() => settings.Shortcuts[ActionId.Undo].ToString().Replace("Alt", "Option");

    private void UpdateLayoutBadge()
    {
        if (input is null) return;
        if (ApplyTheme()) ShowSection(section);
        Alphabet layout = input.ActiveLayout();
        MoveCaretBadge(layout);
        if (layout == displayedLayout) return;
        displayedLayout = layout;
        tray.Icon = layoutIcons[layout];
        UpdateTray();
    }

    private bool ApplyTheme()
    {
        bool dark = settings.FollowSystemTheme && Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        if (appliedDark == dark) return false;
        appliedDark = dark;
        Canvas = Brush.Parse(dark ? "#1C1C1E" : "#F2F2F7");
        Sidebar = Brush.Parse(dark ? "#2C2C2E" : "#FFFFFF");
        Ink = Brush.Parse(dark ? "#F2F2F7" : "#1C1C1E");
        BorderTone = Brush.Parse(dark ? "#3A3A3C" : "#E5E5EA");
        Field = Brush.Parse(dark ? "#3A3A3C" : "#F2F2F7");
        Muted = Brush.Parse(dark ? "#BBC6D6" : "#59677B");
        Accent = Brush.Parse(dark ? "#85C7FF" : "#1264BA");
        Light = Brush.Parse(dark ? "#1A3A52" : "#E7F3FF");
        Background = Canvas;
        Foreground = Ink;
        status.Foreground = Muted;
        rulePreview.Foreground = Muted;
        if (brandLabel != null) brandLabel.Foreground = Ink;
        if (languagesLabel != null) languagesLabel.Foreground = Muted;
        foreach (var border in new[] { menuBorder, footerBorder })
            if (border != null) { border.Background = Sidebar; border.BorderBrush = BorderTone; }
        foreach (var box in new[] { demo, words, replacements, exclusions, licenseKey })
        {
            box.Background = Field;
            box.Foreground = Ink;
            box.BorderBrush = BorderTone;
        }
        return true;
    }

    private void ApplyChrome()
    {
        if (menuBorder is null || pageScroll is null || rootGrid is null || footerBorder is null) return;
        rootGrid.ColumnDefinitions[0].Width = new GridLength(settings.CompactMode ? 0 : 236);
        Grid.SetRow(footerBorder, settings.CompactMode ? 0 : 1);
        Grid.SetRowSpan(footerBorder, settings.CompactMode ? 2 : 1);
        if (settings.CompactMode)
        {
            menuBorder.IsVisible = false;
            pageScroll.IsVisible = false;
            MinWidth = 360;
            MinHeight = 72;
            Width = 480;
            Height = 96;
            CanResize = false;
        }
        else if (compactApplied)
        {
            menuBorder.IsVisible = true;
            pageScroll.IsVisible = true;
            MinWidth = 840;
            MinHeight = 700;
            Width = 1040;
            Height = 900;
            CanResize = true;
        }
        compactApplied = settings.CompactMode;
    }

    private void MoveCaretBadge(Alphabet layout)
    {
        if (!settings.ShowCaretBadge || input?.TryCaret(out int x, out int y) != true || layout is Alphabet.Other)
        {
            caretBadge.Hide();
            return;
        }
        caretLabel.Text = layout == Alphabet.Russian ? "RU" : "EN";
        var screen = Screens?.Primary;
        int top = y;
        if (screen is not null && y > screen.Bounds.Height / 2)
            top = (int)(screen.Bounds.Height - y);
        caretBadge.Position = new PixelPoint(x + 12, Math.Max(0, top - 30));
        if (!caretBadge.IsVisible) caretBadge.Show();
    }

    private void SignalReplacement()
    {
        if (!settings.SignalReplacements || !OperatingSystem.IsMacOS()) return;
        try { NSBeep(); } catch (DllNotFoundException) { }
        caretLabel.Foreground = Accent;
    }

    private Window? choiceDialog;

    private void OfferChoice(string original, string first, string second, int? demoStart = null)
    {
        if (demoStart is null && input?.HasChoice(original) != true) return;
        choiceDialog?.Close();
        var dialog = new Window
        {
            Title = "Два варианта", Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            ShowActivated = false, Topmost = true, ShowInTaskbar = false, Background = Sidebar,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        dialog.Content = new Border
        {
            Padding = new Thickness(20),
            Child = Group(Label($"«{original}» можно заменить так:", 15, Ink),
                ActionButton(first, () => Choose(first), true), ActionButton(second, () => Choose(second)))
        };
        choiceDialog = dialog;
        bool selecting = false;
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => dialog.Close();
        dialog.Closed += (_, _) =>
        {
            timeout.Stop();
            if (!selecting && demoStart is null && input?.HasChoice(original) == true) input.ReleaseOffer();
            choiceDialog = null;
        };
        timeout.Start();
        dialog.Show();

        void Choose(string chosen)
        {
            selecting = true;
            dialog.Close();
            if (demoStart is int start)
            {
                string expected = original + " ";
                if (!settings.Enabled || demo.Text is not { } text || demo.SelectionStart != demo.SelectionEnd ||
                    demo.CaretIndex != start + expected.Length || !text.AsSpan(start).StartsWith(expected)) return;
                ReplaceDemo(start, expected.Length, chosen + " ");
                lastDemoEdit = (start, expected, chosen + " ");
                demo.Focus();
            }
            else if (input?.ApplyChoice(original, chosen) != true)
                status.Text = "Текст или поле ввода изменились. Замена пропущена.";
        }
    }

    private void RememberWord(string word)
    {
        string token = word.Trim().TrimEnd('.', ',', '!', '?', ';', ':');
        if (token.Length is 0 or > 60 || TextRules.GetAlphabet(token) == Alphabet.Other)
        {
            status.Text = "Это слово нельзя добавить в исключения.";
            return;
        }
        var saved = SettingsImport.MergeWords(settings.Words, token);
        if (saved.Added == 0)
        {
            status.Text = $"«{token}» уже в списке «Мои слова».";
            return;
        }
        string draft = words.Text ?? "";
        string updated = draft == settings.Words ? saved.Text : SettingsImport.MergeWords(draft, token).Text;
        if (Save(settings with { Words = saved.Text }, $"«{token}» больше не считается ошибкой.")) words.Text = updated;
    }

    private async Task ImportLists()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Импорт исключений и автозамен",
            FileTypeFilter = [new FilePickerFileType("Текстовый файл") { Patterns = ["*.txt"] }]
        });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > 1_000_000) { status.Text = "Файл больше 1 МБ."; return; }
            using var reader = new StreamReader(stream);
            var merged = SettingsImport.Merge(settings with
            {
                Exclusions = exclusions.Text ?? "",
                Replacements = replacements.Text ?? ""
            }, await reader.ReadToEndAsync());
            exclusions.Text = merged.Exclusions;
            replacements.Text = merged.Replacements;
            status.Text = "Строки добавлены в редактор. Нажмите «Сохранить».";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "Файл не удалось прочитать.";
        }
    }

    [DllImport("/System/Library/Frameworks/AppKit.framework/AppKit")]
    private static extern void NSBeep();
    private void OpenWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void Quit() { quitting = true; Close(); exit(); }

    private static StackPanel Header(string title, string description) => Group(Label(title, 28, Ink, true), Label(description, 14, Muted));
    private static TextBlock Label(string text, double size, IBrush color, bool bold = false) => new()
    { Text = text, FontSize = size, Foreground = color, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
    private static Border Card(Control content, IBrush? background = null) => new()
    { Child = content, Padding = new Thickness(18), CornerRadius = new CornerRadius(16), Background = background ?? Sidebar,
        BorderBrush = BorderTone, BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 6) };
    private static Border Bubble(string text) => new()
    {
        Background = Field, CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 10),
        HorizontalAlignment = HorizontalAlignment.Left, Child = Label(text, 14, Ink)
    };
    private static StackPanel Group(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 9 };
        foreach (Control control in controls) panel.Children.Add(control);
        return panel;
    }
    private static StackPanel Row(params Control[] controls)
    { var panel = Group(controls); panel.Orientation = Orientation.Horizontal; return panel; }
    private static TextBox EditBox(double height, string text) => new()
    {
        Height = height, Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        Background = Field, Foreground = Ink, CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 8),
        BorderBrush = BorderTone, BorderThickness = new Thickness(1)
    };
    private static Button ActionButton(string title, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = title, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 8), MinHeight = 36, FontWeight = FontWeight.SemiBold,
            Background = primary ? Accent : Field, Foreground = primary ? Canvas : Ink,
            BorderBrush = primary ? Accent : BorderTone, BorderThickness = new Thickness(1)
        };
        button.Click += (_, _) => action();
        return button;
    }
}
