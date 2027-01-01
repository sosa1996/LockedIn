namespace LockedIn;

public sealed partial class MainWindow
{
    internal sealed partial class SettingsDialog
    {
        void AccountPage()
        {
            Section(L("Your accounts", "حساباتك"), L("Credentials are protected by Windows. Account connections and removal take effect immediately.", "يحمي Windows بيانات الاعتماد. تُطبّق عمليات ربط الحسابات وإزالتها فورًا."));
            Add(ActionButton(AddAccountText, () =>
            {
                parent.AccountEditor();
                edit.DefaultAccount = parent.prefs.DefaultAccount;
                ShowSection(selected);
            }, Plus, true));
            if (Accounts.Count == 0)
                Add(Note(L("Local mail, calendars, people and tasks work without an account.", "يمكنك استخدام البريد المحلي والتقويم والأشخاص والمهام دون حساب.")));
            foreach (var a in Accounts)
            {
                var line = Cols(45, -2, -1);
                AvatarView(a.Display.Length > 0 ? a.Display : a.Address).Pos(line);
                V(Txt(a.Address, 14, "Text", true, true), Txt(a.Provider + " · " + (a.Enabled ? L("Enabled", "مفعّل") : L("Paused", "متوقف مؤقتًا")), 12, "Muted")).Space(5, 0, 4, 0).Pos(line, 1);
                Button more = null!;
                more = IB(More, L("Manage account", "إدارة الحساب"), () => PopupMenu(more,
                    Item(L("Settings and reconnect", "الإعدادات وإعادة الاتصال"), () => { parent.AccountEditor(a); ShowSection(selected); }, SettingsIcon),
                    Item(a.Enabled ? L("Pause sync", "إيقاف المزامنة مؤقتًا") : L("Resume sync", "استئناف المزامنة"), () =>
                    {
                        if (parent.syncer.Busy(a.Id))
                        {
                            notice.Text = L("Finish syncing first.", "أكمل المزامنة أولاً.");
                            return;
                        }
                        a.Enabled = !a.Enabled;
                        db.Put("account", a.Id, a);
                        ShowSection(selected);
                        if (a.Enabled)
                            parent.QueueSync();
                    }, SyncIcon),
                    Item(L("Remove from this device", "إزالة من هذا الجهاز"), () => RemoveAccount(a), TrashIcon)), 17, 35);
                more.Pos(line, 2);
                Add(Card(line, 6, 12).Space(0, 8, 0, 0));
                if (a.OAuth && parent.syncer.Sessions.NeedsSignIn(a.Id))
                    Add(ActionButton(L("Sign in again", "تسجيل الدخول مجددًا"), () =>
                    {
                        parent.ShowConnection(this, parent.ReconnectDialog(this, a));
                        ShowSection(selected);
                    }, SyncIcon));
            }
            if (Accounts.Count > 0)
            {
                Section(L("Default sending account", "حساب الإرسال الافتراضي"));
                Add(Choice(Accounts.Select(a => a.Address), Math.Max(0, Accounts.FindIndex(a => a.Id == edit.DefaultAccount)), i => edit.DefaultAccount = Accounts[i].Id));
            }
            void ConnectAdvanced(Sheet sheet)
            {
                if (!parent.ShowConnection(this, sheet))
                    return;
                edit.DefaultAccount = parent.prefs.DefaultAccount;
                ShowSection(selected);
            }
            // Keep publisher tools separate from the normal browser sign-in.
            var setup = V();
            if (DesktopClient.HasGoogleSetup(db))
            {
                if (DesktopClient.GoogleMailboxOnly)
                    Add(Note(L("Google is ready. Choose Add account, then Sign in with Google.",
                        "Google جاهز. اختر إضافة حساب ثم تسجيل الدخول باستخدام Google.")));
                setup.Children.Add(ActionButton(L("Remove unused Google setup", "إزالة إعداد Google غير المستخدم"), () =>
                {
                    if (Dialogs.Confirm(this, L("Remove Google setup?", "إزالة إعداد Google؟"),
                        L("This deletes the unused Google desktop credential on this PC. Connected mailboxes are unchanged.",
                            "سيُحذف مفتاح تطبيق Google غير المستخدم من هذا الجهاز. لن تتأثر صناديق البريد المتصلة."), DeleteText))
                    {
                        DesktopClient.ClearGoogleSetup(db);
                        ShowSection(selected);
                    }
                }, TrashIcon));
            }
            else if (DesktopClient.GoogleMailboxOnly)
            {
                var mailbox = parent.OwnerGoogleAccount();
                setup.Children.Add(ActionButton(mailbox == null ? L("Google app owner setup", "إعداد مالك تطبيق Google")
                    : L("Update Google app credentials", "تحديث بيانات اعتماد تطبيق Google"),
                    () => ConnectAdvanced(parent.GoogleOwnerDialog(this, DesktopClient.Bundled(Provider.Google)!, mailbox)), SettingsIcon));
            }
            if (!DesktopClient.HostedGoogle)
                setup.Children.Add(ActionButton(L("Google Personal mode", "الوضع الشخصي في Google"), () =>
                    ConnectAdvanced(parent.ClientSetup(this, Provider.Google, new Account { Provider = Provider.Google, PersonalOAuth = true }, "")), SettingsIcon));
            setup.Children.Add(ActionButton(L("Gmail with an app password", "Gmail بكلمة مرور تطبيق"), () =>
                ConnectAdvanced(parent.GmailSetup(this, "")), MailIcon));
            foreach (var account in Accounts.Where(x => x.PersonalOAuth && x.Provider == Provider.Google && !DesktopClient.IsMailboxClient(x.ClientId)))
                setup.Children.Add(ActionButton(L("Replace registration for ", "استبدال تسجيل ") + account.Address, () =>
                    ConnectAdvanced(parent.ClientSetup(this, Provider.Google, account)), SettingsIcon));
            foreach (var provider in new[] { Provider.Microsoft, Provider.Google })
                if (!DesktopClient.HostedGoogle || DesktopClient.Bundled(provider) == null)
                    setup.Children.Add(ActionButton(provider + " · " + L("Sign-in setup", "إعداد تسجيل الدخول"),
                        () => parent.ClientSetup(this, provider).ShowDialog(), SettingsIcon));
            Add(new Expander
            {
                Name = "AdvancedProviders",
                Header = L("Advanced provider settings", "إعدادات المزوّد المتقدمة"),
                Content = setup
            }.Space(0, 16, 0, 0));
        }
        void RemoveAccount(Account a)
        {
            if (parent.syncer.Busy(a.Id) || parent.importing || parent.OwnedWindows.OfType<ComposeWindow>().Any())
            {
                notice.Text = L("Finish sync or import and close open drafts first.", "أكمل المزامنة أو الاستيراد وأغلق المسودات أولاً.");
                return;
            }
            if (!Dialogs.Confirm(this, L("Remove account?", "إزالة الحساب؟"), a.Address + "\n\n" +
                L("This removes credentials, downloaded mail, provider calendar copies and pending server changes from this device. Local drafts and local-only sent copies are retained. The provider mailbox is unchanged. Export POP mail before removing a POP account.",
                  "يزيل هذا بيانات الاعتماد والبريد المنزّل ونسخ تقويم المزوّد والتغييرات المعلقة من الجهاز. تبقى المسودات والنسخ المرسلة المحلية. لن تتغير علبة المزوّد. صدّر بريد POP قبل إزالة الحساب."), DeleteText))
                return;
            Dialogs.Guard(this, () =>
            {
                db.RemoveAccount(a.Id);
                parent.syncer.Sessions.Forget(a.Id);
                parent.accounts = db.Accounts();
                void Purge(Preferences options)
                {
                    options.Favorites.RemoveAll(x => x.Account == a.Id);
                    options.HiddenCalendars.Remove(a.Id);
                    options.Rules.RemoveAll(x => x.Account == a.Id);
                    options.Signatures.RemoveAll(x => x.Account == a.Id);
                    if (options.DefaultAccount == a.Id)
                        options.DefaultAccount = Accounts.FirstOrDefault()?.Id ?? "";
                }
                Purge(parent.prefs);
                Purge(edit);
                db.Save(parent.prefs);
                parent.account = Ids.All;
                parent.folder = Folders.Inbox;
                parent.RefreshShell();
                ShowSection(selected);
            });
        }
        void VacationPage()
        {
            Section(L("Provider automatic replies", "الردود التلقائية لدى المزوّد"),
                L("This updates your provider directly. Replies to external mail are restricted to contacts. Your provider may support additional restrictions.",
                "يُحدّث هذا إعدادات المزوّد مباشرة. تقتصر الردود الخارجية على جهات الاتصال. قد يدعم المزوّد قيودًا إضافية."));
            var options = Accounts.Where(a => a.OAuth && a.VacationPermission && a.Enabled).ToList();
            if (options.Count == 0)
            {
                Add(Note(L("Connect a Microsoft or Google account and grant the automatic reply permission.", "اربط حساب Microsoft أو Google وامنح إذن الرد التلقائي.")),
                    ActionButton(L("Manage accounts", "إدارة الحسابات"), () => ShowSection("accounts"), SettingsIcon));
                return;
            }
            var account = Choice(options.Select(a => a.Address));
            var enabled = Tick(L("Enable automatic replies", "تمكين الردود التلقائية"), false);
            var reply = Box("", true);
            Button update = null!;
            update = ActionButton(L("Update on provider", "تحديث لدى المزوّد"), () => ApplyVacation(), SyncIcon, true);
            async void ApplyVacation()
            {
                var a = options[account.SelectedIndex];
                bool send = enabled.IsChecked == true;
                if (parent.prefs.Offline || edit.Offline)
                {
                    notice.Text = L("Go online first.", "اتصل أولاً.");
                    return;
                }
                if (send && string.IsNullOrWhiteSpace(reply.Text))
                {
                    notice.Text = L("Enter your reply.", "اكتب ردك.");
                    return;
                }
                if (!Dialogs.Confirm(this, a.Address, send ? L("Turn on automatic replies now?", "تفعيل الردود التلقائية الآن؟") : L("Turn off automatic replies?", "إيقاف الردود التلقائية؟")))
                    return;
                processing = true;
                update.IsEnabled = false;
                try
                {
                    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var api = await parent.syncer.Sessions.Get(a, cancel.Token);
                    await CalendarSync.Vacation(api, send, reply.Text, cancel.Token);
                    Dialogs.Info(this, a.Address, L("Provider settings updated.", "تم تحديث إعدادات المزوّد."));
                }
                catch (Exception ex) { notice.Text = Problems.Describe(ex); }
                finally { processing = false; update.IsEnabled = true; }
            }
            Add(Field(L("Account", "الحساب"), account), enabled, Field(L("Reply text", "نص الرد"), reply), update);
        }
        void SnippetPage(bool signature)
        {
            var list = signature ? edit.Signatures : edit.Templates;
            void EditText(Snippet? previous)
            {
                var s = new Sheet(this, signature ? L("Signature", "التوقيع") : L("Email template", "قالب البريد"), 540);
                var title = Box(previous?.Name ?? "");
                var text = Box(previous?.Text ?? "", true);
                text.Height = 150;
                title.MaxLength = 90;
                string[] ids = [Ids.All, .. Accounts.Select(a => a.Id)];
                var account = Choice(ids.Select(parent.AccountTitle), Math.Max(0, Array.IndexOf(ids, previous?.Account ?? edit.DefaultAccount)));
                var def = Tick(L("Use automatically for this account", "استخدام تلقائي لهذا الحساب"), previous?.Default == true);
                s.Add(Field(L("Name", "الاسم"), title));
                if (signature)
                    s.Add(Field(L("Account", "الحساب"), account), def);
                s.Add(Field(L("Text", "النص"), text));
                s.Submit = () =>
                {
                    if (title.Text.Trim() == "" || text.Text.Trim() == "")
                        throw new UserProblem(L("Enter a name and text.", "أدخل الاسم والنص."));
                    string id = signature ? ids[account.SelectedIndex] : "";
                    if (previous != null)
                        list.Remove(previous);
                    if (def.IsChecked == true)
                        for (int i = 0; i < list.Count; i++)
                            if (list[i].Account == id)
                                list[i] = list[i] with
                                {
                                    Default = false
                                };
                    list.Add(new Snippet(previous?.Id ?? Ids.New(), title.Text.Trim(), text.Text, id, signature && def.IsChecked == true));
                    return Task.FromResult(true);
                };
                if (s.ShowDialog() == true)
                    ShowSection(selected);
            }
            Add(Note(signature ? L("Choose a default per account or insert a signature from the compose toolbar.", "اختر توقيعًا افتراضيًا لكل حساب أو أدخله من شريط الإنشاء.") :
                L("Insert reusable text when composing a message.", "أدرج نصًا قابلًا لإعادة الاستخدام عند إنشاء الرسائل.")),
                ActionButton(signature ? L("New signature", "توقيع جديد") : L("New template", "قالب جديد"), () => EditText(null), Plus, true));
            foreach (var item in list)
            {
                var row = Cols(-2, -1, -1);
                var text = V(Txt(item.Name, 15, "Text", true, true), Txt(Clean(item.Text, 180), 13, "Muted", false, true));
                if (signature)
                    text.Children.Add(Txt(parent.AccountTitle(item.Account) + (item.Default ? " · " + L("Default", "افتراضي") : ""), 12, "AccentText"));
                text.Pos(row);
                IB(Edit, L("Edit", "تعديل"), () => EditText(item)).Pos(row, 1);
                IB(TrashIcon, DeleteText, () => { list.Remove(item); ShowSection(selected); }, 15, 34, "Danger").Pos(row, 2);
                Add(Card(row, 6, 12).Space(0, 9, 0, 0));
            }
        }
        void Categories()
        {
            Section(L("Color categories", "فئات الألوان"));
            var name = Box();
            name.MaxLength = 44;
            var palette = new[] { "#0F6CBD", "#00786A", "#89509B", "#BC3450", "#B05D12", "#383CB5", "#687720" };
            var choose = new ComboBox { MinWidth = 91 };
            foreach (string c in palette)
                choose.Items.Add(new Border { Background = Solid(c), Width = 50, Height = 19, CornerRadius = new CornerRadius(4) });
            choose.SelectedIndex = 0;
            var fields = Cols(-2, -1, -1);
            name.Named(L("Name", "الاسم")).Pos(fields);
            choose.Space(8, 0, 8, 0).Pos(fields, 1);
            Btn(L("Add", "إضافة"), () =>
            {
                if (name.Text.Trim() == "" || edit.Categories.Any(c => c.Name.Equals(name.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                {
                    notice.Text = L("Enter a new category name.", "أدخل اسم فئة جديدًا.");
                    return;
                }
                edit.Categories.Add(new Category(name.Text.Trim(), palette[choose.SelectedIndex]));
                ShowSection(selected);
            }, Plus, true).Pos(fields, 2);
            Add(fields.Space(0, 4, 0, 9));
            foreach (var c in edit.Categories)
            {
                var row = Cols(29, -2, -1);
                new Border { Background = Solid(c.Color), Width = 17, Height = 17, CornerRadius = new CornerRadius(4) }.Pos(row);
                Txt(c.Name).Space(7, 0, 4, 0).Pos(row, 1);
                IB(TrashIcon, DeleteText, () => { edit.Categories.Remove(c); ShowSection(selected); }, 14, 32, "Danger").Pos(row, 2);
                Add(row.Space(0, 3, 0, 3));
            }
            Add(Note(L("Removing a category from this list keeps its name on previously categorized mail.", "تظل أسماء الفئات المحذوفة على الرسائل المصنفة سابقًا.")));
        }
        void Junk()
        {
            Add(Note(L("Enter one address or @domain per line. Safe entries override blocked entries. Future messages from blocked senders move to Junk during local sync.",
                "أدخل عنوانًا أو ‎@نطاقًا في كل سطر. تتجاوز القائمة الآمنة الحظر. تنقل المزامنة المحلية الرسائل المستقبلية المحظورة إلى البريد غير الهام.")));
            void Entries(string label, List<string> values)
            {
                var b = Box(string.Join("\r\n", values), true, true);
                b.Height = 104;
                b.TextChanged += (_, _) =>
                {
                    values.Clear();
                    values.AddRange(b.Text.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Distinct(StringComparer.OrdinalIgnoreCase));
                };
                Add(Field(label, b));
            }
            Entries(L("Blocked senders and domains", "المرسلون والمجالات المحظورة"), edit.Block);
            Entries(L("Safe senders and domains", "المرسلون والمجالات الآمنة"), edit.Safe);
            Section(L("Focused Inbox overrides", "استثناءات علبة الوارد المركّز"));
            Entries(L("Always move to Focused", "النقل دومًا إلى المركّز"), edit.FocusedSenders);
            Entries(L("Always move to Other", "النقل دومًا إلى أخرى"), edit.OtherSenders);
        }
    }
}
