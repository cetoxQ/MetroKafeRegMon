using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace MetroKafe.RegMon
{
    partial class MainForm
    {
        Control BuildSettingsPage()
        {
            var page = new FlowLayoutPanel
            {
                BackColor = Theme.Back,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(4, 4, 0, 0),
            };

            Label Head(string t)
            {
                var l = Theme.Label(t, 11f, Theme.Accent, FontStyle.Bold);
                l.Margin = new Padding(0, 14, 0, 6);
                return l;
            }
            Label Text(string t) { var l = Theme.Label(t, 9.5f, Theme.TextDim); l.Margin = new Padding(0, 0, 0, 4); return l; }

            page.Controls.Add(Head("Güncelleme"));
            var check = new ToggleSwitch("Açılışta yeni sürümü denetle") { Checked = ctx.Config.CheckUpdatesOnStart };
            check.CheckedChanged += (s, e) => { ctx.Config.CheckUpdatesOnStart = check.Checked; ctx.SaveConfig(); };
            page.Controls.Add(check);
            page.Controls.Add(Text($"Sürüm v{AppCtx.AppVersion}  ·  Güncellemeler: github.com/{ctx.Config.UpdateRepo}/releases" +
                                   (string.IsNullOrEmpty(ctx.Config.LastUpdateCheck) ? "" : $"  ·  son denetim {ctx.Config.LastUpdateCheck}")));
            var repoLink = new LinkLabel { Text = $"https://github.com/{ctx.Config.UpdateRepo}", AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Text, Font = Theme.Ui(9.5f) };
            repoLink.LinkClicked += (s, e) => Process.Start(repoLink.Text);
            page.Controls.Add(repoLink);

            page.Controls.Add(Head("Veri klasörü"));
            page.Controls.Add(Text(ctx.DataDir));
            page.Controls.Add(Text("Oturumlar\\ — canlı izleme ve fark kayıtları (her oturum ayrı klasör)\nGoruntuler\\ — anlık görüntüler (.mkrs)\nayarlar.json, yoksay.json, MetroKafeRegMon.log"));
            var open = Theme.Button("Klasörü aç", false, 120);
            open.Margin = new Padding(0, 6, 0, 0);
            open.Click += (s, e) => Process.Start("explorer.exe", "\"" + ctx.DataDir + "\"");
            page.Controls.Add(open);

            page.Controls.Add(Head("Nasıl çalışır?"));
            page.Controls.Add(Text(
                "Canlı izleme: Windows'un yerleşik olay izleme altyapısı (ETW) kullanılır; sürücü kurulmaz. Çekirdeğin kayıt defteri olayları\n" +
                "anahtar adresiyle gelir; adresler açılışta ve gerektiğinde alınan anahtar listesinden tam yola çevrilir. Yazılan verinin kendisi\n" +
                "olay geldiği anda (~0,1 sn sonra) kayıt defterinden okunur; çok hızlı art arda yazmalarda ara değerler görünmeyebilir.\n" +
                "Önceki değer, izleme sırasında daha önce görülmüşse bilinir; ilk kez görülenler \"Değer yazıldı\" olarak listelenir.\n\n" +
                "Görüntü / Fark: Seçilen köklerin tamamı okunup sıkıştırılmış dosyaya yazılır; iki görüntü akış halinde karşılaştırılır.\n" +
                "Eklenen, değişen ve silinen her şey eski ve yeni değeriyle kesin olarak bulunur. Kurulum öncesi/sonrası için en güvenilir yöntem.\n\n" +
                "Geri alma: Seçili satırlardan .reg dosyası üretilir ve reg.exe ile uygulanır. Uygulamadan önce mevcut durumun yedeği\n" +
                "oturum klasörüne yazılır. Sürücü/servis kayıtlarını geri almak için önce ilgili servisi durdurmanız gerekebilir."));

            page.Controls.Add(Head("Kısayollar"));
            page.Controls.Add(Text("Ctrl+A tümünü seç  ·  Ctrl+C satırları kopyala  ·  çift tık: Regedit'te aç  ·  sağ tık: yoksay / geri al / .reg"));
            return page;
        }
    }
}
