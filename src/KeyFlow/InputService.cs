using System;
using System.Collections.Generic;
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
    private sealed record Edit(string Before, string After, string Tail, Alphabet Layout);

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
    private Edit? lastEdit;
    private string contextWord = "";
    private bool ignoreToken;
    private int generation;
    private int pauseShortcutCapture;
    private ActionId? pending;
    private long pendingUntil;
    private bool disposed;

    public event Action<string>? Status;
    public event Action? ToggleRequested;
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
        var module = Win32.GetModuleHandle(null);
        keyboard = Win32.SetWindowsHookExW(Win32.KeyboardHook, keyboardHandler, module, 0);
        mouse = Win32.SetWindowsHookExW(Win32.MouseHook, mouseHandler, module, 0);
        if (keyboard != 0 && mouse == 0)
        {
            Win32.UnhookWindowsHookEx(keyboard);
            keyboard = 0;
        }
    }

    public string? HookWarning => keyboard == 0 || mouse == 0 ?
        "Windows не разрешила отслеживание ввода. Автоисправление недоступно." : null;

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
        return RegisterShortcuts();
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
        if (!preferences.Enabled) return 0;
        pending = action;
        pendingUntil = Environment.TickCount64 + 1100;
        timer.Start();
        handled = true;
        return 0;
    }

    private nint Keyboard(int code, nint message, nint data)
    {
        if (code >= 0 && preferences.Enabled && pauseShortcutCapture == 0)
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
            catch
            {
                Reset();
            }
        }
        return Win32.CallNextHookEx(keyboard, code, message, data);
    }

    private nint Mouse(int code, nint message, nint data)
    {
        if (code >= 0 && message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B)
        {
            monitor.Invalidate();
            Reset();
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

        generation++;
        pending = null;
        var focus = Win32.Focus();
        if (!focus.SameControl(lastFocus) || focus.Layout != lastFocus.Layout)
        {
            ClearText();
            lastFocus = focus;
        }

        if (key.Key is 0x09 or 0x0D or 0x1B or 0x5B or 0x5C ||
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
            lastEdit = null;
            if (token.Length > 0) token.Length--;
            else
            {
                ignoreToken = true;
                contextWord = "";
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
        lastEdit = null;
        if (token.Length >= 64 || char.IsWhiteSpace(character) || char.IsControl(character))
        {
            token.Clear();
            ignoreToken = true;
        }
        if (!ignoreToken) token.Append(character);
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
            lastWord = lastWord is { Tail.Length: < 16 } word ? word with { Tail = word.Tail + " " } : null;
            lastEdit = lastEdit is { Tail.Length: < 16 } edit ? edit with { Tail = edit.Tail + " " } : null;
            return false;
        }

        string previous = token.ToString();
        token.Clear();
        lastWord = new(previous, " ", focus.Alphabet);
        lastEdit = null;
        var correction = rules.Correct(previous, focus.Alphabet, preferences, contextWord);
        contextWord = TextRules.ContextWord(previous);
        if (correction is not { } result || result.Text == previous)
            return false;
        if (!Win32.Replace(previous.Length, result.Text, space: true)) return false;
        lastEdit = new(previous, result.Text, " ", focus.Alphabet);
        lastWord = new(result.Text, " ", result.Layout == Alphabet.Other ? focus.Alphabet : result.Layout);
        contextWord = TextRules.ContextWord(result.Text);
        ChangeLayout(focus, result.Layout);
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
        int before = generation;
        var selection = await Task.Run(() => FocusMonitor.Selection(focus));
        if (disposed || before != generation || !preferences.Enabled || Win32.Modifiers() != 0 ||
            !focus.SameControl(Win32.Focus()) || !monitor.Allows(focus, exclusions.Contains))
            return;
        if (!selection.Safe)
        {
            Status?.Invoke("Это поле не предоставляет безопасный доступ к выделению.");
            return;
        }

        if (action == ActionId.Undo)
        {
            if (selection.Text.Length == 0 && lastEdit is { } edit &&
                Win32.Replace(edit.After.Length + edit.Tail.Length, edit.Before + edit.Tail, false))
            {
                lastEdit = null;
                token.Clear();
                if (edit.Tail.Length == 0) token.Append(edit.Before);
                lastWord = new(edit.Before, edit.Tail, edit.Layout);
                contextWord = edit.Tail.Length > 0 ? TextRules.ContextWord(edit.Before) : "";
                ChangeLayout(focus, edit.Layout);
                Status?.Invoke("Последнее исправление отменено.");
            }
            return;
        }

        var word = selection.Text.Length > 0
            ? new TypedWord(selection.Text, "", TextRules.DominantAlphabet(selection.Text))
            : token.Length > 0 ? new TypedWord(token.ToString(), "", focus.Alphabet) : lastWord;
        if (word is null)
        {
            if (action == ActionId.Convert && focus.Alphabet != Alphabet.Other)
                ChangeLayout(focus, focus.Alphabet == Alphabet.English ? Alphabet.Russian : Alphabet.English);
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
        lastEdit = new(word.Text, replacement, word.Tail, focus.Alphabet);
        Alphabet targetLayout = action == ActionId.Convert ? TextRules.DominantAlphabet(replacement) : Alphabet.Other;
        lastWord = new(replacement, word.Tail, targetLayout == Alphabet.Other ? focus.Alphabet : targetLayout);
        contextWord = word.Tail.Length > 0 ? TextRules.ContextWord(replacement) : "";
        lastFocus = focus;
        ChangeLayout(focus, targetLayout);
        Status?.Invoke(action == ActionId.Convert ? "Раскладка текста исправлена." : "Регистр текста изменён.");
    }

    private void ChangeLayout(WindowFocus focus, Alphabet alphabet)
    {
        var previous = lastFocus;
        Win32.SwitchLayout(focus, alphabet);
        window.Dispatcher.BeginInvoke(() =>
        {
            var now = Win32.Focus();
            if (now.SameControl(previous) && lastFocus == previous) lastFocus = now;
        }, DispatcherPriority.Background);
    }

    private void Reset()
    {
        generation++;
        pending = null;
        lastFocus = default;
        ClearText();
    }

    private void ClearText()
    {
        token.Clear();
        lastWord = null;
        lastEdit = null;
        contextWord = "";
        ignoreToken = false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        if (keyboard != 0) Win32.UnhookWindowsHookEx(keyboard);
        if (mouse != 0) Win32.UnhookWindowsHookEx(mouse);
        foreach (var id in registered.Keys) Win32.UnregisterHotKey(window.Handle, (int)id + 1);
        window.Dispose();
        monitor.Dispose();
    }
}
