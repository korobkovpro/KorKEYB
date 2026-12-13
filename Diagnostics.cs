using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class Diagnostics : Form
{
    readonly Personal data;
    readonly float scale;
    readonly Panel[] pages = new Panel[3];
    readonly Button[] tabs = new Button[3];
    readonly Button[] ranges = new Button[4];
    readonly Label[] values = new Label[4];
    readonly Color panel = Color.FromArgb(42,48,58), accent = Color.FromArgb(151,204,255),
        muted = Color.FromArgb(187,198,213), blue = Color.FromArgb(36,88,144);
    readonly Timer timer = new Timer { Interval = 750 };
    int page, range = 3, revision;
    DateTime day;
    Label status, periodText, autoText, manualText, info, emptyHistory, emptyWords, learned;
    Panel autoBar, manualBar;
    DataGridView history, words;
    TextBox search, input;

    int U(int n) { return (int)Math.Round(n*scale, MidpointRounding.AwayFromZero); }
    Rectangle Box(int x,int y,int w,int h) { return Rectangle.FromLTRB(U(x),U(y),U(x+w),U(y+h)); }
    Font Face(int size, bool bold = false) {
        return new Font("Segoe UI", size*scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }
    Label Caption(Control parent, string text, int x,int y,int w,int h,int size,Color color,bool bold=false)
    {
        var label = new Label { Bounds=Box(x,y,w,h), Font=Face(size,bold), ForeColor=color, Text=text,
            TextAlign=ContentAlignment.MiddleLeft, UseMnemonic=false, AutoEllipsis=true };
        parent.Controls.Add(label);
        return label;
    }
    Button ActionButton(Control parent,string text,int x,int y,int w,int h,Action action,bool primary=false)
    {
        var button = new Button { Text=text, Bounds=Box(x,y,w,h), FlatStyle=FlatStyle.Flat,
            ForeColor=primary ? BackColor : ForeColor, BackColor=primary ? accent : Color.FromArgb(52,59,71),
            UseVisualStyleBackColor=false };
        button.FlatAppearance.BorderSize=0;
        button.FlatAppearance.MouseOverBackColor=primary ? Color.FromArgb(183,218,255) : Color.FromArgb(63,85,111);
        button.Click += delegate { action(); };
        parent.Controls.Add(button);
        return button;
    }
    TextBox Field(Control parent,string name,int x,int y,int width)
    {
        var frame = new Panel { Bounds=Box(x,y,width,34), BackColor=panel };
        var text = new TextBox { AccessibleName=name, BorderStyle=BorderStyle.None, BackColor=panel,
            ForeColor=ForeColor, Font=Font, MaxLength=64, Width=U(width-18), Left=U(9) };
        text.Top=(frame.Height-text.PreferredHeight)/2;
        frame.Controls.Add(text); parent.Controls.Add(frame);
        return text;
    }
    DataGridView Grid(Control parent,int y,int h,string[] headings,int[] widths)
    {
        var grid = new DataGridView {
            Bounds=Box(0,y,728,h), BackgroundColor=panel, BorderStyle=BorderStyle.None, ReadOnly=true,
            RowHeadersVisible=false, AllowUserToAddRows=false, AllowUserToDeleteRows=false,
            AllowUserToResizeRows=false, AllowUserToResizeColumns=false, MultiSelect=false,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight=U(35), EnableHeadersVisualStyles=false, ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,
            CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal, GridColor=BackColor,
            ScrollBars=ScrollBars.Vertical };
        grid.RowTemplate.Height=U(38);
        grid.DefaultCellStyle=new DataGridViewCellStyle { BackColor=panel, ForeColor=ForeColor,
            SelectionBackColor=Color.FromArgb(45,66,89), SelectionForeColor=Color.White,
            Padding=new Padding(U(6),0,U(3),0), Font=Face(13) };
        grid.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle { BackColor=Color.FromArgb(54,61,73),
            ForeColor=muted, Font=Face(12,true), Padding=new Padding(U(6),0,0,0), SelectionBackColor=panel };
        for(int i=0;i<headings.Length;i++) {
            DataGridViewColumn col = i==headings.Length-1 ?
                (DataGridViewColumn)new DataGridViewButtonColumn { FlatStyle=FlatStyle.Flat } : new DataGridViewTextBoxColumn();
            col.HeaderText=headings[i]; col.FillWeight=widths[i]; col.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(col);
        }
        var style=grid.Columns[headings.Length-1].DefaultCellStyle;
        style.ForeColor=style.SelectionForeColor=accent;
        style.BackColor=style.SelectionBackColor=Color.FromArgb(32,53,76);
        style.Padding=new Padding(U(3),U(4),U(3),U(4));
        parent.Controls.Add(grid);
        return grid;
    }

    public Diagnostics(Personal model,float factor)
    {
        data=model;
        var work=Screen.FromPoint(Cursor.Position).WorkingArea;
        scale=Math.Min(factor,Math.Min((work.Width-24)/776f,(work.Height-64)/508f));
        Text="KorKEYB · Словарь и диагностика"; AutoScaleMode=AutoScaleMode.None;
        Font=Face(14); BackColor=Color.FromArgb(31,34,40); ForeColor=Color.FromArgb(242,244,248);
        FormBorderStyle=FormBorderStyle.FixedDialog; ShowInTaskbar=false; MaximizeBox=MinimizeBox=false;
        StartPosition=FormStartPosition.CenterParent; ClientSize=new Size(U(776),U(508));
        KeyPreview=true; KeyDown+=delegate(object s,KeyEventArgs e){if(e.KeyCode==Keys.Escape) Close();};
        string[] names={"Статистика","История исправлений","Словарь и обучение"};
        for(int i=0;i<3;i++) {
            int n=i;
            tabs[i]=ActionButton(this,names[i],24+246*i,20,236,38,delegate{OpenPage(n);});
            pages[i]=new Panel { Bounds=Box(24,76,728,390) };
            Controls.Add(pages[i]);
        }
        status=Caption(this,"",24,468,728,26,12,muted);
        BuildSummary(); BuildHistory(); BuildDictionary();
        OpenPage(0);
        timer.Tick+=delegate {
            if(revision!=data.Revision || day!=DateTime.Today) OpenPage(page);
            else if(data.Error.Length>0) Notice(data.Error);
            else if(status.ForeColor==Color.Wheat) OpenPage(page);
        };
        timer.Start();
    }
    protected override void Dispose(bool disposing) { if(disposing) timer.Dispose(); base.Dispose(disposing); }
    void Notice(string text)
    {
        status.Text=data.Error.Length>0 ? data.Error : text;
        status.ForeColor=data.Error.Length>0 ? Color.Wheat : muted;
    }
    void OpenPage(int index)
    {
        page=index; revision=data.Revision; day=DateTime.Today;
        for(int i=0;i<3;i++) {
            tabs[i].BackColor=i==page ? blue : panel;
            pages[i].Visible=i==page;
        }
        AcceptButton=null;
        if(page==0) Summary();
        if(page==1) ShowHistory();
        if(page==2) ShowWords();
    }
    void BuildSummary()
    {
        Panel p=pages[0];
        string[] periods={"Сегодня","7 дней","30 дней","Всё время"};
        for(int i=0;i<4;i++) {
            int n=i;
            ranges[i]=ActionButton(p,periods[i],i*111,0,104,32,delegate {range=n;Summary();});
        }
        periodText=Caption(p,"",445,0,283,32,13,muted);
        periodText.TextAlign=ContentAlignment.MiddleRight;
        string[] labels={"Автоматически","Вручную","Отмены авто","Доля отмен"};
        for(int i=0;i<4;i++) {
            var card=new Panel { Bounds=Box(i*185,54,173,104), BackColor=panel };
            p.Controls.Add(card);
            Caption(card,labels[i],13,10,151,25,13,muted);
            values[i]=Caption(card,"",13,38,154,54,29,i==0 ? accent : ForeColor,true);
        }
        Caption(p,"Способ исправления",0,177,500,30,16,ForeColor,true);
        autoBar=new Panel {BackColor=accent}; manualBar=new Panel {BackColor=Color.FromArgb(126,205,179)};
        p.Controls.AddRange(new Control[]{autoBar,manualBar});
        autoText=Caption(p,"",0,236,354,26,14,accent);
        manualText=Caption(p,"",370,236,358,26,14,manualBar.BackColor);
        manualText.TextAlign=ContentAlignment.MiddleRight;
        learned=Caption(p,"",0,283,728,32,14,ForeColor);
        info=Caption(p,"",0,322,728,58,13,muted);
    }
    void Summary()
    {
        int count=new[]{1,7,30,0}[range];
        for(int i=0;i<4;i++) ranges[i].BackColor=i==range ? blue : panel;
        var t=data.Period(count,day);
        periodText.Text=count==0 ? "Включая предыдущие версии" :
            (count==1 ? "" : day.AddDays(1-count).ToString("dd.MM.yyyy")+" — ")+day.ToString("dd.MM.yyyy");
        values[0].Text=t.Automatic.ToString("N0"); values[1].Text=t.Manual.ToString("N0");
        values[2].Text=t.Undone.ToString("N0");
        values[3].Text=t.Automatic==0 ? "—" : (100.0*t.Undone/t.Automatic).ToString("0.#")+" %";
        long total=t.Automatic+t.Manual;
        int width=total==0 ? 0 : (int)Math.Round(U(728)*(double)t.Automatic/total);
        autoBar.Bounds=new Rectangle(0,U(218),width,U(9));
        manualBar.Bounds=new Rectangle(width,U(218),total==0 ? 0 : U(728)-width,U(9));
        autoText.Text="Автоматически   "+t.Automatic;
        manualText.Text="Вручную   "+t.Manual;
        learned.Text="Сработали исключения слов   "+t.Protected+"       •       Сейчас выучено слов   "+data.Words.Count(x=>x.Value==2);
        info.Text="Доля отмен показывает, сколько автоисправлений вы отменили двойным Shift.\nОтмена учитывается в день исходного исправления.";
        Notice("По дням учитываются только исправления начиная с версии 1.2.0.");
    }
    void BuildHistory()
    {
        var p=pages[1];
        Caption(p,"Последние 500 исправлений отдельных слов",0,0,535,34,15,ForeColor,true);
        ActionButton(p,"Очистить историю",556,0,172,34,delegate {
            if(data.History.Count==0 || MessageBox.Show(this,
                "Удалить историю слов? Статистика и словарь сохранятся.",Text,
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            data.ClearHistory(); OpenPage(1);
        });
        history=Grid(p,48,338,new[]{"Дата и время","Введено","Исправлено","Способ","Отмена","Действие"},
            new[]{126,136,136,91,72,146});
        emptyHistory=Caption(p,"Здесь появятся новые исправления отдельных слов.",0,156,728,64,15,muted);
        emptyHistory.TextAlign=ContentAlignment.MiddleCenter; emptyHistory.BackColor=panel; emptyHistory.BringToFront();
        history.CellContentClick+=delegate(object sender,DataGridViewCellEventArgs e) {
            if(e.RowIndex<0 || e.ColumnIndex!=5) return;
            var item=(Correction)history.Rows[e.RowIndex].Tag;
            if (data.Blocks(item.Original,false)) return;
            data.Exclude(item.Original);
            revision=data.Revision;
            foreach(DataGridViewRow row in history.Rows)
                if (((Correction)row.Tag).Original==item.Original) row.Cells[5].Value="В словаре";
            Notice("«"+item.Original+"» добавлено в исключения с учётом регистра.");
        };
    }
    void ShowHistory()
    {
        history.Rows.Clear();
        foreach(var item in data.History.OrderByDescending(x=>x.Time)) {
            var date=DateTime.ParseExact(item.Time,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
            int index=history.Rows.Add(date.ToString("dd.MM  HH:mm:ss"),item.Original,item.Result,
                item.Automatic ? "Авто" : "Вручную",item.Undone ? "Да" : "—",
                data.Blocks(item.Original,false) ? "В словаре" : "В исключения");
            history.Rows[index].Tag=item;
            history.Rows[index].Cells[0].ToolTipText=item.Time;
        }
        history.ClearSelection();
        history.Visible=data.History.Count!=0;
        emptyHistory.Visible=data.History.Count==0;
        Notice("Кнопка сохраняет слово из столбца «Введено». История хранится в Data и может синхронизироваться.");
    }

    void BuildDictionary()
    {
        var p=pages[2];
        Caption(p,"Поиск по словарю",0,0,253,23,13,muted);
        Caption(p,"Слово с учётом регистра или имя программы (.exe)",275,0,453,23,13,muted);
        search=Field(p,"Поиск",0,27,253);
        input=Field(p,"Новое исключение",275,27,324);
        search.TextChanged+=delegate{ShowWords();};
        Action add=delegate {
            string value=input.Text.Trim();
            if(value.Length==0 || !value.Any(Char.IsLetter) || value.Any(Char.IsWhiteSpace) || value.Any(Char.IsControl)){
                Notice("Введите одно слово без пробелов или имя программы с расширением .exe."); return;
            }
            if(value.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
                data.Apps.Add(value); data.Changed(); data.Save();
            } else data.Exclude(value);
            input.Clear(); search.Clear(); OpenPage(2); input.Focus();
            Notice("«"+value+"» добавлено в исключения.");
        };
        ActionButton(p,"Добавить",611,27,117,34,add,true);
        input.KeyDown+=delegate(object s,KeyEventArgs e){ if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;add();} };
        words=Grid(p,77,309,new[]{"Слово или программа","Источник","Отмены","Действие"},new[]{256,212,95,133});
        emptyWords=Caption(p,"В словаре пока нет исключений.",0,184,728,60,15,muted);
        emptyWords.TextAlign=ContentAlignment.MiddleCenter;emptyWords.BackColor=panel;emptyWords.BringToFront();
        words.CellContentClick+=delegate(object sender,DataGridViewCellEventArgs e) {
            if(e.RowIndex<0 || e.ColumnIndex!=3)return;
            var row=words.Rows[e.RowIndex];
            string key=(string)row.Cells[0].Value;
            if(MessageBox.Show(this,"Удалить «"+key+"» из списка?",Text,MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            data.Forget(key,row.Tag!=null); OpenPage(2);
        };
    }
    void ShowWords()
    {
        words.Rows.Clear();
        string filter=search.Text.Trim();
        foreach(var entry in data.Words.OrderBy(x=>x.Key)) {
            if(entry.Key.IndexOf(filter,StringComparison.OrdinalIgnoreCase)<0)continue;
            int n; data.Cancellations.TryGetValue(entry.Key,out n);
            words.Rows.Add(entry.Key,entry.Value==3 ? "Вручную" : entry.Value==2 ? "Выучено" : "Обучение · 1 из 2",n,"Удалить");
        }
        foreach(var name in data.Apps.OrderBy(x=>x))
            if(name.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)
                words.Rows[words.Rows.Add(name,"Программа","—","Удалить")].Tag=true;
        words.ClearSelection();
        words.Visible=words.Rows.Count!=0;
        emptyWords.Visible=words.Rows.Count==0;
        emptyWords.Text=filter.Length==0 ? "В словаре пока нет исключений." : "Ничего не найдено.";
        Notice("После двух отмен слово становится исключением. В исключённых программах работает двойной Shift.");
    }
}
