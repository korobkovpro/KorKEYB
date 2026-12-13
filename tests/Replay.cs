using System;
using System.IO;

// Fixed key maps make the tests independent of installed Windows layouts.
// No hooks, clipboard access or input injection.
internal sealed partial class Keyboard
{
    static IntPtr active;
    static string output;
    static bool shifted;
    static int passed;
    static bool GetTarget(out IntPtr focus, out IntPtr layout)
    {
        focus = (IntPtr)1; layout = active; return true;
    }
    static IntPtr FindLayout(int id) { return (IntPtr)id; }
    static bool Modified() { return false; }
    static bool IsPassword(IntPtr focus) { return false; }
    static bool Replace(IntPtr focus, IntPtr layout, int erase, string text, IntPtr target)
    {
        output = output.Substring(0, output.Length - erase) + text;
        active = target;
        return true;
    }
    static char Translate(Key key, IntPtr layout)
    {
        char c = (char)key.VirtualKey;
        if (Language(layout) == English) return c;
        if (c == '&') return '?';
        if (c == '?') return ',';
        int i = "qwertyuiop[]asdfghjkl;'zxcvbnm,./".IndexOf(Char.ToLowerInvariant(c));
        if (i < 0) return c;
        var map = Language(layout) == Ukrainian ? "йцукенгшщзхїфівапролджєячсмитьбю." : "йцукенгшщзхъфывапролджэячсмитьбю.";
        return key.Shift ? Char.ToUpperInvariant(map[i]) : map[i];
    }
    static void Test(string input, string expected, bool ru = true, string exception = null, bool cancel = false, string key = null, string replacement = null)
    {
        var k = new Keyboard();
        k.Configure(ru);
        if (exception != null) k.Data.Words[exception] = 3;
        if(key!=null) k.Data.Confirm(key,replacement,true);
        output = "";
        active = FindLayout(English);
        uint time = 0;
        foreach (char c in input) {
            shifted = Char.IsUpper(c) || c == '&' || c == '?';
            char actual = Translate(new Key { VirtualKey = c, Shift = shifted }, active);
            if (!k.ProcessKey(new HookKey { VirtualKey = c, Time = time += 80 })) output += actual;
        }
        if (cancel) {
            k.ManualTrackedCorrection();
            if (k.Data.History.Count != 1 || !k.Data.History[0].Undone || k.Data.Undone != 1)
                throw new Exception("Undo did not mark the correction");
        }
        if (output != expected) throw new Exception(input + " => " + output + " expected " + expected);
        passed++;
    }
    static void Main()
    {
        Test("1.0.0 - 'nj ", "1.0.0 - это ");
        Test("'nj ", "это ");
        Test("'nj", "'nj");
        Test("'nj ", "'nj ", exception:"'nj");
        Test("'nj ", "'nj ", cancel:true);
        Test("don't ", "don't ");
        Test("'no' ", "'no' ");
        Test("Vs nfv ", "Мы там ");
        Test("vs nfv ", "мы там ");
        Test("VS Code ", "VS Code ");
        Test("A vs B ", "A vs B ");
        Test("Vs nfv ", "Vs nfv ", cancel:true);
        Test("Vs nfv ", "Vs там ", exception:"Vs");
        Test("z pfitk ", "я зашел ");
        Test("Z pfitk ", "Я зашел ");
        Test("z ", "z ");
        Test("z axis ", "z axis ");
        Test("z  pfitk ", "z  зашел ");
        Test("z pfitk ", "z зашел ", exception:"z");
        Test("jy nfv ", "он там ");
        Test("yf vjht ", "на море ");
        Test("vyt ", "мне ");
        Test("VYT ", "VYT ");
        Test("the ", "the ");
        Test("vyt", "vyt");
        Test("1.5? Jyf yfcnhfbdftncz& NFr", "1.5? Она настраивается? Так");
        Test("yfcnhfbdftncz& ", "настраивается? ");
        Test("Jyф ", "Jyф ");
        Test("API ", "API ");
        Test("Yes ", "Yes ");
        Test("NFr ", "Так ");
        Test("research& ", "research& ");
        Test("hello world d ", "hello world d ");
        Test("https://ghbdtn ", "https://ghbdtn ");
        Test("Gbitn jib,rf/", "Пишет ошибка.");
        Test("jib,rf/", "ошибка.");
        Test("Gbitn", "Gbitn");
        Test("D ", "D ");
        Test("hello, world ", "hello, world ");
        Test("ghbdtn ", "привет ");
        Test("test jib,rf/", "test ошибка.");
        Test("ghbdsn ", "привіт ", false);
        Test("z nfv ", "я там ", false);
        Test("ghbdtn ", "ghbdtn ", exception:"ghbdtn");
        Test("Ghbdtn ", "Привет ", exception:"ghbdtn");
        Test("teh ", "the ", key:"teh", replacement:"the");
        Test("Teh ", "Teh ", key:"teh", replacement:"the");
        Test("abc ", "слово ", key:"abc", replacement:"слово");
        Test("abc ", "abc ", cancel:true, key:"abc", replacement:"слово");
        Test("hello ghbdtnx ", "hello sample ", key:"ghbdtnx", replacement:"sample");
        Test("abcde ", "abcde ", key:"abc", replacement:"слово");
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
        var data = new Personal();
        data.Load(dir);
        data.Auto++; data.Cancel("ghbdtn");
        if (!data.Blocks("ghbdt", true) || data.Blocks("ghbdtn", false)) throw new Exception("First undo");
        data.Auto++; data.Cancel("ghbdtn"); data.Save();
        var saved = new Personal();
        saved.Load(dir);
        if (!saved.Blocks("ghbdtn", false) || saved.Blocks("Ghbdtn", false) || saved.Undone != 2)
            throw new Exception("Learning persistence");
        var now = new DateTime(2026,12,13,12,0,0);
        var sample = new Personal();
        sample.Auto = 5; sample.Manual = 10;
        var hit = sample.Record(true, now);
        sample.Remember(hit, "Gbitn", "Пишет");
        sample.Cancel("Gbitn", hit); sample.Cancel("Gbitn", hit);
        sample.Record(false, now.AddDays(-6)); sample.Record(false, now.AddDays(-7));
        sample.Record(false, now.AddDays(-30));
        if (sample.Period(1,now).Undone != 1 || sample.Period(7,now).Manual != 1 ||
            sample.Period(30,now).Manual != 2 || sample.Period(0,now).Manual != 13 ||
            !sample.History[0].Undone) throw new Exception("Periods or undo");
        sample.Exclude(hit.Original);
        if (!sample.Blocks("Gbitn",false) || sample.Blocks("gbitn",false)) throw new Exception("History action");
        sample.Remember(sample.Record(false, now), "two words", "два слова");
        if (sample.History.Count != 1) throw new Exception("Phrase stored");
        var edit = saved.Record(false, now);
        saved.Remember(edit, "Vyt", "Мне");
        saved.Exclude(edit.Original);
        var copy = new Personal(); copy.Load(dir);
        if (copy.History.Count != 1 || !copy.Blocks("Vyt",false) || copy.Cancellations["ghbdtn"] != 2)
            throw new Exception("History persistence");
        copy.ClearHistory();
        var cleared = new Personal(); cleared.Load(dir);
        if (cleared.History.Count != 0 || cleared.Manual != 1 || !cleared.Blocks("Vyt",false))
            throw new Exception("History cleanup");
        var savedRule=cleared.Rules["Vyt"];
        if(savedRule.Manual!=1 || !cleared.Matches("Vyt",2) || !cleared.Matches("Vyt",3)) throw new Exception("Filter");
        cleared.Confirm("Vyt","Мне",false);
        if(cleared.Matches("Vyt",3) || cleared.Matches("Vyt",4) || cleared.ReplacementFor("Vyt")!="Мне") throw new Exception("Confirm");
        cleared.Confirm("Vyt","Мой",true);
        cleared.Remember(cleared.Record(true,now),"Vyt","Мой");
        if(!cleared.Matches("Vyt",1) || savedRule.Auto!=1) throw new Exception("Apply count");
        cleared.Save();
        Directory.Move(dir,dir+"-moved");
        var laptop=new Personal(); laptop.Load(dir+"-moved");
        if(laptop.ReplacementFor("Vyt")!="Мой" || laptop.ReplacementFor("vyt")!=null)throw new Exception("Portable rule");
        laptop.Exclude("Vyt");
        if(laptop.ReplacementFor("Vyt")!=null)throw new Exception("Exclusion");
        laptop.Forget("Vyt",false);
        var check=new Personal();check.Load(dir+"-moved");
        if(check.Words.ContainsKey("Vyt") || check.Rules.ContainsKey("Vyt"))throw new Exception("Deletion");
        Console.WriteLine("PASS " + passed + " layout cases and learning");
    }
}
