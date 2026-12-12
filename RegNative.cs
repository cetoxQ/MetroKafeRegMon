using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MetroKafe.RegMon
{
    /// <summary>Ham kayıt değeri: tür + bayt dizisi (RegQueryValueEx'in verdiği haliyle).</summary>
    struct RegValue
    {
        public string Name;
        public int Type;
        public byte[] Data;
    }

    /// <summary>
    /// Kayıt defterine doğrudan Win32 erişimi (64 bit görünüm, ham veri).
    /// Yollar kısa kök adıyla yazılır: HKLM\..., HKCU\..., HKU\..., HKCR\..., HKCC\...
    /// </summary>
    static class RegNative
    {
        public const int KEY_READ = 0x20019, KEY_WOW64_64KEY = 0x0100;

        static readonly IntPtr HKCR = new IntPtr(unchecked((int)0x80000000));
        static readonly IntPtr HKCU = new IntPtr(unchecked((int)0x80000001));
        static readonly IntPtr HKLM = new IntPtr(unchecked((int)0x80000002));
        static readonly IntPtr HKU = new IntPtr(unchecked((int)0x80000003));
        static readonly IntPtr HKCC = new IntPtr(unchecked((int)0x80000005));

        public static readonly string[] ShortRoots = { "HKLM", "HKCU", "HKU", "HKCR", "HKCC" };
        public static readonly string[] LongRoots = { "HKEY_LOCAL_MACHINE", "HKEY_CURRENT_USER", "HKEY_USERS", "HKEY_CLASSES_ROOT", "HKEY_CURRENT_CONFIG" };

        static IntPtr RootHandle(string root)
        {
            switch (root.ToUpperInvariant())
            {
                case "HKLM": case "HKEY_LOCAL_MACHINE": return HKLM;
                case "HKCU": case "HKEY_CURRENT_USER": return HKCU;
                case "HKU": case "HKEY_USERS": return HKU;
                case "HKCR": case "HKEY_CLASSES_ROOT": return HKCR;
                case "HKCC": case "HKEY_CURRENT_CONFIG": return HKCC;
            }
            return IntPtr.Zero;
        }

        /// <summary>"HKEY_LOCAL_MACHINE\x" → "HKLM\x"; bilinmeyen kök aynen döner.</summary>
        public static string ToShort(string path)
        {
            for (int i = 0; i < LongRoots.Length; i++)
                if (path.StartsWith(LongRoots[i], StringComparison.OrdinalIgnoreCase) &&
                    (path.Length == LongRoots[i].Length || path[LongRoots[i].Length] == '\\'))
                    return ShortRoots[i] + path.Substring(LongRoots[i].Length);
            return path;
        }

        /// <summary>"HKLM\x" → "HKEY_LOCAL_MACHINE\x" (.reg dosyaları ve regedit için).</summary>
        public static string ToLong(string path)
        {
            for (int i = 0; i < ShortRoots.Length; i++)
                if (path.StartsWith(ShortRoots[i], StringComparison.OrdinalIgnoreCase) &&
                    (path.Length == ShortRoots[i].Length || path[ShortRoots[i].Length] == '\\'))
                    return LongRoots[i] + path.Substring(ShortRoots[i].Length);
            return path;
        }

        public static SafeRegistryHandle Open(string path, int access = KEY_READ)
        {
            int slash = path.IndexOf('\\');
            string root = slash < 0 ? path : path.Substring(0, slash);
            string sub = slash < 0 ? null : path.Substring(slash + 1);
            IntPtr r = RootHandle(root);
            if (r == IntPtr.Zero) return null;
            int err = RegOpenKeyExW(r, sub, 0, access | KEY_WOW64_64KEY, out var h);
            if (err != 0) { h?.SetHandleAsInvalid(); return null; }
            return h;
        }

        public static bool Exists(string path)
        {
            using (var h = Open(path)) return h != null;
        }

        public static List<string> SubKeys(SafeRegistryHandle h)
        {
            var list = new List<string>();
            var name = new StringBuilder(260);
            for (int i = 0; ; i++)
            {
                int len = 260;
                name.Length = 0;
                int err = RegEnumKeyExW(h, i, name, ref len, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (err == 259) break;          // ERROR_NO_MORE_ITEMS
                if (err == 234) { name.Capacity = 32768; len = 32768; i--; continue; }
                if (err != 0) break;
                list.Add(name.ToString(0, len));
            }
            return list;
        }

        [ThreadStatic] static byte[] dataBuf;
        [ThreadStatic] static char[] nameBuf;

        public static List<RegValue> Values(SafeRegistryHandle h)
        {
            var list = new List<RegValue>();
            if (nameBuf == null) nameBuf = new char[16384];
            if (dataBuf == null) dataBuf = new byte[64 * 1024];
            for (int i = 0; ; i++)
            {
                int nameLen = nameBuf.Length, dataLen = dataBuf.Length;
                int err = RegEnumValueW(h, i, nameBuf, ref nameLen, IntPtr.Zero, out int type, dataBuf, ref dataLen);
                if (err == 259) break;
                if (err == 234) // ERROR_MORE_DATA: veri ya da ad büyük
                {
                    if (dataLen > dataBuf.Length) dataBuf = new byte[dataLen + 1024];
                    else if (nameBuf.Length < 32768) nameBuf = new char[32768];
                    else break;
                    i--;
                    continue;
                }
                if (err != 0) break;
                var data = new byte[dataLen];
                Buffer.BlockCopy(dataBuf, 0, data, 0, dataLen);
                list.Add(new RegValue { Name = new string(nameBuf, 0, nameLen), Type = type, Data = data });
            }
            return list;
        }

        public static long LastWrite(SafeRegistryHandle h)
        {
            RegQueryInfoKeyW(h, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out long ft);
            return ft;
        }

        /// <summary>Tek değeri ham okur; yoksa false.</summary>
        public static bool TryRead(string keyPath, string valueName, out RegValue value)
        {
            value = default;
            using (var h = Open(keyPath))
            {
                if (h == null) return false;
                int len = 0;
                int err = RegQueryValueExW(h, valueName, IntPtr.Zero, out int type, null, ref len);
                if (err != 0 && err != 234) return false;
                var data = new byte[len];
                err = RegQueryValueExW(h, valueName, IntPtr.Zero, out type, data, ref len);
                if (err != 0) return false;
                if (len != data.Length) Array.Resize(ref data, len);
                value = new RegValue { Name = valueName, Type = type, Data = data };
                return true;
            }
        }

        /// <summary>
        /// Anahtarın kendi adını kovan dosyasındaki yazılışıyla verir (KeyBasicInformation).
        /// Çekirdek olayları ve KCB adları büyük harfli olduğu için görüntüleme öncesi kullanılır.
        /// </summary>
        public static string StoredName(string path)
        {
            using (var h = Open(path, 0x0001 /*KEY_QUERY_VALUE*/))
            {
                if (h == null) return null;
                var buf = new byte[1024];
                if (NtQueryKey(h, 0 /*KeyBasicInformation*/, buf, buf.Length, out int got) != 0) return null;
                int len = BitConverter.ToInt32(buf, 12);
                return Encoding.Unicode.GetString(buf, 16, Math.Min(len, got - 16));
            }
        }

        // ------------------------------------------------------------ çekirdek yolu ↔ kullanıcı yolu

        static string currentSid;
        static string currentControlSet;

        public static string CurrentSid => currentSid ?? (currentSid = WindowsIdentity.GetCurrent().User?.Value ?? "");

        /// <summary>HKLM\SYSTEM\Select\Current → "ControlSet001" gibi.</summary>
        public static string CurrentControlSet
        {
            get
            {
                if (currentControlSet != null) return currentControlSet;
                int n = 1;
                if (TryRead(@"HKLM\SYSTEM\Select", "Current", out var v) && v.Data.Length >= 4) n = BitConverter.ToInt32(v.Data, 0);
                return currentControlSet = "ControlSet" + n.ToString("000");
            }
        }

        /// <summary>
        /// \REGISTRY\MACHINE\SYSTEM\ControlSet001\x → HKLM\SYSTEM\CurrentControlSet\x,
        /// \REGISTRY\USER\&lt;bu kullanıcı&gt;_Classes\x → HKCU\Software\Classes\x vb.
        /// </summary>
        public static string FromKernel(string k)
        {
            if (string.IsNullOrEmpty(k)) return k;
            string r;
            if (StartsSeg(k, @"\REGISTRY\MACHINE", out r)) r = "HKLM" + r;
            else if (StartsSeg(k, @"\REGISTRY\USER", out r))
            {
                string sid = CurrentSid;
                if (sid.Length > 0 && StartsSeg(r, "\\" + sid + "_Classes", out var rest)) r = @"HKCU\Software\Classes" + rest;
                else if (sid.Length > 0 && StartsSeg(r, "\\" + sid, out rest)) r = "HKCU" + rest;
                else r = "HKU" + r;
            }
            else return k;
            return Normalize(r);
        }

        /// <summary>ControlSet00N (geçerli olan) → CurrentControlSet.</summary>
        public static string Normalize(string path)
        {
            if (StartsSeg(path, @"HKLM\SYSTEM\" + CurrentControlSet, out var rest))
                return @"HKLM\SYSTEM\CurrentControlSet" + rest;
            return path;
        }

        /// <summary>prefix ile başlıyorsa (bölüm sınırında) kalan kısmı ("\..." ya da "") verir.</summary>
        public static bool StartsSeg(string s, string prefix, out string rest)
        {
            rest = null;
            if (!s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (s.Length != prefix.Length && s[prefix.Length] != '\\') return false;
            rest = s.Substring(prefix.Length);
            return true;
        }

        public static bool IsUnder(string path, string ancestor) => StartsSeg(path, ancestor, out _);

        public static string Parent(string path)
        {
            int i = path.LastIndexOf('\\');
            return i < 0 ? null : path.Substring(0, i);
        }

        // ------------------------------------------------------------ yerel API

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegOpenKeyExW(IntPtr hKey, string subKey, int options, int sam, out SafeRegistryHandle result);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegEnumKeyExW(SafeRegistryHandle hKey, int index, StringBuilder name, ref int nameLen, IntPtr reserved, IntPtr cls, IntPtr clsLen, IntPtr lastWrite);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegEnumValueW(SafeRegistryHandle hKey, int index, char[] name, ref int nameLen, IntPtr reserved, out int type, byte[] data, ref int dataLen);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegQueryValueExW(SafeRegistryHandle hKey, string name, IntPtr reserved, out int type, byte[] data, ref int dataLen);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegQueryInfoKeyW(SafeRegistryHandle hKey, StringBuilder cls, IntPtr clsLen, IntPtr reserved, IntPtr subKeys, IntPtr maxSubKeyLen,
            IntPtr maxClassLen, IntPtr values, IntPtr maxValueNameLen, IntPtr maxValueLen, IntPtr securityDescriptor, out long lastWrite);

        [DllImport("ntdll.dll")]
        static extern int NtQueryKey(SafeRegistryHandle h, int infoClass, byte[] info, int length, out int resultLength);
    }
}
