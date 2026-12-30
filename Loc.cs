using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace UpRoot.Services;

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
        ["AppTitle"] = ("UpRoot", "UpRoot"),
        // Hidden installs + cut the root
        ["NavBundles"] = ("Hidden installs", "Gizli quraşdırılanlar"),
        ["BnHint"] = ("Programs that arrived together with another program — usually ticked \"offers\" inside installers — and programs that keep coming back after you remove them. \"Cut the root\" removes a program with everything that could bring it back and keeps it off this PC.",
                      "Başqa proqramla birlikdə gələn proqramlar (adətən quraşdırıcıdakı işarəli \"təkliflər\") və silsən də geri qayıdan proqramlar. \"Kökünü kəs\" proqramı onu geri gətirə biləcək hər şeylə birlikdə silir və bir daha bu kompüterə qayıtmağa qoymur."),
        ["BnScan"] = ("🔍  Scan again", "🔍  Yenidən skan et"),
        ["BnScanning"] = ("Looking for hidden installs...", "Gizli quraşdırılanlar axtarılır..."),
        ["BnReadingEvents"] = ("Reading the Windows Installer log...", "Windows Installer jurnalı oxunur..."),
        ["BnReadingTimes"] = ("Working out when each program was installed...", "Hər proqramın nə vaxt quraşdırıldığı müəyyən edilir..."),
        ["BnReadingTraces"] = ("Checking the installations UpRoot recorded...", "UpRoot-un qeydə aldığı quraşdırmalar yoxlanılır..."),
        ["BnWait"] = ("The program list is still loading — try again in a moment.", "Proqram siyahısı hələ yüklənir — bir azdan yenidən cəhd et."),
        ["BnSummary"] = ("Found {0} program(s). Nothing is removed until you choose.", "{0} proqram tapıldı. Sən seçməyincə heç nə silinmir."),
        ["BnNothing"] = ("Nothing found — no program came along with another one.", "Heç nə tapılmadı — başqa proqramla birlikdə gələn proqram yoxdur."),
        ["BnUninstall"] = ("Uninstall", "Sil"),
        ["BnRootCut"] = ("✂  Cut the root", "✂  Kökünü kəs"),
        ["BnRootCutTip"] = ("Uninstall it, remove its updaters / services / tasks, and never let it come back",
                            "Sil, yeniləyicilərini / xidmətlərini / tapşırıqlarını da sil və bir daha qayıtmağa qoyma"),
        ["BnGroupReturned"] = ("Came back after its root was cut", "Kökü kəsildikdən sonra geri qayıdıb"),
        ["BnGroupReturnedSub"] = ("These programs are on your \"cut the root\" list but are installed again (the monitor was off, or they came through a Windows Installer package). Cut their root again.",
                                  "Bu proqramlar \"kökü kəsilənlər\" siyahısındadır, amma yenidən quraşdırılıb (monitor sönülü idi və ya Windows Installer paketi ilə gəliblər). Kökünü yenidən kəs."),
        ["BnReturnedDetail"] = ("Root cut on {0} — installed again", "Kökü {0} tarixində kəsilib — yenidən quraşdırılıb"),
        ["BnGroupTraced"] = ("The installer \"{0}\" also added these", "\"{0}\" quraşdırıcısı bunları da qoyub"),
        ["BnGroupTracedSub"] = ("UpRoot recorded this installation itself, so this is certain.", "UpRoot bu quraşdırmanı özü qeydə alıb — bu, dəqiqdir."),
        ["BnGroupLikely"] = ("Most likely came with \"{0}\"", "Çox güman ki, \"{0}\" ilə birlikdə gəlib"),
        ["BnGroupLikelySub"] = ("A program well known for riding along with other installers, installed within minutes of it by another company.",
                                "Başqa quraşdırıcılarla birlikdə gəlməsi ilə tanınan, başqa şirkətin proqramıdır və ondan bir neçə dəqiqə sonra quraşdırılıb."),
        ["BnGroupPossible"] = ("Installed at the same time as \"{0}\" — check", "\"{0}\" ilə eyni vaxtda quraşdırılıb — yoxla"),
        ["BnGroupPossibleSub"] = ("Programs of other companies installed within 3 minutes of it. If you installed them yourself, leave them.",
                                  "Ondan 3 dəqiqə ərzində quraşdırılmış başqa şirkətlərin proqramları. Özün quraşdırmısansa, toxunma."),
        ["BnGroupKnown"] = ("Often arrive with other programs", "Tez-tez başqa proqramlarla birlikdə gəlir"),
        ["BnGroupKnownSub"] = ("How they got here is unknown (installed before UpRoot was watching). If you don't use them, remove them.",
                               "Necə gəldikləri bilinmir (UpRoot izləməmişdən əvvəl quraşdırılıb). İstifadə etmirsənsə, sil."),
        ["BnInstaller"] = ("installer: {0}", "quraşdırıcı: {0}"),
        ["BnGapMin"] = ("{0} min apart", "{0} dəq fərqlə"),
        ["BnGapUnder1"] = ("same minute", "eyni dəqiqədə"),
        ["BnTagPup"] = ("Potentially unwanted", "Arzuolunmaz ola bilər"),
        ["BnTagOffer"] = ("Often bundled", "Tez-tez qoşulub gəlir"),
        ["BnTagReturned"] = ("Came back", "Geri qayıdıb"),
        ["BnCdmBlock"] = ("Don't let Windows install suggested apps by itself", "Windows-un təklif olunan tətbiqləri özbaşına quraşdırmasına icazə vermə"),
        ["BnCdmHint"] = ("Windows quietly installs promoted Store apps and games (e.g. Candy Crush, Spotify) — that is why they come back after you remove them. Untick to allow it again.",
                         "Windows reklam olunan Store tətbiqlərini və oyunları (məs. Candy Crush, Spotify) səssizcə quraşdırır — onlar silinəndən sonra buna görə geri qayıdır. Yenidən icazə vermək üçün işarəni götür."),
        ["GuardTitle"] = ("Root cut — not allowed back", "Kökü kəsilənlər — geri qayıtmağa icazə yoxdur"),
        ["GuardHint"] = ("While a program is on this list, the background monitor stops its installers (checked by name and digital signature) and tells you if it gets installed some other way. To install one of them again on purpose, remove it from the list first.",
                         "Proqram bu siyahıda olduqca arxa fon monitoru onun quraşdırıcılarını dayandırır (ad və rəqəmsal imza ilə yoxlanılır) və başqa yolla quraşdırılarsa, xəbər verir. Onlardan birini qəsdən yenidən quraşdırmaq istəsən, əvvəlcə siyahıdan çıxar."),
        ["GuardEmpty"] = ("No program yet. Use \"Cut the root\" here or in the Programs list (right-click).", "Hələ proqram yoxdur. Burada və ya Proqramlar siyahısında (sağ klik) \"Kökünü kəs\" seç."),
        ["GuardStatusOn"] = ("● Guard is active", "● Qoruma aktivdir"),
        ["GuardStatusStarting"] = ("○ Guard is starting...", "○ Qoruma başlayır..."),
        ["GuardDetail"] = ("matches \"{0}\"", "\"{0}\" sözünə uyğun"),
        ["GuardSigner"] = (" signed by {0}", ", imza: {0}"),
        ["GuardNever"] = ("Hasn't tried to come back", "Geri qayıtmağa cəhd etməyib"),
        ["GuardStats"] = ("Stopped {0}× — last: {1} ({2})", "{0} dəfə dayandırılıb — sonuncu: {1} ({2})"),
        ["GuardRemove"] = ("Allow again", "Yenidən icazə ver"),
        ["GuardRemoveConfirm"] = ("Remove \"{0}\" from the list? It will be able to install again.", "\"{0}\" siyahıdan çıxarılsın? Bundan sonra yenidən quraşdırıla biləcək."),
        ["GuardBlocked"] = ("{0} tried to come back ({1}) — stopped.", "{0} geri qayıtmağa çalışdı ({1}) — dayandırıldı."),
        ["GuardReinstalled"] = ("{0} was installed again. Open UpRoot → Hidden installs to cut its root.", "{0} yenidən quraşdırıldı. UpRoot → Gizli quraşdırılanlar bölməsindən kökünü kəs."),
        ["MonTipGuard"] = ("UpRoot — guarding removed programs", "UpRoot — silinən proqramlar qorunur"),
        ["CmRootCut"] = ("Cut the root (never comes back)", "Kökünü kəs (bir daha qayıtmasın)"),
        ["RootCutTitle"] = ("Cut the root", "Kökünü kəs"),
        ["GuardPausing"] = ("Pausing the guard for this program so its uninstaller can run...", "Bu proqramın silicisi işləyə bilsin deyə qoruma müvəqqəti dayandırılır..."),
        ["RootCutConfirm"] = ("Cut the root of {0}?\n\nUpRoot will:\n• run its uninstaller and remove all its leftovers\n• also remove its updaters, services, scheduled tasks and startup entries — found by its digital signature, even in other folders\n• keep it off this PC: if anything tries to install it again, the background monitor stops it\n\nTo install it again one day, remove it from the list on the Hidden installs page.",
                              "{0} kökündən kəsilsin?\n\nUpRoot:\n• onun silicisini işə salacaq və bütün qalıqlarını siləcək\n• yeniləyicilərini, xidmətlərini, planlaşdırılmış tapşırıqlarını və açılış yazılarını da siləcək — rəqəmsal imzasına görə, başqa qovluqlarda olsalar belə\n• onu bu kompüterdən uzaq tutacaq: nə isə onu yenidən quraşdırmağa çalışsa, arxa fon monitoru dayandıracaq\n\nNə vaxtsa yenidən quraşdırmaq istəsən, Gizli quraşdırılanlar bölməsindəki siyahıdan çıxar."),
        ["RootScanning"] = ("Looking for what could bring {0} back...", "{0}: geri gətirə biləcək şeylər axtarılır..."),
        ["RootRelated"] = ("These programs are from the same company and may install {0} again:\n\n{1}\n\nUninstall them too?",
                           "Bu proqramlar eyni şirkətindir və \"{0}\" proqramını yenidən quraşdıra bilər:\n\n{1}\n\nOnları da silmək istəyirsən?"),
        ["RootSrcSigner"] = ("Signed by {0}: {1}", "{0} imzalı: {1}"),
        ["RootSrcName"] = ("Name contains \"{0}\": {1}", "Adında \"{0}\" var: {1}"),
        ["CreatedBySamir"] = ("Created by Samir", "Samir tərəfindən yaradılıb"),
        // Sidebar groups
        ["GrpRemove"] = ("REMOVE", "SİLMƏ"),
        ["GrpSpeed"] = ("SPEED UP", "SÜRƏTLƏNDİRMƏ"),
        ["GrpSafety"] = ("SAFETY", "TƏHLÜKƏSİZLİK"),
        // Opening animation: "<prefix> Samir <suffix>"
        ["CreatedByPrefix"] = ("Created by", ""),
        ["CreatedBySuffix"] = ("", "tərəfindən yaradılıb"),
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
            "The restore point could not be created — UpRoot checked, and no new one exists (System Protection is probably off for drive C:).\n\nContinue anyway?",
            "Bərpa nöqtəsi yaradılmadı — UpRoot yoxladı, yenisi yoxdur (çox güman C: diski üçün System Protection bağlıdır).\n\nYenə də davam edilsin?"),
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
        ["UpdTitle"] = ("UPDATES", "YENİLƏMƏLƏR"),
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
        ["UpdPrompt"] = ("UpRoot {0} is available (you have {1}).\n\nDownload and install now?",
                         "UpRoot {0} çıxıb (sizdəki: {1}).\n\nİndi endirilib quraşdırılsın?"),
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
        ["AboutText"] = ("Removes programs together with their leftover files, folders and registry entries. Created by Samir.",
                         "Proqramları qalıq faylları, qovluqları və registry yazıları ilə birlikdə silir. Samir tərəfindən yaradılıb."),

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

        // ── 1.4: kinds / scan steps / reasons ──
        ["KindRegValue"] = ("Registry value", "Registry dəyəri"),
        ["KindFirewall"] = ("Firewall rule", "Firewall qaydası"),
        ["ScanClasses"] = ("Checking file types and shell extensions...", "Fayl növləri və shell əlavələri yoxlanılır..."),
        ["ScanValues"] = ("Checking Windows program lists...", "Windows proqram siyahıları yoxlanılır..."),
        ["ScanFirewall"] = ("Checking firewall rules...", "Firewall qaydaları yoxlanılır..."),
        ["ScanMsi"] = ("Reading Windows Installer data...", "Windows Installer məlumatları oxunur..."),
        ["ScanTrace"] = ("Adding traced installation data...", "İzlənən quraşdırma məlumatları əlavə edilir..."),
        ["Fingerprint"] = ("Analyzing \"{0}\" before uninstalling...", "\"{0}\" silinmədən əvvəl analiz edilir..."),
        ["R_AppPath"] = ("App Paths entry of the program's exe", "Proqramın exe-si üçün App Paths yazısı"),
        ["R_Client"] = ("Browser / mail client registration", "Brauzer / poçt klienti qeydiyyatı"),
        ["R_RegisteredApp"] = ("Registered application entry", "Qeydiyyatlı tətbiq yazısı"),
        ["R_ProgId"] = ("File type / link handler of the program", "Proqramın fayl növü / link işləyicisi"),
        ["R_Clsid"] = ("COM class / shell extension of the program", "Proqramın COM sinfi / shell əlavəsi"),
        ["R_ExtDefault"] = ("File extension linked to {0}", "{0} ilə əlaqəli fayl uzantısı"),
        ["R_ContextMenu"] = ("Right-click menu entry", "Sağ klik menyusu yazısı"),
        ["R_PathList"] = ("Windows list entry for the program's exe", "Proqramın exe-si üçün Windows siyahı yazısı"),
        ["R_Firewall"] = ("Firewall rule: {0}", "Firewall qaydası: {0}"),
        ["R_Msi"] = ("Windows Installer (MSI) component of the program", "Proqramın Windows Installer (MSI) komponenti"),
        ["R_Trace"] = ("Recorded during traced install ({0})", "İzlənən quraşdırmada qeyd edilib ({0})"),
        ["R_SharedWith"] = ("also used by {0}", "{0} tərəfindən də istifadə olunur"),
        ["E_Firewall"] = ("The firewall rule could not be removed.", "Firewall qaydası silinmədi."),
        ["E_Appx"] = ("Could not read Store apps.", "Store tətbiqləri oxunmadı."),

        // ── 1.4: smart warnings ──
        ["WarnTitle"] = ("Warning", "Xəbərdarlıq"),
        ["WarnRuntime"] = ("\"{0}\" is a runtime that other programs need. Removing it may stop them from working.\n\nRemove anyway?",
                           "\"{0}\" başqa proqramların ehtiyac duyduğu runtime-dır. Silinsə, onlar işləməyə bilər.\n\nYenə də silinsin?"),
        ["WarnDriver"] = ("\"{0}\" is a driver. Removing it may stop hardware (graphics, sound, USB, network) from working.\n\nRemove anyway?",
                          "\"{0}\" drayverdir. Silinsə, avadanlıq (qrafika, səs, USB, şəbəkə) işləməyə bilər.\n\nYenə də silinsin?"),
        ["WarnSystem"] = ("\"{0}\" is part of Windows or used by it. Removing it may cause problems.\n\nRemove anyway?",
                          "\"{0}\" Windows-un hissəsidir və ya Windows tərəfindən istifadə olunur. Silinsə, problem yarana bilər.\n\nYenə də silinsin?"),
        ["WarnSelf"] = ("UpRoot can't uninstall itself while it's running. Use Windows Settings → Apps instead.",
                        "UpRoot işləyərkən özünü silə bilməz. Bunun üçün Windows Ayarları → Tətbiqlər bölməsindən istifadə edin."),
        ["WarnStore"] = ("\"{0}\" is used by Windows or other apps. Removing it may cause problems.\n\nRemove anyway?",
                         "\"{0}\" Windows və ya digər tətbiqlər tərəfindən istifadə olunur. Silinsə, problem yarana bilər.\n\nYenə də silinsin?"),
        ["WarnShort_Runtime"] = ("runtime — other programs may need it", "runtime — başqa proqramlar ona ehtiyac duya bilər"),
        ["WarnShort_Driver"] = ("driver — hardware may stop working", "drayver — avadanlıq işləməyə bilər"),
        ["WarnShort_System"] = ("part of Windows", "Windows-un hissəsi"),

        // ── 1.4: batch uninstall ──
        ["UninstallN"] = ("🗑  Uninstall ({0})", "🗑  Sil ({0})"),
        ["CheckedCount"] = ("  •  checked: {0}", "  •  işarələnib: {0}"),
        ["BatchTitle"] = ("Batch uninstall", "Toplu silmə"),
        ["BatchConfirm"] = ("Uninstall {0} programs?\n\n{1}\n\nEach program's uninstaller opens in turn. Leftovers of all programs are shown together at the end.",
                            "{0} proqram silinsin?\n\n{1}\n\nHər proqramın silicisi növbə ilə açılacaq. Sonda bütün proqramların qalıqları birlikdə göstəriləcək."),
        ["BatchAttention"] = ("\n\n⚠ Needs attention:\n{0}", "\n\n⚠ Diqqət tələb edir:\n{0}"),
        ["BatchProgress"] = ("({0}/{1}) {2}", "({0}/{1}) {2}"),
        ["BatchSkipped"] = ("Skipped (still installed): {0}", "Buraxıldı (hələ quraşdırılıb): {0}"),
        ["BatchLeftoversTitle"] = ("{0} programs", "{0} proqram"),
        ["ColForProgram"] = ("Program", "Proqram"),
        ["CloseRunning"] = ("These programs are still running and lock files:\n\n{0}\n\nClose them before deleting?",
                            "Bu proqramlar hələ işləyir və faylları kilidləyir:\n\n{0}\n\nSilmədən əvvəl bağlansın?"),
        ["StillRunning"] = ("{0} process(es) could not be closed. Their locked files will be deleted after restart.",
                            "{0} proses bağlanmadı. Kilidli faylları kompüter yenidən başlayanda silinəcək."),

        // ── 1.4: forced uninstall ──
        ["Forced"] = ("⚡  Forced uninstall", "⚡  Məcburi silmə"),
        ["ForcedTitle"] = ("Forced uninstall", "Məcburi silmə"),
        ["ForcedHint"] = ("For programs that aren't in the list or whose uninstaller is broken. Choose the program's folder or its exe — UpRoot finds everything that belongs to it.",
                          "Siyahıda olmayan və ya silicisi xarab olan proqramlar üçün. Proqramın qovluğunu və ya exe-sini seçin — UpRoot ona aid hər şeyi tapacaq."),
        ["ForcedName"] = ("Program name", "Proqramın adı"),
        ["ForcedFolder"] = ("Program folder", "Proqramın qovluğu"),
        ["ForcedBrowseFolder"] = ("📂  Choose folder…", "📂  Qovluq seç…"),
        ["ForcedBrowseExe"] = ("📄  Choose exe…", "📄  Exe seç…"),
        ["ForcedScan"] = ("🔍  Find and remove", "🔍  Tap və sil"),
        ["ForcedNeedFolder"] = ("Choose the program's folder or exe first.", "Əvvəlcə proqramın qovluğunu və ya exe-sini seçin."),
        ["ForcedNeedName"] = ("Enter the program's name.", "Proqramın adını yazın."),
        ["ForcedUnsafeFolder"] = ("This folder can't be removed (it is a system or shared folder).", "Bu qovluq silinə bilməz (sistem və ya ümumi qovluqdur)."),
        ["ForcedFoundEntry"] = ("This folder belongs to \"{0}\", which is in the list. Use its normal uninstall instead?",
                                "Bu qovluq siyahıdakı \"{0}\" proqramına aiddir. Onun adi silinməsi istifadə edilsin?"),
        ["ExeFilter"] = ("Programs (*.exe)|*.exe", "Proqramlar (*.exe)|*.exe"),

        // ── 1.4: right-click menu ──
        ["CmUninstall"] = ("Uninstall", "Sil"),
        ["CmScan"] = ("Scan leftovers only", "Yalnız qalıqları skan et"),
        ["CmOpenFolder"] = ("Open install folder", "Quraşdırma qovluğunu aç"),
        ["CmRegistry"] = ("Show in Registry Editor", "Registry-də göstər"),
        ["CmGoogle"] = ("Search on Google", "Google-da axtar"),
        ["CmCopyName"] = ("Copy name", "Adı kopyala"),
        ["CmCheck"] = ("Check / uncheck", "İşarələ / işarəni sil"),
        ["CmNoFolder"] = ("No install folder was found for this program.", "Bu proqram üçün quraşdırma qovluğu tapılmadı."),

        // ── 1.4: Store apps ──
        ["NavStore"] = ("Store apps", "Store tətbiqləri"),
        ["StoreHint"] = ("Apps from the Microsoft Store and preinstalled Windows apps (for example Candy Crush, Xbox).",
                         "Microsoft Store-dan və Windows ilə gələn tətbiqlər (məsələn Candy Crush, Xbox)."),
        ["StoreLoading"] = ("Reading Store apps...", "Store tətbiqləri oxunur..."),
        ["StoreCount"] = ("Store apps: {0}", "Store tətbiqləri: {0}"),
        ["StoreAllUsers"] = ("Remove for all users (and new accounts)", "Bütün istifadəçilər (və yeni hesablar) üçün sil"),
        ["StoreRemove"] = ("🗑  Remove", "🗑  Sil"),
        ["StoreRemoveN"] = ("🗑  Remove ({0})", "🗑  Sil ({0})"),
        ["StoreConfirm"] = ("Remove {0} app(s)?\n\n{1}", "{0} tətbiq silinsin?\n\n{1}"),
        ["StoreRemoving"] = ("Removing {0}...", "{0} silinir..."),
        ["StoreDone"] = ("Removed: {0}. Failed: {1}.", "Silindi: {0}. Alınmadı: {1}."),
        ["StoreNonRemovable"] = ("\"{0}\" is a system app and can't be removed.", "\"{0}\" sistem tətbiqidir və silinə bilməz."),
        ["StoreSystem"] = ("System", "Sistem"),
        ["ColStatus"] = ("Status", "Status"),

        // ── 1.4: traced install ──
        ["NavTrace"] = ("Traced install", "İzlənən quraşdırma"),
        ["TrHint"] = ("Install a program through UpRoot: everything the installer adds is recorded, so it can be removed 100% later.",
                      "Proqramı UpRoot vasitəsilə quraşdırın: quraşdırıcının əlavə etdiyi hər şey qeyd olunur və sonra 100% silinə bilər."),
        ["TrInstall"] = ("📦  Choose installer and install…", "📦  Quraşdırıcını seç və quraşdır…"),
        ["TrFinish"] = ("✓  Finish tracking", "✓  İzləməni bitir"),
        ["TrCancel"] = ("Cancel", "Ləğv et"),
        ["TrStep1"] = ("1/3  Taking a snapshot before installation (this can take a minute)...", "1/3  Quraşdırmadan əvvəl sistemin şəkli çəkilir (bir dəqiqə çəkə bilər)..."),
        ["TrStep2"] = ("2/3  The installer is running. When the installation is completely finished, click \"Finish tracking\".",
                       "2/3  Quraşdırıcı işləyir. Quraşdırma tam bitəndə \"İzləməni bitir\" düyməsinə basın."),
        ["TrInstallerClosed"] = ("2/3  The installer has closed. If the installation is finished, click \"Finish tracking\".",
                                 "2/3  Quraşdırıcı bağlandı. Quraşdırma bitibsə, \"İzləməni bitir\" düyməsinə basın."),
        ["TrStep3"] = ("3/3  Taking a snapshot after installation...", "3/3  Quraşdırmadan sonra sistemin şəkli çəkilir..."),
        ["TrDone"] = ("Recorded \"{0}\": {1} file items, {2} registry items.", "\"{0}\" qeyd edildi: {1} fayl elementi, {2} registry elementi."),
        ["TrCancelled"] = ("Tracking cancelled.", "İzləmə ləğv edildi."),
        ["TrScanning"] = ("Snapshot: {0}", "Şəkil: {0}"),
        ["TrScanningRegistry"] = ("Snapshot: registry...", "Şəkil: registry..."),
        ["TrColDate"] = ("Date", "Tarix"),
        ["TrColName"] = ("Program", "Proqram"),
        ["TrColFiles"] = ("Files", "Fayllar"),
        ["TrColReg"] = ("Registry", "Registry"),
        ["TrDelete"] = ("🗑  Delete trace", "🗑  Qeydi sil"),
        ["TrDeleteConfirm"] = ("Delete the trace of \"{0}\"? The program stays installed — only the record is deleted.",
                               "\"{0}\" qeydi silinsin? Proqram quraşdırılmış qalır — yalnız qeyd silinir."),
        ["TrEmpty"] = ("No traced installations yet.", "Hələ izlənən quraşdırma yoxdur."),
        ["TrCount"] = ("Traces: {0}", "Qeydlər: {0}"),
        ["TrFilter"] = ("Installers (*.exe;*.msi)|*.exe;*.msi", "Quraşdırıcılar (*.exe;*.msi)|*.exe;*.msi"),
        ["TrBusy"] = ("A traced installation is already running.", "İzlənən quraşdırma artıq gedir."),

        // ── 1.5: process manager ──
        ["NavProcesses"] = ("Processes", "Proseslər"),
        ["PmHint"] = ("Running programs with their CPU and memory use. End a process, open its folder, or uninstall the program it belongs to.",
                      "İşləyən proqramlar və onların CPU, yaddaş istifadəsi. Prosesi bağlayın, qovluğunu açın və ya aid olduğu proqramı silin."),
        ["PmEnd"] = ("✕  End task", "✕  Bağla"),
        ["PmEndTree"] = ("End process tree", "Proses ağacını bağla"),
        ["PmOpenLocation"] = ("📂  Open file location", "📂  Fayl yerini aç"),
        ["PmUninstall"] = ("🗑  Uninstall program", "🗑  Proqramı sil"),
        ["PmCopyPath"] = ("Copy path", "Yolu kopyala"),
        ["PmColName"] = ("Name", "Ad"),
        ["PmColProcess"] = ("Process", "Proses"),
        ["PmColMemory"] = ("Memory", "Yaddaş"),
        ["PmStatus"] = ("Processes: {0}  •  CPU: {1}%  •  Memory: {2} / {3} GB ({4}%)",
                        "Proseslər: {0}  •  CPU: {1}%  •  Yaddaş: {2} / {3} GB ({4}%)"),
        ["PmBlocked"] = ("\"{0}\" is a core Windows process. Ending it would crash or log off Windows, so it can't be ended.",
                         "\"{0}\" Windows-un əsas prosesidir. Bağlansa, Windows çökər və ya hesabdan çıxar, ona görə bağlana bilməz."),
        ["PmWarn"] = ("\"{0}\" is a Windows process. Ending it can make the desktop or other programs stop working until they restart.\n\nEnd it anyway?",
                      "\"{0}\" Windows prosesidir. Bağlansa, iş masası və ya digər proqramlar yenidən başlayana qədər işləməyə bilər.\n\nYenə də bağlansın?"),
        ["PmTreeConfirm"] = ("End \"{0}\" and every process it started?", "\"{0}\" və onun başlatdığı bütün proseslər bağlansın?"),
        ["PmEndFailed"] = ("\"{0}\" could not be ended: {1}", "\"{0}\" bağlanmadı: {1}"),

        // ── 1.5: drivers + Windows Update ──
        ["NavCleanup"] = ("Driver cleanup", "Driver təmizliyi"),
        ["ClHint"] = ("Old driver versions and Windows Update leftovers that only take up space.",
                      "Yalnız yer tutan köhnə driver versiyaları və Windows Update qalıqları."),
        ["DrTitle"] = ("Old drivers", "Köhnə driverlər"),
        ["DrHint"] = ("Windows keeps every driver version it ever installed. \"Old version\" = a newer version is installed and no device uses it (selected automatically). \"Not in use\" = no connected device uses it right now, e.g. a phone or gadget that is unplugged — tick it yourself if you no longer use that device. \"In use\" and \"Current\" drivers keep your PC working and can't be removed; Windows itself refuses to remove a driver that is in use.",
                      "Windows quraşdırdığı hər driver versiyasını saxlayır. \"Köhnə versiya\" — daha yenisi var və heç bir cihaz istifadə etmir (avtomatik seçilir). \"İstifadə olunmur\" — hazırda qoşulu heç bir cihaz istifadə etmir, məs. ayrılmış telefon və ya cihaz; o cihazı artıq işlətmirsənsə, özün seç. \"İstifadədədir\" və \"Cari\" driverlər kompüterin işləməsi üçündür və silinmir; istifadədə olan driveri Windows özü silməyə imkan vermir."),
        ["DrScan"] = ("🔍  Scan drivers", "🔍  Driverləri skan et"),
        ["DrDelete"] = ("🗑  Delete ({0}, {1})", "🗑  Sil ({0}, {1})"),
        ["DrColDriver"] = ("Driver", "Driver"),
        ["DrColClass"] = ("Type", "Növ"),
        ["DrOld"] = ("Old version", "Köhnə versiya"),
        ["DrInUse"] = ("In use", "İstifadədədir"),
        ["DrSkipped"] = ("Kept", "Saxlanılır"),
        ["DrCurrent"] = ("Current", "Cari"),
        ["DrUnused"] = ("Not in use", "İstifadə olunmur"),
        ["DrScanning"] = ("Reading the driver store (this can take a minute)...", "Driver anbarı oxunur (bir dəqiqə çəkə bilər)..."),
        ["DrScanFailed"] = ("The driver list could not be read.", "Driver siyahısı oxunmadı."),
        ["DrSummary"] = ("Driver packages: {0}  •  old: {1} ({2})  •  not in use: {3} ({4})",
                         "Driver paketləri: {0}  •  köhnə: {1} ({2})  •  istifadə olunmur: {3} ({4})"),
        ["DrConfirmUnused"] = ("⚠ {0} of them are the only version of their driver ({1}). Delete them only if you no longer use those devices — otherwise the device will need its driver again (Windows Update or the maker's site) the next time it is connected.",
                               "⚠ Onlardan {0} ədədi öz driverinin yeganə versiyasıdır ({1}). Yalnız o cihazları artıq işlətmirsənsə sil — əks halda cihazı növbəti dəfə qoşanda driveri yenidən lazım olacaq (Windows Update və ya istehsalçının saytı)."),
        ["DrConfirm"] = ("Delete {0} old driver package(s) ({1})?\n\n{2}\n\nA newer version of each stays installed. If a device ever needs an old version, Windows Update can install it again.",
                         "{0} köhnə driver paketi ({1}) silinsin?\n\n{2}\n\nHər birinin daha yeni versiyası quraşdırılmış qalır. Hansısa cihaza köhnə versiya lazım olsa, Windows Update onu yenidən quraşdıra bilər."),
        ["DrDeleting"] = ("Deleting {0} {1}...", "{0} {1} silinir..."),
        ["DrDone"] = ("Drivers removed: {0}. Failed: {1}. Freed: {2}.", "Silinən driverlər: {0}. Alınmayan: {1}. Boşalan yer: {2}."),
        ["WuTitle"] = ("Windows Update leftovers", "Windows Update qalıqları"),
        ["WuAnalyze"] = ("🔍  Analyze", "🔍  Analiz et"),
        ["WuClean"] = ("🧹  Clean selected", "🧹  Seçilənləri təmizlə"),
        ["WuDownload"] = ("Downloaded update files (SoftwareDistribution)", "Endirilmiş yeniləmə faylları (SoftwareDistribution)"),
        ["WuDo"] = ("Delivery Optimization cache", "Delivery Optimization keşi"),
        ["WuDism"] = ("Old Windows components (WinSxS, DISM)", "Köhnə Windows komponentləri (WinSxS, DISM)"),
        ["WuDismTime"] = ("5–20 minutes", "5–20 dəqiqə"),
        ["WuAnalyzing"] = ("Measuring...", "Ölçülür..."),
        ["WuAnalyzed"] = ("Can be freed: {0} (plus old components, measured while cleaning).", "Boşaldıla bilər: {0} (üstəlik köhnə komponentlər, təmizləmə zamanı ölçülür)."),
        ["WuConfirm"] = ("Clean the selected Windows Update leftovers? Windows Update services are restarted for a moment.",
                         "Seçilən Windows Update qalıqları təmizlənsin? Windows Update servisləri qısa müddətə yenidən başladılacaq."),
        ["WuConfirmDism"] = ("\n\nCleaning old Windows components can take 5–20 minutes. Don't turn off the computer meanwhile.",
                             "\n\nKöhnə Windows komponentlərinin təmizlənməsi 5–20 dəqiqə çəkə bilər. Bu müddətdə kompüteri söndürməyin."),
        ["WuCleaningDownload"] = ("Cleaning downloaded update files...", "Endirilmiş yeniləmə faylları təmizlənir..."),
        ["WuCleaningDo"] = ("Cleaning the Delivery Optimization cache...", "Delivery Optimization keşi təmizlənir..."),
        ["WuCleaningDism"] = ("Cleaning old Windows components (this takes a while)...", "Köhnə Windows komponentləri təmizlənir (bir az çəkir)..."),
        ["WuDone"] = ("Done. Freed: {0}.", "Hazırdır. Boşalan yer: {0}."),

        // ── 1.5: automatic tracking ──
        ["AtTitle"] = ("Automatic install tracking", "Avtomatik quraşdırma izləməsi"),
        ["AtHint"] = ("Runs in the background (icon next to the clock). When you start any installer, everything it adds is recorded, so the program can later be removed 100%.",
                      "Arxa planda işləyir (saatın yanında ikon). İstənilən quraşdırıcını açanda onun əlavə etdiyi hər şey qeyd olunur və proqram sonra 100% silinə bilər."),
        ["AtEnable"] = ("Track new installations automatically", "Yeni quraşdırmaları avtomatik izlə"),
        ["AtWorking"] = ("Applying...", "Tətbiq edilir..."),
        ["AtStatusOn"] = ("● Automatic tracking is on — new installations are recorded in the background.",
                          "● Avtomatik izləmə aktivdir — yeni quraşdırmalar arxa planda qeyd olunur."),
        ["AtStatusOff"] = ("○ Automatic tracking is off.", "○ Avtomatik izləmə söndürülüb."),
        ["AtStatusStarting"] = ("● Automatic tracking is on — the background monitor is starting.", "● Avtomatik izləmə aktivdir — arxa plan monitoru başlayır."),
        ["TrColSource"] = ("Recorded", "Qeyd"),
        ["TrSourceAuto"] = ("Automatic", "Avtomatik"),
        ["TrSourceManual"] = ("Manual", "Əl ilə"),
        ["MonTitle"] = ("UpRoot", "UpRoot"),
        ["MonPreparing"] = ("Preparing to track \"{0}\" — the installer continues in a moment.", "\"{0}\" izlənməyə hazırlanır — quraşdırıcı bir azdan davam edəcək."),
        ["MonTracking"] = ("Tracking the installation of \"{0}\".", "\"{0}\" quraşdırması izlənir."),
        ["MonRecorded"] = ("\"{0}\" was recorded — it can be removed completely later.", "\"{0}\" qeyd edildi — sonra tam silinə bilər."),
        ["MonTip"] = ("UpRoot — tracking installations", "UpRoot — quraşdırmalar izlənir"),
        ["MonTipPaused"] = ("UpRoot — tracking paused", "UpRoot — izləmə dayandırılıb"),
        ["MonOpen"] = ("Open UpRoot", "UpRoot-u aç"),
        ["MonPause"] = ("Pause tracking", "İzləməni dayandır"),
        ["MonResume"] = ("Resume tracking", "İzləməni davam etdir"),
        ["MonExit"] = ("Exit (until next sign-in)", "Çıx (növbəti girişə qədər)"),

        // ── 1.6: background analysis ──
        ["BgAnalyze"] = ("🔍  Analyze background", "🔍  Arxa planı analiz et"),
        ["BgTitle"] = ("Background analysis", "Arxa plan analizi"),
        ["BgHint"] = ("Programs that run in the background but aren't part of Windows, drivers or security software. Windows itself, hardware software, antivirus and programs you have open are not listed.",
                      "Arxa planda işləyən, amma Windows-a, driverlərə və ya təhlükəsizlik proqramlarına aid olmayan proqramlar. Windows-un özü, avadanlıq proqramları, antivirus və açıq olan proqramlar göstərilmir."),
        ["BgHeader"] = ("{0} background program(s) use {1} of memory and {2}% CPU", "{0} arxa plan proqramı {1} yaddaş və {2}% CPU istifadə edir"),
        ["BgHeaderSuspicious"] = ("  •  ⚠ {0} look suspicious", "  •  ⚠ {0} dənəsi şübhəlidir"),
        ["BgEmpty"] = ("✓ Nothing unnecessary is running in the background.", "✓ Arxa planda lazımsız heç nə işləmir."),
        ["BgMeasuring"] = ("Measuring CPU and memory...", "CPU və yaddaş ölçülür..."),
        ["BgStartup"] = ("Checking what starts with Windows...", "Windows ilə nəyin başladığı yoxlanılır..."),
        ["BgClassifying"] = ("Checking publishers and signatures...", "Naşirlər və imzalar yoxlanılır..."),
        ["BgColType"] = ("Type", "Növ"),
        ["BgColStartup"] = ("Starts with Windows", "Windows ilə başlayır"),
        ["BgCat_Suspicious"] = ("⚠ Suspicious", "⚠ Şübhəli"),
        ["BgCat_Updater"] = ("Updater / helper", "Yeniləyici / köməkçi"),
        ["BgCat_Background"] = ("Background", "Arxa plan"),
        ["BgCat_Foreground"] = ("Open program", "Açıq proqram"),
        ["BgCat_Hardware"] = ("Hardware", "Avadanlıq"),
        ["BgCat_Security"] = ("Security", "Təhlükəsizlik"),
        ["BgCat_System"] = ("Windows", "Windows"),
        ["BgR_FakeSystem"] = ("Has the name of a Windows system process but runs from outside the Windows folder — a common disguise of malware.",
                              "Windows sistem prosesinin adını daşıyır, amma Windows qovluğundan kənarda işləyir — zərərli proqramların tez-tez istifadə etdiyi gizlənmə üsuludur."),
        ["BgR_WindowsNotMs"] = ("Runs from the Windows folder, is not from Microsoft and has no valid digital signature — malware often hides there this way.",
                                "Windows qovluğundan işləyir, Microsoft-a aid deyil və etibarlı rəqəmsal imzası yoxdur — zərərli proqramlar tez-tez belə gizlənir."),
        ["BgR_Unsigned"] = ("No publisher and no digital signature, running from a user folder (AppData / Temp / Downloads).",
                            "Naşiri və rəqəmsal imzası yoxdur, istifadəçi qovluğundan (AppData / Temp / Downloads) işləyir."),
        ["BgR_Updater"] = ("Updater or helper running in the background — not needed to use the program.",
                           "Arxa planda işləyən yeniləyici və ya köməkçi — proqramı istifadə etmək üçün lazım deyil."),
        ["BgR_NoWindow"] = ("Runs in the background without a window.", "Pəncərəsiz arxa planda işləyir."),
        ["BgR_Autostart"] = ("Starts with Windows and runs in the background without a window.", "Windows ilə başlayır və pəncərəsiz arxa planda işləyir."),
        ["BgR_Exe"] = ("The program file found by the background analysis", "Arxa plan analizinin tapdığı proqram faylı"),
        ["BgNoAutostart"] = ("—", "—"),
        ["BgNoOwner"] = ("(not in the program list)", "(proqram siyahısında yoxdur)"),
        ["BgStart_RunKey"] = ("Registry (Run)", "Registry (Run)"),
        ["BgStart_StartupFolder"] = ("Startup folder", "Startup qovluğu"),
        ["BgStart_Task"] = ("Scheduled task", "Planlı tapşırıq"),
        ["BgStart_Service"] = ("Service", "Servis"),
        ["BgSigned"] = ("signed by {0}", "{0} tərəfindən imzalanıb"),
        ["BgSignedValid"] = ("signed by {0} — signature verified by Windows ✓", "{0} tərəfindən imzalanıb — imza Windows tərəfindən təsdiqlənib ✓"),
        ["BgSignedInvalid"] = ("says it is signed by {0}, but Windows could not verify the signature", "{0} imzası var deyir, amma Windows imzanı təsdiqləyə bilmədi"),
        ["BgR_WindowsSigned"] = ("Runs from the Windows folder; not Microsoft, but signed by its company and verified — common for device software (e.g. Razer, GIGABYTE). Not needed for Windows itself.",
                                 "Windows qovluğundan işləyir; Microsoft-a aid deyil, amma şirkəti tərəfindən imzalanıb və təsdiqlənib — cihaz proqramlarında (Razer, GIGABYTE və s.) adi haldır. Windows-un özü üçün lazım deyil."),
        ["BgUnsigned"] = ("no digital signature", "rəqəmsal imza yoxdur"),
        ["BgDisable"] = ("⏻  Turn off autostart", "⏻  Avto-başlamanı söndür"),
        ["BgRemove"] = ("🗑  Remove deeply", "🗑  Dərindən sil"),
        ["BgEndConfirm"] = ("End \"{0}\" ({1} process(es))? It may start again with Windows.", "\"{0}\" ({1} proses) bağlansın? Windows ilə yenidən başlaya bilər."),
        ["BgEnded"] = ("\"{0}\" was ended.", "\"{0}\" bağlandı."),
        ["BgDisableConfirm"] = ("Stop \"{0}\" from starting with Windows? The program stays installed.\n\n{1}\n\nA backup is kept on the Backups page.",
                                "\"{0}\" Windows ilə başlamasın? Proqram quraşdırılmış qalır.\n\n{1}\n\nYedək \"Yedəklər\" səhifəsində saxlanılır."),
        ["BgDisabled"] = ("\"{0}\" no longer starts with Windows.", "\"{0}\" artıq Windows ilə başlamır."),
        ["BgRemoveConfirm"] = ("Remove \"{0}\" deeply?\n\n{1}", "\"{0}\" dərindən silinsin?\n\n{1}"),
        ["BgRemoveOwner"] = ("It belongs to \"{0}\". That program will be uninstalled together with all its leftovers.",
                             "O, \"{0}\" proqramına aiddir. Həmin proqram bütün qalıqları ilə birlikdə silinəcək."),
        ["BgRemoveOrphan"] = ("It isn't in the program list. Its processes will be ended, then its folder, autostart entries and leftovers will be found — you choose what to delete.",
                              "Proqram siyahısında yoxdur. Prosesləri bağlanacaq, sonra qovluğu, avto-başlama yazıları və qalıqları tapılacaq — nəyi siləcəyinizi siz seçəcəksiniz."),

        // Errors
        ["E_ProtectedPath"] = ("Protected path — not touched", "Qorunan yoldur, toxunulmadı"),
        ["E_ProtectedKey"] = ("Protected key — not touched", "Qorunan açardır, toxunulmadı"),
        ["E_ScDelete"] = ("sc delete failed", "sc delete uğursuz oldu"),
        ["E_SchtasksDelete"] = ("schtasks /Delete failed", "schtasks /Delete uğursuz oldu"),
        ["E_ProcessNotStarted"] = ("The process did not start.", "Proses başlamadı."),

        // ── 2.3: confirm dialog ──
        ["CdHead"] = ("Uninstall {0}?", "{0} silinsin?"),
        ["CdSteps"] = ("1. The program's own uninstaller opens\n2. UpRoot looks for what it left behind\n3. You see every leftover and choose what to delete",
                       "1. Proqramın öz silicisi açılır\n2. UpRoot ondan qalanları axtarır\n3. Hər qalığı görürsünüz və nəyi siləcəyinizi seçirsiniz"),
        ["CdBatchHead"] = ("Uninstall {0} programs?", "{0} proqram silinsin?"),
        ["CdBatchSub"] = ("Their uninstallers open one after another.", "Silicilər bir-birinin ardınca açılacaq."),
        ["CdBatchSteps"] = ("The leftovers of all programs are shown together at the end — you choose what to delete.",
                            "Sonda bütün proqramların qalıqları birlikdə göstəriləcək — nəyi siləcəyinizi siz seçəcəksiniz."),
        ["CdAttention"] = ("These need attention:", "Bunlar diqqət tələb edir:"),
        ["CdRootHead"] = ("Cut the root of {0}?", "{0} — kökü kəsilsin?"),
        ["CdRootSub"] = ("For programs that keep coming back.", "Özü-özünə geri qayıdan proqramlar üçün."),
        ["CdRootSteps"] = ("1. Its uninstaller runs and its leftovers are found\n2. Its updaters, services, tasks and startup entries are found too — by its digital signature, even in other folders\n3. If anything tries to install it again, the background guard stops it\n\nTo allow it again one day, remove it from the list on the Hidden installs page.",
                           "1. Silicisi işə düşür və qalıqları tapılır\n2. Yeniləyiciləri, servisləri, tapşırıqları və avto-başlama yazıları da tapılır — rəqəmsal imzasına görə, başqa qovluqlarda olsa belə\n3. Kimsə onu yenidən quraşdırmağa çalışsa, arxa plandakı qoruma dayandırır\n\nGələcəkdə yenə icazə vermək üçün onu Gizli quraşdırılanlar səhifəsindəki siyahıdan çıxarın."),
        ["CdOk"] = ("Uninstall", "Sil"),
        ["CdRootOk"] = ("Cut the root", "Kökünü kəs"),
        ["CdRestoreHint"] = ("Lets you undo system changes if something goes wrong. Takes about a minute.",
                             "Nəsə səhv getsə, sistem dəyişikliklərini geri qaytarmağa imkan verir. Təxminən bir dəqiqə çəkir."),

        // ── 2.3: leftovers window ──
        ["CatFiles"] = ("Folders and files", "Qovluqlar və fayllar"),
        ["CatShortcuts"] = ("Shortcuts", "Qısayollar"),
        ["CatRegistry"] = ("Registry", "Registry"),
        ["CatFirewall"] = ("Firewall", "Firewall"),
        ["CatStartup"] = ("Startup and tasks", "Açılış və tapşırıqlar"),
        ["StRemoved"] = ("removed", "silindi"),
        ["StAfterRestart"] = ("after restart", "yenidən başladanda"),
        ["StFailed"] = ("not removed", "silinmədi"),
        ["LvScanningTitle"] = ("Looking for what {0} left behind", "{0} — qalıqlar axtarılır"),
        ["LvProgramOf"] = ("Program {0} of {1}: {2}", "{0}/{1} proqram: {2}"),
        ["LvFound"] = ("found", "tapıldı"),
        ["LvFoundSize"] = ("found · {0}", "tapıldı · {0}"),
        ["LvLeft"] = ("left", "qaldı"),
        ["LvCleanTitle"] = ("{0} — removed cleanly", "{0} — təmiz silinib"),
        ["LvHint"] = ("Ticked items are certain. Yellow ones may belong to something else — tick them only if you are sure.",
                      "İşarəli olanlar dəqiqdir. Sarı olanlar başqa şeyə aid ola bilər — yalnız əminsinizsə işarələyin."),
        ["LvStillScanning"] = ("Still searching — you can choose once it's done.", "Hələ axtarılır — bitəndə seçə biləcəksiniz."),
        ["LvDeletingTitle"] = ("{0} — deleting leftovers", "{0} — qalıqlar silinir"),
        ["LvAllRemovedTitle"] = ("{0} — all clean ✓", "{0} — hamısı təmizləndi ✓"),
        ["LvRemovedTitle"] = ("{0} — leftovers deleted", "{0} — qalıqlar silindi"),
        ["LvBackupNote"] = ("Files went to the Recycle Bin (locked ones are deleted at restart, without the Recycle Bin); registry entries were backed up — restore them on the Backups page.",
                            "Fayllar Zibil qutusuna getdi (kilidli olanlar yenidən başladanda Zibil qutusuz silinir); registry yazıları yedəkləndi — Yedəklər səhifəsindən geri qaytara bilərsiniz."),
        ["OpenBackup"] = ("Open backup", "Yedəyi aç"),

        // ── 2.4 ──
        ["CloseWhileDeleting"] = ("Leftovers are being deleted right now. Please wait until it finishes — stopping halfway could leave things half removed.",
                                  "Qalıqlar hazırda silinir. Zəhmət olmasa bitənə qədər gözləyin — yarıda dayandırmaq işi yarımçıq qoya bilər."),
        ["CloseWhileBusy"] = ("UpRoot is still working (uninstalling or waiting for you to choose leftovers).\n\nClose anyway? The program's own uninstaller keeps running, but leftovers will not be removed.",
                              "UpRoot hələ işləyir (silir və ya qalıqları seçməyinizi gözləyir).\n\nYenə də bağlansın? Proqramın öz silicisi işləməyə davam edəcək, amma qalıqlar silinməyəcək."),
        ["E_RebootSchedule"] = ("could not be deleted now or scheduled for restart ({0})", "indi silinmədi və yenidən başlatmaya da planlaşdırıla bilmədi ({0})"),
        ["E_RegBackup"] = ("registry backup failed — not deleted", "registry yedəklənmədi — silinmədi"),

        // ── 2.11: deeper leftover scan ──
        ["ScanMorePlaces"] = ("Checking Common Files, other user accounts, crash reports, installer cache...", "Common Files, digər istifadəçilər, xəta hesabatları, quraşdırıcı keşi yoxlanılır..."),
        ["ScanEventLog"] = ("Checking event log sources...", "Hadisə jurnalı mənbələri yoxlanılır..."),
        ["ScanRegRefs"] = ("Searching the whole registry for references to the program folder...", "Bütün registry-də proqram qovluğuna istinadlar axtarılır..."),
        ["R_SavedGames"] = ("Game saves folder named like the program (your saves — check first)", "Proqram adında oyun yaddaş qovluğu (oyun yaddaşlarınız — əvvəlcə yoxlayın)"),
        ["R_OtherUser"] = ("Same program's data in another user account ({0})", "Eyni proqramın başqa istifadəçidəki məlumatı ({0})"),
        ["R_CrashDump"] = ("Crash dump of the program's exe", "Proqram exe-sinin çökmə faylı"),
        ["R_ErrorReport"] = ("Windows error report of the program's exe", "Proqram exe-si üçün Windows xəta hesabatı"),
        ["R_PackageCache"] = ("Installer cache of the program (Package Cache)", "Proqramın quraşdırıcı keşi (Package Cache)"),
        ["R_Tracing"] = ("Network trace settings Windows keeps for the program's exe", "Windows-un proqram exe-si üçün saxladığı şəbəkə izləmə ayarları"),
        ["R_EventLog"] = ("Event log source registered by the program ({0})", "Proqramın qeyd etdiyi hadisə jurnalı mənbəyi ({0})"),
        ["R_KeyRefsOnly"] = ("Registry key that only points into the program folder", "Yalnız proqram qovluğuna istinad edən registry açarı"),
        ["R_ValueRefs"] = ("Registry value that points into the program folder", "Proqram qovluğuna istinad edən registry dəyəri"),

        // ── 2.10: tick several rows and act on all of them ──
        ["BkDeleteN"] = ("🗑  Delete ({0})", "🗑  Sil ({0})"),
        ["BkDeleteConfirmN"] = ("Delete {0} backups? This can't be undone.\n\n{1}", "{0} yedək silinsin? Bu geri qaytarıla bilməz.\n\n{1}"),
        ["TrDeleteN"] = ("🗑  Delete ({0})", "🗑  Sil ({0})"),
        ["TrDeleteConfirmN"] = ("Delete {0} traces? The programs stay installed — only the records are deleted.\n\n{1}",
                                "{0} qeyd silinsin? Proqramlar quraşdırılmış qalır — yalnız qeydlər silinir.\n\n{1}"),
        ["BulkErrors"] = ("Some could not be deleted:\n\n{0}", "Bəziləri silinmədi:\n\n{0}"),
        ["BnUninstallN"] = ("🗑  Uninstall selected ({0})", "🗑  Seçilənləri sil ({0})"),
        ["GuardRemoveN"] = ("Allow selected again ({0})", "Seçilənlərə yenidən icazə ver ({0})"),
        ["GuardRemoveConfirmN"] = ("Remove {0} programs from the list? They will be able to install again.\n\n{1}",
                                   "{0} proqram siyahıdan çıxarılsın? Bundan sonra yenidən quraşdırıla biləcəklər.\n\n{1}"),
        ["BgEndN"] = ("✕  End ({0})", "✕  Bağla ({0})"),
        ["BgEndConfirmN"] = ("End {0} programs ({1} processes)? They may start again with Windows.\n\n{2}",
                             "{0} proqram ({1} proses) bağlansın? Windows ilə yenidən başlaya bilərlər.\n\n{2}"),
        ["BgEndedN"] = ("{0} programs were ended.", "{0} proqram bağlandı."),
        ["BgDisableN"] = ("⏻  Turn off autostart ({0})", "⏻  Avto-başlamanı söndür ({0})"),
        ["BgDisableConfirmN"] = ("Stop {0} programs from starting with Windows? They stay installed.\n\n{1}\n\nA backup is kept on the Backups page.",
                                 "{0} proqramın Windows ilə başlaması dayandırılsın? Proqramlar quraşdırılmış qalır.\n\n{1}\n\nYedək \"Yedəklər\" səhifəsində saxlanılır."),
        ["BgDisabledN"] = ("{0} programs no longer start with Windows.", "{0} proqram artıq Windows ilə başlamır."),
        ["BgRemoveN"] = ("🗑  Remove deeply ({0})", "🗑  Dərindən sil ({0})"),
        ["BgRemoveConfirmN"] = ("Remove {0} programs deeply?\n\n{1}\n\nThose in the program list are uninstalled together, with their leftovers. The others are handled one after another — you choose what to delete.",
                                "{0} proqram dərindən silinsin?\n\n{1}\n\nProqram siyahısında olanlar birlikdə, izləri ilə silinir. Qalanları bir-bir göstərilir — nəyin silinəcəyini siz seçirsiniz."),

        // ── 2.8: lock finder + Explorer menu ──
        ["LkTitle"] = ("Who is using this file?", "Bu faylı kim tutur?"),
        ["LkWho"] = ("Who is using it?", "Kim tutur?"),
        ["LkStepRm"] = ("Asking Windows which programs use it...", "Windows-dan hansı proqramların istifadə etdiyi soruşulur..."),
        ["LkStepHandles"] = ("Checking every open file in every program...", "Bütün proqramlarda açıq fayllar yoxlanılır..."),
        ["LkStepRunning"] = ("Checking programs running from here...", "Buradan işləyən proqramlar yoxlanılır..."),
        ["LkFound"] = ("{0} program(s) are using it:", "{0} proqram bunu tutur:"),
        ["LkNone"] = ("No program has it open. ✓\nIf it still can't be deleted, Windows itself (or an antivirus) is using it — \"Delete at restart\" removes it.",
                      "Heç bir proqramda açıq deyil. ✓\nYenə də silinmirsə, onu Windows-un özü (və ya antivirus) istifadə edir — \"Restartda sil\" silər."),
        ["LkGone"] = ("It no longer exists.", "Artıq mövcud deyil."),
        ["LkWhyOpen"] = ("keeps the file open", "faylı açıq saxlayır"),
        ["LkWhyFolderFiles"] = ("keeps {0} item(s) of the folder open", "qovluqdakı {0} elementi açıq saxlayır"),
        ["LkWhyUses"] = ("uses it (reported by Windows)", "istifadə edir (Windows bildirir)"),
        ["LkWhyRunsFromFile"] = ("runs from this file", "bu fayldan işləyir"),
        ["LkWhyRunsFromFolder"] = ("runs from this folder", "bu qovluqdan işləyir"),
        ["LkWhyExplorer"] = ("open in Explorer (preview / window)", "Explorer-də açıqdır (önizləmə / pəncərə)"),
        ["LkWhyCritical"] = ("part of Windows — not touched", "Windows-un hissəsidir — toxunulmur"),
        ["LkService"] = ("service: {0}", "servis: {0}"),
        ["LkEnd"] = ("End program", "Prosesi bağla"),
        ["LkStopService"] = ("Stop service", "Servisi dayandır"),
        ["LkUnlock"] = ("Unlock", "Kilidi aç"),
        ["LkRescan"] = ("⟳  Check again", "⟳  Yenidən yoxla"),
        ["LkRestartDelete"] = ("Delete at restart", "Restartda sil"),
        ["LkUnlockAll"] = ("Unlock all", "Kilidləri aç"),
        ["LkUnlockDelete"] = ("Unlock and delete", "Kilidləri aç və sil"),
        ["LkEndConfirm"] = ("End \"{0}\"?\n\nUnsaved work in it will be lost.", "\"{0}\" bağlansın?\n\nOrada yadda saxlanmamış iş itəcək."),
        ["LkEndWarnSystem"] = ("\"{0}\" is a Windows process. Ending it may close windows or briefly disturb the desktop.\n\nEnd it anyway?",
                               "\"{0}\" Windows prosesidir. Bağlansa, pəncərələr bağlana və ya masaüstü qısa müddət pozula bilər.\n\nYenə də bağlansın?"),
        ["LkEndFailed"] = ("\"{0}\" could not be ended: {1}", "\"{0}\" bağlanmadı: {1}"),
        ["LkUnlockConfirm"] = ("Close the file in these programs?\n\n{0}\n\nThe programs keep running, but they lose access to this file — unsaved changes to it may be lost, and a program may show an error.",
                               "Bu proqramlarda fayl bağlansın?\n\n{0}\n\nProqramlar işləməyə davam edir, amma bu fayla çıxışı kəsilir — fayldakı yadda saxlanmamış dəyişikliklər itə, proqram xəta göstərə bilər."),
        ["LkUnlockWarnSystem"] = ("\n\n⚠ One of them is a Windows process.", "\n\n⚠ Onlardan biri Windows prosesidir."),
        ["LkUnlocking"] = ("Unlocking: {0}...", "Kilid açılır: {0}..."),
        ["LkEnding"] = ("Ending: {0}...", "Bağlanır: {0}..."),
        ["LkStillHeld"] = ("These programs still hold it (they run from it or have it loaded — only ending them helps):\n\n{0}\n\nEnd them?",
                           "Bu proqramlar hələ də tutur (buradan işləyir və ya yaddaşa yükləyib — yalnız bağlamaq kömək edər):\n\n{0}\n\nBağlansın?"),
        ["LkFreed"] = ("Unlocked. ✓", "Kilid açıldı. ✓"),
        ["LkCriticalLeft"] = ("A part of Windows still uses it — only \"Delete at restart\" can remove it.", "Windows-un bir hissəsi hələ də istifadə edir — yalnız \"Restartda sil\" silə bilər."),
        ["LkDeleteConfirm"] = ("Unlock and send to the Recycle Bin?\n\n{0}", "Kilid açılıb Zibil qutusuna göndərilsin?\n\n{0}"),
        ["LkStillLockedRestart"] = ("It is still in use, so it can't be deleted now.\n\nDelete it at the next restart instead?",
                                    "Hələ də istifadədədir, ona görə indi silinmir.\n\nNövbəti açılışda silinsin?"),
        ["LkDeleted"] = ("Deleted — it is in the Recycle Bin. ✓", "Silindi — Zibil qutusundadır. ✓"),
        ["LkDeleteFailed"] = ("Could not delete: {0}\n\nDelete it at the next restart instead?", "Silinmədi: {0}\n\nNövbəti açılışda silinsin?"),
        ["LkStillExists"] = ("it still exists", "hələ də mövcuddur"),
        ["LkRestartConfirm"] = ("Delete at the next restart?\n\n{0}", "Növbəti açılışda silinsin?\n\n{0}"),
        ["LkScheduled"] = ("It will be deleted when Windows restarts.", "Windows yenidən başlayanda silinəcək."),
        ["LkScheduleFailed"] = ("Windows did not accept it for deletion at restart.", "Windows yenidən başladanda silməyə qəbul etmədi."),
        ["LkProtected"] = ("a part of Windows — not touched", "Windows-un hissəsidir — toxunulmur"),
        ["LkStillRunning"] = ("still running", "hələ də işləyir"),
        ["CtxUninstall"] = ("Remove with UpRoot", "UpRoot ilə kökündən sil"),
        ["CtxUnlock"] = ("Unlock (who is using it?)", "Kilidi aç (kim tutur?)"),
        ["CtxBusy"] = ("UpRoot is busy with another removal. Try again when it has finished.", "UpRoot başqa silmə ilə məşğuldur. O bitəndən sonra yenidən yoxlayın."),
        ["CtxStoreApp"] = ("This is a Microsoft Store app — remove it on the Store apps page.", "Bu Microsoft Store tətbiqidir — onu Store tətbiqləri səhifəsində silin."),
        ["CtxNotProgram"] = ("No installed program owns this:\n{0}\n\nIt is not inside a program folder that can be removed safely.",
                             "Bunun sahibi olan quraşdırılmış proqram tapılmadı:\n{0}\n\nTəhlükəsiz silinə bilən proqram qovluğunun içində deyil."),
        ["CtxNoTarget"] = ("The shortcut doesn't point to a file.", "Qısayol heç bir fayla aparmır."),
        ["CtxMissing"] = ("Not found:\n{0}", "Tapılmadı:\n{0}"),
        ["CtxNotProgramFile"] = ("This file is not a program or a shortcut. To free it, use \"Unlock (who is using it?)\" in the right-click menu.",
                                 "Bu fayl proqram və ya qısayol deyil. Onu azad etmək üçün sağ klik menyusundakı \"Kilidi aç (kim tutur?)\" seçin."),
        ["CtxInsideProgram"] = ("What you chose is inside the folder of \"{0}\":\n{1}\n\nThe whole program \"{0}\" will be removed. Continue?",
                                "Seçdiyiniz element \"{0}\" proqramının qovluğundadır:\n{1}\n\nBütün \"{0}\" proqramı silinəcək. Davam edilsin?"),
        ["SetExplorerMenu"] = ("Explorer menu (right-click)", "Explorer menyusu (sağ klik)"),
        ["SetExplorerMenuTip"] = ("\"UpRoot\" in the right-click menu of programs, shortcuts, files and folders. On Windows 11 it is under \"Show more options\" (or Shift + right-click).",
                                  "Proqram, qısayol, fayl və qovluqların sağ klik menyusunda \"UpRoot\". Windows 11-də \"Daha çox seçim göstər\" altındadır (və ya Shift + sağ klik)."),

        // ── 2.7: compact settings ──
        ["SetGeneral"] = ("GENERAL", "ÜMUMİ"),
        ["SetTracking"] = ("TRACKING", "İZLƏMƏ"),
        ["SetLogs"] = ("Log folder", "Log qovluğu"),
        ["ThemeWinAccentShort"] = ("Windows accent colour", "Windows vurğu rəngi"),
        ["ThemeAnimShort"] = ("Animations", "Animasiyalar"),
        ["UpdAutoShort"] = ("Check automatically", "Avtomatik yoxla"),
        ["UpdCheckShort"] = ("Check now", "İndi yoxla"),
        ["UpdInstallShort"] = ("Download and install", "Endir və quraşdır"),
        ["UpdCurrentShort"] = ("Version {0}", "Versiya {0}"),
        ["AtShortOn"] = ("● running", "● işləyir"),
        ["AtShortStarting"] = ("● starting…", "● başlayır…"),

        // ── 2.6: appearance ──
        ["AppearanceTitle"] = ("APPEARANCE", "GÖRÜNÜŞ"),
        ["ThemeLabel"] = ("Theme", "Mövzu"),
        ["ThemeOpenTip"] = ("Click to choose a theme", "Mövzu seçmək üçün klikləyin"),
        ["ThemeWinAccent"] = ("Use the Windows accent colour", "Vurğu rəngini Windows-dan götür"),
        ["ThemeAccentNote"] = ("The accent colour comes from Windows — the theme gives the background colours.",
                               "Vurğu rəngi Windows-dan gəlir — mövzu fon rənglərini verir."),
        ["ThemeAnimations"] = ("Animations (opening animation, page and list effects, theme cross-fade)",
                               "Animasiyalar (açılış animasiyası, səhifə və siyahı effektləri, mövzu keçidi)"),
    };
}

/// <summary>Settings saved in %AppData%\UpRoot\settings.json</summary>
public class AppSettings
{
    public string Language { get; set; } = "en";
    public bool AutoCheckUpdates { get; set; } = true;
    public bool SoundEffects { get; set; } = true;
    public bool AutoTrack { get; set; } = true;
    /// <summary>Colour theme id (see ThemeMath.Themes).</summary>
    public string Theme { get; set; } = ThemeMath.DefaultId;
    /// <summary>Use the Windows accent colour instead of the theme's own.</summary>
    public bool UseWindowsAccent { get; set; }
    /// <summary>Opening animation, page slide-in, theme cross-fade, list effects.</summary>
    public bool Animations { get; set; } = true;
    /// <summary>"UpRoot" in the Explorer right-click menu.</summary>
    public bool ExplorerMenu { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UpRoot", "settings.json");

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
