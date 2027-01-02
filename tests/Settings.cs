using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using LockedIn;
using Page = LockedIn.Page;
namespace LockedIn.Tests;

internal static partial class Program
{
    static T Named<T>(DependencyObject control, string title) where T : FrameworkElement =>
        Controls<T>(control).First(x => AutomationProperties.GetName(x) == title);
    static void Press(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));
        Pump();
    }
    static partial void FurtherWindows(MainWindow main)
    {
        UpdatePanelTests();
        using var rsa = RSA.Create(2048);
        string digest = Convert.ToHexString(SHA256.HashData("fixture"u8));
        var signature = rsa.SignData(Encoding.UTF8.GetBytes("LockedIn/releases/win-x64\n1.2.3\n" + digest + "\n"), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var info = new ReleaseInfo("1.2.3", digest, Convert.ToBase64String(signature));
        Check(DesktopIntegration.Verify(info, rsa) && !DesktopIntegration.Verify(info with
        {
            Version = "2.0.0"
        }, rsa) &&
            !DesktopIntegration.Verify(info with
            {
                Sha256 = digest.ToLowerInvariant()
            }, rsa), "signed update manifest rejects changed version or digest");
        var untrusted = Path.Combine(Root, "untrusted");
        Directory.CreateDirectory(untrusted);
        File.WriteAllText(Path.Combine(untrusted, DesktopIntegration.ReleaseFile), System.Text.Json.JsonSerializer.Serialize(info));
        Check(Throws<UserProblem>(() => DesktopIntegration.Inspect(untrusted)), "untrusted update signer rejected");
        var dlg = Invisible(new MainWindow.SettingsDialog(main, main, "accounts"));
        foreach (var title in dlg.Pages)
        {
            dlg.ShowSection(title);
            Pump();
            dlg.UpdateLayout();
            Pump();
            if (title is "accounts" or "appearance" or "layout" or "storage" or "rules" or "startup" or "info")
                Capture((FrameworkElement)dlg.Content, "settings-" + title);
            Check(Controls<TextBlock>(dlg).Count() > 10 && Controls<Button>(dlg).Any(b => AutomationProperties.GetName(b) == "Save"), "settings view " + title);
        }
        dlg.ShowSection("info");
        Pump();
        Check(main.prefs.Offline && !Named<Button>(dlg, "Check for updates").IsEnabled,
            "online update action stays disabled in an offline profile");
        main.prefs.Offline = dlg.edit.Offline = false;
        dlg.ShowSection("info");
        Pump();
        var updater = Named<CheckBox>(dlg, "Update LockedIn automatically");
        Check(updater.IsChecked == DesktopIntegration.PublicBuild && dlg.edit.UpdateFolder == "" &&
            Named<Button>(dlg, "Check for updates").IsEnabled, "signed release defaults to automatic GitHub checks without choosing a folder");
        Toggle(updater);
        Capture((FrameworkElement)dlg.Content, "settings-updates-off");
        Check(dlg.edit.CheckUpdates != main.prefs.CheckUpdates, "automatic updates are editable before saving");
        Toggle(updater);
        Capture((FrameworkElement)dlg.Content, "settings-updates");
        var source = Controls<Expander>(dlg).First(x => x.Header as string == "Update source");
        source.IsExpanded = true;
        Pump();
        Toggle(Named<CheckBox>(dlg, "Use a local update folder"));
        Check(!Named<Button>(dlg, "Check for updates").IsEnabled,
            "an empty local folder cannot fall back to a network check");
        dlg.ShowSection("privacy");
        dlg.ShowSection("info");
        Pump();
        var folderSwitch = Named<CheckBox>(dlg, "Use a local update folder");
        Check(folderSwitch.IsChecked == true && !Named<Button>(dlg, "Check for updates").IsEnabled,
            "an unfinished local folder choice survives navigation");
        var folderPath = Named<TextBox>(dlg, "Release folder");
        folderPath.Text = Root;
        Pump();
        Check(dlg.edit.UpdateFolder == Root && Named<Button>(dlg, "Check for updates").IsEnabled,
            "a local release folder is available for manual checks");
        Toggle(folderSwitch);
        Check(dlg.edit.UpdateFolder == "" && Named<Button>(dlg, "Check for updates").IsEnabled,
            "switching the source back to GitHub clears the folder");
        dlg.ShowSection("privacy");
        Pump();
        var automatic = Named<CheckBox>(dlg, "Show pictures and backgrounds in verified mail");
        var listed = Named<CheckBox>(dlg, "Limit automatic pictures to my Safe Senders list");
        static void Toggle(CheckBox check)
        {
            check.IsChecked = check.IsChecked != true;
            check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent, check));
            Pump();
        }
        Check(automatic.IsChecked == true && listed.IsChecked == false && listed.IsEnabled,
            "verified messages are automatic by default without the user managing a list");
        Toggle(listed);
        Toggle(automatic);
        Check(!dlg.edit.SafePictures && dlg.edit.ListedPicturesOnly && !listed.IsEnabled &&
            main.prefs.SafePictures && !main.prefs.ListedPicturesOnly,
            "the automatic picture switch disables the list option and leaves live preferences unchanged until Save");
        Toggle(automatic);
        Check(listed.IsEnabled && listed.IsChecked == true && dlg.edit.SafePictures && dlg.edit.ListedPicturesOnly,
            "re-enabling automatic pictures remembers the stricter choice");
        Capture((FrameworkElement)dlg.Content, "settings-privacy");
        dlg.ShowSection("rules");
        Pump();
        var rule = Invisible(dlg.MakeRuleEditor(null));
        Named<TextBox>(rule, "Rule name").Text = "Invoice";
        Named<TextBox>(rule, "Subject contains").Text = "Invoice";
        Named<ComboBox>(rule, "Move to").SelectedIndex = 1;
        Await(rule.Commit());
        Check(dlg.edit.Rules.Count == 1 && dlg.edit.Rules[0].Folder == Folders.Archive, "rule form with folder action");
        dlg.ShowSection("appearance");
        Pump();
        Press(Named<Button>(dlg, "Dark"));
        dlg.edit.Arabic = true;
        Press(Named<Button>(dlg, "Save"));
        Pump();
        Check(main.vault.LoadPreferences().Arabic && Ui.Dark && main.FlowDirection == FlowDirection.RightToLeft, "save switches theme and language together");
        Check(main.vault.LoadPreferences() is { SafePictures: true, ListedPicturesOnly: true },
            "the Safe Senders privacy choice persists in the encrypted preference store");
        var rtl = Invisible(new MainWindow.SettingsDialog(main, main, "appearance"));
        Pump();
        Capture((FrameworkElement)rtl.Content, "settings-rtl");
        rtl.ShowSection("info");
        Pump();
        Check(Named<Button>(rtl, "التحقق من التحديثات").IsEnabled, "the Arabic update panel is accessible");
        Capture((FrameworkElement)rtl.Content, "settings-updates-rtl");
        rtl.ShowSection("privacy");
        Pump();
        Check(Named<CheckBox>(rtl, "قصر عرض الصور تلقائيًا على قائمة المرسلين الآمنين").IsChecked == true,
            "a reopened Arabic privacy pane reflects the saved picture choice");
        Capture((FrameworkElement)rtl.Content, "settings-privacy-rtl");
        rtl.Close();
        Pump();
        main.Navigate(Page.Mail);
        Await(main.CurrentQuery);
        Capture((FrameworkElement)main.Content, "myday-rtl");
        main.Width = 880;
        main.Height = 620;
        Pump();
        Await(System.Threading.Tasks.Task.Delay(245));
        Await(main.CurrentQuery);
        Check(Controls<GridSplitter>(main).Count() == 1 && main.messages.ActualWidth > 420, "narrow RTL with My Day automatically collapses folders and stacks panes");
        Capture((FrameworkElement)main.Content, "small");
        Ui.ApplyTheme(new Preferences { Arabic = false, Theme = Theme.Light });
    }
}
