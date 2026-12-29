using System.Diagnostics;
using Microsoft.Win32;

namespace LockedIn;

public sealed partial class MainWindow
{
    // This dialog is available only from Advanced provider settings. The ordinary
    // sign-in path never asks the user to register a client or handle a JSON file.
    internal Sheet ClientSetup(Window owner, Provider provider, Account? connecting = null,
        string? hint = null, Action<string>? launch = null, HttpClient? transport = null, Func<string?>? chooseFile = null)
    {
        bool google = provider == Provider.Google;
        bool signIn = connecting != null;
        var title = google ? L("Set up Google sign-in", "إعداد تسجيل الدخول عبر Google") :
            L("Set up Microsoft sign-in", "إعداد تسجيل الدخول عبر Microsoft");
        var sheet = new Sheet(owner, title, 498, signIn ? L("Sign in", "تسجيل الدخول") : SaveText);
        var local = DesktopClient.Local(vault, provider);
        var selected = connecting?.PersonalOAuth == true ? null : DesktopClient.Find(vault, provider);
        var address = hint ?? connecting?.Email ?? "";
        bool allowPersonal = google && signIn;
        bool personal = allowPersonal && selected == null && (connecting?.PersonalOAuth == true || address == "" || PersonalGmail(address));
        var id = Box(selected?.Id ?? "", ltr: true);
        id.Name = "DesktopClientId";
        id.MaxLength = 512;
        id.IsUndoEnabled = false;
        var personalMicrosoft = Tick(L("I selected “Personal accounts only” in Microsoft Entra", "اخترت الحسابات الشخصية فقط في Microsoft Entra"),
            selected?.MicrosoftPersonalOnly == true);
        personalMicrosoft.Name = "MicrosoftPersonalOnly";
        var source = Note("");
        void Status()
        {
            sheet.Error.ShowIf(false);
            source.Text = personal && selected == null
                ? L("LockedIn reads this file locally. Only the verified mailbox will use this registration.",
                    "يقرأ LockedIn الملف محليًا. سيُستخدم التسجيل لصندوق البريد الذي تم التحقق منه فقط.")
                : selected != null && (personal || selected.Secret.Length > 0) && id.Text.Trim() == selected.Id
                ? L("Desktop app file loaded. Ready to continue.", "تم تحميل ملف تطبيق سطح المكتب. يمكنك المتابعة.")
                : L("Use only a public client ID here. Never enter a password or secret.", "أدخل معرّف العميل العام فقط. تجنّب إدخال أي كلمة مرور أو مفتاح سرّي.");
        }
        Status();
        id.TextChanged += (_, _) => Status();
        string? SelectFile()
        {
            var dialog = new OpenFileDialog { Filter = "Google OAuth (*.json)|*.json", CheckFileExists = true };
            return dialog.ShowDialog(sheet) == true ? dialog.FileName : null;
        }
        void Import()
        {
            try
            {
                string? path = chooseFile == null ? SelectFile() : chooseFile();
                if (path == null)
                    return;
                using var file = File.OpenRead(FileSafety.RequireLocal(path));
                selected = DesktopClient.ReadGoogle(file);
                id.Text = selected.Id;
                Status();
            }
            catch (Exception ex) { sheet.Warn(Problems.Describe(ex)); }
        }
        Button Portal(string label, string url)
        {
            return Outline(label, () =>
            {
                try
                {
                    CheckOnline();
                    if (launch != null)
                        launch(url);
                    else
                        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception ex) { sheet.Warn(Problems.Describe(ex)); }
            }, "\uE8A7").Space(0, 0, 7, 6);
        }

        var form = V();
        if (allowPersonal)
            form.Children.Add(Note(L("Set up browser sign-in once. Use a Google desktop registration you control.", "أعدّ تسجيل الدخول عبر المتصفح مرة واحدة باستخدام تسجيل تطبيق سطح مكتب من Google تملكه أنت.")));
        else if (selected == null)
            form.Children.Add(Note(L("This copy needs a one-time OAuth setup. Use a registration you control, or ask the publisher for a copy with sign-in enabled.",
                "تحتاج هذه النسخة إلى إعداد OAuth مرة واحدة. استخدم تسجيلًا تملكه أو اطلب من الناشر نسخة مفعّلًا فيها تسجيل الدخول.")));
        else
            form.Children.Add(Note(local != null
                ? L("This PC uses a saved registration. Changes apply the next time you sign in.", "يستخدم هذا الجهاز تسجيلًا محفوظًا. تسري التغييرات عند تسجيل الدخول التالي.")
                : L("A registration is available. Save another only if you manage your own app.", "يوجد تسجيل متاح. احفظ تسجيلًا آخر فقط إذا كنت تدير تطبيقك الخاص.")));

        var how = V();
        var idField = Field(google ? L("Desktop client ID", "معرّف عميل سطح المكتب") : L("Application (client) ID", "معرّف التطبيق (العميل)"), id);
        if (allowPersonal)
        {
            var create = Portal(L("Set up with Google", "الإعداد عبر Google"), "https://console.cloud.google.com/auth/overview/personal");
            create.Name = "GooglePersonalMode";
            var enable = Portal(L("Enable Gmail API", "تفعيل Gmail API"), "https://console.cloud.google.com/apis/library/gmail.googleapis.com");
            enable.Name = "EnableGmailApi";
            var steps = V(
                Note(L("1. In Personal mode, choose Desktop app. Download the JSON when Google creates the client. Only the Google account that creates it can use it.",
                    "١. في الوضع الشخصي اختر تطبيق سطح المكتب. نزّل ملف JSON عند إنشاء العميل. لا يمكن استخدامه إلا من حساب Google الذي أنشأه.")),
                create,
                Note(L("2. Enable Gmail API in the same Google Cloud project.", "٢. فعّل Gmail API في مشروع Google Cloud نفسه.")),
                enable,
                Note(L("3. Import your JSON file below. Choose Sign in and use that same Google account.",
                    "٣. استورد ملف JSON أدناه. اختر تسجيل الدخول واستخدم حساب Google نفسه.")));
            var mode = Choice([L("Only my Google account", "حساب Google الخاص بي فقط"), L("Multiple accounts or an organization", "حسابات متعددة أو مؤسسة")], personal ? 0 : 1);
            mode.Name = "GoogleAudience";
            void ShowMode()
            {
                steps.ShowIf(personal);
                how.ShowIf(!personal);
                idField.ShowIf(!personal);
            }
            mode.SelectionChanged += (_, _) =>
            {
                personal = mode.SelectedIndex == 0;
                selected = null;
                id.Clear();
                ShowMode();
                Status();
            };
            ShowMode();
            form.Children.Add(Field(L("Who will use this registration?", "من سيستخدم هذا التسجيل؟"), mode));
            form.Children.Add(steps);
        }
        if (google)
        {
            how.Children.Add(Note(L("Select a Google Cloud project and enable Gmail API. Set the audience to External. In Testing, add your Gmail address as a test user.",
                "اختر مشروعًا في Google Cloud وفعّل Gmail API. اختر الجمهور الخارجي وأضف عنوان Gmail كمستخدم تجريبي أثناء الاختبار.")));
            how.Children.Add(new WrapPanel
            {
                Children =
                {
                    Portal(L("Project", "المشروع"), "https://console.cloud.google.com/projectcreate"),
                    Portal("Gmail API", "https://console.cloud.google.com/apis/library/gmail.googleapis.com"),
                    Portal(L("Audience", "الجمهور"), "https://console.cloud.google.com/auth/audience")
                }
            });
            how.Children.Add(Note(L("Create a Desktop app OAuth client. Download its JSON file and import it here. Keep the file private.",
                "أنشئ عميل OAuth من نوع تطبيق سطح المكتب. نزّل ملف JSON واستورده هنا واحتفظ به بأمان.")));
            how.Children.Add(Portal(L("Open Google clients", "فتح عملاء Google"), "https://console.cloud.google.com/auth/clients"));
        }
        else
        {
            how.Children.Add(Note(L("In Microsoft Entra, choose organizational and personal accounts, or select Personal accounts only. You need permission to register apps in a directory.",
                "في Microsoft Entra اختر حسابات المؤسسات والحسابات الشخصية، أو الحسابات الشخصية فقط. يلزم إذن تسجيل التطبيقات في دليل.")));
            how.Children.Add(Note(L("Under Authentication, add Mobile and desktop applications with the redirect URI http://localhost. Copy the Application (client) ID from Overview.",
                "في المصادقة، أضف تطبيقات الأجهزة المحمولة وسطح المكتب بعنوان إعادة التوجيه http://localhost. انسخ معرّف التطبيق (العميل) من النظرة العامة.")));
            how.Children.Add(Portal(L("Open Microsoft Entra", "فتح Microsoft Entra"), "https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade"));
        }
        how.Children.Add(Portal(L("Registration guide", "دليل تسجيل التطبيق"), google
            ? "https://developers.google.com/workspace/guides/create-credentials"
            : "https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app"));
        var registration = google ? L("Register with Google Cloud", "التسجيل في Google Cloud") : L("Register with Microsoft Entra", "التسجيل في Microsoft Entra");
        if (allowPersonal)
            form.Children.Add(how.Space(0, 0, 0, 10));
        else if (selected == null)
        {
            form.Children.Add(Txt(registration, 15, "Text", true, true).Space(0, 4, 0, 6));
            form.Children.Add(how.Space(0, 0, 0, 10));
        }
        else
            form.Children.Add(new Expander { Header = registration, Content = how.Space(8, 6, 0, 0) }.Space(0, 0, 0, 10));
        form.Children.Add(Line().Space(0, 0, 0, 12));
        if (google)
        {
            var import = Outline(L("Import Google Desktop JSON", "استيراد ملف JSON لتطبيق Google لسطح المكتب"), Import, FolderIcon);
            import.Name = "ImportDesktopClient";
            form.Children.Add(import);
        }
        form.Children.Add(idField);
        if (!google)
            form.Children.Add(personalMicrosoft);
        form.Children.Add(source);
        if (!signIn && local != null)
        {
            var reset = Btn(L("Remove saved registration", "إزالة التسجيل المحفوظ"), () =>
            {
                if (!Dialogs.Confirm(sheet, L("Remove this registration?", "إزالة هذا التسجيل؟"),
                    L("Existing mailboxes will keep their credentials. New sign-ins can still use a built-in registration or one from a connected account.",
                        "ستحتفظ الحسابات الحالية ببيانات اعتمادها. يمكن لتسجيل الدخول الجديد استخدام التسجيل المدمج أو تسجيل حساب متصل.")))
                    return;
                vault.Remove("oauth-client", provider.ToString());
                sheet.DialogResult = true;
            }, TrashIcon, false, "Danger");
            reset.Name = "RemoveRegistration";
            form.Children.Add(reset);
        }

        var pending = BrowserProgress(Txt(BrowserStatus(provider), 17, "Text", true, true));
        sheet.Add(form, pending);
        sheet.Loaded += (_, _) =>
        {
            if (!google)
                id.Focus();
        };
        sheet.Submit = async () =>
        {
            if (personal && selected == null)
                throw new UserProblem(L("Import the Desktop app JSON you downloaded from Google.", "استورد ملف JSON لتطبيق سطح المكتب الذي نزّلته من Google."));
            string value = id.Text.Trim();
            ProviderOptions.ValidateClient(provider, value);
            var client = google && selected?.Id == value ? selected : new DesktopClient(value, MicrosoftPersonalOnly: !google && personalMicrosoft.IsChecked == true);
            if (connecting == null)
            {
                client.Save(vault, provider);
                return true;
            }
            form.ShowIf(false);
            pending.ShowIf(true);
            sheet.Accept.ShowIf(false);
            sheet.Dismiss.Focus();
            try
            {
                var mailbox = connecting with { PersonalOAuth = personal };
                await ConnectInBrowser(sheet, mailbox, client, launch, transport, hint ?? "", rememberClient: !personal);
                return true;
            }
            finally
            {
                if (sheet.IsVisible)
                {
                    sheet.Accept.ShowIf(true);
                    pending.ShowIf(false);
                    form.ShowIf(true);
                }
            }
        };
        return sheet;
    }
}
