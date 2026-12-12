# MetroKafe RegMon

Windows kayıt defterine (registry) yapılan değişiklikleri izleyen, kaydeden ve gerekirse geri alan program.
Oyunların ilk açılışta kurduğu anticheat, servis, sürücü ve kayıt defteri girdilerini tespit etmek için yazıldı.

![Canlı izleme](docs/canli.png)

## İndir

[Releases](https://github.com/cetoxQ/MetroKafeRegMon/releases/latest) sayfasından `MetroKafeRegMon.exe` dosyasını indirin, istediğiniz bir klasöre koyun ve çalıştırın.
Kurulum gerekmez. Windows 10/11 ve .NET Framework 4.8 (Windows'ta hazır gelir) yeterlidir. Program yönetici olarak açılır.

Kayıtlar exe'nin yanındaki `Veri\` klasörüne yazılır.

## Özellikler

### Canlı izleme
- Kayıt defterine yapılan her **anahtar ekleme/silme** ile **değer yazma/silme** işlemi anında listelenir.
- Her satırda: zaman (ms), işlem türü, **hangi süreç** (ad + PID), anahtar, değer, tür, yeni veri ve eski veri bulunur.
- Windows'un kendi olay izleme altyapısı (ETW) kullanılır; **sürücü kurulmaz**, sisteme bir şey eklenmez.
- `services.exe` üzerinden yapılan servis ve sürücü kayıtları da tam yoluyla yakalanır.
- İsteğe bağlı **süreç filtresi**: yalnızca `GTA5.exe, PlayGTAV.exe, *Setup*.exe` gibi süreçler ve isterseniz alt süreçleri.
  > Servis/sürücü kayıtlarını oyunun kendisi değil `services.exe` yazar. Süreç filtresi kullanıyorsanız `services.exe`'yi de ekleyin.
- Aynı değerin tekrar tekrar yazılması isteğe bağlı olarak gizlenir.

### Görüntü / Fark (önce–sonra karşılaştırma)
![Görüntü / Fark](docs/goruntu.png)

1. Oyunu açmadan önce **"Önce görüntüsü al"** düğmesine basın.
2. Oyunu açın ve kurulumun bitmesini bekleyin.
3. **"Sonra görüntüsü al ve karşılaştır"** düğmesine basın.

Aradaki tüm eklenen, değişen ve silinen anahtarlar ve değerler eski ve yeni halleriyle listelenir. Canlı izlemeden farklı olarak
hiçbir şeyi kaçırmaz ve önceki değerleri kesin olarak bilir. Tam tarama (HKLM\SOFTWARE, HKLM\SYSTEM, HKCU, HKU) 30-60 saniye sürer ve yaklaşık 25 MB yer kaplar.
Herhangi iki görüntü sonradan da karşılaştırılabilir.

### Yoksayma kuralları
![Yoksay](docs/yoksay.png)

- Windows'un kendi kendine sürekli yazdığı yerler hazır gelir ve açılıp kapatılabilir: `bam`, `UserAssist`, `MuiCache`, `ShellBags`,
  Defender, Windows Update, DHCP, telemetri vb.
- Kendi kurallarınızı ekleyebilirsiniz:
  - **Anahtar (alt ağaç)**: anahtar ve altındaki her şey (`HKLM\SOFTWARE\Microsoft\Windows Defender`)
  - **Süreç**: `MsMpEng.exe`, `*Updater*.exe`
  - **Değer adı**: `*Timestamp*`
- Desende `*` herhangi bir metni karşılar. `HKEY_LOCAL_MACHINE\...` gibi uzun adlar da kabul edilir.
- Listelerde bir satıra **sağ tıklayıp** "Bu anahtarı / üst anahtarı / süreci / değer adını yoksay" ile anında eklenir; liste hemen süzülür.
- Kurallar JSON olarak içe ve dışa aktarılabilir (başka bilgisayarlara taşımak için).

### Kayıtlar (binlerce sayfa)
![Kayıtlar](docs/kayitlar.png)

- Her canlı izleme ve her karşılaştırma ayrı bir **oturum** olarak diske yazılır (`Veri\Oturumlar\`).
- Liste sanal çalışır: **milyonlarca satır** belleğe alınmadan, donmadan gezilebilir.
- Arama (anahtar, değer, süreç, veri), işlem türü filtresi, "yoksayılanları gizle".
- Dışa aktarma: **CSV** (Excel), **HTML rapor**, **.reg** (ileri: değişiklikleri başka bilgisayarda uygula) ve **geri alma .reg**.
- Çift tık: anahtarı **Regedit'te** açar. Ctrl+C: satırları kopyalar. Ctrl+A: tümünü seçer.

### Geri alma
- Seçili satırlar (ya da görünen tüm satırlar) için **"Geri al…"**: eklenen anahtar/değerler silinir, değişen ve silinen değerler eski haline döner.
- Uygulamadan önce mevcut durumun **yedeği** ve geri alma dosyası oturum klasörüne yazılır.
- Önceki değeri bilinmeyen satırlar atlanır (dosyada not olarak yazılır).
- Sürücü/servis kayıtlarını geri almadan önce ilgili servisi durdurmanız gerekebilir.

### Güncelleme
Sağ üstteki **Güncelle** düğmesi bu deponun son sürümünü denetler. Yeni sürüm varsa indirir, SHA-256 özetini doğrular,
kendini değiştirir ve yeniden başlar. Açılışta otomatik denetim Ayarlar sekmesinden kapatılabilir.

## Nasıl çalışır?

- **Canlı izleme:** Bir "sistem kaydedici" ETW oturumu çekirdeğin klasik kayıt defteri olaylarını (`EVENT_TRACE_FLAG_REGISTRY`) ve
  süreç olaylarını alır. Bu olaylar anahtarı adıyla değil KCB adresiyle verir. Adresler, `KCBCreate/KCBDelete` olaylarından ve izleme
  başlarken açılıp hemen kapatılan kısa bir oturumun "rundown" listesinden tam yola çevrilir. Yeni anahtarla var olan anahtarın açılması,
  `Microsoft-Windows-Kernel-Registry` sağlayıcısının `CreateKey.Disposition` alanıyla ayırt edilir. Yazılan veri, olay geldiği anda
  (yaklaşık 0,1 sn sonra) kayıt defterinden okunur. Çok hızlı art arda yazmalarda ara değerler görünmeyebilir. Kesin sonuç için Görüntü/Fark kullanın.
- **Görüntü:** Anahtarlar sıralı, derinlik öncelikli olarak sıkıştırılmış tek bir dosyaya yazılır. İki görüntü belleğe alınmadan akış halinde karşılaştırılır.
- **Oturum dosyaları:** `records.bin` (ardışık kayıtlar), `records.idx` (konum dizini), `info.json`.

## Sınırlamalar

- Yönetici yetkisi gerekir. Aynı anda en fazla 8 sistem kaydedici oturumu açılabilir (Process Monitor vb. de bunlardan kullanır).
- Canlı izlemede bir değerin izleme başlamadan önceki hali bilinmez; ilk kez görülen yazmalar **"Değer yazıldı"** olarak listelenir.
  İzleme sırasında yeni oluşturulan anahtarlardaki değerler **"Değer eklendi"** olarak görünür.
- Çekirdek düzeyinde kendini gizleyen yazılımlar (rootkit) ETW'den de gizlenebilir. Bu durumda Görüntü/Fark yine de sonucu gösterir.

## Derleme

```bash
dotnet build -c Release
```

Çıktı: `bin\Release\net48\MetroKafeRegMon.exe` (tek dosya).

Ekran görüntülerini örnek verilerle üretmek için (kayıt defterine dokunmaz):

```bash
bin\Release\net48\MetroKafeRegMon.exe --data bin\shotdata --screenshot docs
```

### Sürüm yayınlama

1. `MetroKafeRegMon.csproj` içinde `<Version>` değerini artırın ve derleyin.
2. `MetroKafeRegMon.exe` ve SHA-256 özet dosyasını hazırlayın:
   ```powershell
   (Get-FileHash bin\Release\net48\MetroKafeRegMon.exe -Algorithm SHA256).Hash.ToLower() + "  MetroKafeRegMon.exe" | Out-File -Encoding ascii MetroKafeRegMon.exe.sha256
   ```
3. `gh release create v<sürüm> bin\Release\net48\MetroKafeRegMon.exe MetroKafeRegMon.exe.sha256 --title "MetroKafeRegMon v<sürüm>"`

Programdaki Güncelle düğmesi her zaman en son yayınlanan (latest) sürümü kullanır.

## Lisans

MIT — ayrıntılar için [LICENSE](LICENSE).
