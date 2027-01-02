using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace LockedIn;

internal sealed record ReleaseInfo(string Version, string Sha256, string Signature);
internal static class DesktopIntegration
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string FileName = "LockedInSetup.exe";
    public const string ReleaseFile = "lockedin-update.json";
    public static string InstalledDirectory => IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LockedIn");
    public static bool Installed => string.Equals(IOPath.TrimEndingDirectorySeparator(AppContext.BaseDirectory), InstalledDirectory, StringComparison.OrdinalIgnoreCase);
    public static string Launch => "\"" + Environment.ProcessPath + "\" --minimized";
    public static bool StartEnabled()
    {
        using var existing = Registry.CurrentUser.OpenSubKey(Run);
        return existing?.GetValue("LockedIn") is string arg && arg.Equals(Launch, StringComparison.OrdinalIgnoreCase);
    }
    public static void StartWithWindows(bool active)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Run, true);
        if (active)
            key.SetValue("LockedIn", Launch, RegistryValueKind.String);
        else if (StartEnabled())
            key.DeleteValue("LockedIn", false);
    }
    static bool Local(string path)
    {
        if (!IOPath.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") || path.AsSpan(2).Contains(':'))
            return false;
        var root = IOPath.GetPathRoot(path);
        if (root == null || new DriveInfo(root).DriveType != DriveType.Fixed)
            return false;
        for (var d = new DirectoryInfo(path); d != null; d = d.Parent)
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
        return true;
    }
    public static void ValidateUpdates(string path)
    {
        if (path.Length < 3 || !Local(path) || !Directory.Exists(path))
            throw new UserProblem(L("Select an existing folder on a fixed local drive for signed releases.", "حدد مجلدًا موجودًا على قرص محلي ثابت للإصدارات الموقعة."));
    }
    internal static readonly Version Current = new(typeof(App).Assembly.GetName().Version!.ToString(3));
    internal static readonly bool PublicBuild = typeof(App).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().Any(a => a.Key == "GitHubUpdates" && a.Value == "true");
    internal static string Packages => IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LockedIn", "Packages");

    internal static RSA UpdateKey()
    {
        using var reader = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("LockedIn.UpdateKey.pem")!);
        var key = RSA.Create();
        key.ImportFromPem(reader.ReadToEnd());
        return key;
    }

    internal static bool Verify(ReleaseInfo info, RSA key)
    {
        if (!GitHubUpdates.ReleaseVersion(info.Version, out _) ||
            !Regex.IsMatch(info.Sha256 ?? "", @"\A[A-F0-9]{64}\z") || string.IsNullOrWhiteSpace(info.Signature))
            return false;
        // A separate signature namespace prevents pre-reset builds (up to
        // 1.7.4) from being replayed as newer than public version 1.0.1.
        var bytes = Encoding.UTF8.GetBytes("LockedIn/releases/win-x64\n" + info.Version + "\n" + info.Sha256 + "\n");
        try
        {
            return key.VerifyData(bytes, Convert.FromBase64String(info.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }
        catch (FormatException) { return false; }
    }
    internal static ReleaseInfo ParseSigned(byte[] bytes, RSA key)
    {
        if (bytes.Length is 0 or > 8192) throw new InvalidDataException();
        var info = JsonSerializer.Deserialize<ReleaseInfo>(bytes, new JsonSerializerOptions { AllowDuplicateProperties = false });
        if (info == null || !Verify(info, key))
            throw new UserProblem(L("Update signature verification failed. Nothing was run.", "فشل التحقق من توقيع التحديث. لم يتم تشغيل أي ملف."));
        return info;
    }
    internal static ReleaseInfo ReadLocalManifest(string directory)
    {
        ValidateUpdates(directory);
        var file = new FileInfo(IOPath.Combine(directory, ReleaseFile));
        if (!file.Exists)
            throw new UserProblem(L("No signed update was found in the folder.", "لم يُعثر على تحديث موقّع في المجلد."));
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        using var input = file.OpenRead();
        if (input.Length > 8192) throw new InvalidDataException();
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        using var key = UpdateKey();
        return ParseSigned(bytes, key);
    }
    internal static ReleaseInfo? Inspect(string directory)
    {
        var info = ReadLocalManifest(directory);
        return Version.Parse(info.Version) > Current ? info : null;
    }

    static string Destination(string directory, ReleaseInfo info)
    {
        if (!Regex.IsMatch(info.Sha256, @"\A[A-F0-9]{64}\z")) throw new InvalidDataException();
        ValidateUpdates(directory);
        return IOPath.Combine(directory, "update-" + info.Sha256 + ".exe");
    }
    internal static string? Cached(string directory, ReleaseInfo info)
    {
        Directory.CreateDirectory(directory);
        var path = Destination(directory, info);
        var file = new FileInfo(path);
        if (!file.Exists) return null;
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        using var input = file.OpenRead();
        return Matches(info, input) ? path : null;
    }
    static bool Matches(ReleaseInfo info, FileStream input) =>
        input.Length is > 0 and <= GitHubUpdates.MaxPackage && Convert.ToHexString(SHA256.HashData(input)) == info.Sha256;

    internal static async Task<string> Stage(Stream source, string directory, ReleaseInfo info, long length,
        CancellationToken ct, IProgress<int>? progress = null)
    {
        if (length is <= 0 or > GitHubUpdates.MaxPackage) throw new InvalidDataException();
        var dest = Destination(directory, info);
        string temp = IOPath.Combine(directory, "update-" + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buffer = new byte[65536];
                long total = 0;
                int last = -1;
                while (true)
                {
                    int n = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (n == 0) break;
                    total += n;
                    if (total > length) throw new InvalidDataException();
                    digest.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    int percent = (int)(total * 100 / length);
                    if (percent != last) progress?.Report(last = percent);
                }
                if (total != length || Convert.ToHexString(digest.GetHashAndReset()) != info.Sha256)
                    throw new UserProblem(L("The update download failed verification.", "فشل التحقق من ملف التحديث المنزّل."));
                output.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, dest, true);
            return dest;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static async Task<string> StageLocal(string source, ReleaseInfo info, CancellationToken ct, IProgress<int>? progress)
    {
        ValidateUpdates(source);
        if (Cached(Packages, info) is { } cached) return cached;
        var file = new FileInfo(IOPath.Combine(source, FileName));
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new FileNotFoundException();
        using var input = file.OpenRead();
        return await Stage(input, Packages, info, input.Length, ct, progress).ConfigureAwait(false);
    }

    internal static void CollectPackages(string directory, string? keep)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            ValidateUpdates(directory);
            foreach (var entry in new DirectoryInfo(directory).EnumerateFiles("update-*"))
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    string.Equals(entry.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
                if (Regex.IsMatch(entry.Name, @"\Aupdate-([A-F0-9]{64}\.exe|[a-f0-9]{32}\.partial)\z") &&
                    entry.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-24)) entry.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UserProblem) { }
    }

    internal static FileStream LockVerifiedPackage(string directory, string staged, ReleaseInfo info,
        Version current, RSA key)
    {
        if (!Verify(info, key) || Version.Parse(info.Version) <= current ||
            staged != Destination(directory, info) || File.GetAttributes(staged).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        var file = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!Matches(info, file)) throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public static void RunStaged(string staged, ReleaseInfo info)
    {
        using var key = UpdateKey();
        // Do the last digest check while denying writes and deletion through launch.
        using var file = LockVerifiedPackage(Packages, staged, info, Current, key);
        var p = new ProcessStartInfo(staged) { UseShellExecute = false, WorkingDirectory = Packages };
        p.ArgumentList.Add(Installed ? "--update" : "--update-portable");
        p.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (!Installed) p.ArgumentList.Add(Environment.ProcessPath!);
        using var process = Process.Start(p) ?? throw new IOException();
    }
}

internal enum UpdateAction { Automatic, Check, Install }

internal sealed record UpdateOffer(string Source, ReleaseInfo Info, GitHubPackage? Remote);

// Discovery and staging are separate. A manual check never downloads the installer.
internal interface IUpdateChannel
{
    Task<UpdateOffer?> Find(string source, CancellationToken ct);
    Task<string> Stage(UpdateOffer offer, CancellationToken ct, IProgress<int> progress);
}

internal sealed class SignedUpdateChannel : IUpdateChannel
{
    public async Task<UpdateOffer?> Find(string source, CancellationToken ct)
    {
        if (source.Length != 0)
        {
            var local = await Task.Run(() => DesktopIntegration.Inspect(source), ct).ConfigureAwait(false);
            return local == null ? null : new(source, local, null);
        }
        using var key = DesktopIntegration.UpdateKey();
        var remote = await GitHubUpdates.Latest(GitHubUpdates.Client, DesktopIntegration.Current, key, ct).ConfigureAwait(false);
        return remote == null ? null : new(source, remote.Info, remote);
    }

    public Task<string> Stage(UpdateOffer offer, CancellationToken ct, IProgress<int> progress) =>
        offer.Remote is { } remote
            ? GitHubUpdates.Download(GitHubUpdates.Client, remote, DesktopIntegration.Packages, ct, progress)
            : DesktopIntegration.StageLocal(offer.Source, offer.Info, ct, progress);
}

public sealed partial class MainWindow
{
    internal IUpdateChannel UpdateChannel { get; init; } = new SignedUpdateChannel();
    (string File, ReleaseInfo Info)? readyUpdate;
    UpdateOffer? availableUpdate;
    CancellationTokenSource? updateJob;
    event Action? UpdateStatusChanged;
    string updateSource = "";
    string updateStatus = "";
    int updateProgress = -1;
    bool updateError, automaticJob;
    const int UpdateDay = 24 * 60 * 60;
    // A new version should not reset the daily throttle on its first launch.
    static string ChannelId => DesktopIntegration.Installed ? "installed" : "portable";
    static string UpdateId(string path) => ChannelId + (path.Length == 0 ? "" :
        "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))));
    internal long LastCheck(string path)
    {
        var stamp = vault.Get<long>("github-update", UpdateId(path));
        // 1.0.1 stored the check against the running version.
        return stamp == 0 && path.Length == 0 ? vault.Get<long>("github-update", "1.0.1-" + ChannelId) : stamp;
    }

    internal static long NextCheck(Preferences prefs, long last, long now)
    {
        if (!prefs.CheckUpdates || prefs.Offline && string.IsNullOrEmpty(prefs.UpdateFolder))
            return long.MaxValue;
        if (last > 0 && last <= now)
            return Math.Max(now + 12, last + UpdateDay);
        return now + 12;
    }
    void ScheduleUpdates()
    {
        nextUpdate = TestMode || readyUpdate != null || updateJob != null || !prefs.CheckUpdates
            ? long.MaxValue : NextCheck(prefs, LastCheck(prefs.UpdateFolder), Now);
    }
    void UpdatePreferencesChanged(bool disabled)
    {
        // Turning off automatic updates cancels unattended work. An update
        // explicitly requested with the Update button can still finish.
        if (disabled && automaticJob || !string.Equals(updateSource, prefs.UpdateFolder, StringComparison.OrdinalIgnoreCase))
            CancelUpdate();
        ScheduleUpdates();
    }
    void UpdateStatus(string text, int progress = -1, bool error = false)
    {
        updateStatus = text;
        updateProgress = progress;
        updateError = error;
        UpdateStatusChanged?.Invoke();
    }
    void CancelUpdate(bool defer = false)
    {
        updateJob?.Cancel();
        readyUpdate = null;
        availableUpdate = null;
        nextUpdate = Now + UpdateDay;
        if (defer) vault.Put("github-update", UpdateId(updateSource), Now);
        UpdateStatus("");
    }

    internal async Task CheckPackageAsync(string path, UpdateAction action)
    {
        bool automatic = action == UpdateAction.Automatic;
        bool online = path.Length == 0;
        if (closing || updateJob != null || readyUpdate != null) return;
        if (online && prefs.Offline || automatic && (!prefs.CheckUpdates || path != prefs.UpdateFolder ||
            TestMode && UpdateChannel is SignedUpdateChannel))
        {
            ScheduleUpdates();
            return;
        }
        if (automatic)
        {
            var last = LastCheck(path);
            if (last > 0 && last <= Now && Now - last < UpdateDay)
            {
                ScheduleUpdates();
                return;
            }
        }
        var offer = availableUpdate;
        if (action == UpdateAction.Install &&
            (offer == null || !string.Equals(offer.Source, path, StringComparison.OrdinalIgnoreCase))) return;

        using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var ct = job.Token;
        updateJob = job;
        automaticJob = automatic;
        updateSource = path;
        nextUpdate = long.MaxValue;
        availableUpdate = null;
        try
        {
            if (action != UpdateAction.Install)
            {
                // Persist the daily attempt before the request so sleep, restart
                // and slow or unavailable providers cannot trigger a retry loop.
                vault.Put("github-update", UpdateId(path), Now);
                UpdateStatus(L("Checking for updates…", "جارٍ البحث عن تحديثات…"));
                job.CancelAfter(TimeSpan.FromSeconds(50));
                offer = await UpdateChannel.Find(path, ct);
                ct.ThrowIfCancellationRequested();
                if (closing) return;
                if (offer == null)
                {
                    UpdateStatus(online ? L("You’re up to date.", "لديك أحدث إصدار.") :
                        L("No newer release in this folder.", "لا يوجد إصدار أحدث في هذا المجلد."));
                    return;
                }
                if (!automatic)
                {
                    availableUpdate = offer;
                    UpdateStatus(L($"Version {offer.Info.Version} is available. Select Update to install it on exit.",
                        $"الإصدار {offer.Info.Version} متاح. اختر تحديث لتثبيته عند الخروج."));
                    return;
                }
            }
            if (offer == null || automatic && !prefs.CheckUpdates) return;
            job.CancelAfter(TimeSpan.FromMinutes(15));
            var info = offer.Info;
            string downloading = L($"Downloading version {info.Version}", $"جارٍ تنزيل الإصدار {info.Version}");
            UpdateStatus(downloading, 0);
            var progress = new Progress<int>(value =>
            {
                if (updateJob == job && !ct.IsCancellationRequested && !closing && readyUpdate == null)
                    UpdateStatus(downloading, value);
            });
            string staged = await Task.Run(() => UpdateChannel.Stage(offer, ct, progress), ct);
            ct.ThrowIfCancellationRequested();
            if (closing || automatic && !prefs.CheckUpdates) return;
            readyUpdate = (staged, info);
            UpdateStatus(L($"Version {info.Version} is ready. It will install when you exit LockedIn.",
                $"الإصدار {info.Version} جاهز. سيُثبت عند خروجك من LockedIn."));
            if (automatic) Toast(updateStatus);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (closing || job.IsCancellationRequested && updateStatus == "") return;
            string reason = ex is JsonException or KeyNotFoundException or InvalidDataException or CryptographicException
                ? L("Couldn’t verify the update. Your version is unchanged.", "تعذّر التحقق من التحديث. لم يتغير الإصدار.")
                : Problems.Describe(ex);
            UpdateStatus(reason, error: true);
        }
        finally
        {
            updateJob = null;
            if (!closing)
            {
                ScheduleUpdates();
                UpdateStatusChanged?.Invoke();
            }
        }
    }

    internal sealed partial class SettingsDialog
    {
        Action? refreshUpdates;
        bool useUpdateFolder;
        void RefreshUpdates() => refreshUpdates?.Invoke();

        void Startup()
        {
            Section(L("Windows", "Windows"));
            Add(Tick(L("Start LockedIn with Windows", "تشغيل التطبيق مع Windows"), start, v => start = v),
                Tick(L("Minimize to the notification area", "تصغير إلى منطقة الإعلام"), edit.Tray, v => edit.Tray = v),
                Note(L("Closing the last window stops background mail and reminders. Minimize to keep them running.",
                    "يتوقف البريد والتذكير في الخلفية عند إغلاق آخر نافذة. صغّرها لإبقاء التطبيق قيد التشغيل.")));
            Add(ActionButton(L("About and updates", "حول التطبيق والتحديثات"), () => ShowSection("info"), "\uE946"));
        }

        void InfoPage()
        {
            var version = L($"Version {DesktopIntegration.Current}", $"الإصدار {DesktopIntegration.Current}");
            var kind = DesktopIntegration.Installed ? L("Installed", "مثبّت") : L("Portable", "محمول");
            var brand = H();
            var logo = new Image { Width = 46, Height = 46, Source = new BitmapImage(
                new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.png")) };
            brand.Children.Add(logo.Space(0, 0, 14, 0));
            brand.Children.Add(V(Txt("LockedIn", 21, "Text", true),
                Txt(version + "   ·   " + kind + "   ·   Windows x64", 13, "Muted", false, true)));
            Add(brand.Space(0, 4, 0, 14));
            Section(L("Application updates", "تحديثات التطبيق"));
            var status = Note("");
            var progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, Margin = new Thickness(0, 2, 0, 8) };
            bool OfferMatches() => parent.availableUpdate is { } offer &&
                string.Equals(offer.Source, edit.UpdateFolder, StringComparison.OrdinalIgnoreCase);
            string checkLabel = L("Check for updates", "التحقق من التحديثات");
            var check = ActionButton(checkLabel,
                () => _ = parent.CheckPackageAsync(edit.UpdateFolder, OfferMatches() ? UpdateAction.Install : UpdateAction.Check), SyncIcon, true);
            bool showingUpdate = false;
            var cancel = ActionButton(L("Cancel update", "إلغاء التحديث"), () => parent.CancelUpdate(defer: true), "\uE711");
            var controls = new WrapPanel();
            controls.Children.Add(check);
            controls.Children.Add(cancel);
            Add(Card(V(status, progress, controls), 9, 16, "Canvas").Space(0, 7, 0, 12));

            var automatic = Tick(L("Update LockedIn automatically", "تحديث LockedIn تلقائيًا"), edit.CheckUpdates,
                v => { edit.CheckUpdates = v; RefreshUpdates(); });
            var details = Note("");
            Add(automatic, details);
            var path = Box(edit.UpdateFolder, ltr: true);
            var folder = Cols(-2, -1);
            path.Named(L("Release folder", "مجلد الإصدار")).Pos(folder);
            IB(FolderIcon, L("Select folder", "اختيار مجلد"), () =>
            {
                var d = new OpenFolderDialog { Multiselect = false, Title = L("Select release folder", "اختيار مجلد الإصدار") };
                if (d.ShowDialog(this) == true)
                    path.Text = d.FolderName;
            }, 17, 39).Pos(folder, 1);
            string IdleStatus()
            {
                if (useUpdateFolder) return L("Check for a signed release in your folder.", "ابحث عن إصدار موقّع في مجلدك.");
                long last = parent.LastCheck("");
                return last > 0 && last <= Now ? L("Last checked ", "آخر تحقق ") + When(last) :
                    L("Updates come from the official GitHub releases.", "التحديثات من الإصدارات الرسمية على GitHub.");
            }
            void Display()
            {
                if (selected != "info") return;
                bool busy = parent.updateJob != null;
                bool staged = parent.readyUpdate != null;
                bool local = useUpdateFolder;
                bool offline = !local && (edit.Offline || parent.prefs.Offline);
                bool empty = local && string.IsNullOrWhiteSpace(path.Text);
                bool showStatus = busy || staged || (!offline && !empty && parent.updateStatus != "" &&
                    string.Equals(parent.updateSource, edit.UpdateFolder, StringComparison.OrdinalIgnoreCase));
                status.Text = showStatus ? parent.updateStatus : offline
                    ? L("Checks are paused while you’re offline.", "يتوقف التحقق أثناء العمل دون اتصال.") : IdleStatus();
                status.SetResourceReference(TextBlock.ForegroundProperty, showStatus && parent.updateError ? "Danger" : "Muted");
                progress.ShowIf(busy);
                progress.IsIndeterminate = busy && parent.updateProgress < 0;
                if (busy && parent.updateProgress >= 0)
                {
                    progress.Value = parent.updateProgress;
                    status.Text += $"   {parent.updateProgress}%";
                }
                check.ShowIf(!busy && !staged);
                bool offer = !empty && OfferMatches();
                if (showingUpdate != offer)
                {
                    showingUpdate = offer;
                    string label = offer ? L("Update", "تحديث") : checkLabel;
                    check.Named(label);
                    check.Content = H(Icon(offer ? "\uE896" : SyncIcon, 16).Space(0, 0, 8, 0), Txt(label, 14, null, true));
                }
                check.IsEnabled = !offline && !empty;
                cancel.ShowIf(busy || staged);
                folder.ShowIf(local);
                details.Text = !edit.CheckUpdates
                    ? L("Automatic updates are off. You can still check for updates here.",
                        "التحديثات التلقائية متوقفة. لا يزال بإمكانك التحقق من التحديثات هنا.")
                    : local
                    ? L("Check this folder daily instead of GitHub. Use the signed release files from the publisher.",
                        "تحقق من هذا المجلد يوميًا بدلًا من GitHub. استخدم ملفات الإصدار الموقّعة من الناشر.")
                    : L("Check once every 24 hours, including when you open or resume LockedIn. Updates install on exit. You can check anytime.",
                        "يتحقق التطبيق مرة كل 24 ساعة، بما في ذلك عند التشغيل أو الاستئناف. تُثبّت التحديثات عند الخروج ويمكنك التحقق يدويًا في أي وقت.");
            }
            path.TextChanged += (_, _) => { if (useUpdateFolder) edit.UpdateFolder = path.Text.Trim(); Display(); };
            var custom = Tick(L("Use a local update folder", "استخدام مجلد تحديث محلي"), useUpdateFolder, value =>
            {
                useUpdateFolder = value;
                edit.UpdateFolder = useUpdateFolder ? path.Text.Trim() : "";
                Display();
            });
            Add(new Expander
            {
                Header = L("Update source", "مصدر التحديثات"),
                IsExpanded = useUpdateFolder,
                Content = V(custom, folder).Space(3, 6, 0, 0)
            });
            refreshUpdates = Display;
            Display();
            Add(ActionButton(L("Licenses", "التراخيص"), parent.Notices, "\uE8A5"));
        }
    }
}
