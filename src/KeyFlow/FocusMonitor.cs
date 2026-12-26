using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace KeyFlow;

internal sealed class FocusMonitor : IDisposable
{
    private sealed record Observation(WindowFocus Focus, string Process, bool Editable, int Version, long CapturedAt);
    private Observation? current;
    private int version;
    private readonly SemaphoreSlim refresh = new(0, 1);
    private readonly CancellationTokenSource stop = new();

    public FocusMonitor() => _ = Task.Run(ObserveAsync);

    public void Invalidate()
    {
        Interlocked.Increment(ref version);
        Volatile.Write(ref current, null);
        // All invalidations are dispatched by the input window. Coalesce bursts.
        if (refresh.CurrentCount == 0) refresh.Release();
    }

    public bool Allows(WindowFocus focus, Func<string, bool> excluded)
    {
        var snapshot = Volatile.Read(ref current);
        return snapshot is { Editable: true } && snapshot.Version == Volatile.Read(ref version) &&
            Environment.TickCount64 - snapshot.CapturedAt <= 500 &&
            focus.SameControl(snapshot.Focus) && !excluded(snapshot.Process);
    }

    private async Task ObserveAsync()
    {
        try
        {
            string process = "";
            uint previousPid = 0;
            while (!stop.IsCancellationRequested)
            {
                int before = Volatile.Read(ref version);
                long started = Environment.TickCount64;
                WindowFocus focus = Win32.Focus();
                if (focus.Process != previousPid || (process.Length == 0 && focus.Process != 0))
                {
                    process = Win32.ProcessName(focus.Process);
                    previousPid = focus.Process;
                }
                bool allowed = process.Length != 0 && Editable(focus);
                if (before == Volatile.Read(ref version) && focus.SameControl(Win32.Focus()))
                    Volatile.Write(ref current, new Observation(focus, process, allowed, before, started));
                await refresh.WaitAsync(75, stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static bool Editable(WindowFocus focus)
    {
        if (focus.Control == 0 || focus.Process == Environment.ProcessId) return false;
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null || element.Current.ProcessId != (int)focus.Process ||
                !element.Current.IsEnabled || IsProtected(element, focus)) return false;
            bool isEdit = element.Current.ControlType == ControlType.Edit;
            if (isEdit && element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                return !((ValuePattern)value).Current.IsReadOnly;
            if (!isEdit && element.Current.ControlType != ControlType.Document) return false;
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var text)) return false;
            var readOnly = ((TextPattern)text).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            return readOnly is false || (isEdit && readOnly == AutomationElement.NotSupported);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or Win32Exception)
        {
            return false;
        }
    }

    private static bool IsProtected(AutomationElement element, WindowFocus focus)
    {
        if (element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty) is not false) return true;
        string windowClass = Win32.WindowClass(focus.Control);
        if (FieldSensitivity.IsSensitive(false, null, element.Current.Name, element.Current.AutomationId, windowClass))
            return true;
        return (windowClass.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                windowClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) &&
                (Win32.GetWindowStyle(focus.Control) & 0x20) != 0;
    }

    public static (bool Safe, string Text) Selection(WindowFocus focus, string? expectedSuffix = null)
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null || element.Current.ProcessId != (int)focus.Process ||
                IsProtected(element, focus) || !Editable(focus)) return (false, "");
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var state)) return (false, "");
            var ranges = ((TextPattern)state).GetSelection();
            if (ranges.Length == 0) return (expectedSuffix is null, "");
            if (ranges.Length != 1) return (false, "");
            var range = ranges[0];
            string text = range.GetText(4001);
            if (expectedSuffix is not null)
            {
                if (text.Length != 0) return (false, "");
                var preceding = range.Clone();
                int count = StringInfo.ParseCombiningCharacters(expectedSuffix).Length;
                preceding.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -count);
                return (preceding.GetText(expectedSuffix.Length + 1) == expectedSuffix, "");
            }
            return text.Length <= 4000 ? (true, text) : (false, "");
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or Win32Exception)
        {
            return (false, "");
        }
    }

    public void Dispose() => stop.Cancel();
}
