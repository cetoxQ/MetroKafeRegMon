using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    /// <summary>GitHub Releases üzerinden program güncellemesi.</summary>
    class Updater
    {
        public const string AssetName = "MetroKafeRegMon.exe";

        public class Release
        {
            public Version Version;
            public string Tag, Name, Notes, PageUrl, ExeUrl, Sha256Url;
            public DateTime Published;
            public bool IsNewer => Version > AppCtx.AppVersion;
        }

        readonly AppCtx ctx;
        public Updater(AppCtx ctx) { this.ctx = ctx; }

        static Updater()
        {
            // .NET 4.8 varsayılanı eski Windows'larda TLS 1.0 olabilir; GitHub 1.2 ister
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        WebClient Client(int timeoutMs)
        {
            var wc = new TimeoutWebClient(timeoutMs) { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.UserAgent] = "MetroKafeRegMon/" + AppCtx.AppVersion;
            wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            return wc;
        }

        /// <summary>En son yayınlanan sürümü getirir; ağ hatasında istisna fırlatır.</summary>
        public Release GetLatest(int timeoutMs = 8000)
        {
            string repo = string.IsNullOrWhiteSpace(ctx.Config.UpdateRepo) ? "cetoxQ/MetroKafeRegMon" : ctx.Config.UpdateRepo.Trim();
            string json;
            using (var wc = Client(timeoutMs))
                json = wc.DownloadString($"https://api.github.com/repos/{repo}/releases/latest");

            var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            string tag = Convert.ToString(root["tag_name"]);
            var rel = new Release
            {
                Tag = tag,
                Version = ParseVersion(tag),
                Name = Convert.ToString(root.ContainsKey("name") ? root["name"] : tag),
                Notes = Convert.ToString(root.ContainsKey("body") ? root["body"] : ""),
                PageUrl = Convert.ToString(root["html_url"]),
            };
            if (root.TryGetValue("published_at", out var pub) && DateTime.TryParse(Convert.ToString(pub), out var dt)) rel.Published = dt;

            if (root.TryGetValue("assets", out var assets) && assets is IEnumerable list)
            {
                foreach (Dictionary<string, object> a in list)
                {
                    string name = Convert.ToString(a["name"]);
                    string url = Convert.ToString(a["browser_download_url"]);
                    if (name.Equals(AssetName, StringComparison.OrdinalIgnoreCase)) rel.ExeUrl = url;
                    else if (name.Equals(AssetName + ".sha256", StringComparison.OrdinalIgnoreCase)) rel.Sha256Url = url;
                }
            }

            ctx.Config.LastUpdateCheck = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            try { ctx.SaveConfig(); } catch { }
            return rel;
        }

        static Version ParseVersion(string tag)
        {
            string s = new string(tag.TrimStart('v', 'V').TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            if (!Version.TryParse(s, out var v)) return new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>
        /// Yeni exe'yi indirir ve çalışan exe ile yer değiştirir (çalışan dosya .old olarak kalır).
        /// Başarılıysa yeni exe'nin yolunu döndürür; hata olursa eski sürüm yerinde bırakılır.
        /// </summary>
        public string DownloadAndInstall(Release rel, Action<int> progress)
        {
            if (rel.ExeUrl == null) throw new InvalidOperationException("Sürümde " + AssetName + " dosyası yok.");

            string exe = Application.ExecutablePath;
            string tmp = exe + ".new";
            string old = exe + ".old";

            using (var wc = Client(120000))
            {
                wc.DownloadProgressChanged += (s, e) => progress?.Invoke(e.ProgressPercentage);
                var task = wc.DownloadFileTaskAsync(new Uri(rel.ExeUrl), tmp);
                task.Wait();
            }

            // Doğrulama: PE başlığı, makul boyut, varsa SHA-256
            var info = new FileInfo(tmp);
            byte[] head = new byte[2];
            using (var fs = File.OpenRead(tmp)) fs.Read(head, 0, 2);
            if (info.Length < 100 * 1024 || head[0] != 'M' || head[1] != 'Z')
            {
                File.Delete(tmp);
                throw new InvalidDataException("İndirilen dosya geçerli bir program değil.");
            }
            if (rel.Sha256Url != null)
            {
                string expected;
                using (var wc = Client(15000)) expected = wc.DownloadString(rel.Sha256Url).Trim().Split(' ', '\t', '\r', '\n')[0];
                string actual;
                using (var sha = SHA256.Create()) using (var fs = File.OpenRead(tmp))
                    actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tmp);
                    throw new InvalidDataException("İndirilen dosyanın SHA-256 özeti tutmuyor.");
                }
            }

            // Çalışan exe silinemez ama yeniden adlandırılabilir
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(tmp, exe);
            }
            catch
            {
                File.Move(old, exe); // geri al
                throw;
            }
            ctx.Log($"Güncellendi: {AppCtx.AppVersion} -> {rel.Version}");
            return exe;
        }

        /// <summary>Yeni exe'yi başlatıp bu süreci kapatır.</summary>
        public static void Restart(string exe)
        {
            Process.Start(new ProcessStartInfo(exe, "--updated") { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
            Application.Exit();
        }

        /// <summary>Önceki güncellemeden kalan .old/.new dosyalarını temizler.</summary>
        public static void CleanupLeftovers()
        {
            foreach (var ext in new[] { ".old", ".new" })
            {
                string f = Application.ExecutablePath + ext;
                for (int i = 0; i < 10 && File.Exists(f); i++)
                {
                    try { File.Delete(f); }
                    catch { System.Threading.Thread.Sleep(300); } // eski süreç henüz kapanmamış olabilir
                }
            }
        }

        class TimeoutWebClient : WebClient
        {
            readonly int timeout;
            public TimeoutWebClient(int timeout) { this.timeout = timeout; }
            protected override WebRequest GetWebRequest(Uri address)
            {
                var r = base.GetWebRequest(address);
                if (r != null) r.Timeout = timeout;
                return r;
            }
        }
    }
}
