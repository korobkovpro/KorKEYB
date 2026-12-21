using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal sealed class Totals
{
    public long Automatic, Manual, Undone, Protected;
}

internal sealed class Correction
{
    public string Time, Original, Result;
    public long Stamp;
    public bool Automatic, Undone;
    [ScriptIgnore] public int Pair;
    [ScriptIgnore] public Change Signal;
    [ScriptIgnore]
    public string Day { get { return Time.Substring(0, 10); } }
}

internal sealed partial class Personal
{
    public const int HistoryLimit = 500;
    public List<Correction> History = new List<Correction>();
    public Dictionary<string, Totals> Days = new Dictionary<string, Totals>();
    public Dictionary<string, int> Cancellations = new Dictionary<string, int>(StringComparer.Ordinal);
    public int Revision, HistoryGeneration;
    private readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64000000 };

    void LoadDetails()
    {
        if (seed.ContainsKey("daily.json"))
            Days = Json.Deserialize<Dictionary<string, Totals>>(Read("daily.json"));
        if (seed.ContainsKey("history.json"))
            History = Json.Deserialize<List<Correction>>(Read("history.json"));
        if (seed.ContainsKey("undo-counts.json"))
            Cancellations = Json.Deserialize<Dictionary<string, int>>(Read("undo-counts.json"));
        if (Days == null || History == null || Cancellations == null ||
            Days.Values.Any(x => x == null) ||
            History.Any(x => x == null || !ValidTime(x.Time) ||
                !SafeWord(x.Original) || !SafeWord(x.Result))) throw new InvalidDataException();
        foreach (var entry in Words)
            if (entry.Value < 3 && !Cancellations.ContainsKey(entry.Key))
                Cancellations[entry.Key] = entry.Value;
        LoadRules();
    }

    static bool ValidTime(string value)
    {
        DateTime parsed;
        return DateTime.TryParseExact(value,"yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out parsed);
    }

    public static string DayKey(DateTime date) { return date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); }
    Totals Day(string key)
    {
        Totals value;
        if (!Days.TryGetValue(key, out value)) Days[key] = value = new Totals();
        return value;
    }
    public Totals Period(int days, DateTime today)
    {
        if (days == 0) return new Totals { Automatic = Auto, Manual = Manual, Undone = Undone, Protected = Protected };
        var sum = new Totals();
        for (int i = 0; i < days; i++) {
            Totals value;
            if (!Days.TryGetValue(DayKey(today.AddDays(-i)), out value)) continue;
            sum.Automatic += value.Automatic; sum.Manual += value.Manual;
            sum.Undone += value.Undone; sum.Protected += value.Protected;
        }
        return sum;
    }

    public static bool SafeWord(string word)
    {
        return !String.IsNullOrEmpty(word) && word.Length <= 48 && word.Any(Char.IsLetter) &&
            word.All(c => Char.IsLetter(c) || "'[],;.ё’".Contains(c));
    }
    public Correction Record(bool automatic, DateTime now)
    {
        var entry = new Correction { Automatic = automatic, Time = now.ToString("yyyy-MM-dd HH:mm:ss",
            System.Globalization.CultureInfo.InvariantCulture) };
        if (automatic) { Auto++; Day(entry.Day).Automatic++; }
        else { Manual++; Day(entry.Day).Manual++; }
        Changed();
        return entry;
    }
    public void Remember(Correction entry, string original, string result)
    {
        if (!SafeWord(original) || !SafeWord(result) || original == result) return;
        entry.Stamp = Tick();
        entry.Original = original; entry.Result = result;
        Log("observe", original, result, entry.Automatic, entry.Undone);
        entry.Signal=local.Changes[local.Changes.Count-1];
        entry.Signal.Pair=entry.Pair;
        local.History.Insert(0, entry);
        if (local.History.Count > HistoryLimit) local.History.RemoveAt(HistoryLimit);
        Observe(entry);
        History.Insert(0, entry);
        if (History.Count > HistoryLimit) History.RemoveRange(HistoryLimit, History.Count - HistoryLimit);
        Changed();
    }
    public void UndoManual(Correction entry)
    {
        entry.Undone=true;
        if(entry.Signal!=null) {
            entry.Signal.Undone=true;
            if(Dirty) Capture();
            Rebuild();
        }
        Changed();
    }
    public void ClearHistory() { HistoryGeneration++; local.Clear = Tick(); local.History.Clear(); History.Clear(); Changed(); Save(); }
    public void Hit(string key) { Log("hit",key); GetRule(key).Hits++; Protected++; Day(DayKey(DateTime.Now)).Protected++; Changed(); }
    public void Changed() { Dirty = true; Revision++; }
    public void Cancel(string original, Correction entry = null)
    {
        if (entry != null) {
            if (entry.Undone) return;
            entry.Undone = true;
        }
        Undone++; Day(entry == null ? DayKey(DateTime.Now) : entry.Day).Undone++;
        Changed();
        // Older replicas reject a double quote in History. Keep the exact cancel key
        // in the existing cancellation log without expanding the history format.
        if (!SafeWord(original) && !(original!=null && original.Length==3 &&
            original[0]=='"' && original.Skip(1).All(Char.IsLetter))) return;
        LearnCancel(original);
    }
    private void LearnCancel(string original)
    {
        int count;
        Log("cancel",original);
        Cancellations.TryGetValue(original, out count);
        Cancellations[original] = ++count;
        int kind;
        Words.TryGetValue(original, out kind);
        if (kind < 3) Words[original] = Math.Min(count, 2);
        if (Rules.ContainsKey(original)) { Rules[original].Evidence=0; if(count>=2) Rules[original].Confirmed=false; if(!applying) IndexRules(); }
    }
    public void Exclude(string word)
    {
        Log("exclude",word);
        if(Rules.ContainsKey(word)) { Rules[word].Evidence=0; Rules[word].Confirmed=false; if(!applying) IndexRules(); }
        Words[word] = 3;
        Changed(); Save();
    }
    public void Forget(string word, bool application)
    {
        RemoveEntry(word,application); Changed(); Save();
    }
    public void RemoveEntry(string word, bool application)
    {
        Log(application ? "unapp" : "forget",word);
        if(application) Apps.Remove(word);
        else { Words.Remove(word); Cancellations.Remove(word); Rules.Remove(word); if(!applying) IndexRules(); }
    }
}
internal sealed class Rule
{
    public string Result;
    public bool Confirmed, User;
    public int Pair, Evidence;
    [ScriptIgnore] public bool Learned { get { return !Confirmed && Pair!=0 && Evidence>=2; } }
    public long Auto, Manual, Hits;
}

internal sealed partial class Personal
{
    public readonly Dictionary<string,Rule> Rules = new Dictionary<string,Rule>(StringComparer.Ordinal);
    readonly HashSet<string> prefixes = new HashSet<string>(StringComparer.Ordinal);

    void IndexRules()
    {
        prefixes.Clear();
        foreach (var item in Rules.Where(x=>x.Value.Confirmed || x.Value.Learned))
            for(int i=1;i<=item.Key.Length;i++) prefixes.Add(item.Key.Substring(0,i));
    }
    public bool WaitForBoundary(string text) { return prefixes.Contains(text); }
    public string ReplacementFor(string text,int pair=0)
    {
        Rule r;
        return Rules.TryGetValue(text,out r) && (r.Confirmed || (r.Learned && pair==r.Pair)) && !Blocks(text,false) ? r.Result : null;
    }
    void LoadRules()
    {
        if(seed.ContainsKey("rules.json")) {
            var entries=Json.Deserialize<Dictionary<string,Rule>>(Read("rules.json"));
            foreach(var item in entries) {
                var r=item.Value;
                if(r==null || String.IsNullOrWhiteSpace(item.Key) ||
                    (r.Confirmed && (!SafeWord(item.Key) || !SafeWord(r.Result) || r.Result==item.Key)))
                    throw new InvalidDataException();
                Rules.Add(item.Key,r);
            }
        } else {
            foreach(var item in History.AsEnumerable().Reverse()) Observe(item);
            Dirty=true;
        }
        if(!applying) IndexRules();
    }
    public Rule GetRule(string key)
    {
        Rule r;
        if(!Rules.TryGetValue(key,out r)) Rules.Add(key,r=new Rule());
        return r;
    }
    void Observe(Correction entry)
    {
        var r=GetRule(entry.Original);
        if(!r.Confirmed && (String.IsNullOrEmpty(r.Result) || !entry.Undone)) {
            if(r.Result!=entry.Result) { r.Auto=0; r.Manual=0; r.Evidence=0; }
            if(!entry.Automatic && !entry.Undone && entry.Pair!=0 && !Words.ContainsKey(entry.Original)) {
                if(r.Pair!=entry.Pair) r.Evidence=0;
                r.Pair=entry.Pair;
                r.Evidence=Math.Min(2,r.Evidence+1);
                if(!applying && r.Learned) IndexRules();
            }
            r.Result=entry.Result;
        }
        if(r.Result==entry.Result) {
            if(entry.Automatic) r.Auto++; else r.Manual++;
        }
    }
    public void Confirm(string key,string result,bool edited)
    {
        if(!SafeWord(key) || !SafeWord(result) || key==result) throw new ArgumentException("Invalid rule");
        Log("confirm",key,result,edited);
        var r=GetRule(key);
        if(r.Result!=result) { r.Auto=0; r.Manual=0; }
        r.Result=result; r.Evidence=0; r.Confirmed=true; r.User|=edited;
        Words.Remove(key); Cancellations.Remove(key);
        if(!applying) IndexRules(); Changed(); Save();
    }
    public bool Matches(string key,int filter)
    {
        Rule r; Rules.TryGetValue(key,out r);
        int state; Words.TryGetValue(key,out state);
        switch(filter) {
            case 1: return (r!=null && r.Auto>0) || state==2;
            case 2: return (r!=null && (r.Manual>0 || r.User)) || state==3;
            case 3: return state>=2;
            case 5: return r!=null && r.Learned;
            case 4: return state<2 && (r==null || (!r.Confirmed && !r.Learned));
            default: return true;
        }
    }
}
