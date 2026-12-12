using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MetroKafe.RegMon
{
    enum RuleKind
    {
        Key = 0,        // anahtar ve altındaki her şey (joker * kullanılabilir)
        Process = 1,    // süreç adı (joker * kullanılabilir)
        Value = 2,      // değer adı (joker * kullanılabilir)
    }

    class IgnoreRule
    {
        public bool Enabled { get; set; } = true;
        public RuleKind Kind { get; set; }
        public string Pattern { get; set; } = "";
        public string Note { get; set; } = "";
        public bool Builtin { get; set; }

        public static string KindText(RuleKind k) => k == RuleKind.Key ? "Anahtar (alt ağaç)" : k == RuleKind.Process ? "Süreç" : "Değer adı";
    }

    /// <summary>
    /// Yoksayma kuralları. Anahtar kuralı eşleşen anahtarı ve tüm alt anahtarlarını kapsar.
    /// Desende * herhangi bir metni (\ dahil) karşılar; büyük/küçük harf duyarsızdır.
    /// </summary>
    class RuleSet
    {
        public List<IgnoreRule> Rules = new List<IgnoreRule>();

        // Derlenmiş hal: değişiklikten sonra Compile() çağrılır
        string[] keyPrefixes = new string[0];
        Regex keyRegex, procRegex, valueRegex;
        HashSet<string> procNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public event Action Changed;

        public void Compile()
        {
            var on = Rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Pattern)).ToList();

            var keys = on.Where(r => r.Kind == RuleKind.Key).Select(r => RegNative.Normalize(RegNative.ToShort(r.Pattern.Trim().TrimEnd('\\')))).ToList();
            keyPrefixes = keys.Where(k => !k.Contains('*')).ToArray();
            var wild = keys.Where(k => k.Contains('*')).Select(k => "^" + Wild(k) + @"(\\.*)?$").ToList();
            keyRegex = wild.Count == 0 ? null : new Regex(string.Join("|", wild), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

            var procs = on.Where(r => r.Kind == RuleKind.Process).Select(r => r.Pattern.Trim()).ToList();
            procNames = new HashSet<string>(procs.Where(p => !p.Contains('*')), StringComparer.OrdinalIgnoreCase);
            var pw = procs.Where(p => p.Contains('*')).Select(p => "^" + Wild(p) + "$").ToList();
            procRegex = pw.Count == 0 ? null : new Regex(string.Join("|", pw), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var vals = on.Where(r => r.Kind == RuleKind.Value).Select(r => "^" + Wild(r.Pattern.Trim()) + "$").ToList();
            valueRegex = vals.Count == 0 ? null : new Regex(string.Join("|", vals), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public void NotifyChanged()
        {
            Compile();
            Changed?.Invoke();
        }

        static string Wild(string p) => Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".");

        public bool KeyIgnored(string key)
        {
            foreach (var p in keyPrefixes)
                if (RegNative.IsUnder(key, p)) return true;
            return keyRegex != null && keyRegex.IsMatch(key);
        }

        public bool ProcessIgnored(string process)
        {
            if (string.IsNullOrEmpty(process)) return false;
            return procNames.Contains(process) || (procRegex != null && procRegex.IsMatch(process));
        }

        public bool Ignored(ChangeRecord r)
        {
            if (KeyIgnored(r.Key)) return true;
            if (ProcessIgnored(r.Process)) return true;
            return r.Value != null && valueRegex != null && valueRegex.IsMatch(r.Value);
        }

        // ------------------------------------------------------------ dosya

        public void Load(string file)
        {
            Rules = new List<IgnoreRule>();
            if (File.Exists(file))
            {
                try { Rules = new JavaScriptSerializer().Deserialize<List<IgnoreRule>>(File.ReadAllText(file, Encoding.UTF8)) ?? new List<IgnoreRule>(); }
                catch { Rules = new List<IgnoreRule>(); }
            }
            // Yeni sürümlerde eklenen hazır kuralları ekle (kullanıcının kapattıklarına dokunma)
            foreach (var b in Builtins())
                if (!Rules.Any(r => r.Builtin && r.Kind == b.Kind && r.Pattern.Equals(b.Pattern, StringComparison.OrdinalIgnoreCase)))
                    Rules.Add(b);
            Compile();
        }

        public void Save(string file)
        {
            File.WriteAllText(file, ToJson(Rules), Encoding.UTF8);
        }

        public static string ToJson(List<IgnoreRule> rules)
        {
            // Okunabilir olsun diye satır satır
            var js = new JavaScriptSerializer();
            return "[\r\n" + string.Join(",\r\n", rules.Select(r => "  " + js.Serialize(r))) + "\r\n]\r\n";
        }

        public static List<IgnoreRule> FromJson(string json) => new JavaScriptSerializer().Deserialize<List<IgnoreRule>>(json) ?? new List<IgnoreRule>();

        /// <summary>Windows'un kendi kendine sürekli yazdığı, kurulum takibinde gürültü olan yerler.</summary>
        public static List<IgnoreRule> Builtins()
        {
            var list = new List<IgnoreRule>();
            void K(string p, string note, bool on = true) => list.Add(new IgnoreRule { Kind = RuleKind.Key, Pattern = p, Note = note, Builtin = true, Enabled = on });
            void P(string p, string note, bool on = true) => list.Add(new IgnoreRule { Kind = RuleKind.Process, Pattern = p, Note = note, Builtin = true, Enabled = on });

            K(@"HKLM\SYSTEM\CurrentControlSet\Services\bam", "Arka plan etkinlik izleyicisi: çalışan her exe'yi kaydeder");
            K(@"HKLM\SOFTWARE\Microsoft\Cryptography\RNG", "Rastgele sayı tohumu, sürekli değişir");
            K(@"HKLM\SOFTWARE\Microsoft\Windows Defender", "Windows Defender durum ve tanımları");
            K(@"HKLM\SOFTWARE\Microsoft\Windows Defender Security Center", "Defender güvenlik merkezi");
            K(@"HKLM\SOFTWARE\Microsoft\Windows Search", "Arama dizinleyici");
            K(@"HKLM\SOFTWARE\Microsoft\DeliveryOptimization", "Teslim iyileştirme (Windows Update)");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization", "Teslim iyileştirme");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate", "Windows Update durumu");
            K(@"HKLM\SOFTWARE\Microsoft\WindowsUpdate", "Windows Update durumu");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Diagnostics\DiagTrack", "Telemetri");
            K(@"HKLM\SOFTWARE\Microsoft\SQMClient", "Kullanım istatistikleri");
            K(@"HKLM\SOFTWARE\Microsoft\Tracing", "RAS/WinINet izleme ayarları");
            K(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Prefetcher", "Önceden getirme");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State", "Grup ilkesi durumu");
            K(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList", "Ağ profilleri (bağlantı zamanları)");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Reliability", "Güvenilirlik izleyicisi");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SMI\Store", "Ayar deposu önbelleği");
            K(@"HKLM\SOFTWARE\Microsoft\Wbem\WDM", "WMI sürücü bilgisi önbelleği");
            K(@"HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting\TermReason", "Süreç sonlanma nedenleri");
            K(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\VolatileNotifications", "Geçici bildirim durumu");
            K(@"HKLM\SYSTEM\CurrentControlSet\Control\Nsi", "Ağ durumu (NSI)");
            K(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", "DHCP kira zamanları");
            K(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces", "IPv6 arabirim durumu");
            K(@"HKLM\SYSTEM\CurrentControlSet\Services\W32Time", "Saat eşitleme");
            K(@"HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\Probe", "DNS yoklama");
            K(@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "Güç durumu");
            K(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceContainers", "Aygıt kapsayıcı önbelleği");
            K(@"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Epoch", "Güvenlik duvarı sayacı");
            K(@"HKLM\SYSTEM\CurrentControlSet\Control\WMI\Autologger\EventLog-*", "Olay günlüğü oturum ayarları");
            K(@"HKLM\SYSTEM\CurrentControlSet\Services\iphlpsvc\Parameters", "IP yardımcı hizmeti durumu");
            K(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\Microsoft", "Windows'un kendi zamanlanmış görevleri", false);
            K(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing", "Windows bileşen servisi", false);

            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist", "Program başlatma sayaçları");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs", "Son açılan belgeler");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32", "Aç/Kaydet pencere geçmişi");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU", "Çalıştır geçmişi");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths", "Adres çubuğu geçmişi");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage", "Görev çubuğu kullanım sayaçları");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo", "Gezgin oturum durumu");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StreamMRU", "Gezgin pencere geçmişi");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Streams", "Gezgin pencere ayarları");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CloudStore", "Başlat/eylem merkezi önbelleği");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications", "Bildirim durumu");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Search", "Arama kutusu durumu");
            K(@"HKCU\Software\Microsoft\Windows\Shell\BagMRU", "Klasör görünüm geçmişi");
            K(@"HKCU\Software\Microsoft\Windows\Shell\Bags", "Klasör görünüm ayarları");
            K(@"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell", "Klasör görünümleri ve MuiCache");
            K(@"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant", "Uyumluluk yardımcısı: çalışan exe kaydı");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings\Connections", "Bağlantı ayarları önbelleği");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings\5.0\Cache", "IE/WinINet önbelleği");
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "Kabuk klasör önbelleği", false);
            K(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable", "Gezgin geçici önbelleği");
            K(@"HKU\.DEFAULT\Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable", "Varsayılan kullanıcı gezgin önbelleği");

            K(@"\REGISTRY\A", "Uygulama kovanları (Amcache, Mağaza uygulamaları; özel dosyalar)");

            P("MsMpEng.exe", "Windows Defender motoru");
            P("MpCmdRun.exe", "Defender komut aracı");
            P("SearchIndexer.exe", "Arama dizinleyici");
            P("SearchProtocolHost.exe", "Arama dizinleyici yardımcısı");
            P("SearchFilterHost.exe", "Arama dizinleyici yardımcısı");
            P("CompatTelRunner.exe", "Uyumluluk telemetrisi");
            P("MoUsoCoreWorker.exe", "Windows Update çalışanı", false);
            P("TiWorker.exe", "Windows Update kurucusu", false);
            P("Registry", "Çekirdek kayıt defteri süreci", false);
            return list;
        }
    }
}
