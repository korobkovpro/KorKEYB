using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

internal sealed class CaretWord
{
    private readonly AutomationElement element;
    private readonly TextPattern pattern;
    private readonly TextPatternRange caret;
    private readonly TextPatternRange word;
    private readonly IntPtr nativeEdit;
    private readonly int nativeCaretStart, nativeCaretEnd, nativeWordStart, nativeWordEnd;
    public readonly string Text;
    public readonly bool IsSelection;

    private CaretWord(AutomationElement element, TextPattern pattern, TextPatternRange caret,
        TextPatternRange word, string text)
    {
        this.element = element;
        this.pattern = pattern;
        this.caret = caret;
        IsSelection = !IsEmpty(caret);
        this.word = word;
        Text = text;
    }

    private CaretWord(IntPtr edit, int caretStart, int caretEnd, int wordStart, int wordEnd, string text)
    {
        nativeEdit = edit;
        IsSelection = caretStart != caretEnd;
        nativeCaretStart = caretStart;
        nativeCaretEnd = caretEnd;
        nativeWordStart = wordStart;
        nativeWordEnd = wordEnd;
        Text = text;
    }

    public static CaretWord Read(IntPtr focus)
    {
        var native = ReadNative(focus);
        return native ?? ReadAutomation();
    }

    private static CaretWord ReadAutomation()
    {
        var element = AutomationElement.FocusedElement;
        object value = null;
        for (int depth = 0; element != null && depth < 4; depth++)
        {
            if (element.Current.IsPassword)
                return null;
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out value))
                break;
            element = TreeWalker.ControlViewWalker.GetParent(element);
        }
        if (element == null || value == null)
            return null;

        var pattern = (TextPattern)value;
        var ranges = pattern.GetSelection();
        if (ranges.Length != 1)
            return null;

        var caret = ranges[0];
        var word = caret.Clone();
        if (IsEmpty(caret))
        {
            var left = caret.Clone();
            var right = caret.Clone();
            left.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -65);
            right.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 65);
            string before = left.GetText(65);
            string after = right.GetText(65);
            int start = before.Length;
            int end = 0;
            while (start > 0 && WordCharacter(before[start - 1]))
                start--;
            while (end < after.Length && WordCharacter(after[end]))
                end++;

            int leftCount = before.Length - start;
            if (leftCount + end == 0 || leftCount + end > 64)
                return null;
            if (word.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -leftCount) != -leftCount ||
                word.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, end) != end ||
                word.GetText(65) != before.Substring(start) + after.Substring(0, end))
                return null;
        }

        string text = word.GetText(16385);
        if (text.Length == 0 || text.Length > (IsEmpty(caret) ? 64 : 16384) || Object.Equals(word.GetAttributeValue(TextPattern.IsReadOnlyAttribute), true))
            return null;


        return new CaretWord(element, pattern, caret, word, text);
    }

    public bool Select()
    {
        if (nativeEdit != IntPtr.Zero)
        {
            var current = ReadNative(nativeEdit);
            if (current == null || current.nativeCaretStart != nativeCaretStart ||
                current.nativeCaretEnd != nativeCaretEnd || current.nativeWordStart != nativeWordStart ||
                current.nativeWordEnd != nativeWordEnd || current.Text != Text)
                return false;
            return SetNativeSelection(nativeEdit, nativeWordStart, nativeWordEnd);
        }


        var ranges = pattern.GetSelection();
        if (ranges.Length != 1 || !ranges[0].Compare(caret) || word.GetText(16385) != Text)
            return false;
        word.Select();
        return true;
    }

    public void RestoreCaret()
    {
        if (nativeEdit != IntPtr.Zero)
            SetNativeSelection(nativeEdit, nativeCaretStart, nativeCaretEnd);
        else
            caret.Select();
    }

    private static CaretWord ReadNative(IntPtr focus)
    {
        var name = new StringBuilder(96);
        GetClassName(focus, name, name.Capacity);
        string windowClass = name.ToString();
        if (!(windowClass.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
            windowClass.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)) ||
            (GetWindowLong(focus, -16) & (0x20 | 0x800)) != 0)
            return null;

        IntPtr selection, length;
        if (SendMessageTimeout(focus, 0x00b0, IntPtr.Zero, IntPtr.Zero, 2, 100, out selection) == IntPtr.Zero ||
            SendMessageTimeout(focus, 0x000e, IntPtr.Zero, IntPtr.Zero, 2, 100, out length) == IntPtr.Zero ||
            length.ToInt64() < 1 || length.ToInt64() > 32767)
            return null;

        var buffer = new StringBuilder(length.ToInt32() + 1);
        IntPtr copied;
        if (ReadText(focus, 0x000d, new IntPtr(buffer.Capacity), buffer, 2, 100, out copied) == IntPtr.Zero ||
            copied.ToInt64() != length.ToInt64())
            return null;

        string text = buffer.ToString();
        int caretStart = (int)(selection.ToInt64() & 0xffff);
        int caretEnd = (int)((selection.ToInt64() >> 16) & 0xffff);
        if (caretStart > caretEnd || caretEnd > text.Length)
            return null;

        int start = caretStart;
        int end = caretEnd;
        if (start == end)
        {
            while (start > 0 && caretStart - start <= 64 && WordCharacter(text[start - 1]))
                start--;
            while (end < text.Length && end - start <= 64 && WordCharacter(text[end]))
                end++;
        }
        if (end == start || end - start > (caretStart == caretEnd ? 64 : 16384))
            return null;

        string word = text.Substring(start, end - start);


        return new CaretWord(focus, caretStart, caretEnd, start, end, word);
    }

    private static bool SetNativeSelection(IntPtr edit, int start, int end)
    {
        IntPtr result;
        return SendMessageTimeout(edit, 0x00b1, new IntPtr(start), new IntPtr(end), 2, 100, out result) != IntPtr.Zero;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr ReadText(IntPtr window, uint message, IntPtr wParam,
        StringBuilder text, uint flags, uint timeout, out IntPtr result);

    private static bool IsEmpty(TextPatternRange range)
    {
        return range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0;
    }

    private static bool WordCharacter(char character)
    {
        return Char.IsLetter(character) || "[],.;".IndexOf(character) >= 0 || character == '\'' || character == '\u2019' || character == '\u02bc';
    }
}


