using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MetroKafe.RegMon
{
    /// <summary>ETW'den çözülmüş tek olay.</summary>
    class EtwEvent
    {
        public Guid Provider;
        public int Id, Version, Opcode;
        public int ProcessId, ThreadId;
        public DateTime Time;
        public readonly Dictionary<string, object> Props = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public string Str(string name) => Props.TryGetValue(name, out var v) ? v as string : null;
        public ulong Num(string name) => Props.TryGetValue(name, out var v) && v != null && !(v is string) && !(v is byte[]) ? Convert.ToUInt64(v) : 0;
        public byte[] Bytes(string name) => Props.TryGetValue(name, out var v) ? v as byte[] : null;
        public bool Has(string name) => Props.ContainsKey(name);

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append($"{Time:HH:mm:ss.fff} pid={ProcessId} id={Id} op={Opcode} v{Version}");
            foreach (var kv in Props)
            {
                sb.Append(' ').Append(kv.Key).Append('=');
                if (kv.Value is byte[] b) sb.Append(BitConverter.ToString(b, 0, Math.Min(b.Length, 32)));
                else sb.Append(kv.Value);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Gerçek zamanlı ETW oturumu (sürücüsüz). Manifest tabanlı sağlayıcıları açar,
    /// olayları TDH şemasıyla çözer ve <see cref="EventReceived"/> ile bildirir.
    /// Olaylar ETW'nin kendi iş parçacığında gelir.
    /// </summary>
    sealed unsafe class EtwSession : IDisposable
    {
        public const string DefaultName = "MetroKafeRegMon";

        /// <summary>Klasik çekirdek kayıt defteri olay sınıfı (EVENT_TRACE_FLAG_REGISTRY).</summary>
        public static readonly Guid RegistryClassic = new Guid("AE53722E-C863-11D2-8659-00C04FA321A1");
        /// <summary>Klasik çekirdek süreç olay sınıfı (EVENT_TRACE_FLAG_PROCESS).</summary>
        public static readonly Guid ProcessClassic = new Guid("3D6FA8D0-FE05-11D0-9DDA-00C04FD7BA7C");
        /// <summary>Microsoft-Windows-Kernel-Registry (manifest).</summary>
        public static readonly Guid KernelRegistry = new Guid("70EB4F03-C1DE-4F73-A051-33D13D5413BD");

        public const uint FlagProcess = 0x1, FlagRegistry = 0x20000;

        public event Action<EtwEvent> EventReceived;

        /// <summary>Çözmeden önce eleme: (sağlayıcı, id, opcode) → olay işlensin mi. Sıcak yol; hızlı olmalı.</summary>
        public Func<Guid, int, int, bool> Filter;
        public event Action<Exception> Stopped;

        readonly string name;
        uint kernelFlags;
        ulong sessionHandle, traceHandle = InvalidHandle;
        IntPtr props;
        Thread thread;
        EventRecordCallback callback; // GC toplamasın
        readonly Dictionary<long, Schema> schemas = new Dictionary<long, Schema>();
        volatile bool stopping;

        const ulong InvalidHandle = ulong.MaxValue;
        const int PropsSize = 120, NameSpace = 1024;

        public EtwSession(string name = DefaultName) { this.name = name; }

        /// <summary>Oturumu başlatır ve verilen sağlayıcıları açar.</summary>
        public void Start(params (Guid provider, ulong keywords)[] providers) => Start(0, providers);

        /// <summary>
        /// <paramref name="kernelFlags"/> sıfır değilse oturum "sistem kaydedicisi" olarak açılır ve
        /// klasik çekirdek olayları (EVENT_TRACE_FLAG_*) da gelir (Windows 8+).
        /// </summary>
        public void Start(uint kernelFlags, params (Guid provider, ulong keywords)[] providers)
        {
            this.kernelFlags = kernelFlags;
            StopByName(name); // önceki çökmeden kalan oturum

            props = Marshal.AllocHGlobal(PropsSize + NameSpace);
            InitProps();
            int err = StartTraceW(out sessionHandle, name, props);
            if (err != 0) throw new Win32Exception(err, "ETW oturumu başlatılamadı");

            foreach (var (provider, keywords) in providers)
            {
                var g = provider;
                err = EnableTraceEx2(sessionHandle, ref g, 1 /*ENABLE*/, 5 /*VERBOSE*/, keywords, 0, 0, IntPtr.Zero);
                if (err != 0) { Stop(); throw new Win32Exception(err, "ETW sağlayıcısı açılamadı: " + provider); }
            }

            callback = OnEvent;
            var logfile = stackalloc byte[LogFileSize];
            for (int i = 0; i < LogFileSize; i++) logfile[i] = 0;
            IntPtr loggerName = Marshal.StringToHGlobalUni(name);
            try
            {
                *(IntPtr*)(logfile + 8) = loggerName;
                *(uint*)(logfile + 28) = 0x100 | 0x10000000; // PROCESS_TRACE_MODE_REAL_TIME | EVENT_RECORD
                *(IntPtr*)(logfile + 424) = Marshal.GetFunctionPointerForDelegate(callback);
                traceHandle = OpenTraceW((IntPtr)logfile);
            }
            finally { Marshal.FreeHGlobal(loggerName); }
            if (traceHandle == InvalidHandle) { int e = Marshal.GetLastWin32Error(); Stop(); throw new Win32Exception(e, "ETW oturumu açılamadı"); }

            thread = new Thread(Pump) { IsBackground = true, Name = "ETW" };
            thread.Start();
        }

        void InitProps()
        {
            var p = (byte*)props;
            for (int i = 0; i < PropsSize + NameSpace; i++) p[i] = 0;
            *(uint*)(p + 0) = PropsSize + NameSpace;   // Wnode.BufferSize
            *(uint*)(p + 40) = 1;                      // ClientContext = QPC
            *(uint*)(p + 44) = 0x00020000;             // WNODE_FLAG_TRACED_GUID
            *(uint*)(p + 48) = 256;                    // BufferSize (KB)
            *(uint*)(p + 52) = 16;                     // MinimumBuffers
            *(uint*)(p + 56) = 128;                    // MaximumBuffers
            // REAL_TIME | USE_MS_FLUSH_TIMER | (SYSTEM_LOGGER_MODE)
            *(uint*)(p + 64) = 0x00000100 | 0x00000010 | (kernelFlags != 0 ? 0x02000000u : 0);
            *(uint*)(p + 72) = kernelFlags;            // EnableFlags
            *(uint*)(p + 68) = 100;                    // FlushTimer (ms): olaylar ~0,1 sn içinde gelsin
            *(uint*)(p + 116) = PropsSize;             // LoggerNameOffset
        }

        void Pump()
        {
            Exception error = null;
            try
            {
                var h = new[] { traceHandle };
                int err = ProcessTrace(h, 1, IntPtr.Zero, IntPtr.Zero);
                if (err != 0 && !stopping) error = new Win32Exception(err, "ETW okuma durdu");
            }
            catch (Exception ex) { error = ex; }
            Stopped?.Invoke(error);
        }

        /// <summary>Kaybolan olay sayısı (tamponlar taştıysa).</summary>
        public uint EventsLost
        {
            get
            {
                if (props == IntPtr.Zero) return 0;
                InitProps();
                if (ControlTraceW(0, name, props, 0 /*QUERY*/) != 0) return 0;
                return *(uint*)((byte*)props + 88);
            }
        }

        /// <summary>
        /// Oturumu durdurur. Kalan olaylar (durdurma anındaki çekirdek "rundown" olayları dahil)
        /// okuma iş parçacığı bitene kadar teslim edilir.
        /// </summary>
        public void Stop()
        {
            stopping = true;
            if (props != IntPtr.Zero)
            {
                InitProps();
                ControlTraceW(0, name, props, 1 /*STOP*/);
                Marshal.FreeHGlobal(props);
                props = IntPtr.Zero;
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(5000);
            if (traceHandle != InvalidHandle) { CloseTrace(traceHandle); traceHandle = InvalidHandle; }
        }

        public void Dispose() => Stop();

        public static void StopByName(string name)
        {
            IntPtr p = Marshal.AllocHGlobal(PropsSize + NameSpace);
            try
            {
                var b = (byte*)p;
                for (int i = 0; i < PropsSize + NameSpace; i++) b[i] = 0;
                *(uint*)b = PropsSize + NameSpace;
                *(uint*)(b + 116) = PropsSize;
                ControlTraceW(0, name, p, 1);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        // ---------------------------------------------------------------- olay çözme

        class Prop { public string Name; public ushort InType; public ushort Flags; public ushort Length; public ushort LengthIndex; public ushort Count; }
        class Schema { public Prop[] Props; }

        void OnEvent(EventRecord* rec)
        {
            try
            {
                var h = &rec->Header;
                if (Filter != null && !Filter(h->ProviderId, h->Id, h->Opcode)) return;
                var ev = new EtwEvent
                {
                    Provider = h->ProviderId,
                    Id = h->Id,
                    Version = h->Version,
                    Opcode = h->Opcode,
                    ProcessId = (int)h->ProcessId,
                    ThreadId = (int)h->ThreadId,
                    Time = DateTime.FromFileTime(h->TimeStamp),
                };
                if (h->ProviderId == RegistryClassic) DecodeRegistryClassic(rec, ev);
                else
                {
                    var schema = GetSchema(rec);
                    if (schema != null) Decode(rec, schema, ev);
                }
                EventReceived?.Invoke(ev);
            }
            catch { /* tek olay hatası oturumu düşürmesin */ }
        }

        /// <summary>
        /// Registry_TypeGroup1 (v2): InitialTime(8) Status(4) Index(4) KeyHandle(ptr) KeyName(wstr).
        /// TDH bu sınıfta opcode'a göre yanlış şema döndürebildiği için elle çözülür.
        /// </summary>
        static void DecodeRegistryClassic(EventRecord* rec, EtwEvent ev)
        {
            byte* p = (byte*)rec->UserData;
            int len = rec->UserDataLength;
            int ptr = (rec->Header.Flags & 0x40) != 0 ? 8 : 4;
            if (len < 16 + ptr) return;
            ev.Props["Status"] = *(uint*)(p + 8);
            ev.Props["Index"] = *(uint*)(p + 12);
            ev.Props["KeyHandle"] = ptr == 8 ? *(ulong*)(p + 16) : *(uint*)(p + 16);
            int off = 16 + ptr;
            int chars = (len - off) / 2;
            char* c = (char*)(p + off);
            int n = 0;
            while (n < chars && c[n] != 0) n++;
            ev.Props["KeyName"] = new string(c, 0, n);
        }

        Schema GetSchema(EventRecord* rec)
        {
            var h = &rec->Header;
            long key = ((long)h->ProviderId.GetHashCode() << 32) ^ ((long)h->Id << 16) ^ ((long)h->Opcode << 8) ^ h->Version;
            lock (schemas)
                if (schemas.TryGetValue(key, out var s)) return s;

            uint size = 0;
            int err = TdhGetEventInformation(rec, 0, IntPtr.Zero, IntPtr.Zero, ref size);
            Schema schema = null;
            if (err == 122 /*INSUFFICIENT_BUFFER*/)
            {
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (TdhGetEventInformation(rec, 0, IntPtr.Zero, buf, ref size) == 0)
                    {
                        var b = (byte*)buf;
                        uint top = *(uint*)(b + 104);
                        var list = new Prop[top];
                        for (int i = 0; i < top; i++)
                        {
                            byte* pi = b + 112 + i * 24;
                            list[i] = new Prop
                            {
                                Flags = (ushort)*(uint*)pi,
                                Name = new string((char*)(b + *(uint*)(pi + 4))),
                                InType = *(ushort*)(pi + 8),
                                Count = *(ushort*)(pi + 16),
                                Length = *(ushort*)(pi + 18),
                                LengthIndex = *(ushort*)(pi + 18),
                            };
                        }
                        schema = new Schema { Props = list };
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            lock (schemas) schemas[key] = schema;
            return schema;
        }

        static void Decode(EventRecord* rec, Schema schema, EtwEvent ev)
        {
            byte* p = (byte*)rec->UserData;
            byte* end = p + rec->UserDataLength;
            int ptrSize = (rec->Header.Flags & 0x40) != 0 ? 8 : 4; // EVENT_HEADER_FLAG_64_BIT_HEADER
            var numbers = new ulong[schema.Props.Length];

            for (int i = 0; i < schema.Props.Length && p < end; i++)
            {
                var pr = schema.Props[i];
                if ((pr.Flags & 0x1) != 0 || (pr.Flags & 0x4) != 0 || pr.Count > 1) return; // yapı/dizi: desteklenmiyor, burada dur
                object val;
                switch (pr.InType)
                {
                    case 1: // UnicodeString
                    {
                        char* c = (char*)p; int n = 0;
                        while ((byte*)(c + n) + 1 < end && c[n] != 0) n++;
                        val = new string(c, 0, n);
                        p = (byte*)(c + n + 1);
                        break;
                    }
                    case 2: // AnsiString
                    {
                        int n = 0;
                        while (p + n < end && p[n] != 0) n++;
                        val = Encoding.Default.GetString(p, n);
                        p += n + 1;
                        break;
                    }
                    case 3: case 4: numbers[i] = *p; val = (byte)numbers[i]; p += 1; break;
                    case 5: case 6: numbers[i] = *(ushort*)p; val = (ushort)numbers[i]; p += 2; break;
                    case 7: case 8: case 13: case 20: numbers[i] = *(uint*)p; val = (uint)numbers[i]; p += 4; break;
                    case 9: case 10: case 21: case 17: numbers[i] = *(ulong*)p; val = numbers[i]; p += 8; break;
                    case 16: numbers[i] = ptrSize == 8 ? *(ulong*)p : *(uint*)p; val = numbers[i]; p += ptrSize; break;
                    case 15: val = *(Guid*)p; p += 16; break;
                    case 19: // SID
                        val = null; p += 8 + 4 * p[1]; break;
                    case 308: // SizeT
                        numbers[i] = ptrSize == 8 ? *(ulong*)p : *(uint*)p; val = numbers[i]; p += ptrSize; break;
                    case 310: // WBEMSID: TOKEN_USER (2 işaretçi) + SID; işaretçi 0 ise SID yok
                        val = null;
                        if ((ptrSize == 8 ? *(ulong*)p : *(uint*)p) == 0) { p += ptrSize; break; }
                        p += 2 * ptrSize; p += 8 + 4 * p[1]; break;
                    case 14: // Binary
                    {
                        int len = (pr.Flags & 0x2) != 0 ? (int)numbers[pr.LengthIndex] : pr.Length;
                        len = (int)Math.Min(len, end - p);
                        var arr = new byte[Math.Max(0, len)];
                        if (len > 0) Marshal.Copy((IntPtr)p, arr, 0, len);
                        val = arr;
                        p += len;
                        break;
                    }
                    case 22: case 300: // CountedString
                    {
                        int len = *(ushort*)p; p += 2;
                        val = new string((char*)p, 0, len / 2);
                        p += len;
                        break;
                    }
                    default: return;
                }
                ev.Props[pr.Name] = val;
            }
        }

        // ---------------------------------------------------------------- yerel API

        const int LogFileSize = 448;

        [StructLayout(LayoutKind.Explicit, Size = 80)]
        struct EventHeader
        {
            [FieldOffset(0)] public ushort Size;
            [FieldOffset(4)] public ushort Flags;
            [FieldOffset(8)] public uint ThreadId;
            [FieldOffset(12)] public uint ProcessId;
            [FieldOffset(16)] public long TimeStamp;
            [FieldOffset(24)] public Guid ProviderId;
            [FieldOffset(40)] public ushort Id;
            [FieldOffset(42)] public byte Version;
            [FieldOffset(45)] public byte Opcode;
            [FieldOffset(48)] public ulong Keyword;
        }

        [StructLayout(LayoutKind.Explicit, Size = 112)]
        struct EventRecord
        {
            [FieldOffset(0)] public EventHeader Header;
            [FieldOffset(86)] public ushort UserDataLength;
            [FieldOffset(96)] public IntPtr UserData;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void EventRecordCallback(EventRecord* rec);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int StartTraceW(out ulong handle, string name, IntPtr props);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int ControlTraceW(ulong handle, string name, IntPtr props, uint code);

        [DllImport("advapi32.dll")]
        static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong matchAny, ulong matchAll, uint timeout, IntPtr parameters);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern ulong OpenTraceW(IntPtr logfile);

        [DllImport("advapi32.dll")]
        static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        static extern int CloseTrace(ulong handle);

        [DllImport("tdh.dll")]
        static extern int TdhGetEventInformation(EventRecord* rec, uint contextCount, IntPtr context, IntPtr buffer, ref uint size);
    }
}
