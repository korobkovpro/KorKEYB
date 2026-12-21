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
    static bool partial;
    static bool GetTarget(out IntPtr focus, out IntPtr layout)
    {
        focus = (IntPtr)1; layout = active; return true;
    }
    static IntPtr FindLayout(int id) { return (IntPtr)id; }
    static bool Modified() { return false; }
    static bool IsPassword(IntPtr focus) { return false; }
    static bool Replace(IntPtr focus, IntPtr layout, int erase, string text, IntPtr target, EnterPress enter=null,bool deleteForward=false)
    {
        if (partial && enter!=null) {enter.Partial=true;return false;}
        // Play the production batch in order, including the Enter down passed through by the hook.
        foreach(var stroke in ReplacementInput(erase,text,enter,deleteForward)) {
            var k=stroke.Data.Keyboard;
            if((k.Flags & 2)!=0) continue;
            if(k.Key==Backspace) output=output.Substring(0,output.Length-1);
            else if(k.Key==13) output+='\r';
            else if((k.Flags & 4)!=0) output+=(char)k.Scan;
            else throw new Exception("Unexpected input");
        }
        active = target;
        return true;
    }
    static char Translate(Key key, IntPtr layout)
    {
        char c = (char)key.VirtualKey;
        if (Language(layout) == English) return c;
        if (c == '"') return Language(layout)==Ukrainian ? 'Є' : 'Э';
        if (c == '&') return '?';
        if (c == '?') return ',';
        int i = "qwertyuiop[]asdfghjkl;'zxcvbnm,./".IndexOf(Char.ToLowerInvariant(c));
        if (i < 0) return c;
        var map = Language(layout) == Ukrainian ? "йцукенгшщзхїфівапролджєячсмитьбю." : "йцукенгшщзхъфывапролджэячсмитьбю.";
        return key.Shift ? Char.ToUpperInvariant(map[i]) : map[i];
    }
    static void Test(string input, string expected, bool ru = true, string exception = null, bool cancel = false, string key = null, string replacement = null, bool skipped = false, int recovered = -1, int fast = -1)
    {
        var k = new Keyboard();
        k.Configure(ru);
        if (exception != null) k.Data.Words[exception] = 3;
        if(key!=null) k.Data.Confirm(key,replacement,true);
        output = "";
        active = FindLayout(English);
        uint time = 0;
        foreach (char c in input) {
            if(c=='|') { active = FindLayout(k.Partner); continue; }
            if(c=='^') { active = FindLayout(English); continue; }
            if(c=='~') { time+=6100; continue; }
            shifted = c=='"' || c=='!' || Char.IsUpper(c) || c == '&' || c == '?';
            if(c==0x14) {k.ProcessKey(new HookKey{VirtualKey=0x14,Time=time+=80});continue;}
            char actual = Translate(new Key { VirtualKey = c, Shift = shifted }, active);
            if (!k.ProcessKey(new HookKey { VirtualKey = c, Time = time += 80 })) output += actual;
        }
        if(expected==null) return;
        if (cancel) {
            k.ManualTrackedCorrection();
            if (k.Data.History.Count != 1 || !k.Data.History[0].Undone || k.Data.Undone != 1)
                throw new Exception("Undo did not mark the correction");
        }
        if(recovered>=0 && k.Data.RecoveredWords!=recovered) throw new Exception(input+" recovered "+k.Data.RecoveredWords+" output "+output);
        if(fast>=0 && k.Data.FastKeys!=fast) throw new Exception(input+" fast "+k.Data.FastKeys);
        if(skipped && k.Data.Skips.Count==0) throw new Exception("Missing skip diagnostic");
        if (output != expected) throw new Exception(input + " => " + output + " expected " + expected);
        passed++;
    }
    static int Main()
    {
        try { RunTests(); return 0; }
        catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    static void Replicate(string from,string to)
    {
        string sync=Path.Combine(from,"Sync");
        foreach(string path in Directory.GetFiles(sync,"*.json",SearchOption.AllDirectories)) {
            string dest=Path.Combine(to,"Sync",path.Substring(sync.Length+1));
            // Windows can give consecutive saves identical timestamps. Deliver the
            // highest session revision, even if both replicas have the same file time.
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            if(File.Exists(dest) && json.Deserialize<SessionData>(File.ReadAllText(dest)).Sequence >=
                    json.Deserialize<SessionData>(File.ReadAllText(path)).Sequence) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(path,dest,true);
        }
    }
    static void TestSync()
    {
        string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());
        string left=Path.Combine(root,"PC","Data"),right=Path.Combine(root,"Notebook","Data");
        var a=new Personal(); var b=new Personal();
        a.Load(left,"A"); b.Load(right,"B");
        var now=DateTime.Now;
        a.Confirm("demo","пример",true);
        a.Exclude("Keep"); a.AddApp("Example.exe");
        a.Remember(a.Record(true,now),"Vyt","Мне"); a.Save();
        b.Exclude("Laptop"); b.Remember(b.Record(false,now),"Vyt","Мне"); b.Save();
        Replicate(left,right); Replicate(right,left);
        a.Refresh(); b.Refresh();
        foreach(var m in new[]{a,b}) {
            if(m.Error!="" || m.Auto!=1 || m.Manual!=1 || m.History.Count!=2 ||
               !m.Blocks("Keep",false) || !m.Blocks("Laptop",false) || !m.Apps.Contains("Example.exe") ||
               m.ReplacementFor("demo")!="пример" || m.Rules["Vyt"].Manual!=1 || m.Rules["Vyt"].Auto!=1)
                throw new Exception("Offline changes not merged "+m.Error);
        }
        a.Forget("Keep",false); b.Forget("Example.exe",true);
        a.Confirm("demo","first",true); b.Confirm("demo","second",true);
        a.Cancel("xyz");a.Save();b.Cancel("xyz");b.Save();
        var unsaved=a.Record(false,now);
        Replicate(left,right); Replicate(right,left); a.Refresh(); a.Save();
        Replicate(left,right); b.Refresh();
        if(a.ReplacementFor("demo")!=b.ReplacementFor("demo") || b.Blocks("Keep",false) ||
           a.Apps.Contains("Example.exe") || !b.Blocks("xyz",false) || b.Manual!=2 || a.Manual!=2 ||
           a.Undone!=2 || b.Period(1,now).Undone!=2)throw new Exception("Concurrent edits");
        var file=Directory.GetFiles(Path.Combine(right,"Sync","A"),"*.json")[0];
        File.Copy(file,file+"-duplicate.json");
        b.ClearHistory(); Replicate(right,left); a.Refresh(); a.Refresh();
        var c=new Personal(); c.Load(right,"C");
        if(c.Auto!=1 || c.Manual!=2 || c.History.Count!=0 || a.History.Count!=0 || c.Blocks("Keep",false))
            throw new Exception("Duplicate or stale data after restart");
        string partial=Path.Combine(right,"Sync","pending.json");
        File.WriteAllText(partial,"{");
        c.Refresh(); c.Exclude("Safe");
        if(c.Error=="" || c.Manual!=2 || !c.Blocks("Safe",false)) throw new Exception("Partial file");
        File.Copy(file,partial,true); c.Refresh();
        if(c.Error!="" || c.Manual!=2)throw new Exception("Recovery");
        Console.WriteLine("PASS two replicas: offline edits, deletion, learning, counters, partial files, recovery");
    }

    static void TestLearning()
    {
        string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());
        string a=Path.Combine(root,"A","Data"), b=Path.Combine(root,"B","Data");
        var k=new Keyboard(); k.Configure(true); k.Data.Load(a,"A");
        string key="Test", result="Еуые";
        k.Track(IntPtr.Zero,false,key,result);
        if(k.Data.ReplacementFor(key,k.Partner)!=null)throw new Exception("Premature learning");
        var reversed=k.Track(IntPtr.Zero,false,key,result);
        k.Data.UndoManual(reversed);
        if(k.Data.ReplacementFor(key,k.Partner)!=null)throw new Exception("Manual reversal");
        k.Track(IntPtr.Zero,false,key,result);
        k.Data.Save();
        Replicate(a,b);
        var peer=new Personal(); peer.Load(b,"B");
        if(peer.ReplacementFor(key,k.Partner)!=result || peer.ReplacementFor(key,Ukrainian)!=null ||
            peer.ReplacementFor("test",k.Partner)!=null || !peer.Matches(key,5) || peer.Matches(key,4))
            throw new Exception("Learned rule synchronization");
        peer.Cancel(key);
        if(peer.ReplacementFor(key,k.Partner)!=null)throw new Exception("Learned rule cancellation");
        k.Data.Exclude(key);
        if(k.Data.ReplacementFor(key,k.Partner)!=null)throw new Exception("Exclusion");
        k.Data.Forget(key,false);
        if(k.Data.Rules.ContainsKey(key))throw new Exception("Forget learned rule");
    }
    static void RunTests()
    {
        TestSync();
        TestLearning();
        var quoteUndo=new Personal();
        quoteUndo.Cancel("\"nj");
        quoteUndo.Cancel("\"nj");
        if(!quoteUndo.Blocks("\"nj",false)) throw new Exception("Leading quote cancellation");
        Test("test z p nj,j. ","test я з тобою ",false);
        Test("online service z p nj,j. ","online service я з тобою ",false);
        Test("test z c nj,jq ","test я с тобой ");
        Test("online service z c nj,jq ","online service я с тобой ");
        Test("test a ghbdtn ","test a привет ");
        Test("test I ghbdtn ","test I привет ");
        Test("z p nj,j. ","я з тобою ",false);
        Test("[jxe ","хочу ");
        Test("Brjyrf ", "Иконка ");
        Test("ult z d |ljvt ", "где я в доме ",recovered:3);
        Test("ult z d |ljvt ", "ult z d доме ",cancel:true);
        Test(KeysFor("микродомики",true)+" ","микродомики ");
        if(russianWords.Recognizes("микродомики")) throw new Exception("Expected unknown test word");
        ukrainianWords.Warm();
        if(!russianWords.Recognizes("клавиатурами") || !ukrainianWords.Recognizes("налаштовується") ||
           !englishWords.Recognizes("configuring")) throw new Exception("Missing inflection");
        Test("Brjyrf yt dblyf ", "Иконка не видна ");
        Test("Brjyrf ", "Brjyrf ",exception:"Brjyrf");
        Test("Brjyrf ", "Brjyrf ",cancel:true);
        Test("GitHub Figma VS Code ", "GitHub Figma VS Code ");
        Test("online service lkz gjlrk.xtybz?", "online service для подключения?",recovered:1);
        Test("online service lkz gjlrk.xtybz&", "online service для подключения?",recovered:1);
        Test("online service lkz gjlrk.xtybz\r", "online service для подключения\r",recovered:1);
        Test("online service lkz ljvf ", "online service для дома ",recovered:1);
        Test("online service lkz ljvf ", "online service lkz ljvf ",cancel:true);
        Test("online service lkz ljvf ", "online service lkz дома ",exception:"lkz");
        Test("online service lkz test?", "online service lkz test?",recovered:0);
        Test("online service lkz ", "online service lkz ");
        Test("online service API docs?", "online service API docs?");
        Test("online service is available?", "online service is available?");
        Test("online service z yt ", "online service я не ");
        var back=ReplacementInput(1,"в",null);
        var forward=ReplacementInput(0,"в",null,true);
        var selected=ReplacementInput(0,"в",null);
        if(back.Count!=4 || back[0].Data.Keyboard.Key!=Backspace ||
           forward.Count!=4 || forward[0].Data.Keyboard.Key!=0x2e ||
           forward[0].Data.Keyboard.Flags!=1 || selected.Count!=2 ||
           back[2].Data.Keyboard.Scan!='в' || forward[2].Data.Keyboard.Scan!='в' ||
           selected[0].Data.Keyboard.Scan!='в') throw new Exception("Single letter replacement");
        partial=true;
        Test("ghbdtn\r","ghbdtn",skipped:true);
        partial=false;
        Test("rhfcbdtq ", "красивей ");
        Test("rhfcbdtq\r", "красивей\r");
        Test("rhfcbdtq", "rhfcbdtq");
        Test("rhfcbdtq\r", "rhfcbdtq\r",exception:"rhfcbdtq");
        Test("gentitcndbtv ", "gentitcndbtv ");
        Test("gentitcndbtv ljvjq\r", "путешествием домой\r",recovered:1);
        Test("gentitcndbtv |ljvjq\r", "путешествием домой\r",recovered:1);
        Test("gentitcndbtv test\r", "gentitcndbtv test\r");
        Test("ghbdtn\r", "привет\r");
        Test("ghbdtn \r", "привет \r");
        Test("z yt\r", "я не\r");
        Test("hello world\r", "hello world\r");
        Test("https://ghbdtn\r", "https://ghbdtn\r");
        Test("API\r\r","API\r\r");
        Test("Cegth! Ghbdtn","Супер! Привет");
        Test("Kexit ljvf ","Лучше дома ",recovered:1);
        Test("kexit now ","kexit now ",recovered:0);
        Test("kexit ljvf ","kexit дома ",exception:"kexit",recovered:0);
        Test("kexit  ljvf ","kexit  дома ",recovered:0);
        Test("kexit |ljvf ","лучше дома ",recovered:1);
        Test("kexit ljvf ","kexit ljvf ",cancel:true);
        Test("kexit ","kexit ");
        Test("kexit ljvf ","kexit поле ",key:"ljvf",replacement:"поле",recovered:0);
        Test("Hello! World","Hello! World");
        Test("Cegth! ","Cegth! ",exception:"Cegth");
        Test("GHbdtn ","Привет ");
        Test("GHBDTN ","ПРИВЕТ ");
        Test("GHBDTN ","GHBDTN ",cancel:true);
        Test("GHBDTN ","GHBDTN ",exception:"GHBDTN");
        Test("\u0014GHBDTN\u0014 ","ПРИВЕТ ");
        Test("GHBDTN!","ПРИВЕТ!");
        Test("GHBDTN","GHBDTN");
        Test("HTTPS API JSON USB NVIDIA HDMI ","HTTPS API JSON USB NVIDIA HDMI ");
        Test("ABCDEF ","ABCDEF ");
        Test("\"nj ","Это ");
        Test("\"nj ljv&","Это дом?");
        Test("\"nj njxyj&","Это точно?");
        Test("\"nj ","\"nj ",exception:"\"nj");
        Test("\"hello world\" ","\"hello world\" ");
        Test("ns ult ","ты где ");
        Test("ns ult ","ns где ",exception:"ns");
        Test("z nen ","я тут ");
        Test("zr nb&","як ти?",false);
        Test("zr nb&","zr nb?",false,cancel:true);
        Test("ns records ","ns records ");
        Test("NS DNS ","NS DNS ");
        Test("GitHub ","GitHub ");
        Test("ult z ,sk ","где я был ",recovered:2);
        Test("ult z ,sk ","ult z ,sk ",cancel:true);
        Test("ult z |,sk ","где я был ",recovered:2);
        Test("blen ","blen ");
        Test("blen ljvjq ","идут домой ",recovered:1);
        Test("blen test ","blen test ",recovered:0);
        Test("ult z ~,sk ","ult z был ",recovered:0);
        Test("ghbdtn ^v^bh ","привет мир ",fast:2);
        Test("ghbdtn ^~test ","привет test ",fast:0);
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
        Test("z yt pyf.!", "я не знаю!");
        Test("z |yt pyf.!", "я не знаю!");
        Test("z yt ", "z yt ", cancel:true);
        Test("z |yt ", "z не ", cancel:true);
        Test("z yt ", "z не ", exception:"z", skipped:true);
        Test("z ~yt ", "z не ", skipped:true);
        Test("z axis ", "z axis ", skipped:true);
        Test("Vs Code ", "Vs Code ", skipped:true);
        Test("z yf ", "я на ");
        Test("end. z yt ", "end. я не ");
        Test("z |nfv ", "я там ");
        Test("Vs |nfv ", "Мы там ");
        Test("z |yt ", "z не ", exception:"z");
        Test("z yt ", "z yt ", exception:"yt", skipped:true);
        Test("z |yt ", "я не ",false);
        Test("vyt yflj ", "мне надо ");
        Test("Vs nfv ,skb ", "Мы там были ");
        Test("'nj ghbvth ", "это пример ");
        Test("z pfitk ", "я зашел ");
        Test("Z pfitk ", "Я зашел ");
        Test("z ", "z ");
        Test("z  yt ", "z  не ");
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
        Test("D |[jcnt ", "В хосте ");
        Test("D |[jcnt ", "D хосте ",exception:"D");
        Test("D drive ", "D drive ");
        Test("D [jcnt ", "В хосте ");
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
        data.Load(dir,"test");
        if(data.Error!="")throw new Exception(data.Error);
        data.Auto++; data.Cancel("ghbdtn");
        if (!data.Blocks("ghbdt", true) || data.Blocks("ghbdtn", false)) throw new Exception("First undo");
        data.Auto++; data.Cancel("ghbdtn"); data.Save();
        var saved = new Personal();
        saved.Load(dir,"test");
        if (!saved.Blocks("ghbdtn", false) || saved.Blocks("Ghbdtn", false) || saved.Undone != 2)
            throw new Exception("Learning persistence " + data.Error + " / " + saved.Error + " / " + saved.Undone);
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
        var copy = new Personal(); copy.Load(dir,"test");
        if (copy.History.Count != 1 || !copy.Blocks("Vyt",false) || copy.Cancellations["ghbdtn"] != 2)
            throw new Exception("History persistence");
        copy.ClearHistory();
        var cleared = new Personal(); cleared.Load(dir,"test");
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
        var laptop=new Personal(); laptop.Load(dir+"-moved","laptop");
        if(laptop.ReplacementFor("Vyt")!="Мой" || laptop.ReplacementFor("vyt")!=null)throw new Exception("Portable rule");
        laptop.Exclude("Vyt");
        if(laptop.ReplacementFor("Vyt")!=null)throw new Exception("Exclusion");
        laptop.Forget("Vyt",false);
        var check=new Personal();check.Load(dir+"-moved","laptop");
        if(check.Words.ContainsKey("Vyt") || check.Rules.ContainsKey("Vyt"))throw new Exception("Deletion");
        Corpus();
        Console.WriteLine("PASS " + passed + " layout cases and learning");
    }
}
