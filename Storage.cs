using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MetroKafe.RegMon
{
    /// <summary>Bir kayıt oturumunun özeti (info.json).</summary>
    class SessionInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }        // "Canlı" | "Fark"
        public DateTime Started { get; set; }
        public DateTime? Ended { get; set; }
        public long Count { get; set; }
        public string Note { get; set; }

        public const string Live = "Canlı", Diff = "Fark";
    }

    /// <summary>
    /// Bir oturumun kayıtları: records.bin (ardışık ikili kayıtlar) + records.idx (int64 konumlar).
    /// Milyonlarca kaydı belleğe almadan sayfa sayfa okumaya izin verir; yazarken de okunabilir.
    /// </summary>
    sealed class SessionStore : IDisposable
    {
        public readonly string Dir;
        public SessionInfo Info;

        readonly object sync = new object();
        readonly List<long> offsets = new List<long>();
        FileStream bin, readBin;
        BinaryWriter writer;
        long flushedLength;
        int savedIdx;
        readonly bool writable;
        readonly Dictionary<int, ChangeRecord[]> pages = new Dictionary<int, ChangeRecord[]>();
        readonly LinkedList<int> pageOrder = new LinkedList<int>();
        const int PageSize = 256, MaxPages = 64;

        string BinPath => Path.Combine(Dir, "records.bin");
        string IdxPath => Path.Combine(Dir, "records.idx");
        string InfoPath => Path.Combine(Dir, "info.json");

        SessionStore(string dir, bool writable)
        {
            Dir = dir;
            this.writable = writable;
        }

        /// <summary>Yeni oturum klasörü oluşturur.</summary>
        public static SessionStore Create(string root, string type, string name)
        {
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + (type == SessionInfo.Live ? "canli" : "fark");
            string dir = Path.Combine(root, id);
            for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(root, id + "-" + i);
            Directory.CreateDirectory(dir);
            var s = new SessionStore(dir, true)
            {
                Info = new SessionInfo { Id = Path.GetFileName(dir), Name = name, Type = type, Started = DateTime.Now }
            };
            s.bin = new FileStream(s.BinPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
            s.writer = new BinaryWriter(s.bin, Encoding.UTF8);
            s.readBin = new FileStream(s.BinPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 12);
            File.WriteAllBytes(s.IdxPath, new byte[0]);
            s.SaveInfo();
            return s;
        }

        /// <summary>Var olan oturumu salt okunur açar.</summary>
        public static SessionStore Open(string dir)
        {
            var s = new SessionStore(dir, false);
            s.Info = LoadInfo(dir) ?? new SessionInfo { Id = Path.GetFileName(dir), Name = Path.GetFileName(dir), Type = "?" };
            s.readBin = new FileStream(s.BinPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 12);
            s.flushedLength = s.readBin.Length;
            s.LoadIndex();
            return s;
        }

        public static SessionInfo LoadInfo(string dir)
        {
            try
            {
                var i = new JavaScriptSerializer().Deserialize<SessionInfo>(File.ReadAllText(Path.Combine(dir, "info.json"), Encoding.UTF8));
                // JavaScriptSerializer tarihleri UTC'ye çevirir
                i.Started = i.Started.ToLocalTime();
                if (i.Ended.HasValue) i.Ended = i.Ended.Value.ToLocalTime();
                return i;
            }
            catch { return null; }
        }

        void LoadIndex()
        {
            long binLen = readBin.Length;
            if (File.Exists(IdxPath))
            {
                var raw = File.ReadAllBytes(IdxPath);
                for (int i = 0; i + 8 <= raw.Length; i += 8)
                {
                    long o = BitConverter.ToInt64(raw, i);
                    if (o >= binLen) break;
                    offsets.Add(o);
                }
            }
            // Dizin eksikse (ör. program kapanmadan kesildi) kalan kayıtları tarayarak tamamla
            long pos = offsets.Count == 0 ? 0 : -1;
            if (offsets.Count > 0)
            {
                readBin.Position = offsets[offsets.Count - 1];
                try { ChangeRecord.Read(new BinaryReader(readBin, Encoding.UTF8, true)); pos = readBin.Position; }
                catch { offsets.RemoveAt(offsets.Count - 1); pos = offsets.Count == 0 ? 0 : -1; }
            }
            if (pos >= 0)
            {
                var br = new BinaryReader(readBin, Encoding.UTF8, true);
                readBin.Position = pos;
                while (readBin.Position < binLen)
                {
                    long start = readBin.Position;
                    try { ChangeRecord.Read(br); offsets.Add(start); }
                    catch { break; }
                }
            }
        }

        public int Count { get { lock (sync) return offsets.Count; } }

        public void Append(ChangeRecord r)
        {
            lock (sync)
            {
                offsets.Add(bin.Position);
                r.Write(writer);
            }
        }

        /// <summary>Tamponları diske yazar ve dizini günceller (yaklaşık saniyede bir çağrılır).</summary>
        public void Flush()
        {
            if (!writable) return;
            lock (sync)
            {
                writer.Flush();
                bin.Flush();
                flushedLength = bin.Position;
                if (savedIdx < offsets.Count)
                {
                    using (var f = new FileStream(IdxPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        var buf = new byte[(offsets.Count - savedIdx) * 8];
                        for (int i = savedIdx; i < offsets.Count; i++)
                            Buffer.BlockCopy(BitConverter.GetBytes(offsets[i]), 0, buf, (i - savedIdx) * 8, 8);
                        f.Write(buf, 0, buf.Length);
                    }
                    savedIdx = offsets.Count;
                }
                Info.Count = offsets.Count;
                SaveInfo();
            }
        }

        public void SaveInfo()
        {
            try { File.WriteAllText(InfoPath, new JavaScriptSerializer().Serialize(Info), Encoding.UTF8); } catch { }
        }

        public ChangeRecord Get(int index)
        {
            lock (sync)
            {
                if (index < 0 || index >= offsets.Count) return null;
                int page = index / PageSize;
                if (!pages.TryGetValue(page, out var arr) || arr[index % PageSize] == null)
                {
                    if (writable && offsets[index] >= flushedLength) { writer.Flush(); bin.Flush(); flushedLength = bin.Position; }
                    if (arr == null)
                    {
                        arr = new ChangeRecord[PageSize];
                        pages[page] = arr;
                        pageOrder.AddFirst(page);
                        if (pageOrder.Count > MaxPages) { pages.Remove(pageOrder.Last.Value); pageOrder.RemoveLast(); }
                    }
                    var br = new BinaryReader(readBin, Encoding.UTF8, true);
                    int first = page * PageSize, last = Math.Min(offsets.Count, first + PageSize);
                    readBin.Position = offsets[first];
                    for (int i = first; i < last; i++)
                    {
                        if (writable && offsets[i] >= flushedLength) break;
                        if (readBin.Position != offsets[i]) readBin.Position = offsets[i];
                        arr[i - first] = ChangeRecord.Read(br);
                    }
                }
                return arr[index % PageSize];
            }
        }

        /// <summary>Tüm kayıtları sırayla gezer (arama/dışa aktarma). Yazılmakta olan oturumda o ana kadarkileri gezer.</summary>
        public IEnumerable<(int index, ChangeRecord rec)> Scan(CancellationToken ct = default, int start = 0)
        {
            int count;
            long startPos;
            lock (sync)
            {
                if (writable) { writer.Flush(); bin.Flush(); flushedLength = bin.Position; }
                count = offsets.Count;
                if (start >= count) yield break;
                startPos = offsets[start];
            }
            using (var fs = new FileStream(BinPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            using (var br = new BinaryReader(fs, Encoding.UTF8))
            {
                fs.Position = startPos;
                for (int i = start; i < count; i++)
                {
                    if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                    ChangeRecord r;
                    try { r = ChangeRecord.Read(br); }
                    catch (EndOfStreamException) { yield break; }
                    yield return (i, r);
                }
            }
        }

        public void Finish()
        {
            if (!writable) return;
            Info.Ended = DateTime.Now;
            Flush();
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (writable && writer != null) { try { Finish(); } catch { } writer.Dispose(); writer = null; }
                readBin?.Dispose();
                readBin = null;
            }
        }

        // ------------------------------------------------------------ oturum listesi

        public static List<(string dir, SessionInfo info)> List(string root)
        {
            var list = new List<(string, SessionInfo)>();
            if (!Directory.Exists(root)) return list;
            foreach (var d in Directory.GetDirectories(root))
            {
                if (!File.Exists(Path.Combine(d, "records.bin"))) continue;
                var info = LoadInfo(d) ?? new SessionInfo { Id = Path.GetFileName(d), Name = Path.GetFileName(d), Type = "?" };
                list.Add((d, info));
            }
            return list.OrderByDescending(x => x.Item2.Started).ToList();
        }

        public static long DirSize(string dir)
        {
            try { return new DirectoryInfo(dir).GetFiles().Sum(f => f.Length); } catch { return 0; }
        }
    }
}
