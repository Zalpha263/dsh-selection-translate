using System.Text;
using System.Windows.Automation;
using DshSelectionHelper.Native;

namespace DshSelectionHelper.Services;

internal enum UiaReadKind
{
    Text,
    Empty,
    Password,
    Unavailable
}

internal sealed record UiaReadResult(UiaReadKind Kind, string Text = "");

/// <summary>
/// UI Automation access is always called from an MTA worker, never the UI thread
/// or the mouse-hook thread. The same selection read answers both the existence
/// preflight and final capture; preflight never logs or sends its text.
/// </summary>
internal static class UiaTextReader
{
    public static UiaReadResult ReadSelectionCore(POINT point)
    {
        AutomationElement? fromPoint = null;
        try
        {
            fromPoint = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            if (fromPoint is not null)
            {
                var fromPointResult = ReadFromAncestors(fromPoint);
                if (fromPointResult.Kind is UiaReadKind.Text or UiaReadKind.Password)
                {
                    return fromPointResult;
                }
            }
        }
        catch
        {
            // Try the focused control below; otherwise the clipboard fallback runs.
        }

        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is not null)
            {
                var focusedResult = ReadFromAncestors(focused);
                if (focusedResult.Kind is UiaReadKind.Text or UiaReadKind.Password)
                {
                    return focusedResult;
                }
            }

            return fromPoint is not null
                ? new UiaReadResult(UiaReadKind.Empty)
                : new UiaReadResult(UiaReadKind.Unavailable);
        }
        catch
        {
            return new UiaReadResult(UiaReadKind.Unavailable);
        }
    }

    private static UiaReadResult ReadFromAncestors(AutomationElement start)
    {
        try
        {
            var element = start;
            for (var depth = 0; depth < 16 && element is not null; depth++)
            {
                if (IsPassword(element))
                {
                    return new UiaReadResult(UiaReadKind.Password);
                }

                if (TryReadElementSelection(element, out var text) && !string.IsNullOrWhiteSpace(text))
                {
                    return new UiaReadResult(UiaReadKind.Text, text);
                }

                element = TreeWalker.RawViewWalker.GetParent(element);
            }

            return new UiaReadResult(UiaReadKind.Empty);
        }
        catch
        {
            return new UiaReadResult(UiaReadKind.Unavailable);
        }
    }

    private static bool TryReadElementSelection(AutomationElement element, out string text)
    {
        text = string.Empty;

        // The .NET System.Windows.Automation client exposes TextPattern (not the
        // optional TextPattern2 COM wrapper); GetSelection is the contract here.
        if (TryGetPattern(element, TextPattern.Pattern, out var pattern)
            && pattern is TextPattern textPattern
            && TryReadSelectionFromPattern(textPattern, out var fromPattern))
        {
            text = fromPattern;
            return true;
        }

        // A ValuePattern returns the entire control value, not the selected
        // subrange, so using it here would translate unselected content (e.g.
        // the whole address bar or document). Selected text is never inferred
        // from it; when only ValuePattern exists, the clipboard path is used.
        return false;
    }

    private static bool TryReadSelectionFromPattern(TextPattern pattern, out string text)
    {
        text = string.Empty;
        try
        {
            var ranges = pattern.GetSelection();
            if (ranges is null || ranges.Length == 0)
            {
                return false;
            }

            var builder = new StringBuilder();
            foreach (var range in ranges)
            {
                if (range is null)
                {
                    continue;
                }

                var part = range.GetText(-1);
                if (part.Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(part);
            }

            if (builder.Length == 0)
            {
                return false;
            }

            text = builder.ToString();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetPattern(AutomationElement element, AutomationPattern pattern, out object? patternObject)
    {
        patternObject = null;
        try
        {
            return element.TryGetCurrentPattern(pattern, out patternObject) && patternObject is not null;
        }
        catch
        {
            patternObject = null;
            return false;
        }
    }

    private static bool IsPassword(AutomationElement element)
    {
        try
        {
            return element.Current.IsPassword;
        }
        catch
        {
            return false;
        }
    }


}
