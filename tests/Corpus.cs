using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Compression;

// Physical keystrokes through the same ProcessKey path as the focused regressions.
internal sealed partial class Keyboard
{
    static string KeysFor(string s,bool ru)
    {
        string alphabet=ru?"йцукенгшщзхъфывапролджэячсмитьбю":"йцукенгшщзхїфівапролджєячсмитьбю";
        string keys="qwertyuiop[]asdfghjkl;'zxcvbnm,./";
        return new string(s.Select(c=>keys[alphabet.IndexOf(c)]).ToArray());
    }
    static IEnumerable<string> Roots(string locale)
    {
        using(var z=new ZipArchive(typeof(Keyboard).Assembly.GetManifestResourceStream("lexicon.zip")))
        using(var reader=new StreamReader(z.GetEntry(locale+".dic").Open())) {
            string line;
            while((line=reader.ReadLine())!=null)yield return line.Split('/')[0];
        }
    }
    static string[] Sample(IEnumerable<string> data, int size)
    {
        var list=data.Distinct().ToArray();
        if(list.Length<size)throw new Exception("Insufficient test data");
        return Enumerable.Range(0,size).Select(i=>list[(int)((long)i*list.Length/size)]).ToArray();
    }
    static int Measure(string group,bool ru,IEnumerable<string> data,Func<string,string> input,Func<string,string> expected)
    {
        int ok=0,n=0;
        foreach(string token in data) {
            Test(input(token),null,ru);
            n++;
            if(output==expected(token))ok++;
#if EXAMPLES
            else if(n-ok<=8) Console.WriteLine(input(token)+" -> "+output+" expected "+expected(token));
#endif
        }
        Console.WriteLine(group+" "+ok+"/"+n+" errors="+(n-ok));
        return ok;
    }
    static void Corpus()
    {
        int correct=0, unchanged=0;
        foreach(string lang in new[]{"ru","uk","en"}) {
            bool ru=lang!="uk", en=lang=="en";
            string alphabet=en?"abcdefghijklmnopqrstuvwxyz":ru?"йцукенгшщзхъфывапролджэячсмитьбю":"йцукенгшщзхїфівапролджєячсмитьбю";
            var file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"words",lang+".txt");
            var known=new HashSet<string>(File.ReadLines(file).Select(x=>x.Split(' ')[0]),StringComparer.OrdinalIgnoreCase);
            Func<string,bool> eligible=s=>s.Length>=5 && s.Length<=16 && s.All(c=>alphabet.Contains(c));
            var common=Sample(known.Where(eligible).OrderBy(s=>s,StringComparer.Ordinal),2000);
            var unseen=Sample(Roots(en?"en_US":ru?"ru_RU":"uk_UA").Where(x=>eligible(x) && !known.Contains(x)),2000);
            Func<string,string> keys=x=>en?x:KeysFor(x,ru);
            Func<string,string> right=x=>(en?"":"|")+keys(x)+" ";
            Func<string,string> wrong=x=>(en?"|":"")+keys(x)+" ";
            Func<string,string> result=x=>x+" ";
            unchanged+=Measure(lang+" keep",ru,common.Concat(unseen),right,result);
            correct+=Measure(lang+" frequency",ru,common,wrong,result);
            correct+=Measure(lang+" morphology",ru,unseen,wrong,result);
            if(!en)correct+=Measure(lang+" mixed",ru,unseen.Take(1000),x=>"online service lkz "+keys(x)+" ",x=>"online service для "+x+" ");
            else unchanged+=Measure("en mixed keep",ru,unseen.Take(1000),x=>"online service "+x+" ",x=>"online service "+x+" ");
        }
        Console.WriteLine("Corpus: converted "+correct+"/14000, unchanged "+unchanged+"/13000");
        if(correct<13000 || unchanged!=13000) throw new Exception("Corpus regression");
    }
}
