using Microsoft.Win32;

namespace LockedIn;

public sealed partial class MainWindow
{
    static readonly int[] AlertTimes = [-1, 0, 5, 10, 15, 30, 60, 120, 1440];
    static string AlertTitle(int i) => i switch
    {
        -1 => L("None", "بلا"),
        0 => L("At start", "عند البدء"),
        1440 => L("1 day before", "قبل يوم"),
        _ => L($"{i} minutes before", $"قبل {i} دقيقة")
    };
    string NewEventText => L("New event", "حدث جديد");
    void EventEditor(AgendaItem? original, DateTime time, string? calendar = null)
    {
        var s = EventForm(original, time, calendar);
        if (s.ShowDialog() == true && s.Tag is AgendaItem saved)
        {
            targetCalendar = saved.Calendar;
            prefs.HiddenCalendars.Remove(targetCalendar);
            shownDay = saved.Start.LocalDateTime.Date;
            vault.Save(prefs);
            if (page == Page.Calendar)
                BuildCalendar();
            DrawDay();
            if (saved.Account != Ids.Local)
                _ = RunSync(true, false);
            else if (saved.Attendees.Length > 0)
                PrepareMeeting(saved, "REQUEST");
        }
    }
    internal Sheet EventForm(AgendaItem? original, DateTime time, string? calendar = null)
    {
        var item = original == null ? new AgendaItem
        {
            Calendar = calendar ?? targetCalendar,
            Start = new DateTimeOffset(time),
            End = new DateTimeOffset(time).AddHours(1),
            AlertMinutes = prefs.DefaultAlert
        } : original with
        {
        };
        bool existingRemote = original != null && original.Remote.Length > 0;
        var s = new Sheet(this, original == null ? NewEventText : L("Edit event", "تعديل الحدث"), 625);
        var title = Box(item.Title);
        title.FontSize = 18;
        title.MaxLength = 380;
        var keys = CalendarKeys().ToList();
        var cal = Choice(keys.Select(CalendarName), Math.Max(0, keys.IndexOf(item.Calendar)));
        cal.IsEnabled = original == null;
        var invite = Box(item.Attendees, ltr: true);
        var local = Schedule.Zone(Schedule.Windows(item.Zone));
        var start = TimeZoneInfo.ConvertTime(item.Start, local);
        var finish = TimeZoneInfo.ConvertTime(item.End, local);
        var date1 = new DatePicker { SelectedDate = start.Date };
        var date2 = new DatePicker { SelectedDate = finish.Date };
        var startTime = Box(start.ToString("HH:mm", CultureInfo.InvariantCulture), ltr: true);
        var endTime = Box(finish.ToString("HH:mm", CultureInfo.InvariantCulture), ltr: true);
        var all = Tick(L("All day", "طوال اليوم"), item.AllDay);
        var zones = TimeZoneInfo.GetSystemTimeZones().ToList();
        var zone = Choice(zones.Select(t => t.DisplayName), Math.Max(0, zones.FindIndex(z => z.Id == local.Id)));
        var repeats = Choice(Enum.GetValues<Repeat>().Select(RepeatText), (int)item.Repeat);
        var until = new DatePicker { SelectedDate = item.Until, IsEnabled = item.Repeat != Repeat.None };
        repeats.SelectionChanged += (_, _) => until.IsEnabled = repeats.SelectedIndex > 0;
        var alertValues = AlertTimes.Append(item.AlertMinutes).Distinct().Order().ToArray();
        var alerts = Choice(alertValues.Select(AlertTitle), Array.IndexOf(alertValues, item.AlertMinutes));
        var location = Box(item.Place);
        var notes = Box(item.Notes, true);
        notes.Height = 96;
        var teams = Tick(L("Teams meeting", "اجتماع Teams"), false);
        teams.ShowIf(false);
        if (existingRemote)
        {
            invite.IsReadOnly = true;
            notes.IsReadOnly = true;
            repeats.IsEnabled = false;
            until.IsEnabled = false;
        }
        var calendarNote = Note("");
        int request = 0;
        async void SelectedCalendar()
        {
            var current = ++request;
            var chosen = accounts.FirstOrDefault(a => a.Id == keys[cal.SelectedIndex]);
            teams.ShowIf(false);
            teams.IsChecked = false;
            if (existingRemote)
            {
                calendarNote.Text = (item.SeriesInstance ? L("This edit affects one occurrence. ", "سيطبق التعديل على هذا التكرار فقط. ") : "") +
                    L("Edit the title, time, place or reminder. Manage guests and the full description with the provider.",
                      "يمكنك تعديل العنوان والوقت والمكان والتذكير. أدر الضيوف والوصف الكامل لدى المزوّد.");
                return;
            }
            calendarNote.Text = chosen == null ? L("Local event. Adding people opens an invitation draft for review.", "حدث محلي. ستُفتح مسودة دعوة للمراجعة عند إضافة أشخاص.") :
                L("Saves to this provider's primary calendar. Guests receive an invitation from the provider.", "يحفظ في التقويم الأساسي للمزوّد. يتلقى الضيوف دعوات من المزوّد.");
            if (chosen?.Provider != Provider.Microsoft || prefs.Offline || TestMode)
                return;
            try
            {
                var token = s.Cancelled.Token;
                var api = await syncer.Sessions.Get(chosen, token);
                var possible = await CalendarSync.TeamsSupported(api, token);
                if (current == request && !token.IsCancellationRequested)
                    teams.ShowIf(possible);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (current == request && !s.Cancelled.IsCancellationRequested)
                    calendarNote.Text = Problems.Describe(ex);
            }
        }
        cal.SelectionChanged += (_, _) => SelectedCalendar();
        SelectedCalendar();
        void SetAllDay()
        {
            startTime.IsEnabled = endTime.IsEnabled = all.IsChecked != true;
            if (!startTime.IsEnabled && date2.SelectedDate <= date1.SelectedDate)
                date2.SelectedDate = date1.SelectedDate?.AddDays(1);
        }
        all.Click += (_, _) => SetAllDay();
        SetAllDay();
        date1.SelectedDateChanged += (_, _) => { if (date2.SelectedDate < date1.SelectedDate) date2.SelectedDate = date1.SelectedDate; SetAllDay(); };
        var period = Cols(-2, 7, 74, 12, -2, 7, 74);
        Field(L("Start", "بداية"), date1).Pos(period);
        Field("HH:mm", startTime).Pos(period, 2);
        Field(L("End", "نهاية"), date2).Pos(period, 4);
        Field("HH:mm", endTime).Pos(period, 6);
        var repeat = Cols(-2, 9, -2, 9, -2);
        Field(L("Repeat", "التكرار"), repeats).Pos(repeat);
        Field(L("Until (optional)", "حتى (اختياري)"), until).Pos(repeat, 2);
        Field(L("Reminder", "تذكير"), alerts).Pos(repeat, 4);
        s.Add(Field(L("Title", "العنوان"), title), Field(CalendarText, cal), calendarNote, Field(L("Invite attendees", "دعوة الحضور"), invite),
            H(all, teams.Space(23, 0, 0, 0)), period, Field(L("Time zone", "المنطقة الزمنية"), zone), repeat,
            Field(L("Location", "الموقع"), location), Field(L("Description", "الوصف"), notes));
        s.Loaded += (_, _) => title.Focus();
        s.Submit = async () =>
        {
            if (string.IsNullOrWhiteSpace(title.Text) || !date1.SelectedDate.HasValue || !date2.SelectedDate.HasValue ||
                !TimeOnly.TryParse(startTime.Text, CultureInfo.InvariantCulture, out var st) || !TimeOnly.TryParse(endTime.Text, CultureInfo.InvariantCulture, out var et))
                throw new UserProblem(L("Check the title, start and end times.", "تحقق من العنوان ووقت البدء والانتهاء."));
            var tz = zones[zone.SelectedIndex];
            item.AllDay = all.IsChecked == true;
            item.Start = Schedule.At(date1.SelectedDate.Value.Date + (item.AllDay ? TimeSpan.Zero : st.ToTimeSpan()), tz);
            var endDate = date2.SelectedDate.Value.Date + (item.AllDay ? TimeSpan.Zero : et.ToTimeSpan());
            if (item.AllDay && endDate == date1.SelectedDate.Value.Date)
                endDate = endDate.AddDays(1);
            item.End = Schedule.At(endDate, tz);
            if (item.End <= item.Start)
                throw new UserProblem(L("The event must end after it starts.", "يجب أن ينتهي الحدث بعد بدايته."));
            item.Title = title.Text.Trim();
            item.Zone = tz.Id;
            item.Place = location.Text.Trim();
            item.Notes = notes.Text;
            item.Repeat = (Repeat)repeats.SelectedIndex;
            item.Until = item.Repeat == Repeat.None ? null : until.SelectedDate;
            if (item.Until < date1.SelectedDate)
                throw new UserProblem(L("Choose a later recurrence end date.", "اختر تاريخ انتهاء تكرار لاحقًا."));
            item.AlertMinutes = alertValues[alerts.SelectedIndex];
            item.Alerted = 0;
            item.Attendees = string.Join(", ", MailCodec.Recipients(invite.Text).Mailboxes.Select(x => x.Address));
            item.Calendar = keys[cal.SelectedIndex];
            item.Teams = teams.IsChecked == true;
            if (original != null)
                item.Sequence = original.Sequence + 1;
            var provider = accounts.FirstOrDefault(a => a.Id == item.Calendar);
            if (existingRemote && provider?.Id != original!.Account)
                throw new UserProblem(L("Reconnect the calendar account first.", "أعد توصيل حساب التقويم أولاً."));
            if (provider == null)
            {
                if (item.Attendees != "" && CurrentAccount == null)
                    throw new UserProblem(L("Connect an account to invite attendees.", "اربط حسابًا لدعوة الحضور."));
                if (item.Attendees != "" && item.Organizer == "")
                    item.Organizer = CurrentAccount!.Address;
                vault.Put("event", item.Id, item);
            }
            else
            {
                if (prefs.Offline || !provider.Enabled)
                    throw new UserProblem(L("Go online and enable the calendar account to save this event.", "اتصل بالإنترنت وفعّل حساب التقويم لحفظ الحدث."));
                if (existingRemote)
                {
                    if (!Dialogs.Confirm(s, L("Update this event?", "تحديث هذا الحدث؟"), item.Title + "\n" +
                        L("The provider may notify guests of this change.", "قد يبلّغ المزوّد الضيوف بهذا التغيير."), SaveText))
                        return false;
                }
                else if (item.Attendees != "" && !Dialogs.Confirm(s, L("Send invitations?", "إرسال الدعوات؟"), item.Attendees, L("Send", "إرسال")))
                    return false;
                item.Account = provider.Id;
                var api = await syncer.Sessions.Get(provider, s.Cancelled.Token);
                if (existingRemote)
                    await CalendarSync.ChangeEvent(vault, api, original!, item, s.Cancelled.Token);
                else
                    await CalendarSync.Create(vault, api, item, s.Cancelled.Token);
            }
            s.Tag = item;
            return true;
        };
        return s;
    }
    internal void ViewEvent(Occurrence entry)
    {
        var item = entry.Item;
        var s = new Sheet(this, item.Title.Length > 0 ? item.Title : CalendarText, 560);
        s.ReadOnly();
        s.Add(Txt(entry.Start.LocalDateTime.ToString("f") + " – " + entry.End.LocalDateTime.ToString("g"), 15, "Text", true, true),
            Note(CalendarName(item.Calendar) + " · " + RepeatText(item.Repeat) + "\n" + Schedule.Zone(item.Zone).DisplayName));
        if (item.Place.Length > 0)
            s.Add(Txt(item.Place, 15, "AccentText", true, true));
        if (item.Organizer != "")
            s.Add(Note(L("Organizer: ", "المنظم: ") + item.Organizer));
        if (item.Attendees != "")
            s.Add(Note(L("Attendees: ", "الحضور: ") + item.Attendees));
        if (item.Notes.Length > 0)
            s.Add(Txt(item.Notes, 14, "Text", false, true).Space(0, 5, 0, 9));
        if (SafeContent.Link(item.Meeting, out var meeting))
            s.Add(Btn(L("Join meeting", "انضمام للاجتماع"), () => RichMail.OpenLink(s, meeting), "\uE8AA", true));
        var buttons = new WrapPanel().Space(0, 12, 0, 6);
        if (item.Remote == "")
        {
            buttons.Children.Add(Outline(L("Edit", "تعديل"), () => { s.Close(); EventEditor(item, item.Start.LocalDateTime); }, Edit).Space(0, 0, 7, 0));
            buttons.Children.Add(Outline(DeleteText, () =>
            {
                if (!Dialogs.Confirm(s, DeleteText, item.Title + (item.Repeat != Repeat.None ? "\n" + L("Deletes the whole local series.", "سيتم حذف السلسلة المحلية كاملة.") : "")))
                    return;
                vault.Remove("event", item.Id);
                s.Close();
                DrawDay();
                if (page == Page.Calendar)
                    BuildCalendar();
            }, TrashIcon).Space(0, 0, 7, 0));
        }
        else
        {
            var a = accounts.FirstOrDefault(a => a.Id == item.Account);
            if (a != null && CalendarSync.Editable(a, item))
            {
                buttons.Children.Add(Outline(item.SeriesInstance ? L("Edit occurrence", "تعديل التكرار") : L("Edit", "تعديل"),
                    () => { s.Close(); EventEditor(item, item.Start.LocalDateTime); }, Edit).Space(0, 0, 7, 4));
                var cancelText = item.SeriesInstance ? L("Cancel occurrence", "إلغاء التكرار") : L("Cancel event", "إلغاء الحدث");
                buttons.Children.Add(Outline(cancelText, async () => await Dialogs.GuardAsync(s, async () =>
                {
                    if (prefs.Offline)
                        throw new UserProblem(L("Go online to cancel a synchronized event.", "اتصل بالإنترنت لإلغاء حدث متزامن."));
                    if (!Dialogs.Confirm(s, cancelText, item.Title + "\n" + entry.Start.LocalDateTime.ToString("f") + "\n\n" +
                        L("Remove this event from the provider calendar and notify guests?", "حذف الحدث من تقويم المزوّد وإخطار الضيوف؟"), cancelText))
                        return;
                    s.Body.IsEnabled = false;
                    try
                    {
                        var api = await syncer.Sessions.Get(a, s.Cancelled.Token);
                        await CalendarSync.ChangeEvent(vault, api, item, null, s.Cancelled.Token);
                        if (s.IsVisible)
                            s.Close();
                        DrawDay();
                        if (page == Page.Calendar)
                            BuildCalendar();
                    }
                    finally { s.Body.IsEnabled = true; }
                }), TrashIcon).Space(0, 0, 7, 4));
            }
            else if (a != null && !item.Owner && item.Organizer.Length > 0 && !item.Organizer.Equals(a.Email, StringComparison.OrdinalIgnoreCase))
            {
                s.Add(Note(L("Response: ", "الرد: ") + item.Response));
                foreach (var (code, text) in Responses())
                {
                    var btn = Outline(text, async () => await Dialogs.GuardAsync(s, async () =>
                    {
                        if (prefs.Offline || !a.Enabled)
                            throw new UserProblem(L("Connect to reply.", "اتصل لإرسال الرد."));
                        if (!Dialogs.Confirm(s, text, item.Organizer + "\n" + item.Title, L("Send response", "إرسال الرد")))
                            return;
                        var api = await syncer.Sessions.Get(a, s.Cancelled.Token);
                        await CalendarSync.Reply(api, item, code, s.Cancelled.Token);
                        item.Response = code;
                        vault.Put("event", item.Id, item);
                        CalendarSync.Changed(vault, a.Id);
                        s.Close();
                        Toast(L("Response submitted", "تم إرسال الرد"));
                    }));
                    buttons.Children.Add(btn.Space(0, 0, 6, 4));
                }
            }
            if (item.SeriesInstance)
                s.Add(Note(L("Use the provider to change the entire series.", "استخدم المزوّد لتعديل السلسلة كاملة.")));
            else if (item.Owner && item.Revision == "")
                s.Add(Note(L("Sync the calendar before editing.", "قم بمزامنة التقويم قبل التعديل.")));
        }
        buttons.Children.Add(Outline(L("Save .ics", "حفظ ‎.ics"), () => ExportEvent(s, item), "\uE74E"));
        s.Add(buttons);
        s.ShowDialog();
    }
    static void ExportEvent(Window owner, AgendaItem item)
    {
        var dlg = new SaveFileDialog { FileName = FileSafety.FileName(item.Title, "event") + ".ics", Filter = "iCalendar (*.ics)|*.ics", DefaultExt = ".ics" };
        if (dlg.ShowDialog(owner) == true)
            Dialogs.Guard(owner, () => FileSafety.Download(dlg.FileName, Encoding.UTF8.GetBytes(Schedule.Ics(item))));
    }
    void ImportEvent()
    {
        var pick = new OpenFileDialog { Filter = "iCalendar (*.ics)|*.ics" };
        if (pick.ShowDialog(this) == true)
            Dialogs.Guard(this, () =>
            {
                if (new FileInfo(FileSafety.RequireLocal(pick.FileName)).Length > 1_000_000)
                    throw new FormatException();
                var (item, _) = Schedule.ReadIcs(File.ReadAllText(pick.FileName));
                if (!Dialogs.Confirm(this, L("Add to local calendar?", "إضافة إلى التقويم المحلي؟"), item.Title + "\n" + item.Start.LocalDateTime.ToString("f")))
                    return;
                SaveInvitation(item);
                SetDay(item.Start.LocalDateTime);
            });
    }
    void PrepareMeeting(AgendaItem item, string method, string? status = null, string? accountId = null)
    {
        var a = accounts.FirstOrDefault(a => a.Id == accountId) ?? accounts.FirstOrDefault(a => a.Address == item.Organizer) ?? CurrentAccount;
        if (a == null)
        {
            AccountEditor();
            return;
        }
        bool reply = method == "REPLY";
        var d = new Composition
        {
            Account = a.Id,
            From = a.Address,
            To = reply ? item.Organizer : item.Attendees,
            Subject = (reply ? status + ": " : "") + item.Title,
            Plain = item.Title + "\n" + item.Start.LocalDateTime.ToString("f") + "\n" + item.Place + "\n" + (reply ? status : item.Notes),
            CalendarData = Schedule.Ics(item, method, a.Address, status),
            CalendarMethod = method
        };
        Compose(d);
    }
    static (string Key, string Name)[] Responses() => [("ACCEPTED", L("Accept", "قبول")), ("TENTATIVE", L("Tentative", "مبدئي")), ("DECLINED", L("Decline", "رفض"))];
    void SaveInvitation(AgendaItem item)
    {
        var existing = vault.All<AgendaItem>("event").FirstOrDefault(e => e.Account == Ids.Local && e.Uid == item.Uid && e.Organizer == item.Organizer);
        if (existing != null)
            item = item with
            {
                Id = existing.Id
            };
        vault.Put("event", item.Id, item);
        DrawDay();
    }
    partial void InvitationBar(Window owner, StackPanel top, ParsedMail data)
    {
        if (data.Summary.Folder == Folders.Junk)
            return;
        try
        {
            var (meeting, method) = Schedule.ReadIcs(data.Calendar);
            if (method is "REPLY" or "CANCEL")
                return;
            var actions = new WrapPanel();
            var desc = Txt(meeting.Title + " · " + meeting.Start.LocalDateTime.ToString("f"), 13, "Text", true, true);
            actions.Children.Add(Btn(L("Add to calendar", "إضافة إلى التقويم"), () => { SaveInvitation(meeting); Toast(L("Saved to Calendar", "تم الحفظ في التقويم")); }, CalendarIcon));
            if (method == "REQUEST" && ProviderOptions.AddressValid(meeting.Organizer))
            {
                foreach (var (code, text) in Responses())
                    actions.Children.Add(Btn(text, () =>
                    {
                        if (!Dialogs.Confirm(owner, text, meeting.Title + "\n" + meeting.Organizer + "\n" + L("Open a response draft?", "فتح مسودة رد؟")))
                            return;
                        meeting.Response = code;
                        if (code != "DECLINED")
                            SaveInvitation(meeting);
                        PrepareMeeting(meeting, "REPLY", code, data.Summary.Account);
                    }));
            }
            top.Children.Add(Card(V(desc, actions), 6, 8, "Tint").Space(0, 3, 0, 8));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            top.Children.Add(Note(L("The invitation could not be previewed.", "تعذرت معاينة الدعوة.")));
        }
    }
}
