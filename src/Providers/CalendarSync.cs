using static LockedIn.Network;
using System.Security.Cryptography;

namespace LockedIn;

internal static class CalendarSync
{
    static string Date(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static string Utc(DateTimeOffset d) => d.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    static string Local(DateTimeOffset d, TimeZoneInfo time) => TimeZoneInfo.ConvertTime(d, time).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    static string EventId(string id, string remote) => "c" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + "\n" + remote)));
    static DateTimeOffset DecodeTime(JsonElement e, bool allDay)
    {
        var date = e.Str("date");
        var stamp = e.Str("dateTime");
        if (date.Length > 0)
            return Schedule.At(DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeZoneInfo.Local);
        if (allDay && stamp.Length >= 10)
            return Schedule.At(DateTime.ParseExact(stamp[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeZoneInfo.Local);
        if (string.IsNullOrWhiteSpace(stamp))
            throw new FormatException();
        if (stamp.EndsWith('Z') || Regex.IsMatch(stamp, @"[-+]\d\d:\d\d$"))
            return DateTimeOffset.Parse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return Schedule.At(DateTime.Parse(stamp, CultureInfo.InvariantCulture), Schedule.Zone(e.Str("timeZone")));
    }
    internal static AgendaItem? Decode(Account a, JsonElement row)
    {
        bool google = a.Provider == Provider.Google;
        string key = row.Str("id");
        if (key.Length == 0 || row.Bool("isCancelled") || row.Str("status") == "cancelled")
            return null;
        var start = row.Obj("start");
        var end = row.Obj("end");
        bool allDay = row.Bool("isAllDay") || start.Str("date") != "";
        var org = row.Obj("organizer");
        var organizer = google ? org.Str("email") : org.Obj("emailAddress").Str("address");
        string notes = google ? row.Str("description") : row.Str("bodyPreview");
        var attendees = row.Arr("attendees").Select(p => google ? p.Str("email") : p.Obj("emailAddress").Str("address")).Where(ProviderOptions.AddressValid);
        string zone = google ? start.Str("timeZone") : row.Str("originalStartTimeZone");
        int alert = 15;
        if (google)
        {
            var reminders = row.Obj("reminders");
            if (!reminders.Bool("useDefault"))
            {
                if (!int.TryParse(reminders.Arr("overrides").FirstOrDefault().Str("minutes"), out alert))
                    alert = -1;
            }
        }
        else if (!row.Bool("isReminderOn") || !int.TryParse(row.Str("reminderMinutesBeforeStart"), out alert))
            alert = -1;
        return new AgendaItem
        {
            Id = EventId(a.Id, key),
            Account = a.Id,
            Calendar = a.Id,
            Remote = key,
            Uid = row.Str(google ? "iCalUID" : "iCalUId"),
            Title = Clean(row.Str(google ? "summary" : "subject"), 400),
            Place = Clean(google ? row.Str("location") : row.Obj("location").Str("displayName"), 800),
            Notes = notes[..Math.Min(16000, notes.Length)],
            Organizer = organizer,
            Attendees = string.Join(", ", attendees),
            Meeting = google ? row.Str("hangoutLink") : row.Obj("onlineMeeting").Str("joinUrl"),
            Teams = row.Str("onlineMeetingProvider") == "teamsForBusiness",
            AllDay = allDay,
            Owner = google ? org.Bool("self") : row.Bool("isOrganizer"),
            Revision = row.Str(google ? "etag" : "@odata.etag"),
            SeriesInstance = google ? row.Str("recurringEventId") != "" : row.Str("type") is "occurrence" or "exception",
            Zone = allDay ? TimeZoneInfo.Local.Id : Schedule.Zone(zone).Id,
            Start = DecodeTime(start, allDay),
            End = DecodeTime(end, allDay),
            AlertMinutes = Math.Clamp(alert, -1, 10080),
            Response = google ? row.Arr("attendees").FirstOrDefault(x => x.Bool("self")).Str("responseStatus") : row.Obj("responseStatus").Str("response")
        };
    }
    public static async Task Pull(Vault db, ApiClient api, CancellationToken ct, bool force = false)
    {
        var a = api.Account;
        if (!a.SyncCalendar || !force && long.TryParse(db.Cursor(a.Id, "agenda"), out long prior) && prior > Now - 600)
            return;
        var changeAtStart = db.Cursor(a.Id, "calendarRevision");
        DateTimeOffset from = DateTimeOffset.Now.AddDays(-90), to = DateTimeOffset.Now.AddDays(365);
        var google = a.Provider == Provider.Google;
        var start = Escape(Utc(from));
        var end = Escape(Utc(to));
        var baseUrl = api.CalendarRoot + (google ?
            $"events?singleEvents=true&maxResults=250&orderBy=startTime&timeMin={start}&timeMax={end}" :
            $"calendarView?startDateTime={start}&endDateTime={end}&$top=200&$select=id,subject,location,bodyPreview,start,end,originalStartTimeZone,isAllDay,iCalUId,organizer,attendees,onlineMeeting,onlineMeetingProvider,isCancelled,isReminderOn,reminderMinutesBeforeStart,responseStatus,isOrganizer,type");
        string url = baseUrl;
        var records = new Dictionary<string, AgendaItem>();
        for (int page = 0; page < 150 && url != ""; page++)
        {
            var response = await api.Json(url, ct);
            var key = google ? "items" : "value";
            if (response.Obj(key).ValueKind != JsonValueKind.Array)
                throw new FormatException();
            foreach (var row in response.Arr(key))
            {
                var item = Decode(a, row);
                if (item != null)
                    records[item.Id] = item;
            }
            if (google)
            {
                string next = response.Str("nextPageToken");
                url = next.Length == 0 ? "" : baseUrl + "&pageToken=" + Escape(next);
            }
            else
                url = response.Str("@odata.nextLink");
        }
        if (url.Length != 0)
            throw new UserProblem(L("Calendar window is too large. The last complete copy was retained.", "النطاق كبير جدًا. تم الاحتفاظ بآخر نسخة كاملة."));
        ct.ThrowIfCancellationRequested();
        db.Atomic(() =>
        {
            if (!db.HasAccount(a.Id) || db.Cursor(a.Id, "calendarRevision") != changeAtStart)
                return;
            foreach (var old in db.All<AgendaItem>("event").Where(x => x.Account == a.Id && x.Remote.Length > 0))
            {
                if (records.TryGetValue(old.Id, out var item))
                {
                    if (item.Start == old.Start && item.AlertMinutes == old.AlertMinutes)
                        item.Alerted = old.Alerted;
                }
                else if (old.Start < to && old.End > from)
                    db.Remove("event", old.Id);
            }
            foreach (var item in records.Values)
                db.Put("event", item.Id, item);
            db.Cursor(a.Id, "agenda", Now.ToString(CultureInfo.InvariantCulture));
        });
    }
    public static async Task<bool> TeamsSupported(ApiClient api, CancellationToken ct)
    {
        if (api.Account.Provider != Provider.Microsoft)
            return false;
        var calendar = await api.Json(api.CalendarRoot + "calendar?$select=allowedOnlineMeetingProviders", ct);
        return calendar.Arr("allowedOnlineMeetingProviders").Any(x => x.GetString() == "teamsForBusiness");
    }
    internal static object Recurrence(AgendaItem e)
    {
        var wall = TimeZoneInfo.ConvertTime(e.Start, Schedule.Zone(e.Zone));
        string kind = e.Repeat switch
        {
            Repeat.Daily => "daily",
            Repeat.Monthly => "absoluteMonthly",
            Repeat.Yearly => "absoluteYearly",
            _ => "weekly"
        };
        var pattern = new Dictionary<string, object> { { "type", kind }, { "interval", 1 } };
        if (kind == "weekly")
        {
            pattern["firstDayOfWeek"] = "monday";
            pattern["daysOfWeek"] = e.Repeat == Repeat.Weekdays ? new[] { "monday", "tuesday", "wednesday", "thursday", "friday" } : new[] { wall.DayOfWeek.ToString().ToLowerInvariant() };
        }
        if (e.Repeat is Repeat.Monthly or Repeat.Yearly)
            pattern["dayOfMonth"] = wall.Day;
        if (e.Repeat == Repeat.Yearly)
            pattern["month"] = wall.Month;
        var range = new Dictionary<string, object> { { "type", e.Until == null ? "noEnd" : "endDate" }, { "startDate", Date(wall.Date) } };
        if (e.Until != null)
            range["endDate"] = Date(e.Until.Value);
        return new
        {
            pattern,
            range
        };
    }
    internal static Dictionary<string, object> Payload(AgendaItem e, bool google)
    {
        var zone = Schedule.Zone(e.Zone);
        string[] guests = MailCodec.Recipients(e.Attendees).Mailboxes.Select(a => a.Address).ToArray();
        object Stamp(DateTimeOffset time)
        {
            if (google)
                return e.AllDay ? new
                {
                    date = Date(TimeZoneInfo.ConvertTime(time, zone).Date)
                } :
                new
                {
                    dateTime = TimeZoneInfo.ConvertTime(time, zone).ToString("o", CultureInfo.InvariantCulture),
                    timeZone = Schedule.Iana(zone.Id)
                };
            return new
            {
                dateTime = Local(time, zone),
                timeZone = Schedule.Windows(zone.Id)
            };
        }
        var payload = new Dictionary<string, object>
        {
            [google ? "summary" : "subject"] = e.Title,
            ["start"] = Stamp(e.Start),
            ["end"] = Stamp(e.End)
        };
        if (google)
        {
            payload["description"] = e.Notes;
            payload["location"] = e.Place;
            payload["attendees"] = guests.Select(email => new { email }).ToArray();
            payload["reminders"] = new
            {
                useDefault = false,
                overrides = e.AlertMinutes < 0 ? Array.Empty<object>() : new object[] { new { method = "popup", minutes = e.AlertMinutes } }
            };
            if (e.Repeat != Repeat.None)
                payload["recurrence"] = new[] { "RRULE:" + Schedule.Rule(e) };
        }
        else
        {
            payload["body"] = new
            {
                contentType = "text",
                content = e.Notes
            };
            payload["location"] = new
            {
                displayName = e.Place
            };
            payload["isAllDay"] = e.AllDay;
            payload["isReminderOn"] = e.AlertMinutes >= 0;
            if (e.AlertMinutes >= 0)
                payload["reminderMinutesBeforeStart"] = e.AlertMinutes;
            if (e.Teams && e.Remote.Length == 0)
            {
                payload["isOnlineMeeting"] = true;
                payload["onlineMeetingProvider"] = "teamsForBusiness";
            }
            payload["attendees"] = guests.Select(address => new { emailAddress = new { address }, type = "required" }).ToList();
            if (e.Repeat != Repeat.None)
                payload["recurrence"] = Recurrence(e);
            if (e.Remote == "")
                payload["transactionId"] = e.Id;
        }
        return payload;
    }
    public static async Task Create(Vault db, ApiClient api, AgendaItem e, CancellationToken ct)
    {
        var google = api.Account.Provider == Provider.Google;
        if (e.Teams && !await TeamsSupported(api, ct))
            throw new UserProblem(L("Teams meetings are unavailable on this calendar.", "اجتماعات Teams غير متاحة لهذا التقويم."));
        string url = api.CalendarRoot + "events" + (google && e.Attendees != "" ? "?sendUpdates=all" : "");
        var record = await api.Json(url, ct, HttpMethod.Post, Payload(e, google));
        string remote = record.Str("id");
        if (remote == "")
            throw new FormatException();
        var saved = e with
        {
            Id = EventId(e.Account, remote),
            Remote = remote,
            Meeting = google ? record.Str("hangoutLink") : record.Obj("onlineMeeting").Str("joinUrl")
        };
        saved.Owner = true;
        saved.Organizer = api.Account.Email;
        saved.Revision = record.Str(google ? "etag" : "@odata.etag");
        db.Atomic(() =>
        {
            if (e.Repeat == Repeat.None)
                db.Put("event", saved.Id, saved);
            Changed(db, e.Account);
        });
    }
    public static void Changed(Vault db, string account)
    {
        db.Cursor(account, "calendarRevision", Ids.New());
        db.Cursor(account, "agenda", "");
    }
    public static bool Editable(Account a, AgendaItem item) => a.Enabled && a.SyncCalendar && a.Id == item.Account && item.Owner &&
        item.Remote.Length > 0 && item.Revision != "" && item.Repeat == Repeat.None;
    // Only modify the fields the user changed. In particular, a Graph bodyPreview
    // is incomplete and must never replace a meeting's full HTML or join metadata.
    public static async Task ChangeEvent(Vault db, ApiClient api, AgendaItem original, AgendaItem? edit, CancellationToken ct)
    {
        if (!Editable(api.Account, original) || edit != null && (edit.Id != original.Id || edit.Remote != original.Remote || edit.Account != original.Account))
            throw new UserProblem(L("Sync to get the latest editable event.", "زامن للحصول على الحدث القابل للتحرير."));
        bool google = api.Account.Provider == Provider.Google;
        string url = api.CalendarRoot + "events/" + Escape(original.Remote) + (google ? "?sendUpdates=all" : "");
        try
        {
            if (edit == null)
            {
                await api.Request(url, ct, HttpMethod.Delete, match: original.Revision);
            }
            else
            {
                var patch = new Dictionary<string, object>();
                var fields = Payload(edit, google);
                void Add(string key) => patch[key] = fields[key];
                if (edit.Title != original.Title)
                    Add(google ? "summary" : "subject");
                if (edit.Place != original.Place)
                    Add("location");
                if (edit.Start != original.Start || edit.End != original.End || edit.AllDay != original.AllDay ||
                    Schedule.Windows(edit.Zone) != Schedule.Windows(original.Zone))
                {
                    Add("start");
                    Add("end");
                    if (!google)
                        Add("isAllDay");
                }
                if (edit.AlertMinutes != original.AlertMinutes)
                {
                    if (google)
                        Add("reminders");
                    else
                    {
                        Add("isReminderOn");
                        if (edit.AlertMinutes >= 0)
                            Add("reminderMinutesBeforeStart");
                    }
                }
                if (patch.Count == 0)
                    return;
                var result = await api.Json(url, ct, HttpMethod.Patch, patch, match: original.Revision);
                edit.Revision = result.Str(google ? "etag" : "@odata.etag");
                edit.Attendees = original.Attendees;
                edit.Notes = original.Notes;
                edit.Teams = original.Teams;
            }
            db.Atomic(() =>
            {
                if (edit == null)
                    db.Remove("event", original.Id);
                else
                    db.Put("event", edit.Id, edit);
                Changed(db, original.Account);
            });
        }
        catch (ProviderFailure ex) when (ex.Status is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
        {
            Changed(db, original.Account);
            throw;
        }
    }
    public static async Task Reply(ApiClient api, AgendaItem e, string response, CancellationToken ct)
    {
        string basePath = api.CalendarRoot + "events/" + Escape(e.Remote);
        if (api.Account.Provider == Provider.Microsoft)
        {
            string action = response switch
            {
                "ACCEPTED" => "accept",
                "TENTATIVE" => "tentativelyAccept",
                _ => "decline"
            };
            await api.Json(basePath + "/" + action, ct, HttpMethod.Post, new
            {
                sendResponse = true
            });
        }
        else
        {
            string status = response.ToLowerInvariant();
            await api.Json(basePath + "?sendUpdates=all", ct, HttpMethod.Patch, new
            {
                attendeesOmitted = true,
                attendees = new[] { new { email = api.Account.Email, responseStatus = status } }
            });
        }
    }
    public static async Task Vacation(ApiClient api, bool enabled, string text, CancellationToken ct)
    {
        if (!api.Account.VacationPermission)
            throw new UserProblem(L("Reconnect and allow automatic replies first.", "أعد الاتصال واسمح بالردود التلقائية أولاً."));
        if (api.Account.Provider == Provider.Google)
            await api.Json(api.MailRoot + "settings/vacation", ct, HttpMethod.Put, new
            {
                enableAutoReply = enabled,
                responseBodyPlainText = text,
                restrictToContacts = true,
                restrictToDomain = false
            });
        else
            await api.Json(api.MailRoot + "mailboxSettings", ct, HttpMethod.Patch, new
            {
                automaticRepliesSetting = new
                {
                    status = enabled ? "alwaysEnabled" : "disabled",
                    externalAudience = "contactsOnly",
                    internalReplyMessage = WebUtility.HtmlEncode(text).Replace("\n", "<br>"),
                    externalReplyMessage = WebUtility.HtmlEncode(text).Replace("\n", "<br>")
                }
            });
    }
}
