using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;

// The existing portable updater replaces only the EXE and frequency lists.
// Load the pinned adapter, dependencies and dictionaries from the same EXE.
internal static class Lexicon
{
    static readonly Dictionary<string,Assembly> dependencies = new Dictionary<string,Assembly>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string,Func<string,bool>> checks = new Dictionary<string,Func<string,bool>>();
    static MethodInfo factory;

    static byte[] Bytes(ZipArchive archive,string name)
    {
        using(var input=archive.GetEntry(name).Open())
        using(var output=new MemoryStream()) {
            input.CopyTo(output);
            return output.ToArray();
        }
    }

    static Assembly Resolve(object sender,ResolveEventArgs args)
    {
        Assembly value;
        return dependencies.TryGetValue(new AssemblyName(args.Name).Name,out value) ? value : null;
    }

    internal static Func<string,bool> Load(string language)
    {
        lock (checks) return Open(language);
    }

    static Func<string,bool> Open(string language)
    {
        Func<string,bool> check;
        if(checks.TryGetValue(language,out check)) return check;
        string id=language=="en" ? "en_US" : language=="uk" ? "uk_UA" : "ru_RU";
        using(var stream=typeof(Lexicon).Assembly.GetManifestResourceStream("lexicon.zip"))
        using(var archive=new ZipArchive(stream,ZipArchiveMode.Read)) {
            if(factory==null) {
                foreach(var entry in archive.Entries) {
                    if(entry.Name.EndsWith(".dll",StringComparison.Ordinal))
                        dependencies[Path.GetFileNameWithoutExtension(entry.Name)]=Assembly.Load(Bytes(archive,entry.Name));
                }
                AppDomain.CurrentDomain.AssemblyResolve+=Resolve;
                factory=dependencies["KorLexicon"].GetType("KorLexicon",true).GetMethod("Load");
            }
            using(var dic=new MemoryStream(Bytes(archive,id+".dic")))
            using(var aff=new MemoryStream(Bytes(archive,id+".aff")))
                check=(Func<string,bool>)factory.Invoke(null,new object[]{dic,aff});
        }
        checks[language]=check;
        return check;
    }
}
