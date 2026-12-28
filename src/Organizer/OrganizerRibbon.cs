namespace LockedIn;

public sealed partial class MainWindow
{
    partial void OrganizerNew()
    {
        if (page == Page.Calendar)
            EventEditor(null, NextHour(shownDay));
        else if (page == Page.People)
            EditPerson(new Person(), groupsOnly, true);
        else if (page == Page.Tasks)
            TaskEditor(null);
    }
    partial void OrganizerRibbon(StackPanel band, List<Control> extra)
    {
        double available = WorkspaceWidth - 127;
        void Add(string text, string icon, Action click, bool primary = false)
        {
            var b = Btn(text, click, icon, primary).Space(1, 0, 3, 0);
            b.Measure(new Size(double.PositiveInfinity, 40));
            if (available > b.DesiredSize.Width)
            {
                band.Children.Add(b);
                available -= b.DesiredSize.Width;
            }
            else
                extra.Add(Item(text, click, icon));
        }
        switch (page)
        {
            case Page.Calendar:
                Add(NewEventText, Plus, () => OrganizerNew(), true);
                band.Children.Add(Line(true));
                available -= 14;
                foreach (var mode in new[] { CalendarView.Day, CalendarView.WorkWeek, CalendarView.Week, CalendarView.Month })
                    Add(ViewName(mode), mode switch
                    {
                        CalendarView.Month => CalendarIcon,
                        CalendarView.Day => "\uE8BF",
                        _ => "\uE8C0"
                    }, () => SetDay(shownDay, mode));
                Add(L("Import .ics", "استيراد ‎.ics"), "\uE8B5", ImportEvent);
                Add(L("Sync", "مزامنة"), SyncIcon, () => SyncNow());
                Add(L("Calendar settings", "إعدادات التقويم"), SettingsIcon, () => Settings("calendar"));
                break;
            case Page.People:
                Add(NewPersonText, "\uE8FA", () => EditPerson(new Person(), false, true), true);
                Add(NewGroupText, PeopleIcon, () => EditPerson(new Person(), true, true));
                Add(L("Import CSV", "استيراد CSV"), "\uE8B5", ImportContacts);
                Add(L("Export CSV", "تصدير CSV"), "\uEDE1", ExportContacts);
                Add(L("Contact settings", "إعدادات جهات الاتصال"), SettingsIcon, () => Settings("contacts"));
                break;
            case Page.Tasks:
                Add(NewTaskText, Plus, () => TaskEditor(null), true);
                Add(L("New list", "قائمة جديدة"), "\uE8FD", NewTaskList);
                Add(MyDayText, "\uE706", ToggleDay);
                Add(L("Notifications", "الإشعارات"), "\uE7E7", () => Settings("notifications"));
                break;
        }
    }
}
