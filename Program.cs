using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Veri");
            string screenshotDir = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--data" && i + 1 < args.Length) dataDir = args[++i];
                else if (args[i] == "--screenshot" && i + 1 < args.Length) screenshotDir = args[++i];
            }

            AppCtx ctx;
            try { ctx = new AppCtx(dataDir); }
            catch (Exception ex)
            {
                MessageBox.Show("Veri klasörü hazırlanamadı:\n" + dataDir + "\n\n" + ex.Message, "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Geliştirme: pencereleri örnek verilerle PNG olarak kaydedip çık
            if (screenshotDir != null)
            {
                Screenshots.Render(ctx, screenshotDir);
                return;
            }

            // Tek kopya: iki kopya aynı ETW oturum adını kullanır ve birbirini durdurur
            using (var mutex = new Mutex(true, @"Global\MetroKafeRegMon", out bool first))
            {
                if (!first)
                {
                    MessageBox.Show("MetroKafeRegMon zaten çalışıyor.", "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                new Thread(Updater.CleanupLeftovers) { IsBackground = true }.Start();

                // ETW oturumları süreçten bağımsız yaşar: beklenmedik çıkışta da kapat
                AppDomain.CurrentDomain.ProcessExit += (s, e) => StopSessions();
                Application.ThreadException += (s, e) => ShowCrash(ctx, e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => { StopSessions(); ShowCrash(ctx, e.ExceptionObject as Exception); };

                ctx.Log($"Başladı v{AppCtx.AppVersion}");
                Application.Run(new MainForm(ctx));
                StopSessions();
            }
        }

        static void StopSessions()
        {
            try
            {
                EtwSession.StopByName(EtwSession.DefaultName);
                EtwSession.StopByName(EtwSession.DefaultName + "-KCB");
            }
            catch { }
        }

        static void ShowCrash(AppCtx ctx, Exception ex)
        {
            ctx.Log("HATA: " + ex);
            MessageBox.Show("Beklenmeyen bir hata oluştu:\n\n" + ex?.Message, "MetroKafeRegMon", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
