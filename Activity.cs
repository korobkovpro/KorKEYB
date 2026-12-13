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
    public bool Automatic, Undone;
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
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    void LoadDetails()
    {
        if (File.Exists(Path.Combine(folder, "daily.json")))
            Days = Json.Deserialize<Dictionary<string, Totals>>(Read("daily.json"));
        if (File.Exists(Path.Combine(folder, "history.json")))
            History = Json.Deserialize<List<Correction>>(Read("history.json"));
        if (File.Exists(Path.Combine(folder, "undo-counts.json")))
            Cancellations = Json.Deserialize<Dictionary<string, int>>(Read("undo-counts.json"));
        if (Days == null || History == null || Cancellations == null ||
            Days.Values.Any(x => x == null) ||
            History.Any(x => x == null || !ValidTime(x.Time) ||
                !SafeWord(x.Original) || !SafeWord(x.Result))) throw new InvalidDataException();
        foreach (var entry in Words)
            if (entry.Value < 3 && !Cancellations.ContainsKey(entry.Key))
                Cancellations[entry.Key] = entry.Value;
    }

    static bool ValidTime(string value)
    {
        DateTime parsed;
        return DateTime.TryParseExact(value,"yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out parsed);
    }

    void SaveDetails()
    {
        Write("daily.json", Json.Serialize(Days));
        Write("undo-counts.json", Json.Serialize(Cancellations));
        Write("history.json", Json.Serialize(History));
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
        entry.Original = original; entry.Result = result;
        History.Insert(0, entry);
        if (History.Count > HistoryLimit) History.RemoveRange(HistoryLimit, History.Count - HistoryLimit);
        Changed();
    }
    public void ClearHistory() { HistoryGeneration++; History.Clear(); Changed(); Save(); }
    public void Hit() { Protected++; Day(DayKey(DateTime.Now)).Protected++; Changed(); }
    public void Changed() { Dirty = true; Revision++; }
    public void Cancel(string original, Correction entry = null)
    {
        if (entry != null) {
            if (entry.Undone) return;
            entry.Undone = true;
        }
        Undone++; Day(entry == null ? DayKey(DateTime.Now) : entry.Day).Undone++;
        Changed();
        if (!SafeWord(original)) return;
        int count;
        Cancellations.TryGetValue(original, out count);
        Cancellations[original] = ++count;
        int kind;
        Words.TryGetValue(original, out kind);
        if (kind < 3) Words[original] = Math.Min(count, 2);
    }
    public void Exclude(string word)
    {
        Words[word] = 3;
        Changed(); Save();
    }
    public void Forget(string word, bool application)
    {
        if (application) Apps.Remove(word);
        else { Words.Remove(word); Cancellations.Remove(word); }
        Changed(); Save();
    }
}
