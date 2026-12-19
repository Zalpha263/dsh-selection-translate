using System.Runtime.InteropServices;
using System.Windows;

namespace DshSelectionHelper.Services;

internal static class ClipboardWriter
{
    /// <summary>Copies the finished translation (and nothing else) as Unicode text.</summary>
    public static bool TrySetText(string text, out string error)
    {
        error = string.Empty;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                error = exception.GetType().Name;
            }

            Thread.Sleep(18 + attempt * 10);
        }

        return false;
    }
}
