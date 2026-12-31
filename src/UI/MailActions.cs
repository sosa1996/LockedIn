namespace LockedIn;

public sealed partial class MainWindow
{
    void Many(Action<long> fn, bool keep = true, bool sync = false) =>
        ApplySelection(ids => vault.Atomic(() => { foreach (long id in ids) fn(id); }), keep, sync);

    void ApplySelection(Action<List<long>> apply, bool keep, bool sync)
    {
        if (applyingSelection || Selected == null) return;
        var selected = expanded?.Ids ?? Selection.Select(x => x.Id).ToList();
        if (selected.Count == 0) return;
        autoRead.Stop();
        void Apply() => apply(selected);
        if (selected.Count > 80)
        {
            BulkOperation = Dialogs.GuardAsync(this, async () =>
            {
                applyingSelection = true;
                host.IsEnabled = false;
                try
                {
                    Toast(L($"Updating {selected.Count:N0} messages…", $"جارٍ تحديث {selected.Count:N0} رسالة…"), seconds: 60);
                    await Task.Run(Apply, lifetime.Token);
                    if (sync) QueueSync();
                    Reload();
                    await CurrentQuery;
                    Toast(L($"Updated {selected.Count:N0} messages", $"تم تحديث {selected.Count:N0} رسالة"));
                }
                finally
                {
                    host.IsEnabled = true;
                    applyingSelection = false;
                    UpdateSelectionControl();
                }
            });
            return;
        }
        Dialogs.Guard(this, () =>
        {
            Apply();
            if (sync)
                QueueSync();
            Reload(keep && selected.Count == 1 ? selected[0] : null);
        });
    }
    Control[] MoveItems()
    {
        var ids = expanded?.Accounts.Take(2).ToArray() ?? Selection.Select(m => m.Account).Distinct().Take(2).ToArray();
        var targets = Folders.Destinations.ToList();
        if (ids.Length == 1)
            targets.AddRange(vault.FolderList(ids[0]).Select(f => f.Name).Where(f => !Folders.Standard.Contains(f) && !Folders.Virtual(f)));
        return targets.Distinct().Select(f => Item(Folders.Title(f), () => MoveSelected(f), Folders.Glyph(f), Selected != null)).Cast<Control>().ToArray();
    }
    void MoveDialog()
    {
        var s = new Sheet(this, L("Move to", "نقل إلى"), 380);
        s.ReadOnly();
        foreach (MenuItem m in MoveItems())
        {
            var b = Btn(m.Header.ToString()!, () => { s.Close(); m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, m)); }, FolderIcon);
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            s.Add(b);
        }
        s.ShowDialog();
    }
    internal void MoveSelected(string destination)
    {
        if (Selected == null)
            return;
        if (destination == Folders.Trash && (expanded?.OnlyTrash ?? Selection.All(m => m.Folder == Folders.Trash)))
        {
            Toast(L("Already in Deleted Items. LockedIn never permanently deletes remote messages.", "موجود بالفعل في المحذوفات. لا يحذف التطبيق الرسائل البعيدة نهائيًا."));
            return;
        }
        if (destination == Folders.Trash && expanded != null &&
            !Dialogs.Confirm(this, DeleteText, L($"Move all {SelectedCount:N0} matching messages to Deleted Items?",
                $"نقل كل الرسائل المطابقة البالغ عددها {SelectedCount:N0} إلى العناصر المحذوفة؟"), DeleteText)) return;
        if ((expanded?.Outbox ?? Selection.Any(m => m.Folder == Folders.Outbox)) && !Dialogs.Confirm(this, DeleteText,
            L("Cancel delivery and move these items to Deleted Items?", "هل تريد إلغاء الإرسال ونقل هذه الرسائل إلى المحذوفات؟")))
            return;
        string? origin = term == "" ? folder : null;
        Many(id => vault.Modify(id, Change.Move, destination, source: origin), false, true);
    }
    void ToggleRead()
    {
        if (Selected != null)
            ReadSelected(expanded?.Unread ?? Selection.Any(x => !x.Read));
    }
    void ReadSelected(bool value)
    {
        suppressReadId = value ? 0 : Selected?.Id ?? 0;
        ApplySelection(ids => vault.MarkSelection(ids, value), true, true);
    }
    long suppressReadId;
    void ToggleFlag()
    {
        bool flag = Selected?.Flag != true;
        Many(id => vault.Modify(id, Change.Flag, flag ? "1" : "0"), true, true);
    }
    void TogglePin()
    {
        bool pin = Selected?.Pin != true;
        Many(id => vault.SetLocal(id, "pin", pin));
    }
    void Snooze()
    {
        if (Selected == null)
            return;
        if (Selected.Snooze > 0)
        {
            Many(id => vault.SetLocal(id, "snooze", 0L), false);
            return;
        }
        var when = Dialogs.PickTime(this, L("Snooze until", "تأجيل حتى"), DateTimeOffset.Now.AddHours(3));
        if (when.HasValue)
            Many(id => vault.SetLocal(id, "snooze", when.Value.ToUnixTimeSeconds()), false);
    }
    void Remind()
    {
        var when = Dialogs.PickTime(this, L("Remind me", "تذكيري"), DateTimeOffset.Now.AddHours(1));
        if (when.HasValue)
            Many(id => { vault.Modify(id, Change.Flag, "1"); vault.SetLocal(id, "reminder", when.Value.ToUnixTimeSeconds()); }, true, true);
    }
    Control[] CategoryItems()
    {
        List<Control> list = [];
        foreach (var c in prefs.Categories)
        {
            var it = Item(c.Name, () => Many(id => vault.SetLocal(id, "category", c.Name)), check: Selected?.Category == c.Name);
            it.Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = Solid(c.Color) };
            list.Add(it);
        }
        list.Add(new Separator());
        list.Add(Item(L("Clear category", "مسح التصنيف"), () => Many(id => vault.SetLocal(id, "category", "")), Cross));
        list.Add(Item(L("Manage categories", "إدارة الفئات"), () => Settings("categories"), SettingsIcon));
        return list.ToArray();
    }
    void Classify(bool always)
    {
        if (Selected is not { } m || always && SelectedCount != 1) return;
        var target = !m.Other;
        Many(id => vault.SetLocal(id, "other", target), false);
        if (always && !string.IsNullOrWhiteSpace(m.Address))
        {
            prefs.FocusedSenders.RemoveAll(v => v.Equals(m.Address, StringComparison.OrdinalIgnoreCase));
            prefs.OtherSenders.RemoveAll(v => v.Equals(m.Address, StringComparison.OrdinalIgnoreCase));
            (target ? prefs.OtherSenders : prefs.FocusedSenders).Add(m.Address);
            vault.Save(prefs);
        }
    }
    void SenderList(bool block)
    {
        var address = Selected?.Address;
        if (string.IsNullOrEmpty(address))
            return;
        var detail = !block && prefs.SafePictures ? TrustPictureNotice(address) : address;
        if (!Dialogs.Confirm(this, block ? L("Block sender", "حظر المرسل") : L("Trust sender", "الثقة بالمرسل"), detail))
            return;
        prefs.Safe.RemoveAll(x => x.Equals(address, StringComparison.OrdinalIgnoreCase));
        prefs.Block.RemoveAll(x => x.Equals(address, StringComparison.OrdinalIgnoreCase));
        (block ? prefs.Block : prefs.Safe).Add(address);
        vault.Save(prefs);
        if (block)
            MoveSelected(Folders.Junk);
        else if (Selected?.Folder == Folders.Junk)
            MoveSelected(Folders.Inbox);
        else if (prefs.SafePictures && Selected?.Address == address && SelectedCount == 1)
            OnSelection();
    }
    Control[] MailMenu()
    {
        if (Selected == null)
            return [];
        bool one = SelectedCount == 1;
        var m = Selected;
        List<Control> actions = [];
        if (one)
        {
            actions.Add(Item(L("Open", "فتح"), OpenSelected, "\uE8A7", shortcut: "Enter"));
            if (m.Folder == Folders.Outbox)
                actions.Add(Item(L("Cancel send", "إلغاء الإرسال"), () => CancelOutbox(m.Id), "\uE7A7", m.Delivery != Delivery.Submitting));
            // With the reader hidden there is no subject toolbar.
            if (prefs.Pane == Pane.Off && m.Folder is not (Folders.Drafts or Folders.Outbox))
            {
                actions.Add(Item(L("Reply", "رد"), () => Reply(1), shortcut: "Ctrl+R"));
                actions.Add(Item(L("Reply all", "رد على الكل"), () => Reply(2), shortcut: "Ctrl+Shift+R"));
                actions.Add(Item(L("Forward", "إعادة توجيه"), () => Reply(3), shortcut: "Ctrl+F"));
            }
            actions.Add(new Separator());
        }
        bool markRead = expanded?.Unread ?? Selection.Any(x => !x.Read);
        actions.Add(Item(markRead ? L("Mark as read", "وضع علامة مقروء") : L("Mark as unread", "وضع علامة غير مقروء"), ToggleRead, "\uE8C3", shortcut: markRead ? "Ctrl+Q" : "Ctrl+U"));
        actions.Add(Item(m.Flag ? L("Clear flag", "إزالة العلامة") : L("Flag", "علامة"), ToggleFlag, FlagIcon));
        actions.Add(Item(m.Pin ? L("Unpin", "إلغاء التثبيت") : L("Pin", "تثبيت"), TogglePin, PinIcon));
        actions.Add(Item(m.Snooze > 0 ? L("Unsnooze", "إلغاء التأجيل") : L("Snooze", "تأجيل"), Snooze, ClockIcon));
        actions.Add(Item(L("Set reminder", "تعيين تذكير"), Remind, CalendarIcon));
        if (m.Reminder > 0)
            actions.Add(Item(L("Clear reminder", "مسح التذكير"), () => Many(id => vault.SetLocal(id, "reminder", 0L)), Cross));
        actions.Add(Sub(L("Categorize", "تصنيف"), CategoryItems(), "\uE8EC"));
        actions.Add(Sub(L("Move to", "نقل إلى"), MoveItems(), "\uE8DE"));
        if (m.Folder == Folders.Inbox && prefs.Focused)
        {
            var target = m.Other ? L("Focused", "المركّز") : L("Other", "أخرى");
            actions.Add(Sub(L("Move to ", "نقل إلى ") + target, [Item(L("This message","هذه الرسالة"),()=>Classify(false)),
                Item(L("Always move from this sender","النقل دائمًا من هذا المرسل"),()=>Classify(true), enabled: one)]));
        }
        if (one && !string.IsNullOrWhiteSpace(m.Address))
        {
            actions.Add(Sub(L("Sender", "المرسل"), [Item(L("Add to contacts","إضافة إلى جهات الاتصال"),()=>NewContact(m.Sender,m.Address),PeopleIcon),
                Item(L("Block sender","حظر المرسل"),()=>SenderList(true),"\uE8F8"),Item(L("Add to safe senders","إضافة إلى المرسلين الآمنين"),()=>SenderList(false),CheckMark)], "\uE77B"));
        }
        actions.Add(new Separator());
        actions.Add(Item(Folders.Title(Folders.Archive), () => MoveSelected(Folders.Archive), ArchiveIcon, shortcut: "Backspace"));
        actions.Add(Item(Folders.Title(Folders.Junk), () => MoveSelected(Folders.Junk), "\uE7BA"));
        actions.Add(Item(DeleteText, () => MoveSelected(Folders.Trash), TrashIcon, shortcut: "Del"));
        if (one)
        {
            actions.Add(Sub(L("View and export", "عرض وتصدير"), [
                Item(L("Message headers","عناوين الرسالة"),()=>Source(m,true),"\uE8A5"),
                Item(L("View original","عرض الأصل"),()=>Source(m,false),"\uE943"),
                Item(L("Save as EML","حفظ بصيغة EML"),()=>ExportSelected(),"\uE74E",shortcut:"Ctrl+S"),
                Item(L("Print","طباعة"),()=>PrintSelected(),"\uE749",shortcut:"Ctrl+P")], "\uE890"));
        }
        return actions.ToArray();
    }
    internal void CancelOutbox(long id)
    {
        if (vault.CancelSend(id))
        {
            Toast(L("Sending canceled. Saved in Drafts.", "تم إلغاء الإرسال وحفظ الرسالة في المسودات."));
            var row = vault.LetterById(id);
            if (row != null)
                OpenFolder(row.Account, Folders.Drafts);
        }
        else
            Toast(L("Already submitted or being sent. Check Sent Items.", "تم الإرسال أو جارٍ الإرسال. راجع العناصر المرسلة."));
    }
    partial void NewContact(string name, string address);
    partial void Source(Letter m, bool headers);
}
