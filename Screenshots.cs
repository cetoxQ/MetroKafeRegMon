using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    /// <summary>
    /// Geliştirme: --screenshot klasör [--data geçici-klasör]  →  sekmeleri örnek verilerle PNG olarak çizer.
    /// Kayıt defterine ve ETW'ye dokunmaz; örnek oturumu veri klasörüne yazar.
    /// </summary>
    static class Screenshots
    {
        public static void Render(AppCtx ctx, string dir)
        {
            Directory.CreateDirectory(dir);
            MainForm.SkipStartupUpdateCheck = true;
            string demo = DemoSession(ctx);
            using (var f = new MainForm(ctx))
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-5000, -5000);
                f.ShowInTaskbar = false;
                f.Show();
                f.SetStatus("Hazır.");
                f.PreviewLive(demo);
                Capture(f, Path.Combine(dir, "canli.png"));
                f.ShowPage(MainForm.Page.Snapshots);
                Capture(f, Path.Combine(dir, "goruntu.png"));
                f.OpenSession(demo);
                Capture(f, Path.Combine(dir, "kayitlar.png"));
                f.ShowPage(MainForm.Page.Rules);
                Capture(f, Path.Combine(dir, "yoksay.png"));
                f.ShowPage(MainForm.Page.Settings);
                Capture(f, Path.Combine(dir, "ayarlar.png"));
                f.Hide();
            }
        }

        static void Capture(Form f, string file)
        {
            var until = DateTime.Now.AddMilliseconds(900);
            while (DateTime.Now < until) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                bmp.Save(file, ImageFormat.Png);
            }
        }

        static byte[] Sz(string s) => Encoding.Unicode.GetBytes(s + "\0");
        static byte[] Dw(uint v) => BitConverter.GetBytes(v);

        /// <summary>Kurulum sırasında tipik olarak görülen kayıtlara benzeyen örnek oturum.</summary>
        static string DemoSession(AppCtx ctx)
        {
            using (var s = SessionStore.Create(ctx.SessionsDir, SessionInfo.Live, "Örnek: oyun ilk açılış (anticheat kurulumu)"))
            {
                var t = DateTime.Today.AddHours(21).AddMinutes(14).AddSeconds(3);
                int ms = 0;
                void R(ChangeKind k, string proc, int pid, string key, string val = null, int type = -1, byte[] data = null, int otype = -1, byte[] odata = null)
                {
                    ms += 7;
                    s.Append(new ChangeRecord { Time = t.AddMilliseconds(ms), Kind = k, Process = proc, Pid = pid, Key = key, Value = val, NewType = type, NewData = data, OldType = otype, OldData = odata });
                }
                const string svc = @"HKLM\SYSTEM\CurrentControlSet\Services\OrnekAntiCheat";
                R(ChangeKind.KeyCreated, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\WOW6432Node\OrnekAntiCheat");
                R(ChangeKind.ValueAdded, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\WOW6432Node\OrnekAntiCheat", "InstallDir", 1, Sz(@"C:\Program Files (x86)\OrnekAntiCheat"));
                R(ChangeKind.ValueAdded, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\WOW6432Node\OrnekAntiCheat", "Version", 1, Sz("5.2.1.0"));
                R(ChangeKind.KeyCreated, "services.exe", 980, svc);
                R(ChangeKind.ValueAdded, "services.exe", 980, svc, "Type", 4, Dw(16));
                R(ChangeKind.ValueAdded, "services.exe", 980, svc, "Start", 4, Dw(3));
                R(ChangeKind.ValueAdded, "services.exe", 980, svc, "ErrorControl", 4, Dw(1));
                R(ChangeKind.ValueAdded, "services.exe", 980, svc, "ImagePath", 2, Sz("\"C:\\Program Files (x86)\\OrnekAntiCheat\\OrnekAntiCheat.exe\""));
                R(ChangeKind.ValueAdded, "services.exe", 980, svc, "DisplayName", 1, Sz("Örnek Anti-Cheat Hizmeti"));
                R(ChangeKind.ValueAdded, "services.exe", 980, svc, "ObjectName", 1, Sz("LocalSystem"));
                R(ChangeKind.KeyCreated, "services.exe", 980, @"HKLM\SYSTEM\CurrentControlSet\Services\OrnekACDrv");
                R(ChangeKind.ValueAdded, "services.exe", 980, @"HKLM\SYSTEM\CurrentControlSet\Services\OrnekACDrv", "Type", 4, Dw(1));
                R(ChangeKind.ValueAdded, "services.exe", 980, @"HKLM\SYSTEM\CurrentControlSet\Services\OrnekACDrv", "ImagePath", 2, Sz(@"\??\C:\Program Files (x86)\OrnekAntiCheat\OrnekACDrv.sys"));
                R(ChangeKind.KeyCreated, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OrnekOyun");
                R(ChangeKind.ValueAdded, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OrnekOyun", "DisplayName", 1, Sz("Örnek Oyun"));
                R(ChangeKind.ValueAdded, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OrnekOyun", "UninstallString", 1, Sz("\"C:\\Games\\OrnekOyun\\uninstall.exe\""));
                R(ChangeKind.ValueAdded, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OrnekOyun", "EstimatedSize", 4, Dw(98304512));
                R(ChangeKind.ValueSet, "svchost.exe", 2140, @"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules", "{6A1C3F0E-9D2B-4C5E-8F7A-1B2C3D4E5F60}", 1,
                  Sz(@"v2.31|Action=Allow|Active=TRUE|Dir=In|Protocol=17|App=C:\Games\OrnekOyun\OrnekOyun.exe|Name=Örnek Oyun|"));
                R(ChangeKind.KeyCreated, "OrnekOyun.exe", 8820, @"HKCU\Software\OrnekStudio\OrnekOyun");
                R(ChangeKind.ValueAdded, "OrnekOyun.exe", 8820, @"HKCU\Software\OrnekStudio\OrnekOyun", "Resolution", 1, Sz("1920x1080"));
                R(ChangeKind.ValueAdded, "OrnekOyun.exe", 8820, @"HKCU\Software\OrnekStudio\OrnekOyun", "MachineGuid", 3, new byte[] { 0x8f, 0x12, 0xa0, 0x44, 0x9c, 0x01, 0x7e, 0x55, 0x31, 0xd2, 0x00, 0xbe, 0xef, 0x10, 0x20, 0x30 });
                R(ChangeKind.ValueChanged, "OrnekOyun.exe", 8820, @"HKCU\Software\OrnekStudio\OrnekOyun", "LaunchCount", 4, Dw(2), 4, Dw(1));
                R(ChangeKind.ValueChanged, "OrnekAntiCheat.exe", 9104, svc, "Start", 4, Dw(2), 4, Dw(3));
                R(ChangeKind.ValueDeleted, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", "OrnekOyunKurulum", -1, null, 1, Sz(@"C:\Games\OrnekOyun\setup_cleanup.exe"));
                R(ChangeKind.KeyDeleted, "OrnekOyun_Setup.exe", 7412, @"HKLM\SOFTWARE\WOW6432Node\OrnekAntiCheat\Temp");
                s.Finish();
                return s.Dir;
            }
        }
    }
}
