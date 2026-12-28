namespace LockedIn;

public static class Words
{
    public static bool Arabic
    {
        get; private set;
    }
    public static bool Time24
    {
        get; private set;
    }
    public static FlowDirection Direction => Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public static string L(string en, string ar) => Arabic ? ar : en;
    public static void Use(Preferences prefs)
    {
        Arabic = prefs.Arabic;
        Time24 = prefs.Clock24;
        var c = new CultureInfo(Arabic ? "ar-EG" : "en-US", false);
        c.DateTimeFormat.ShortTimePattern = Time24 ? "HH:mm" : "h:mm tt";
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = c;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = c;
    }
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string When(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("g");
    public static string ShortDate(DateTimeOffset value)
    {
        var d = value.LocalDateTime;
        var diff = DateTime.Today.Subtract(d.Date).Days;
        return diff == 0 ? d.ToString("t") : diff is > 0 and < 7 ? d.ToString("ddd") :
            d.ToString(d.Year == DateTime.Today.Year ? "d MMM" : "d MMM yy");
    }
    public static string Initials(string? input)
    {
        var words = Regex.Split(input ?? "", @"[^\p{L}\p{Nd}]+").Where(w => w.Length > 0).ToList();
        if (words.Count == 0)
            return "?";
        return (words[0][..1] + (words.Count > 1 ? words[^1][..1] : "")).ToUpperInvariant();
    }
    public static string RepeatText(Repeat r) => r switch
    {
        Repeat.None => L("Doesn't repeat", "لا يتكرر"),
        Repeat.Daily => L("Daily", "يوميًا"),
        Repeat.Weekly => L("Weekly", "أسبوعيًا"),
        Repeat.Monthly => L("Monthly", "شهريًا"),
        Repeat.Yearly => L("Yearly", "سنويًا"),
        _ => L("Weekdays", "أيام العمل")
    };
    public static string Clean(string? s, int max = 500) =>
        string.IsNullOrEmpty(s) || max <= 0 ? "" : RustCore.Text(s, Math.Min(max, s.Length), RustCore.TextMode.Header)
            ?? new string(s.Take(max).Where(c => !char.IsControl(c) && !IsDirectionControl(c)).ToArray()).Trim();
    public static bool IsDirectionControl(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F';
    public static string LocalTitle => L("On this computer", "على هذا الكمبيوتر");
    public static string AllAccounts => L("All accounts", "كل الحسابات");
    public static string SaveText => L("Save", "حفظ");
    public static string CancelText => L("Cancel", "إلغاء");
    public static string DeleteText => L("Delete", "حذف");
    public static string CloseText => L("Close", "إغلاق");
    public static string SettingsText => L("Settings", "الإعدادات");
    public static string AddAccountText => L("Add account", "إضافة حساب");
    public static string NewMailText => L("New mail", "بريد جديد");
    public static string MyDayText => L("My Day", "يومي");
    public static string CalendarText => L("Calendar", "التقويم");
    public static string PeopleText => L("People", "الأشخاص");
    public static string TasksText => L("To Do", "المهام");
    public static string MailText => L("Mail", "البريد");
    public static string SearchText => L("Search", "بحث");
    public static string AppTitle => "LockedIn";
}
