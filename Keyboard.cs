using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

internal sealed class Keyboard : IDisposable
{
    private const int DoubleShiftMilliseconds = 450;
    private static readonly UIntPtr OwnInput = new UIntPtr(0x4b4b4559u);
    private const int English = 0x09;
    private const int Ukrainian = 0x22;
    private const int RussianLanguage = 0x19;
    private const int Backspace = 0x08;

    private readonly WordModel englishWords = new WordModel("en");
    private readonly WordModel russianWords = new WordModel("ru");
    private readonly WordModel ukrainianWords = new WordModel("uk");
    private readonly StringBuilder word = new StringBuilder();
    private readonly List<Key> keys = new List<Key>();
    private readonly HookProc keyCallback;
    private readonly HookProc mouseCallback;
    private IntPtr keyHook, mouseHook, lastFocus, lastLayout;
    private bool cleanBoundary = true;
    private string trailing = "";
    private bool convertedWord;
    private uint shiftKey;
    private uint shiftDownTime;
    private uint? lastShiftTime;
    private Replacement undo;
    private int inputRevision;
    private int caretWorker;
    private Control dispatcher;

    public bool Russian { get; private set; }

    public Keyboard()
    {
        keyCallback = OnKey;
        mouseCallback = OnMouse;
    }

    public string Status
    {
        get
        {
            if (FindLayout(English) == IntPtr.Zero || FindLayout(Partner) == IntPtr.Zero)
                return "Добавьте обе раскладки выбранной пары в настройках Windows.";
            if (keyHook == IntPtr.Zero || mouseHook == IntPtr.Zero)
                return "Не удалось подключить обработку клавиатуры.";
            if (!englishWords.Available || !PartnerWords.Available)
                return "Для автоисправления нужны словари в папке words.";
            return "";
        }
    }

    private int Partner { get { return Russian ? RussianLanguage : Ukrainian; } }
    private WordModel PartnerWords { get { return Russian ? russianWords : ukrainianWords; } }

    public void Start()
    {
        if (keyHook != IntPtr.Zero)
            return;
        if (dispatcher == null)
        {
            dispatcher = new Control();
            var handle = dispatcher.Handle;
        }
        var module = GetModuleHandle(null);
        keyHook = SetWindowsHookEx(13, keyCallback, module, 0);
        mouseHook = SetWindowsHookEx(14, mouseCallback, module, 0);
        if (keyHook == IntPtr.Zero || mouseHook == IntPtr.Zero)
            StopHooks();
    }

    public void Configure(bool russian)
    {
        if (Russian == russian)
            return;
        Russian = russian;
        ClearContext();
    }

    private static bool GetTarget(out IntPtr focus, out IntPtr layout)
    {
        var foreground = GetForegroundWindow();
        var thread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        focus = IntPtr.Zero;
        layout = IntPtr.Zero;
        if (thread == 0)
            return false;

        focus = GetGUIThreadInfo(thread, ref info) && info.Focus != IntPtr.Zero ? info.Focus : foreground;
        layout = GetKeyboardLayout(thread);
        return layout != IntPtr.Zero;
    }

    public static string ActiveLayout
    {
        get
        {
            IntPtr focus, layout;
            if (!GetTarget(out focus, out layout))
                return null;
            switch (Language(layout))
            {
                case English: return "EN";
                case RussianLanguage: return "RU";
                case Ukrainian: return "UA";
                default: return "—";
            }
        }
    }

    private static int Language(IntPtr layout)
    {
        return (int)(layout.ToInt64() & 0x3ff);
    }

    private static IntPtr FindLayout(int language)
    {
        var layouts = new IntPtr[GetKeyboardLayoutList(0, null)];
        if (layouts.Length == 0)
            return IntPtr.Zero;

        GetKeyboardLayoutList(layouts.Length, layouts);
        return layouts.FirstOrDefault(layout => Language(layout) == language);
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message.ToInt32() != 0x0200)
            ClearContext();
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code < 0)
            return CallNextHookEx(IntPtr.Zero, code, message, data);

        var input = (HookKey)Marshal.PtrToStructure(data, typeof(HookKey));
        if (input.Extra == OwnInput)
            return CallNextHookEx(IntPtr.Zero, code, message, data);

        int kind = message.ToInt32();
        bool down = kind == 0x0100 || kind == 0x0104;
        if (input.VirtualKey == 0x10 || input.VirtualKey == 0xa0 || input.VirtualKey == 0xa1)
            TrackShift(input, down);
        else if (down)
        {
            Interlocked.Increment(ref inputRevision);
            shiftKey = 0;
            lastShiftTime = null;
            if (ProcessKey(input))
                return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private void TrackShift(HookKey input, bool down)
    {
        if (down)
        {
            if (shiftKey == input.VirtualKey)
                return;
            if (shiftKey != 0 || Modified())
            {
                shiftKey = 0;
                lastShiftTime = null;
                return;
            }
            shiftKey = input.VirtualKey;
            shiftDownTime = input.Time;
            return;
        }

        bool tap = shiftKey == input.VirtualKey &&
            unchecked(input.Time - shiftDownTime) <= DoubleShiftMilliseconds && !Modified();
        shiftKey = 0;
        if (!tap)
        {
            lastShiftTime = null;
            return;
        }

        if (lastShiftTime.HasValue && unchecked(input.Time - lastShiftTime.Value) <= DoubleShiftMilliseconds)
        {
            lastShiftTime = null;
            ManualCorrection();
        }
        else
            lastShiftTime = input.Time;
    }

    private bool ProcessKey(HookKey input)
    {
        IntPtr focus, layout;
        if (Modified() || !GetTarget(out focus, out layout) || IsPassword(focus))
        {
            ClearContext();
            return false;
        }

        if (focus != lastFocus || (layout != lastLayout && (undo == null || (layout != undo.Target && layout != undo.Source))))
        {
            Reset(true);
            undo = null;
        }
        lastFocus = focus;
        lastLayout = layout;

        int language = Language(layout);
        if (language != English && language != Partner)
        {
            ClearContext();
            return false;
        }

        var key = new Key {
            VirtualKey = input.VirtualKey, Scan = input.Scan, Shift = Pressed(0x10),
            Caps = (GetKeyState(0x14) & 1) != 0
        };
        char letter = Translate(key, layout);
        var other = FindLayout(language == English ? Partner : English);
        char alternate = other == IntPtr.Zero ? '\0' : Translate(key, other);
        var currentWords = language == English ? englishWords : PartnerWords;

        if (letter == ' ' || (Char.IsPunctuation(letter) && letter != '\'' &&
            (!Char.IsLetter(alternate) || currentWords.Contains(word.ToString()))))
        {
            if (!convertedWord && trailing.Length == 0 && word.Length != 0 && !key.Shift &&
                Correct(focus, layout, true, false, letter.ToString()))
                return true;

            if (word.Length != 0 && trailing.Length < 8)
                trailing += letter;
            else
                Reset(true);
            return false;
        }

        undo = null;
        if (trailing.Length != 0)
            Reset(true);

        if (input.VirtualKey == Backspace && word.Length != 0)
        {
            word.Length--;
            keys.RemoveAt(keys.Count - 1);
            return false;
        }

        if ((!Char.IsLetter(letter) && !Char.IsLetter(alternate) && letter != '\'') || word.Length >= 64)
        {
            Reset(input.VirtualKey == 0x0d || input.VirtualKey == 0x09);
            return false;
        }

        if (!cleanBoundary)
            return false;

        word.Append(letter);
        keys.Add(key);
        return !convertedWord && !key.Shift && Correct(focus, layout, true, true, "");
    }

    private void ManualTrackedCorrection()
    {
        IntPtr focus, layout;
        if (!GetTarget(out focus, out layout) || IsPassword(focus))
            return;

        if (focus == lastFocus && undo != null && (layout == undo.Target || layout == undo.Source))
        {
            var previous = undo;
            if (Replace(focus, layout, word.Length + trailing.Length, previous.SourceText + trailing, previous.Source))
            {
                word.Clear();
                word.Append(previous.SourceText);
                undo = previous.Reverse();
                lastLayout = previous.Source;
            }
            return;
        }
        if (focus == lastFocus && layout == lastLayout && word.Length != 0 &&
            Correct(focus, layout, false, false, ""))
            return;


    }

    private void ManualCorrection()
    {
        IntPtr focus, layout;
        if (GetTarget(out focus, out layout) && !IsPassword(focus))
            CorrectCaretWord(focus, layout);
    }

    private void CorrectCaretWord(IntPtr focus, IntPtr layout)
    {
        if (Interlocked.CompareExchange(ref caretWorker, 1, 0) != 0)
            return;

        int revision = Interlocked.Increment(ref inputRevision);
        int partner = Partner;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                var atCaret = CaretWord.Read(focus);
                if (atCaret == null)
                {
                    Thread.Sleep(60);
                    if (revision != Volatile.Read(ref inputRevision))
                        return;
                    atCaret = CaretWord.Read(focus);
                }
                if (atCaret == null || (!atCaret.IsSelection && focus == lastFocus && word.Length != 0))
                {
                    dispatcher.BeginInvoke((Action)delegate {
                        IntPtr activeFocus, activeLayout;
                        if (revision == Volatile.Read(ref inputRevision) &&
                            GetTarget(out activeFocus, out activeLayout) && activeFocus == focus && activeLayout == layout)
                            ManualTrackedCorrection();
                    });
                    return;
                }

                IntPtr target;
                string converted = ConvertText(atCaret.Text, partner, out target);
                if (converted == null || converted == atCaret.Text)
                    return;

                IntPtr currentFocus, currentLayout;
                if (revision != Volatile.Read(ref inputRevision) ||
                    !GetTarget(out currentFocus, out currentLayout) || currentFocus != focus ||
                    currentLayout != layout || !atCaret.Select())
                    return;

                if (revision != Volatile.Read(ref inputRevision))
                    return;
                if (!Replace(focus, layout, 0, converted, target))
                    atCaret.RestoreCaret();
            }
            catch (Exception error)
            {
                if (!(error is ElementNotAvailableException || error is COMException ||
                    error is InvalidOperationException || error is NotSupportedException))
                    throw;
            }
            finally
            {
                Interlocked.Exchange(ref caretWorker, 0);
            }
        });
    }

    private string ConvertText(string text, int partner, out IntPtr target)
    {
        target = IntPtr.Zero;
        var output = new StringBuilder(text.Length);
        foreach (System.Text.RegularExpressions.Match part in
            System.Text.RegularExpressions.Regex.Matches(text, @"\s+|\S+"))
        {
            string token = part.Value;
            if (Char.IsWhiteSpace(token[0]) || !token.Any(Char.IsLetter))
            {
                output.Append(token);
                continue;
            }
            bool latin = token.Count(c => c <= 127 && Char.IsLetter(c)) >= token.Count(c => c > 127 && Char.IsLetter(c));
            IntPtr source = FindLayout(latin ? English : partner);
            target = FindLayout(latin ? partner : English);
            if (source == IntPtr.Zero || target == IntPtr.Zero)
                return null;

            var mapped = new StringBuilder(token.Length);
            foreach (char character in token)
            {
                if (Char.IsDigit(character))
                {
                    mapped.Append(character);
                    continue;
                }
                char input = character == '\u2019' || character == '\u02bc' ? '\'' : character;
                short stroke = VkKeyScanEx(input, source);
                if (stroke == -1 || (stroke & 0xfe00) != 0)
                {
                    mapped.Append(character);
                    continue;
                }
                uint keyCode = (uint)stroke & 0xff;
                char converted = Translate(new Key {
                    VirtualKey = keyCode, Scan = MapVirtualKeyEx(keyCode, 0, source), Shift = (stroke & 0x100) != 0
                }, target);
                mapped.Append(converted == '\0' ? character : converted);
            }

            int end = token.Length;
            while (end > 0 && Char.IsPunctuation(token[end - 1]))
                end--;
            var sourceWords = latin ? englishWords : PartnerWords;
            var targetWords = latin ? PartnerWords : englishWords;
            if (end > 0 && end < token.Length && !targetWords.Contains(mapped.ToString()) &&
                (sourceWords.Contains(token.Substring(0, end)) || targetWords.Contains(mapped.ToString(0, end))))
                output.Append(mapped.ToString(0, end)).Append(token.Substring(end));
            else
                output.Append(mapped);
        }
        return target == IntPtr.Zero ? null : output.ToString();
    }

    private bool Correct(IntPtr focus, IntPtr layout, bool automatic, bool pendingLetter, string pendingSuffix)
    {
        int language = Language(layout);
        if (language != English && language != Partner)
            return false;
        if (automatic && word.Length < (pendingLetter ? 5 : 1))
            return false;

        bool fromEnglish = language == English;
        var target = FindLayout(fromEnglish ? Partner : English);
        if (target == IntPtr.Zero)
            return false;

        string original = word.ToString();
        var converted = new StringBuilder();
        foreach (var key in keys)
        {
            char letter = Translate(key, target);
            if (letter == '\0')
                return false;
            converted.Append(letter);
        }

        string corrected = converted.ToString();
        if (automatic)
        {
            var sourceWords = fromEnglish ? englishWords : PartnerWords;
            var targetWords = fromEnglish ? PartnerWords : englishWords;
            if (!sourceWords.Favors(original, corrected, targetWords, pendingLetter))
                return false;
        }

        int erase = original.Length + trailing.Length - (pendingLetter ? 1 : 0);
        string suffix = trailing + pendingSuffix;
        if (!Replace(focus, layout, erase, corrected + suffix, target))
            return false;

        // Keep the whole word and its physical keys if typing continues after an early conversion.
        undo = new Replacement {
            Source = layout, Target = target, SourceText = original, TargetText = corrected
        };
        word.Clear();
        word.Append(corrected);
        trailing = suffix;
        convertedWord = true;
        lastLayout = target;
        return true;
    }

    private static bool Replace(IntPtr focus, IntPtr layout, int erase, string text, IntPtr target)
    {
        IntPtr actualFocus, actualLayout;
        if (!GetTarget(out actualFocus, out actualLayout) || actualFocus != focus || actualLayout != layout)
            return false;

        var input = new List<Input>();
        for (int i = 0; i < erase; i++)
            AddStroke(input, Backspace, 0, 0);
        foreach (char letter in text)
            AddStroke(input, 0, letter, 4);

        uint sent = SendInput((uint)input.Count, input.ToArray(), Marshal.SizeOf(typeof(Input)));
        if (sent == input.Count)
            PostMessage(focus, 0x0050, IntPtr.Zero, target);
        return sent != 0;
    }

    private static bool IsPassword(IntPtr focus)
    {
        var name = new StringBuilder(64);
        GetClassName(focus, name, name.Capacity);
        return name.ToString().IndexOf("edit", StringComparison.OrdinalIgnoreCase) >= 0 &&
            (GetWindowLong(focus, -16) & 0x20) != 0;
    }

    private static bool Modified()
    {
        return Pressed(0x11) || Pressed(0x12) || Pressed(0x5b) || Pressed(0x5c);
    }

    private static char Translate(Key key, IntPtr layout)
    {
        var state = new byte[256];
        state[0x10] = key.Shift ? (byte)0x80 : (byte)0;
        state[0x14] = key.Caps ? (byte)1 : (byte)0;
        var buffer = new StringBuilder(8);
        var targetKey = MapVirtualKeyEx(key.Scan, 3, layout);
        if (targetKey == 0)
            targetKey = key.VirtualKey;
        return ToUnicodeEx(targetKey, key.Scan, state, buffer, buffer.Capacity, 4, layout) == 1 ? buffer[0] : '\0';
    }

    private static void AddStroke(List<Input> input, ushort key, ushort scan, uint flags)
    {
        input.Add(new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Scan = scan, Flags = flags, Extra = OwnInput } } });
        input.Add(new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Scan = scan, Flags = flags | 2, Extra = OwnInput } } });
    }

    private static bool Pressed(int key) { return GetAsyncKeyState(key) < 0; }

    private void Reset(bool atBoundary)
    {
        word.Clear();
        keys.Clear();
        cleanBoundary = atBoundary;
        trailing = "";
        convertedWord = false;
    }

    private void StopHooks()
    {
        if (keyHook != IntPtr.Zero)
            UnhookWindowsHookEx(keyHook);
        if (mouseHook != IntPtr.Zero)
            UnhookWindowsHookEx(mouseHook);
        keyHook = mouseHook = IntPtr.Zero;
    }

    public void Dispose()
    {
        StopHooks();
        ClearContext();
    }

    private void ClearContext()
    {
        Interlocked.Increment(ref inputRevision);
        Reset(true);
        undo = null;
        lastFocus = IntPtr.Zero;
        lastLayout = IntPtr.Zero;
        shiftKey = 0;
        lastShiftTime = null;
    }

    private sealed class Replacement
    {
        public IntPtr Source, Target;
        public string SourceText, TargetText;

        public Replacement Reverse()
        {
            return new Replacement {
                Source = Target, Target = Source, SourceText = TargetText, TargetText = SourceText
            };
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    private struct Key { public uint VirtualKey, Scan; public bool Shift, Caps; }
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    private struct HookKey { public uint VirtualKey, Scan, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public IntPtr Active, Focus, Capture, Menu, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[] layouts);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanEx(char character, IntPtr layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder text, int size, uint flags, IntPtr layout);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}










