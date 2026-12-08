# TurboDM — Gelişmiş İndirme Yöneticisi (IDM Alternatifi)

**TurboDM**, .NET 10 (WPF) ile geliştirilmiş çoklu bağlantılı, dinamik parça bölmeli (Dynamic Segment Splitting), HLS (`.m3u8`) ve video sitesi destekli modern bir Windows masaüstü indirme yöneticisi ve Chrome/Edge tarayıcı eklentisidir.

---

## Özellikler

### İndirme Motoru (`TurboDM.Core`)
- **Çoklu Bağlantılı Parçalı İndirme & Dinamik Bölme**: Dosyaları 1–32 arası paralel segmente ayırır; biten bağlantılar kalan en büyük segmenti dinamik olarak ikiye bölüp devralır.
- **Kaldığı Yerden Devam Etme (Resume)**: `RandomAccess.WriteAsync` ile tek `.tdm.part` dosyasına doğrudan yazar ve `.tdm.meta` dosyasıyla duraklatma/kapanma sonrası kaldığı bayttan devam eder.
- **Süresi Dolan Link Yenileme & Bütünlük Kontrolü**: İndirme adresini yenileme (`RefreshUrl`), MD5 / SHA-256 hash hesaplama ve karşılaştırma.
- **Dahili HLS (`.m3u8`) İndirici**: Master/Media oynatma listeleri, `EXT-X-MAP` (fMP4) ve `AES-128` şifreli segmentler için dahili paralel indirici ve birleştirici.
- **YouTube & 1000+ Video Sitesi Desteği**: Video kalitesi seçimi (4K/1080p/720p MP4) ve sadece ses (MP3/M4A) indirme; eksikse uygulama içinden tek tıkla `yt-dlp.exe` ve `FFmpeg` kurulumu.
- **Canlı Hız Sınırlayıcı**: Küresel ve indirme bazlı anlık hız limiti (`KB/s`).
- **Kuyruk Yönetimi & Zamanlayıcı**: Eşzamanlı indirme limiti, gün/saat bazlı otomatik başlatma/durdurma ve tamamlanma aksiyonları (dosyayı aç, klasörü aç, uyku, kapat).
- **Toplu İndirme & Site Yakalayıcı**: `https://site.com/dosya_[01-25].zip`, `[a-f]`, `[1-50:2]` desen genişletme ve web sayfası tarayıp uzantıya göre filtreleme.

### Masaüstü Arayüzü (`TurboDM.App`)
- Klasik IDM iş akışı + modern Koyu/Açık tema, Türkçe/İngilizce dil desteği.
- Her indirme için segment dilimlerini canlı çizen **İndirme İlerleme Penceresi** (`SegmentedProgressBar`) ve bağlantı tablosu.
- Masaüstü **Kayan Bırakma Kutusu** (sürükle-bırak), Win32 **Pano İzleyici** ve **Sistem Tepsisi (Tray)** desteği.

### Chrome / Edge / Brave Tarayıcı Eklentisi (`BrowserExtension/`)
- Manifest V3 eklentisi yerel HTTP köprüsü (`127.0.0.1:49271`) üzerinden TurboDM ile haberleşir.
- **Video Oynatıcının Sağ Üst Köşesinde Yüzen İndirme Butonu**: YouTube, Vimeo, TikTok, Instagram, X/Twitter, Twitch vb. sitelerde ve HTML5 `<video>` oynatıcılarında sağ üst köşede açılır (`Video İndir (Kalite Seç)` / `Sadece Ses İndir (MP3/M4A)`).
- Tarayıcı indirmelerini oturum çerezleri (`Cookie`) ve `Referer` bilgisiyle otomatik yakalama ve sağ tık menüsü.

---

## Proje Yapısı

```text
TurboDM/
├── TurboDM.slnx
├── src/
│   ├── TurboDM.Core/        # İndirme motorları, HLS, yt-dlp, kuyruklar, site yakalayıcı, HTTP köprüsü
│   └── TurboDM.App/         # WPF masaüstü arayüzü, diyaloglar, tepsi ve pano izleyici
├── BrowserExtension/        # Chrome / Edge / Brave Manifest V3 eklentisi
└── tests/
    └── TurboDM.Tests/       # Yerel HTTP sunucusuyla uçtan uca entegrasyon testleri
```

---

### Hazır Sürüm (Son Kullanıcı İçin — v1.2.3)

#### Windows (`TurboDM-Windows.zip`)
1. [Releases](https://github.com/said19605353gemini-cell/TurboDM/releases) sayfasından `TurboDM-Windows.zip` dosyasını indirip bir klasöre çıkarın.
2. `TurboDM.exe` dosyasını çalıştırın.
3. Uygulama içinde **Tarayıcı Eklentisi** butonuna tıklayarak Chrome/Edge kurulum sihirbazını izleyin (`TarayiciEklentisi` klasörünü seçin veya sürükleyip bırakın).

#### Debian / Ubuntu Linux (`turbodm_1.2.3_amd64.deb`)
1. [Releases](https://github.com/said19605353gemini-cell/TurboDM/releases) sayfasından `turbodm_1.2.3_amd64.deb` dosyasını indirin.
2. Terminalden kurun:
   ```bash
   sudo apt install ./turbodm_1.2.3_amd64.deb
   ```
3. Uygulama menüsünden **TurboDM**'yi açın veya terminalden `turbodm` yazın.
   - Eklenti dosyaları `/usr/share/turbodm/TarayiciEklentisi` yoluna kurulur (**Tarayıcı Eklentisi** sihirbazı otomatik açar).

---

## Geliştiriciler İçin Derleme ve Test
```powershell
dotnet build TurboDM.slnx -c Release
dotnet run --project tests/TurboDM.Tests/TurboDM.Tests.csproj -c Release

# Debian .deb paketi üretmek için:
dotnet publish src/TurboDM.Linux/TurboDM.Linux.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false -o dist-linux-x64
python packaging/debian/build_deb.py
```

### Gereksinimler
- Windows 10 / 11 veya Debian / Ubuntu (`amd64`)
- Geliştirici derlemesi için [.NET 10 SDK](https://dotnet.microsoft.com/) (hazır `TurboDM-Windows.zip` ve `.deb` kurulumlarında ek .NET kurulumu gerekmez / self-contained)

```text
TurboDM/
├── TurboDM.slnx
├── src/
│   ├── TurboDM.Core/        # Ortak indirme motorları, HLS, yt-dlp, kuyruklar, HTTP köprüsü
│   ├── TurboDM.App/         # Windows WPF masaüstü arayüzü
│   └── TurboDM.Linux/       # Debian / Linux Avalonia masaüstü arayüzü
├── BrowserExtension/        # Chrome / Edge / Brave Manifest V3 eklentisi
├── packaging/debian/        # .deb paket oluşturucu ve doğrulayıcı
└── tests/
    └── TurboDM.Tests/       # Yerel HTTP sunucusuyla uçtan uca entegrasyon testleri
```

Çalıştırılabilir masaüstü uygulaması:
```text
src/TurboDM.App/bin/Release/net10.0-windows/TurboDM.exe
```

### Tarayıcı Eklentisini Yükleme (Chrome / Edge)
1. Tarayıcıda `chrome://extensions` (veya `edge://extensions`) adresini açın.
2. Sağ üstten **Geliştirici modu (Developer mode)** anahtarını açın.
3. **Paketlenmemiş öğe yükle (Load unpacked)** butonuna tıklayıp `BrowserExtension/` klasörünü seçin.
4. TurboDM masaüstü uygulaması açıkken indirmeler ve videonun sağ üst köşesindeki indirme butonu otomatik çalışır.

---

## Kod İmzalama, Doğrulama ve SmartScreen / Antivirüs Uyarısını Önleme

### 1. Ücretsiz GitHub Build Provenance & SHA-256 Doğrulama (Otomatik Aktif)
Her `v*` sürümü `.github/workflows/release.yml` üzerinden temiz GitHub Actions sunucularında derlenir, `actions/attest-build-provenance` ile kriptografik olarak imzalanır ve `SHA256SUMS.txt` ile yayımlanır. Herhangi bir indirilen sürümü doğrulamak için:
```bash
gh attestation verify TurboDM-Windows.zip --owner said19605353gemini-cell
gh attestation verify turbodm_1.2.3_amd64.deb --owner said19605353gemini-cell
```

### 2. Ücretsiz Windows Güvenilir Kod İmzalama (SignPath Foundation)
Windows SmartScreen / Defender uyarılarını kaldırmak için açık kaynak projelere ücretsiz güvenilir Authenticode imzası sağlayan **SignPath Foundation** iş akışı hazırdır:
1. Repo **Public** ve **MIT** (`LICENSE`) lisanslıdır.
2. [signpath.org](https://signpath.org/) adresinden açık kaynak (SignPath Foundation) başvurusu yapın ve SignPath GitHub App'i `said19605353gemini-cell/TurboDM` reposuna bağlayın.
3. SignPath panelinden proje slug (`TurboDM`), artifact yapılandırması ve `release-signing` / `test-signing` politikasını oluşturun.
4. GitHub deponuzda **Settings → Secrets and variables → Actions** altına şunları ekleyin:
   - **Variable** `SIGNPATH_ORGANIZATION_ID`: SignPath organizasyon kimliğiniz
   - **Secret** `SIGNPATH_API_TOKEN`: SignPath CI API token'ınız
   - *(Opsiyonel Variable)* `SIGNPATH_PROJECT_SLUG`: Proje adınız `TurboDM` dışında ise
5. Bundan sonraki her yeni sürüm (`git tag vX.Y.Z && git push origin vX.Y.Z`) otomatik olarak imzalanır.

### 3. Antivirüs Yanlış Pozitif (False Positive) Bildirimi (Microsoft Defender & Avira)
Yeni sürüm yayınlandıktan sonra yanlış uyarı oluşursa:
- **Microsoft Defender**: [wdsi/filesubmission](https://www.microsoft.com/en-us/wdsi/filesubmission) sayfasından **Software developer** seçerek `TurboDM-Windows.zip` / `TurboDM.exe` dosyasını gönderin.
- **Avira**: [avira.com/en/analysis/submit-file](https://www.avira.com/en/analysis/submit-file) formundan **Suspected False Positive** seçerek taratın.

---

## Code signing policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- **Committers and reviewers**: `@said19605353gemini-cell`
- **Approvers**: `@said19605353gemini-cell`
- **Build & verification**: Official binaries are built reproducibly on GitHub Actions from public source code and verified with GitHub Build Provenance Attestations and `SHA256SUMS.txt`.

## Privacy Policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

- Network requests occur strictly when the user adds or initiates a download, probes a URL, or explicitly uses/triggers the on-demand `yt-dlp` / `FFmpeg` tool installer.
- Optional browser extension (`BrowserExtension/`) communicates strictly over local loopback (`127.0.0.1`) with the user's running TurboDM instance and forwards cookies/headers solely for the user-requested download. No telemetry, analytics, or tracking data is collected or transmitted.
