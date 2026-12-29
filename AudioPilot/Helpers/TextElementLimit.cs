using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AudioPilot.Helpers;

internal static class TextElementLimit
{
    // Keep existing UTF-16 storage limits while preserving joined emoji, flags and accents.
    internal static string Truncate(string text, int limit, bool appendEllipsis = false)
    {
        if (text.Length <= limit) return text;
        int length = PrefixLength(text, limit);
        return appendEllipsis ? string.Concat(text.AsSpan(0, length), "…") : text[..length];
    }

    private static int PrefixLength(string text, int limit)
    {
        // One extra scalar is enough to detect a boundary. Never scan an unbounded pasted string.
        var prefix = text.AsSpan(0, Math.Min(text.Length, limit + 2));
        int length = 0;
        while (length < limit)
        {
            int next = length + StringInfo.GetNextTextElementLength(prefix[length..]);
            if (next > limit) break;
            length = next;
        }
        return length;
    }

    // TextBox enforces MaxLength before the binding can see the full input.
    internal static void ProtectName(TextBox box)
    {
        box.PreviewTextInput += CheckComposition;
        DataObject.AddPastingHandler(box, CheckPaste);
    }

    private static int Available(TextBox box) => Math.Max(0, box.MaxLength - box.Text.Length + box.SelectionLength);

    private static void CheckComposition(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length < 2) return;
        int available = Available((TextBox)sender);
        if (e.Text.Length > available && PrefixLength(e.Text, available) < available)
            e.Handled = true;
    }

    private static void CheckPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.FormatToApply != DataFormats.UnicodeText && e.FormatToApply != DataFormats.Text) return;
        if (e.DataObject.GetData(e.FormatToApply) is not string text) return;
        int available = Available((TextBox)sender);
        if (text.Length <= available) return;
        int length = PrefixLength(text, available);
        if (length == 0) e.CancelCommand();
        else if (length < available) e.DataObject = new DataObject(DataFormats.UnicodeText, text[..length]);
    }
}
