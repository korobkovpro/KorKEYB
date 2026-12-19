using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;

internal static class LocalInstall
{
    const string Exe="KorKEYB.exe";
    const string Origin="source.path";
    static readonly string Local=Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"KorKEYB","App");
    static readonly string[] Files={Exe,@"words\en.txt",@"words\ru.txt",@"words\uk.txt",@"words\NOTICE.txt"};
    static string Full(string path) { return Path.GetFullPath(path).TrimEnd('\\'); }
    static bool Same(string a,string b) { return String.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase); }

    static string Source(string local)
    {
        string path=File.ReadAllText(Path.Combine(local,Origin)).Trim();
        if(!Path.IsPathRooted(path) || Same(path,local))
            throw new InvalidDataException("Запустите KorKEYB.exe из общей папки.");
        return Full(path);
    }

    internal static string Prepare(string source,string local)
    {
        source=Full(source);
        local=Full(local);
        string installed=Path.Combine(local,Exe);
        string origin=Path.Combine(local,Origin);
        var version=AssemblyName.GetAssemblyName(Path.Combine(source,Exe)).Version;
        bool configured=File.Exists(origin);
        string shared=configured ? Source(local) : source;
        // A separately downloaded release must not silently detach an existing dictionary.
        if (Directory.Exists(Path.Combine(source,"Data"))) shared=source;
        if (File.Exists(installed)) {
            Version current=AssemblyName.GetAssemblyName(installed).Version;
            if (current>=version && Files.All(f=>File.Exists(Path.Combine(local,f)))) {
                if(configured && Same(shared,Source(local)))return installed;
                WriteOrigin(local,shared);
                return installed;
            }
            if(current>version)throw new IOException("Восстановите файлы более новой локальной версии.");
        }
        string parent=Path.GetDirectoryName(local);
        string stage=Path.Combine(parent,"incoming-"+Guid.NewGuid().ToString("N"));
        string backup=Path.Combine(parent,"previous-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(stage,"words"));
        foreach(string name in Files) {
            string destination=Path.Combine(stage,name);
            // Materialize regular local files even if the source is a OneDrive placeholder.
            using(var input=File.OpenRead(Path.Combine(source,name)))
            using(var output=File.Create(destination)) input.CopyTo(output);
            if(name.EndsWith(".txt") && !name.EndsWith("NOTICE.txt") &&
                File.ReadLines(destination).Count()!=50000)
                throw new IOException("Дождитесь загрузки словарей OneDrive и повторите запуск.");
        }
        if(AssemblyName.GetAssemblyName(Path.Combine(stage,Exe)).Version!=version)
            throw new InvalidDataException("Сборка изменилась во время копирования. Повторите запуск.");
        WriteOrigin(stage,shared);
        if(Directory.Exists(local))Directory.Move(local,backup);
        try { Directory.Move(stage,local); }
        catch { if(Directory.Exists(backup)) Directory.Move(backup,local); throw; }
        return installed;
    }

    static void WriteOrigin(string dir,string path)
    {
        string file=Path.Combine(dir,Origin);
        File.WriteAllText(file+".tmp",path);
        if(File.Exists(file)) File.Replace(file+".tmp",file,null);
        else File.Move(file+".tmp",file);
    }

    internal static string Initialize()
    {
        string here=AppDomain.CurrentDomain.BaseDirectory;
        if(!Same(here,Local))return Prepare(here,Local);
        Personal.SharedRoot=Source(Local);
        if(!Directory.Exists(Personal.SharedRoot))
            throw new IOException("Общая папка недоступна. После синхронизации запустите KorKEYB.exe из папки OneDrive.");
        return null;
    }

    internal static void MigrateStartup(string keyName,string command)
    {
        using(var key=Registry.CurrentUser.OpenSubKey(keyName,true)) {
            string old=key==null ? null : key.GetValue("KorKEYB") as string;
            if(String.IsNullOrEmpty(old))return;
            string prior=Path.Combine(Personal.SharedRoot,Exe);
            if(old.Equals("\""+prior+"\" --background",StringComparison.OrdinalIgnoreCase) ||
               old.Equals("\""+prior+"\"",StringComparison.OrdinalIgnoreCase) ||
               old.Equals(prior,StringComparison.OrdinalIgnoreCase))
                key.SetValue("KorKEYB",command);
        }
    }

    internal static void Start(string exe)
    {
        Process.Start(new ProcessStartInfo(exe,"--background") {
            WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false
        });
    }
}
