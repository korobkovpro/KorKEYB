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
    Panel autoBar, manualBar, skipped;
    DataGridView reasons;
    DataGridView history, words;
    TextBox search;
    readonly Button[] filters = new Button[6];
    int filterIndex;
    Button editRule, confirmRule, blockRule, deleteRule;
    Label matched, contextStats;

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
            DataGridViewColumn col = parent==pages[1] && i==headings.Length-1 ?
                (DataGridViewColumn)new DataGridViewButtonColumn { FlatStyle=FlatStyle.Flat } : new DataGridViewTextBoxColumn();
            col.HeaderText=headings[i]; col.FillWeight=widths[i]; col.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(col);
        }
        if(parent==pages[1]) {
        var style=grid.Columns[headings.Length-1].DefaultCellStyle;
        style.ForeColor=style.SelectionForeColor=accent;
        style.BackColor=style.SelectionBackColor=Color.FromArgb(32,53,76);
        style.Padding=new Padding(U(3),U(4),U(3),U(4));
        }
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
        string[] names={"Статистика","История исправлений","Персональный словарь"};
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
        Caption(p,"Способ исправления",0,177,420,30,16,ForeColor,true);
        ActionButton(p,"Причины пропусков",512,173,216,34,delegate {
            skipped.Visible=true;
            skipped.BringToFront();
            ShowSkips();
        });
        autoBar=new Panel {BackColor=accent}; manualBar=new Panel {BackColor=Color.FromArgb(126,205,179)};
        p.Controls.AddRange(new Control[]{autoBar,manualBar});
        autoText=Caption(p,"",0,236,354,26,14,accent);
        manualText=Caption(p,"",370,236,358,26,14,manualBar.BackColor);
        manualText.TextAlign=ContentAlignment.MiddleRight;
        learned=Caption(p,"",0,283,728,32,14,ForeColor);
        info=Caption(p,"",0,322,728,58,13,muted);
        skipped=new Panel {Bounds=Box(0,0,728,390), Visible=false, BackColor=BackColor};
        p.Controls.Add(skipped);
        Caption(skipped,"Диагностика ввода",0,0,490,34,17,ForeColor,true);
        ActionButton(skipped,"К статистике",566,0,162,34,delegate { skipped.Visible=false; Summary(); });
        contextStats=Caption(skipped,"",0,40,728,30,14,muted);
        reasons=Grid(skipped,82,300,new[]{"Причина пропуска","Случаев","Последний раз"},new[]{458,106,164});
    }
    void ShowSkips()
    {
        contextStats.Text="За запуск   •   Восстановлено слов   "+data.RecoveredWords+
             "   •   Символов при смене раскладки   "+data.FastKeys;
        reasons.Rows.Clear();
        foreach(var key in data.Skips.Keys.OrderByDescending(k=>data.LastSkip[k]))
            reasons.Rows.Add(key,data.Skips[key],data.LastSkip[key].ToString("dd.MM  HH:mm:ss"));
        if(data.Skips.Count==0) reasons.Rows.Add("Пропусков пока нет","—","—");
        reasons.ClearSelection();
        Notice("В диагностике пропусков сохраняются только причины, время и количество. Текст не записывается.");
    }
    void Summary()
    {
        if(skipped.Visible) { ShowSkips(); return; }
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
        learned.Text="Сработали исключения   "+t.Protected+"       •       Выучено исключений   "+data.Words.Count(x=>x.Value==2)+"       •       Закреплено правил   "+data.Rules.Count(x=>x.Value.Confirmed);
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
        string[] names={"Все","Автоматические","Ручные","Исключения","На обучении","Выучено"};
        int[] widths={56,161,92,132,134,113};
        int x=0;
        for(int i=0;i<names.Length;i++) {
            int n=i;
            filters[i]=ActionButton(p,names[i],x,0,widths[i],32,delegate{filterIndex=n;ShowWords();});
            x+=widths[i]+8;
        }
        Caption(p,"Поиск",0,43,54,34,13,muted);
        search=Field(p,"Поиск по исходному слову и замене",55,43,373);
        search.TextChanged+=delegate{ShowWords();};
        matched=Caption(p,"",441,43,140,34,13,muted);
        ActionButton(p,"+ Добавить",590,43,138,34,delegate{Edit(null,false);},true);
        words=Grid(p,89,247,new[]{"Введено","Заменить на","Источник","Состояние","Применено","Отмены"},
            new[]{138,134,119,131,108,81});
        words.RowTemplate.Height=(U(247)-U(35))/6;
        words.SelectionChanged+=delegate{EnableActions();};
        words.CellDoubleClick+=delegate(object s, DataGridViewCellEventArgs e){if(e.RowIndex>=0)EditSelected();};
        emptyWords=Caption(p,"",0,169,728,70,15,muted);
        emptyWords.TextAlign=ContentAlignment.MiddleCenter;
        emptyWords.BackColor=panel;
        editRule=ActionButton(p,"Изменить",0,348,146,36,EditSelected);
        confirmRule=ActionButton(p,"Подтвердить",156,348,166,36,delegate {
            string key=SelectedKey();
            if(key==null || !data.Rules.ContainsKey(key))return;
            data.Confirm(key,data.Rules[key].Result,false);
            Done("Подтверждено. Правило сработает после окончания слова.",key);
        },true);
        blockRule=ActionButton(p,"Запретить замену",332,348,225,36,delegate {
            var key=SelectedKey(); if(key==null)return;
            data.Exclude(key); Done("Замена запрещена. Двойной Shift по-прежнему доступен.",key);
        });
        deleteRule=ActionButton(p,"Удалить",567,348,161,36,delegate {
            string key=SelectedKey(); if(key==null)return;
            bool app=IsApp();
            if(MessageBox.Show(this,"Забыть «"+key+"»? История останется, а для слова снова будет действовать обычное распознавание.",
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            data.Forget(key,app); OpenPage(2);
        });
    }
    string SelectedKey()
    {
        return words.SelectedRows.Count==0 ? null : (string)words.SelectedRows[0].Cells[0].Value;
    }
    bool IsApp() { return words.SelectedRows.Count!=0 && words.SelectedRows[0].Tag!=null; }
    void EnableActions()
    {
        if(editRule==null)return;
        string key=SelectedKey();
        bool word=key!=null && !IsApp();
        Rule r=null;
        if(word)data.Rules.TryGetValue(key,out r);
        editRule.Enabled=deleteRule.Enabled=key!=null;
        confirmRule.Enabled=word && r!=null && !r.Confirmed && Personal.SafeWord(r.Result);
        blockRule.Enabled=word && !data.Blocks(key,false);
        foreach(var b in new[]{editRule,confirmRule,blockRule,deleteRule})
            b.BackColor=!b.Enabled ? Color.FromArgb(114,122,135) : b==confirmRule ? accent : Color.FromArgb(52,59,71);
    }
    void Done(string message,string key)
    {
        revision=data.Revision;
        filterIndex=0; search.Clear(); ShowWords(key); Notice(message);
    }
    void EditSelected()
    {
        var key=SelectedKey();
        if(key!=null) Edit(key,IsApp());
    }
    void Edit(string old,bool app)
    {
        using(var form=new Form { Text=old==null ? "Добавить запись" : "Изменить запись", Font=Font,
            AutoScaleMode=AutoScaleMode.None, StartPosition=FormStartPosition.CenterParent, BackColor=BackColor,
            ForeColor=ForeColor, ClientSize=new Size(U(466),U(305)), FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false, MinimizeBox=false, ShowInTaskbar=false }) {
            Caption(form,"Исходное слово или имя программы (.exe)",20,12,426,25,14,ForeColor);
            var source=Field(form,"Исходное слово",20,42,426);
            source.Text=old??"";
            Caption(form,"Правильное написание",20,88,426,24,14,ForeColor);
            var target=Field(form,"Правильное написание",20,118,426);
            Rule current;
            if(old!=null && !app && !data.Blocks(old,false) && data.Rules.TryGetValue(old,out current))
                target.Text=current.Result??"";
            Caption(form,"Оставьте второе поле пустым для запрета замены. Заполните его, чтобы закрепить правило. Регистр важен.",20,159,426,52,13,muted);
            var warning=Caption(form,"",20,211,426,38,12,Color.Wheat);
            var cancel=ActionButton(form,"Отмена",147,253,135,34,delegate{form.Close();});
            var save=ActionButton(form,"Сохранить",292,253,154,34,delegate{
                string key=source.Text.Trim(), value=target.Text.Trim();
                bool isApp=key.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
                if(!key.Any(Char.IsLetter) || key.Any(Char.IsWhiteSpace) || key.Any(Char.IsControl)) {
                    warning.Text="Введите одно слово или имя файла без пробелов."; return;
                }
                if(value.Length!=0 && (isApp || key==value || !Personal.SafeWord(key) || !Personal.SafeWord(value))) {
                    warning.Text="Для замены укажите два разных слова без пробелов и цифр."; return;
                }
                if((old!=key || app!=isApp) && (data.Words.ContainsKey(key) || data.Rules.ContainsKey(key) ||
                    (data.Apps.Contains(key) && !(app && String.Equals(old,key,StringComparison.OrdinalIgnoreCase))))){
                    warning.Text="Такая запись уже есть. Выберите её в словаре.";return;
                }
                if(old!=null && (old!=key || app!=isApp))data.RemoveEntry(old,app);
                if(isApp){data.AddApp(key);}
                else if(value.Length==0)data.Exclude(key);
                else data.Confirm(key,value,true);
                form.Close(); Done(value.Length==0 ? "Исключение сохранено." : "Правило сохранено и подтверждено.",key);
            },true);
            form.CancelButton=cancel;form.AcceptButton=save;
            form.Shown+=delegate{if(old==null)source.Focus();else target.Focus();};
            form.ShowDialog(this);
        }
    }
    void ShowWords(string select=null)
    {
        string previous=select??SelectedKey();
        for(int i=0;i<filters.Length;i++)filters[i].BackColor=i==filterIndex ? blue : panel;
        words.Rows.Clear();
        string filter=search.Text.Trim();
        foreach(var key in data.Words.Keys.Union(data.Rules.Keys,StringComparer.Ordinal).OrderBy(x=>x)) {
            if(!data.Matches(key,filterIndex)) continue;
            Rule r; if(!data.Rules.TryGetValue(key,out r))r=new Rule();
            string result=r.Result??"";
            if(key.IndexOf(filter,StringComparison.OrdinalIgnoreCase)<0 && result.IndexOf(filter,StringComparison.OrdinalIgnoreCase)<0)continue;
            int n,kind;data.Cancellations.TryGetValue(key,out n);data.Words.TryGetValue(key,out kind);
            bool blocked=kind>=2;
            string source=kind==3 || r.User ? "Вручную" : kind==2 ? "Выучено" :
                r.Manual>0 ? (r.Auto>0 ? "Оба способа" : "Вручную") : "Авто";
            string state=blocked ? "Исключение" : r.Confirmed ? "Закреплено" : r.Learned ? "Выучено" : r.Evidence==1 ? "Ручное 1 из 2" : kind==1 ? "Отмена 1 из 2" : "На обучении";
            int i=words.Rows.Add(key,blocked ? "Не изменять" : result.Length>0 ? result : "—",source,state,
                blocked ? r.Hits : r.Auto+r.Manual,n);
            var row=words.Rows[i];
            row.Cells[3].Style.ForeColor=blocked ? Color.Wheat : (r.Confirmed || r.Learned) ? Color.FromArgb(126,205,179) : accent;
            row.Cells[4].ToolTipText=blocked ? "Срабатывания исключения" : "Авто: "+r.Auto+"   Вручную: "+r.Manual;
        }
        if(filterIndex==0 || filterIndex==2 || filterIndex==3)
            foreach(var name in data.Apps.OrderBy(x=>x))
                if(name.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)
                    words.Rows[words.Rows.Add(name,"Не изменять","Программа","Исключение","—","—")].Tag=true;
        words.Visible=words.Rows.Count!=0;
        emptyWords.Visible=words.Rows.Count==0;
        emptyWords.Text=filter.Length==0 ? "В этой группе пока нет записей." : "Ничего не найдено.";
        matched.Text="Записей: "+words.Rows.Count;
        if(words.Rows.Count>0) {
            var selected=words.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>(string)row.Cells[0].Value==previous)??words.Rows[0];
            words.CurrentCell=selected.Cells[0]; selected.Selected=true;
        }
        EnableActions();
        Notice("Выберите строку. Только закреплённые правила имеют приоритет над обычным распознаванием.");
    }
}
