using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

internal sealed partial class Keyboard : IDisposable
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
    public readonly Personal Data = new Personal();
    private bool afterQuestion;
    private int switchContext;
    private int knownRun;
    private bool special;
    public bool EditingDictionary { get; set; }
    private IntPtr appFocus;
    private string appName;
    private bool ExcludedApp(IntPtr focus)
    {
        if (Data.Apps.Count == 0) return false;
        if (focus != appFocus) {
            uint pid;
            WindowProcess(focus, out pid);
            try {
                using (var process = System.Diagnostics.Process.GetProcessById((int)pid))
                    appName = process.ProcessName + ".exe";
            } catch (Exception) { appName = ""; }
            appFocus = focus;
        }
        return Data.Apps.Contains(appName);
    }
    [DllImport("user32.dll", EntryPoint="GetWindowThreadProcessId")]
    private static extern uint WindowProcess(IntPtr window, out uint pid);
    // Require a dictionary-confirmed following word before rewriting a short opening.
    private string pendingTranslation = "";
    private string Opening(IntPtr target)
    {
        if (target == IntPtr.Zero || keys.Count > 2 || keys.Count == 0) return "";
        string original = word.ToString();
        if (!original.All(Char.IsLetter) || original.Skip(1).Any(Char.IsUpper) ||
            Data.Blocks(original, false) || englishWords.Contains(original) &&
            !original.Equals("vs", StringComparison.OrdinalIgnoreCase)) return "";
        string mapped = new string(keys.Select(k => Translate(k, target)).ToArray());
        return mapped.All(Char.IsLetter) && PartnerWords.IsFrequent(mapped) ? mapped : "";
    }
    private string pendingPronoun = "";
    private uint pronounTime;
    private bool firstWord = true;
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

#if !REPLAY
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

#endif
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

#if !REPLAY
    private static IntPtr FindLayout(int language)
    {
        var layouts = new IntPtr[GetKeyboardLayoutList(0, null)];
        if (layouts.Length == 0)
            return IntPtr.Zero;

        GetKeyboardLayoutList(layouts.Length, layouts);
        return layouts.FirstOrDefault(layout => Language(layout) == language);
    }

#endif
    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message.ToInt32() != 0x0200)
            ClearContext();
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || (EditingDictionary && Form.ActiveForm != null))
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
            knownRun = 0;
            afterQuestion = false;
            switchContext = 0;
            firstWord = true;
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
#if REPLAY
            VirtualKey = input.VirtualKey, Scan = input.Scan, Shift = shifted, Caps = false
#else
            VirtualKey = input.VirtualKey, Scan = input.Scan, Shift = Pressed(0x10),
            Caps = (GetKeyState(0x14) & 1) != 0
#endif
        };
        char letter = Translate(key, layout);
        var other = FindLayout(language == English ? Partner : English);
        char alternate = other == IntPtr.Zero ? '\0' : Translate(key, other);
        var currentWords = language == English ? englishWords : PartnerWords;

        if (unchecked(input.Time - pronounTime) > 6000) pendingPronoun = "";
        bool questionKey = letter == '&' && alternate == '?' && word.Length >= 5;
        if (questionKey || letter == ' ' || (Char.IsPunctuation(letter) && letter != '\'' &&
            (!Char.IsLetter(alternate) || Data.ReplacementFor(word.ToString()) != null || (currentWords.Contains(word.ToString()) &&
             !ContinuesWord(other, alternate, language == English ? PartnerWords : englishWords)))))
        {
            if (@"@:\_-".IndexOf(letter) >= 0 || (letter == 47 && currentWords.Contains(word.ToString()))) special = true;
            if (!convertedWord && trailing.Length == 0 && word.Length != 0 && (!key.Shift || questionKey) &&
                Correct(focus, layout, true, false, ((questionKey || (letter == '/' && alternate == '.')) ? alternate : letter).ToString()))
                return true;

            // Keep uppercase acronyms and user exceptions intact.
            if (firstWord && language == English && !special && !convertedWord &&
                trailing.Length == 0 && letter == ' ' && (pendingTranslation = Opening(other)).Length != 0) {
                pendingPronoun = word.ToString();
                pronounTime = input.Time;
            } else pendingPronoun = "";
            if (word.Length != 0 && trailing.Length == 0) {
                if (switchContext > 0) switchContext--;
                knownRun = currentWords.Contains(word.ToString()) ? Math.Min(2, knownRun + 1) : 0;
                firstWord = false;
            }
            if (letter == 63 || letter == 33) {
                afterQuestion = true;
                knownRun = 0;
                firstWord = true;
            } else if (word.Length != 0 && trailing.Length == 0) afterQuestion = false;
            if (letter == 32) special = false;
            else if (letter == 47 || letter == 46) special = true;
            if (word.Length != 0 && trailing.Length < 8)
                trailing += letter;
            else
                Reset(true);
            return false;
        }

        undo = null;

        if (trailing.Length != 0) {
            string prefix = pendingPronoun;
            bool keep = special && !trailing.Contains(" ");
            Reset(true);
            special = keep;
            pendingPronoun = prefix;
        }

        if (input.VirtualKey == Backspace && word.Length != 0)
        {
            pendingPronoun = "";
            word.Length--;
            keys.RemoveAt(keys.Count - 1);
            return false;
        }

        if ((!Char.IsLetter(letter) && !Char.IsLetter(alternate) && letter != '\'') || word.Length >= 64)
        {
            knownRun = 0;
            firstWord = true;
            afterQuestion = false;
            switchContext = 0;
            Reset(input.VirtualKey == 0x0d || input.VirtualKey == 0x09);
            return false;
        }

        if (!cleanBoundary)
            return false;

        word.Append(letter);
        keys.Add(key);
        if (afterQuestion && switchContext > 0 && language == Partner && word.Length == 3 &&
            Char.IsUpper(word[0]) && Char.IsUpper(word[1]) && Char.IsLower(word[2]) &&
            currentWords.IsFrequent(word.ToString()) && !convertedWord && !key.Shift)
            return Correct(focus, layout, true, true, "", true);
        return !firstWord && !convertedWord && !key.Shift && Correct(focus, layout, true, true, "");
    }

    private bool ContinuesWord(IntPtr layout, char next, WordModel target)
    {
        if (convertedWord || trailing.Length != 0 || keys.Count == 0) return false;
        var mapped = new StringBuilder();
        foreach (var key in keys) mapped.Append(Translate(key, layout));
        return target.CanStartWord(mapped.Append(next).ToString());
    }

    private Correction Track(IntPtr focus, bool automatic, string original, string result)
    {
        var entry = Data.Record(automatic, DateTime.Now);
        if (!Personal.SafeWord(original) || !Personal.SafeWord(result)) return entry;
#if REPLAY
        Data.Remember(entry, original, result);
#else
        // Validate the field outside the keyboard callback. Keep only counts if uncertain.
        var ui = dispatcher;
        if (ui == null) return entry;
        int generation = Data.HistoryGeneration;
        ThreadPool.QueueUserWorkItem(delegate {
            try {
                IntPtr current, layout;
                if (!GetTarget(out current, out layout) || focus != current || IsPassword(focus)) return;
                var field = AutomationElement.FocusedElement;
                if (field == null || field.Current.IsPassword ||
                    !GetTarget(out current, out layout) || current != focus) return;
                ui.BeginInvoke((Action)delegate {
                    if (generation == Data.HistoryGeneration) Data.Remember(entry, original, result);
                });
            } catch (Exception) { /* No word history for inaccessible controls. */ }
        });
#endif
        return entry;
    }

    private void ManualTrackedCorrection()
    {
        IntPtr focus, layout;
        if (!GetTarget(out focus, out layout) || IsPassword(focus))
            return;

        if (focus == lastFocus && undo != null && (layout == undo.Target || layout == undo.Source))
        {
            var previous = undo;
            if (Replace(focus, layout, previous.After.Length + word.Length + trailing.Length, previous.Before + previous.SourceText + trailing, previous.Source))
            {
                word.Clear();
                word.Append(previous.SourceText);
                switchContext = 0;
                var reversed = previous.Reverse();
                if (previous.Automatic) Data.Cancel(previous.Before.Length == 0 ? previous.SourceText : previous.Before.TrimEnd(), previous.Entry);
                else {
                    if (previous.Entry != null) previous.Entry.Undone = true;
                    reversed.Entry = Track(focus, false, previous.TargetText, previous.SourceText);
                }
                convertedWord = true;
                undo = reversed;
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
                else dispatcher.BeginInvoke((Action)delegate {
                    Track(focus, false, atCaret.Text, converted);
                });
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

    private bool Correct(IntPtr focus, IntPtr layout, bool automatic, bool pendingLetter, string pendingSuffix, bool fixCase = false)
    {
        int language = Language(layout);
        if (language != English && language != Partner)
            return false;
        if (automatic && special) return false;
        if (automatic && !fixCase && word.Length < (pendingLetter ? 5 : 1))
            return false;

        bool fromEnglish = language == English;
        string original = word.ToString();
        if (automatic && pendingLetter && Data.WaitForBoundary(original)) return false;
        string pinned = automatic && !pendingLetter ? Data.ReplacementFor(original) : null;
        int outputLanguage = fixCase ? language : (fromEnglish ? Partner : English);
        if (pinned != null) {
            bool latin = pinned.Any(c => c < 128 && Char.IsLetter(c));
            bool cyrillic = pinned.Any(c => c >= 0x400 && c <= 0x52f);
            if (latin != cyrillic) outputLanguage = latin ? English : Partner;
            else outputLanguage = language;
            if (outputLanguage == Partner &&
                pinned.IndexOfAny((Russian ? "іІїЇєЄґҐ" : "ыЫэЭъЪёЁ").ToCharArray()) >= 0)
                return false;
        }
        var target = outputLanguage == language ? layout : FindLayout(outputLanguage);
        if (target == IntPtr.Zero)
            return false;

        var converted = new StringBuilder();
        foreach (var key in keys)
        {
            char letter = Translate(key, target);
            if (letter == '\0')
                return false;
            converted.Append(letter);
        }

        string corrected = pinned ?? converted.ToString();
        if (automatic)
        {
            var sourceWords = fromEnglish ? englishWords : PartnerWords;
            var targetWords = fromEnglish ? PartnerWords : englishWords;
            if (ExcludedApp(focus)) return false;
            if (Data.Blocks(original, pendingLetter)) {
                if (!pendingLetter) { Data.Hit(original); }
                return false;
            }
            if (pinned == null) {
                // After one undo wait for a complete, dictionary-confirmed word.
                if (Data.Words.ContainsKey(original) && !targetWords.Contains(corrected)) return false;
                bool doubled = original.Length >= 3 && Char.IsUpper(original[0]) &&
                    Char.IsUpper(original[1]) && original.Skip(2).All(Char.IsLower);
                // A leading apostrophe can be a Cyrillic letter on the destination layout.
                bool leadingLetter = original.Length == 3 && original[0] == (char)39 &&
                    original.Skip(1).All(Char.IsLower) && corrected.All(Char.IsLetter);
                bool shortStart = !pendingLetter && (firstWord || afterQuestion || leadingLetter) && fromEnglish &&
                    original.Length == 3 && Char.IsLower(original[2]) &&
                    (leadingLetter || (original.All(Char.IsLetter) && (Char.IsUpper(original[0]) || original.All(Char.IsLower)))) &&
                    !sourceWords.CanStartWord(original) &&
                    targetWords.IsFrequent(corrected);
                if (fixCase || (shortStart && doubled))
                    corrected = corrected[0] + corrected.Substring(1).ToLowerInvariant();
                if (!fixCase && !shortStart) {
                    if (original.Length > 1 && original.All(Char.IsUpper)) return false;
                    if (original.Skip(1).Any(Char.IsUpper) && original.Any(Char.IsLower)) return false;
                    if (knownRun >= 2 && (original.Length < 4 || !targetWords.Contains(corrected))) return false;
                    if (!pendingLetter && !targetWords.Contains(corrected) && sourceWords.NearCommonWord(original)) return false;
                    bool questionEvidence = fromEnglish && pendingSuffix == "?" && original.Length >= 8;
                    if (!sourceWords.Favors(original, corrected, targetWords, pendingLetter, firstWord && !questionEvidence))
                        return false;
                }
            }
        }
        int erase = original.Length + trailing.Length - (pendingLetter ? 1 : 0);
        string suffix = trailing + pendingSuffix;
        bool includePronoun = pinned == null && automatic && fromEnglish && !fixCase && pendingPronoun.Length != 0 &&
            original.Length >= 3 && PartnerWords.Contains(corrected);
        string before = includePronoun ? pendingPronoun + " " : "";
        string after = includePronoun ? pendingTranslation + " " : "";
        if (!Replace(focus, layout, erase + before.Length, after + corrected + suffix, target))
            return false;

        pendingPronoun = "";
        var entry = Track(focus, automatic, before.Length == 0 ? original : before.TrimEnd(),
            after.Length == 0 ? corrected : after.TrimEnd());
        Data.Dirty = true;
        knownRun = 0;
        // Keep the whole word and its physical keys if typing continues after an early conversion.
        undo = new Replacement {
            Entry = entry, Before = before, After = after,
            Automatic = automatic, Source = layout, Target = target, SourceText = original, TargetText = corrected
        };
        word.Clear();
        word.Append(corrected);
        trailing = suffix;
        switchContext = automatic && !fixCase ? 3 : 0;
        afterQuestion = pendingSuffix == "?" || pendingSuffix == "!";
        if (pendingSuffix.Length != 0) firstWord = afterQuestion;
        convertedWord = true;
        lastLayout = target;
        return true;
    }

#if !REPLAY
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
        return sent == input.Count;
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

#endif
    private static void AddStroke(List<Input> input, ushort key, ushort scan, uint flags)
    {
        input.Add(new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Scan = scan, Flags = flags, Extra = OwnInput } } });
        input.Add(new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Scan = scan, Flags = flags | 2, Extra = OwnInput } } });
    }

    private static bool Pressed(int key) { return GetAsyncKeyState(key) < 0; }

    private void Reset(bool atBoundary)
    {
        pendingPronoun = "";
        word.Clear();
        keys.Clear();
        special = false;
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
        Data.Save();
        ClearContext();
    }

    private void ClearContext()
    {
        Interlocked.Increment(ref inputRevision);
        Reset(true);
        undo = null;
        firstWord = true;
        knownRun = 0;
        afterQuestion = false;
        switchContext = 0;
        lastFocus = IntPtr.Zero;
        lastLayout = IntPtr.Zero;
        shiftKey = 0;
        lastShiftTime = null;
    }

    private sealed class Replacement
    {
        public string Before = "", After = "";
        public Correction Entry;
        public bool Automatic;
        public IntPtr Source, Target;
        public string SourceText, TargetText;

        public Replacement Reverse()
        {
            return new Replacement {
                Before = After, After = Before,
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











internal sealed partial class Personal
{
    public long Auto, Manual, Undone, Protected;
    public readonly Dictionary<string,int> Words = new Dictionary<string,int>(StringComparer.Ordinal);
    public readonly HashSet<string> Apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public string Error = "";
    public bool Dirty;
    string folder;
    readonly Dictionary<string,string> snapshot = new Dictionary<string,string>();
    string Read(string name)
    {
        string text = File.ReadAllText(Path.Combine(folder, name));
        snapshot[name] = text;
        return text;
    }
    static IEnumerable<string> Lines(string text)
    {
        return text.Split(new [] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
    }
    public void Load(string directory)
    {
        try {
            folder = directory;
            if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any()) {
                Dirty = true;
                Save();
                return;
            }
            var stats = new System.Web.Script.Serialization.JavaScriptSerializer()
                .Deserialize<Dictionary<string,long>>(Read("statistics.json"));
            Auto = stats["automatic"]; Manual = stats["manual"];
            Undone = stats["undone"]; Protected = stats["protected"];
            foreach (string row in Lines(Read("learning.txt"))) {
                if (!row.StartsWith("1 ") && !row.StartsWith("2 ")) throw new FormatException();
                Words.Add(row.Substring(2), row[0] - '0');
            }
            foreach (string word in Lines(Read("dictionary.txt"))) Words[word] = 3;
            foreach (string app in Lines(Read("applications.txt"))) Apps.Add(app);
            LoadDetails();
        } catch (Exception) {
            folder = null;
            Error = "Не удалось прочитать Data. Запись приостановлена.";
        }
    }
    string saving;
    DateTime retry;
    void Write(string name, string text)
    {
        saving = name;
        string old;
        if (snapshot.TryGetValue(name, out old) && old == text) return;
        string path = Path.Combine(folder, name);
        if (old != null) {
            var disk = File.ReadAllText(path);
            if (disk == text) { snapshot[name] = text; return; }
            if (disk != old) {
                if (name != "statistics.json") throw new InvalidDataException();
                var json = new System.Web.Script.Serialization.JavaScriptSerializer();
                var before = json.Deserialize<Dictionary<string,long>>(old);
                var now = json.Deserialize<Dictionary<string,long>>(disk);
                var merged = json.Deserialize<Dictionary<string,long>>(text);
                foreach (var key in merged.Keys.ToArray())
                    merged[key] = checked(now[key] + merged[key] - before[key]);
                text = json.Serialize(merged);
                File.WriteAllText(path + ".tmp", text);
                File.Replace(path + ".tmp", path, null);
                Auto = merged["automatic"]; Manual = merged["manual"];
                Undone = merged["undone"]; Protected = merged["protected"];
                snapshot[name] = text;
                return;
            }
        }
        File.WriteAllText(path + ".tmp", text);
        if (old != null) File.Replace(path + ".tmp", path, null);
        else File.Move(path + ".tmp", path);
        snapshot[name] = text;
    }
    public void Save(bool timer = false)
    {
        if (!Dirty || folder == null || (timer && DateTime.UtcNow < retry)) return;
        saving = "Data";
        try {
            Directory.CreateDirectory(folder);
            Write("dictionary.txt", String.Join(Environment.NewLine, Words.Where(x => x.Value == 3).Select(x => x.Key)));
            Write("learning.txt", String.Join(Environment.NewLine, Words.Where(x => x.Value < 3).Select(x => x.Value + " " + x.Key)));
            Write("applications.txt", String.Join(Environment.NewLine, Apps));
            Write("statistics.json", new System.Web.Script.Serialization.JavaScriptSerializer()
                .Serialize(new { automatic = Auto, manual = Manual, undone = Undone, @protected = Protected }));
            SaveDetails();
            Dirty = false; Error = "";
        } catch (Exception ex) {
            retry = DateTime.UtcNow.AddSeconds(3);
            Error = ex is InvalidDataException ? saving + " изменён извне. Запись приостановлена." :
                "Не удалось сохранить " + saving + " (" + ex.HResult.ToString("X8") + "). Повтор через 3 с.";
        }
    }

    public bool Blocks(string word, bool typing)
    {
        int count;
        if (Words.TryGetValue(word, out count) && count >= 2) return true;
        return typing && Words.Any(x => x.Value >= 1 && x.Key.StartsWith(word, StringComparison.Ordinal));
    }
}
