using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LockedIn;
using Page = LockedIn.Page;
namespace LockedIn.Tests;

internal static partial class Program
{
    static partial void OrganizerTests()
    {
        var pacific = Schedule.Zone("Pacific Standard Time");
        var start = Schedule.At(new DateTime(2026, 3, 7, 9, 0, 0), pacific);
        var e = new AgendaItem
        {
            Zone = pacific.Id,
            Title = "Planning · التخطيط",
            Start = start,
            End = start.AddHours(1),
            Repeat = Repeat.Daily,
            Until = new DateTime(2026, 3, 9),
            Organizer = "organizer@example.invalid",
            Attendees = "person@example.invalid",
            Place = "Meeting room"
        };
        var events = Schedule.InRange(e, new DateTime(2026, 3, 6), new DateTime(2026, 3, 11)).ToArray();
        Check(events.Length == 3 && events[1].Start.Hour == 9 && (events[1].Start - events[0].Start).TotalHours == 23, "daily recurrence keeps wall time at daylight saving boundary");
        Check(Throws<UserProblem>(() => Schedule.At(new DateTime(2026, 3, 8, 2, 30, 0), pacific)), "invalid spring-forward time rejected");
        Check(Schedule.Next(new DateTime(2026, 1, 31), Repeat.Monthly) == new DateTime(2026, 3, 31) && Schedule.Next(new DateTime(2024, 2, 29), Repeat.Yearly) == new DateTime(2028, 2, 29), "monthly and leap-day recurrence");
        var task = Schedule.Complete(new Todo { Title = "Payroll", Repeat = Repeat.Weekdays, Due = new DateTime(2026, 12, 25) });
        Check(!task.Done && task.Due == new DateTime(2026, 12, 28) && Schedule.Complete(task with
        {
            Repeat = Repeat.None
        }).Done, "recurring task advances from Friday to Monday and ordinary task completes");
        var data = Schedule.Ics(e, "REQUEST");
        var (decoded, method) = Schedule.ReadIcs(data);
        Check(method == "REQUEST" && decoded.Title == e.Title && decoded.Organizer == e.Organizer && decoded.Attendees == e.Attendees && decoded.Start == e.Start && decoded.Repeat == Repeat.Daily, "iCalendar invitation serialization, UTC conversion and basic recurrence");
        var reply = Schedule.Ics(e, "REPLY", e.Attendees, "TENTATIVE");
        Check(reply.Contains("PARTSTAT=TENTATIVE") && Schedule.ReadIcs(reply).Method == "REPLY", "iCalendar meeting response");
        var group = new Person { Name = "Finance", Members = ["sara@example.invalid", "val@example.invalid"] };
        Check(MailCodec.Recipients(MainWindow.PersonAddresses(group)).Count == 2, "contact group expands to individual email addresses");
        string csv = Path.Combine(Root, "contacts.csv");
        var contact = new Person { Name = "نور, علي", Email = "nour@example.invalid", Organization = "=1+1", Phone = "+971", Notes = "One\r\n\"Two\"" };
        var csvBytes = ContactCsv.Export([contact, group, contact, new Person { Email = "bad" }]);
        FileSafety.Download(csv, csvBytes);
        var imported = ContactCsv.Read(csv, []);
        Check(imported.Contacts.Count == 2 && imported.Invalid == 1 && imported.Duplicate == 1 && imported.Contacts[1].Members.SequenceEqual(group.Members),
            "contact CSV keeps lists, rejects malformed addresses and deduplicates");
        Check(imported.Contacts[0].Name == contact.Name && imported.Contacts[0].Notes == contact.Notes && imported.Contacts[0].Phone == contact.Phone &&
            File.ReadAllText(csv).Contains("'=1+1"), "Arabic CSV quoting, multiline notes and spreadsheet formula protection");
        File.WriteAllText(csv, "Given Name,Family Name,E-mail 1 - Value\r\nA,B,ab@example.invalid\r\n");
        Check(ContactCsv.Read(csv, []).Contacts.Single().Name == "A B", "Google contact CSV headings");
        File.WriteAllText(csv, "First Name,Last Name,E-mail Address\r\nNour,Ali,nour@example.invalid\r\n");
        Check(ContactCsv.Read(csv, [contact]).Duplicate == 1, "Outlook CSV import keeps existing contact");
        Task.Run(() => CalendarEndpoints(e)).GetAwaiter().GetResult();
    }
    static async Task CalendarEndpoints(AgendaItem item)
    {
        using var vault = new Vault(Path.Combine(Root, "schedule"));
        var ct = CancellationToken.None;
        foreach (bool google in new[] { false, true })
        {
            var a = new Account { Email = "account@example.invalid", SyncCalendar = true, VacationPermission = true, Provider = google ? Provider.Google : Provider.Microsoft };
            vault.SaveAccount(a, new Credentials(Refresh: "non-secret"));
            var handler = new Simulated((r, body) =>
            {
                if (r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("/calendar"))
                    return ReplyJson(new
                    {
                        allowedOnlineMeetingProviders = new[] { "teamsForBusiness" }
                    });
                if (r.Method == HttpMethod.Get)
                    return google ? ReplyJson(new
                    {
                        items = new[] { new { id = "g-id", summary = "Test", start = new { dateTime = "2026-12-28T11:00:00Z" }, end = new { dateTime = "2026-12-28T12:00:00Z" } } }
                    }) :
                        ReplyJson(new
                        {
                            value = new[] { new { id = "m-id", subject = "Test", start = new { dateTime = "2026-12-28T11:00:00", timeZone = "UTC" }, end = new { dateTime = "2026-12-28T12:00:00", timeZone = "UTC" } } }
                        });
                return ReplyJson(new
                {
                    id = "created"
                });
            });
            using var client = new HttpClient(handler);
            var api = new ApiClient(a, "scope-test", client);
            await CalendarSync.Pull(vault, api, ct);
            var synced = vault.All<AgendaItem>("event").Single(x => x.Account == a.Id);
            Check(synced.Title == "Test" && synced.Start.UtcDateTime.Hour == 11, a.Provider + " primary calendar pull via in-memory handler");
            var test = item with
            {
                Calendar = a.Id,
                Account = a.Id,
                Teams = !google
            };
            await CalendarSync.Create(vault, api, test, ct);
            string payload = handler.Requests.Last().Content;
            Check(payload.Contains("recurrence") && payload.Contains("attendees") && (google ? payload.Contains("RRULE:") : payload.Contains("teamsForBusiness")), a.Provider + " calendar event and invitation request");
            await CalendarSync.Reply(api, synced, "TENTATIVE", ct);
            Check(google ? handler.Requests.Last().Content.Contains("tentative") : handler.Requests.Last().Url.AbsolutePath.EndsWith("tentativelyAccept"), a.Provider + " calendar response routing");
            await CalendarEdits(vault, a, synced, ct);
            await CalendarSync.Vacation(api, true, "away", ct);
            Check(handler.Requests.Last().Content.Contains("away") && handler.Requests.Last().Method == (google ? "PUT" : "PATCH"), a.Provider + " automatic reply settings request");
        }
    }
    static async Task CalendarEdits(Vault vault, Account account, AgendaItem original, CancellationToken ct)
    {
        bool google = account.Provider == Provider.Google;
        var prior = original with
        {
            Owner = true,
            Revision = "\"one\"",
            Notes = "preview",
            Attendees = "another@example.invalid"
        };
        vault.Put("event", prior.Id, prior);
        bool protect = false, cancel = false;
        var handler = new Simulated((r, body) =>
        {
            if (r.Method == HttpMethod.Delete)
            {
                cancel = r.Headers.IfMatch.Single().Tag == "\"two\"" && (!google || r.RequestUri!.Query == "?sendUpdates=all");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            var patch = JsonSerializer.Deserialize<JsonElement>(body);
            protect = r.Method == HttpMethod.Patch && r.Headers.IfMatch.Single().Tag == "\"one\"" &&
                patch.EnumerateObject().Count() == 1 && patch.Str(google ? "summary" : "subject") == "Changed";
            return ReplyJson(new Dictionary<string, object> { { google ? "etag" : "@odata.etag", "\"two\"" } });
        });
        using var client = new HttpClient(handler);
        var api = new ApiClient(account, "test", client);
        var edit = prior with
        {
            Title = "Changed",
            Notes = "wrong",
            Attendees = ""
        };
        await CalendarSync.ChangeEvent(vault, api, prior, edit, ct);
        var saved = vault.Get<AgendaItem>("event", prior.Id)!;
        Check(protect && saved.Title == edit.Title && saved.Revision == "\"two\"" && saved.Notes == prior.Notes &&
            saved.Attendees == prior.Attendees, account.Provider + " title-only calendar PATCH preserves guests and full meeting content");
        bool refused = false;
        try
        {
            await CalendarSync.ChangeEvent(vault, api, saved with
            {
                Owner = false
            }, null, ct);
        }
        catch (UserProblem) { refused = true; }
        Check(refused && handler.Requests.Count == 1, account.Provider + " cancellation unavailable to an attendee");
        var conflict = new Simulated((_, _) => new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        using var offline = new HttpClient(conflict);
        bool stale = false;
        try
        {
            await CalendarSync.ChangeEvent(vault, new ApiClient(account, "test", offline), saved, saved with
            {
                Title = "Old version"
            }, ct);
        }
        catch (ProviderFailure ex) when (ex.Status == HttpStatusCode.PreconditionFailed) { stale = true; }
        Check(stale && vault.Get<AgendaItem>("event", prior.Id)!.Title == edit.Title, account.Provider + " stale calendar edits are rejected, local event retained");
        await CalendarSync.ChangeEvent(vault, api, saved, null, ct);
        Check(cancel && vault.Get<AgendaItem>("event", prior.Id) == null, account.Provider + " owner cancellation uses current version before removal");
    }
    static IEnumerable<T> Controls<T>(DependencyObject obj) where T : DependencyObject
    {
        if (obj is T t)
            yield return t;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
            foreach (var child in Controls<T>(VisualTreeHelper.GetChild(obj, i)))
                yield return child;
    }
    static partial void OtherViews(MainWindow main)
    {
        // Use a full Monday–Sunday week so work-week coverage is independent
        // of the test machine's clock, including runs on a weekend.
        var monday = new DateTime(2027, 1, 4);
        var t = monday.AddDays(3).AddHours(10);
        main.shownDay = t.Date;
        var notice = Controls<TextBlock>(main).FirstOrDefault(x => x.IsVisible && x.Text.StartsWith("Sending canceled."));
        if (notice?.Parent is Grid row)
            row.Children.OfType<Button>().Single(b => Grid.GetColumn(b) == 2).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        (int Day, double Hour, double Duration, string Title)[] week =
        [
            (0, 9, 1, "Team kickoff"), (0, 12.5, 1, "Lunch with Mina"), (0, 14, 1.5, "Focus time"),
            (1, 10, 1.5, "Product workshop"), (1, 13, 1, "Studio booking"),
            (2, 8.5, 1, "Interviews"), (2, 11, 1, "Research recap"), (2, 14, 1, "Budget review"),
            (3, 14.5, 1, "Client call"), (4, 10, 0.75, "Design review"), (4, 13, 1.5, "Team demo"),
            (5, 9.5, 2, "Photo walk"), (6, 11, 1.5, "Brunch")
        ];
        foreach (var (day, hour, duration, title) in week)
        {
            var start = monday.AddDays(day).AddHours(hour);
            var entry = new AgendaItem { Title = title, Start = start, End = start.AddHours(duration) };
            main.vault.Put("event", entry.Id, entry);
        }
        var eventData = new AgendaItem { Title = "Planning session", Start = t, End = t.AddHours(1), Place = "Conference room", Repeat = Repeat.Weekly };
        main.vault.Put("event", eventData.Id, eventData);
        var later = eventData with
        {
            Id = Ids.New(),
            Title = "Notes review",
            Start = t.AddHours(2),
            End = t.AddHours(3),
            Repeat = Repeat.None
        };
        main.vault.Put("event", later.Id, later);
        main.Navigate(Page.Calendar);
        Pump();
        Capture((FrameworkElement)main.Content, "calendar");
        foreach (var v in Enum.GetValues<CalendarView>())
        {
            main.prefs.CalendarView = v;
            main.Navigate(Page.People);
            main.Navigate(Page.Calendar);
            Pump();
            Check(Controls<TextBlock>(main).Any(x => x.Text.Contains("Planning session") || x.Text.Contains("more")), v + " WPF calendar renders events");
        }
        Capture((FrameworkElement)main.Content, "month");
        main.prefs.CalendarView = CalendarView.Week;
        main.Navigate(Page.People);
        main.Navigate(Page.Calendar);
        Pump();
        Check(week.All(entry => Controls<TextBlock>(main).Any(x => x.Text.Contains(entry.Title))),
            "week view lays out events on all seven days");
        Capture((FrameworkElement)main.Content, "week");
        var dialog = Invisible(main.EventForm(null, t, "Calendar"));
        Capture((FrameworkElement)dialog.Content, "event");
        Controls<TextBox>(dialog).First(x => x.MaxLength == 380).Text = "New calendar test";
        Await(dialog.Commit());
        Check(main.vault.All<AgendaItem>("event").Any(x => x.Title == "New calendar test"), "event form writes to encrypted calendar");
        if (dialog.IsVisible)
            dialog.Close();
        var who = new Person { Email = "sara@example.invalid", Name = "Sara Miller", Organization = "Design group", Phone = "555 0100" };
        var form = Invisible(main.ContactForm(who, false, true));
        Await(form.Commit());
        Check(main.vault.All<Person>("person").Single().Name == who.Name, "contact form and local storage");
        main.Navigate(Page.People);
        Pump();
        Capture((FrameworkElement)main.Content, "people");
        var task = Invisible(main.TaskForm(null, true));
        Controls<TextBox>(task).First(x => x.MaxLength == 400).Text = "Read the project brief";
        Await(task.Commit());
        Check(main.vault.All<Todo>("todo").Single().MyDay == DateTime.Today, "task creation with My Day");
        main.prefs.MyDay = true;
        main.Navigate(Page.Tasks);
        Pump();
        Capture((FrameworkElement)main.Content, "tasks");
        FurtherWindows(main);
    }
    static partial void FurtherWindows(MainWindow main);
}
