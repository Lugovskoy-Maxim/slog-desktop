using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using KeyFlow;

namespace Slog.Mac;

internal sealed class SettingsWindow : Window
{
    private static readonly IBrush Canvas = Brush.Parse("#F4F6F0"), Sidebar = Brush.Parse("#172F25"),
        Ink = Brush.Parse("#172C22"), Muted = Brush.Parse("#4C6256"), BorderTone = Brush.Parse("#D8E1D7"),
        Light = Brush.Parse("#E3F1E4"), Accent = Brush.Parse("#245B42");
    private static readonly (ActionId Id, string Title)[] Actions =
    [
        (ActionId.Convert, "Исправить раскладку"), (ActionId.ChangeCase, "Изменить регистр"),
        (ActionId.Undo, "Отменить исправление"), (ActionId.Pause, "Приостановить или возобновить")
    ];

    private readonly TextRules rules;
    private readonly SettingsStore store;
    private readonly Action exit;
    private readonly MacInput? input;
    private readonly TrayIcon tray;
    private readonly NativeMenuItem trayToggle;
    private readonly ContentControl page = new();
    private readonly StackPanel nav = new() { Spacing = 5 };
    private readonly TextBlock status = Label("", 13, Muted);
    private readonly TextBox demo = EditBox(76, ""), words = EditBox(200, ""), replacements = EditBox(220, ""), exclusions = EditBox(180, "");
    private Preferences settings;
    private (int Start, string Before, string After)? lastDemoEdit;
    private string connected = "Проверяется доступ к вводу macOS.";
    private int section;
    private bool quitting;

    public SettingsWindow(TextRules rules, SettingsStore store, Action exit)
    {
        this.rules = rules;
        this.store = store;
        this.exit = exit;
        settings = store.Load();
        rules.Configure(settings);
        words.Text = settings.Words;
        replacements.Text = settings.Replacements;
        exclusions.Text = settings.Exclusions;
        Title = "Слог";
        Width = 990;
        Height = 755;
        MinWidth = 750;
        MinHeight = 570;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Canvas;
        Foreground = Ink;

        using var image = AssetLoader.Open(new Uri("avares://Slog/Assets/Slog.png"));
        Icon = new WindowIcon(image);
        var show = new NativeMenuItem("Открыть Слог");
        show.Click += (_, _) => OpenWindow();
        trayToggle = new NativeMenuItem();
        trayToggle.Click += (_, _) => Toggle();
        var quit = new NativeMenuItem("Выйти из Слога");
        quit.Click += (_, _) => Quit();
        tray = new TrayIcon { Icon = Icon, IsVisible = true, ToolTipText = "Слог", Menu = new NativeMenu() };
        tray.Menu.Items.Add(show);
        tray.Menu.Items.Add(trayToggle);
        tray.Menu.Items.Add(new NativeMenuItemSeparator());
        tray.Menu.Items.Add(quit);
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });
        tray.Clicked += (_, _) => OpenWindow();

        if (OperatingSystem.IsMacOS())
        {
            input = new MacInput(rules, settings);
            input.Pause += Toggle;
            input.LocalShortcut += DemoShortcut;
            input.Connection += message => { connected = message; status.Text = message; if (section == 0) ShowSection(0); };
            Opened += (_, _) => input.Start();
        }

        ConfigureLayout();
        demo.TextChanged += (_, _) => lastDemoEdit = null;
        demo.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key == Key.Space && key.KeyModifiers == KeyModifiers.None && CorrectDemo()) key.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        status.Text = store.Warning ?? "Настройки сохраняются на этом Mac.";
        UpdateTray();
        ShowSection(0);
        Closing += (_, args) => { if (!quitting) { args.Cancel = true; Hide(); } };
        Closed += (_, _) => { input?.Dispose(); tray.Dispose(); };
    }

    private void ConfigureLayout()
    {
        var logo = new Image { Width = 36, Height = 36, Source = new Avalonia.Media.Imaging.Bitmap(
            AssetLoader.Open(new Uri("avares://Slog/Assets/Slog.png"))) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 29) };
        brand.Children.Add(logo);
        var brandTitle = Label("Слог", 26, Brushes.White, bold: true);
        brandTitle.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(brandTitle);
        var rail = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(brand, Dock.Top);
        rail.Children.Add(brand);
        DockPanel.SetDock(nav, Dock.Top);
        rail.Children.Add(nav);
        var languages = Label("Русский / English", 13, Brush.Parse("#C3D9CA"));
        languages.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(languages, Dock.Bottom);
        rail.Children.Add(languages);

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*"), RowDefinitions = new RowDefinitions("*,Auto") };
        var menu = new Border { Background = Sidebar, Padding = new Thickness(18, 25, 18, 18), Child = rail };
        Grid.SetRowSpan(menu, 2);
        layout.Children.Add(menu);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(30, 25, 32, 12), Child = page }
        };
        Grid.SetColumn(scroll, 1);
        layout.Children.Add(scroll);
        var footer = new Border { Padding = new Thickness(30, 10), Background = Brush.Parse("#F9FBF7"), Child = status };
        Grid.SetColumn(footer, 1);
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);
        Content = layout;
    }

    private void ShowSection(int index)
    {
        section = index;
        nav.Children.Clear();
        string[] labels = ["Обзор", "Словари", "Автозамены", "Горячие клавиши", "Исключения"];
        for (int i = 0; i < labels.Length; i++)
        {
            int target = i;
            Button tab = ActionButton(labels[i], () => ShowSection(target));
            tab.HorizontalAlignment = HorizontalAlignment.Stretch;
            tab.HorizontalContentAlignment = HorizontalAlignment.Left;
            tab.Background = i == section ? Brush.Parse("#D9F0DC") : Brushes.Transparent;
            tab.Foreground = i == section ? Ink : Brush.Parse("#DDE8DF");
            nav.Children.Add(tab);
        }
        // Detach the previous page before reusing a user's draft editor.
        if (page.Content is Panel old) DetachEditors(old);
        page.Content = null;
        page.Content = index switch
        {
            0 => Overview(), 1 => Dictionaries(), 2 => Replacements(), 3 => Shortcuts(), _ => Exclusions()
        };
    }

    private void DetachEditors(Control root)
    {
        if (root is Panel panel)
            foreach (Control child in panel.Children.ToArray())
            {
                if (child == demo || child == words || child == replacements || child == exclusions) panel.Children.Remove(child);
                else DetachEditors(child);
            }
        else if (root is Border { Child: { } child }) DetachEditors(child);
    }

    private StackPanel Overview()
    {
        var view = Header("Исправление ввода", "Смена раскладки и исправление опечаток в текстовых полях macOS.");
        view.Children.Add(Card(Group(Label(settings.Enabled ? "Слог активен" : "Слог на паузе", 20, Ink, true),
            Label(connected, 14, Muted), Row(ActionButton(settings.Enabled ? "Приостановить" : "Возобновить", Toggle, true),
                ActionButton("Разрешения macOS", () => input?.RequestPermissions()))), Light));
        var contextual = ToggleBox("Учитывать предыдущее слово", settings.ContextualTypos,
            enabled => settings with { ContextualTypos = enabled });
        contextual.IsEnabled = settings.AutoTypos;
        view.Children.Add(Card(Group(Label("Автоматические действия", 18, Ink, true),
            ToggleBox("Менять раскладку после пробела", settings.AutoLayout, enabled => settings with { AutoLayout = enabled }),
            ToggleBox("Исправлять опечатки", settings.AutoTypos, enabled => settings with { AutoTypos = enabled }),
            contextual, ToggleBox("Исправлять две заглавные буквы", settings.FixShift, enabled => settings with { FixShift = enabled }),
            ToggleBox("Подставлять символы и фразы", settings.Expand, enabled => settings with { Expand = enabled }))));
        view.Children.Add(Card(Group(Label("Попробуйте здесь", 18, Ink, true), Label("Введите ghbdtn или black teaa и нажмите пробел.", 14, Muted),
            demo, ActionButton("Проверить на примере", () => { demo.Text = "ghbdtn"; demo.CaretIndex = 6; demo.Focus(); CorrectDemo(); }))));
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
            words, Row(import, ActionButton("Сохранить", SaveWords, true)))));
        return view;
    }

    private StackPanel Replacements()
    {
        var view = Header("Автозамены", "Слог подставляет знак или фразу после пробела.");
        view.Children.Add(Card(Group(Label("Правила замены", 18, Ink, true), Label("Одно правило на строку, например (c) = ©.", 14, Muted),
            replacements, ActionButton("Сохранить", () =>
            {
                string text = replacements.Text ?? "";
                if (TextRules.Lines(text).Any(line => !TextRules.TryReadRule(line, out _, out _)))
                    status.Text = "Проверьте формат правил. Используйте ключ, знак = и текст замены.";
                else Save(settings with { Replacements = text }, "Правила сохранены.");
            }, true))));
        return view;
    }

    private StackPanel Exclusions()
    {
        var view = Header("Исключения", "Слог пропускает ввод в перечисленных приложениях.");
        view.Children.Add(Card(Group(Label("Приложения", 18, Ink, true), Label("Одно имя приложения на строку, например Terminal или Safari.", 14, Muted), exclusions,
            ActionButton("Сохранить", () => Save(settings with { Exclusions = exclusions.Text ?? "" }, "Исключения сохранены."), true))));
        return view;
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
        string[] values = (words.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (values.Any(word => TextRules.GetAlphabet(word) == Alphabet.Other || word.Length > 60))
        { status.Text = "Введите русские или английские слова длиной до 60 символов."; return; }
        Save(settings with { Words = string.Join('\n', values.Distinct(StringComparer.OrdinalIgnoreCase)) }, "Словарь сохранён.");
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
            var added = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Where(word => word.Length <= 60 && TextRules.GetAlphabet(word) != Alphabet.Other);
            words.Text = string.Join('\n', TextRules.Lines(words.Text ?? "").Concat(added).Distinct(StringComparer.OrdinalIgnoreCase));
            status.Text = "Слова добавлены. Нажмите «Сохранить».";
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
        var result = rules.Correct(token, TextRules.DominantAlphabet(token), settings, text[WordStart(text, previousEnd)..previousEnd]);
        if (result is not { } correction || correction.Text == token) return false;
        ReplaceDemo(start, end - start, correction.Text + " ");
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
        if (action == ActionId.Undo)
        {
            if (start == end && lastDemoEdit is { } edit && end == edit.Start + edit.After.Length)
                ReplaceDemo(edit.Start, edit.After.Length, edit.Before);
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

    private CheckBox ToggleBox(string label, bool isChecked, Func<bool, Preferences> apply)
    {
        var box = new CheckBox { Content = label, IsChecked = isChecked };
        box.IsCheckedChanged += (_, _) =>
        {
            Save(apply(box.IsChecked == true), "Настройки сохранены.");
            if (label == "Исправлять опечатки") ShowSection(0);
        };
        return box;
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
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { status.Text = "Настройки не удалось сохранить."; return false; }
    }

    private void Toggle() { Save(settings with { Enabled = !settings.Enabled }, "Режим работы обновлён."); if (section == 0) ShowSection(0); }
    private void UpdateTray() => trayToggle.Header = settings.Enabled ? "Приостановить" : "Возобновить";
    private void OpenWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void Quit() { quitting = true; Close(); exit(); }

    private static StackPanel Header(string title, string description) => Group(Label(title, 31, Ink, true), Label(description, 14, Muted));
    private static TextBlock Label(string text, double size, IBrush color, bool bold = false) => new()
    { Text = text, FontSize = size, Foreground = color, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
    private static Border Card(Control content, IBrush? background = null) => new()
    { Child = content, Padding = new Thickness(18), CornerRadius = new CornerRadius(15), Background = background ?? Brushes.White,
        BorderBrush = BorderTone, BorderThickness = new Thickness(1), Margin = new Thickness(0, 5, 0, 0) };
    private static StackPanel Group(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 9 };
        foreach (Control control in controls) panel.Children.Add(control);
        return panel;
    }
    private static StackPanel Row(params Control[] controls)
    { var panel = Group(controls); panel.Orientation = Orientation.Horizontal; return panel; }
    private static TextBox EditBox(double height, string text) => new()
    { Height = height, Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Background = Brush.Parse("#F9FBF7") };
    private static Button ActionButton(string title, Action action, bool primary = false)
    {
        var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8), Background = primary ? Accent : Brush.Parse("#ECF2E9"), Foreground = primary ? Brushes.White : Ink };
        button.Click += (_, _) => action();
        return button;
    }
}
