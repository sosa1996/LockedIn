using Microsoft.Win32;

namespace LockedIn;

public sealed partial class MainWindow
{
    internal sealed partial class SettingsDialog
    {
        void CalendarOptions()
        {
            Section(L("Calendar view", "عرض التقويم"));
            Add(Choice(Enum.GetValues<CalendarView>().Select(ViewName), (int)edit.CalendarView, i => edit.CalendarView = (CalendarView)i),
                Tick(L("Start week on Sunday", "بدء الأسبوع يوم الأحد"), edit.SundayFirst, v => edit.SundayFirst = v),
                Field(L("Default reminder", "التذكير الافتراضي"), Choice(AlertTimes.Select(AlertTitle), Array.IndexOf(AlertTimes, edit.DefaultAlert), i => edit.DefaultAlert = AlertTimes[i])));
            Section(L("Connected calendars", "التقويمات المتصلة"), L("For accounts with calendar permission, sync the primary calendar from 90 days ago to 365 days ahead. Create events online or keep them on a local calendar.",
                "للحسابات التي مُنِحت إذن التقويم، تتم مزامنة التقويم الأساسي من ٩٠ يومًا مضت وحتى ٣٦٥ يومًا قادمة. أنشئ الأحداث عبر الإنترنت أو احتفظ بها في تقويم محلي."));
            Add(Tick(L("Sync calendars with mail", "مزامنة التقويم مع البريد"), edit.RemoteCalendar, b => edit.RemoteCalendar = b),
                ActionButton(L("Manage accounts", "إدارة الحسابات"), () => ShowSection("accounts"), SettingsIcon));
        }
        void Contacts()
        {
            Section(L("Display and suggestions", "العرض والاقتراحات"));
            Add(Tick(L("Sort contacts by last name", "فرز جهات الاتصال باسم العائلة"), edit.SortSurname, b => edit.SortSurname = b),
                Tick(L("Suggest contacts and recent senders as I type", "اقتراح جهات الاتصال والمرسلين الجدد أثناء الكتابة"), edit.SuggestMail, b => edit.SuggestMail = b),
                Note(L("Contacts, groups and autocomplete are local. Searching and completing addresses makes no directory requests.",
                    "جهات الاتصال والمجموعات والإكمال التلقائي محلية. لا تُجرى أي طلبات لدليل خارجي.")));
        }
        void Privacy()
        {
            Section(L("Email content", "محتوى البريد"), L("Images can tell the hosting site your IP address and when you opened a message. Known tracking pixels stay blocked. Messages cannot run JavaScript.",
                "قد يرى موقع الصور عنوان IP ووقت فتح الرسالة. تبقى بكسلات التتبع المعروفة محظورة. لا تستطيع الرسائل تشغيل JavaScript."));
            var listed = Tick(L("Limit automatic pictures to my Safe Senders list", "قصر عرض الصور تلقائيًا على قائمة المرسلين الآمنين"), edit.ListedPicturesOnly, value => edit.ListedPicturesOnly = value);
            listed.IsEnabled = edit.SafePictures;
            Add(Tick(L("Show pictures and backgrounds in verified mail", "عرض الصور والخلفيات في الرسائل الموثّقة"), edit.SafePictures,
                value => { edit.SafePictures = value; listed.IsEnabled = value; }), listed);
            Add(Note(L("Gmail or Microsoft must verify the sender’s domain. If a message can’t be verified, choose Show content to load it once.",
                "يجب أن يتحقق Gmail أو Microsoft من نطاق المرسل. إن تعذّر التحقق، اختر إظهار المحتوى لتحميلها مرة واحدة.")));
            Add(ActionButton(L("Manage Safe Senders", "إدارة المرسلين الآمنين"), () => ShowSection("junk"), SettingsIcon));
            Section(L("Data on this device", "البيانات على هذا الجهاز"), L("The cache and search index are encrypted. Windows protects the key and credentials for your profile. Exported files and printouts are outside this protection. Never open an attachment you do not trust.",
                "يتم تشفير الذاكرة المؤقتة وفهرس البحث. يحمي Windows المفتاح وبيانات الاعتماد لملفك. لا تشمل الحماية الملفات المصدرة أو المطبوعات. لا تفتح مرفقات غير موثوقة."));
            Add(Note(db.Engine));
            Section(L("Network access", "الوصول إلى الشبكة"), L("Mail travels directly between this device and your configured providers. LockedIn has no ads, analytics, developer relay or remote image proxy. OAuth sign-in uses your default browser. Windows may contact certificate services to verify TLS.",
                "ينتقل البريد مباشرة بين جهازك والمزوّدين المحددين. لا توجد إعلانات أو تحليلات أو خادم وسيط. يستخدم OAuth متصفحك الافتراضي. قد يتصل Windows بخدمات الشهادات للتحقق من TLS."));
            Add(ActionButton(L("Storage and offline", "التخزين ودون اتصال"), () => ShowSection("storage"), "\uE74E"));
        }
        void Storage()
        {
            var count = db.Value<long>("SELECT COUNT(*) FROM letters");
            Section(L("Local storage", "التخزين المحلي"), L($"{count:N0} messages · ", "عدد الرسائل " + count + " · ") + SizeString(new FileInfo(db.FilePath).Length));
            Add(Note(L("LockedIn keeps the last six months of mail on this PC for offline reading and search. Scroll down while online to download older mail. Previously downloaded messages stay available.",
                "يحتفظ التطبيق ببريد آخر ستة أشهر على هذا الجهاز للقراءة والبحث دون اتصال. مرّر للأسفل أثناء الاتصال لتنزيل البريد الأقدم. تبقى الرسائل المنزّلة سابقًا متاحة.")),
                Tick(L("Work offline", "العمل دون اتصال"), edit.Offline, b => edit.Offline = b));
            int[] intervals = [1, 2, 5, 10, 15, 30, 60, 120];
            int[] sizes = [10, 25, 50, 100, 200, 250];
            Add(Field(L("Check for new mail", "البحث عن بريد جديد"), Choice(intervals.Select(n => L($"Every {n} min", $"كل {n} دقيقة")), Array.IndexOf(intervals, edit.Interval), i => edit.Interval = intervals[i])),
                Field(L("Messages per sync batch", "عدد الرسائل لكل دفعة مزامنة"), Choice(sizes.Select(n => n.ToString()), Array.IndexOf(sizes, edit.BatchSize), i => edit.BatchSize = sizes[i])));
            Section(L("Manage cache", "إدارة التخزين المؤقت"), L("Clearing removes downloaded mail and its local flags, reminders and labels. Sync restores the last six months. Scroll to download older mail again. Drafts, queued messages, POP mail and imports stay on this PC.",
                "يؤدي المسح إلى إزالة البريد المنزّل وعلاماته وتذكيراته وتسمياته المحلية. تستعيد المزامنة آخر ستة أشهر. مرّر لتنزيل البريد الأقدم مجددًا. تبقى المسودات والرسائل المعلّقة وبريد POP والرسائل المستوردة على الجهاز."));
            Add(ActionButton(L("Clear local cache", "مسح الذاكرة المؤقتة"), () => ClearDownloaded(), TrashIcon));
            Section(L("Backup and restore", "النسخ الاحتياطي والاستعادة"), L("Backups contain preferences, templates, rules and signatures. They exclude passwords, connected accounts and mail. Restore with this Windows profile.",
                "تشمل النسخة الإعدادات والقوالب والقواعد والتواقيع من دون كلمات المرور أو الحسابات أو البريد. استعدها من ملف تعريف Windows نفسه."));
            var row = new WrapPanel();
            row.Children.Add(ActionButton(L("Back up settings", "نسخ الإعدادات احتياطيًا"), () =>
            {
                var picker = new SaveFileDialog { FileName = "LockedIn-settings.lockedin", Filter = "LockedIn (*.lockedin)|*.lockedin" };
                if (picker.ShowDialog(this) == true)
                    Dialogs.Guard(this, () => { db.BackupPreferences(picker.FileName, edit); Dialogs.Info(this, SettingsText, L("Backup saved.", "تم حفظ النسخة الاحتياطية.")); });
            }, "\uE74E"));
            row.Children.Add(ActionButton(L("Restore settings", "استعادة الإعدادات"), () =>
            {
                var picker = new OpenFileDialog { Filter = "LockedIn (*.lockedin)|*.lockedin" };
                if (picker.ShowDialog(this) == true)
                    Dialogs.Guard(this, () =>
                    {
                        var restored = db.ReadBackup(picker.FileName);
                        // Never import a release source or override the update choice on this PC.
                        restored.CheckUpdates = edit.CheckUpdates;
                        restored.UpdateFolder = edit.UpdateFolder;
                        restored.UpdatePolicySet = true;
                        if (Dialogs.Confirm(this, SettingsText, L("Review the restored preferences before saving. This PC’s update settings will stay the same.", "راجع التفضيلات المستعادة قبل الحفظ. ستبقى إعدادات التحديث لهذا الكمبيوتر كما هي.")))
                        {
                            edit = restored;
                            ShowSection(selected);
                        }
                    });
            }, "\uE777"));
            Add(row);
        }
        async void ClearDownloaded()
        {
            if (parent.running || parent.importing || parent.syncer.Running)
            {
                notice.Text = L("Wait for the current sync or import to finish.", "انتظر انتهاء المزامنة أو الاستيراد.");
                return;
            }
            if (!Dialogs.Confirm(this, L("Clear cache?", "مسح الذاكرة المؤقتة؟"),
                L("Downloaded mail and local changes on those copies will be removed. This cannot be undone.", "سيتم حذف البريد المنزّل وتعديلاته المحلية. لا يمكن التراجع عن ذلك."), DeleteText))
                return;
            processing = true;
            parent.heartbeat.Stop();
            parent.flushDelay.Stop();
            IsEnabled = false;
            try
            {
                var removed = await Task.Run(db.ClearCache);
                parent.DrawPage();
                ShowSection(selected);
                notice.Text = L($"Removed {removed} cached messages.", $"تم مسح {removed} رسالة.");
            }
            catch (Exception ex) { notice.Text = Problems.Describe(ex); }
            finally { processing = false; IsEnabled = true; if (!parent.TestMode) parent.heartbeat.Start(); }
        }
        void Shortcuts()
        {
            Add(Tick(L("Enable keyboard shortcuts", "تمكين اختصارات لوحة المفاتيح"), edit.Shortcuts, b => edit.Shortcuts = b));
            Section(L("Navigation and mail", "التنقل والبريد"));
            (string Key, string Name)[] keys = [
                ("Ctrl+1 / 2 / 3 / 4",string.Join(" · ",MailText,CalendarText,PeopleText,TasksText)),
                ("Ctrl+E",SearchText),("Ctrl+N",L("New item","عنصر جديد")),("Ctrl+O",L("Open mail files","فتح ملفات بريد")),
                ("Ctrl+R",L("Reply","رد")),("Ctrl+Shift+R",L("Reply all","رد على الكل")),("Ctrl+F",L("Forward","إعادة توجيه")),
                ("Ctrl+Q / Ctrl+U",L("Read / unread","مقروء / غير مقروء")),("Ctrl+Shift+V",L("Move to folder","نقل إلى مجلد")),
                ("Ctrl+Shift+G",L("Set reminder","تعيين تذكير")),("Ctrl+A",L("Select all loaded","تحديد كل المحمّلة")),
                ("Backspace",Folders.Title(Folders.Archive)),("Delete",DeleteText),("Ctrl+P",L("Print","طباعة")),
                ("Ctrl+S",L("Export EML or save draft","تصدير EML أو حفظ مسودة")),("Ctrl+Enter",L("Send in editor","إرسال في المحرر")),
                ("Ctrl+B / I / U",L("Bold / italic / underline","غامق / مائل / تسطير")),
                ("Enter",L("Open message","فتح رسالة")),("F9",L("Sync","مزامنة")),("F1",L("Help","المساعدة")),("Ctrl+F1",L("Toggle ribbon","تبديل الشريط"))];
            foreach (var (key, name) in keys)
            {
                var g = Cols(-2, -1);
                Txt(name, 14, "Text", false, true).Pos(g);
                var command = Txt(key, 13, "Muted", true);
                command.FlowDirection = FlowDirection.LeftToRight;
                command.Pos(g, 1);
                Add(g.Space(0, 7, 0, 6), Line());
            }
        }
    }
}
