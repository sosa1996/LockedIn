using Microsoft.Win32;
using CalendarControl = System.Windows.Controls.Calendar;
using System.Windows.Media;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal DateTime shownDay = DateTime.Today;
    internal string targetCalendar = "Calendar";
    string CalendarName(string key) => key == "Calendar" ? CalendarText : accounts.Any(a => a.Id == key) ? AccountTitle(key) : key;
    IEnumerable<string> CalendarKeys() => prefs.Calendars.Concat(accounts.Where(a => a.SyncCalendar).Select(a => a.Id));
    static string ViewName(CalendarView view) => view switch
    {
        CalendarView.Month => L("Month", "شهر"),
        CalendarView.Day => L("Day", "يوم"),
        CalendarView.Week => L("Week", "أسبوع"),
        _ => L("Work week", "أسبوع العمل")
    };
    internal List<Occurrence> Events(DateTime start, DateTime end, string query = "")
    {
        return vault.All<AgendaItem>("event")
            .Where(item => !prefs.HiddenCalendars.Contains(item.Calendar) &&
                (query.Length == 0 || (item.Title + " " + item.Notes + " " + item.Place + " " + item.Attendees).Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .SelectMany(item => Schedule.InRange(item, start, end)).OrderBy(e => e.Start).ToList();
    }
    void SetDay(DateTime day, CalendarView? view = null)
    {
        shownDay = day.Date;
        if (view != null)
        {
            prefs.CalendarView = view.Value;
            vault.Save(prefs);
        }
        term = "";
        search.Text = "";
        if (page == Page.Calendar)
        {
            BuildCalendar();
            DrawRibbon();
        }
        else
            Navigate(Page.Calendar);
    }
    void AddCalendar()
    {
        var name = Dialogs.Ask(this, L("Add calendar", "إضافة تقويم"), L("Name", "الاسم"), valid: n => n.Length is > 0 and <= 60 && !CalendarKeys().Contains(n, StringComparer.CurrentCultureIgnoreCase));
        if (name == null)
            return;
        prefs.Calendars.Add(name);
        vault.Save(prefs);
        targetCalendar = name;
        DrawPage();
    }
    void ShiftCalendar(int delta)
    {
        SetDay(prefs.CalendarView == CalendarView.Month ? shownDay.AddMonths(delta) : shownDay.AddDays(prefs.CalendarView == CalendarView.Day ? delta : delta * 7));
    }
    DateTime WeekStart(DateTime d, bool workWeek = false)
    {
        int first = !workWeek && prefs.SundayFirst ? 0 : 1;
        return d.Date.AddDays(-((int)d.DayOfWeek + 7 - first) % 7);
    }
    partial void BuildCalendar()
    {
        if (!CalendarKeys().Contains(targetCalendar))
            targetCalendar = "Calendar";
        var host = Cols(prefs.FolderPane && WorkspaceWidth > 860 ? 244 : 0, -2).Space(0, 0, 10, 10);
        var side = V().Space(13, 6, 10, 8);
        var mini = new CalendarControl
        {
            SelectedDate = shownDay,
            DisplayDate = shownDay,
            FirstDayOfWeek = prefs.SundayFirst ? DayOfWeek.Sunday : DayOfWeek.Monday,
            Language = System.Windows.Markup.XmlLanguage.GetLanguage(L("en-US", "ar-EG"))
        };
        mini.SelectedDatesChanged += (_, _) =>
        {
            if (mini.SelectedDate is DateTime d && d.Date != shownDay)
                Dispatcher.InvokeAsync(() => SetDay(d));
        };
        side.Children.Add(new Viewbox { Child = mini, StretchDirection = StretchDirection.Both, MaxHeight = 240, Stretch = Stretch.Uniform });
        side.Children.Add(Btn(L("Add calendar", "إضافة تقويم"), AddCalendar, Plus, false, "AccentText").Space(0, 5, 0, 9));
        side.Children.Add(Line());
        side.Children.Add(Txt(L("My calendars", "تقويماتي"), 14, "Text", true).Space(8, 12, 0, 5));
        foreach (var key in CalendarKeys())
        {
            var b = Tick(CalendarName(key), !prefs.HiddenCalendars.Contains(key), show =>
            {
                if (show)
                {
                    prefs.HiddenCalendars.Remove(key);
                    targetCalendar = key;
                }
                else if (!prefs.HiddenCalendars.Contains(key))
                    prefs.HiddenCalendars.Add(key);
                vault.Save(prefs);
                BuildCalendar();
                DrawDay();
            });
            b.ContextMenu = MenuOf(Item(L("New event", "حدث جديد"), () => EventEditor(null, NextHour(shownDay), key), Plus));
            side.Children.Add(b.Space(8, 2, 0, 1));
        }
        Scroll(side).Pos(host).ShowIf(host.ColumnDefinitions[0].Width.Value > 0);
        var main = Rows(57, 1, -2);
        var title = Cols(-1, -1, -1, -2, -1).Space(14, 7, 13, 7);
        Outline(L("Today", "اليوم"), () => SetDay(DateTime.Today), "\uE8D1").Pos(title);
        IB(Arabic ? Arrow : "\uE76B", L("Previous", "السابق"), () => ShiftCalendar(-1), 14, 31).Space(10, 0, 0, 0).Pos(title, 1);
        IB(Arabic ? "\uE76B" : Arrow, L("Next", "التالي"), () => ShiftCalendar(1), 14, 31).Pos(title, 2);
        string label = term != "" ? L("Calendar search", "بحث في التقويم") : prefs.CalendarView switch
        {
            CalendarView.Day => shownDay.ToString("D"),
            CalendarView.Month => shownDay.ToString("MMMM yyyy"),
            _ => shownDay.ToString("MMMM yyyy")
        };
        Txt(label, 20, "Text", true).Space(12, 0, 7, 0).Pos(title, 3);
        var modes = Choice(Enum.GetValues<CalendarView>().Select(ViewName), (int)prefs.CalendarView, i => SetDay(shownDay, (CalendarView)i));
        modes.Width = 132;
        modes.Named(L("Calendar view", "عرض التقويم")).Pos(title, 4);
        title.Pos(main);
        Line().Pos(main, 0, 1);
        UIElement body;
        if (term != "")
        {
            var results = V().Space(15, 7, 15, 7);
            var found = Events(DateTime.Today.AddYears(-1), DateTime.Today.AddYears(2), term);
            results.Children.Add(Note(L("From one year ago to two years ahead", "من العام الماضي وحتى عامين قادمين")));
            foreach (var e in found.Take(400))
                results.Children.Add(EventRow(e, true));
            if (found.Count == 0)
                results.Children.Add(Note(L("No events found.", "لم يتم العثور على أحداث.")));
            body = Scroll(results);
        }
        else
            body = prefs.CalendarView == CalendarView.Month ? Month() : Week();
        body.Pos(main, 0, 2);
        Card(main).Space(6, 0, 0, 0).Pos(host, 1);
        work.Child = host;
    }
    static DateTime NextHour(DateTime day) => day.Date == DateTime.Today ?
        DateTime.Today.AddHours(DateTime.Now.Hour + 1) : day.Date.AddHours(9);
    internal Grid Month()
    {
        var first = new DateTime(shownDay.Year, shownDay.Month, 1);
        var start = WeekStart(first);
        int weekCount = Math.Max(5, (int)Math.Ceiling((first.AddMonths(1) - start).TotalDays / 7));
        var grid = Cols(-2, -2, -2, -2, -2, -2, -2);
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        for (int r = 0; r < weekCount; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = Units(-2) });
        var events = Events(start, start.AddDays(weekCount * 7), term);
        for (int col = 0; col < 7; col++)
        {
            var header = Txt(start.AddDays(col).ToString("ddd"), 13, "Muted", true);
            header.HorizontalAlignment = HorizontalAlignment.Center;
            header.Pos(grid, col);
        }
        int lines = Math.Clamp((int)(((ActualHeight > 0 ? ActualHeight : Height) - 236) / weekCount - 31) / 23, 1, 4);
        for (int i = 0; i < weekCount * 7; i++)
        {
            var day = start.AddDays(i);
            bool today = day == DateTime.Today, active = day == shownDay, otherMonth = day.Month != shownDay.Month;
            var cell = Rows(29, -2);
            var panel = new Border
            {
                BorderBrush = active ? B("AccentText") : B("Stroke"),
                BorderThickness = active ? new Thickness(1.5) : new Thickness(0, 1, i % 7 == 6 ? 0 : 1, 0),
                Background = active ? B("Tint") : otherMonth ? B("Canvas") : B("Surface"),
                Child = cell,
                ClipToBounds = true
            };
            panel.Pos(grid, i % 7, 1 + i / 7);
            var dayButton = Btn(day.Day.ToString(), () => SetDay(day, CalendarView.Day));
            dayButton.Padding = new Thickness(2, 0, 2, 0);
            dayButton.MinHeight = 23;
            dayButton.MinWidth = 25;
            dayButton.Height = 25;
            dayButton.HorizontalAlignment = HorizontalAlignment.Left;
            dayButton.Hint(day.ToString("D")).Space(4, 2, 0, 2).Pos(cell);
            if (today)
            {
                dayButton.Foreground = Brushes.White;
                dayButton.Background = B("Brand");
            }
            else
                dayButton.Foreground = otherMonth ? B("Inactive") : B("Text");
            var plus = IB(Plus, L("New event", "حدث جديد"), () => EventEditor(null, NextHour(day)), 12, 24, "Muted");
            plus.MinHeight = 21;
            plus.Height = 22;
            plus.Opacity = 0;
            plus.HorizontalAlignment = HorizontalAlignment.Right;
            plus.Space(0, 1, 4, 1).Pos(cell);
            panel.MouseEnter += (_, _) => plus.Opacity = 1;
            panel.MouseLeave += (_, _) => plus.Opacity = 0;
            panel.MouseLeftButtonUp += (_, e) => { if (!e.Handled) EventEditor(null, NextHour(day)); };
            var stack = V().Space(3, 0, 3, 1).Pos(cell, 0, 1);
            var matching = events.Where(x => x.On(day)).OrderByDescending(x => x.Item.AllDay).ToList();
            var displayed = matching.Count > lines ? lines - 1 : lines;
            foreach (var entry in matching.Take(displayed))
            {
                var b = Btn("", () => ViewEvent(entry));
                b.Content = Txt(entry.Item.AllDay ? entry.Item.Title : entry.Display, 12, "AccentText", entry.Item.AllDay);
                b.Padding = new Thickness(5, 0, 4, 0);
                b.MinHeight = 20;
                b.Height = 21;
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.Background = B("Selected");
                b.Hint(entry.Display + " · " + CalendarName(entry.Item.Calendar));
                stack.Children.Add(b.Space(0, 0, 0, 2));
            }
            if (matching.Count > displayed)
            {
                var count = matching.Count - displayed;
                var b = Btn(L($"+{count} more", $"+{count} أخرى"), () => SetDay(day, CalendarView.Day));
                b.MinHeight = 19;
                b.Padding = new Thickness(3, 0, 3, 0);
                stack.Children.Add(b);
            }
        }
        return grid;
    }
    Grid Week()
    {
        var mode = prefs.CalendarView;
        int days = mode == CalendarView.Day ? 1 : mode == CalendarView.WorkWeek ? 5 : 7;
        DateTime start = days == 1 ? shownDay : WeekStart(shownDay, days == 5);
        var dates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToArray();
        var events = Events(start, start.AddDays(days));
        var host = Rows(-1, -2);
        var widths = Enumerable.Repeat(-2d, days).Prepend(71d).ToArray();
        var header = Cols(widths);
        header.Pos(host);
        var table = Cols(widths);
        const int hour = 58;
        table.Height = hour * 24;
        var time = Rows(Enumerable.Repeat((double)hour, 24).ToArray());
        time.Pos(table);
        for (int h = 0; h < 24; h++)
        {
            var t = Txt(DateTime.Today.AddHours(h).ToString("t"), 11, "Muted");
            t.HorizontalAlignment = HorizontalAlignment.Right;
            t.VerticalAlignment = VerticalAlignment.Top;
            t.Space(0, 1, 7, 0).Pos(time, 0, h);
        }
        for (int index = 0; index < days; index++)
        {
            var day = dates[index];
            var stack = V().Space(3, 3, 3, 4).Pos(header, index + 1);
            var label = Btn(day.ToString("ddd d"), () => SetDay(day, CalendarView.Day));
            if (day == DateTime.Today)
            {
                label.Foreground = B("AccentText");
                label.Background = B("Tint");
            }
            stack.Children.Add(label);
            var dayEvents = events.Where(e => e.On(day)).ToList();
            foreach (var e in dayEvents.Where(e => e.Item.AllDay).Take(3))
                stack.Children.Add(Btn(e.Item.Title, () => ViewEvent(e)).Hint(e.Item.Title));
            var column = Rows(Enumerable.Repeat((double)hour, 24).ToArray());
            column.Pos(table, index + 1);
            for (int h = 0; h < 24; h++)
            {
                var date = day.AddHours(h);
                var cell = new Border { Background = h >= 8 && h < 18 ? B("Surface") : B("Canvas"), BorderBrush = B("Stroke"), BorderThickness = new Thickness(1, 1, 0, 0), Cursor = Cursors.Hand };
                cell.MouseLeftButtonUp += (_, _) => EventEditor(null, date);
                cell.MouseEnter += (_, _) => cell.Background = B("Tint");
                int z = h;
                cell.MouseLeave += (_, _) => cell.Background = z >= 8 && z < 18 ? B("Surface") : B("Canvas");
                cell.Hint(L("New event at ", "حدث جديد في ") + date.ToString("t")).Pos(column, 0, h);
            }
            var timed = dayEvents.Where(e => !e.Item.AllDay).ToList();
            var overlay = new Grid { ClipToBounds = true };
            overlay.Pos(table, index + 1);
            var lanes = new List<DateTime>();
            var buttons = new List<(Button B, int Lane)>();
            foreach (var occ in timed)
            {
                var s = occ.Start.LocalDateTime;
                var end = occ.End.LocalDateTime;
                int lane = lanes.FindIndex(t => t <= s);
                if (lane < 0)
                {
                    lane = lanes.Count;
                    lanes.Add(end);
                }
                else
                    lanes[lane] = end;
                double y = Math.Max(0, (s - day).TotalHours) * hour;
                double height = Math.Min(24 * hour - y, Math.Max(21, Math.Min(24, (end - day).TotalHours) * hour - y));
                var b = Btn("", () => ViewEvent(occ));
                b.MinHeight = 0;
                b.Height = Math.Max(1, height - 2);
                b.Background = B("Selected");
                b.BorderBrush = B("AccentText");
                b.BorderThickness = new Thickness(3, 0, 0, 0);
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.VerticalContentAlignment = VerticalAlignment.Top;
                b.Content = Txt(occ.Display, 12, "AccentText", true, true);
                b.Padding = new Thickness(4, 1, 2, 0);
                b.VerticalAlignment = VerticalAlignment.Top;
                b.Margin = new Thickness(1, y + 1, 2, 0);
                b.Hint(occ.Display);
                buttons.Add((b, lane));
            }
            foreach (var lane in lanes)
                overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = Units(-2) });
            foreach (var entry in buttons)
                entry.B.Pos(overlay, entry.Lane);
            if (day == DateTime.Today)
                new Border
                {
                    Height = 2,
                    Background = B("Danger"),
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                    Margin = new Thickness(0, DateTime.Now.TimeOfDay.TotalHours * hour, 0, 0)
                }.Pos(overlay, 0, 0, Math.Max(1, lanes.Count));
        }
        var timeline = Scroll(table);
        timeline.Pos(host, 0, 1);
        timeline.Loaded += (_, _) => timeline.ScrollToVerticalOffset(hour * 7.5);
        return host;
    }
    Button EventRow(Occurrence entry, bool date = false)
    {
        var row = Cols(5, -2);
        new Border { CornerRadius = new CornerRadius(2), Background = B("Brand") }.Pos(row);
        var main = V(Txt(entry.Item.Title, 14, "Text", true, true),
            Txt((date ? entry.Start.LocalDateTime.ToString("d") + " · " : "") + entry.Time + (entry.Item.Place != "" ? "  ·  " + entry.Item.Place : ""), 12, "Muted", false, true)).Space(10, 1, 1, 1);
        main.Pos(row, 1);
        return new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(5, 7, 5, 7) }
            .Hint(entry.Display).WithClick(() => ViewEvent(entry));
    }
}
internal static class ControlActions
{
    public static Button WithClick(this Button b, Action action)
    {
        b.Click += (_, _) => action();
        return b;
    }
}
