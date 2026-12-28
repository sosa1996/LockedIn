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
    internal static bool Verify(ReleaseInfo info, RSA key)
    {
        if (!Version.TryParse(info.Version, out var version) || version.Build < 0 || version.Revision != -1 ||
            !Regex.IsMatch(info.Sha256 ?? "", "^[A-F0-9]{64}$") || string.IsNullOrWhiteSpace(info.Signature))
            return false;
        var bytes = Encoding.UTF8.GetBytes("LockedIn/win-x64\n" + info.Version + "\n" + info.Sha256 + "\n");
        try
        {
            return key.VerifyData(bytes, Convert.FromBase64String(info.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }
        catch (FormatException) { return false; }
    }
    internal static ReleaseInfo? Inspect(string directory)
    {
        ValidateUpdates(directory);
        var file = new FileInfo(IOPath.Combine(directory, ReleaseFile));
        if (!file.Exists)
            throw new UserProblem(L("No lockedin-update.json release manifest was found in the folder.", "لم يُعثر على ملف الإصدار lockedin-update.json في المجلد."));
        if (file.Length > 8192 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new FormatException();
        var info = JsonSerializer.Deserialize<ReleaseInfo>(File.ReadAllBytes(file.FullName)) ?? throw new FormatException();
        var asm = typeof(App).Assembly;
        using var reader = new StreamReader(asm.GetManifestResourceStream("LockedIn.UpdateKey.pem")!);
        using var key = RSA.Create();
        key.ImportFromPem(reader.ReadToEnd());
        if (!Verify(info, key))
            throw new UserProblem(L("Update signature verification failed. Nothing was run.", "فشل التحقق من توقيع التحديث. لم يتم تشغيل أي ملف."));
        return Version.Parse(info.Version) > asm.GetName().Version ? info : null;
    }
    public static string Stage(string source, ReleaseInfo info)
    {
        ValidateUpdates(source);
        var file = new FileInfo(IOPath.Combine(source, FileName));
        if (!file.Exists || file.Length > 512 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new FileNotFoundException();
        var stage = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockedIn", "Packages");
        Directory.CreateDirectory(stage);
        ValidateUpdates(stage);
        string dest = IOPath.Combine(stage, info.Sha256 + ".exe");
        if (!File.Exists(dest))
        {
            string temp = IOPath.Combine(stage, Ids.New() + ".tmp");
            try
            {
                File.Copy(file.FullName, temp);
                using (var f = File.OpenRead(temp))
                    VerifyDigest(info, f);
                File.Move(temp, dest, false);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        using (var f = File.OpenRead(dest))
            VerifyDigest(info, f);
        return dest;
    }
    static void VerifyDigest(ReleaseInfo info, Stream stream)
    {
        if (Convert.ToHexString(SHA256.HashData(stream)) != info.Sha256)
            throw new UserProblem(L("The update file failed verification.", "فشل التحقق من ملف التحديث."));
    }
    public static void RunStaged(string staged, ReleaseInfo info)
    {
        using var file = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
        VerifyDigest(info, file);
        // The signed per-user installer waits for this instance to exit.
        var p = new ProcessStartInfo(staged) { UseShellExecute = false, WorkingDirectory = IOPath.GetDirectoryName(staged)! };
        p.ArgumentList.Add("--update");
        p.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Process.Start(p)?.Dispose();
    }
}

public sealed partial class MainWindow
{
    (string File, ReleaseInfo Info)? readyUpdate;
    partial void CheckPackage(bool manual)
    {
        if (!manual && !prefs.CheckUpdates)
            return;
        _ = CheckPackageAsync(this, prefs.UpdateFolder, manual);
    }
    async Task CheckPackageAsync(Window owner, string path, bool manual)
    {
        try
        {
            var info = await Task.Run(() => DesktopIntegration.Inspect(path));
            if (closing)
                return;
            if (info == null)
            {
                if (manual)
                    Dialogs.Info(owner, AppTitle, L("No newer signed version in this folder.", "لا يوجد إصدار موقّع أحدث في هذا المجلد."));
                return;
            }
            if (manual || !DesktopIntegration.Installed)
            {
                if (!Dialogs.Confirm(owner, AppTitle + " " + info.Version, L("Install this verified version for your Windows account when you exit LockedIn? Portable files stay in place.",
                    "هل تريد تثبيت الإصدار الموثّق لحساب Windows عند الخروج من التطبيق؟ ستظل الملفات المحمولة في مكانها.")))
                    return;
            }
            var staged = await Task.Run(() => DesktopIntegration.Stage(path, info));
            if (closing)
                return;
            readyUpdate = (staged, info);
            Toast(L("Verified update will install when LockedIn exits.", "سيُثبت التحديث الموثّق عند خروج التطبيق."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (closing)
                return;
            if (manual)
                Dialogs.Info(owner, AppTitle, Problems.Describe(ex));
            else
                activity.Insert(0, L("Update check · ", "التحقق من التحديث · ") + Problems.Describe(ex));
        }
    }
    internal sealed partial class SettingsDialog
    {
        void Startup()
        {
            Section(L("Windows", "Windows"));
            Add(Tick(L("Start LockedIn with Windows", "تشغيل التطبيق مع Windows"), start, v => start = v),
                Tick(L("Minimize to the notification area", "تصغير إلى منطقة الإعلام"), edit.Tray, v => edit.Tray = v),
                Note(L("Closing the last window stops background mail and reminders. Minimize to keep them running.",
                    "يتوقف البريد والتذكير في الخلفية عند إغلاق آخر نافذة. صغّرها لإبقاء التطبيق قيد التشغيل.")));
            Section(L("Application updates", "تحديثات التطبيق"), L("Choose a local folder with a signed lockedin-update.json and LockedInSetup.exe. No update server is contacted. Installed copies can stage a newer verified package daily and apply it at exit. Portable copies ask before installing a separate copy.",
                "اختر مجلدًا محليًا يحتوي على lockedin-update.json موقّع وLockedInSetup.exe. لا يتم الاتصال بخادم تحديثات. يمكن للنسخة المثبتة تجهيز تحديث موثّق يوميًا وتطبيقه عند الخروج. تطلب النسخة المحمولة الموافقة أولاً."));
            var path = Box(edit.UpdateFolder, ltr: true);
            path.TextChanged += (_, _) => edit.UpdateFolder = path.Text.Trim();
            var folder = Cols(-2, -1);
            path.Named(L("Release folder", "مجلد الإصدار")).Pos(folder);
            IB(FolderIcon, L("Select folder", "اختيار مجلد"), () =>
            {
                var d = new OpenFolderDialog { Multiselect = false, Title = L("Select release folder", "اختيار مجلد الإصدار") };
                if (d.ShowDialog(this) == true)
                    path.Text = d.FolderName;
            }, 17, 39).Pos(folder, 1);
            Add(folder, Tick(L("Automatically check and apply signed updates", "التحقق من التحديثات الموقّعة وتطبيقها تلقائيًا"), edit.CheckUpdates, v => edit.CheckUpdates = v),
                ActionButton(L("Check for updates", "التحقق من التحديثات"), () => _ = parent.CheckPackageAsync(this, edit.UpdateFolder, true), SyncIcon));
            Add(Note(L("Updates are off by default and affect LockedIn only.", "التحديثات معطلة افتراضيًا وتخص هذا التطبيق فقط.")));
        }
    }
}
