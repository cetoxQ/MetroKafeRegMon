using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MetroKafe.RegMon
{
    class SnapshotInfo
    {
        public string Name { get; set; }
        public DateTime Created { get; set; }
        public string[] Roots { get; set; }
        public long Keys { get; set; }
        public long Values { get; set; }
        public long Denied { get; set; }
        public double Seconds { get; set; }
        public string Note { get; set; }
        [ScriptIgnore] public string File;
    }

    class KeyNode
    {
        public string Path;
        public long LastWrite;
        public List<RegValue> Values;
    }

    /// <summary>
    /// Kayıt defteri anlık görüntüsü: anahtarlar derinlik öncelikli ve <see cref="PathComparer"/>
    /// sırasıyla yazılır; böylece iki görüntü belleğe alınmadan, akış halinde karşılaştırılabilir.
    /// </summary>
    static class Snapshot
    {
        public const string Ext = ".mkrs";
        const string Magic = "MKRS1";

        public static readonly string[] DefaultRoots = { @"HKLM\SOFTWARE", @"HKLM\SYSTEM", "HKCU", "HKU" };

        public class Progress
        {
            public long Keys, Values, Denied;
            public string Current;
        }

        /// <summary>Görüntü alır; dosya yolunu ve özetini döndürür.</summary>
        public static SnapshotInfo Capture(string file, string name, IEnumerable<string> roots, Progress progress, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            var rootList = roots.Select(r => RegNative.ToShort(r.Trim().TrimEnd('\\'))).Where(r => r.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // İç içe kökleri ayıkla (HKLM ve HKLM\SOFTWARE birlikte verilirse)
            rootList = rootList.Where(r => !rootList.Any(o => !o.Equals(r, StringComparison.OrdinalIgnoreCase) && RegNative.IsUnder(r, o))).ToList();
            rootList.Sort(PathComparer.Instance);

            var info = new SnapshotInfo { Name = name, Created = DateTime.Now, Roots = rootList.ToArray(), File = file };
            string tmp = file + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var head = new BinaryWriter(fs, Encoding.UTF8, true);
                    head.Write(Magic);
                    head.Flush();
                    using (var z = new DeflateStream(fs, CompressionLevel.Fastest, true))
                    using (var bs = new BufferedStream(z, 1 << 16))
                    using (var w = new BinaryWriter(bs, Encoding.UTF8))
                    {
                        foreach (var root in rootList) Walk(root, w, progress, ct);
                        w.Write((byte)0);
                    }
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
            info.Keys = progress.Keys;
            info.Values = progress.Values;
            info.Denied = progress.Denied;
            info.Seconds = Math.Round(sw.Elapsed.TotalSeconds, 1);
            SaveInfo(info);
            return info;
        }

        static void Walk(string root, BinaryWriter w, Progress progress, CancellationToken ct)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            string sid = RegNative.CurrentSid;
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string path = stack.Pop();
                using (var h = RegNative.Open(path))
                {
                    if (h == null) { progress.Denied++; continue; }
                    var values = RegNative.Values(h);
                    w.Write((byte)1);
                    w.Write(path);
                    w.Write(RegNative.LastWrite(h));
                    w.Write(values.Count);
                    foreach (var v in values)
                    {
                        w.Write(v.Name);
                        w.Write(v.Type);
                        w.Write(v.Data.Length);
                        w.Write(v.Data);
                    }
                    progress.Keys++;
                    progress.Values += values.Count;
                    if ((progress.Keys & 255) == 0) progress.Current = path;

                    var subs = RegNative.SubKeys(h);
                    subs.Sort(PathComparer.Instance);
                    // Ters sırayla yığına at ki küçük olan önce çıksın
                    for (int i = subs.Count - 1; i >= 0; i--)
                    {
                        string s = subs[i];
                        if (Skip(path, s, sid)) continue;
                        stack.Push(path + "\\" + s);
                    }
                }
            }
        }

        /// <summary>Kopya içerik gösteren bağlantılar: aynı veriyi iki kez taramamak için.</summary>
        static bool Skip(string parent, string child, string sid)
        {
            if (parent.Equals(@"HKLM\SYSTEM", StringComparison.OrdinalIgnoreCase))
                return child.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase); // CurrentControlSet yeterli
            if (parent.Equals("HKU", StringComparison.OrdinalIgnoreCase))
                return child.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase) ||   // = .DEFAULT (çekirdek .DEFAULT adını kullanır)
                       child.Equals(sid, StringComparison.OrdinalIgnoreCase) ||          // = HKCU
                       child.Equals(sid + "_Classes", StringComparison.OrdinalIgnoreCase); // = HKCU\Software\Classes
            return false;
        }

        public static IEnumerable<KeyNode> Read(string file)
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                var head = new BinaryReader(fs, Encoding.UTF8, true);
                if (head.ReadString() != Magic) throw new InvalidDataException("Geçersiz görüntü dosyası: " + Path.GetFileName(file));
                using (var z = new DeflateStream(fs, CompressionMode.Decompress))
                using (var bs = new BufferedStream(z, 1 << 16))
                using (var r = new BinaryReader(bs, Encoding.UTF8))
                {
                    while (r.ReadByte() == 1)
                    {
                        var k = new KeyNode { Path = r.ReadString(), LastWrite = r.ReadInt64() };
                        int n = r.ReadInt32();
                        k.Values = new List<RegValue>(n);
                        for (int i = 0; i < n; i++)
                        {
                            var v = new RegValue { Name = r.ReadString(), Type = r.ReadInt32() };
                            v.Data = r.ReadBytes(r.ReadInt32());
                            k.Values.Add(v);
                        }
                        yield return k;
                    }
                }
            }
        }

        // ------------------------------------------------------------ karşılaştırma

        public class DiffStats
        {
            public long KeysAdded, KeysDeleted, ValuesAdded, ValuesChanged, ValuesDeleted, Ignored, KeysCompared;
            public long Total => KeysAdded + KeysDeleted + ValuesAdded + ValuesChanged + ValuesDeleted;
            public override string ToString() =>
                $"{KeysAdded} anahtar eklendi, {KeysDeleted} anahtar silindi, {ValuesAdded} değer eklendi, {ValuesChanged} değer değişti, {ValuesDeleted} değer silindi" +
                (Ignored > 0 ? $" (+{Ignored} yoksayılan)" : "");
        }

        /// <summary>İki görüntüyü karşılaştırıp farkları <paramref name="output"/>'a yazar.</summary>
        public static DiffStats Diff(string beforeFile, string afterFile, RuleSet rules, SessionStore output, Action<long> progress, CancellationToken ct)
        {
            var st = new DiffStats();
            DateTime time = LoadInfo(afterFile)?.Created ?? DateTime.Now;
            // Kök listeleri farklıysa yalnızca ikisinde de taranan alanlar karşılaştırılır
            var rootsA = LoadInfo(beforeFile)?.Roots;
            var rootsB = LoadInfo(afterFile)?.Roots;
            bool InBoth(string path) =>
                (rootsA == null || rootsA.Any(r => RegNative.IsUnder(path, r))) &&
                (rootsB == null || rootsB.Any(r => RegNative.IsUnder(path, r)));

            // Yoksayılanlar da kaydedilir (görüntüleyicide "Yoksayılanları gizle" ile açılıp kapanır); yalnızca sayılır
            void Emit(ChangeRecord r)
            {
                r.Time = time;
                output.Append(r);
                if (rules != null && rules.Ignored(r)) { st.Ignored++; return; }
                switch (r.Kind)
                {
                    case ChangeKind.KeyCreated: st.KeysAdded++; break;
                    case ChangeKind.KeyDeleted: st.KeysDeleted++; break;
                    case ChangeKind.ValueAdded: st.ValuesAdded++; break;
                    case ChangeKind.ValueChanged: st.ValuesChanged++; break;
                    case ChangeKind.ValueDeleted: st.ValuesDeleted++; break;
                }
            }

            void Added(KeyNode k)
            {
                if (!InBoth(k.Path)) return;
                Emit(new ChangeRecord { Kind = ChangeKind.KeyCreated, Key = k.Path });
                foreach (var v in k.Values)
                    Emit(new ChangeRecord { Kind = ChangeKind.ValueAdded, Key = k.Path, Value = v.Name, NewType = v.Type, NewData = v.Data });
            }

            void Deleted(KeyNode k)
            {
                if (!InBoth(k.Path)) return;
                Emit(new ChangeRecord { Kind = ChangeKind.KeyDeleted, Key = k.Path });
                foreach (var v in k.Values)
                    Emit(new ChangeRecord { Kind = ChangeKind.ValueDeleted, Key = k.Path, Value = v.Name, OldType = v.Type, OldData = v.Data });
            }

            using (var a = Read(beforeFile).GetEnumerator())
            using (var b = Read(afterFile).GetEnumerator())
            {
                bool ha = a.MoveNext(), hb = b.MoveNext();
                while (ha || hb)
                {
                    if ((++st.KeysCompared & 4095) == 0) { ct.ThrowIfCancellationRequested(); progress?.Invoke(st.KeysCompared); }
                    int c = !ha ? 1 : !hb ? -1 : PathComparer.Instance.Compare(a.Current.Path, b.Current.Path);
                    if (c < 0) { Deleted(a.Current); ha = a.MoveNext(); }
                    else if (c > 0) { Added(b.Current); hb = b.MoveNext(); }
                    else
                    {
                        CompareValues(a.Current, b.Current, Emit);
                        ha = a.MoveNext();
                        hb = b.MoveNext();
                    }
                }
            }
            return st;
        }

        static void CompareValues(KeyNode a, KeyNode b, Action<ChangeRecord> emit)
        {
            if (a.Values.Count == 0 && b.Values.Count == 0) return;
            var old = new Dictionary<string, RegValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in a.Values) old[v.Name] = v;
            foreach (var v in b.Values)
            {
                if (old.TryGetValue(v.Name, out var o))
                {
                    old.Remove(v.Name);
                    if (!RegFormat.SameData(o.Type, o.Data, v.Type, v.Data))
                        emit(new ChangeRecord { Kind = ChangeKind.ValueChanged, Key = b.Path, Value = v.Name, NewType = v.Type, NewData = v.Data, OldType = o.Type, OldData = o.Data });
                }
                else emit(new ChangeRecord { Kind = ChangeKind.ValueAdded, Key = b.Path, Value = v.Name, NewType = v.Type, NewData = v.Data });
            }
            foreach (var o in a.Values)
                if (old.ContainsKey(o.Name))
                    emit(new ChangeRecord { Kind = ChangeKind.ValueDeleted, Key = b.Path, Value = o.Name, OldType = o.Type, OldData = o.Data });
        }

        // ------------------------------------------------------------ dosya bilgisi

        public static void SaveInfo(SnapshotInfo info)
        {
            File.WriteAllText(Path.ChangeExtension(info.File, ".json"), new JavaScriptSerializer().Serialize(info), Encoding.UTF8);
        }

        public static SnapshotInfo LoadInfo(string file)
        {
            try
            {
                var i = new JavaScriptSerializer().Deserialize<SnapshotInfo>(File.ReadAllText(Path.ChangeExtension(file, ".json"), Encoding.UTF8));
                i.File = file;
                i.Created = i.Created.ToLocalTime();
                return i;
            }
            catch { return null; }
        }

        public static List<SnapshotInfo> List(string dir)
        {
            if (!Directory.Exists(dir)) return new List<SnapshotInfo>();
            return Directory.GetFiles(dir, "*" + Ext)
                .Select(f => LoadInfo(f) ?? new SnapshotInfo { Name = Path.GetFileNameWithoutExtension(f), Created = File.GetLastWriteTime(f), File = f })
                .OrderByDescending(i => i.Created).ToList();
        }
    }

    /// <summary>
    /// Yol sıralaması: büyük/küçük harf duyarsız, '\' her karakterden küçük.
    /// Böylece "ebeveyn, sonra çocukları (sıralı)" derinlik öncelikli sırası korunur.
    /// </summary>
    sealed class PathComparer : IComparer<string>
    {
        public static readonly PathComparer Instance = new PathComparer();

        public int Compare(string x, string y)
        {
            int n = Math.Min(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                char a = x[i], b = y[i];
                if (a == b) continue;
                int ca = a == '\\' ? 0 : char.ToUpperInvariant(a);
                int cb = b == '\\' ? 0 : char.ToUpperInvariant(b);
                if (ca != cb) return ca < cb ? -1 : 1;
            }
            return x.Length.CompareTo(y.Length);
        }
    }
}
