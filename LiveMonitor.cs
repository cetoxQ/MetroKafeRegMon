using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace MetroKafe.RegMon
{
    class LiveOptions
    {
        /// <summary>Yalnızca bu süreçler (virgül/satır ile ayrılmış, * joker). Boş = tüm süreçler.</summary>
        public string Processes { get; set; } = "";
        public bool IncludeChildren { get; set; } = true;
        /// <summary>Önceki değeri bilinen ve aynısı yeniden yazılan değerleri kaydetme.</summary>
        public bool HideSameValue { get; set; } = true;
    }

    /// <summary>
    /// Canlı izleme. Klasik çekirdek kayıt olayları (EVENT_TRACE_FLAG_REGISTRY) anahtarları KCB adresiyle verir;
    /// adresler KCBCreate/KCBDelete olaylarından ve kısa ömürlü bir "rundown" oturumundan öğrenilen tam
    /// adlara çevrilir. Yeni anahtar mı açılan mı ayrımı Microsoft-Windows-Kernel-Registry'deki
    /// CreateKey.Disposition alanından, aynı iş parçacığındaki olay eşleştirilerek alınır.
    /// </summary>
    sealed class LiveMonitor : IDisposable
    {
        public class Stats
        {
            public long Received, Recorded, Ignored, SameValue, Filtered, Unresolved, Pending;
            public uint Lost;
            public int KnownKeys, Processes;
        }

        readonly RuleSet rules;
        readonly LiveOptions opts;
        readonly SessionStore store;
        readonly int selfPid = Process.GetCurrentProcess().Id;
        EtwSession session;
        Timer flushTimer;
        volatile bool running;

        readonly object sync = new object();
        readonly Dictionary<ulong, string> kcb = new Dictionary<ulong, string>();           // KCB → çekirdek adı
        readonly Dictionary<int, ProcInfo> procs = new Dictionary<int, ProcInfo>();
        readonly Dictionary<string, (int type, byte[] data)> valueCache = new Dictionary<string, (int, byte[])>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> createdKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> caseCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, List<CreateInfo>> manifestCreates = new Dictionary<int, List<CreateInfo>>();
        readonly Dictionary<int, List<CreateInfo>> classicCreates = new Dictionary<int, List<CreateInfo>>();
        readonly List<EtwEvent> pending = new List<EtwEvent>();
        readonly Stats stats = new Stats();
        Regex procFilter;
        HashSet<string> procFilterNames;
        DateTime lastRundown = DateTime.MinValue;
        int rundownRunning;

        class ProcInfo { public string Name; public int Parent; public string CommandLine; public DateTime Start; }
        class CreateInfo { public DateTime Time; public string Rel; public int Disposition; public string FullKernel; public int Pid; }

        public event Action<Exception> Failed;

        public LiveMonitor(RuleSet rules, LiveOptions opts, SessionStore store)
        {
            this.rules = rules;
            this.opts = opts;
            this.store = store;
            var names = (opts.Processes ?? "").Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (names.Count > 0)
            {
                procFilterNames = new HashSet<string>(names.Where(n => !n.Contains('*')), StringComparer.OrdinalIgnoreCase);
                foreach (var n in names.Where(n => !n.Contains('*') && !n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList())
                    procFilterNames.Add(n + ".exe");
                var wild = names.Where(n => n.Contains('*')).Select(n => "^" + Regex.Escape(n).Replace(@"\*", ".*") + "$").ToList();
                if (wild.Count > 0) procFilter = new Regex(string.Join("|", wild), RegexOptions.IgnoreCase);
            }
        }

        public bool Running => running;

        public Stats GetStats()
        {
            lock (sync)
            {
                stats.KnownKeys = kcb.Count;
                stats.Processes = procs.Count;
                stats.Pending = pending.Count;
            }
            try { stats.Lost = session?.EventsLost ?? 0; } catch { }
            return stats;
        }

        public void Start()
        {
            session = new EtwSession();
            session.Filter = (g, id, op) =>
                g == EtwSession.RegistryClassic ? (op == 10 || op == 12 || op == 14 || op == 15 || op == 22 || op == 23)
                : g == EtwSession.ProcessClassic ? (op == 1 || op == 2 || op == 3)
                : g == EtwSession.KernelRegistry && id == 1;
            session.EventReceived += OnEvent;
            session.Stopped += ex => { if (running && ex != null) Failed?.Invoke(ex); };
            session.Start(EtwSession.FlagRegistry | EtwSession.FlagProcess, (EtwSession.KernelRegistry, 0x1000 /*CreateKey*/));
            running = true;
            Rundown();
            flushTimer = new Timer(_ => Tick(), null, 1000, 1000);
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            flushTimer?.Dispose();
            session?.Stop();
            session = null;
            lock (sync) { ResolvePending(true); }
            store.Finish();
        }

        public void Dispose() => Stop();

        void Tick()
        {
            try
            {
                lock (sync)
                {
                    if (pending.Count > 0 && rundownRunning == 0 && (DateTime.Now - lastRundown).TotalSeconds > 2)
                        ThreadPool.QueueUserWorkItem(_ => Rundown());
                    ExpireCreates();
                }
                store.Flush();
            }
            catch { }
        }

        // ------------------------------------------------------------ KCB rundown

        /// <summary>Kısa bir sistem kaydedici oturumu açıp kapatarak önbellekteki tüm KCB adlarını öğrenir.</summary>
        void Rundown()
        {
            if (Interlocked.Exchange(ref rundownRunning, 1) == 1) return;
            try
            {
                var found = new Dictionary<ulong, string>();
                using (var probe = new EtwSession(EtwSession.DefaultName + "-KCB"))
                {
                    probe.Filter = (g, id, op) => g == EtwSession.RegistryClassic && (op == 24 || op == 25);
                    probe.EventReceived += e =>
                    {
                        string n = e.Str("KeyName");
                        if (!string.IsNullOrEmpty(n)) lock (found) found[e.Num("KeyHandle")] = n;
                    };
                    probe.Start(EtwSession.FlagRegistry);
                    probe.Stop();
                }
                lock (sync)
                {
                    foreach (var kv in found)
                        if (!kcb.ContainsKey(kv.Key)) kcb[kv.Key] = kv.Value;
                    lastRundown = DateTime.Now;
                    ResolvePending(false);
                }
            }
            catch (Exception ex) { Trace.WriteLine("KCB rundown: " + ex.Message); }
            finally { Interlocked.Exchange(ref rundownRunning, 0); }
        }

        void ResolvePending(bool final)
        {
            if (pending.Count == 0) return;
            var list = pending.ToList();
            pending.Clear();
            foreach (var e in list) Handle(e, final ? 2 : 1);
        }

        // ------------------------------------------------------------ olaylar

        void OnEvent(EtwEvent e)
        {
            lock (sync)
            {
                stats.Received++;
                try { Handle(e, 0); }
                catch (Exception ex) { Trace.WriteLine("Olay: " + ex.Message); }
            }
        }

        /// <param name="attempt">0 = ilk, 1 = rundown sonrası, 2 = son (çözülemezse yine de kaydet)</param>
        void Handle(EtwEvent e, int attempt)
        {
            if (e.Provider == EtwSession.ProcessClassic) { HandleProcess(e); return; }
            if (e.Provider == EtwSession.KernelRegistry) { HandleManifestCreate(e); return; }

            switch (e.Opcode)
            {
                case 22: // KCBCreate
                    kcb[e.Num("KeyHandle")] = e.Str("KeyName");
                    return;
                case 23: // KCBDelete
                    kcb.Remove(e.Num("KeyHandle"));
                    return;
            }

            if (e.Num("Status") != 0 || e.ProcessId == selfPid) return;
            ulong handle = e.Num("KeyHandle");
            string name = e.Str("KeyName") ?? "";

            string keyKernel;
            if (e.Opcode == 10) // Create: KeyHandle = taban anahtar, KeyName = göreli yol
            {
                if (handle == 0) keyKernel = name;
                else if (kcb.TryGetValue(handle, out var b)) keyKernel = b + "\\" + name;
                else keyKernel = null;
            }
            else keyKernel = handle != 0 && kcb.TryGetValue(handle, out var k) ? k : null;

            if (keyKernel == null)
            {
                if (attempt < 2) { if (pending.Count < 100000) pending.Add(e); return; }
                stats.Unresolved++;
                keyKernel = $"(çözülemeyen anahtar 0x{handle:x})" + (e.Opcode == 10 ? "\\" + name : "");
            }

            switch (e.Opcode)
            {
                case 10:
                    MatchCreate(new CreateInfo { Time = e.Time, Rel = name, FullKernel = keyKernel, Pid = e.ProcessId }, e.ThreadId, classic: true);
                    break;
                case 12: // DeleteKey
                    Record(e, ChangeKind.KeyDeleted, keyKernel, null);
                    break;
                case 14: // SetValue
                    Record(e, ChangeKind.ValueSet, keyKernel, name);
                    break;
                case 15: // DeleteValue
                    Record(e, ChangeKind.ValueDeleted, keyKernel, name);
                    break;
            }
        }

        void HandleManifestCreate(EtwEvent e)
        {
            if (e.Num("Status") != 0 || e.ProcessId == selfPid) return;
            MatchCreate(new CreateInfo { Time = e.Time, Rel = e.Str("RelativeName") ?? "", Disposition = (int)e.Num("Disposition"), Pid = e.ProcessId }, e.ThreadId, classic: false);
        }

        /// <summary>Aynı iş parçacığındaki klasik Create (tam yol) ile manifest CreateKey (Disposition) olaylarını eşleştirir.</summary>
        void MatchCreate(CreateInfo c, int tid, bool classic)
        {
            var other = classic ? manifestCreates : classicCreates;
            if (other.TryGetValue(tid, out var list))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var o = list[i];
                    if (Math.Abs((o.Time - c.Time).TotalMilliseconds) < 100 && o.Rel.Equals(c.Rel, StringComparison.OrdinalIgnoreCase))
                    {
                        list.RemoveAt(i);
                        var full = classic ? c : o;
                        var man = classic ? o : c;
                        if (man.Disposition == 1) RecordCreate(full);
                        return;
                    }
                }
            }
            var mine = classic ? classicCreates : manifestCreates;
            if (!mine.TryGetValue(tid, out var own)) mine[tid] = own = new List<CreateInfo>();
            own.Add(c);
            if (own.Count > 32) own.RemoveAt(0);
        }

        void ExpireCreates()
        {
            var limit = DateTime.Now.AddSeconds(-5);
            foreach (var d in new[] { manifestCreates, classicCreates })
                foreach (var tid in d.Keys.ToList())
                {
                    d[tid].RemoveAll(x => x.Time < limit);
                    if (d[tid].Count == 0) d.Remove(tid);
                }
        }

        void RecordCreate(CreateInfo c)
        {
            var e = new EtwEvent { ProcessId = c.Pid, Time = c.Time };
            Record(e, ChangeKind.KeyCreated, c.FullKernel, null);
        }

        void Record(EtwEvent e, ChangeKind kind, string keyKernel, string value)
        {
            string key = FixCase(RegNative.FromKernel(keyKernel));
            var r = new ChangeRecord { Time = e.Time, Kind = kind, Pid = e.ProcessId, Process = ProcName(e.ProcessId), Key = key, Value = value };

            if (!ProcessIncluded(e.ProcessId)) { stats.Filtered++; return; }
            if (rules.Ignored(r)) { stats.Ignored++; return; }

            string cacheKey = value == null ? null : key + "\0" + value;
            switch (kind)
            {
                case ChangeKind.KeyCreated:
                    createdKeys.Add(key);
                    break;
                case ChangeKind.ValueSet:
                {
                    bool had = valueCache.TryGetValue(cacheKey, out var old);
                    if (RegNative.TryRead(key, value, out var now)) { r.NewType = now.Type; r.NewData = now.Data; }
                    if (had)
                    {
                        if (r.NewData != null && opts.HideSameValue && RegFormat.SameData(old.type, old.data, r.NewType, r.NewData)) { stats.SameValue++; return; }
                        r.OldType = old.type;
                        r.OldData = old.data;
                        r.Kind = ChangeKind.ValueChanged;
                    }
                    else if (createdKeys.Contains(key)) r.Kind = ChangeKind.ValueAdded;
                    if (r.NewData != null) Remember(cacheKey, r.NewType, r.NewData);
                    break;
                }
                case ChangeKind.ValueDeleted:
                    if (valueCache.TryGetValue(cacheKey, out var prev)) { r.OldType = prev.type; r.OldData = prev.data; valueCache.Remove(cacheKey); }
                    break;
                case ChangeKind.KeyDeleted:
                    createdKeys.Remove(key);
                    break;
            }
            store.Append(r);
            stats.Recorded++;
        }

        void Remember(string cacheKey, int type, byte[] data)
        {
            if (valueCache.Count > 300000) valueCache.Clear();
            valueCache[cacheKey] = (type, data);
        }

        /// <summary>
        /// Çekirdek adları büyük harfli gelir; her bölümü kovandaki yazılışıyla değiştirir.
        /// Bağlantı anahtarlarında (CurrentControlSet, Software\Classes) okunan ad farklı olacağından
        /// yalnızca harf farkı olan adlar kabul edilir. Silinmiş bölümler olduğu gibi kalır.
        /// </summary>
        string FixCase(string path)
        {
            if (caseCache.TryGetValue(path, out var c)) return c;
            int slash = path.LastIndexOf('\\');
            if (slash < 0) return path;
            string parent = FixCase(path.Substring(0, slash));
            string own = path.Substring(slash + 1);
            string stored = RegNative.StoredName(path);
            if (stored != null && stored.Equals(own, StringComparison.OrdinalIgnoreCase)) own = stored;
            string result = parent + "\\" + own;
            if (caseCache.Count > 200000) caseCache.Clear();
            // Silinmiş anahtarları önbelleğe alma: yeniden oluşturulursa doğru yazılışı alınsın
            if (stored != null) caseCache[path] = result;
            return result;
        }

        // ------------------------------------------------------------ süreçler

        void HandleProcess(EtwEvent e)
        {
            int pid = (int)e.Num("ProcessId");
            if (e.Opcode == 2) return; // bitiş: geç gelen olaylar için kaydı tut; PID yeniden kullanılırsa üzerine yazılır
            string image = e.Str("ImageFileName") ?? "";
            procs[pid] = new ProcInfo
            {
                Name = System.IO.Path.GetFileName(image),
                Parent = (int)e.Num("ParentId"),
                CommandLine = e.Str("CommandLine"),
                Start = e.Time,
            };
            included.Clear();
        }

        string ProcName(int pid)
        {
            if (procs.TryGetValue(pid, out var p)) return p.Name;
            if (pid == 4) return "System";
            try
            {
                string n = Process.GetProcessById(pid).ProcessName + ".exe";
                procs[pid] = new ProcInfo { Name = n };
                return n;
            }
            catch { return "PID " + pid; }
        }

        readonly Dictionary<int, bool> included = new Dictionary<int, bool>();

        bool ProcessIncluded(int pid)
        {
            if (procFilterNames == null && procFilter == null) return true;
            if (included.TryGetValue(pid, out var v)) return v;
            bool result = false;
            int cur = pid;
            var seen = new HashSet<int>();
            while (seen.Add(cur))
            {
                string n = ProcName(cur);
                if (procFilterNames.Contains(n) || (procFilter != null && procFilter.IsMatch(n))) { result = true; break; }
                if (!opts.IncludeChildren || !procs.TryGetValue(cur, out var p) || p.Parent == 0 || p.Parent == cur) break;
                // Ebeveyn, çocuktan sonra başlamışsa PID yeniden kullanılmıştır: zincir kopar
                if (procs.TryGetValue(p.Parent, out var pp) && pp.Start > p.Start && p.Start != default) break;
                cur = p.Parent;
            }
            included[pid] = result;
            return result;
        }
    }
}
