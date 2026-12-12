using System;
using System.IO;
using System.Linq;
using System.Text;

namespace MetroKafe.RegMon
{
    enum ChangeKind : byte
    {
        KeyCreated = 1,
        KeyDeleted = 2,
        ValueAdded = 3,     // önceden yoktu (kesin)
        ValueChanged = 4,   // önceki değer biliniyor ve farklı
        ValueSet = 5,       // canlı izleme: yazıldı, önceki durumu bilinmiyor
        ValueDeleted = 6,
    }

    /// <summary>Tek bir kayıt defteri değişikliği (canlı olay ya da fark satırı).</summary>
    class ChangeRecord
    {
        public DateTime Time;
        public ChangeKind Kind;
        public int Pid;
        public string Process = "";
        public string Key = "";
        public string Value;          // null = anahtar düzeyi işlem; "" = (Varsayılan)
        public int NewType = -1;
        public byte[] NewData;        // null = yok/bilinmiyor
        public int OldType = -1;
        public byte[] OldData;

        public bool IsKeyOp => Kind == ChangeKind.KeyCreated || Kind == ChangeKind.KeyDeleted;

        public void Write(BinaryWriter w)
        {
            w.Write(Time.Ticks);
            w.Write((byte)Kind);
            w.Write(Pid);
            w.Write(Process ?? "");
            w.Write(Key ?? "");
            w.Write(Value != null);
            if (Value != null) w.Write(Value);
            w.Write(NewType);
            WriteBytes(w, NewData);
            w.Write(OldType);
            WriteBytes(w, OldData);
        }

        public static ChangeRecord Read(BinaryReader r)
        {
            var c = new ChangeRecord
            {
                Time = new DateTime(r.ReadInt64()),
                Kind = (ChangeKind)r.ReadByte(),
                Pid = r.ReadInt32(),
                Process = r.ReadString(),
                Key = r.ReadString(),
            };
            if (r.ReadBoolean()) c.Value = r.ReadString();
            c.NewType = r.ReadInt32();
            c.NewData = ReadBytes(r);
            c.OldType = r.ReadInt32();
            c.OldData = ReadBytes(r);
            return c;
        }

        static void WriteBytes(BinaryWriter w, byte[] b)
        {
            w.Write(b == null ? -1 : b.Length);
            if (b != null) w.Write(b);
        }

        static byte[] ReadBytes(BinaryReader r)
        {
            int n = r.ReadInt32();
            return n < 0 ? null : r.ReadBytes(n);
        }
    }

    /// <summary>Kayıt türleri ve verilerin okunur hale getirilmesi.</summary>
    static class RegFormat
    {
        public static string KindText(ChangeKind k)
        {
            switch (k)
            {
                case ChangeKind.KeyCreated: return "Anahtar eklendi";
                case ChangeKind.KeyDeleted: return "Anahtar silindi";
                case ChangeKind.ValueAdded: return "Değer eklendi";
                case ChangeKind.ValueChanged: return "Değer değişti";
                case ChangeKind.ValueSet: return "Değer yazıldı";
                case ChangeKind.ValueDeleted: return "Değer silindi";
            }
            return k.ToString();
        }

        public static string TypeName(int t)
        {
            switch (t)
            {
                case -1: return "";
                case 0: return "REG_NONE";
                case 1: return "REG_SZ";
                case 2: return "REG_EXPAND_SZ";
                case 3: return "REG_BINARY";
                case 4: return "REG_DWORD";
                case 5: return "REG_DWORD_BIG_ENDIAN";
                case 6: return "REG_LINK";
                case 7: return "REG_MULTI_SZ";
                case 8: return "REG_RESOURCE_LIST";
                case 9: return "REG_FULL_RESOURCE_DESCRIPTOR";
                case 10: return "REG_RESOURCE_REQUIREMENTS_LIST";
                case 11: return "REG_QWORD";
            }
            return "TÜR " + t;
        }

        public static string ValueLabel(string v) => v == null ? "" : v.Length == 0 ? "(Varsayılan)" : v;

        /// <summary>Listede gösterilecek kısa metin.</summary>
        public static string Data(int type, byte[] d, int max = 300)
        {
            if (d == null) return "";
            string s;
            switch (type)
            {
                case 1: case 2: case 6:
                    s = "\"" + Str(d) + "\"";
                    break;
                case 7:
                    s = string.Join(" | ", MultiStr(d).Select(x => "\"" + x + "\""));
                    break;
                case 4 when d.Length >= 4:
                {
                    uint v = BitConverter.ToUInt32(d, 0);
                    s = $"0x{v:x8} ({v})";
                    break;
                }
                case 5 when d.Length >= 4:
                {
                    uint v = (uint)(d[0] << 24 | d[1] << 16 | d[2] << 8 | d[3]);
                    s = $"0x{v:x8} ({v})";
                    break;
                }
                case 11 when d.Length >= 8:
                {
                    ulong v = BitConverter.ToUInt64(d, 0);
                    s = $"0x{v:x16} ({v})";
                    break;
                }
                default:
                    s = d.Length == 0 ? "(boş)" : Hex(d, Math.Min(d.Length, max / 3 + 1));
                    if (d.Length > max / 3 + 1) s += $" … ({d.Length} bayt)";
                    break;
            }
            s = s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "");
            return s.Length > max ? s.Substring(0, max) + "…" : s;
        }

        /// <summary>Ayrıntı panosu için uzun gösterim (metin + onaltılık döküm).</summary>
        public static string Detail(int type, byte[] d)
        {
            if (d == null) return "(yok)";
            var sb = new StringBuilder();
            sb.Append(TypeName(type)).Append(", ").Append(d.Length).Append(" bayt").AppendLine();
            switch (type)
            {
                case 1: case 2: case 6: sb.AppendLine(Str(d)); break;
                case 7: foreach (var x in MultiStr(d)) sb.AppendLine(x); break;
                case 4: case 5: case 11: sb.AppendLine(Data(type, d)); break;
            }
            sb.AppendLine();
            for (int i = 0; i < d.Length && i < 64 * 1024; i += 16)
            {
                sb.Append(i.ToString("x6")).Append("  ");
                for (int j = 0; j < 16; j++) sb.Append(i + j < d.Length ? d[i + j].ToString("x2") + " " : "   ");
                sb.Append(' ');
                for (int j = 0; j < 16 && i + j < d.Length; j++) { char c = (char)d[i + j]; sb.Append(c >= 32 && c < 127 ? c : '.'); }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        public static string Str(byte[] d)
        {
            int n = d.Length / 2;
            string s = Encoding.Unicode.GetString(d, 0, n * 2);
            int z = s.IndexOf('\0');
            return z >= 0 ? s.Substring(0, z) : s;
        }

        public static string[] MultiStr(byte[] d)
        {
            string s = Encoding.Unicode.GetString(d, 0, d.Length / 2 * 2).TrimEnd('\0');
            return s.Length == 0 ? new string[0] : s.Split('\0');
        }

        public static string Hex(byte[] d, int count)
        {
            var sb = new StringBuilder(count * 3);
            for (int i = 0; i < count && i < d.Length; i++) { if (i > 0) sb.Append(' '); sb.Append(d[i].ToString("x2")); }
            return sb.ToString();
        }

        public static bool SameData(int t1, byte[] a, int t2, byte[] b)
        {
            if (t1 != t2 || a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
