using System;
using System.Windows;
using System.Windows.Controls;
using System.Linq;

namespace LockedIn.Tests;

internal static partial class Program
{
    static void MailControls(MainWindow window, Account a)
    {
        void PressMail(string name)
        {
            Press(Named<Button>(window, name));
            Await(window.CurrentQuery);
        }
        var db = window.vault;
        PressMail("Load more");
        Check(window.rows.Count > 150 && window.rows.DistinctBy(m => m.Id).Count() == window.rows.Count, "load more appends a distinct second page");
        PressMail("Other");
        Check(window.rows.Count > 0 && window.rows.All(m => m.Other), "Other tab shows only classified mail");
        PressMail("Focused");
        Check(window.rows.All(m => !m.Other), "Focused tab excludes Other");
        for (int i = 0; i < 15; i++)
            db.SaveFolder(new FolderInfo(a.Id, "Project " + i, ""));
        window.Reload();
        Await(window.CurrentQuery);
        window.folderScroll!.ScrollToBottom();
        Pump();
        double offset = window.folderScroll.VerticalOffset;
        window.Reload();
        Await(window.CurrentQuery);
        Check(offset > 0 && Math.Abs(window.folderScroll!.VerticalOffset - offset) < 1, "folder list retains scroll position during a refresh");
        window.messages.SelectedIndex = 0;
        var m = window.Selected!;
        PressMail("Read / Unread");
        Check(db.LetterById(m.Id)!.Read != m.Read, "toggle read through ribbon");
        PressMail("Flag");
        Check(db.LetterById(m.Id)!.Flag, "flag through ribbon");
        PressMail("Pin");
        Check(!db.LetterById(m.Id)!.Pin, "unpin through ribbon");
        window.messages.UnselectAll();
        window.messages.SelectedItems.Add(window.rows[1]);
        window.messages.SelectedItems.Add(window.rows[2]);
        var ids = window.Selection.Select(s => s.Id).ToArray();
        PressMail("Archive");
        Check(ids.Length == 2 && ids.All(i => db.LetterById(i)!.Folder == Folders.Archive), "ribbon archive applies to a bulk selection");
        PressMail("Toggle folder pane");
        Check(!window.prefs.FolderPane, "collapse folders");
        PressMail("Toggle folder pane");
        Check(window.prefs.FolderPane, "restore folders");
        foreach (var (pane, density) in new[] { (Pane.Bottom, Density.Compact), (Pane.Off, Density.Roomy), (Pane.Right, Density.Cozy) })
        {
            window.prefs.Pane = pane;
            window.prefs.Density = density;
            window.ApplyAppearance();
            Await(window.CurrentQuery);
            window.messages.SelectedIndex = 0;
            Await(window.CurrentReading);
            Pump();
            Capture((FrameworkElement)window.Content, "pane-" + pane);
            int splits = Controls<GridSplitter>(window).Count();
            Check(splits == (pane == Pane.Off ? 1 : 2) && window.messages.ActualWidth > 200 &&
                (pane == Pane.Off ? !Controls<RichTextBox>(window).Any() : Controls<RichTextBox>(window).Any(v => v.IsReadOnly && v.ActualHeight > 45 && v.Document.Blocks.Count > 0)), "layout " + pane + " with " + density + " density");
        }
        window.OpenFolder(Ids.All, Folders.Inbox);
        Await(window.CurrentQuery);
        Check(window.rows.Any(x => x.Account == a.Id) && window.account == Ids.All, "unified inbox includes the account");
        PressMail("View");
        PressMail("Home");
        PressMail("Collapse ribbon");
        PressMail("Show ribbon");
        Check(window.prefs.Ribbon && Controls<Button>(window).Any(b => b.IsEnabled && System.Windows.Automation.AutomationProperties.GetName(b) == "New mail"), "ribbon tabs, collapse and restore");
    }
}
