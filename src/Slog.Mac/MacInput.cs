using System.Text;
using Avalonia.Threading;
using KeyFlow;

namespace Slog.Mac;

internal sealed class MacInput : IDisposable
{
    private sealed record Edit(string Before, string After, string Tail, Alphabet RestoreLayout, Alphabet AppliedLayout);
    private sealed record CompletedWord(string Value, string Tail);
    private const int UndoTailLimit = 128;
    private readonly TextRules rules;
    private readonly MacNative.EventCallback callback;
    private readonly DispatcherTimer reconnect;
    private readonly StringBuilder word = new(64);
    private readonly HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ushort> intercepted = [];
    private readonly nint system, focusProperty, roleProperty, subroleProperty, valueProperty, selectionProperty, selectedRange, stringForRange,
        descriptionProperty, titleProperty, placeholderProperty, positionProperty;
    private readonly nint commonModes;
    private readonly MacNative.SourceQuery sources;
    private Preferences settings;
    private nint tap, source, focus, callbackProxy;
    private int focusProcess;
    private Alphabet alphabet;
    private readonly LayoutRun phrase = new();
    private CompletedWord? committed;
    private string previous = "";
    private string olderContext = "";
    private bool endedWithSpace;
    private string? offeredWord;
    private nint offeredElement;
    private bool ignoreWord;
    private Edit? lastEdit;
    private CompletedWord? completed;
    private CompletedWord? precedingLetter;
    private ActionId? pending;
    private string lastStatus = "";
    private bool inputAllowed = true;
    private bool started;
    private bool hookFaultReported;

    public event Action? Pause;
    public event Action<ActionId>? LocalShortcut;
    public event Action<string>? Connection;
    public event Action? Replaced;
    public event Action<string, string, string>? ChoiceRequested;
    public event Action<string>? KeepWord;
    public bool Capturing { get; set; }

    public bool TryCaret(out int x, out int y)
    {
        x = y = 0;
        return focus != 0 && MacNative.TryElementOrigin(focus, positionProperty, out x, out y);
    }

    public MacInput(TextRules rules, Preferences settings)
    {
        this.rules = rules;
        this.settings = settings;
        callback = Handle;
        system = MacNative.AXUIElementCreateSystemWide();
        MacNative.AXUIElementSetMessagingTimeout(system, 0.075f);
        focusProperty = MacNative.Constant("AXFocusedUIElement");
        roleProperty = MacNative.Constant("AXRole");
        subroleProperty = MacNative.Constant("AXSubrole");
        valueProperty = MacNative.Constant("AXValue");
        selectionProperty = MacNative.Constant("AXSelectedText");
        selectedRange = MacNative.Constant("AXSelectedTextRange");
        stringForRange = MacNative.Constant("AXStringForRange");
        descriptionProperty = MacNative.Constant("AXDescription");
        titleProperty = MacNative.Constant("AXTitle");
        placeholderProperty = MacNative.Constant("AXPlaceholderValue");
        positionProperty = MacNative.Constant("AXPosition");
        commonModes = MacNative.CommonModes();
        sources = new MacNative.SourceQuery(
            MacNative.InputSourceConstant("kTISPropertyInputSourceLanguages"),
            MacNative.InputSourceConstant("kTISPropertyInputSourceType"),
            MacNative.InputSourceConstant("kTISTypeKeyboardLayout"),
            MacNative.InputSourceConstant("kTISTypeKeyboardInputMode"),
            MacNative.InputSourceConstant("kTISPropertyInputSourceIsSelectCapable"),
            MacNative.InputSourceConstant("kTISPropertyInputSourceIsEnabled"));
        reconnect = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        reconnect.Tick += (_, _) => Connect();
        Configure(settings);
    }

    public void Start()
    {
        started = true;
        ApplyLicense();
    }

    public void RequestPermissions()
    {
        if (!MacNative.CGPreflightListenEventAccess()) MacNative.CGRequestListenEventAccess();
        if (!MacNative.AXIsProcessTrusted())
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") { UseShellExecute = true });
        if (inputAllowed) Connect();
    }

    public void Configure(Preferences updated)
    {
        settings = updated;
        rules.Configure(updated);
        ClearText();
        ReleaseFocus();
        ReleaseOffer();
        excluded.Clear();
        foreach (var name in TextRules.Lines(updated.Exclusions))
            excluded.Add(name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
        if (started) ApplyLicense();
        else inputAllowed = LicenseGate.Evaluate(settings, DateTime.UtcNow).AllowsInput;
    }

    private void ApplyLicense()
    {
        var access = LicenseGate.Evaluate(settings, DateTime.UtcNow);
        inputAllowed = access.AllowsInput;
        if (!inputAllowed)
        {
            Disconnect();
            reconnect.Stop();
            Status(access.BlockMessage ?? "Введите лицензионный ключ в разделе «Лицензия».");
            return;
        }
        Connect();
        if (!reconnect.IsEnabled) reconnect.Start();
    }

    public void SwitchLayout(Alphabet target) => SwitchAndRefresh(target);

    public bool Connected => inputAllowed && tap != 0 && source != 0;

    public Alphabet ActiveLayout() => MacNative.Layout(sources.Languages);

    private void Connect()
    {
        if (!MacNative.AXIsProcessTrusted() || !MacNative.CGPreflightPostEventAccess())
        {
            Disconnect();
            Status("Разрешите Слогу «Универсальный доступ» в настройках macOS.");
            return;
        }
        if (tap == 0)
        {
            ulong mask = 0;
            foreach (uint type in new[] { MacNative.KeyDown, MacNative.KeyUp, MacNative.ModifierChange,
                MacNative.LeftDown, MacNative.RightDown, MacNative.OtherDown }) mask |= 1UL << (int)type;
            tap = MacNative.CGEventTapCreate(1, 0, 0, mask, callback, 0);
            if (tap == 0)
            {
                Status("Разрешите «Мониторинг ввода» в настройках macOS и снова откройте Слог.");
                return;
            }
            source = MacNative.CFMachPortCreateRunLoopSource(0, tap, 0);
            if (source == 0) { Disconnect(); Status("Не удалось подключиться к вводу macOS."); return; }
            MacNative.CFRunLoopAddSource(MacNative.CFRunLoopGetMain(), source, commonModes);
            MacNative.CGEventTapEnable(tap, true);
        }
        Status("Слог подключён к вводу macOS.");
    }

    private void Status(string text)
    {
        if (lastStatus == text) return;
        lastStatus = text;
        Connection?.Invoke(text);
    }

    private nint Handle(nint proxy, uint type, nint input, nint data)
    {
        callbackProxy = proxy;
        try
        {
            if (type is uint.MaxValue or uint.MaxValue - 1)
            {
                ClearText();
                if (tap != 0) MacNative.CGEventTapEnable(tap, true);
                return input;
            }
            if (input == 0 || !inputAllowed || Capturing || MacNative.IsOwnEvent(input)) return input;
            if (type is MacNative.LeftDown or MacNative.RightDown or MacNative.OtherDown)
            {
                ClearText();
                return input;
            }
            ulong flags = MacNative.CGEventGetFlags(input) & MacNative.KeyboardModifiers;
            if (type == MacNative.ModifierChange)
            {
                if (flags == 0 && pending is { } action)
                {
                    pending = null;
                    if (action == ActionId.Pause) Dispatcher.UIThread.Post(() => Pause?.Invoke());
                    else if (settings.Enabled) ApplyShortcut(action);
                }
                return input;
            }
            ushort key = MacNative.Key(input);
            if (type == MacNative.KeyUp) return intercepted.Remove(key) ? 0 : input;
            if (type != MacNative.KeyDown) return input;
            foreach (var pair in settings.Shortcuts)
            {
                if (flags != MacModifiers(pair.Value) || VirtualKey(key) != pair.Value.Key) continue;
                if (!MacNative.IsRepeat(input)) pending = pair.Key;
                intercepted.Add(key);
                return 0;
            }
            pending = null;
            if (key == 49 && flags == MacNative.Control) return input;
            if (!settings.Enabled || (flags & (MacNative.Control | MacNative.Option | MacNative.Command)) != 0 ||
                key is 36 or 48 or 53 or >= 115 and <= 126 || !RefreshFocus(out int pid) || pid == Environment.ProcessId)
            {
                ClearText();
                return input;
            }

            if (key == 51)
            {
                lastEdit = lastEdit is { Tail.Length: > 0 } edit ? edit with { Tail = edit.Tail[..^1] } : null;
                completed = null;
                if (word.Length == 0) committed = null;
                if (word.Length > 0) word.Length--;
                else { previous = ""; precedingLetter = null; ignoreWord = true; }
                return input;
            }
            if (key == 49 && flags == 0) return FinishWord() ? 0 : input;

            char character = MacNative.ReadCharacter(input);
            completed = null;
            endedWithSpace = false;
            if (offeredWord is not null) ReleaseOffer();
            if (word.Length == 64 || character == '\0' || char.IsControl(character) || char.IsWhiteSpace(character))
            {
                ClearText();
                ignoreWord = true;
            }
            if (!ignoreWord)
            {
                word.Append(character);
                AppendUndo(character);
            }
        }
        catch (Exception)
        {
            try { ClearText(); } catch (Exception) { }
            if (!hookFaultReported)
            {
                hookFaultReported = true;
                Connection?.Invoke("Исправление пропущено из-за ошибки ввода. Слог продолжает работу.");
            }
        }
        finally { callbackProxy = 0; }
        return input;
    }

    private bool FinishWord()
    {
        if (ignoreWord) { ClearText(); return false; }
        if (word.Length == 0)
        {
            if (TextRules.SwallowExtraSpace(settings.FixDoubleSpace, endedWithSpace)) return true;
            endedWithSpace = true;
            phrase.AddSpace();
            completed = completed is { Tail.Length: < 16 } finished ? finished with { Tail = finished.Tail + " " } : null;
            committed = completed;
            precedingLetter = precedingLetter is { Tail.Length: < 16 } letter ? letter with { Tail = letter.Tail + " " } : null;
            AppendUndo(' ');
            return false;
        }
        string token = word.ToString();
        word.Clear();
        string savedContext = previous;
        var deferred = precedingLetter;
        var prior = committed;
        completed = new CompletedWord(token, " ");
        precedingLetter = token.Length == 1 && settings.AutoLayout ? completed : null;
        if (phrase.Count > 0 && rules.ConvertPhrase(phrase.With(token), alphabet, settings) is { } phraseText &&
            phraseText != phrase.With(token))
        {
            string joined = phrase.With(token);
            if (!SameFocus() || !ApplyText(joined, phraseText + " ")) { ClearText(); return false; }
            Alphabet layout = TextRules.DominantAlphabet(phraseText);
            lastEdit = new Edit(joined, phraseText, " ", alphabet, layout);
            precedingLetter = null;
            phrase.Clear();
            completed = new CompletedWord(phraseText, " ");
            committed = completed;
            olderContext = savedContext;
            previous = TextRules.ContextWord(phraseText);
            endedWithSpace = true;
            SwitchAndRefresh(layout);
            NotifyReplaced();
            return true;
        }

        var result = rules.Correct(token, alphabet, settings, previous);
        string original = token;
        bool pair = false;
        if (result is null && deferred is not null && rules.CorrectPrecedingLetter(deferred.Value, token, settings) is { } first)
        {
            pair = true;
            original = deferred.Value + deferred.Tail + token;
            result = (first + deferred.Tail + token, Alphabet.Other);
        }
        if (result is null && prior is { Tail: " " } && olderContext.Length != 0 &&
            rules.CorrectInPhrase(olderContext, prior.Value, token, alphabet, settings) is { } fixedPrior)
        {
            pair = true;
            original = prior.Value + prior.Tail + token;
            result = (fixedPrior + prior.Tail + token, Alphabet.Other);
            savedContext = TextRules.ContextWord(fixedPrior);
        }
        if (result is null && rules.LowConfidenceChoice(token, alphabet, settings, previous) is { } choice)
        {
            RememberOffer(token);
            committed = completed;
            ChoiceRequested?.Invoke(token, choice.First, choice.Second);
            olderContext = savedContext;
            previous = TextRules.ContextWord(token);
            phrase.Clear();
            endedWithSpace = true;
            AppendUndo(' ');
            return false;
        }
        if (result is not { } correction || correction.Text == original)
        {
            if (result is null && TextRules.GetAlphabet(token) == alphabet) phrase.Add(token);
            else phrase.Clear();
            olderContext = savedContext;
            previous = TextRules.ContextWord(token);
            endedWithSpace = true;
            committed = completed;
            AppendUndo(' ');
            return false;
        }
        if (!SameFocus() || !ApplyText(original, correction.Text + " ")) { ClearText(); return false; }
        lastEdit = new Edit(original, correction.Text, " ", alphabet, correction.Layout);
        precedingLetter = null;
        phrase.Clear();
        if (!pair) completed = new CompletedWord(correction.Text, " ");
        committed = completed;
        olderContext = savedContext;
        previous = TextRules.ContextWord(correction.Text);
        endedWithSpace = true;
        SwitchAndRefresh(correction.Layout);
        NotifyReplaced();
        return true;
    }

    public bool HasChoice(string original) => ReferenceEquals(offeredWord, original);

    public bool ApplyChoice(string word, string chosen)
    {
        if (!HasChoice(word) || offeredElement == 0 || chosen.Length is 0 or > 64) return false;
        bool valid = Connected && settings.Enabled && focus != 0 && MacNative.CFEqual(offeredElement, focus);
        ReleaseOffer();
        string suffix = word + " ";
        if (!valid || !SameFocus() || !MacNative.MatchesBeforeCaret(focus, selectedRange, stringForRange, suffix) ||
            !SameFocus() || !ApplyText(suffix, chosen + " ")) return false;
        lastEdit = new Edit(word, chosen, " ", alphabet, Alphabet.Other);
        completed = new CompletedWord(chosen, " ");
        committed = completed;
        previous = TextRules.ContextWord(chosen);
        NotifyReplaced();
        return true;
    }

    private void RememberOffer(string token)
    {
        ReleaseOffer();
        offeredWord = token;
        if (focus != 0) offeredElement = MacNative.CFRetain(focus);
    }

    public void ReleaseOffer()
    {
        offeredWord = null;
        if (offeredElement != 0) MacNative.CFRelease(offeredElement);
        offeredElement = 0;
    }

    private void ApplyShortcut(ActionId action)
    {
        if (!RefreshFocus(out int pid)) return;
        if (pid == Environment.ProcessId) { Dispatcher.UIThread.Post(() => LocalShortcut?.Invoke(action)); return; }
        if (action == ActionId.Keep)
        {
            string? kept = null;
            if (lastEdit is { } edit && SameFocus())
            {
                string suffix = edit.After + edit.Tail;
                if (MacNative.MatchesBeforeCaret(focus, selectedRange, stringForRange, suffix) &&
                    ApplyText(suffix, edit.Before + edit.Tail))
                {
                    kept = edit.Before.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    ClearText();
                }
            }
            else if (word.Length > 0) kept = word.ToString();
            else if (completed is { } typed) kept = typed.Value;
            if (!string.IsNullOrWhiteSpace(kept))
            {
                string value = kept;
                Dispatcher.UIThread.Post(() => KeepWord?.Invoke(value));
            }
            return;
        }
        if (action == ActionId.Undo)
        {
            if (lastEdit is not { } edit || !SameFocus()) return;
            string suffix = edit.After + edit.Tail;
            if (!MacNative.MatchesBeforeCaret(focus, selectedRange, stringForRange, suffix) || !SameFocus() ||
                !ApplyText(suffix, edit.Before + edit.Tail)) return;
            ClearText();
            if (alphabet == edit.AppliedLayout) SwitchAndRefresh(edit.RestoreLayout);
            return;
        }
        var selected = MacNative.ReadAttribute(focus, selectionProperty, 4_000);
        if (selected is null) return;
        if (action == ActionId.Convert && selected.Length == 0 &&
            LayoutRun.TryPlanHotkey(phrase.Text, word.ToString(), out string phraseRemoving, out string phraseInsertion))
        {
            if (MacNative.MatchesBeforeCaret(focus, selectedRange, stringForRange, phraseRemoving) &&
                SameFocus() && ApplyText(phraseRemoving, phraseInsertion))
            {
                phrase.Clear();
                word.Clear();
                Alphabet phraseTarget = TextRules.DominantAlphabet(phraseInsertion.TrimEnd(' '));
                lastEdit = new Edit(phraseRemoving, phraseInsertion, "", alphabet, phraseTarget);
                committed = null;
                if (phraseTarget != Alphabet.Other) SwitchAndRefresh(phraseTarget);
                NotifyReplaced();
            }
            return;
        }
        string original = selected.Length > 0 ? selected : word.ToString();
        string tail = "";
        if (selected.Length == 0 && original.Length == 0 && completed is { } finished)
        {
            original = finished.Value;
            tail = finished.Tail;
        }
        if (original.Length == 0) return;
        Alphabet originalLanguage = TextRules.DominantAlphabet(original);
        string replacement = action == ActionId.ChangeCase ? TextRules.ToggleCase(original) : TextRules.Convert(original, originalLanguage);
        string removing = selected.Length > 0 ? "" : original + tail;
        if (replacement == original || !SameFocus() || !ApplyText(removing, replacement + tail)) return;
        word.Clear();
        previous = tail.Length > 0 ? TextRules.ContextWord(replacement) : "";
        completed = tail.Length > 0 ? new CompletedWord(replacement, tail) : null;
        precedingLetter = null;
        Alphabet target = action == ActionId.Convert ? TextRules.DominantAlphabet(replacement) : Alphabet.Other;
        lastEdit = new Edit(original, replacement, tail, alphabet, target);
        if (target != Alphabet.Other) SwitchAndRefresh(target);
        NotifyReplaced();
    }

    private void NotifyReplaced()
    {
        if (!settings.SignalReplacements) return;
        Dispatcher.UIThread.Post(() => Replaced?.Invoke());
    }

    private bool Sensitive(nint element) => FieldSensitivity.IsSensitive(false,
        MacNative.ReadAttribute(element, subroleProperty),
        MacNative.ReadAttribute(element, descriptionProperty),
        MacNative.ReadAttribute(element, titleProperty),
        MacNative.ReadAttribute(element, placeholderProperty));

    private bool RefreshFocus(out int pid)
    {
        pid = 0;
        nint current = MacNative.Copy(system, focusProperty);
        if (current == 0) return false;
        try
        {
            if (MacNative.AXUIElementGetPid(current, out pid) != 0) return false;
            var layout = MacNative.Layout(sources.Languages);
            if (focus != 0 && focusProcess == pid && MacNative.CFEqual(current, focus))
            {
                // Check the subrole even if an application reuses its accessibility element.
                if (Sensitive(current)) return false;
                if (layout != alphabet)
                {
                    if (word.Length != 0) { ClearText(); ignoreWord = true; }
                    alphabet = layout;
                }
                return true;
            }

            ClearText();
            rules.ResetQuotes();
            ReleaseFocus();
            if (excluded.Contains(MacNative.ProcessName(pid))) return false;
            string? role = MacNative.ReadAttribute(current, roleProperty);
            if (role is not ("AXTextField" or "AXTextArea" or "AXComboBox") ||
                Sensitive(current) ||
                MacNative.AXUIElementIsAttributeSettable(current, valueProperty, out byte editable) != 0 || editable == 0)
                return false;
            focus = current;
            current = 0;
            focusProcess = pid;
            alphabet = layout;
            return true;
        }
        finally { if (current != 0) MacNative.CFRelease(current); }
    }

    private bool SameFocus()
    {
        nint current = MacNative.Copy(system, focusProperty);
        if (current == 0) return false;
        try { return MacNative.CFEqual(current, focus) && !Sensitive(current); }
        finally { MacNative.CFRelease(current); }
    }

    private bool ApplyText(string removing, string insertion)
    {
        var removal = MacTextInjection.Measure(removing);
        return MacNative.ReplaceText(focus, selectedRange, selectionProperty,
            removal.Utf16Units, removal.Keystrokes, insertion, callbackProxy);
    }

    private void SwitchAndRefresh(Alphabet target)
    {
        if (target == Alphabet.Other)
        {
            alphabet = MacNative.Layout(sources.Languages);
            return;
        }

        if (!MacNative.SwitchLayout(target, sources))
        {
            Dispatcher.UIThread.Post(RetrySwitch, DispatcherPriority.Send);
            return;
        }

        // TISSelectInputSource can succeed before the menu-bar source updates inside the event tap.
        alphabet = target;
        Dispatcher.UIThread.Post(() =>
        {
            var active = MacNative.Layout(sources.Languages);
            if (active != Alphabet.Other) alphabet = active;
        }, DispatcherPriority.Background);
        return;

        void RetrySwitch()
        {
            MacNative.SwitchLayout(target, sources);
            var active = MacNative.Layout(sources.Languages);
            alphabet = active == Alphabet.Other ? target : active;
        }
    }

    private void ClearText()
    {
        word.Clear();
        previous = "";
        olderContext = "";
        phrase.Clear();
        committed = null;
        endedWithSpace = false;
        ignoreWord = false;
        lastEdit = null;
        completed = null;
        precedingLetter = null;
        pending = null;
    }

    private void AppendUndo(char character) =>
        lastEdit = lastEdit is { Tail.Length: < UndoTailLimit } edit ? edit with { Tail = edit.Tail + character } : null;

    private void ReleaseFocus()
    {
        if (focus != 0) MacNative.CFRelease(focus);
        focus = 0;
        focusProcess = 0;
    }

    private void Disconnect()
    {
        ClearText();
        ReleaseOffer();
        ReleaseFocus();
        if (source != 0)
        {
            MacNative.CFRunLoopRemoveSource(MacNative.CFRunLoopGetMain(), source, commonModes);
            MacNative.CFRelease(source);
            source = 0;
        }
        if (tap != 0)
        {
            MacNative.CFMachPortInvalidate(tap);
            MacNative.CFRelease(tap);
            tap = 0;
        }
    }

    private static ulong MacModifiers(Shortcut shortcut) => ((shortcut.Modifiers & 1) != 0 ? MacNative.Option : 0) |
        ((shortcut.Modifiers & 2) != 0 ? MacNative.Control : 0) | ((shortcut.Modifiers & 4) != 0 ? MacNative.Shift : 0);

    private static uint VirtualKey(ushort macKey) => macKey switch
    {
        122 => 0x70, 120 => 0x71, 99 => 0x72, 118 => 0x73, 96 => 0x74, 97 => 0x75,
        98 => 0x76, 100 => 0x77, 101 => 0x78, 109 => 0x79, 103 => 0x7A,
        0 => 'A', 11 => 'B', 8 => 'C', 2 => 'D', 14 => 'E', 3 => 'F', 5 => 'G', 4 => 'H',
        34 => 'I', 38 => 'J', 40 => 'K', 37 => 'L', 46 => 'M', 45 => 'N', 31 => 'O', 35 => 'P',
        12 => 'Q', 15 => 'R', 1 => 'S', 17 => 'T', 32 => 'U', 9 => 'V', 13 => 'W', 7 => 'X', 16 => 'Y', 6 => 'Z',
        29 => '0', 18 => '1', 19 => '2', 20 => '3', 21 => '4', 23 => '5',
        22 => '6', 26 => '7', 28 => '8', 25 => '9', _ => 0
    };

    public void Dispose()
    {
        reconnect.Stop();
        ReleaseOffer();
        Disconnect();
        foreach (nint value in new[] { system, focusProperty, roleProperty, subroleProperty, valueProperty, selectionProperty, selectedRange, stringForRange, descriptionProperty, titleProperty, placeholderProperty, positionProperty })
            MacNative.CFRelease(value);
    }
}
