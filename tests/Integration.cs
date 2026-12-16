using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class Integration
{
    [StructLayout(LayoutKind.Explicit, Size=40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr ActivateKeyboardLayout(IntPtr layout, uint flags);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int size, [Out] IntPtr[] layouts);

    [STAThread]
    private static void Main(string[] args)
    {
        CheckLearning(Path.Combine(Path.GetDirectoryName(args[0]), "Data"));
        var form = new Form { Text = "KorKEYB integration test" };
        TextBoxBase field = args.Length > 1 && args[1] == "rich" ?
            (TextBoxBase)new RichTextBox { Dock = DockStyle.Fill } : new TextBox { Dock = DockStyle.Top };
        form.Controls.Add(field);
        var timer = new Timer { Interval = 400 };
        var keyboard = new Keyboard();
        int step = -4;
        form.Shown += delegate {
            keyboard.Configure(true);
            keyboard.Start();
            var layouts = new IntPtr[GetKeyboardLayoutList(0, null)];
            GetKeyboardLayoutList(layouts.Length, layouts);
            foreach (var layout in layouts)
                if ((layout.ToInt64() & 0x3ff) == 9)
                    ActivateKeyboardLayout(layout, 0);
            SetForegroundWindow(form.Handle);
            field.Focus();
            timer.Start();
        };
        timer.Tick += delegate {
            try
            {
                if (GetForegroundWindow() != form.Handle)
                    throw new Exception("Test window lost foreground");
                switch (step++)
                {
                    case -4:
                        field.Text = "До d j,otv после";
                        field.Select(3, 7);
                        PressShift();
                        break;
                    case -3: PressShift(); break;
                    case -2:
                        Check(field.Text, "До в общем после");
                        Press(new[] { (char)0x25 });
                        break;
                    case -1:
                        field.Clear();
                        SetEnglish();
                        break;
                    case 0: CheckLayout("EN"); Press("GHBDTN"); break;
                    case 1: Check(field.Text, "ghbdtn"); CheckLayout("EN"); PressShift(); break;
                    case 2: PressShift(); break;
                    case 3: Check(field.Text, "привет"); CheckLayout("RU"); PressShift(); break;
                    case 4: PressShift(); break;
                    case 5: Check(field.Text, "ghbdtn"); CheckLayout("EN"); PressShift(); break;
                    case 6: break;
                    case 7: Check(field.Text, "ghbdtn"); CheckLayout("EN"); Press(" GHBDTN"); break;
                    case 8: Check(field.Text, "ghbdtn привет"); CheckLayout("RU"); Press("BR"); break;
                    case 9: Check(field.Text, "ghbdtn приветик"); PressShift(); break;
                    case 10: PressShift(); break;
                    case 11: Check(field.Text, "ghbdtn ghbdtnbr"); CheckLayout("EN"); PressShift(); break;
                    case 12: PressShift(); break;
                    case 13: Check(field.Text, "ghbdtn приветик"); CheckLayout("RU"); Press(" HELLO"); break;
                    case 14: Check(field.Text, "ghbdtn приветик hello"); CheckLayout("EN"); Press(" RKFDBFNEHF "); break;
                    case 15: Check(field.Text, "ghbdtn приветик hello клавиатура "); CheckLayout("RU"); break;
                    case 16:
                        var en = new WordModel("en");
                        var uk = new WordModel("uk");
                        var russianModel = new WordModel("ru");
                        if (!russianModel.IsFrequent("Она") || !russianModel.IsFrequent("ТАк") ||
                            en.CanStartWord("Jyf") || !en.Favors("yfcnhfbdftncz", "настраивается", russianModel, false))
                            throw new Exception("Question after version number");
                        if (!en.Favors("Gbitn", "Пишет", russianModel, false, true) ||
                            en.Favors("Gbitn", "Пишет", russianModel, true, true) ||
                            !russianModel.CanStartWord("ошиб") ||
                            !en.Favors("jib,rf", "ошибка", russianModel, false, true))
                            throw new Exception("First word or punctuation regression");
                        if (!en.Favors("ghbdsn", "привіт", uk, true) || !uk.Favors("руддщ", "hello", en, true) ||
                            !uk.Favors("лунищфкв", "keyboard", en, false) || en.Favors("hello", "руддщ", uk, false))
                            throw new Exception("Ukrainian bidirectional dictionary checks failed");
                        Press(new[] { (char)0x25 });
                        break;
                    case 17:
                        field.Text = "one ghbdtn two";
                        field.SelectionStart = 7;
                        PressShift();
                        break;
                    case 18: PressShift(); break;
                    case 19: Check(field.Text, "one привет two"); CheckLayout("RU"); PressShift(); break;
                    case 20: PressShift(); break;
                    case 21:
                        Check(field.Text, "one ghbdtn two");
                        field.Text = "ghbdtn two";
                        field.SelectionStart = 0;
                        PressShift();
                        break;
                    case 22: PressShift(); break;
                    case 23:
                        Check(field.Text, "привет two");
                        Press(new[] { (char)0x25 });
                        break;
                    case 24:
                        field.Text = "outside " + String.Join(" ", new string[30]).Replace(" ", "ghbdtn ") + "ghbdtn end";
                        field.Select(8, field.Text.Length - 12);
                        PressShift();
                        break;
                    case 25: PressShift(); break;
                    case 26:
                        Check(field.Text, "outside " + String.Join(" ", new string[30]).Replace(" ", "привет ") + "привет end");
                        Press(new[] { (char)0x25 });
                        break;
                    case 27:
                        field.Clear();
                        SetEnglish();
                        Press("D ");
                        break;
                    case 28:
                        Check(field.Text, "d ");
                        Press(" YJ ");
                        break;
                    case 29:
                        Check(field.Text, "d  но ");
                        Press(new[] { (char)0x25 });
                        break;
                    case 30:
                        field.Clear();
                        SetEnglish();
                        break;
                    case 31: Press("VYT "); break;
                    case 32:
                        Check(field.Text, "мне ");
                        CheckLayout("RU");
                        Press(new[] { (char)0x25 });
                        break;
                    case 33: field.Clear(); SetEnglish(); break;
                    case 34: Press("Z "); break;
                    case 35: Check(field.Text, "z "); Press("PFITK "); break;
                    case 36:
                        Check(field.Text, "я зашел ");
                        CheckLayout("RU");
                        Press(new[] { (char)0x25 });
                        break;
                    case 37: field.Clear(); SetEnglish(); break;
                    case 38: Press("VS "); break;
                    case 39: Check(field.Text, "vs "); Press("NFV "); break;
                    case 40:
                        Check(field.Text, "мы там ");
                        CheckLayout("RU");
                        Press(new[] { (char)0x25 });
                        break;
                    case 41:
                        field.Text="abc 3d";
                        field.SelectionStart=6;
                        PressShift();
                        break;
                    case 42: PressShift(); break;
                    case 43:
                        Check(field.Text,"abc 3в");
                        field.Select(5,1);
                        PressShift();
                        break;
                    case 44: PressShift(); break;
                    case 45:
                        Check(field.Text,"abc 3d");
                        field.Select(5,0);
                        PressShift();
                        break;
                    case 46: PressShift(); break;
                    case 47:
                        Check(field.Text,"abc 3в");
                        File.WriteAllText(args[0], "PASS: cold selected phrase, selection longer than 64 characters, unchanged outside text, whole words, repeated double Shift, protected first word and conjunction.");
                        form.Close();
                        break;
                }
            }
            catch (Exception error)
            {
                File.WriteAllText(args[0], "FAIL step " + step + ": " + error.Message + " / " + keyboard.Status);
                form.Close();
            }
        };
        Application.Run(form);
        timer.Dispose();
        keyboard.Dispose();
    }

    private static void CheckLearning(string path)
    {
        var model = new Personal();
        model.Load(path,"test");
        model.Auto = 2;
        model.Cancel("Gbitn");
        if (model.Blocks("Gbitn", false)) throw new Exception("Learned too early");
        model.Cancel("Gbitn");
        model.Exclude("KorKEYB");
        model.AddApp("Example.exe");
        model.Save();
        Directory.Move(path, path + "-moved");
        path += "-moved";
        var saved = new Personal();
        saved.Load(path,"test");
        if (saved.Auto != 2 || saved.Undone != 2 || !saved.Blocks("Gbitn", false) ||
            saved.Blocks("gbitn", false) || !saved.Blocks("KorKE", true) ||
            saved.Blocks("korkeyb", false) || !saved.Apps.Contains("example.exe"))
            throw new Exception("Personal dictionary persistence");
    }

    private static void SetEnglish()
    {
        var layouts = new IntPtr[GetKeyboardLayoutList(0, null)];
        GetKeyboardLayoutList(layouts.Length, layouts);
        foreach (var layout in layouts)
            if ((layout.ToInt64() & 0x3ff) == 9)
                ActivateKeyboardLayout(layout, 0);
    }

    private static void Check(string actual, string expected)
    {
        if (actual != expected)
            throw new Exception("Expected [" + expected + "], got [" + actual + "]");
    }
    private static void CheckLayout(string expected) { Check(Keyboard.ActiveLayout, expected); }
    private static void PressShift() { Press(new[] { (char)0xa0 }); }
    private static void Press(System.Collections.Generic.IEnumerable<char> keys)
    {
        foreach (char key in keys)
        {
            var batch = new[] { new Input { Type = 1, Key = key }, new Input { Type = 1, Key = key, Flags = 2 } };
            if (SendInput(2, batch, 40) != 2)
                throw new Exception("SendInput failed");
        }
    }
}
