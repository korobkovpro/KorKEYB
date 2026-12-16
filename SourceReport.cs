using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class SourceReport : Form
{
    internal sealed class Row
    {
        public string Name, Local, Remote, Status;
        public bool Changed, Failed;
        public Row(string name,string local) { Name=name; Local=local; Remote="—"; Status="Проверяем…"; }
    }

    static string Blob(string lang)
    {
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"words",lang+".txt");
        byte[] data=File.ReadAllBytes(path);
        byte[] head=Encoding.ASCII.GetBytes("blob "+data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\0");
        using(var sha=SHA1.Create()) {
            sha.TransformBlock(head,0,head.Length,head,0);
            sha.TransformFinalBlock(data,0,data.Length);
            return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
        }
    }
    internal static string Extract(string body,string field)
    {
        object obj=new JavaScriptSerializer().DeserializeObject(body);
        var array=obj as object[];
        if(array!=null) obj=array.First();
        string value=(string)((Dictionary<string,object>)obj)[field];
        if(String.IsNullOrEmpty(value) || value.Length>80 ||
            !value.All(c=>Char.IsLetterOrDigit(c)||".+-_".Contains(c)) ||
            (field=="sha" && (value.Length!=40 || !value.All(Uri.IsHexDigit))))
            throw new InvalidDataException();
        return value;
    }
    static async Task<Row> Compare(HttpClient client,string name,string expected,string path,string lang=null)
    {
        var row=new Row(name,expected);
        try {
            if(lang!=null) {
                try {row.Local=Blob(lang);}
                catch(IOException) { row.Local="Нет файла"; }
                catch(UnauthorizedAccessException) { row.Local="Нет доступа"; }
            }
            using(var response=await client.GetAsync("https://api.github.com/repos/"+path).ConfigureAwait(false)) {
                if(!response.IsSuccessStatusCode) {
                    row.Failed=true;
                    row.Status="Ошибка HTTP "+(int)response.StatusCode;
                    return row;
                }
                row.Remote=Extract(await response.Content.ReadAsStringAsync().ConfigureAwait(false),
                    path.EndsWith("/latest") ? "tag_name" : "sha");
            }
            row.Changed=row.Local!=row.Remote;
            row.Status=row.Changed ? "Есть изменения" : "Совпадает";
        } catch(Exception e) {
            row.Failed=true;
            row.Status=e is TaskCanceledException ? "Нет ответа" : "Нет данных";
        }
        return row;
    }
    internal static Task<Row[]> Sources(HttpClient c)
    {
        var tasks=new List<Task<Row>>();
        foreach(string lang in new[]{"en","ru","uk"})
            tasks.Add(Compare(c,"Словарь "+(lang=="uk"?"UA":lang.ToUpperInvariant()),"—",
                "hermitdave/FrequencyWords/contents/content/2018/"+lang+"/"+lang+"_50k.txt",lang));
        tasks.Add(Compare(c,"Hunspell","7.0.1","aarondandy/WeCantSpell.Hunspell/releases/latest"));
        tasks.Add(Compare(c,"FlaUI","v5.0.0","FlaUI/FlaUI/releases/latest"));
        tasks.Add(Compare(c,"OopsLayout","a828e79c65a44e1842d3f687bd28ea3af44e0522","MnimiMi/OopsLayout/commits?per_page=1"));
        tasks.Add(Compare(c,"Switcher3way","49040bef9644abbcb932cda1cb87d34f2a43bca6","WhisKeySwitch/Switcher3way/commits?per_page=1"));
        tasks.Add(Compare(c,"LibreOffice","79195b017e6d70151337856c59e7d13d311d6630","LibreOffice/dictionaries/commits?per_page=1"));
        return Task.WhenAll(tasks);
    }

    readonly float scale;
    readonly Label[,] cells=new Label[9,4];
    readonly Label stamp;
    readonly Button copy,done;
    readonly Color muted=Color.FromArgb(187,198,213), accent=Color.FromArgb(151,204,255);
    string report;
    internal Dictionary<string,object> Release;
    internal Version Available;
    int U(int n) {return (int)Math.Round(scale*n);}
    Label TextAt(string text,int x,int y,int width,int height,int size,Color color,bool bold=false)
    {
        var label=new Label {Text=text,UseMnemonic=false,AutoEllipsis=true,
            Bounds=Rectangle.FromLTRB(U(x),U(y),U(x+width),U(y+height)),ForeColor=color,
            Font=new Font("Segoe UI",size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel),
            TextAlign=ContentAlignment.MiddleLeft};
        Controls.Add(label);
        return label;
    }
    Button MakeButton(string text,int x,int w,bool primary)
    {
        var b=new Button {Text=text,Bounds=new Rectangle(U(x),U(526),U(w),U(40)),FlatStyle=FlatStyle.Flat,
            BackColor=primary?accent:Color.FromArgb(52,59,71),ForeColor=primary?BackColor:ForeColor};
        b.FlatAppearance.BorderSize=0; Controls.Add(b);return b;
    }
    internal SourceReport()
    {
        var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
        using(var g=Graphics.FromHwnd(IntPtr.Zero))
            scale=Math.Min(g.DpiX/96f,Math.Min((screen.Width-24)/692f,(screen.Height-62)/588f));
        Text="KorKEYB · Обновления"; AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.FixedDialog; StartPosition=FormStartPosition.CenterScreen;
        MaximizeBox=MinimizeBox=false; ClientSize=new Size(U(692),U(588));
        BackColor=Color.FromArgb(31,34,40); ForeColor=Color.WhiteSmoke;
        Font=new Font("Segoe UI",14*scale,GraphicsUnit.Pixel);
        TextAt("Проверка обновлений",24,14,370,36,21,ForeColor,true);
        stamp=TextAt("Запрашиваем данные GitHub…",385,15,283,34,13,muted);
        stamp.TextAlign=ContentAlignment.MiddleRight;
        int[] x={24,215,349,483,668};
        string[] titles={"Компонент","Сейчас¹","GitHub","Результат"};
        for(int col=0;col<4;col++) {
            int w=x[col+1]-x[col];
            TextAt("   "+titles[col],x[col],65,w,34,13,muted,true).BackColor=Color.FromArgb(53,60,72);
            for(int i=0;i<9;i++) {
                var cell=TextAt("",x[col],99+i*39,w,39,14,ForeColor,col==0);
                cell.Padding=new Padding(U(10),0,U(4),0);
                cell.BackColor=i==0?Color.FromArgb(36,65,94):i%2==0?Color.FromArgb(42,48,58):Color.FromArgb(38,43,52);
                cells[i,col]=cell;
            }
        }
        TextAt("¹ Для словарей сравниваем локальные файлы, для библиотек и проектов — проверенные версии.\nИзменения источников требуют анализа. Автоматической установки нет.",24,458,644,56,13,muted);
        copy=MakeButton("Копировать отчёт",24,198,false);
        copy.Enabled=false;
        copy.Click+=delegate {
            try { Clipboard.SetText(report); copy.Text="Отчёт скопирован"; }
            catch(System.Runtime.InteropServices.ExternalException) {copy.Text="Повторить копирование";}
        };
        done=MakeButton("Закрыть",466,202,true);
        done.DialogResult=DialogResult.Cancel;
        KeyPreview=true;
        KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Escape)Close();};
        string[] names={"KorKEYB","Словарь EN","Словарь RU","Словарь UA","Hunspell","FlaUI","OopsLayout","Switcher3way","LibreOffice"};
        for(int i=0;i<9;i++) Display(i,new Row(names[i],"—"));
        Shown+=async delegate {
            using(var client=SourceUpdates.CreateClient()) {
                client.Timeout=TimeSpan.FromSeconds(18);
                FormClosedEventHandler stop=delegate {client.CancelPendingRequests();};
                FormClosed+=stop;
                try { await Populate(client); }
                finally { FormClosed-=stop; }
            }
        };
    }
    static string Short(string s) { return s.Length==40 ? s.Substring(0,8) : s; }
    void Display(int i,Row row)
    {
        cells[i,0].Text=row.Name;
        cells[i,1].Text=Short(row.Local);
        cells[i,2].Text=Short(row.Remote);
        cells[i,3].Text=row.Status;
        cells[i,3].ForeColor=row.Failed?Color.LightSalmon:row.Changed?Color.Wheat:
            row.Remote=="—"?muted:Color.FromArgb(142,221,192);
    }
    async Task Populate(HttpClient client)
    {
        var tasks=Sources(client);
        var app=new Row("KorKEYB",SourceUpdates.Number);
        try {
            Release=await SourceUpdates.Latest(client);
            Available=SourceUpdates.ParseRelease(Release);
            app.Remote=Available.ToString(3);
            app.Changed=Available>SourceUpdates.Current;
            app.Status=app.Changed?"Доступна версия":Available==SourceUpdates.Current?"Актуальная версия":"Локальная новее";
            SourceUpdates.MarkChecked();
        } catch(Exception e) {
            Release=null;
            app.Failed=true;
            app.Status=e is TaskCanceledException?"Нет ответа":"Нет данных";
            app.Remote=e.GetBaseException().Message;
        }
        if(!IsDisposed && Visible) Display(0,app);
        var rows=await tasks;
        if(IsDisposed || !Visible)return;
        stamp.Text=DateTime.Now.ToString("dd.MM.yyyy   HH:mm:ss");
        var text=new StringBuilder("KorKEYB · "+stamp.Text+"\r\n");
        int index=0;
        foreach(var row in new[]{app}.Concat(rows)) {
            Display(index++,row);
            text.AppendLine(row.Name+"  |  "+row.Local+"  →  "+row.Remote+"  |  "+row.Status);
        }
        report=text.ToString();
        copy.Enabled=true;
        if(app.Changed) { done.Text="Обновить KorKEYB…"; done.DialogResult=DialogResult.OK; }
    }
}
