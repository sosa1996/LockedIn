using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void FavoritesTests()
    {
        string root = Path.Combine(Root, "favorites");
        var work = new Account { Email = "alex@work.invalid", Display = "Alex Martin", Provider = Provider.Microsoft };
        var home = new Account { Email = "alex@home.invalid", Display = "Alex Martin", Provider = Provider.Google };
        var old = JsonSerializer.Deserialize<Favorite>("""{"Account":"*","Folder":"Inbox"}""");
        Check(old is { Label: null } && old.PointsTo(Ids.All, Folders.Inbox), "existing Favorites without an alias keep their destination");
        using (var db = new Vault(root))
        {
            db.Save(new Preferences { Theme = Theme.Light, Offline = true, ReadDelay = -1, Width = 1290, Height = 860 });
            foreach (var account in new[] { work, home })
            {
                db.SaveAccount(account, new Credentials());
                var data = Message("A quick update", account.Id);
                db.Store(MailCodec.Parse(data).Summary with { Account = account.Id, Remote = account.Id }, "Text", data);
            }
            db.SaveFolder(new FolderInfo(work.Id, "Travel/Receipts", "f1"));
            db.SaveFolder(new FolderInfo(work.Id, "Studio/Receipts", "f2"));
            db.SaveFolder(new FolderInfo(work.Id, "Travel", "f3"));
        }
        var w = Invisible(new MainWindow(root, true));
        Await(w.CurrentQuery);
        Button Shortcut(string id, string path) =>
            Controls<Button>(w.folderScroll!).Single(b => b.Tag is Favorite f && f.PointsTo(id, path));
        string Label(string id, string path) => AutomationProperties.GetName(Shortcut(id, path));
        ContextMenu Actions(string id, string path, bool shortcut)
        {
            var menu = new ContextMenu();
            w.AddFavoriteActions(menu, id, path, shortcut);
            return menu;
        }
        void Pick(string id, string path, bool shortcut, string title)
        {
            var item = Actions(id, path, shortcut).Items.OfType<MenuItem>().Single(i => i.Header.ToString() == title);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Pump();
        }
        void Add(string id, string path) => Pick(id, path, false, "Add to Favorites");
        Add(work.Id, Folders.Inbox);
        Add(home.Id, Folders.Inbox);
        Check(Label(work.Id, Folders.Inbox) == "Inbox · " + work.Address && Label(home.Id, Folders.Inbox) == "Inbox · " + home.Address &&
            Label(Ids.All, Folders.Inbox) == "Inbox · All accounts" &&
            Controls<TextBlock>(Shortcut(home.Id, Folders.Inbox)).Any(t => t.Text == home.Address && t.IsVisible && t.ActualHeight > 12),
            "Favorites display individual account addresses and the unified Inbox when names repeat");
        Press(Shortcut(work.Id, Folders.Inbox));
        Await(w.CurrentQuery);
        Check(w.account == work.Id && w.rows.Count == 1 && w.rows[0].Account == work.Id &&
            Controls<TextBlock>(Shortcut(work.Id, Folders.Inbox)).Any(x => x.Text == "1"), "choosing the work favorite preserves its separate unread count and account");
        Capture((FrameworkElement)w.Content, "favorites");
        Add(work.Id, "Travel/Receipts");
        Add(work.Id, "Studio/Receipts");
        Check(Label(work.Id, "Travel/Receipts").Contains("Travel") && Label(work.Id, "Studio/Receipts").Contains("Studio"),
            "matching leaf names in the same mailbox include the folder branch");
        Add(work.Id, "Travel");
        var parent = w.FavoriteEditor((Favorite)Shortcut(work.Id, "Travel").Tag);
        parent.WindowStartupLocation = WindowStartupLocation.Manual;
        parent.Left = parent.Top = -20000;
        parent.ShowInTaskbar = parent.ShowActivated = false;
        parent.ContentRendered += (_, _) =>
        {
            try
            {
                Named<TextBox>(parent, "Favorite name").Text = "receipts";
                parent.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, parent.Accept));
            }
            finally { if (parent.IsVisible) parent.Close(); }
        };
        bool saved = parent.ShowDialog() == true;
        Pump();
        Check(saved && Label(work.Id, "Travel") == "receipts · Travel · " + work.Address &&
            Label(work.Id, "Travel/Receipts") == "Receipts · Travel/Receipts · " + work.Address,
            "modal Save disambiguates a custom name from a child of the same folder, ignoring capitalization");
        Press(Shortcut(work.Id, "Travel"));
        Await(w.CurrentQuery);
        Check(w.account == work.Id && w.folder == "Travel" && w.vault.PendingFor(work.Id).Count == 0,
            "a renamed custom folder shortcut opens the original path without a server write");
        Pick(work.Id, "Travel", true, "Remove from Favorites");
        Press(Shortcut(work.Id, Folders.Inbox));
        Await(w.CurrentQuery);
        Check(Actions(work.Id, Folders.Inbox, true).Items.OfType<MenuItem>().Any(m => m.Header.ToString() == "Rename favorite" && m.InputGestureText == "F2") &&
            !Actions(work.Id, Folders.Inbox, false).Items.OfType<MenuItem>().Any(m => m.Header.ToString() == "Rename favorite"),
            "only the shortcut menu offers the local rename command and F2 hint");
        var favorite = (Favorite)Shortcut(work.Id, Folders.Inbox).Tag;
        var cancel = Invisible(w.FavoriteEditor(favorite));
        Named<TextBox>(cancel, "Favorite name").Text = "Cancel me";
        Press(cancel.Dismiss);
        Check(w.vault.LoadPreferences().Favorites.Single(x => x.PointsTo(work.Id, Folders.Inbox)).Label == null, "cancel leaves the stored favorite unchanged");
        var edit = Invisible(w.FavoriteEditor(favorite));
        var field = Named<TextBox>(edit, "Favorite name");
        field.Text = "   ";
        Await(edit.Commit());
        Check(edit.Error.IsVisible && edit.IsVisible, "empty shortcut labels are rejected");
        field.Text = "Work\u202eFolder";
        Await(edit.Commit());
        Check(edit.Error.IsVisible && edit.IsVisible, "direction overrides cannot disguise a favorite");
        field.Text = "  Design studio  ";
        Check(!edit.Error.IsVisible, "editing a rejected favorite clears the previous warning");
        Capture((FrameworkElement)edit.Content, "favorite-rename");
        Check(edit.Submit!().GetAwaiter().GetResult(), "a valid custom label saves successfully");
        edit.Close();
        Pump();
        Check(Label(work.Id, Folders.Inbox).StartsWith("Design studio · ") && w.folder == Folders.Inbox && w.account == work.Id &&
            w.vault.PendingFor(work.Id).Count == 0 && w.vault.FolderList(work.Id).Any(f => f.Name == "Studio/Receipts"),
            "renaming a favorite neither renames nor queues a server operation on the actual folder");
        Check(Controls<Button>(w.folderScroll!).Any(b => b.Tag == null && AutomationProperties.GetName(b) == work.Address + " · Inbox"),
            "the real mailbox tree still displays the original Inbox");
        w.Close();
        Pump();
        w = Invisible(new MainWindow(root, true));
        Await(w.CurrentQuery);
        Press(Shortcut(work.Id, Folders.Inbox));
        Await(w.CurrentQuery);
        Check(w.account == work.Id && w.folder == Folders.Inbox && w.rows.Single().Account == work.Id &&
            Label(work.Id, Folders.Inbox).Contains("Design studio"), "custom label and original mailbox destination survive a restart");
        Capture((FrameworkElement)w.Content, "favorites-renamed");
        Pick(work.Id, Folders.Inbox, true, "Reset name");
        Check(Label(work.Id, Folders.Inbox) == "Inbox · " + work.Address &&
            w.vault.LoadPreferences().Favorites.Single(f => f.PointsTo(work.Id, Folders.Inbox)).Label == null, "reset restores automatic disambiguation");
        Pick(home.Id, Folders.Inbox, false, "Remove from Favorites");
        Pick(work.Id, Folders.Inbox, true, "Remove from Favorites");
        Check(w.prefs.Favorites.Count(x => x.Folder == Folders.Inbox) == 1 &&
            !Controls<TextBlock>(Shortcut(Ids.All, Folders.Inbox)).Any(t => t.Text == "All accounts"),
            "removing duplicate favorites removes the extra line from the remaining shortcut");
        w.Close();
        Pump();
        using (var db = new Vault(root))
        {
            var settings = db.LoadPreferences();
            settings.Arabic = true;
            settings.Theme = Theme.Dark;
            settings.Favorites.Add(new Favorite(home.Id, Folders.Inbox));
            settings.Favorites.Add(new Favorite(work.Id, Folders.Inbox, "العمل"));
            db.Save(settings);
        }
        w = Invisible(new MainWindow(root, true));
        Await(w.CurrentQuery);
        Check(Label(home.Id, Folders.Inbox) == "علبة الوارد · " + home.Address && Label(work.Id, Folders.Inbox).StartsWith("العمل") &&
            w.FlowDirection == FlowDirection.RightToLeft, "Arabic custom labels and localized default captions coexist in RTL");
        Capture((FrameworkElement)w.Content, "favorites-rtl");
        w.Close();
        Pump();
        Ui.ApplyTheme(new Preferences { Theme = Theme.Light, Arabic = false });
    }
}
