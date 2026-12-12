using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace MetroKafe.RegMon
{
    class AppConfig
    {
        public LiveOptions Live { get; set; } = new LiveOptions();
        public string SnapshotRoots { get; set; } = string.Join("\r\n", Snapshot.DefaultRoots);
        public bool CheckUpdatesOnStart { get; set; } = true;
        public string UpdateRepo { get; set; } = "cetoxQ/MetroKafeRegMon";
        public string LastUpdateCheck { get; set; } = "";
        public bool AutoScroll { get; set; } = true;
        public bool HideIgnored { get; set; } = true;
    }

    /// <summary>Uygulama durumu: veri klasörü, ayarlar, yoksayma kuralları ve günlük.</summary>
    class AppCtx
    {
        public static readonly Version AppVersion = Normalize(Assembly.GetExecutingAssembly().GetName().Version);
        static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        public readonly string DataDir, SessionsDir, SnapshotsDir;
        public AppConfig Config = new AppConfig();
        public readonly RuleSet Rules = new RuleSet();

        string ConfigFile => Path.Combine(DataDir, "ayarlar.json");
        public string RulesFile => Path.Combine(DataDir, "yoksay.json");
        string LogFile => Path.Combine(DataDir, "MetroKafeRegMon.log");

        public AppCtx(string dataDir)
        {
            DataDir = Path.GetFullPath(dataDir);
            SessionsDir = Path.Combine(DataDir, "Oturumlar");
            SnapshotsDir = Path.Combine(DataDir, "Goruntuler");
            Directory.CreateDirectory(SessionsDir);
            Directory.CreateDirectory(SnapshotsDir);
            try
            {
                if (File.Exists(ConfigFile))
                    Config = new JavaScriptSerializer().Deserialize<AppConfig>(File.ReadAllText(ConfigFile, Encoding.UTF8)) ?? new AppConfig();
            }
            catch (Exception ex) { Log("Ayarlar okunamadı: " + ex.Message); }
            if (Config.Live == null) Config.Live = new LiveOptions();
            Rules.Load(RulesFile);
            if (!File.Exists(RulesFile)) SaveRules();
        }

        public void SaveConfig()
        {
            try { File.WriteAllText(ConfigFile, new JavaScriptSerializer().Serialize(Config), Encoding.UTF8); }
            catch (Exception ex) { Log("Ayarlar kaydedilemedi: " + ex.Message); }
        }

        public void SaveRules()
        {
            try { Rules.Save(RulesFile); }
            catch (Exception ex) { Log("Kurallar kaydedilemedi: " + ex.Message); }
        }

        readonly object logLock = new object();
        public void Log(string msg)
        {
            try
            {
                lock (logLock)
                {
                    var fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024) File.Delete(LogFile);
                    File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
