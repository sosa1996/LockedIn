namespace LockedIn;

public enum Provider
{
    Microsoft, Google, Imap, Pop
}
public enum Page
{
    Mail, Calendar, People, Tasks
}
public enum Pane
{
    Right, Bottom, Off
}
public enum Density
{
    Compact, Cozy, Roomy
}
public enum Theme
{
    System, Light, Dark
}
public enum Repeat
{
    None, Daily, Weekly, Monthly, Yearly, Weekdays
}
public enum Delivery
{
    None, Waiting, Submitting, Review
}
public enum Change
{
    Read, Flag, Move, CreateFolder
}
public enum CalendarView
{
    Day, WorkWeek, Week, Month
}
public enum Filter
{
    All, Unread, Flagged, Attachments, Pinned, Categorized
}
public enum Sort
{
    Newest, Oldest, Sender, Subject
}

public static class Ids
{
    public static string New() => Guid.NewGuid().ToString("N");
    public const string Local = "local";
    public const string All = "*";
}
public static class Folders
{
    public const string Inbox = "Inbox", Drafts = "Drafts", Sent = "Sent Items", Archive = "Archive",
        Junk = "Junk Email", Trash = "Deleted Items", Outbox = "Outbox", Snoozed = "Snoozed",
        Flagged = "Flagged", All = "All mail";
    public static readonly string[] Standard = [Inbox, Drafts, Sent, Archive, Junk, Trash, Outbox, Snoozed, Flagged];
    public static readonly string[] Destinations = [Inbox, Archive, Junk, Trash];
    public static bool Virtual(string name) => name is Snoozed or All or Flagged;
    public static bool ValidName(string name) => name.Length is > 0 and <= 80 && name == name.Trim() &&
        !name.Any(c => char.IsControl(c) || c is '/' or '\\') && !Standard.Append(All).Contains(name, StringComparer.OrdinalIgnoreCase);
    public static string Title(string f) => f switch
    {
        Inbox => L("Inbox", "علبة الوارد"),
        Drafts => L("Drafts", "المسودات"),
        Sent => L("Sent Items", "العناصر المرسلة"),
        Archive => L("Archive", "الأرشيف"),
        Junk => L("Junk Email", "البريد غير الهام"),
        Trash => L("Deleted Items", "العناصر المحذوفة"),
        Outbox => L("Outbox", "علبة الصادر"),
        Snoozed => L("Snoozed", "المؤجلة"),
        Flagged => L("Flagged", "المميزة بعلامة"),
        All => L("All mail", "كل البريد"),
        _ => f
    };
    public static string Glyph(string f) => f switch
    {
        Inbox => "\uE715",
        Drafts => "\uE70F",
        Sent => "\uE724",
        Archive => "\uE7B8",
        Junk => "\uE7BA",
        Trash => "\uE74D",
        Outbox => "\uE898",
        Snoozed => "\uE823",
        Flagged => "\uE7C1",
        _ => "\uE8B7"
    };
}

public record Account
{
    public string Id { get; init; } = Ids.New();
    public string Email { get; set; } = "";
    public string Display { get; set; } = "";
    public Provider Provider
    {
        get; set;
    }
    public string User { get; set; } = "";
    public string InHost { get; set; } = "";
    public int InPort { get; set; } = 993;
    public bool InStartTls
    {
        get; set;
    }
    public string OutHost { get; set; } = "";
    public int OutPort { get; set; } = 587;
    public bool OutStartTls { get; set; } = true;
    public string SmtpUser { get; set; } = "";
    public string ClientId { get; set; } = "";
    // A Google registration restricted to this mailbox, including Personal mode.
    public bool PersonalOAuth { get; set; }
    public bool MicrosoftPersonalOnly { get; set; }
    public string MicrosoftUserId { get; set; } = "";
    public string Shared { get; set; } = "";
    public bool SyncCalendar
    {
        get; set;
    }
    public bool VacationPermission
    {
        get; set;
    }
    public string[] Aliases { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public string Address => string.IsNullOrEmpty(Shared) ? Email : Shared;
    public bool OAuth => Provider is Provider.Google or Provider.Microsoft;
    public override string ToString() => Address;
}

public record Credentials(string Password = "", string Refresh = "", string ClientSecret = "", string OutPassword = "")
{
    // This record is serialized only inside the Windows-protected credential.
    [System.Text.Json.Serialization.JsonInclude]
    internal GoogleDevice? Device { get; init; }
    public override string ToString() => nameof(Credentials);
}
public record Identity(string Account, string Address, string Name)
{
    public override string ToString() => Address;
}
public record Snippet(string Id, string Name, string Text, string Account = "", bool Default = false)
{
    public override string ToString() => Name;
}
public record Category(string Name, string Color)
{
    public override string ToString() => Name;
}
public record Rule(string Id, string Name, string Account, string Sender, string Subject, string Folder, string Category, bool Read, bool Flag, bool Enabled = true);
public record Favorite(string Account, string Folder, string? Label = null)
{
    public bool PointsTo(string account, string folder) => Account == account && Folder == folder;
}
public record FolderInfo(string Account, string Name, string Remote, bool LocalOnly = false);
public record Pending(long Id, long Letter, string Account, Change Change, string Value, string Source = "");
public record FilePart(string Name, string Type, byte[] Data, string ContentId = "", bool Inline = false)
{
    public string Size => Ui.SizeString(Data.Length);
}
public record Composition
{
    public string Account { get; set; } = Ids.Local;
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Cc { get; set; } = "";
    public string Bcc { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Plain { get; set; } = "";
    public string Html { get; set; } = "";
    public string ReplyId { get; set; } = "";
    public string[] References { get; set; } = [];
    public bool ReadReceipt
    {
        get; set;
    }
    public bool DeliveryReceipt
    {
        get; set;
    }
    public string MessageId { get; set; } = "";
    public string CalendarData { get; set; } = "";
    public string CalendarMethod { get; set; } = "";
    public List<FilePart> Files { get; set; } = [];
}
public record Letter
{
    public long Id
    {
        get; set;
    }
    public string Account { get; set; } = Ids.Local;
    public string Folder { get; set; } = Folders.Inbox;
    public string Remote { get; set; } = "";
    public string RemoteFolder { get; set; } = "";
    public string MessageId { get; set; } = "";
    public string Thread { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Address { get; set; } = "";
    public string Recipients { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Preview { get; set; } = "";
    public DateTimeOffset Date { get; set; } = DateTimeOffset.Now;
    public bool Read
    {
        get; set;
    }
    public bool Flag
    {
        get; set;
    }
    public bool Pin
    {
        get; set;
    }
    public bool Other
    {
        get; set;
    }
    public bool HasFiles
    {
        get; set;
    }
    public string Category { get; set; } = "";
    public long Snooze
    {
        get; set;
    }
    public long Reminder
    {
        get; set;
    }
    public Delivery Delivery
    {
        get; set;
    }
    public long Due
    {
        get; set;
    }
    public string Error { get; set; } = "";
    public int GroupSize { get; set; } = 1;
    public string Line1 => Folder is Folders.Drafts or Folders.Outbox or Folders.Sent
        ? L("To: ", "إلى: ") + (Recipients.Length == 0 ? L("(No recipients)", "(بلا مستلمين)") : Recipients)
        : string.IsNullOrWhiteSpace(Sender) ? Address.Length == 0 ? L("Unknown sender", "مرسل غير معروف") : Address : Sender;
    public string Line2 => string.IsNullOrWhiteSpace(Subject) ? L("(No subject)", "(بلا موضوع)") : Subject;
    public string Line3 => Delivery switch
    {
        Delivery.Review => L("Review before retrying", "مراجعة قبل إعادة المحاولة") + " · " + Error,
        Delivery.Waiting => L("Send after ", "إرسال بعد ") + When(Due) + (Error.Length > 0 ? " · " + Error : ""),
        Delivery.Submitting => L("Sending…", "جارٍ الإرسال…"),
        _ => Preview
    };
    public string Time => ShortDate(Date);
    public string Initials => Words.Initials(Folder is Folders.Drafts or Folders.Outbox or Folders.Sent ? Recipients : Line1);
    public Brush Avatar => Ui.AvatarBrush(Initials);
    public string Badge => GroupSize > 1 ? GroupSize.ToString(CultureInfo.CurrentCulture) : "";
    public string Info => string.Join(" · ", new[] { Line1, Line2, When(Date.ToUnixTimeSeconds()) });
}
public record MailQuery(string Account = Ids.All, string Folder = Folders.Inbox, bool? Other = null, string Search = "", Filter Filter = Filter.All, Sort Sort = Sort.Newest, bool Threads = false, int Offset = 0, int Limit = 150);

public record Person
{
    public string Id { get; init; } = Ids.New();
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Organization { get; set; } = "";
    public string Notes { get; set; } = "";
    public string[] Members { get; set; } = [];
    public bool Group => Members.Length > 0;
    [System.Text.Json.Serialization.JsonIgnore] public string Initials => Words.Initials(Name);
    [System.Text.Json.Serialization.JsonIgnore] public Brush Avatar => Ui.AvatarBrush(Initials);
    [System.Text.Json.Serialization.JsonIgnore] public string Details => Group ? L($"{Members.Length} members", $"الأعضاء {Members.Length}") : Email;
    public override string ToString() => Group ? Name + " (" + Members.Length + ")" : Name + " <" + Email + ">";
}
public record AgendaItem
{
    public string Id { get; init; } = Ids.New();
    public string Uid { get; set; } = Ids.New() + "@lockedin.local";
    public string Account { get; set; } = Ids.Local;
    public string Remote { get; set; } = "";
    public string Calendar { get; set; } = "Calendar";
    public string Title { get; set; } = "";
    public string Place { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Zone { get; set; } = TimeZoneInfo.Local.Id;
    public DateTimeOffset Start { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset End { get; set; } = DateTimeOffset.Now.AddHours(1);
    public bool AllDay
    {
        get; set;
    }
    public Repeat Repeat
    {
        get; set;
    }
    public DateTime? Until
    {
        get; set;
    }
    public int AlertMinutes { get; set; } = 15;
    public long Alerted
    {
        get; set;
    }
    public int Sequence
    {
        get; set;
    }
    public string Organizer { get; set; } = "";
    public string Attendees { get; set; } = "";
    public string Meeting { get; set; } = "";
    public bool Teams
    {
        get; set;
    }
    public bool Owner
    {
        get; set;
    }
    public bool SeriesInstance
    {
        get; set;
    }
    public string Revision { get; set; } = "";
    public string Response { get; set; } = "";
}
public record Todo
{
    public string Id { get; init; } = Ids.New();
    public string Title { get; set; } = "";
    public string List { get; set; } = "Tasks";
    public string Notes { get; set; } = "";
    public DateTime? Due
    {
        get; set;
    }
    public DateTime? MyDay
    {
        get; set;
    }
    public bool Done
    {
        get; set;
    }
    public bool Star
    {
        get; set;
    }
    public Repeat Repeat
    {
        get; set;
    }
    public long Reminder
    {
        get; set;
    }
}

public class Preferences
{
    public Theme Theme { get; set; } = Theme.System;
    public string Accent { get; set; } = "#0F6CBD";
    public Density Density { get; set; } = Density.Cozy;
    public Pane Pane
    {
        get; set;
    }
    public bool Arabic { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
    public bool Clock24
    {
        get; set;
    }
    public bool FolderPane { get; set; } = true;
    public bool Ribbon { get; set; } = true;
    public bool MyDay
    {
        get; set;
    }
    public bool Focused { get; set; } = true;
    public bool Threads { get; set; } = true;
    public bool Avatars { get; set; } = true;
    public bool Preview { get; set; } = true;
    public bool Tray
    {
        get; set;
    }
    public bool Offline
    {
        get; set;
    }
    public bool Notifications { get; set; } = true;
    public bool Sounds { get; set; } = true;
    public bool Shortcuts { get; set; } = true;
    public bool CheckUpdates { get; set; } = DesktopIntegration.PublicBuild;
    public bool UpdatePolicySet { get; set; }
    public string UpdateFolder { get; set; } = "";
    public bool RemoteCalendar { get; set; } = true;
    public bool SundayFirst
    {
        get; set;
    }
    public bool SuggestMail { get; set; } = true;
    public bool SortSurname
    {
        get; set;
    }
    public bool ConfirmSend
    {
        get; set;
    }
    public bool IncludeOriginal { get; set; } = true;
    public string ComposeFont { get; set; } = "Segoe UI";
    public int ComposeSize { get; set; } = 11;
    public int ReadDelay { get; set; }
    // Old profiles serialized a two-second default with no indication of
    // whether the user had chosen it. Preserve any delay saved from now on.
    public bool ReadDelayConfigured { get; set; }
    public int UndoSeconds { get; set; } = 10;
    public int Interval { get; set; } = 5;
    public int BatchSize { get; set; } = 50;
    public int DefaultAlert { get; set; } = 15;
    public CalendarView CalendarView { get; set; } = CalendarView.Month;
    public double FoldersWidth { get; set; } = 225;
    public double ListWidth { get; set; } = 372;
    public double ListHeight { get; set; } = 285;
    public double Width { get; set; } = 1350;
    public double Height { get; set; } = 855;
    public double? X
    {
        get; set;
    }
    public double? Y
    {
        get; set;
    }
    public bool Maximized
    {
        get; set;
    }
    public List<Favorite> Favorites { get; set; } = [new(Ids.All, Folders.Inbox), new(Ids.All, Folders.Sent), new(Ids.All, Folders.Drafts)];
    public List<string> Collapsed { get; set; } = [];
    public List<Snippet> Signatures { get; set; } = [];
    public List<Snippet> Templates { get; set; } = [];
    public List<Category> Categories
    {
        get; set;
    } =
        [new("Blue", "#0078D4"), new("Green", "#10893E"), new("Orange", "#D66514"), new("Red", "#C72A40"), new("Purple", "#8764B8")];
    public List<Rule> Rules { get; set; } = [];
    public List<string> Block { get; set; } = [];
    public List<string> Safe { get; set; } = [];
    public bool SafePictures { get; set; } = true;
    public bool ListedPicturesOnly { get; set; }
    public List<string> OtherSenders { get; set; } = [];
    public List<string> FocusedSenders { get; set; } = [];
    public List<string> Calendars { get; set; } = ["Calendar"];
    public List<string> HiddenCalendars { get; set; } = [];
    public List<string> TaskLists { get; set; } = ["Tasks"];
    public string DefaultAccount { get; set; } = "";
    public Preferences Copy() => JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(this))!;
}
