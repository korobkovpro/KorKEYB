using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true, @"Local\KorKEYB", out first))
        {
            if (!first)
                return;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var settings = new SettingsWindow())
            {
                var handle = settings.Handle;
                Application.Run(new ApplicationContext(settings));
            }
        }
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

    public SettingsWindow()
    {
        Text = "KorKEYB";
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(43, 43, 43);
        ForeColor = Color.FromArgb(235, 235, 235);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        ClientSize = new Size(294, 133);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        KeyDown += (sender, args) => { if (args.KeyCode == Keys.Escape) Hide(); };

        Padding = new Padding(3);
        var content = new FlowLayoutPanel {
            Dock = DockStyle.Fill, BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(14, 8, 14, 8)
        };
        Controls.Add(content);
        var title = Caption("KorKEYB", 0, 7);
        title.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
        content.Controls.Add(title);
        content.Controls.Add(Caption("Активная пара", 0, 1));

        var close = new Button {
            Text = "×", AccessibleName = "Закрыть настройки", FlatStyle = FlatStyle.Flat,
            Location = new Point(ClientSize.Width - 39, 8), Size = new Size(29, 27),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        close.FlatAppearance.BorderSize = 0;
        close.FlatAppearance.MouseOverBackColor = Color.FromArgb(67, 67, 67);
        close.Click += (sender, args) => Hide();
        Controls.Add(close);
        close.BringToFront();

        var pair = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        ukrainian = new RadioButton { Text = "UA ↔ EN", AutoSize = true };
        russian = new RadioButton { Text = "RU ↔ EN", AutoSize = true, Margin = new Padding(18, 3, 3, 3) };
        pair.Controls.AddRange(new Control[] { ukrainian, russian });
        content.Controls.Add(pair);

        startup = new CheckBox { Text = "Автозагрузка с Windows", AutoSize = true };
        content.Controls.Add(startup);
        var checkSources = new Button {
            Text = "Проверить источники", AutoSize = true, FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 6, 0, 0)
        };
        checkSources.FlatAppearance.BorderSize = 0;
        checkSources.Click += (sender, args) => SourceUpdates.Show();
        content.Controls.Add(checkSources);
        status = Caption("", 7, 0);
        status.MaximumSize = new Size(260, 0);
        content.Controls.Add(status);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Настройки", null, (sender, args) => OpenSettings());
        menu.Items.Add("Проверить источники", null, (sender, args) => SourceUpdates.Show());
        menu.Items.Add("Выход", null, (sender, args) => { closing = true; Close(); });
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "KorKEYB", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (sender, args) => OpenSettings();
        layoutTimer = new System.Windows.Forms.Timer { Interval = 120 };
        layoutTimer.Tick += (sender, args) => UpdateLayoutIcon();
        UpdateLayoutIcon();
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

    private static Label Caption(string text, int top, int bottom)
    {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(0, top, 0, bottom) };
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
        ShowStatus(keyboard.Status);
    }

    private void ShowStatus(string message)
    {
        status.Text = message;
        status.Visible = message.Length != 0;
        ClientSize = new Size(ClientSize.Width, message.Length == 0 ? 174 : 182 + status.PreferredHeight);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (ClientSize.Width < 24 || ClientSize.Height < 24)
            return;
        using (var path = RoundedOutline(0, ClientSize.Width, ClientSize.Height))
        {
            var previous = Region;
            Region = new Region(path);
            if (previous != null)
                previous.Dispose();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedOutline(1, ClientSize.Width - 2, ClientSize.Height - 2))
        using (var pen = new Pen(Color.FromArgb(184, 184, 184)))
            e.Graphics.DrawPath(pen, path);
    }

    private static GraphicsPath RoundedOutline(int inset, int width, int height)
    {
        const int diameter = 22;
        var path = new GraphicsPath();
        path.AddArc(inset, inset, diameter, diameter, 180, 90);
        path.AddArc(inset + width - diameter, inset, diameter, diameter, 270, 90);
        path.AddArc(inset + width - diameter, inset + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(inset, inset + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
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
            ShowStatus(keyboard.Status);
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








