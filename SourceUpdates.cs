using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.6.1.0")]
internal static class SourceUpdates
{
    const string Api = "https://api.github.com/repos/korobkovpro/KorKEYB/releases/latest";
    const string Package = "KorKEYB-windows.zip";
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    internal static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
    public static string Number { get { return Current.ToString(3); } }
    public const string ReleaseDate = "16.12.2026";
    static bool busy;

    internal static HttpClient CreateClient()
    {
        // The standalone Framework compiler otherwise defaults to SSL3/TLS 1.0 on some PCs.
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 16000000 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KorKEYB/" + Number);
        return client;
    }

    internal static async Task<Dictionary<string,object>> Latest(HttpClient client)
    {
        return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(await client.GetStringAsync(Api));
    }

    internal static Version ParseRelease(Dictionary<string,object> release)
    {
        string tag=(string)release["tag_name"];
        Version v;
        if(!tag.StartsWith("v") || !Version.TryParse(tag.Substring(1),out v) ||
            v.Build<0 || tag!="v"+v.ToString(3)) throw new InvalidDataException("Неверный номер выпуска.");
        return new Version(v.Major,v.Minor,v.Build,0);
    }

    internal static void MarkChecked()
    {
        try {
            string stamp=Personal.MachinePath("update-check.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(stamp));
            File.WriteAllText(stamp,DateTime.UtcNow.ToString("o"));
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
    }

    static SourceReport dialog;
    public static async void Check(bool manual, Func<bool> ready, Action restart)
    {
        if (busy) {
            if(manual && dialog!=null) dialog.Activate();
            else if(manual) MessageBox.Show("Проверка версии уже выполняется. Повторите через несколько секунд.","KorKEYB");
            return;
        }
        string stamp=Personal.MachinePath("update-check.txt");
        if (!manual && File.Exists(stamp) && DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp) < TimeSpan.FromDays(1)) return;
        busy=true;
        try {
            using (var client=CreateClient()) {
                Dictionary<string,object> release;
                Version version;
                if(manual) {
                    using(dialog=new SourceReport()) {
                        if(dialog.ShowDialog()!=DialogResult.OK || dialog.Release==null)return;
                        release=dialog.Release;
                        version=dialog.Available;
                    }
                    dialog=null;
                } else {
                    release=await Latest(client);
                    version=ParseRelease(release);
                    MarkChecked();
                }
                if(version<=Current)return;
                string tag=(string)release["tag_name"];
                var assets = (System.Collections.IEnumerable)release["assets"];
                var asset = assets.Cast<Dictionary<string,object>>().Single(a => (string)a["name"] == Package);
                string digest = (string)asset["digest"];
                string notes = Convert.ToString(release["body"]);
                if (notes.Length > 700) notes = notes.Substring(0,700) + "…";
                if (MessageBox.Show("KorKEYB " + Number + " → " + tag + "\n\n" + notes +
                    "\n\nОбновить и перезапустить KorKEYB?", "Доступно обновление", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information) != DialogResult.Yes) return;
                manual = true;
                var bytes = await client.GetByteArrayAsync("https://github.com/korobkovpro/KorKEYB/releases/download/" + tag + "/" + Package);
                if (!ready()) throw new IOException("Не удалось сохранить данные. Повторите попытку позже.");
                Install(Root, bytes, digest, version);
                restart();
            }
        } catch (TaskCanceledException) {
            if (manual) MessageBox.Show("GitHub не ответил за 60 секунд. Повторите попытку позже.", "KorKEYB");
        } catch (HttpRequestException e) {
            if (manual) MessageBox.Show("Не удалось получить данные с GitHub. " + e.GetBaseException().Message, "KorKEYB");
        } catch (Exception e) {
            if (manual) MessageBox.Show("Обновление не выполнено. " + e.Message, "KorKEYB");
        } finally { dialog=null; busy = false; }
    }

    // Only replace distribution files. Never extract arbitrary archive paths.
    internal static void Install(string root, byte[] bytes, string digest, Version version)
    {
        using (var hash = SHA256.Create()) {
            var actual = "sha256:" + BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            if (actual != digest) throw new InvalidDataException("Не совпадает SHA-256 архива.");
        }
        string[] files = { "words/en.txt", "words/ru.txt", "words/uk.txt", "words/NOTICE.txt", "KorKEYB.exe" };
        var backup = Path.Combine(root, "backup_update_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
        var staging = Path.Combine(backup, "incoming");
        Directory.CreateDirectory(Path.Combine(staging, "words"));
        Directory.CreateDirectory(Path.Combine(backup, "words"));
        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read)) {
            foreach (var name in files) {
                var entry = zip.Entries.Single(x => x.FullName.Replace('\\','/') == name);
                if (entry.Length == 0 || entry.Length > 8000000) throw new InvalidDataException(name);
                var path = Path.Combine(staging, name);
                using (var src = entry.Open())
                using (var dst = File.Create(path)) src.CopyTo(dst);
                if (name == "KorKEYB.exe") {
                    var info = AssemblyName.GetAssemblyName(path);
                    if (info.Name != "KorKEYB" || info.Version != version) throw new InvalidDataException("Неверная версия программы.");
                } else if (name != "words/NOTICE.txt" && File.ReadLines(path).Count() != 50000)
                    throw new InvalidDataException(name);
            }
        }
        var changed = new Stack<string>();
        try {
            foreach (string name in files) {
                var path = Path.Combine(root, name);
                File.Move(path, Path.Combine(backup, name));
                changed.Push(name);
                File.Move(Path.Combine(staging, name), path);
            }
        } catch {
            foreach (var name in changed) {
                var path = Path.Combine(root, name);
                if (File.Exists(path)) File.Move(path, Path.Combine(staging, name));
                File.Move(Path.Combine(backup, name), path);
            }
            throw;
        }
    }
}
