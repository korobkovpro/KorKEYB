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

    private static readonly WordModel englishWords = new WordModel("en");
    private static readonly WordModel russianWords = new WordModel("ru");
    private static readonly WordModel ukrainianWords = new WordModel("uk");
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
    // Keep at most three unresolved words, only across single spaces in the same field.
    private string pendingTranslation = "";
    private string Opening(IntPtr target)
    {
        if (target == IntPtr.Zero || keys.Count > 24 || keys.Count == 0) return "";
        string original = word.ToString();
        if (!original.All(Char.IsLetter) || original.Skip(1).Any(Char.IsUpper) ||
            Data.Blocks(original, false) || englishWords.Recognizes(original) &&
            !(firstWord && original.Length==2 && original.All(Char.IsLower) && !englishWords.InTop(original,15000)) &&
            !original.Equals("vs", StringComparison.OrdinalIgnoreCase)) return "";
        string mapped = new string(keys.Select(k => Translate(k, target)).ToArray());
        if (!mapped.All(Char.IsLetter)) return "";
        if (keys.Count<=2) return PartnerWords.IsFrequent(mapped) ? mapped : "";
        if (keys.Count>5 && (englishWords.CanStartWord(original) || Data.Words.ContainsKey(original)))
            return "";
        return PartnerWords.Recognizes(mapped) ||
            englishWords.StrongerThan(original,mapped,PartnerWords,1.35) ? mapped : "";
    }
    private bool CanRevisit()
    {
        if(pendingPronoun.Length==0) return false;
        foreach(string part in pendingPronoun.Split(' '))
            if(Data.Blocks(part,false) || Data.ReplacementFor(part,Partner)!=null) return false;
        return true;
    }
    private string TrackedWord(string prefix,string fallback)
    {
        return prefix.Length==0 ? fallback : prefix.Split(' ')[0];
    }
    private string pendingPronoun = "";
    private uint pronounTime;
    private bool ContextWord(string text)
    {
        return text.Length >= 3 ? PartnerWords.Recognizes(text) :
            text.Length == 2 && PartnerWords.IsFrequent(text);
    }
    private bool CyrillicContinuation(string text)
    {
        // A single pending preposition followed by an explicitly typed Cyrillic
        // word can be resolved even when that inflection is absent from the list.
        return pendingPronoun.Length==1 && pendingTranslation.Equals("в",StringComparison.OrdinalIgnoreCase) &&
            text.Length>=5 && text.All(c=>c>=0x400 && c<=0x52f && Char.IsLetter(c)) &&
            text.Skip(1).All(Char.IsLower);
    }
    private bool Skip(string reason)
    {
        Data.NoteSkip(reason);
        return false;
    }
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
            if (englishWords.Failed || PartnerWords.Failed)
                return "Hunspell недоступен. Работают частотные словари.";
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
        englishWords.Warm();
        (russian ? russianWords : ukrainianWords).Warm();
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

    // The target processes WM_INPUTLANGCHANGEREQUEST asynchronously. While it
    // catches up, translate only printable keys for this same focused control.
    private IntPtr switchingFrom, switchingTo, switchingFocus;
    private uint switchedAt;
#if !REPLAY
    private bool requestedTop;
#endif
    private bool ProcessKey(HookKey input)
    {
        IntPtr focus, layout;
        // A Caps Lock toggle changes case without inserting text or moving the caret.
        if(input.VirtualKey==0x14 && !Modified()) return false;
        // Win+Space changes the layout without inserting another space.
#if !REPLAY
        if (pendingPronoun.Length!=0 && trailing==" " && input.VirtualKey==0x20 &&
            (Pressed(0x5b) || Pressed(0x5c))) return false;
        // Modifier-only layout changes leave the text and caret in place.
        if (pendingPronoun.Length != 0 && trailing == " " &&
            (input.VirtualKey == 0xa2 || input.VirtualKey == 0xa3 ||
             input.VirtualKey == 0xa4 || input.VirtualKey == 0xa5 ||
             input.VirtualKey == 0x5b || input.VirtualKey == 0x5c))
            return false;
#endif
        if (Modified() || !GetTarget(out focus, out layout) || IsPassword(focus))
        {
            ClearContext();
            return false;
        }

        bool waiting = switchingTo!=IntPtr.Zero && focus==switchingFocus && layout==switchingFrom &&
            unchecked(input.Time-switchedAt)<=180;
        if(!waiting) {
            if(switchingTo!=IntPtr.Zero && focus==switchingFocus && layout==switchingFrom)
                Skip("Редактор не сменил раскладку вовремя");
            switchingTo=IntPtr.Zero;
        }
        IntPtr effective=waiting ? switchingTo : layout;
        char translated;
        bool handled=ProcessText(input,focus,effective,out translated);
        if(input.VirtualKey==0x0d) return handled;
        if(handled && lastLayout!=effective) {
            switchingFocus=focus; switchingFrom=layout; switchingTo=lastLayout;
            switchedAt=input.Time;
#if !REPLAY
            requestedTop=false;
#endif
        } else if(waiting && !handled && translated!='\0' && !Char.IsControl(translated)) {
#if !REPLAY
            if(!requestedTop) {
                IntPtr top=GetForegroundWindow();
                uint pid,topPid;
                if(top!=focus && WindowProcess(top,out topPid)!=0 && WindowProcess(focus,out pid)!=0 &&
                    pid==topPid && top==GetForegroundWindow())
                    PostMessage(top,0x0050,IntPtr.Zero,effective);
                requestedTop=true;
            }
#endif
            if(Replace(focus,layout,0,translated.ToString(),effective)) {
                Data.FastKeys++;
                Data.Revision++;
                return true;
            }
            ClearContext();
            Skip("Смена фокуса при быстром вводе");
        }
        return handled;
    }

    private bool ProcessText(HookKey input,IntPtr focus,IntPtr layout,out char translated)
    {
        translated='\0';
        bool continued = focus == lastFocus && Language(lastLayout) == English &&
            Language(layout) == Partner && pendingPronoun.Length != 0 && trailing == " ";
        if (focus != lastFocus || (!continued && layout != lastLayout && (undo == null || (layout != undo.Target && layout != undo.Source))))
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
        char letter = translated = Translate(key, layout);
        var other = FindLayout(language == English ? Partner : English);
        char alternate = other == IntPtr.Zero ? '\0' : Translate(key, other);
        var currentWords = language == English ? englishWords : PartnerWords;

        if (pendingPronoun.Length != 0 && unchecked(input.Time - pronounTime) > 6000) {
            Skip("Первое слово • пауза дольше 6 секунд");
            pendingPronoun = "";
        }
        // Only a physical, unmodified Enter can finish a correction and submit it.
        // The original release goes through. Never queue a deferred submit.
        if (input.VirtualKey==0x0d) {
            var press = new EnterPress { Key=input };
            bool changed = !key.Shift && (input.Flags & 0x10)==0 && cleanBoundary &&
                !convertedWord && trailing.Length==0 && word.Length!=0 &&
                Correct(focus,layout,true,false,"",false,press);
            ClearContext();
            if (press.Partial) Skip("Ввод прерван • Enter остановлен");
            return changed || press.Partial;
        }
        bool questionKey = letter == '&' && alternate == '?' &&
            (word.Length >= 5 || (word.Length>=2 && pendingPronoun.Length!=0));
        bool initialQuote=letter=='"' && Char.IsLetter(alternate) && (word.Length==0 || trailing.Length!=0);
        if (questionKey || letter == ' ' || (!initialQuote && Char.IsPunctuation(letter) && letter != '\'' &&
            (!Char.IsLetter(alternate) || Data.ReplacementFor(word.ToString(),Partner) != null || (currentWords.Contains(word.ToString()) &&
             !ContinuesWord(other, alternate, language == English ? PartnerWords : englishWords)))))
        {
            if (@"@:\_-".IndexOf(letter) >= 0 || (letter == 47 && currentWords.Contains(word.ToString()))) special = true;
            if (!convertedWord && trailing.Length == 0 && word.Length != 0 && (!key.Shift || questionKey || (letter==' ' && word.Length>=6 && word.ToString().All(Char.IsUpper)) || letter=='!' || letter=='?') &&
                Correct(focus, layout, true, false, ((questionKey || (letter == '/' && alternate == '.')) ? alternate : letter).ToString()))
                return true;

            // A short non-English token after an English phrase is provisional.
            // Do not change the English phrase or switch until the next word confirms it.
            bool transition=knownRun>=2 && word.Length<=3 && word.Length>=1 &&
                !englishWords.CanStartWord(word.ToString());
            bool delayed=language==English && !firstWord && pendingPronoun.Length==0 &&
                word.Length>=5 && word.Length<=24 && letter==' ' && !special && !convertedWord &&
                trailing.Length==0 && !englishWords.Recognizes(word.ToString());
            string candidate = (firstWord || transition || delayed || pendingPronoun.Length!=0) && language==English &&
                !special && !convertedWord && trailing.Length==0 && letter==' ' &&
                !ExcludedApp(focus) ? Opening(other) : "";
            if((firstWord || delayed || (transition && PartnerWords.IsFrequent(candidate))) && candidate.Length!=0) {
                pendingPronoun=word.ToString();
                pendingTranslation=candidate;
                pronounTime=input.Time;
            } else if(candidate.Length!=0 && CanRevisit() && pendingPronoun.Count(c=>c==' ')<2) {
                pendingPronoun+=" "+word;
                pendingTranslation+=" "+candidate;
            } else {
                if(pendingPronoun.Length!=0) Skip("Начало фразы • контекст не подтвердил замену");
                pendingPronoun="";
            }
            if (word.Length != 0 && trailing.Length == 0) {
                if (switchContext > 0) switchContext--;
                knownRun = currentWords.Contains(word.ToString()) ? Math.Min(2, knownRun + 1) : 0;
                firstWord = false;
            }
            if (letter == 63 || letter == 33 || letter == 46) {
                afterQuestion = letter != 46;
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
            if (convertedWord || keys.Count!=word.Length) {
                Reset(false);
                return false;
            }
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

    private Correction Track(IntPtr focus, bool automatic, string original, string result, bool learn=true)
    {
        var entry = Data.Record(automatic, DateTime.Now);
        if (!Personal.SafeWord(original) || !Personal.SafeWord(result)) return entry;
        if (!automatic && learn && original.Length>=3 && original.Length==result.Length &&
            (original.All(c=>c<128) && result.All(c=>c>='А' && c<='ӿ') ||
             result.All(c=>c<128) && original.All(c=>c>='А' && c<='ӿ'))) entry.Pair=Partner;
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
                if (previous.Automatic) Data.Cancel(TrackedWord(previous.Before,previous.SourceText), previous.Entry);
                else {
                    if (previous.Entry != null) Data.UndoManual(previous.Entry);
                    reversed.Entry = Track(focus, false, previous.TargetText, previous.SourceText,false);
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
                CaretWord atCaret=null;
                // Chromium can temporarily invalidate a range while updating its accessibility tree.
                // Retry only the read. A replacement must never be replayed.
                for(int attempt=0;attempt<3 && atCaret==null;attempt++) {
                    if(attempt!=0) Thread.Sleep(55*attempt);
                    IntPtr readingFocus,readingLayout;
                    if(revision!=Volatile.Read(ref inputRevision) ||
                        !GetTarget(out readingFocus,out readingLayout) || readingFocus!=focus ||
                        readingLayout!=layout || IsPassword(focus)) return;
                    try { atCaret=CaretWord.Read(focus); }
                    catch(ElementNotAvailableException) { if(attempt==2) return; }
                    catch(COMException) { if(attempt==2) return; }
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
                CaretWord.Erase erase;
                if (revision != Volatile.Read(ref inputRevision) ||
                    !GetTarget(out currentFocus, out currentLayout) || currentFocus != focus ||
                    currentLayout != layout || IsPassword(currentFocus) || !atCaret.Prepare(out erase))
                    return;

                if (revision != Volatile.Read(ref inputRevision))
                    return;
                if (!Replace(focus, layout, erase==CaretWord.Erase.Backward ? 1 : 0, converted, target,
                    null, erase==CaretWord.Erase.Forward)) {
                    if (erase==CaretWord.Erase.Selection && !atCaret.IsSelection &&
                        revision==Volatile.Read(ref inputRevision) && GetTarget(out currentFocus,out currentLayout) &&
                        currentFocus==focus && currentLayout==layout) atCaret.RestoreCaret();
                }
                else dispatcher.BeginInvoke((Action)delegate {
                    if (revision==Volatile.Read(ref inputRevision)) ClearContext();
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

    private bool Correct(IntPtr focus, IntPtr layout, bool automatic, bool pendingLetter, string pendingSuffix, bool fixCase = false, EnterPress enter = null)
    {
        int language = Language(layout);
        if (language != English && language != Partner)
            return false;
        if (automatic && special) return false;
        if (automatic && pendingLetter && pendingPronoun.Length!=0) return false;
        if (automatic && !fixCase && word.Length < (pendingLetter ? 5 : 1))
            return false;

        bool fromEnglish = language == English;
        string original = word.ToString();
        bool mixed = !fromEnglish && automatic && !pendingLetter && pendingPronoun.Length != 0 &&
            CanRevisit() && (ContextWord(original) || CyrillicContinuation(original)) && !ExcludedApp(focus) &&
            Data.ReplacementFor(original,Partner) == null && !Data.Blocks(original,false);
        if (mixed) {
            string prefix = pendingPronoun + " ";
            string translated = pendingTranslation + " ";
            if (!Replace(focus,layout,prefix.Length+original.Length,translated+original+pendingSuffix,layout,enter))
                return Skip("Редактор не принял замену");
            undo = new Replacement { Before=prefix, After=translated, Automatic=true, Source=layout,
                Target=layout, SourceText=original, TargetText=original,
                Entry=Track(focus,true,TrackedWord(prefix,original),TrackedWord(translated,original)) };
            Data.Recovered(prefix);
            pendingPronoun="";
            trailing=pendingSuffix;
            convertedWord=true;
            afterQuestion=pendingSuffix=="?" || pendingSuffix=="!";
            firstWord=afterQuestion;
            return true;
        }
        if (automatic && pendingLetter && Data.WaitForBoundary(original)) return false;
        string pinned = automatic && !pendingLetter ? Data.ReplacementFor(original,Partner) : null;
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
                if (!pendingLetter) { Data.Hit(original); Skip("Слово в исключениях"); }
                return false;
            }
            if (pinned == null) {
                if(!pendingLetter && !fixCase && sourceWords.Recognizes(original) && original.Length>=4)
                    return false;
                // After one undo wait for a complete, dictionary-confirmed word.
                if (Data.Words.ContainsKey(original) && !targetWords.Recognizes(corrected))
                    return pendingLetter ? false : Skip("После отмены нужна словарная пара");
                bool doubled = original.Length >= 3 && Char.IsUpper(original[0]) &&
                    Char.IsUpper(original[1]) && original.Skip(2).All(Char.IsLower);
                // The same physical key types an apostrophe or quote in EN and э/Э or є/Є in Cyrillic.
                bool leadingLetter = original.Length == 3 && (original[0] == (char)39 || original[0] == (char)34) &&
                    original.Skip(1).All(Char.IsLower) && corrected.All(Char.IsLetter);
                bool shortStart = !pendingLetter && (firstWord || afterQuestion || leadingLetter) && fromEnglish &&
                    original.Length == 3 && Char.IsLower(original[2]) &&
                    (leadingLetter || (original.All(Char.IsLetter) && (Char.IsUpper(original[0]) || original.All(Char.IsLower)))) &&
                    !sourceWords.CanStartWord(original) &&
                    targetWords.IsFrequent(corrected);
                if(!pendingLetter && fromEnglish && pendingPronoun.Length!=0 && original.Length==1 &&
                    pendingSuffix==" " && Opening(target)!="") return false;
                bool repairCase=doubled && !pendingLetter && original.Length>=4 &&
                    !sourceWords.Contains(original) && targetWords.Contains(corrected);
                if (fixCase || repairCase || (shortStart && doubled))
                    corrected = corrected[0] + corrected.Substring(1).ToLowerInvariant();
                // Two short, common translations can outweigh a rare source token at a boundary.
                bool shortPair = !pendingLetter && fromEnglish && CanRevisit() &&
                    pendingTranslation.Length<=2 && targetWords.IsFrequent(pendingTranslation) &&
                    original.Length>=2 && original.Length<=3 && original.All(Char.IsLower) &&
                    !sourceWords.InTop(original,15000) && targetWords.InTop(corrected,200) &&
                    (corrected.Length>2 || targetWords.IsFrequent(corrected));
                if (!fixCase && !shortStart && !shortPair) {
                    if (original.Length > 1 && original.All(Char.IsUpper) &&
                        (pendingLetter || !fromEnglish || original.Length<6 || !targetWords.InTop(corrected,15000) ||
                         !sourceWords.StrongerThan(original,corrected,targetWords,1.0)))
                        return pendingLetter ? false : Skip("Заглавные буквы • возможная аббревиатура");
                    if (!repairCase && original.Skip(1).Any(Char.IsUpper) && original.Any(Char.IsLower)) return false;
                    if (knownRun >= 2 && (original.Length < 4 || !(pendingLetter ? targetWords.Contains(corrected) : targetWords.Recognizes(corrected)))) {
                        if (pendingLetter || (fromEnglish && original.Length<=3 && pendingSuffix==" " &&
                            !sourceWords.CanStartWord(original) && targetWords.IsFrequent(Opening(target))))
                            return false;
                        return Skip("Контекст текущего языка");
                    }
                    if (!pendingLetter && sourceWords.NearCommonWord(original)) {
                        if (!targetWords.Recognizes(corrected)) return Skip("Вероятная опечатка в текущем языке");
                        if (firstWord && fromEnglish && original.Length<=5 && pendingSuffix==" " && Opening(target)!="")
                            return false;
                    }
                    bool questionEvidence = fromEnglish && pendingSuffix == "?" && original.Length >= 8;
                    bool deferred=firstWord && fromEnglish && !pendingLetter && pendingSuffix==" " &&
                        original.Length>=4 && original.Length<=5 && sourceWords.CanStartWord(original) &&
                        !sourceWords.Contains(original) && targetWords.Contains(corrected);
                    if (deferred || !sourceWords.Favors(original, corrected, targetWords, pendingLetter, firstWord && !questionEvidence)) {
                        if (pendingLetter || (firstWord && fromEnglish && pendingSuffix==" " && Opening(target)!=""))
                            return false;
                        if (sourceWords.Contains(original))
                            return targetWords.Contains(corrected) ? Skip("Оба варианта есть в словарях") : false;
                        return Skip(firstWord ? "Первое слово • недостаточно уверенности" :
                            "Словарь не подтвердил замену");
                    }
                }
            }
        }
        int erase = original.Length + trailing.Length - (pendingLetter ? 1 : 0);
        string suffix = trailing + pendingSuffix;
        bool includePronoun = pinned == null && automatic && fromEnglish && !fixCase && pendingPronoun.Length != 0 &&
            !pendingLetter && CanRevisit() && (ContextWord(corrected) || CyrillicContinuation(corrected) ||
                (corrected.Length>=5 && englishWords.StrongerThan(original,corrected,PartnerWords,1.45)));
        if (automatic && pendingPronoun.Length != 0 && !includePronoun)
            Skip("Первое слово • контекст не подтвердил замену");
        string before = includePronoun ? pendingPronoun + " " : "";
        string after = includePronoun ? pendingTranslation + " " : "";
        if (!Replace(focus, layout, erase + before.Length, after + corrected + suffix, target,enter))
            return automatic ? Skip("Редактор не принял замену") : false;

        pendingPronoun = "";
        if(includePronoun) Data.Recovered(before);
        var entry = Track(focus, automatic, TrackedWord(before,original), TrackedWord(after,corrected));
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

    private sealed class EnterPress
    {
        public HookKey Key;
        public bool Partial;
    }
    private static List<Input> ReplacementInput(int erase,string text,EnterPress enter,bool deleteForward=false)
    {
        var input = new List<Input>();
        if(deleteForward) AddStroke(input,0x2e,0x53,1);
        for (int i = 0; i < erase; i++)
            AddStroke(input, Backspace, 0, 0);
        foreach (char letter in text)
            AddStroke(input, 0, letter, 4);

        if (enter!=null) {
            // Append exactly one key-down, preserving the keypad extended bit.
            input.Add(new Input { Data=new InputData { Keyboard=new KeyboardInput {
                Key=0x0d, Scan=(ushort)enter.Key.Scan, Flags=enter.Key.Flags & 1u, Extra=OwnInput
            } } });
        }
        return input;
    }

#if !REPLAY
    private static bool Replace(IntPtr focus, IntPtr layout, int erase, string text, IntPtr target, EnterPress enter=null,bool deleteForward=false)
    {
        var input=ReplacementInput(erase,text,enter,deleteForward);
        IntPtr actualFocus, actualLayout;
        if (!GetTarget(out actualFocus, out actualLayout) || actualFocus != focus || actualLayout != layout ||
            (enter!=null && (Modified() || Pressed(0x10) || IsPassword(focus))))
            return false;
        uint sent = SendInput((uint)input.Count, input.ToArray(), Marshal.SizeOf(typeof(Input)));
        if (enter!=null && sent>0 && sent<input.Count) enter.Partial=true;
        if (sent == input.Count && layout!=target)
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
        switchingTo=IntPtr.Zero;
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
    // Session-only decisions. Never retain the input, app name or window title.
    public readonly Dictionary<string,int> Skips = new Dictionary<string,int>();
    public readonly Dictionary<string,DateTime> LastSkip = new Dictionary<string,DateTime>();
    public int RecoveredWords, FastKeys;
    public void Recovered(string prefix)
    {
        RecoveredWords+=prefix.Count(c=>c==' ');
        Revision++;
    }
    public void NoteSkip(string reason)
    {
        int count;
        Skips.TryGetValue(reason,out count);
        Skips[reason]=count+1;
        LastSkip[reason]=DateTime.Now;
        Revision++;
    }
    public long Auto, Manual, Undone, Protected;
    public readonly Dictionary<string,int> Words = new Dictionary<string,int>(StringComparer.Ordinal);
    public readonly HashSet<string> Apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public string Error = "";
    public bool Dirty;
    public bool Blocks(string word, bool typing)
    {
        int count;
        if (Words.TryGetValue(word, out count) && count >= 2) return true;
        return typing && Words.Any(x => x.Value >= 1 && x.Key.StartsWith(word, StringComparison.Ordinal));
    }
}
