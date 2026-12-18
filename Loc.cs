using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace SamirUninstaller.Services;

/// <summary>
/// Simple localization. Default language is English; Azerbaijani is optional.
/// XAML: Text="{Binding [Key], Source={x:Static s:Loc.Instance}}"
/// Code:  Loc.T("Key") or Loc.F("Key", args)
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    // Lazy so that it is created only after all static fields (Languages, Strings) are initialized.
    // (Bug in 1.0–1.1: Instance was created first, Languages was still null → app crashed on start.)
    private static readonly Lazy<Loc> _instance = new(() => new Loc());
    public static Loc Instance => _instance.Value;

    public static readonly (string Code, string Name)[] Languages =
    {
        ("en", "English"),
        ("az", "Azərbaycanca")
    };

    public string Language { get; private set; } = "en";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    private Loc()
    {
        Language = AppSettings.Load().Language;
        if (!Languages.Any(l => l.Code == Language)) Language = "en";
    }

    public string this[string key] => T(key);

    public static string T(string key)
    {
        if (Strings.TryGetValue(key, out var pair))
            return Instance.Language == "az" ? pair.az : pair.en;
        return key;
    }

    public static string F(string key, params object?[] args) => string.Format(T(key), args);

    public void SetLanguage(string code)
    {
        if (code == Language) return;
        Language = code;
        var settings = AppSettings.Load();
        settings.Language = code;
        AppSettings.Save(settings);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke();
    }

    // ───────────────────────── Strings ─────────────────────────
    private static readonly Dictionary<string, (string en, string az)> Strings = new()
    {
        // Main window
        ["AppTitle"] = ("Samir Uninstaller", "Samir Uninstaller"),
        ["Refresh"] = ("⟳  Refresh", "⟳  Yenilə"),
        ["ScanOnly"] = ("🔍  Scan leftovers only", "🔍  Yalnız qalıqları skan et"),
        ["ScanOnlyTip"] = ("Searches for leftovers without running the program's uninstaller",
                           "Proqramın silicisini işə salmadan qalıqları axtarır"),
        ["Uninstall"] = ("🗑  Uninstall", "🗑  Sil"),
        ["SearchTip"] = ("Search by name or publisher", "Ad və ya şirkətə görə axtar"),
        ["SearchPlaceholder"] = ("Search...", "Axtar..."),
        ["Language"] = ("Language:", "Dil:"),
        ["ColProgram"] = ("Program", "Proqram"),
        ["ColSize"] = ("Size", "Ölçü"),
        ["ColVersion"] = ("Version", "Versiya"),
        ["ColType"] = ("Type", "Tip"),
        ["ColDate"] = ("Install date", "Tarix"),
        ["ColPublisher"] = ("Publisher", "Şirkət"),
        ["ColScope"] = ("Scope", "Kim üçün"),
        ["ScopeUser"] = ("Current user", "İstifadəçi"),
        ["ScopeAll"] = ("All users", "Hamı"),
        ["RestorePoint"] = ("Create a restore point before uninstalling", "Silmədən əvvəl bərpa nöqtəsi yarat"),
        ["Ready"] = ("Ready.", "Hazırdır."),
        ["LoadingPrograms"] = ("Reading installed programs...", "Proqramlar oxunur..."),
        ["ErrorPrefix"] = ("Error: {0}", "Xəta: {0}"),
        ["CountAll"] = ("Installed programs: {0}", "Quraşdırılmış proqramlar: {0}"),
        ["CountShown"] = ("  •  shown: {0}", "  •  göstərilir: {0}"),

        ["ConfirmUninstallTitle"] = ("Confirm uninstall", "Silməni təsdiqlə"),
        ["ConfirmUninstallText"] = (
            "Uninstall \"{0}\"?\n\n1) The program's own uninstaller will open\n2) Then leftover files, folders and registry entries will be scanned\n3) You choose which leftovers to delete",
            "\"{0}\" silinsin?\n\n1) Proqramın öz silicisi açılacaq\n2) Sonra qalan fayl, qovluq və registry yazıları axtarılacaq\n3) Tapılanları siz seçib siləcəksiniz"),
        ["CreatingRestorePoint"] = ("Creating a restore point (this may take a while)...", "Bərpa nöqtəsi yaradılır (bir az çəkə bilər)..."),
        ["RestorePointTitle"] = ("Restore point", "Bərpa nöqtəsi"),
        ["RestorePointFailed"] = (
            "The restore point could not be created (System Protection may be off, or Windows allows only one per 24 hours).\n\nContinue anyway?",
            "Bərpa nöqtəsi yaradılmadı (System Protection bağlı ola bilər, ya da Windows 24 saatda bir dəfədən çox icazə vermir).\n\nYenə də davam edilsin?"),
        ["Cancelled"] = ("Cancelled.", "Ləğv edildi."),
        ["UninstallerRunning"] = ("{0} — uninstaller is running. Complete the steps in its window...",
                                  "{0} — silici işləyir. Onun pəncərəsində addımları tamamlayın..."),
        ["UninstallerTitle"] = ("Uninstaller", "Silici"),
        ["UninstallerFailed"] = ("The program's uninstaller could not be started:\n{0}\n\nScan for leftovers only?",
                                 "Proqramın silicisi işə düşmədi:\n{0}\n\nYalnız qalıqlar axtarılsın?"),
        ["WarningTitle"] = ("Warning", "Diqqət"),
        ["StillInstalled"] = ("The program still appears to be installed (the uninstaller may have been cancelled).\n\nScan for leftovers anyway?",
                              "Proqram hələ də quraşdırılmış görünür (silici ləğv edilmiş ola bilər).\n\nYenə də qalıqlar axtarılsın?"),
        ["ScanOnlyTitle"] = ("Leftovers only", "Yalnız qalıqlar"),
        ["ScanOnlyInfo"] = ("Note: if the program is still installed, its install folder will be listed too.\nThis mode is meant for programs whose uninstaller is broken.",
                            "Diqqət: proqram hələ quraşdırılıbsa, onun quraşdırma qovluğu da tapılacaq.\nBu rejim adətən silicisi xarab olan proqramlar üçündür."),
        ["ScanningLeftovers"] = ("Scanning for leftovers...", "Qalıqlar axtarılır..."),
        ["LeftoversFound"] = ("{0} leftovers found.", "{0} qalıq tapıldı."),
        ["ResultTitle"] = ("Result", "Nəticə"),
        ["NoLeftovers"] = ("No leftovers found. The program was removed cleanly. ✓", "Heç bir qalıq tapılmadı. Proqram təmiz silinib. ✓"),
        ["LeftoversNotRemoved"] = ("Leftovers were not removed.", "Qalıqlar silinmədi."),
        ["UnexpectedError"] = ("Unexpected error", "Gözlənilməz xəta"),

        // Leftovers window
        ["LeftoversWindowTitle"] = ("Leftovers found", "Tapılan qalıqlar"),
        ["LeftoversHeader"] = ("{0} — {1} leftovers found", "{0} — {1} qalıq tapıldı"),
        ["LeftoversHint"] = (
            "High and Medium confidence items are selected automatically. Select Low ones only if you are sure. Files go to the Recycle Bin, registry keys are backed up first.",
            "Yüksək və Orta etibarlılıqlı qalıqlar avtomatik seçilib. Aşağı olanları yalnız əminsinizsə seçin. Fayllar Zibil qutusuna göndərilir, registry açarları əvvəlcə yedəklənir."),
        ["SelectAll"] = ("Select all", "Hamısını seç"),
        ["SelectNone"] = ("Select none", "Heç birini"),
        ["SelectHigh"] = ("High only", "Yalnız Yüksək"),
        ["ColConfidence"] = ("Confidence", "Etibar"),
        ["ColKind"] = ("Type", "Növ"),
        ["ColPath"] = ("Path", "Yol"),
        ["ColValue"] = ("Value", "Dəyər"),
        ["ColReason"] = ("Reason", "Səbəb"),
        ["Close"] = ("Close", "Bağla"),
        ["DeleteSelected"] = ("🗑  Delete selected", "🗑  Seçilənləri sil"),
        ["SelectedCount"] = ("Selected: {0} / {1}", "Seçilib: {0} / {1}"),
        ["ConfirmTitle"] = ("Confirm", "Təsdiq"),
        ["ConfirmDelete"] = ("{0} items will be deleted.", "{0} element silinəcək."),
        ["LowWarning"] = ("\n\n⚠ {0} of them have LOW confidence — they may belong to another program.",
                          "\n\n⚠ Onlardan {0} dənəsi AŞAĞI etibarlılıqlıdır — başqa proqrama aid ola bilər."),
        ["ContinueQ"] = ("\n\nContinue?", "\n\nDavam edilsin?"),
        ["ResultRemoved"] = ("{0}: {1} leftovers removed", "{0}: {1} qalıq silindi"),
        ["ResultReboot"] = (", {0} will be removed after restart", ", {0} yenidən başladanda silinəcək"),
        ["ResultFailed"] = (", {0} could not be removed", ", {0} silinmədi"),
        ["BackupFolder"] = ("\n\nBackup folder:\n{0}", "\n\nYedək qovluğu:\n{0}"),
        ["ErrorsList"] = ("\n\nErrors:\n", "\n\nXətalar:\n"),
        ["OpenBackupQ"] = ("\n\nOpen the backup folder?", "\n\nYedək qovluğu açılsın?"),
        ["Deleting"] = ("Deleting: {0}", "Silinir: {0}"),

        // Kinds / confidence
        ["KindFolder"] = ("Folder", "Qovluq"),
        ["KindFile"] = ("File", "Fayl"),
        ["KindRegistry"] = ("Registry", "Registry"),
        ["KindShortcut"] = ("Shortcut", "Qısayol"),
        ["KindStartup"] = ("Startup", "Avto-başlama"),
        ["KindService"] = ("Service", "Servis"),
        ["KindTask"] = ("Scheduled task", "Planlı tapşırıq"),
        ["ConfHigh"] = ("High", "Yüksək"),
        ["ConfMedium"] = ("Medium", "Orta"),
        ["ConfLow"] = ("Low", "Aşağı"),

        // Scanner progress
        ["ScanInstallDir"] = ("Checking install folder...", "Quraşdırma qovluğu yoxlanılır..."),
        ["ScanFiles"] = ("Scanning file locations...", "Fayl qovluqları skan edilir..."),
        ["ScanShortcuts"] = ("Checking shortcuts...", "Qısayollar yoxlanılır..."),
        ["ScanRegistry"] = ("Scanning registry...", "Registry skan edilir..."),
        ["ScanStartup"] = ("Checking startup entries...", "Avto-başlama yazıları yoxlanılır..."),
        ["ScanServices"] = ("Checking services...", "Servislər yoxlanılır..."),
        ["ScanTasks"] = ("Checking scheduled tasks...", "Planlı tapşırıqlar yoxlanılır..."),

        // Scanner reasons
        ["R_InstallDir"] = ("Program's install folder", "Proqramın quraşdırma qovluğu"),
        ["R_FolderName"] = ("Folder name matches the program ({0})", "Qovluq adı proqramın adına uyğundur ({0})"),
        ["R_InPublisherFolder"] = ("Inside the publisher's folder ({0})", "Şirkət qovluğu daxilində ({0})"),
        ["R_PublisherFolderOnly"] = ("Publisher folder — contains only this program", "Şirkət qovluğu — içində yalnız bu proqram var"),
        ["R_StartMenuFolder"] = ("Start Menu folder", "Start Menu qovluğu"),
        ["R_ShortcutTarget"] = ("Shortcut points to the program's folder", "Qısayol proqramın qovluğuna işarə edir"),
        ["R_BrokenShortcut"] = ("Broken shortcut (target missing)", "Qırıq qısayol (hədəf yoxdur)"),
        ["R_UninstallEntry"] = ("The program's uninstall entry still exists", "Proqramın silinmə yazısı hələ də qalıb"),
        ["R_KeyName"] = ("Key name matches the program", "Açar adı proqramın adına uyğundur"),
        ["R_InPublisherKey"] = ("Inside the publisher's key ({0})", "Şirkət açarı daxilində ({0})"),
        ["R_PublisherKeyOnly"] = ("Publisher key — contains only this program", "Şirkət açarı — içində yalnız bu proqram var"),
        ["R_Startup"] = ("Startup: {0}", "Avto-başlama: {0}"),
        ["R_StartupFolder"] = ("Shortcut in the Startup folder", "Startup qovluğunda qısayol"),
        ["R_Service"] = ("Service: {0}", "Servis: {0}"),
        ["R_TaskRuns"] = ("Task runs a file from the program's folder", "Tapşırıq proqramın qovluğundakı faylı işlədir"),
        ["R_TaskName"] = ("Task name matches the program", "Tapşırıq adı proqramın adına uyğundur"),

        // Settings / updates
        ["Settings"] = ("⚙  Settings", "⚙  Ayarlar"),
        ["SettingsTitle"] = ("Settings", "Ayarlar"),
        ["UpdTitle"] = ("Updates", "Yeniləmələr"),
        ["UpdCurrent"] = ("Current version: {0}", "Cari versiya: {0}"),
        ["UpdSource"] = ("Update source: github.com/{0}", "Yeniləmə mənbəyi: github.com/{0}"),
        ["UpdAuto"] = ("Check for updates automatically at startup", "Açılışda yeniləmələri avtomatik yoxla"),
        ["UpdCheck"] = ("🔄  Check for updates", "🔄  Yeniləməni yoxla"),
        ["UpdChecking"] = ("Checking for updates...", "Yeniləmələr yoxlanılır..."),
        ["UpdLatest"] = ("You have the latest version ({0}). ✓", "Ən son versiya quraşdırılıb ({0}). ✓"),
        ["UpdAvailable"] = ("New version available: {0}", "Yeni versiya var: {0}"),
        ["UpdInstall"] = ("⬇  Download and install", "⬇  Endir və quraşdır"),
        ["UpdDownloading"] = ("Downloading... {0}%", "Endirilir... {0}%"),
        ["UpdRestarting"] = ("Installing — the program will restart...", "Quraşdırılır — proqram yenidən açılacaq..."),
        ["UpdError"] = ("Update failed: {0}", "Yeniləmə alınmadı: {0}"),
        ["UpdNoRepo"] = ("Update source is not set (this copy was not built on GitHub).",
                         "Yeniləmə mənbəyi yoxdur (bu nüsxə GitHub-da build edilməyib)."),
        ["UpdNoRelease"] = ("No release found. If the repository is private, make it public so the app can check for updates.",
                            "Release tapılmadı. Repo gizlidirsə (private), proqramın yeniləməni yoxlaya bilməsi üçün onu public et."),
        ["UpdNoExe"] = ("The latest release has no .exe file.", "Son release-də .exe faylı yoxdur."),
        ["UpdBadFile"] = ("The downloaded file is not a valid program.", "Endirilən fayl düzgün proqram deyil."),
        ["UpdPromptTitle"] = ("Update available", "Yeniləmə var"),
        ["UpdPrompt"] = ("Samir Uninstaller {0} is available (you have {1}).\n\nDownload and install now?",
                         "Samir Uninstaller {0} çıxıb (sizdəki: {1}).\n\nİndi endirilib quraşdırılsın?"),
        ["UpdWhatsNew"] = ("What's new:", "Yeniliklər:"),

        // Navigation
        ["NavPrograms"] = ("Programs", "Proqramlar"),
        ["NavBackups"] = ("Backups", "Yedəklər"),
        ["NavSettings"] = ("Settings", "Ayarlar"),

        // Settings page
        ["LanguageTitle"] = ("Language", "Dil"),
        ["SoundTitle"] = ("Sound effects", "Səs effektləri"),
        ["SoundEnable"] = ("Play sound effects", "Səs effektlərini çal"),
        ["AboutTitle"] = ("About", "Haqqında"),
        ["AboutText"] = ("Removes programs together with their leftover files, folders and registry entries.",
                         "Proqramları qalıq faylları, qovluqları və registry yazıları ilə birlikdə silir."),

        // Backups page
        ["BkHint"] = ("Registry backups made before each cleanup. Deleted files are in the Recycle Bin.",
                      "Hər təmizləmədən əvvəl alınan registry yedəkləri. Silinən fayllar Zibil qutusundadır."),
        ["BkColDate"] = ("Date", "Tarix"),
        ["BkColProgram"] = ("Program", "Proqram"),
        ["BkColItems"] = ("Removed items", "Silinənlər"),
        ["BkColReg"] = ("Registry files", "Registry faylları"),
        ["BkRestore"] = ("↺  Restore registry", "↺  Registry-ni bərpa et"),
        ["BkOpen"] = ("📂  Open folder", "📂  Qovluğu aç"),
        ["BkDelete"] = ("🗑  Delete backup", "🗑  Yedəyi sil"),
        ["BkEmpty"] = ("No backups yet.", "Hələ yedək yoxdur."),
        ["BkCount"] = ("Backups: {0}", "Yedəklər: {0}"),
        ["BkNoReg"] = ("This backup has no registry files.", "Bu yedəkdə registry faylı yoxdur."),
        ["BkRestoreConfirm"] = ("Restore {0} registry file(s) from \"{1}\"?\n\nDeleted files can be restored from the Recycle Bin.",
                                "\"{1}\" yedəyindən {0} registry faylı bərpa edilsin?\n\nSilinən faylları Zibil qutusundan bərpa edə bilərsiniz."),
        ["BkRestored"] = ("Registry restored: {0} file(s). Failed: {1}.", "Registry bərpa edildi: {0} fayl. Alınmayan: {1}."),
        ["BkDeleteConfirm"] = ("Delete the backup of \"{0}\"? This can't be undone.", "\"{0}\" yedəyi silinsin? Bu geri qaytarıla bilməz."),

        // Errors
        ["E_ProtectedPath"] = ("Protected path — not touched", "Qorunan yoldur, toxunulmadı"),
        ["E_ProtectedKey"] = ("Protected key — not touched", "Qorunan açardır, toxunulmadı"),
        ["E_ScDelete"] = ("sc delete failed", "sc delete uğursuz oldu"),
        ["E_SchtasksDelete"] = ("schtasks /Delete failed", "schtasks /Delete uğursuz oldu"),
        ["E_ProcessNotStarted"] = ("The process did not start.", "Proses başlamadı."),
    };
}

/// <summary>Settings saved in %AppData%\SamirUninstaller\settings.json</summary>
public class AppSettings
{
    public string Language { get; set; } = "en";
    public bool AutoCheckUpdates { get; set; } = true;
    public bool SoundEffects { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SamirUninstaller", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public static void Save(AppSettings s)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
