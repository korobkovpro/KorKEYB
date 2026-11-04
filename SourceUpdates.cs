using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class SourceUpdates
{
    private static Form window;
    private static readonly string CachePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "source-watch.json");

    public static void Show()
    {
        if (window != null && !window.IsDisposed)
        {
            window.Show();
            window.Activate();
            return;
        }

        window = new Form {
            Text = "KorKEYB · Источники", ClientSize = new Size(650, 380),
            BackColor = Color.FromArgb(43, 43, 43), ForeColor = Color.Gainsboro,
            Font = new Font("Segoe UI", 10), StartPosition = FormStartPosition.CenterScreen
        };
        var report = new TextBox {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
            BackColor = window.BackColor, ForeColor = window.ForeColor, BorderStyle = BorderStyle.None,
            Text = "Проверка GitHub…"
        };
        window.Padding = new Padding(16);
        window.Controls.Add(report);
        var current = window;
        window.Shown += async (sender, args) => {
            string result;
            try { result = await Task.Run(() => CheckAsync()).ConfigureAwait(true); }
            catch (Exception error) { result = "Проверка не завершена. " + error.Message; }
            if (!current.IsDisposed)
                report.Text = result;
        };
        window.Show();
    }

    internal static async Task<string> CheckAsync()
    {
        var json = new JavaScriptSerializer();
        var baseline = new Dictionary<string, string>();
        var report = new StringBuilder();
        try
        {
            if (File.Exists(CachePath))
                baseline = json.Deserialize<Dictionary<string, string>>(File.ReadAllText(CachePath)) ?? baseline;
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is ArgumentException))
                throw;
            report.AppendLine("Предыдущая отметка проверки недоступна.");
        }

        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) })
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("KorKEYB-SourceCheck/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            report.AppendLine("Словари, используемые в KorKEYB");
            foreach (var language in new[] { "en", "ru", "uk" })
            {
                try
                {
                    string url = "https://api.github.com/repos/hermitdave/FrequencyWords/contents/content/2018/" + language + "?ref=master";
                    var files = json.Deserialize<List<Dictionary<string, object>>>(await Get(client, url));
                    var file = files.First(item => (string)item["name"] == language + "_50k.txt");
                    string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "words", language + ".txt");
                    string message = !File.Exists(local) ? "локальный файл отсутствует" :
                        BlobHash(File.ReadAllBytes(local)) == (string)file["sha"] ?
                        "совпадает с источником" : "доступна другая версия словаря";
                    report.AppendLine((language == "uk" ? "UA" : language.ToUpperInvariant()) + " — " + message);
                }
                catch (Exception error)
                {
                    if (!ExpectedFailure(error)) throw;
                    report.AppendLine(language.ToUpperInvariant() + " — проверить не удалось. " + error.Message);
                }
            }

            report.AppendLine().AppendLine("Библиотеки на оценке");
            foreach (var library in new[] {
                new[] { "aarondandy/WeCantSpell.Hunspell", "7.0.1" },
                new[] { "FlaUI/FlaUI", "5.0.0" }
            })
            {
                try
                {
                    var release = json.Deserialize<Dictionary<string, object>>(await Get(client,
                        "https://api.github.com/repos/" + library[0] + "/releases/latest"));
                    string version = ((string)release["tag_name"]).TrimStart('v', 'V');
                    report.AppendLine(library[0] + " — " + version +
                        (version == library[1] ? ", соответствует проверенной версии" : ", отличается от проверенной " + library[1]));
                }
                catch (Exception error)
                {
                    if (!ExpectedFailure(error)) throw;
                    report.AppendLine(library[0] + " — проверить не удалось. " + error.Message);
                }
            }

            report.AppendLine().AppendLine("Проекты, изученные при разработке");
            foreach (string repository in new[] { "MnimiMi/OopsLayout", "WhisKeySwitch/Switcher3way" })
            {
                try
                {
                    var commits = json.Deserialize<List<Dictionary<string, object>>>(await Get(client,
                        "https://api.github.com/repos/" + repository + "/commits?per_page=1"));
                    string latest = (string)commits[0]["sha"];
                    string previous;
                    string message;
                    if (!baseline.TryGetValue(repository, out previous))
                    {
                        baseline[repository] = latest;
                        message = "запомнена исходная отметка";
                    }
                    else
                        message = previous == latest ? "изменений после исходной отметки нет" : "есть изменения для изучения";
                    report.AppendLine(repository + " — " + message + " (" + latest.Substring(0, 8) + ")");
                }
                catch (Exception error)
                {
                    if (!ExpectedFailure(error)) throw;
                    report.AppendLine(repository + " — проверить не удалось. " + error.Message);
                }
            }
        }

        try
        {
            string temporary = CachePath + ".tmp";
            File.WriteAllText(temporary, json.Serialize(baseline), Encoding.UTF8);
            if (File.Exists(CachePath))
                File.Replace(temporary, CachePath, null);
            else
                File.Move(temporary, CachePath);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException)) throw;
            report.AppendLine().AppendLine("Не удалось сохранить отметку рядом с приложением.");
        }

        report.AppendLine().AppendLine("Результаты можно выделить и скопировать для подготовки следующей версии KorKEYB.");
        return report.ToString();
    }

    private static bool ExpectedFailure(Exception error)
    {
        return error is HttpRequestException || error is TaskCanceledException || error is IOException ||
            error is UnauthorizedAccessException || error is ArgumentException || error is InvalidOperationException ||
            error is KeyNotFoundException || error is InvalidCastException;
    }

    private static async Task<string> Get(HttpClient client, string url)
    {
        using (var response = await client.GetAsync(url))
        {
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException("GitHub HTTP " + (int)response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
    }

    private static string BlobHash(byte[] content)
    {
        byte[] header = Encoding.ASCII.GetBytes("blob " + content.Length + "\0");
        using (var hash = SHA1.Create())
        {
            hash.TransformBlock(header, 0, header.Length, header, 0);
            hash.TransformFinalBlock(content, 0, content.Length);
            return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
        }
    }
}

