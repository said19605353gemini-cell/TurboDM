using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public static class LocalizationService
{
    public static AppLanguage CurrentLanguage { get; set; } = AppLanguage.Turkish;

    private static readonly Dictionary<string, (string Tr, string En)> Strings = new()
    {
        ["AppTitle"] = ("TurboDM - Gelişmiş İndirme Yöneticisi", "TurboDM - Advanced Download Manager"),
        ["AddUrl"] = ("URL Ekle", "Add URL"),
        ["Resume"] = ("Devam Et", "Resume"),
        ["Pause"] = ("Durdur", "Pause"),
        ["StopAll"] = ("Tümünü Durdur", "Stop All"),
        ["Delete"] = ("Sil", "Delete"),
        ["BatchDownload"] = ("Toplu İndirme", "Batch Download"),
        ["SiteGrabber"] = ("Site Yakalayıcı", "Site Grabber"),
        ["Scheduler"] = ("Zamanlayıcı", "Scheduler"),
        ["Settings"] = ("Ayarlar", "Settings"),
        ["DropBasket"] = ("Bırakma Kutusu", "Drop Basket"),
        ["AllDownloads"] = ("Tüm İndirmeler", "All Downloads"),
        ["Unfinished"] = ("Tamamlanmayanlar", "Unfinished"),
        ["Finished"] = ("Tamamlananlar", "Finished"),
        ["Categories"] = ("Kategoriler", "Categories"),
        ["Queues"] = ("Kuyruklar", "Queues"),
        ["Compressed"] = ("Sıkıştırılmış", "Compressed"),
        ["Documents"] = ("Belgeler", "Documents"),
        ["Music"] = ("Müzik", "Music"),
        ["Programs"] = ("Programlar", "Programs"),
        ["Video"] = ("Video", "Video"),
        ["Other"] = ("Diğerleri", "Other"),
        ["Status_Queued"] = ("Kuyrukta", "Queued"),
        ["Status_Probing"] = ("Bilgi Alınıyor", "Probing"),
        ["Status_Downloading"] = ("İndiriliyor", "Downloading"),
        ["Status_Merging"] = ("Birleştiriliyor", "Merging"),
        ["Status_Paused"] = ("Duraklatıldı", "Paused"),
        ["Status_Completed"] = ("Tamamlandı", "Completed"),
        ["Status_Error"] = ("Hata", "Error"),
        ["Seg_Pending"] = ("Bekliyor", "Pending"),
        ["Seg_Connecting"] = ("Bağlanıyor", "Connecting"),
        ["Seg_Downloading"] = ("Veri Alınıyor", "Receiving"),
        ["Seg_Completed"] = ("Tamamlandı", "Completed"),
        ["Seg_Paused"] = ("Durduruldu", "Paused"),
        ["Seg_Error"] = ("Hata", "Error"),
        ["Yes"] = ("Evet", "Yes"),
        ["No"] = ("Hayır", "No"),
        ["Unknown"] = ("Bilinmiyor", "Unknown")
    };

    public static string Get(string key)
    {
        if (Strings.TryGetValue(key, out var pair))
            return CurrentLanguage == AppLanguage.Turkish ? pair.Tr : pair.En;
        return key;
    }

    public static string CategoryName(DownloadCategory cat) => cat switch
    {
        DownloadCategory.All => Get("AllDownloads"),
        DownloadCategory.Compressed => Get("Compressed"),
        DownloadCategory.Documents => Get("Documents"),
        DownloadCategory.Music => Get("Music"),
        DownloadCategory.Programs => Get("Programs"),
        DownloadCategory.Video => Get("Video"),
        _ => Get("Other")
    };

    public static string StatusName(DownloadStatus status) => status switch
    {
        DownloadStatus.Queued => Get("Status_Queued"),
        DownloadStatus.Probing => Get("Status_Probing"),
        DownloadStatus.Downloading => Get("Status_Downloading"),
        DownloadStatus.Merging => Get("Status_Merging"),
        DownloadStatus.Paused => Get("Status_Paused"),
        DownloadStatus.Completed => Get("Status_Completed"),
        DownloadStatus.Error => Get("Status_Error"),
        _ => status.ToString()
    };

    public static string SegmentStatusName(SegmentStatus status) => status switch
    {
        SegmentStatus.Pending => Get("Seg_Pending"),
        SegmentStatus.Connecting => Get("Seg_Connecting"),
        SegmentStatus.Downloading => Get("Seg_Downloading"),
        SegmentStatus.Completed => Get("Seg_Completed"),
        SegmentStatus.Paused => Get("Seg_Paused"),
        SegmentStatus.Error => Get("Seg_Error"),
        _ => status.ToString()
    };
}
