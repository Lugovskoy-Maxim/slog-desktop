using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace KeyFlow;

internal sealed class InputService : IDisposable
{
    private sealed record TypedWord(string Text, string Tail, Alphabet Layout);
    private sealed record Edit(string Before, string After, string Tail, Alphabet RestoreLayout, Alphabet AppliedLayout);
    private const int UndoTailLimit = 128;

    private readonly Win32.HookProc keyboardHandler;
    private readonly Win32.HookProc mouseHandler;
    private readonly HwndSource window;
    private readonly FocusMonitor monitor = new();
    private readonly DispatcherTimer timer;
    private readonly TextRules rules;
    private readonly bool testInput;
    private readonly StringBuilder token = new(64);
    private readonly HashSet<string> exclusions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ActionId, Shortcut> registered = [];
    private Preferences preferences;
    private nint keyboard, mouse;
    private WindowFocus lastFocus;
    private TypedWord? lastWord;
    private TypedWord? precedingLetter;
    private Edit? lastEdit;
    private readonly LayoutRun phrase = new();
    private TypedWord? committed;
    private string contextWord = "";
    private string olderContext = "";
    private bool endedWithSpace;
    private string? offeredWord;
    private WindowFocus offeredFocus;
    private bool ignoreToken;
    private int generation;
    private int pauseShortcutCapture;
    private ActionId? pending;
    private long pendingUntil;
    private bool disposed;
    private bool licensed = true;
    private bool hookFaultReported;

    public event Action<string>? Status;
    public event Action? ToggleRequested;
    public event Action? Replaced;
    public event Action<string, string, string>? ChoiceRequested;
    public event Action<string>? KeepWord;
    public Action<ActionId>? LocalShortcut { get; set; }

    public InputService(TextRules rules, Preferences preferences, bool testInput)
    {
        this.rules = rules;
        this.preferences = preferences;
        this.testInput = testInput;
        window = new HwndSource(new HwndSourceParameters("KeyFlow.Hotkeys") { ParentWindow = new nint(-3) });
        window.AddHook(Message);
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input, ProcessHotkey, window.Dispatcher);
        timer.Stop();
        keyboardHandler = Keyboard;
        mouseHandler = Mouse;
    }

    public string? HookWarning => !licensed || keyboard != 0 && mouse != 0 ? null :
        "Windows не разрешила отслеживание ввода. Автоисправление недоступно.";

    public bool IsExcluded(string process) => exclusions.Contains(process);

    public string? Configure(Preferences settings)
    {
        Reset();
        pending = null;
        timer.Stop();
        preferences = settings;
        rules.Configure(settings);
        exclusions.Clear();
        foreach (var value in TextRules.Lines(settings.Exclusions))
            exclusions.Add(value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value);
        licensed = LicenseGate.Evaluate(settings, DateTime.UtcNow).AllowsInput;
        if (licensed) EnsureHooks();
        else ReleaseHooks();
        return RegisterShortcuts();
    }

    private void EnsureHooks()
    {
        if (keyboard != 0 && mouse != 0) return;
        ReleaseHooks();
        try
        {
            var module = Win32.GetModuleHandle(null);
            keyboard = Win32.SetWindowsHookExW(Win32.KeyboardHook, keyboardHandler, module, 0);
            mouse = Win32.SetWindowsHookExW(Win32.MouseHook, mouseHandler, module, 0);
            if (keyboard == 0 || mouse == 0) ReleaseHooks();
        }
        catch (Exception)
        {
            ReleaseHooks();
        }
    }

    private void ReleaseHooks()
    {
        if (keyboard != 0) Win32.UnhookWindowsHookEx(keyboard);
        if (mouse != 0) Win32.UnhookWindowsHookEx(mouse);
        keyboard = 0;
        mouse = 0;
    }

    public void BeginShortcutCapture()
    {
        pauseShortcutCapture++;
        UnregisterShortcuts();
        Reset();
    }

    public void EndShortcutCapture()
    {
        pauseShortcutCapture--;
        RegisterShortcuts();
        Reset();
    }

    private void UnregisterShortcuts()
    {
        foreach (var id in registered.Keys) Win32.UnregisterHotKey(window.Handle, (int)id + 1);
        registered.Clear();
    }

    private string? RegisterShortcuts()
    {
        UnregisterShortcuts();
        var unavailable = new List<string>();
        foreach (var (id, key) in preferences.Shortcuts.OrderBy(item => item.Key))
        {
            if (Win32.RegisterHotKey(window.Handle, (int)id + 1, key.Modifiers | 0x4000, key.Key))
                registered[id] = key;
            else unavailable.Add(key.ToString());
        }
        return unavailable.Count == 0 ? null : "Сочетания заняты в Windows: " + string.Join(", ", unavailable);
    }

    private nint Message(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != Win32.HotkeyMessage || pauseShortcutCapture != 0) return 0;
        var action = (ActionId)(wParam.ToInt32() - 1);
        if (!registered.ContainsKey(action)) return 0;
        if (action == ActionId.Pause)
        {
            ToggleRequested?.Invoke();
            handled = true;
            return 0;
        }
        if (!preferences.Enabled || !licensed) return 0;
        pending = action;
        pendingUntil = Environment.TickCount64 + 1100;
        timer.Start();
        handled = true;
        return 0;
    }

    private nint Keyboard(int code, nint message, nint data)
    {
        if (code >= 0 && preferences.Enabled && licensed && pauseShortcutCapture == 0)
        {
            try
            {
                var key = Marshal.PtrToStructure<Win32.KeyboardEvent>(data);
                if ((key.Flags & Win32.KeyUpFlag) == 0 && key.Extra != Win32.Marker)
                {
                    if ((key.Flags & Win32.Injected) != 0 && (!testInput || key.Extra != Win32.TestMarker)) Reset();
                    else if (KeyDown(key)) return 1;
                }
            }
            catch (Exception)
            {
                try { Reset(); } catch (Exception) { }
                ReportHookFault();
            }
        }
        return Win32.CallNextHookEx(keyboard, code, message, data);
    }

    private nint Mouse(int code, nint message, nint data)
    {
        try
        {
            if (code >= 0 && message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B)
            {
                monitor.Invalidate();
                generation++;
                pending = null;
                lastFocus = default;
                ClearText();
            }
        }
        catch (Exception)
        {
            ReportHookFault();
        }
        return Win32.CallNextHookEx(mouse, code, message, data);
    }

    private bool KeyDown(Win32.KeyboardEvent key)
    {
        if (key.Key is 0x10 or 0x11 or 0x12 or >= 0xA0 and <= 0xA5) return false;
        uint modifiers = Win32.Modifiers();
        if (registered.Values.Any(shortcut => shortcut.Key == key.Key && shortcut.Modifiers == modifiers) &&
            !Win32.WindowsHeld())
            return false;

        // A system layout shortcut does not insert a space into the focused editor.
        if (key.Key is 0x5B or 0x5C || (key.Key == 0x20 && Win32.WindowsHeld())) return false;

        CancelChoice();
        generation++;
        pending = null;
        var focus = Win32.Focus();
        if (!focus.SameControl(lastFocus))
        {
            ClearText();
            rules.ResetQuotes();
            lastFocus = focus;
        }
        else if (focus.Layout != lastFocus.Layout)
        {
            if (token.Length != 0) { ClearText(); ignoreToken = true; }
            lastFocus = focus;
        }

        if (key.Key is 0x09 or 0x0D or 0x1B or 0x2D or 0x2E ||
            (key.Key is >= 0x21 and <= 0x28) || (modifiers & 3) != 0 || Win32.WindowsHeld())
        {
            monitor.Invalidate();
            ClearText();
            return false;
        }

        if (!monitor.Allows(focus, exclusions.Contains))
        {
            ClearText();
            ignoreToken = key.Key != 0x20;
            return false;
        }

        if (key.Key == 0x08)
        {
            lastWord = null;
            if (token.Length == 0) committed = null;
            lastEdit = lastEdit is { Tail.Length: > 0 } edit ? edit with { Tail = edit.Tail[..^1] } : null;
            if (token.Length > 0) token.Length--;
            else
            {
                ignoreToken = true;
                contextWord = "";
                precedingLetter = null;
            }
            return false;
        }

        if (key.Key == 0x20 && modifiers == 0)
            return FinishWord(focus);

        char character = Win32.Character(key, focus.Layout);
        if (character == '\0')
        {
            if (key.Key is 0x14 or 0x90 or 0x91) return false;
            ClearText();
            ignoreToken = true;
            return false;
        }
        lastWord = null;
        endedWithSpace = false;
        if (token.Length >= 64 || char.IsWhiteSpace(character) || char.IsControl(character))
        {
            ClearText();
            ignoreToken = true;
        }
        if (!ignoreToken)
        {
            token.Append(character);
            AppendUndo(character);
        }
        return false;
    }

    private bool FinishWord(WindowFocus focus)
    {
        if (ignoreToken)
        {
            ClearText();
            return false;
        }

        if (token.Length == 0)
        {
            if (TextRules.SwallowExtraSpace(preferences.FixDoubleSpace, endedWithSpace)) return true;
            endedWithSpace = true;
            phrase.AddSpace();
            lastWord = lastWord is { Tail.Length: < 16 } word ? word with { Tail = word.Tail + " " } : null;
            committed = lastWord;
            precedingLetter = precedingLetter is { Tail.Length: < 16 } letter ? letter with { Tail = letter.Tail + " " } : null;
            AppendUndo(' ');
            return false;
        }

        string previous = token.ToString();
        token.Clear();
        string savedContext = contextWord;
        var deferred = precedingLetter;
        var prior = committed;
        lastWord = new(previous, " ", focus.Alphabet);
        precedingLetter = previous.Length == 1 && preferences.AutoLayout ? lastWord : null;
        if (phrase.Count > 0 && rules.ConvertPhrase(phrase.With(previous), focus.Alphabet, preferences) is { } phraseText &&
            phraseText != phrase.With(previous))
        {
            string joined = phrase.With(previous);
            if (!Win32.Replace(joined.Length, phraseText, space: true)) { ClearText(); return false; }
            Alphabet layout = TextRules.DominantAlphabet(phraseText);
            lastEdit = new(joined, phraseText, " ", focus.Alphabet, layout);
            precedingLetter = null;
            phrase.Clear();
            lastWord = new(phraseText, " ", layout == Alphabet.Other ? focus.Alphabet : layout);
            committed = lastWord;
            olderContext = savedContext;
            contextWord = TextRules.ContextWord(phraseText);
            endedWithSpace = true;
            if (!ChangeLayout(focus, layout)) ReportLayoutFailure();
            NotifyReplaced();
            return true;
        }

        var correction = rules.Correct(previous, focus.Alphabet, preferences, contextWord);
        string original = previous;
        bool pair = false;
        if (correction is null && deferred is not null && rules.CorrectPrecedingLetter(deferred.Text, previous, preferences) is { } first)
        {
            pair = true;
            original = deferred.Text + deferred.Tail + previous;
            correction = (first + deferred.Tail + previous, Alphabet.Other);
        }
        if (correction is null && prior is { Tail: " " } && olderContext.Length != 0 &&
            rules.CorrectInPhrase(olderContext, prior.Text, previous, focus.Alphabet, preferences) is { } fixedPrior)
        {
            pair = true;
            original = prior.Text + prior.Tail + previous;
            correction = (fixedPrior + prior.Tail + previous, Alphabet.Other);
            savedContext = TextRules.ContextWord(fixedPrior);
        }
        if (correction is null && rules.LowConfidenceChoice(previous, focus.Alphabet, preferences, contextWord) is { } choice)
        {
            offeredWord = previous;
            offeredFocus = focus;
            committed = lastWord;
            ChoiceRequested?.Invoke(previous, choice.First, choice.Second);
            olderContext = savedContext;
            contextWord = TextRules.ContextWord(previous);
            phrase.Clear();
            endedWithSpace = true;
            AppendUndo(' ');
            return false;
        }
        if (correction is not { } result || result.Text == previous)
        {
            if (correction is null && TextRules.GetAlphabet(previous) == focus.Alphabet) phrase.Add(previous);
            else phrase.Clear();
            olderContext = savedContext;
            contextWord = TextRules.ContextWord(previous);
            endedWithSpace = true;
            committed = lastWord;
            AppendUndo(' ');
            return false;
        }
        if (!Win32.Replace(original.Length, result.Text, space: true)) { ClearText(); return false; }
        lastEdit = new(original, result.Text, " ", result.Layout == Alphabet.Other ? Alphabet.Other : focus.Alphabet, result.Layout);
        precedingLetter = null;
        phrase.Clear();
        if (!pair) lastWord = new(result.Text, " ", result.Layout == Alphabet.Other ? focus.Alphabet : result.Layout);
        committed = lastWord;
        olderContext = savedContext;
        contextWord = TextRules.ContextWord(result.Text);
        endedWithSpace = true;
        if (!ChangeLayout(focus, result.Layout)) ReportLayoutFailure();
        NotifyReplaced();
        return true;
    }

    public bool HasChoice(string original) => ReferenceEquals(offeredWord, original);

    public void CancelChoice()
    {
        offeredWord = null;
        offeredFocus = default;
    }

    public async Task<bool> ApplyChoiceAsync(string expected, string chosen)
    {
        if (disposed || !licensed || !preferences.Enabled || !HasChoice(expected) || chosen.Length is 0 or > 64)
            return false;
        string word = expected;
        var target = offeredFocus;
        CancelChoice();
        int before = generation;
        if (!target.SameControl(Win32.Focus())) return false;
        var check = await Task.Run(() => FocusMonitor.Selection(target, word + " "));
        if (!check.Safe || disposed || before != generation || !preferences.Enabled || !licensed ||
            !target.SameControl(Win32.Focus()) || Win32.Modifiers() != 0 || Win32.WindowsHeld()) return false;
        if (!Win32.Replace(word.Length + 1, chosen + " ", false)) return false;
        lastFocus = target;
        lastEdit = new(word, chosen, " ", Alphabet.Other, Alphabet.Other);
        lastWord = new(chosen, " ", target.Alphabet);
        committed = lastWord;
        contextWord = TextRules.ContextWord(chosen);
        NotifyReplaced();
        return true;
    }

    private async void ProcessHotkey(object? sender, EventArgs e)
    {
        if (pending is null || Environment.TickCount64 > pendingUntil)
        {
            pending = null;
            timer.Stop();
            return;
        }
        if (Win32.Modifiers() != 0 || Win32.WindowsHeld()) return;
        ActionId action = pending.Value;
        pending = null;
        timer.Stop();
        var focus = Win32.Focus();
        if (focus.Process == Environment.ProcessId)
        {
            LocalShortcut?.Invoke(action);
            return;
        }
        if (!monitor.Allows(focus, exclusions.Contains)) return;
        if (!focus.SameControl(lastFocus)) ClearText();
        var editToUndo = action == ActionId.Undo ? lastEdit : null;
        if (action == ActionId.Undo && editToUndo is null) return;
        string? suffix = editToUndo is null ? null : editToUndo.After + editToUndo.Tail;
        int before = generation;
        var selection = await Task.Run(() => FocusMonitor.Selection(focus, suffix));
        if (disposed || before != generation || !preferences.Enabled || Win32.Modifiers() != 0 ||
            !focus.SameControl(Win32.Focus()) || !monitor.Allows(focus, exclusions.Contains))
            return;
        if (!selection.Safe)
        {
            Status?.Invoke(action == ActionId.Undo ? "Текст у курсора изменился. Отмена пропущена." :
                "Это поле не предоставляет безопасный доступ к выделению.");
            return;
        }

        if (action == ActionId.Keep)
        {
            string? keptWord = null;
            if (lastEdit is { } edit && selection.Text.Length == 0)
            {
                string undoSuffix = edit.After + edit.Tail;
                if (Win32.Replace(StringInfo.ParseCombiningCharacters(undoSuffix).Length, edit.Before + edit.Tail, false))
                {
                    keptWord = edit.Before.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    ClearText();
                }
            }
            else if (selection.Text.Length > 0) keptWord = selection.Text.Trim();
            else if (token.Length > 0) keptWord = token.ToString();
            else if (lastWord is { } typed) keptWord = typed.Text;
            if (!string.IsNullOrWhiteSpace(keptWord))
            {
                string kept = keptWord;
                Post(() => KeepWord?.Invoke(kept));
                Status?.Invoke($"«{keptWord}» больше не считается ошибкой.");
            }
            return;
        }

        if (action == ActionId.Convert && selection.Text.Length == 0 &&
            LayoutRun.TryPlanHotkey(phrase.Text, token.ToString(), out string removing, out string insertion))
        {
            var confirm = await Task.Run(() => FocusMonitor.Selection(focus, removing));
            if (!confirm.Safe)
            {
                Status?.Invoke("Текст у курсора изменился. Фраза не заменена.");
                return;
            }
            int phraseRemove = StringInfo.ParseCombiningCharacters(removing).Length;
            if (Win32.Replace(phraseRemove, insertion, false))
            {
                phrase.Clear();
                token.Clear();
                Alphabet target = TextRules.DominantAlphabet(insertion.TrimEnd(' '));
                lastEdit = new(removing, insertion, "", focus.Alphabet, target);
                lastWord = new(insertion.TrimEnd(' '), "", target == Alphabet.Other ? focus.Alphabet : target);
                committed = lastWord;
                if (ChangeLayout(focus, target)) Status?.Invoke("Раскладка фразы исправлена.");
                else ReportLayoutFailure();
                NotifyReplaced();
            }
            return;
        }

        if (action == ActionId.Undo)
        {
            if (editToUndo is { } edit && suffix is not null && ReferenceEquals(lastEdit, editToUndo) &&
                Win32.Replace(StringInfo.ParseCombiningCharacters(suffix).Length, edit.Before + edit.Tail, false))
            {
                ClearText();
                bool restored = focus.Alphabet != edit.AppliedLayout || ChangeLayout(focus, edit.RestoreLayout);
                Status?.Invoke(restored
                    ? "Последнее исправление отменено."
                    : "Замена отменена, но раскладка не переключилась. Добавьте русскую и английскую раскладки в параметрах Windows.");
            }
            return;
        }

        var word = selection.Text.Length > 0
            ? new TypedWord(selection.Text, "", TextRules.DominantAlphabet(selection.Text))
            : token.Length > 0 ? new TypedWord(token.ToString(), "", focus.Alphabet) : lastWord;
        if (word is null)
        {
            if (action == ActionId.Convert && focus.Alphabet != Alphabet.Other &&
                !ChangeLayout(focus, focus.Alphabet == Alphabet.English ? Alphabet.Russian : Alphabet.English))
                ReportLayoutFailure();
            return;
        }

        string replacement = action == ActionId.ChangeCase ? TextRules.ToggleCase(word.Text) : TextRules.Convert(word.Text, word.Layout);
        if (replacement == word.Text) return;
        int remove = selection.Text.Length > 0 ? 0 : word.Text.Length + word.Tail.Length;
        if (!Win32.Replace(remove, replacement + word.Tail, false)) return;
        token.Clear();
        ignoreToken = false;
        if (word.Tail.Length == 0 && replacement.Length <= 64 && !replacement.Any(char.IsWhiteSpace))
            token.Append(replacement);
        if (replacement.Any(char.IsWhiteSpace)) ignoreToken = true;
        Alphabet targetLayout = action == ActionId.Convert ? TextRules.DominantAlphabet(replacement) : Alphabet.Other;
        lastEdit = new(word.Text, replacement, word.Tail, targetLayout == Alphabet.Other ? Alphabet.Other : focus.Alphabet, targetLayout);
        precedingLetter = null;
        lastWord = new(replacement, word.Tail, targetLayout == Alphabet.Other ? focus.Alphabet : targetLayout);
        contextWord = word.Tail.Length > 0 ? TextRules.ContextWord(replacement) : "";
        lastFocus = focus;
        if (ChangeLayout(focus, targetLayout))
            Status?.Invoke(action == ActionId.Convert ? "Раскладка текста исправлена." : "Регистр текста изменён.");
        else ReportLayoutFailure();
        NotifyReplaced();
    }

    private void Post(Action action) => window.Dispatcher.BeginInvoke(action);

    private void NotifyReplaced()
    {
        if (!preferences.SignalReplacements) return;
        Post(() => Replaced?.Invoke());
    }

    private bool ChangeLayout(WindowFocus focus, Alphabet alphabet)
    {
        var previous = lastFocus;
        bool switched = Win32.SwitchLayout(focus, alphabet);
        window.Dispatcher.BeginInvoke(() =>
        {
            var now = Win32.Focus();
            if (now.SameControl(previous) && lastFocus == previous) lastFocus = now;
        }, DispatcherPriority.Background);
        return switched;
    }

    private void ReportLayoutFailure() =>
        Status?.Invoke("Раскладка не переключилась. Добавьте русскую и английскую раскладки в параметрах Windows.");

    private void ReportHookFault()
    {
        if (hookFaultReported) return;
        hookFaultReported = true;
        Status?.Invoke("Исправление пропущено из-за ошибки ввода. Слог продолжает работать.");
    }

    private void Reset()
    {
        CancelChoice();
        generation++;
        pending = null;
        lastFocus = default;
        ClearText();
    }

    private void ClearText()
    {
        token.Clear();
        lastWord = null;
        precedingLetter = null;
        lastEdit = null;
        contextWord = "";
        olderContext = "";
        phrase.Clear();
        committed = null;
        endedWithSpace = false;
        ignoreToken = false;
    }

    private void AppendUndo(char character)
    {
        lastEdit = lastEdit is { Tail.Length: < UndoTailLimit } edit ? edit with { Tail = edit.Tail + character } : null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        ReleaseHooks();
        foreach (var id in registered.Keys) Win32.UnregisterHotKey(window.Handle, (int)id + 1);
        window.Dispose();
        monitor.Dispose();
    }
}
