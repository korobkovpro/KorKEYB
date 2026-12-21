using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// A session has a single writer. Replicas are read-only, including conflict copies.
internal sealed class Change
{
    public long Stamp;
    public string Kind, Key, Value;
    public bool Flag, Undone;
    public int Pair;
}
internal sealed class SessionData
{
    public string Id;
    public long Sequence, Clear;
    public Totals Counters = new Totals();
    public Dictionary<string,Totals> Days = new Dictionary<string,Totals>();
    public List<Change> Changes = new List<Change>();
    public List<Correction> History = new List<Correction>();
}

internal sealed partial class Personal
{
    readonly SessionData local = new SessionData { Id=Guid.NewGuid().ToString("N") };
    readonly Dictionary<string,SessionData> peers = new Dictionary<string,SessionData>();
    string folder, syncFolder, device, ownFile;
    long clock, cleared;
    bool applying, polling;
    DateTime retry, nextPoll;
    string readError="", writeError="";
    Totals previous = new Totals();
    Dictionary<string,Totals> priorDays = new Dictionary<string,Totals>();
    static readonly string[] legacy = { "statistics.json","daily.json","history.json","dictionary.txt",
        "learning.txt","rules.json","applications.txt","undo-counts.json" };
    Dictionary<string,string> seed = new Dictionary<string,string>();
    string Read(string name) { return seed[name]; }
    internal static string DeviceId()
    {
        // Keep machine and account names out of the portable folder.
        string identity = Environment.MachineName + "|" + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(identity)),0,16).Replace("-","");
    }
    internal static string SharedRoot=AppDomain.CurrentDomain.BaseDirectory;
    internal static string MachinePath(string name)
    {
        string path=Path.Combine(SharedRoot,"Data","Devices",DeviceId());
        return Path.Combine(path,name);
    }
    long Tick() { return clock=Math.Max(DateTime.UtcNow.Ticks,clock+1); }
    void Log(string kind,string key,string value=null,bool flag=false,bool undone=false)
    {
        if(applying)return;
        local.Changes.Add(new Change{Kind=kind,Key=key,Value=value,Flag=flag,Undone=undone,Stamp=Tick()});
    }
    public void AddApp(string app)
    {
        Log("app",app); Apps.Add(app); Changed(); Save();
    }
    static IEnumerable<string> Lines(string text)
    {
        return text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
    }
    void RestoreBase()
    {
        Auto=Manual=Undone=Protected=0;
        Rules.Clear(); Words.Clear(); Apps.Clear(); Cancellations.Clear();
        Days=new Dictionary<string,Totals>(); History=new List<Correction>();
        if(seed.ContainsKey("statistics.json")) {
            var s=Json.Deserialize<Dictionary<string,long>>(Read("statistics.json"));
            Auto=s["automatic"]; Manual=s["manual"]; Undone=s["undone"]; Protected=s["protected"];
        }
        if(seed.ContainsKey("learning.txt"))foreach(string line in Lines(Read("learning.txt"))) {
            if(!line.StartsWith("1 ") && !line.StartsWith("2 ")) throw new InvalidDataException();
            Words[line.Substring(2)]=line[0]-'0';
        }
        if(seed.ContainsKey("dictionary.txt"))foreach(string word in Lines(Read("dictionary.txt"))) Words[word]=3;
        if(seed.ContainsKey("applications.txt"))foreach(string app in Lines(Read("applications.txt"))) Apps.Add(app);
        LoadDetails();
    }
    static void Add(Totals t,Totals s,int sign=1)
    {
        t.Automatic+=sign*s.Automatic; t.Manual+=sign*s.Manual;
        t.Undone+=sign*s.Undone; t.Protected+=sign*s.Protected;
    }
    void Capture()
    {
        var now=Period(0,DateTime.Today);
        Add(local.Counters,now); Add(local.Counters,previous,-1);
        previous=now;
        foreach(var d in Days) {
            Totals delta,prior;
            if(!local.Days.TryGetValue(d.Key,out delta)) local.Days[d.Key]=delta=new Totals();
            Add(delta,d.Value);
            if(priorDays.TryGetValue(d.Key,out prior)) Add(delta,prior,-1);
            Add(priorDays[d.Key]=new Totals(),d.Value);
        }
    }
    void ApplyChange(Change c)
    {
        switch(c.Kind) {
            case "observe": Observe(new Correction{Original=c.Key,Result=c.Value,Automatic=c.Flag,Undone=c.Undone,Pair=c.Pair}); break;
            case "hit": GetRule(c.Key).Hits++; break;
            case "confirm": Confirm(c.Key,c.Value,c.Flag); break;
            case "exclude": Exclude(c.Key); break;
            case "forget": RemoveEntry(c.Key,false); break;
            case "app": Apps.Add(c.Key); break;
            case "unapp": Apps.Remove(c.Key); break;
            case "cancel": LearnCancel(c.Key); break;
            default: throw new InvalidDataException();
        }
    }
    void Rebuild()
    {
        applying=true;
        try {
            RestoreBase();
            var sessions=peers.Values.Concat(new[]{local}).OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray();
            foreach(var s in sessions) {
                Auto+=s.Counters.Automatic; Manual+=s.Counters.Manual;
                Undone+=s.Counters.Undone; Protected+=s.Counters.Protected;
                foreach(var d in s.Days) Add(Day(d.Key),d.Value);
                History.AddRange(s.History);
                clock=Math.Max(clock,s.Clear);
            }
            foreach(var change in sessions.SelectMany(x=>x.Changes).OrderBy(x=>x.Stamp)) {
                clock=Math.Max(clock,change.Stamp); ApplyChange(change);
            }
            long cutoff=sessions.Max(x=>x.Clear);
            if(cutoff>cleared) { HistoryGeneration++; cleared=cutoff; }
            History=History.Where(x=>cutoff==0 || x.Stamp>cutoff)
                .OrderByDescending(x=>x.Stamp).ThenByDescending(x=>x.Time,StringComparer.Ordinal).Take(HistoryLimit).ToList();
            foreach(var item in History)clock=Math.Max(clock,item.Stamp);
            IndexRules();
            previous=Period(0,DateTime.Today);
            priorDays.Clear();
            foreach(var d in Days)Add(priorDays[d.Key]=new Totals(),d.Value);
            Revision++;
        } finally { applying=false; Dirty=false; }
    }
    sealed class Update
    {
        public Dictionary<string,string> Seed=new Dictionary<string,string>();
        public List<SessionData> Items=new List<SessionData>();
        public bool Failed;
    }
    // Only the scanning worker accesses this cache. Failed reads are always retried.
    readonly Dictionary<string,Tuple<long,long,SessionData>> cache=new Dictionary<string,Tuple<long,long,SessionData>>();
    bool baselineLoaded;
    int scans;
    Update Scan()
    {
        var u=new Update();
        // Revalidate periodically even if OneDrive preserved both length and timestamp.
        if(++scans%12==0) cache.Clear();
        var json=new JavaScriptSerializer {MaxJsonLength=64000000};
        try {
            string baseline=Path.Combine(syncFolder,"base.snapshot");
            if(File.Exists(baseline)) {
                var frozen=json.Deserialize<Dictionary<string,string>>(File.ReadAllText(baseline));
                if(frozen==null || legacy.Any(n=>!frozen.ContainsKey(n) || frozen[n]==null))
                    throw new InvalidDataException();
                u.Seed=frozen;
                baselineLoaded=true;
            } else if(baselineLoaded) {
                u.Seed=null;
                u.Failed=true;
            } else foreach(string name in legacy) {
                string path=Path.Combine(folder,name);
                if(File.Exists(path))u.Seed.Add(name,File.ReadAllText(path));
            }
            foreach(string path in Directory.EnumerateFiles(syncFolder,"*.json",SearchOption.AllDirectories)) {
                if(path==ownFile)continue;
                try {
                    var info=new FileInfo(path);
                    var ticks=info.LastWriteTimeUtc.Ticks;
                    var size=info.Length;
                    Tuple<long,long,SessionData> old;
                    if(cache.TryGetValue(path,out old) && old.Item1==ticks && old.Item2==size) {
                        u.Items.Add(old.Item3);
                        continue;
                    }
                    var s=json.Deserialize<SessionData>(File.ReadAllText(path));
                    Guid id;
                    if(s==null || !Guid.TryParseExact(s.Id,"N",out id) || s.Sequence<1 ||
                        s.Counters==null || s.Days==null || s.Days.Values.Any(x=>x==null) ||
                        s.History==null || s.History.Any(x=>x==null || !ValidTime(x.Time) || !SafeWord(x.Original) || !SafeWord(x.Result)) ||
                        s.Changes==null || s.Changes.Any(x=>x==null || String.IsNullOrEmpty(x.Key) ||
                            (x.Kind=="confirm" && (!SafeWord(x.Key) || !SafeWord(x.Value) || x.Key==x.Value)) ||
                            (x.Kind=="observe" && !SafeWord(x.Value)) ||
                            !new[]{"observe","hit","confirm","exclude","forget","app","unapp","cancel"}.Contains(x.Kind)))
                        throw new InvalidDataException();
                    if(s.Id!=local.Id) {
                        cache[path]=Tuple.Create(ticks,size,s);
                        u.Items.Add(s);
                    }
                } catch(Exception) {u.Failed=true;}
            }
        } catch(Exception) {u.Failed=true; u.Seed=null;}
        return u;
    }
    void Accept(Update u,bool initial)
    {
        bool changed=initial;
        if(u.Seed!=null && (initial || u.Seed.Any(x=>!seed.ContainsKey(x.Key) || seed[x.Key]!=x.Value))) {
            var candidate=new Personal();
            candidate.seed=new Dictionary<string,string>(seed);
            foreach(var item in u.Seed)candidate.seed[item.Key]=item.Value;
            try {candidate.RestoreBase();seed=candidate.seed;changed=true;}
            catch(Exception){u.Failed=true;}
        }
        foreach(var s in u.Items) {
            SessionData prior;
            if(peers.TryGetValue(s.Id,out prior) && prior.Sequence>=s.Sequence)continue;
            peers[s.Id]=s; changed=true;
        }
        if(changed) {
            bool pending=Dirty;
            if(pending)Capture();
            Rebuild(); Dirty=pending;
        }
        readError=u.Failed ? "Часть данных пока недоступна. Повторим синхронизацию." : "";
        Error=writeError+readError;
    }
    public void Load(string directory,string id=null)
    {
        try {
            folder=directory;
            device=id??DeviceId();
            syncFolder=Path.Combine(folder,"Sync");
            string path=Path.Combine(syncFolder,device);
            Directory.CreateDirectory(path);
            ownFile=Path.Combine(path,local.Id+".json");
            Accept(Scan(),true);
        } catch(Exception) { Error="Не удалось открыть Data. Проверьте доступ к папке."; }
    }
    internal void Refresh() { Accept(Scan(),false); }
    public void Poll(Control control)
    {
        if(polling || ownFile==null || DateTime.UtcNow<nextPoll)return;
        nextPoll=DateTime.UtcNow.AddSeconds(5); polling=true;
        ThreadPool.QueueUserWorkItem(delegate{
            var update=Scan();
            try {
                control.BeginInvoke((Action)delegate{
                    polling=false;
                    string old=Error;
                    Accept(update,false);
                    if(old!=Error)Revision++;
                });
            } catch(InvalidOperationException) {}
        });
    }
    public void Save(bool timer=false)
    {
        if(applying || !Dirty || ownFile==null || (timer && DateTime.UtcNow<retry))return;
        try {
            Capture(); local.Sequence++;
            Directory.CreateDirectory(Path.GetDirectoryName(ownFile));
            File.WriteAllText(ownFile+".tmp",Json.Serialize(local));
            if(File.Exists(ownFile)) File.Replace(ownFile+".tmp",ownFile,null);
            else File.Move(ownFile+".tmp",ownFile);
            Dirty=false; writeError="";
        } catch(Exception) {
            retry=DateTime.UtcNow.AddSeconds(3);
            writeError="Не удалось сохранить изменения устройства. Повтор через 3 с.";
        }
        Error=writeError+readError;
    }
}
