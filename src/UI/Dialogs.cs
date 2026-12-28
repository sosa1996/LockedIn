namespace LockedIn;

public sealed class Sheet : Window
{
    public StackPanel Body { get; } = V();
    public StackPanel Buttons { get; } = H();
    public Button Accept
    {
        get;
    }
    public Button Dismiss
    {
        get;
    }
    public TextBlock Error { get; } = Txt("", 13, "Danger", false, true);
    public Func<Task<bool>>? Submit
    {
        get; set;
    }
    public CancellationTokenSource Cancelled { get; } = new();
    public bool Busy
    {
        get; private set;
    }
    public Sheet(Window owner, string title, double width = 475, string? ok = null, string? cancel = null)
    {
        StyleWindow(this, title, owner);
        Width = width;
        MinWidth = Math.Min(390, width);
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(380, SystemParameters.WorkArea.Height - 42);
        var panel = Rows(-1, -2, -1);
        panel.Background = B("Surface");
        Txt(title, 21, "Text", true, true).Space(24, 17, 24, 7).Pos(panel);
        Scroll(Body.Space(24, 4, 24, 8)).Pos(panel, 0, 1);
        Accept = Btn(ok ?? SaveText, async () => await Commit(), primary: true);
        Accept.MinWidth = 86;
        Dismiss = Outline(cancel ?? CancelText, () => Close());
        Dismiss.MinWidth = 86;
        Dismiss.IsCancel = true;
        Buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Buttons.Children.Add(Accept.Space(0, 0, 8, 0));
        Buttons.Children.Add(Dismiss);
        Error.Visibility = Visibility.Collapsed;
        V(Error.Space(24, 4, 24, 8), Line(), Buttons.Space(24, 14, 24, 15)).Pos(panel, 0, 2);
        Content = panel;
        Closed += (_, _) => Cancelled.Cancel();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers == ModifierKeys.Control ||
                Keyboard.FocusedElement is TextBox { AcceptsReturn: false } or PasswordBox))
            {
                e.Handled = true;
                await Commit();
            }
        };
    }
    public void Add(params UIElement[] elements)
    {
        foreach (var e in elements)
            Body.Children.Add(e);
    }
    public void Warn(string text)
    {
        Error.Text = text;
        Error.Visibility = Visibility.Visible;
    }
    public async Task Commit()
    {
        if (Busy || !Accept.IsEnabled || !Accept.IsVisible)
            return;
        try
        {
            Busy = true;
            Accept.IsEnabled = false;
            Body.IsEnabled = false;
            Error.Visibility = Visibility.Collapsed;
            if ((Submit == null || await Submit()) && IsVisible)
                DialogResult = true;
        }
        catch (OperationCanceledException) { if (IsVisible) Warn(L("The operation was canceled or timed out.", "تم إلغاء العملية أو انتهت المهلة.")); }
        catch (Exception ex) { Warn(Problems.Describe(ex)); }
        finally { Busy = false; Accept.IsEnabled = true; Body.IsEnabled = true; }
    }
    public void ReadOnly()
    {
        Accept.Visibility = Visibility.Collapsed;
        Dismiss.Content = Txt(CloseText);
        Dismiss.Named(CloseText);
    }
}
public sealed class UserProblem(string message) : Exception(message);
public static class Problems
{
    public static string Describe(Exception ex) => ex switch
    {
        UserProblem => ex.Message,
        ProviderFailure p => p.Friendly,
        FileNotFoundException => L("That file is no longer available.", "هذا الملف لم يعد متاحًا."),
        UnauthorizedAccessException => L("Windows denied access to this location.", "رفض Windows الوصول إلى هذا الموقع."),
        System.Security.Cryptography.CryptographicException => L("Windows could not unlock this protected data. Use the same Windows profile.", "تعذر فتح البيانات المحمية. استخدم ملف تعريف Windows نفسه."),
        MailKit.Security.AuthenticationException => L("Sign-in failed. Check your username and app password or reconnect your account.", "فشل تسجيل الدخول. تحقق من اسم المستخدم وكلمة مرور التطبيق أو أعد الاتصال."),
        MailKit.Security.SslHandshakeException or System.Security.Authentication.AuthenticationException =>
            L("Secure connection failed. Check the server, port and certificate.", "فشل الاتصال الآمن. تحقق من الخادم والمنفذ والشهادة."),
        System.Net.Sockets.SocketException or HttpRequestException or IOException => L("Connection or file access failed. Check your connection and try again.", "تعذر الاتصال أو الوصول إلى الملف. تحقق من اتصالك ثم أعد المحاولة."),
        OperationCanceledException => L("Canceled or timed out.", "تم الإلغاء أو انتهت المهلة."),
        FormatException or System.Text.Json.JsonException => L("The data format is invalid.", "تنسيق البيانات غير صالح."),
        _ => L("This action failed", "فشلت العملية") + " (" + ex.GetType().Name + ")."
    };
}
public static class Dialogs
{
    public static bool Confirm(Window w, string title, string message, string? action = null)
    {
        var s = new Sheet(w, title, 460, action ?? L("Continue", "متابعة"));
        s.Add(Txt(message, 14, "Text", false, true).Space(0, 5, 0, 12));
        return s.ShowDialog() == true;
    }
    public static void Info(Window w, string title, string message)
    {
        var s = new Sheet(w, title, 510);
        s.ReadOnly();
        s.Add(Txt(message, 14, "Text", false, true).Space(0, 4, 0, 10));
        s.ShowDialog();
    }
    public static string? Ask(Window w, string title, string label, string initial = "", bool multi = false, Func<string, bool>? valid = null, string? hint = null)
    {
        var s = new Sheet(w, title);
        var input = Box(initial, multi);
        s.Add(Field(label, input));
        if (hint != null)
            s.Add(Note(hint));
        s.Submit = () =>
        {
            if (!(valid?.Invoke(input.Text.Trim()) ?? input.Text.Trim().Length > 0))
            {
                s.Warn(L("Check the value and try again.", "تحقق من القيمة وأعد المحاولة."));
                return Task.FromResult(false);
            }
            return Task.FromResult(true);
        };
        s.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return s.ShowDialog() == true ? input.Text.Trim() : null;
    }
    public static void TextView(Window w, string title, string text, bool mono = false)
    {
        var s = new Sheet(w, title, 780);
        s.ReadOnly();
        var box = Box(text, true, mono);
        box.IsReadOnly = true;
        box.Height = Math.Min(500, SystemParameters.WorkArea.Height * .59);
        if (mono)
        {
            box.FontFamily = new FontFamily("Consolas");
            box.FontSize = 13;
        }
        s.Add(box);
        s.Buttons.Children.Insert(0, Outline(L("Copy all", "نسخ الكل"), () => { box.SelectAll(); box.Copy(); }).Space(0, 0, 8, 0));
        s.ShowDialog();
    }
    public static DateTimeOffset? PickTime(Window w, string title, DateTimeOffset value)
    {
        var s = new Sheet(w, title, 405);
        var dt = new DatePicker { SelectedDate = value.LocalDateTime.Date };
        var time = Box(value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), ltr: true);
        s.Add(Field(L("Date", "التاريخ"), dt), Field(L("Time (24-hour)", "الوقت (٢٤ ساعة)"), time), Note(TimeZoneInfo.Local.DisplayName));
        DateTimeOffset? result = null;
        s.Submit = () =>
        {
            if (dt.SelectedDate is DateTime d && TimeOnly.TryParse(time.Text, CultureInfo.InvariantCulture, out var t))
            {
                var local = d.Date + t.ToTimeSpan();
                if (!TimeZoneInfo.Local.IsInvalidTime(local) && local > DateTime.Now)
                {
                    result = new DateTimeOffset(local);
                    return Task.FromResult(true);
                }
            }
            s.Warn(L("Choose a valid time in the future.", "اختر وقتًا صالحًا في المستقبل."));
            return Task.FromResult(false);
        };
        return s.ShowDialog() == true ? result : null;
    }
    public static void Guard(Window owner, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) { Info(owner, AppTitle, Problems.Describe(ex)); }
    }
    public static async Task GuardAsync(Window owner, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) { if (owner.IsVisible) Info(owner, AppTitle, Problems.Describe(ex)); }
    }
}
