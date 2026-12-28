using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using ICalendar = Ical.Net.Calendar;

namespace LockedIn;

public record Occurrence(AgendaItem Item, DateTimeOffset Start, DateTimeOffset End)
{
    public string Time => Item.AllDay ? L("All day", "طوال اليوم") : Start.LocalDateTime.ToString("t");
    public string Display => Time + "  " + Item.Title;
    public bool On(DateTime date) => Start.LocalDateTime < date.Date.AddDays(1) && End.LocalDateTime > date.Date;
}
public static class Schedule
{
    public static TimeZoneInfo Zone(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Local;
    }
    public static string Iana(string id) => TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var result) ? result : id == "UTC" ? "Etc/UTC" : id;
    public static string Windows(string id) => TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var result) ? result : id;
    public static DateTimeOffset At(DateTime wall, TimeZoneInfo zone)
    {
        var dt = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(dt))
            throw new UserProblem(L("That local time does not exist due to a daylight saving change.", "الوقت المحلي غير موجود بسبب التوقيت الصيفي."));
        return new DateTimeOffset(dt, zone.GetUtcOffset(dt));
    }
    public static bool Matches(DateTime anchor, DateTime test, Repeat repeat)
    {
        var day = (test.Date - anchor.Date).Days;
        if (day < 0)
            return false;
        return repeat switch
        {
            Repeat.None => day == 0,
            Repeat.Daily => true,
            Repeat.Weekly => day % 7 == 0,
            Repeat.Weekdays => test.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            Repeat.Monthly => test.Day == anchor.Day,
            Repeat.Yearly => test.Day == anchor.Day && test.Month == anchor.Month,
            _ => false
        };
    }
    public static IEnumerable<Occurrence> InRange(AgendaItem item, DateTime from, DateTime to)
    {
        if (item.End <= item.Start || to <= from)
            yield break;
        var period = item.End - item.Start;
        var zone = Zone(item.Zone);
        if (item.Repeat == Repeat.None)
        {
            if (item.Start.LocalDateTime < to && item.End.LocalDateTime > from)
                yield return new(item, item.Start, item.End);
            yield break;
        }
        // Iterate only the visible dates, retaining the event's local wall time across offset changes.
        var start = TimeZoneInfo.ConvertTime(item.Start, zone).DateTime;
        var first = from.Date.AddDays(-Math.Min(368, Math.Ceiling(period.TotalDays) + 2));
        if (first < start.Date)
            first = start.Date;
        var last = to.Date.AddDays(2);
        if (item.Until is DateTime until && until.Date < last)
            last = until.Date;
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (!Matches(start, day, item.Repeat))
                continue;
            var wall = DateTime.SpecifyKind(day + start.TimeOfDay, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall))
                continue;
            var value = At(wall, zone);
            var end = item.AllDay ? At(day.AddDays(Math.Max(1, Math.Round(period.TotalDays))), zone) : value + period;
            if (value.LocalDateTime < to && end.LocalDateTime > from)
                yield return new(item, value, end);
        }
    }
    public static DateTime Next(DateTime date, Repeat repeat)
    {
        if (repeat == Repeat.None)
            return date;
        for (int i = 1; i <= 1462; i++)
        if (Matches(date, date.AddDays(i), repeat))
            return date.AddDays(i);
        throw new FormatException();
    }
    public static Todo Complete(Todo t)
    {
        if (!t.Done && t.Repeat != Repeat.None)
            return t with
            {
                Due = Next(t.Due ?? DateTime.Today, t.Repeat),
                Done = false,
                MyDay = null,
                Reminder = 0
            };
        return t with
        {
            Done = !t.Done,
            Reminder = 0
        };
    }
    public static string Rule(AgendaItem e)
    {
        var rule = e.Repeat switch
        {
            Repeat.Daily => "FREQ=DAILY",
            Repeat.Weekly => "FREQ=WEEKLY",
            Repeat.Weekdays => "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR",
            Repeat.Monthly => "FREQ=MONTHLY",
            Repeat.Yearly => "FREQ=YEARLY",
            _ => ""
        };
        if (rule != "" && e.Until is DateTime end)
        {
            var until = At(end.Date.AddDays(1).AddSeconds(-1), Zone(e.Zone)).UtcDateTime;
            rule += ";UNTIL=" + (e.AllDay ? end.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : until.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        }
        return rule;
    }
    static CalDateTime Stamp(DateTimeOffset value, AgendaItem e)
    {
        if (e.AllDay)
            return new CalDateTime(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, Zone(e.Zone)).DateTime));
        if (e.Repeat != Repeat.None)
            return new CalDateTime(TimeZoneInfo.ConvertTime(value, Zone(e.Zone)).DateTime, Iana(e.Zone));
        return new CalDateTime(value.UtcDateTime);
    }
    public static string Ics(AgendaItem item, string method = "PUBLISH", string? participant = null, string? reply = null)
    {
        var cal = new ICalendar { ProductId = "-//LockedIn//Calendar//EN", Version = "2.0", Method = method };
        var e = new CalendarEvent
        {
            Uid = item.Uid,
            Summary = item.Title,
            Description = item.Notes,
            Location = item.Place,
            DtStart = Stamp(item.Start, item),
            DtEnd = Stamp(item.End, item),
            DtStamp = CalDateTime.UtcNow,
            Sequence = item.Sequence
        };
        if (ProviderOptions.AddressValid(item.Organizer))
            e.Organizer = new Organizer("mailto:" + item.Organizer);
        if (method == "REPLY" && participant != null && ProviderOptions.AddressValid(participant))
        {
            e.Attendees.Add(new Attendee("mailto:" + participant) { ParticipationStatus = reply ?? "ACCEPTED", Rsvp = false });
        }
        else
        foreach (var who in MailCodec.Recipients(item.Attendees).Mailboxes)
            e.Attendees.Add(new Attendee("mailto:" + who.Address) { Rsvp = method == "REQUEST" });
        if (method == "CANCEL")
            e.Status = "CANCELLED";
        if (item.Repeat != Repeat.None)
            e.RecurrenceRule = new RecurrenceRule(Rule(item));
        cal.Events.Add(e);
        return new CalendarSerializer().SerializeToString(cal) ?? throw new FormatException();
    }
    public static (AgendaItem Item, string Method) ReadIcs(string text)
    {
        if (text.Length > 1_000_000)
            throw new FormatException();
        var cal = ICalendar.Load(text) ?? throw new FormatException();
        var e = cal.Events.FirstOrDefault() ?? throw new FormatException();
        if (e.Start == null || e.Start.Year is < 1901 or > 9900)
            throw new FormatException();
        DateTimeOffset Date(CalDateTime t) => t.IsFloating || !t.HasTime ? At(t.Value, TimeZoneInfo.Local) : new DateTimeOffset(DateTime.SpecifyKind(t.AsUtc, DateTimeKind.Utc));
        var start = Date(e.Start);
        var end = e.End == null ? start.AddMinutes(e.IsAllDay ? 1440 : 60) : Date(e.End);
        string Address(Uri? mail) => mail?.Scheme == "mailto" ? Clean(Uri.UnescapeDataString(mail.OriginalString[7..]).Split('?')[0], 320) : "";
        var item = new AgendaItem
        {
            Title = Clean(e.Summary, 450),
            Uid = Clean(e.Uid ?? Ids.New(), 500),
            Notes = (e.Description ?? "")[..Math.Min(24000, e.Description?.Length ?? 0)],
            Start = start,
            End = end,
            AllDay = e.IsAllDay,
            Zone = Zone(e.Start.TzId).Id,
            Place = Clean(e.Location, 500),
            Sequence = e.Sequence,
            Organizer = Address(e.Organizer?.Value),
            Attendees = string.Join(", ", e.Attendees.Select(x => Address(x.Value)).Where(ProviderOptions.AddressValid).Take(200))
        };
        var rule = e.RecurrenceRule;
        if (rule != null && rule.Interval == 1 && rule.Count == null && rule.ByDay.Count == 0 && rule.ByMonthDay.Count == 0 && rule.BySetPosition.Count == 0)
        {
            item.Repeat = rule.Frequency switch
            {
                FrequencyType.Daily => Repeat.Daily,
                FrequencyType.Weekly => Repeat.Weekly,
                FrequencyType.Monthly => Repeat.Monthly,
                FrequencyType.Yearly => Repeat.Yearly,
                _ => Repeat.None
            };
            if (rule.Until != null)
                item.Until = TimeZoneInfo.ConvertTime(Date(rule.Until), Zone(item.Zone)).Date;
        }
        else if (rule is { Interval: 1, Frequency: FrequencyType.Weekly, Count: null } && rule.ByDay.Select(x => x.DayOfWeek).Order().SequenceEqual(
            new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }))
            item.Repeat = Repeat.Weekdays;
        if (end <= start)
            throw new FormatException();
        return (item, cal.Method?.ToUpperInvariant() ?? "PUBLISH");
    }
}
