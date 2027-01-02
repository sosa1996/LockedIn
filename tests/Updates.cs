using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Automation;
using LockedIn;

namespace LockedIn.Tests;

internal static partial class Program
{
    const string ReleaseAsset = "https://github.com/sosa1996/LockedIn/releases/download/";
    const string TestCdn = "https://release-assets.githubusercontent.com/github-production-release-asset/";
    const string SetupName = "LockedIn.Installer.exe", ZipName = "LockedIn.Portable.zip";

    sealed class FixtureUpdates : IUpdateChannel
    {
        public int Searches, Downloads;
        public bool Newer = true;
        public TaskCompletionSource? DownloadStarted;
        public Task<UpdateOffer?> Find(string source, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Searches++;
            return Task.FromResult<UpdateOffer?>(Newer
                ? new UpdateOffer(source, new("2.1.3", "", ""), null) : null);
        }
        public async Task<string> Stage(UpdateOffer offer, CancellationToken ct, IProgress<int> progress)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Downloads);
            if (DownloadStarted != null)
            {
                DownloadStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return "fixture-only";
        }
    }
    static void UpdatePanelTests()
    {
        var directory = Path.Combine(Root, "info-panel");
        using (var db = new Vault(directory))
            db.Save(new Preferences { CheckUpdates = false, Offline = false, Arabic = false, Theme = Theme.Light });
        var fake = new FixtureUpdates();
        var window = Invisible(new MainWindow(directory, true) { UpdateChannel = fake });
        Await(window.CurrentQuery);
        var panel = Invisible(new MainWindow.SettingsDialog(window, window, "info"));
        var check = Named<Button>(panel, "Check for updates");
        try
        {
            TrayChecks(window);
            long recent = Words.Now - 100;
            window.vault.Put("github-update", DesktopIntegration.Installed ? "1.0.1-installed" : "1.0.1-portable", recent);
            window.prefs.CheckUpdates = true;
            Await(window.CheckPackageAsync("", UpdateAction.Automatic));
            Check(fake.Searches == 0 && window.LastCheck("") == recent, "upgrading 1.0.1 preserves the last automatic check");
            window.vault.Remove("github-update", DesktopIntegration.Installed ? "1.0.1-installed" : "1.0.1-portable");
            window.prefs.CheckUpdates = false;
            Await(window.CheckPackageAsync("", UpdateAction.Automatic));
            Check(fake.Searches == 0 && fake.Downloads == 0, "disabled automatic updates do no discovery or staging");
            Press(check);
            Check(fake.Searches == 1 && fake.Downloads == 0 && window.LastCheck("") > 0 &&
                AutomationProperties.GetName(check) == "Update", "manual discovery changes the same button to Update without downloading");
            Capture((System.Windows.FrameworkElement)panel.Content, "settings-update-available");
            Press(check);
            var timeout = Stopwatch.StartNew();
            while (!Controls<System.Windows.Controls.TextBlock>(panel).Any(t => t.Text.Contains("is ready.")) &&
                timeout.Elapsed < TimeSpan.FromSeconds(4)) Await(Task.Delay(10));
            Check(fake.Downloads == 1 && fake.Searches == 1 && !check.IsVisible,
                "only the explicit Update click stages a manual download");
            Press(Named<Button>(panel, "Cancel update"));
            window.prefs.CheckUpdates = panel.edit.CheckUpdates = true;
            Await(window.CheckPackageAsync("", UpdateAction.Automatic));
            Check(fake.Searches == 1, "launch and resume share the same daily check after cancellation");
            fake.Newer = false;
            Press(check);
            Check(fake.Searches == 2 && AutomationProperties.GetName(check) == "Check for updates",
                "a forced check bypasses the daily throttle even when automatic checks are enabled");
            window.prefs.Offline = true;
            Await(window.CheckPackageAsync("", UpdateAction.Check));
            Check(fake.Searches == 2, "offline mode stops manual GitHub lookup");
        }
        finally { panel.Close(); window.Close(); }
        var fresh = Path.Combine(Root, "auto-check");
        var automatic = Invisible(new MainWindow(fresh, true) { UpdateChannel = fake });
        try
        {
            Await(automatic.CurrentQuery);
            fake.Newer = true;
            Check(automatic.prefs.CheckUpdates == DesktopIntegration.PublicBuild && automatic.prefs.UpdateFolder == "",
                "fresh public profiles begin with automatic GitHub updates enabled");
            if (!DesktopIntegration.PublicBuild) automatic.prefs.CheckUpdates = true;
            automatic.prefs.Offline = false;
            Await(automatic.CheckPackageAsync("", UpdateAction.Automatic));
            Await(automatic.CheckPackageAsync("", UpdateAction.Automatic));
            Check(fake.Searches == 3 && fake.Downloads == 2, "a due background check stages one update without a manual action");
            automatic.prefs.Arabic = false;
            var info = Invisible(new MainWindow.SettingsDialog(automatic, automatic, "info"));
            var enabled = Named<CheckBox>(info, "Update LockedIn automatically");
            Check(enabled.IsChecked == true, "the Info checkbox reflects the automatic update default");
            enabled.IsChecked = false;
            enabled.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent, enabled));
            Press(Named<Button>(info, "Save"));
            var saved = Invisible(new MainWindow.SettingsDialog(automatic, automatic, "info"));
            Check(!automatic.prefs.CheckUpdates && !info.IsVisible && Named<Button>(saved, "Check for updates").IsVisible,
                "disabling automatic updates cancels a staged automatic install");
            saved.Close();
        }
        finally { automatic.Close(); }
        var next = Invisible(new MainWindow(fresh, true) { UpdateChannel = fake });
        try
        {
            Await(next.CurrentQuery);
            Await(next.CheckPackageAsync("", UpdateAction.Automatic));
            Check(!next.prefs.CheckUpdates && next.LastCheck("") > 0 && fake.Searches == 3 && fake.Downloads == 2,
                "restarting retains the explicit opt-out and last check without requesting an update");
        }
        finally { next.Close(); }
        var inFlight = new FixtureUpdates { DownloadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var dir = Path.Combine(Root, "cancel-automatic");
        using (var db = new Vault(dir))
            db.Save(new Preferences { CheckUpdates = true, Offline = false, Arabic = false });
        var live = Invisible(new MainWindow(dir, true) { UpdateChannel = inFlight });
        try
        {
            Await(live.CurrentQuery);
            var dialog = Invisible(new MainWindow.SettingsDialog(live, live, "info"));
            var job = live.CheckPackageAsync("", UpdateAction.Automatic);
            Await(inFlight.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            var enabled = Named<CheckBox>(dialog, "Update LockedIn automatically");
            enabled.IsChecked = false;
            enabled.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent, enabled));
            Press(Named<Button>(dialog, "Save"));
            Await(job.WaitAsync(TimeSpan.FromSeconds(5)));
            var again = Invisible(new MainWindow.SettingsDialog(live, live, "info"));
            Check(!live.prefs.CheckUpdates && inFlight.Downloads == 1 && Named<Button>(again, "Check for updates").IsVisible,
                "opting out during an automatic download cancels it and leaves only manual checks");
            again.Close();
        }
        finally { live.Close(); }
    }

    static void TrayChecks(MainWindow owner)
    {
        int opens = 0, dismissed = 0, adds = 0, deletes = 0;
        bool available = false, balloon = false;
        bool Simulate(uint op, ref WindowsTray.IconData icon)
        {
            if (op == 0)
            {
                adds++;
                return available && icon.Size == 976 && icon.IconHandle != 0 && icon.Window != 0;
            }
            if (op == 1) balloon = icon.Title.Length == 63 && icon.Info.Length == 254;
            if (op == 2) deletes++;
            return true;
        }
        using var tray = new WindowsTray(owner, "LockedIn", () => opens++, () => dismissed++, [], Simulate);
        tray.Visible = true;
        Check(!tray.Visible && adds == 1, "a failed tray registration cannot hide the main window");
        available = true;
        tray.Visible = true;
        tray.ShowBalloonTip(new string('a', 70), new string('b', 254) + "💡");
        tray.Dispatch(0x400);
        tray.Dispatch(0x401);
        tray.Dispatch(0x405);
        tray.Dispatch(0x404);
        tray.Visible = false;
        tray.Dispose();
        Check(adds == 2 && balloon && opens == 3 && dismissed == 1 && deletes == 1,
            "the native tray accepts mouse, keyboard and notification activation and disposes exactly once");
    }

    static object TestAsset(string tag, string file, long size, string? hash = null, string? url = null) =>
        new { name = file, size, state = "uploaded", digest = hash == null ? null : "sha256:" + hash.ToLowerInvariant(),
            browser_download_url = url ?? ReleaseAsset + tag + "/" + file };
    static HttpResponseMessage TestFeed(string tag, params object[] entries) =>
        ReplyJson(new { tag_name = tag, draft = false, prerelease = false, assets = entries });

    static byte[] UpdateZip(ReleaseInfo info, string filename = DesktopIntegration.ReleaseFile)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            using (var output = zip.CreateEntry(filename, CompressionLevel.NoCompression).Open())
                JsonSerializer.Serialize(output, info);
            using (var rest = zip.CreateEntry("LockedIn.exe", CompressionLevel.NoCompression).Open())
                rest.Write(new byte[16000]);
        }
        return file.ToArray();
    }

    static HttpResponseMessage FirstBytes(byte[] prefix, long length)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(prefix) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, prefix.Length - 1, length);
        return response;
    }

    static async Task RejectUpdate(Func<Task> action, string why)
    {
        try { await action(); }
        catch (Exception ex) when (ex is UserProblem or InvalidDataException or EndOfStreamException or JsonException or OperationCanceledException)
        {
            Check(true, why);
            return;
        }
        throw new InvalidOperationException(why);
    }

    static async Task UpdateChecks()
    {
        using var key = RSA.Create(2048);
        using var different = RSA.Create(2048);
        const string tag = "v1.10.0";
        var older = new Version(1, 9, 8);
        byte[] setup = new byte[155321];
        RandomNumberGenerator.Fill(setup);
        var sha = Convert.ToHexString(SHA256.HashData(setup));
        ReleaseInfo Sign(string version, string prefix = "LockedIn/releases/win-x64") =>
            new(version, sha, Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(prefix + "\n" + version + "\n" + sha + "\n"),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pss)));
        var info = Sign("1.10.0");
        var zip = UpdateZip(info);
        var ct = CancellationToken.None;
        Check(!DesktopIntegration.Verify(Sign("1.7.4", "LockedIn/win-x64"), key), "pre-reset signatures cannot replay legacy 1.7 releases");
        Check(new[] { "", "1.1", "01.0.9", "1.10.0-rc", "1.0.1.0", "1.0.2\n", "65535.0.0", "1.0.2/a" }
            .All(v => !GitHubUpdates.ReleaseVersion(v, out _)), "release numbers must be canonical three-part Windows versions");
        var zipAsset = TestAsset(tag, ZipName, zip.Length);
        var exeAsset = TestAsset(tag, SetupName, setup.Length, sha);
        bool clean = true;
        var http = new Simulated((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            bool prefix = url.EndsWith(ZipName, StringComparison.Ordinal);
            clean &= req.Method == HttpMethod.Get && req.Headers.Authorization == null && !req.Headers.Contains("Cookie") &&
                req.Headers.UserAgent.Count > 0 && (prefix ? req.Headers.Range?.ToString() == "bytes=0-8191" : req.Headers.Range == null);
            if (url == GitHubUpdates.Feed) return TestFeed(tag, zipAsset, exeAsset);
            if (url.StartsWith(ReleaseAsset, StringComparison.Ordinal))
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(TestCdn + (prefix ? ZipName : SetupName)) } };
            if (url == TestCdn + ZipName) return FirstBytes(zip[..8192], zip.Length);
            if (url == TestCdn + SetupName) return ReplyBytes(setup);
            throw new InvalidOperationException("Unexpected release request");
        });
        using var client = new HttpClient(http);
        var update = await GitHubUpdates.Latest(client, older, key, ct) ?? throw new InvalidOperationException();
        Check(update.Info == info && http.Requests.Count == 3, "v1.10.0 beats 1.9.8 numerically and checks only the signed prefix");
        string dir = Path.Combine(Root, "packages");
        string staged = await GitHubUpdates.Download(client, update, dir, ct);
        Check(clean && http.Requests.Count == 5 && File.ReadAllBytes(staged).SequenceEqual(setup),
            "verified GitHub download follows approved CDN redirects without cookies or mailbox credentials");
        Check(staged == await GitHubUpdates.Download(client, update, dir, ct) && http.Requests.Count == 5,
            "reusing an intact installer avoids a second download");
        using (DesktopIntegration.LockVerifiedPackage(dir, staged, info, older, key))
        {
            Check(Throws<IOException>(() => File.WriteAllText(staged, "changed")) &&
                Throws<IOException>(() => File.Delete(staged)), "the verified installer stays locked through launch");
        }
        Check(Throws<InvalidDataException>(() => DesktopIntegration.LockVerifiedPackage(dir, staged, info, older, different).Dispose()) &&
            Throws<InvalidDataException>(() => DesktopIntegration.LockVerifiedPackage(dir, staged, info, Version.Parse(info.Version), key).Dispose()) &&
            Throws<InvalidDataException>(() => DesktopIntegration.LockVerifiedPackage(dir, staged + ".other", info, older, key).Dispose()),
            "launch refuses untrusted, non-newer and substituted paths");
        File.WriteAllText(staged, "damaged");
        Check(Throws<InvalidDataException>(() => DesktopIntegration.LockVerifiedPackage(dir, staged, info, older, key).Dispose()),
            "modifications after staging are refused at launch");
        Check(DesktopIntegration.Cached(dir, info) == null && staged == await GitHubUpdates.Download(client, update, dir, ct)
            && http.Requests.Count == 7, "a damaged cached file is replaced only by verified bytes");
        foreach (var version in new[] { new Version(1, 10, 0), new Version(1, 11, 0) })
            Check(await GitHubUpdates.Latest(client, version, key, ct) == null, "no updates for the current or a newer version");
        Check(http.Requests.Count == 9, "same or older releases never request assets");
        foreach (var preview in new[] { true, false })
        {
            using var ignored = new HttpClient(new Simulated((_, _) => ReplyJson(new { draft = preview, prerelease = !preview })));
            Check(await GitHubUpdates.Latest(ignored, older, key, ct) == null, "drafts and pre-releases are ignored");
        }
        async Task RefuseFeed(Func<HttpResponseMessage> reply, string title, Func<HttpResponseMessage>? asset = null)
        {
            var handler = new Simulated((req, _) => req.RequestUri!.AbsoluteUri == GitHubUpdates.Feed ? reply() :
                asset?.Invoke() ?? throw new InvalidOperationException("Unexpected asset request"));
            using var fake = new HttpClient(handler);
            await RejectUpdate(() => GitHubUpdates.Latest(fake, older, key, ct), title);
            if (handler.Requests.Count > 2) throw new InvalidOperationException("Unexpected redirect");
        }
        await RefuseFeed(() => TestFeed(tag, exeAsset), "missing signed ZIP fails closed");
        await RefuseFeed(() => TestFeed(tag, zipAsset, exeAsset, exeAsset), "ambiguous release assets rejected");
        await RefuseFeed(() => TestFeed(tag, zipAsset, TestAsset(tag, SetupName, setup.Length, sha, "https://example.org/file.exe")),
            "foreign asset URLs rejected before download");
        await RefuseFeed(() => TestFeed(tag, zipAsset, TestAsset(tag, SetupName, GitHubUpdates.MaxPackage + 1)),
            "oversized installers rejected before download");
        await RefuseFeed(() => TestFeed(tag, zipAsset, exeAsset), "mismatched signed tag rejected", () => ReplyBytes(UpdateZip(Sign("1.9.9"))));
        await RefuseFeed(() => TestFeed(tag, zipAsset, TestAsset(tag, SetupName, setup.Length, new string('B', 64))),
            "GitHub digest must agree with signed publisher digest", () => ReplyBytes(zip));
        foreach (string target in new[] { "https://example.org/x", "http://release-assets.githubusercontent.com/x",
            "https://release-assets.githubusercontent.com.example.org/x", "https://release-assets.githubusercontent.com:8080/x" })
            await RefuseFeed(() => TestFeed(tag, zipAsset, exeAsset), "unsafe download redirect refused",
                () => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(target) } });
        await RefuseFeed(() => new(HttpStatusCode.TooManyRequests), "rate limit handled without downloading");
        await RefuseFeed(() => ReplyBytes(new byte[512 * 1024 + 1]), "oversized release metadata refused");

        using var full = new MemoryStream(zip);
        Check(await GitHubUpdates.ReadManifest(full, key, ct) == info && full.Position < 8192,
            "if Range is ignored only the signed entry is read");
        await RejectUpdate(() => GitHubUpdates.ReadManifest(new MemoryStream(zip), different, ct), "untrusted release signer refused");
        var compressed = zip.ToArray();
        compressed[8] = 8;
        foreach (var broken in new[] { zip[..20], zip[..60], compressed, UpdateZip(info, "other.json"), UpdateZip(info with { Signature = "!" }) })
            await RejectUpdate(() => GitHubUpdates.ReadManifest(new MemoryStream(broken), key, ct), "invalid or incomplete ZIP prefix refused");

        string keep = Path.Combine(dir, "keep.exe");
        string abandoned = Path.Combine(dir, "update-" + new string('a', 32) + ".partial");
        File.WriteAllText(keep, "");
        File.WriteAllText(abandoned, "");
        foreach (var path in new[] { staged, keep, abandoned }) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
        DesktopIntegration.CollectPackages(dir, staged);
        Check(File.Exists(staged) && File.Exists(keep) && !File.Exists(abandoned),
            "cleanup preserves the pending installer and unrelated files");
        DesktopIntegration.CollectPackages(dir, null);
        Check(!File.Exists(staged) && File.Exists(keep), "expired packages are removed after use");
        File.Delete(keep);
        foreach (var bytes in new[] { setup[..^1], new byte[setup.Length], new byte[setup.Length + 1] })
            await RejectUpdate(() => DesktopIntegration.Stage(new MemoryStream(bytes), dir, info, setup.Length, ct),
                "truncated, altered or overlong installer cannot be staged");
        await RejectUpdate(() => DesktopIntegration.Stage(new MemoryStream(setup), dir, info, setup.Length, new CancellationToken(true)),
            "interrupted update cancels staging");
        Check(!Directory.EnumerateFileSystemEntries(dir).Any(), "failed downloads leave no executable or partial file");

        const long now = 1000000;
        var prefs = new Preferences { CheckUpdates = true };
        Check(MainWindow.NextCheck(prefs, now - 100, now) == now - 100 + 86400 &&
            MainWindow.NextCheck(prefs, 0, now) == now + 12 && MainWindow.NextCheck(prefs, now + 50, now) == now + 12,
            "daily schedule survives restarts, defers startup and recovers from clock changes");
        prefs.Offline = true;
        Check(MainWindow.NextCheck(prefs, 0, now) == long.MaxValue, "offline mode suspends GitHub checks");
        prefs.UpdateFolder = dir;
        Check(MainWindow.NextCheck(prefs, 0, now) == now + 12, "local folders still work offline");
        Check(MainWindow.NextCheck(prefs, now - 60, now) == now + 86340, "local updates also respect the 24-hour throttle");
        prefs.CheckUpdates = false;
        Check(MainWindow.NextCheck(prefs, 0, now) == long.MaxValue, "disabled updates stay disabled for both sources");
        using var db = new Vault(Path.Combine(Root, "update-prefs"));
        db.Put("profile", "ui", new { CheckUpdates = false, UpdateFolder = "" });
        Check(db.LoadPreferences().CheckUpdates == DesktopIntegration.PublicBuild,
            "legacy empty folder follows the build default");
        db.Put("profile", "ui", new { CheckUpdates = false, UpdateFolder = dir });
        Check(!db.LoadPreferences().CheckUpdates && db.LoadPreferences().UpdateFolder == dir,
            "legacy configured folder and explicit choice preserved");
        db.Save(new Preferences { CheckUpdates = false });
        Check(!db.LoadPreferences().CheckUpdates, "explicit opt-out persists without a folder");
    }

    // Only called explicitly. Test the public download in a temporary folder
    // with the real desktop client. Never run the downloaded installer.
    static async Task LiveUpdateCheck(bool download)
    {
        using var key = DesktopIntegration.UpdateKey();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(download ? 8 : 1));
        var current = download ? new Version(0, 0, 0) : DesktopIntegration.Current;
        var item = await GitHubUpdates.Latest(GitHubUpdates.Client, current, key, timeout.Token);
        if (!download)
        {
            Console.WriteLine(item == null ? "PASS No newer stable release" : "PASS Verified newer release " + item.Info.Version);
            return;
        }
        if (item == null || item.Info.Version != DesktopIntegration.Current.ToString(3))
            throw new InvalidDataException("The public release does not match this build.");
        string cache = Path.Combine(Root, "live-test");
        string dest = await GitHubUpdates.Download(GitHubUpdates.Client, item, cache, timeout.Token);
        using var verified = DesktopIntegration.LockVerifiedPackage(cache, dest, item.Info, current, key);
        Check(verified.Length == item.Size, "verified the live signed ZIP record and installer for " + item.Info.Version);
    }

    // --rehearse-upgrade uses a previous test host and the two final GitHub
    // files from a newer build. No network access or executable launch.
    static async Task CheckPublishedUpdate(string release, bool upgrade)
    {
        using var key = DesktopIntegration.UpdateKey();
        var ct = CancellationToken.None;
        var current = upgrade ? DesktopIntegration.Current : new Version(0, 0, 0);
        var version = upgrade ? new DirectoryInfo(release).Name : DesktopIntegration.Current.ToString(3);
        var package = new FileInfo(Path.Combine(release, upgrade ? SetupName : DesktopIntegration.FileName));
        var portable = new FileInfo(Path.Combine(release, upgrade ? ZipName : "LockedIn-win-x64.zip"));
        var installer = FileVersionInfo.GetVersionInfo(package.FullName);
        Check(DesktopIntegration.PublicBuild && GitHubUpdates.ReleaseVersion(version, out var incoming) &&
            incoming > current && installer.ProductVersion == version && installer.FileVersion == version &&
            new Version(installer.FileMajorPart, installer.FileMinorPart, installer.FileBuildPart) == incoming,
            "verified the installer version and upgrade order from " + current + " to " + version);
        if (!upgrade)
        {
            var app = FileVersionInfo.GetVersionInfo(Path.Combine(release, "LockedIn.exe"));
            Check(app.ProductVersion == version && app.FileVersion == version && DesktopIntegration.Inspect(release) == null,
                "app and signed manifest agree on the current version " + version);
        }
        using var local = portable.OpenRead();
        var prefix = new byte[8192];
        await local.ReadExactlyAsync(prefix, ct);
        using var setup = package.OpenRead();
        string digest = Convert.ToHexString(await SHA256.HashDataAsync(setup, ct));
        var handler = new Simulated((req, _) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == GitHubUpdates.Feed) return TestFeed(version, TestAsset(version, ZipName, portable.Length),
                TestAsset(version, SetupName, package.Length, digest));
            if (url == ReleaseAsset + version + "/" + ZipName) return FirstBytes(prefix, portable.Length);
            if (url == ReleaseAsset + version + "/" + SetupName)
                return new(HttpStatusCode.OK) { Content = new StreamContent(package.OpenRead()) };
            throw new InvalidOperationException();
        });
        using var client = new HttpClient(handler);
        var update = await GitHubUpdates.Latest(client, current, key, ct) ?? throw new InvalidOperationException();
        string cache = Path.Combine(Root, "release-stage");
        string dest = await GitHubUpdates.Download(client, update, cache, ct);
        using var verified = DesktopIntegration.LockVerifiedPackage(cache, dest, update.Info, current, key);
        Check(update.Info.Version == version && update.Info.Sha256 == digest &&
            verified.Length == package.Length && DesktopIntegration.Cached(cache, update.Info) == dest,
            "simulated upgrade reads the actual signed ZIP prefix and verifies the staged installer byte for byte");
    }
}
