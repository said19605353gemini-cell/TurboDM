# TurboDM — Gelişmiş İndirme Yöneticisi (Windows & Debian/Ubuntu Linux)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/said19605353gemini-cell/TurboDM)](https://github.com/said19605353gemini-cell/TurboDM/releases/latest)
[![CI](https://github.com/said19605353gemini-cell/TurboDM/actions/workflows/ci.yml/badge.svg)](https://github.com/said19605353gemini-cell/TurboDM/actions/workflows/ci.yml)

**TurboDM**, .NET 10 (Windows **WPF** ve Linux **Avalonia**) ile geliştirilmiş çoklu bağlantılı, dinamik parça bölmeli (*Dynamic Segment Splitting*), HLS (`.m3u8`), YouTube / video sitesi destekli ve Chrome/Edge/Brave tarayıcı eklentili açık kaynaklı bir masaüstü indirme yöneticisidir.

> Open-source, cross-platform desktop download manager built with .NET 10 (WPF on Windows, Avalonia on Linux) featuring dynamic multi-connection segmentation, resumable downloads, AES-128 HLS support, YouTube/video extraction, pinpoint diagnostic logs, and a Manifest V3 browser extension.

---

## Özellikler

### İndirme Motoru (`TurboDM.Core`)
- **Çoklu Bağlantılı Parçalı İndirme & Dinamik Bölme**: Dosyaları `1–32` arası paralel segmente ayırır; biten bağlantılar kalan en büyük segmenti dinamik olarak ikiye bölüp devralır.
- **Canlı Bağlantı Sayısı Değiştirme (1–32) & Kaldığı Yerden Devam (Resume)**: İndirmeyi durdurmaya gerek kalmadan aktif indirme sırasında bağlantı sayısını (ör. `2 → 16 → 4`) anlık artırıp azaltabilir; duraklatıldığında kaldığı bayttan (`RandomAccess.WriteAsync` + `.tdm.meta`) güvenle devam edebilirsiniz.
- **Dahili HLS (`.m3u8`) İndirici**: Master/Media oynatma listeleri, `EXT-X-MAP` (fMP4) ve `AES-128` şifreli akışlar için dahili paralel indirici ve birleştirici.
- **YouTube & 1000+ Video Sitesi Desteği**:
  - Video kalitesi seçimi (`4K`, `1080p`, `720p HD`, `480p`, `360p` H.264/MP4) ve sadece ses (`MP3` / `M4A`) indirme.
  - Eksikse `yt-dlp` ve `FFmpeg` araçlarını otomatik indirir; JS çalışma zamanı (`deno` / `node`) algılama, çerez yedeklemesi ve otomatik gerçek video başlığı çözümü içerir.
- **Nokta Atışı Hata Dökümü & Tanı Logları (`DiagnosticLogger`)**:
  - Günlük loglar `Logs/` klasöründe tutulur; bir indirme hataya düştüğünde ortam, araç durumu, gizlenmiş komut satırı, HTTP durum kodları ve `stderr/stdout` çıktısını içeren tam hata dökümü (`Logs/dumps/fail_*.txt`) otomatik oluşturulur.
- **Canlı Hız Sınırlayıcı, Kuyruk & Zamanlayıcı**: Küresel ve indirme bazlı anlık hız limiti (`KB/s`), gün/saat bazlı otomatik başlatma/durdurma ve tamamlanma işlemleri (dosya/klasör açma, uyku, kapatma).
- **Toplu İndirme, Site Yakalayıcı & Bütünlük Kontrolü**: Desen genişletme (`[01-25]`, `[a-f]`, `[1-50:2]`), sayfa tarama, süresi dolan link yenileme (`RefreshUrl`) ve `MD5` / `SHA-256` doğrulama.

### Masaüstü Arayüzü (`TurboDM.App` & `TurboDM.Linux`)
- Son kullanıcı dostu sade arayüz, Koyu/Açık tema, Türkçe/İngilizce dil desteği.
- Satır/sütun çizgili tablo görünümü, sağ tık bağlam menüsü, masaüstü **Kayan Bırakma Kutusu**, pano izleyici ve sistem tepsisi desteği.
- **İndirme İlerleme Penceresi**: Segment haritası, Başlat / Durdur / Bağlantı Sayısı kontrolü, Hız Sınırı, Bitiş İşlemi ve tek tıkla kopyalanabilir **`Log / Döküm`** sekmesi.

### Chrome / Edge / Brave Tarayıcı Eklentisi (`BrowserExtension/`)
- Manifest V3 eklentisi yerel loopback köprüsü (`http://127.0.0.1:49271`) üzerinden TurboDM ile haberleşir.
- **Video Oynatıcının Sağ Üst Köşesinde Yüzen İndirme Butonu**: YouTube ve video sitelerinde kalite (`1080p` / `720p` / `360p`) ve ses (`MP3` / `M4A`) seçeneklerini doğrudan gösterir.
- İndirmeleri ve sağ tık menüsü işlemlerini çerez (`Cookie`) ve `Referer` bilgisiyle TurboDM'e aktarır.

---

## İndirme ve Kurulum (Son Kullanıcı İçin — v1.2.4)

### Windows (`TurboDM-Windows.zip`)
1. [Releases](https://github.com/said19605353gemini-cell/TurboDM/releases/latest) sayfasından `TurboDM-Windows.zip` dosyasını indirip bir klasöre çıkarın *(ek .NET kurulumu gerekmez / self-contained)*.
2. `TurboDM.exe` dosyasını çalıştırın.
3. Uygulama içinde **Tarayıcı Eklentisi** butonuna tıklayarak `TarayiciEklentisi` klasörünü Chrome/Edge'e ekleyin.
4. Video indirirken gereken `yt-dlp` ve `FFmpeg` araçları ilk kullanımda uygulama içinden otomatik kurulur.

### Debian / Ubuntu Linux (`turbodm_1.2.4_amd64.deb`)
1. [Releases](https://github.com/said19605353gemini-cell/TurboDM/releases/latest) sayfasından `turbodm_1.2.4_amd64.deb` dosyasını indirin.
2. Terminalden kurun:
   ```bash
   sudo apt install ./turbodm_1.2.4_amd64.deb
   ```
3. Uygulama menüsünden **TurboDM**'yi açın veya terminalden `turbodm` yazın.
   - Tarayıcı eklentisi dosyaları `/usr/share/turbodm/TarayiciEklentisi` yoluna kurulur.

---

## Proje Yapısı & Geliştirici Derlemesi

```text
TurboDM/
├── TurboDM.slnx
├── .github/workflows/       # CI (Build & Test) ve Release (Build, Sign & Attest)
├── src/
│   ├── TurboDM.Core/        # İndirme motorları, HLS, yt-dlp/FFmpeg, kuyruklar, HTTP köprüsü, tanı logları
│   ├── TurboDM.App/         # Windows WPF masaüstü arayüzü (AppIcon + Manifest + PE meta verileri)
│   └── TurboDM.Linux/       # Debian / Linux Avalonia masaüstü arayüzü
├── BrowserExtension/        # Chrome / Edge / Brave Manifest V3 eklentisi
├── packaging/debian/        # .deb paket oluşturucu ve doğrulayıcı (build_deb.py)
└── tests/
    └── TurboDM.Tests/       # Yerel HTTP sunucusuyla uçtan uca entegrasyon ve birim testleri (14 test)
```

**Gereksinimler**: [.NET 10 SDK](https://dotnet.microsoft.com/), `.deb` paketleme için Python 3.

```powershell
# Derleme ve tüm testler
dotnet build TurboDM.slnx -c Release
dotnet run --project tests/TurboDM.Tests/TurboDM.Tests.csproj -c Release

# Debian .deb paketi üretme
dotnet publish src/TurboDM.Linux/TurboDM.Linux.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false -o dist-linux-x64
py -3 packaging/debian/build_deb.py   # Linux'ta: python3 packaging/debian/build_deb.py
```

---

## Kod İmzalama, Doğrulama ve Antivirüs Bilgilendirmesi

### 1. Ücretsiz GitHub Build Provenance & SHA-256 Doğrulama (Aktif)
Her `v*` sürümü `.github/workflows/release.yml` üzerinden temiz GitHub Actions sunucularında derlenir, `actions/attest-build-provenance` ile Sigstore tabanlı kriptografik köken belgesi ve `SHA256SUMS.txt` dosyasıyla yayımlanır:
```bash
gh attestation verify TurboDM-Windows.zip --owner said19605353gemini-cell
gh attestation verify turbodm_1.2.4_amd64.deb --owner said19605353gemini-cell
```

### 2. Ücretsiz Windows Güvenilir Kod İmzalama (SignPath Foundation Hazır Altyapısı)
İş akışımızda açık kaynak projelere ücretsiz Authenticode imzası sağlayan **SignPath Foundation** entegrasyonu hazırdır (`SIGNPATH_ORGANIZATION_ID` + `SIGNPATH_API_TOKEN` tanımlandığında otomatik devreye girer).

### 3. Yanlış Pozitif (False Positive) Bildirim Kanalları
İmzasız yeni derlemelerde sezgisel antivirüs uyarıları görülürse dosya bütünlüğünü [VirusTotal](https://www.virustotal.com/) ve `SHA256SUMS.txt` ile kontrol ettikten sonra doğrudan ilgili üreticiye bildirebilirsiniz:
- **Microsoft Defender**: [wdsi/filesubmission](https://www.microsoft.com/en-us/wdsi/filesubmission) (*Software developer*)
- **Avira**: [avira.com/en/analysis/submit](https://www.avira.com/en/analysis/submit) (*False positive*)
- **Kaspersky**: [opentip.kaspersky.com](https://opentip.kaspersky.com/)
- **Bitdefender**: [bitdefender.com/consumer/support/answer/29358/](https://www.bitdefender.com/consumer/support/answer/29358/)
- **Avast / AVG**: [avast.com/en-us/submit-sample](https://www.avast.com/en-us/submit-sample)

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
