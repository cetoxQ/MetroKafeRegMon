using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MetroKafe.RegMon
{
    /// <summary>Değişikliklerden .reg dosyası üretir: ileri (değişiklikleri uygula) ya da geri alma.</summary>
    static class RegFile
    {
        public class Result
        {
            public string Text;
            public int Lines, Skipped;
        }

        /// <summary>Değişiklikleri yeniden uygulayan .reg (kayıt sırasıyla).</summary>
        public static Result Forward(IEnumerable<ChangeRecord> records)
        {
            var b = new Builder();
            foreach (var r in records)
            {
                switch (r.Kind)
                {
                    case ChangeKind.KeyCreated: b.Key(r.Key); break;
                    case ChangeKind.KeyDeleted: b.DeleteKey(r.Key); break;
                    case ChangeKind.ValueAdded:
                    case ChangeKind.ValueChanged:
                    case ChangeKind.ValueSet:
                        if (r.NewData == null) { b.Skip(r, "yeni veri bilinmiyor"); break; }
                        b.SetValue(r.Key, r.Value, r.NewType, r.NewData);
                        break;
                    case ChangeKind.ValueDeleted: b.DeleteValue(r.Key, r.Value); break;
                }
            }
            return b.Done();
        }

        /// <summary>
        /// Değişiklikleri geri alan .reg: kayıtlar ters sırayla işlenir, böylece aynı değere
        /// birden çok yazma olduysa en eski hali geri gelir.
        /// </summary>
        public static Result Undo(IEnumerable<ChangeRecord> records)
        {
            var b = new Builder();
            foreach (var r in records.Reverse())
            {
                switch (r.Kind)
                {
                    case ChangeKind.KeyCreated: b.DeleteKey(r.Key); break;
                    case ChangeKind.KeyDeleted: b.Key(r.Key); break; // değerleri ayrı "Değer silindi" satırlarından gelir
                    case ChangeKind.ValueAdded: b.DeleteValue(r.Key, r.Value); break;
                    case ChangeKind.ValueChanged:
                    case ChangeKind.ValueDeleted:
                    case ChangeKind.ValueSet:
                        if (r.OldData != null) b.SetValue(r.Key, r.Value, r.OldType, r.OldData);
                        else if (r.Kind == ChangeKind.ValueSet) b.Skip(r, "önceki değer bilinmiyor (izleme başlamadan önce de var mıydı belli değil)");
                        else b.Skip(r, "önceki veri yok");
                        break;
                }
            }
            return b.Done();
        }

        /// <summary>.reg dosyasını reg.exe ile içe aktarır (64 bit görünüm).</summary>
        public static (bool ok, string output) Import(string file)
        {
            string reg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "reg.exe");
            var psi = new ProcessStartInfo(reg, $"import \"{file}\" /reg:64")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(857),
                StandardErrorEncoding = Encoding.GetEncoding(857),
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                return (p.ExitCode == 0, o.Trim());
            }
        }

        public static void Save(string file, string text) => File.WriteAllText(file, text, new UnicodeEncoding(false, true));

        class Builder
        {
            readonly StringBuilder sb = new StringBuilder();
            readonly List<string> skipped = new List<string>();
            string currentKey;
            int lines;

            public Builder()
            {
                sb.Append("Windows Registry Editor Version 5.00\r\n\r\n");
                sb.Append($"; MetroKafeRegMon {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n");
            }

            void Header(string key, bool delete = false)
            {
                string h = (delete ? "[-" : "[") + RegNative.ToLong(key) + "]";
                if (!delete && currentKey == h) return;
                sb.Append("\r\n").Append(h).Append("\r\n");
                currentKey = delete ? null : h;
                lines++;
            }

            public void Key(string key) => Header(key);
            public void DeleteKey(string key) => Header(key, true);

            public void DeleteValue(string key, string value)
            {
                Header(key);
                sb.Append(Name(value)).Append("=-\r\n");
                lines++;
            }

            public void SetValue(string key, string value, int type, byte[] data)
            {
                Header(key);
                string prefix = Name(value) + "=";
                switch (type)
                {
                    case 1 when IsCleanString(data):
                        sb.Append(prefix).Append('"').Append(Escape(RegFormat.Str(data))).Append("\"\r\n");
                        break;
                    case 4 when data.Length == 4:
                        sb.Append(prefix).Append("dword:").Append(BitConverter.ToUInt32(data, 0).ToString("x8")).Append("\r\n");
                        break;
                    case 3:
                        Hex(prefix + "hex:", data);
                        break;
                    default:
                        Hex(prefix + "hex(" + type.ToString("x") + "):", data);
                        break;
                }
                lines++;
            }

            public void Skip(ChangeRecord r, string why)
            {
                skipped.Add($"{RegNative.ToLong(r.Key)} {RegFormat.ValueLabel(r.Value)}: {why}");
            }

            /// <summary>Regedit biçimi: 80 sütunda "\" ile satır kırma.</summary>
            void Hex(string start, byte[] data)
            {
                int col = start.Length;
                sb.Append(start);
                for (int i = 0; i < data.Length; i++)
                {
                    string h = data[i].ToString("x2") + (i < data.Length - 1 ? "," : "");
                    if (col + h.Length > 77 && i < data.Length)
                    {
                        sb.Append("\\\r\n  ");
                        col = 2;
                    }
                    sb.Append(h);
                    col += h.Length;
                }
                sb.Append("\r\n");
            }

            static bool IsCleanString(byte[] d)
            {
                // Sonunda tek bir \0 olan, arada \0 bulunmayan metin "..." olarak yazılabilir
                if (d.Length < 2 || d.Length % 2 != 0) return false;
                string s = Encoding.Unicode.GetString(d);
                return s.IndexOf('\0') == s.Length - 1 && s.IndexOfAny(new[] { '\r', '\n' }) < 0;
            }

            static string Name(string v) => string.IsNullOrEmpty(v) ? "@" : "\"" + Escape(v) + "\"";
            static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

            public Result Done()
            {
                if (skipped.Count > 0)
                {
                    sb.Append("\r\n; Uygulanamayan ").Append(skipped.Count).Append(" satır:\r\n");
                    foreach (var s in skipped.Take(5000)) sb.Append("; ").Append(s.Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
                }
                return new Result { Text = sb.ToString(), Lines = lines, Skipped = skipped.Count };
            }
        }
    }
}
