namespace LockedIn;

public partial class App : Application
{
    public static string DataDirectory => IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockedIn", "Profile");
    internal bool TestHost
    {
        get; init;
    }
    Mutex? instance;
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
    // Installer and source builds can check the packaged runtime without using a normal
    // profile, configuring Windows integration, loading mail, or contacting a service.
    async Task VerifyStandalone()
    {
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        int result = 11;
        var temp = Directory.CreateTempSubdirectory("LockedIn.Verify-");
        try
        {
            if (!RustCore.Enabled || RustCore.Text("Hi\u202E", 3, RustCore.TextMode.Header) != "Hi" ||
                !RustCore.TryInventory([1UL << 32, 1UL << 32], 1, 1, 0, new byte[2]))
                throw new InvalidOperationException("Native self-test failed.");
            // Exercise the embedded decoder and WPF bridge in the published
            // executable with a synthetic, solid-color 32 by 16 pixel frame.
            const string sample = "UklGRj4AAABXRUJQVlA4IDIAAAAQAQCdASogABAAD/gOAAAPBAD++NAL//3Bx//cHH/9wcfvW///f6r/+/1X/9/qv9oQAA==";
            if (FileSafety.Decode(Convert.FromBase64String(sample), 16, external: true) is not
                { IsFrozen: true, PixelWidth: 16, PixelHeight: 8 })
                throw new InvalidOperationException("Native image self-test failed.");
            var w = new MainWindow(temp.FullName, true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false,
                Visibility = Visibility.Hidden,
                Opacity = 0
            };
            try
            {
                w.Show();
                await w.CurrentQuery.WaitAsync(TimeSpan.FromSeconds(15));
                w.UpdateLayout();
                if (w.accounts.Count != 0 || w.rows.Count != 0 || w.ActualWidth <= 0 || w.vault.Value<string>("PRAGMA quick_check") != "ok")
                    throw new InvalidOperationException();
                w.vault.Put("check", "version", Environment.Version.Major);
                using var icon = GetResourceStream(new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.ico")).Stream;
                if (LockedIn.MainWindow.Document("Notices.Components.txt").Length < 100 ||
                    LockedIn.MainWindow.Document("Notices.WebP.txt").Length < 100 ||
                    LockedIn.MainWindow.Document("Help.Account-setup.txt").Length < 100)
                    throw new InvalidDataException();
                if (icon.Length < 50 || typeof(App).Assembly.GetManifestResourceInfo("LockedIn.UpdateKey.pem") == null)
                    throw new InvalidDataException();
            }
            finally { w.Close(); }
            result = 12;
            using (var db = new Vault(temp.FullName))
            {
                if (db.Get<int>("check", "version") != Environment.Version.Major)
                    throw new InvalidDataException();
            }
            result = 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* exit status only */ }
        finally
        {
            try
            {
                temp.Delete(true);
            }
            catch (IOException) { if (result == 0) result = 13; }
            Shutdown(result);
        }
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        if (TestHost)
            return;
        base.OnStartup(e);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (e.Args is ["--verify-signed-build"])
        {
            // Verify the actual single-file app against the adjacent release
            // record, without opening the user's profile or contacting GitHub.
            int result = 16;
            try
            {
                var settings = new Preferences();
                if (DesktopIntegration.PublicBuild && settings.CheckUpdates && settings.UpdateFolder == "" &&
                    DesktopIntegration.ReadLocalManifest(AppContext.BaseDirectory).Version == DesktopIntegration.Current.ToString(3))
                    result = 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            Shutdown(result);
            return;
        }
        if (e.Args is ["--verify-microsoft-distribution"])
        {
            Shutdown(DesktopClient.MicrosoftDistribution && DesktopClient.Bundled(Provider.Microsoft) is { Secret.Length: 0, MicrosoftPersonalOnly: false } &&
                DesktopClient.Bundled(Provider.Google) == null && !DesktopClient.GoogleMailboxOnly ? 0 : 14);
            return;
        }
        if (e.Args is ["--verify-google-mailbox"])
        {
            Shutdown(DesktopClient.GoogleMailboxOnly && DesktopClient.Bundled(Provider.Google) != null ? 0 : 14);
            return;
        }
        if (e.Args is [var option] && (option == "--verify-provider-ids" || option.StartsWith("--verify-provider-set=", StringComparison.Ordinal)))
        {
            // Check the packaged metadata without opening a Windows profile or browser.
            bool google = DesktopClient.Bundled(Provider.Google) != null;
            bool microsoft = DesktopClient.Bundled(Provider.Microsoft) != null;
            var included = (microsoft, google) switch
            {
                (true, true) => "both",
                (true, false) => "microsoft",
                (false, true) => "google",
                _ => "none"
            };
            Shutdown((option == "--verify-provider-ids" ? included == "both" && DesktopClient.HostedGoogle :
                option == "--verify-provider-set=" + included) ? 0 : 14);
            return;
        }
        if (e.Args is ["--self-test"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = VerifyStandalone();
            return;
        }
        instance = new Mutex(true, @"Local\LockedIn.Desktop." + System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, out bool first);
        if (!first)
        {
            MessageBox.Show(L("LockedIn is already running. Check the taskbar or notification area.", "التطبيق قيد التشغيل. راجع شريط المهام أو منطقة الإعلام."), AppTitle);
            Shutdown();
            return;
        }
        try
        {
            if (e.Args is ["--setup-google"])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                if (!DesktopClient.GoogleMailboxOnly)
                {
                    Shutdown(14);
                    return;
                }
                using var db = new Vault(DataDirectory, setupOnly: true);
                Ui.ApplyTheme(db.LoadPreferences());
                var setup = LockedIn.MainWindow.PrepareGoogleDialog(db);
                MainWindow = setup;
                Shutdown(setup.ShowDialog() == true && DesktopClient.PreparedGoogle(db) != null ? 0 : 15);
                return;
            }
            var window = new MainWindow(DataDirectory);
            MainWindow = window;
            window.Show();
            if (e.Args.Contains("--minimized"))
                window.WindowState = WindowState.Minimized;
        }
        catch (Exception ex)
        {
            MessageBox.Show(L("LockedIn could not start. No profile was reset.", "تعذر بدء التشغيل. لم تتم إعادة تعيين الملف الشخصي.") + "\n" + Problems.Describe(ex), AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
