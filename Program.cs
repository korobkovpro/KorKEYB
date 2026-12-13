using System;
using System.Drawing;

using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    internal static bool Restart;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true, @"Local\KorKEYB", out first))
        {
            if (!first)
                return;

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var settings = new SettingsWindow())
            {
                var handle = settings.Handle;
                Application.Run(new ApplicationContext(settings));
            }
        }
        if (Restart) System.Diagnostics.Process.Start(Application.ExecutablePath, "--background");
    }
}

internal sealed class SettingsWindow : Form
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
    private readonly string startupCommand = "\"" + Application.ExecutablePath + "\" --background";
    private readonly Keyboard keyboard = new Keyboard();
    private readonly NotifyIcon tray;
    private readonly System.Windows.Forms.Timer layoutTimer;
    private Icon layoutIcon;
    private string shownLayout;
    private readonly Label status;
    private readonly RadioButton ukrainian;
    private readonly RadioButton russian;

    private readonly CheckBox startup;
    private bool closing;
    private bool settingsRequested;
    private bool restoring;

    private readonly float scale;
    public SettingsWindow()
    {
        Text = "KorKEYB";
        using (var desktop = Graphics.FromHwnd(IntPtr.Zero)) scale = desktop.DpiX / 96f;
        Font = new Font("Segoe UI", 14 * scale, GraphicsUnit.Pixel);
        ResizeRedraw = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(31, 34, 40);
        ForeColor = Color.FromArgb(242, 244, 248);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        ClientSize = new Size(U(350), U(312));
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        KeyDown += (sender, args) => { if (args.KeyCode == Keys.Escape) Hide(); };
        var title = new Label { Text = "KorKEYB", Font = new Font(Font.FontFamily, 20 * scale, FontStyle.Bold, GraphicsUnit.Pixel),
            Bounds = Box(17,12,250,29), TextAlign = ContentAlignment.MiddleLeft };
        var release = new Label {
            Text = "Версия " + SourceUpdates.Number + "   ·   " + SourceUpdates.ReleaseDate,
            Font = new Font(Font.FontFamily, 12 * scale, GraphicsUnit.Pixel),
            ForeColor = Color.FromArgb(174,187,204), Bounds = Box(18,41,260,19),
            TextAlign = ContentAlignment.MiddleLeft };
        var close = new Button { Text = "×", AccessibleName = "Закрыть настройки",
            Bounds = Box(298,18,32,32), Font = new Font(Font.FontFamily, 19 * scale, GraphicsUnit.Pixel) };
        Theme(close, false);
        close.Click += delegate { Hide(); };
        var caption = new Label { Text = "Пара языков", Bounds = Box(17,80,310,22),
            ForeColor = Color.FromArgb(201,211,225) };
        ukrainian = new RadioButton { Text = "UA ↔ EN", Bounds = Box(20,108,150,38) };
        russian = new RadioButton { Text = "RU ↔ EN", Bounds = Box(180,108,150,38) };
        foreach (var option in new[] { ukrainian, russian }) {
            option.Appearance = Appearance.Button;
            option.FlatStyle = FlatStyle.Flat;
            option.TextAlign = ContentAlignment.MiddleCenter;
            option.FlatAppearance.BorderSize = 0;
            option.BackColor = Color.FromArgb(48,53,63);
            option.FlatAppearance.CheckedBackColor = Color.FromArgb(36,88,144);
            option.FlatAppearance.MouseOverBackColor = Color.FromArgb(58,78,106);
            option.CheckedChanged += delegate {
                option.Text = (option.Checked ? "✓  " : "") + (option == russian ? "RU ↔ EN" : "UA ↔ EN");
            };
        }
        startup = new StartupCheck { Text = "Запускать вместе с Windows", Bounds = Box(20,158,310,32) };
        keyboard.Data.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data"));
        var personal = new Button { Text = "Словарь и диагностика", Bounds = Box(20,208,310,40) };
        Theme(personal, true);
        personal.Click += delegate { ShowData(); ApplySettings(); };
        var checkSources = new Button { Text = "Проверить обновления", Bounds = Box(20,258,310,40) };
        Theme(checkSources, false);
        checkSources.Click += delegate { CheckUpdates(true); };
        status = new Label { ForeColor = Color.FromArgb(255,201,135), UseMnemonic = false };
        Controls.AddRange(new Control[] { title, release, close, caption, ukrainian, russian, startup, personal, checkSources, status });
        ClientSize = new Size(U(350), U(318));

        var menu = new ContextMenuStrip();
        menu.Items.Add("Настройки", null, (sender, args) => OpenSettings());
        menu.Items.Add("Проверить обновления", null, (sender, args) => CheckUpdates(true));
        menu.Items.Add("Выход", null, (sender, args) => { closing = true; Close(); });
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "KorKEYB", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (sender, args) => OpenSettings();
        layoutTimer = new System.Windows.Forms.Timer { Interval = 120 };
        layoutTimer.Tick += (sender, args) => UpdateLayoutIcon();
        UpdateLayoutIcon();
        layoutTimer.Tick += delegate {
            string old = keyboard.Data.Error;
            keyboard.Data.Save(true);
            if (old != keyboard.Data.Error) ApplySettings();
        };
        bool startupCheck = true;
        layoutTimer.Tick += delegate {
            if (startupCheck) { startupCheck = false; CheckUpdates(false); }
        };
        layoutTimer.Start();

        string[] saved = File.Exists(settingsPath) ? File.ReadAllLines(settingsPath) : new string[0];
        russian.Checked = saved.Contains("pair=RU");
        ukrainian.Checked = !russian.Checked;
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            startup.Checked = key != null && String.Equals(key.GetValue("KorKEYB") as string, startupCommand, StringComparison.OrdinalIgnoreCase);

        ApplySettings();
        russian.CheckedChanged += (sender, args) => SaveSettings();
        startup.CheckedChanged += (sender, args) => SaveStartup();
    }

    private sealed class StartupCheck : CheckBox
    {
        public StartupCheck() { FlatStyle = FlatStyle.Flat; DoubleBuffered = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            int side = Height / 2;
            int y = (Height - side) / 2;
            var box = new Rectangle(0, y, side, side);
            var accent = Color.FromArgb(151,204,255);
            e.Graphics.Clear(BackColor);
            if (Checked) {
                using (var brush = new SolidBrush(accent)) e.Graphics.FillRectangle(brush, box);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var pen = new Pen(BackColor, side / 8f))
                    e.Graphics.DrawLines(pen, new [] { new PointF(side*.19f,y+side*.48f),
                        new PointF(side*.41f,y+side*.7f), new PointF(side*.79f,y+side*.26f) });
            } else ControlPaint.DrawBorder(e.Graphics, box, Color.FromArgb(159,175,195), ButtonBorderStyle.Solid);
            var text = Rectangle.FromLTRB(side + side/2, 0, Width, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, text, ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, text, ForeColor, BackColor);
        }
    }

    private int U(int value) { return (int)Math.Round(value * scale, MidpointRounding.AwayFromZero); }
    private Rectangle Box(int x, int y, int w, int h) { return Rectangle.FromLTRB(U(x), U(y), U(x + w), U(y + h)); }
    private static void Theme(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.FlatAppearance.BorderSize = 0;
        button.ForeColor = primary ? Color.FromArgb(12,32,53) : Color.White;
        button.BackColor = primary ? Color.FromArgb(151,204,255) : Color.FromArgb(49,54,64);
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(179,218,255) : Color.FromArgb(65,73,88);
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(124,184,245) : Color.FromArgb(52,69,89);
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        keyboard.Start();
        ApplySettings();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        keyboard.Dispose();
        base.OnHandleDestroyed(e);
    }

    protected override void SetVisibleCore(bool value)
    {
        base.SetVisibleCore(value && settingsRequested);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!closing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && tray != null)
        {
            layoutTimer.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            if (layoutIcon != null)
                layoutIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private void UpdateLayoutIcon()
    {
        string layout = Keyboard.ActiveLayout;
        if (layout == null || layout == shownLayout)
            return;

        Color color = layout == "UA" ? Color.Yellow :
            layout == "EN" ? Color.FromArgb(89, 158, 255) : Color.White;
        var size = SystemInformation.SmallIconSize;
        using (var bitmap = new Bitmap(size.Width, size.Height))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Black);
            DrawLayoutLabel(graphics, layout, color, size);

            IntPtr handle = bitmap.GetHicon();
            try
            {
                var next = (Icon)Icon.FromHandle(handle).Clone();
                tray.Icon = next;
                if (layoutIcon != null)
                    layoutIcon.Dispose();
                layoutIcon = next;
                shownLayout = layout;
                tray.Text = "KorKEYB · " + layout;
            }
            finally
            {
                DestroyIcon(handle);
            }
        }
    }

    private static void DrawLayoutLabel(Graphics graphics, string layout, Color color, Size size)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPadding |
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        for (int pixels = size.Height - 1; pixels > 0; pixels--)
        {
            using (var font = new Font("Arial Narrow", pixels, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var measured = TextRenderer.MeasureText(graphics, layout, font, Size.Empty, TextFormatFlags.NoPadding);
                if (measured.Width > size.Width || measured.Height > size.Height)
                    continue;
                TextRenderer.DrawText(graphics, layout, font, new Rectangle(Point.Empty, size), color, flags);
                return;
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private void ShowData()
    {
        var data = keyboard.Data;
        using (var dialog = new Form { Text = "KorKEYB · Словарь и диагностика", Font = Font,
            BackColor = BackColor, ForeColor = ForeColor, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(510, 450), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false })
        {
            var summary = new Label { Location = new Point(18,16), Size = new Size(478,88) };
            var hint = new Label { Location = new Point(18,109), Size = new Size(478,52),
                Text = "Регистр важен. После двух отмен двойным Shift слово попадает в исключения. Для программы укажите имя файла .exe." };
            var input = new TextBox { Location = new Point(18,166), Width = 342, MaxLength = 64,
                AccessibleName = "Слово или имя программы" };
            var add = new Button { Text = "Добавить", Location = new Point(370,162), Size = new Size(122,32), FlatStyle = FlatStyle.Flat };
            var list = new ListView { Location = new Point(18,206), Size = new Size(474,184),
                View = View.Details, FullRowSelect = true, HideSelection = false,
                BackColor = Color.FromArgb(32,32,32), ForeColor = ForeColor, BorderStyle = BorderStyle.None };
            list.Columns.Add("Исключение", 262); list.Columns.Add("Источник", 184);
            var remove = new Button { Text = "Удалить", Location = new Point(370,400), Size = new Size(122,32), FlatStyle = FlatStyle.Flat };
            var message = new Label { Location = new Point(18,398), Size = new Size(342,48), ForeColor = Color.Wheat };
            Theme(add, true); Theme(remove, false);
            input.BackColor = Color.FromArgb(49,54,64);
            input.ForeColor = Color.White;
            dialog.Controls.AddRange(new Control[] {summary,hint,input,add,list,remove,message});
            Action refresh = delegate {
                data.Save();
                summary.Text = String.Format("Автоисправления   {0}       Вручную   {1}\nОтменено автоматических   {2}  ({3:P1})\nСработали исключения слов   {4}       Выучено   {5}",
                    data.Auto, data.Manual, data.Undone, data.Auto == 0 ? 0 : (double)data.Undone/data.Auto,
                    data.Protected, data.Words.Count(x => x.Value == 2));
                list.Items.Clear();
                foreach (var entry in data.Words.OrderBy(x => x.Key))
                    list.Items.Add(new ListViewItem(new [] {entry.Key, entry.Value == 3 ? "Добавлено вручную" : entry.Value == 2 ? "Выучено" : "1 отмена из 2"}));
                foreach (var app in data.Apps.OrderBy(x => x))
                    list.Items.Add(new ListViewItem(new [] {app, "Программа"}) { Tag = true });
                message.Text = data.Error;
                remove.Enabled = false;
            };
            list.SelectedIndexChanged += delegate { remove.Enabled = list.SelectedItems.Count > 0; };
            add.Click += delegate {
                string value = input.Text.Trim();
                if (value.Length == 0 || value.Any(Char.IsWhiteSpace) || !value.Any(Char.IsLetter)) {
                    message.Text = "Введите одно слово без пробелов."; return;
                }
                if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) data.Apps.Add(value);
                else data.Words[value] = 3;
                data.Dirty = true; input.Clear(); refresh(); input.Focus();
            };
            remove.Click += delegate {
                foreach (ListViewItem item in list.SelectedItems) {
                    if (item.Tag != null) data.Apps.Remove(item.Text);
                    else data.Words.Remove(item.Text);
                }
                data.Dirty = true; refresh();
            };
            refresh();
            float factor = scale;
            dialog.Scale(new SizeF(factor, factor));
            list.Columns[0].Width = U(262); list.Columns[1].Width = U(184);
            dialog.AcceptButton = add;
            keyboard.EditingDictionary = true;
            try { dialog.ShowDialog(this); }
            finally { keyboard.EditingDictionary = false; }
        }
    }

    private void CheckUpdates(bool manual)
    {
        SourceUpdates.Check(manual, delegate {
            keyboard.Data.Save();
            return !closing && !keyboard.Data.Dirty && keyboard.Data.Error.Length == 0;
        }, delegate { Program.Restart = true; closing = true; Close(); });
    }

    private void OpenSettings()
    {
        settingsRequested = true;
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        ApplySettings();
    }

    private void ApplySettings()
    {
        keyboard.Configure(russian.Checked);
        ShowStatus(keyboard.Data.Error.Length == 0 ? keyboard.Status : keyboard.Data.Error);
    }

    private void ShowStatus(string message)
    {
        status.Text = message;
        status.Visible = message.Length != 0;
        int height = TextRenderer.MeasureText(message, Font, new Size(U(308), 1000), TextFormatFlags.WordBreak).Height + U(6);
        status.Bounds = new Rectangle(U(20), U(310), U(310), height);
        ClientSize = new Size(U(350), message.Length == 0 ? U(318) : U(330) + height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Color.FromArgb(79, 88, 102), ButtonBorderStyle.Solid);
        using (var line = new Pen(Color.FromArgb(56, 63, 74)))
            e.Graphics.DrawLine(line, U(20), U(70), U(330) - 1, U(70));
    }

    private void SaveSettings()
    {
        if (restoring)
            return;

        try
        {
            var temporary = settingsPath + ".tmp";
            File.WriteAllLines(temporary, new[] {
                russian.Checked ? "pair=RU" : "pair=UA",
            });
            if (File.Exists(settingsPath))
                File.Replace(temporary, settingsPath, null);
            else
                File.Move(temporary, settingsPath);
            ApplySettings();
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException)) throw;
            restoring = true;
            russian.Checked = keyboard.Russian;
            ukrainian.Checked = !keyboard.Russian;
            restoring = false;
            ShowStatus("Не удалось сохранить настройки рядом с приложением.");
        }
    }

    private void SaveStartup()
    {
        if (restoring)
            return;

        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (startup.Checked)
                    key.SetValue("KorKEYB", startupCommand);
                else
                    key.DeleteValue("KorKEYB", false);
            }
            ShowStatus(keyboard.Data.Error.Length == 0 ? keyboard.Status : keyboard.Data.Error);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException)) throw;
            restoring = true;
            startup.Checked = !startup.Checked;
            restoring = false;
            ShowStatus("Не удалось изменить автозагрузку Windows.");
        }
    }
}
