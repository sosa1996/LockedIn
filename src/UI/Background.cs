using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace LockedIn;

public sealed partial class MainWindow
{
    Synchronizer syncer = null!;
    readonly DispatcherTimer heartbeat = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer flushDelay = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
    CancellationTokenSource network = new();
    WindowsTray? tray;
    long nextFull, nextWake, nextUpdate;
    bool running, queued;
    readonly HashSet<string> backfill = [];
    int reportingMail;
    bool closing;
    readonly List<string> activity = [];
    DateTime lastDay = DateTime.Today;
    long lastInteraction = Environment.TickCount64;
    long lastReclaim, allocatedAtReclaim, returnedAt;
    bool returnedPages;
    ReaderGraphics? readingGraphics;
    Task idleCleanup = Task.CompletedTask;

    internal void NoteActivity()
    {
        lastInteraction = Environment.TickCount64;
        returnedPages = false;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct HeapOptimization { public uint Version, Flags; }
    [DllImport("kernel32.dll")]
    static extern bool HeapSetInformation(IntPtr heap, int infoClass, ref HeapOptimization settings, nuint size);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    static extern bool K32EmptyWorkingSet(IntPtr process);

    bool Minimized => WindowState == WindowState.Minimized || !IsVisible;
    bool BusyForCleanup => closing || running || applyingSelection || importing || !CurrentQuery.IsCompleted ||
        !CurrentReading.IsCompleted || !CurrentPictures.IsCompleted || OwnedWindows.Count != 0 || currentProfile != null;

    internal Task ReclaimIdle(long now)
    {
        // Never replace visible pictures when the user is reading next to another app.
        long quiet = now - lastInteraction;
        if (quiet < 5000 || !idleCleanup.IsCompleted || BusyForCleanup) return idleCleanup;
        bool background = Minimized || !ReadingActive;
        bool burst = GC.GetGCMemoryInfo().TotalCommittedBytes >= 64L * 1024 * 1024;
        if (!Minimized && quiet < (background || burst ? 9000 : 20000)) return idleCleanup;
        bool images = Minimized && readingGraphics?.CanReduce == true;
        bool collect = lastReclaim == 0 || images ||
            now - lastReclaim >= (burst ? 20000 : 60000) && GC.GetTotalAllocatedBytes() - allocatedAtReclaim >= 16 * 1024 * 1024;
        bool release = background && !returnedPages && (returnedAt == 0 || now - returnedAt >= 60000);
        if (!collect && !release) return idleCleanup;
        if (collect)
        {
            lastReclaim = now;
            allocatedAtReclaim = GC.GetTotalAllocatedBytes();
        }
        idleCleanup = ReleaseAsync(lastInteraction, images, collect, release);
        return idleCleanup;
    }

    async Task ReleaseAsync(long interaction, bool images, bool collect, bool release)
    {
        if (images && readingGraphics != null) await readingGraphics.SleepImages(true);
        if (lastInteraction != interaction || BusyForCleanup) return;
        if (collect)
        {
            await Task.Run(async () =>
            {
                try { vault.ReleaseIdleCache(); }
                catch (Microsoft.Data.Sqlite.SqliteException) { return; }
                if (lifetime.IsCancellationRequested || lastInteraction != interaction) return;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                // WPF resources may still be waiting for finalization. Never
                // wait for finalizers on the UI thread.
                var info = GC.GetGCMemoryInfo();
                if (info.FinalizationPendingCount > 48 && info.HeapSizeBytes > 8 * 1024 * 1024)
                {
                    await Task.Delay(1200).ConfigureAwait(false);
                    if (lifetime.IsCancellationRequested || lastInteraction != interaction || running || closing) return;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                }
                const int HeapOptimizeResources = 3;
                var settings = new HeapOptimization { Version = 1 };
                _ = HeapSetInformation(IntPtr.Zero, HeapOptimizeResources, ref settings, (nuint)Marshal.SizeOf<HeapOptimization>());
            });
        }
        if (!release || lastInteraction != interaction || BusyForCleanup || !Minimized && ReadingActive) return;
        // Yield resident pages once per background period, at most once a
        // minute. This affects residency only. No quotas or repeated eviction
        // during sync, and no loss of selection, draft state or cached mail.
        returnedAt = Environment.TickCount64;
        returnedPages = true;
        _ = K32EmptyWorkingSet(GetCurrentProcess());
    }

    partial void StartServices()
    {
        syncer = new Synchronizer(vault);
        autoRead.Tick += AutoReadTick;
        if (TestMode)
            return;
        PreviewMouseDown += (_, _) => NoteActivity();
        PreviewMouseWheel += (_, _) => NoteActivity();
        PreviewKeyDown += (_, _) => NoteActivity();
        Activated += (_, _) => NoteActivity();
        Activated += (_, _) => ScheduleSeen();
        Deactivated += (_, _) => { autoRead.Stop(); NoteActivity(); };
        flushDelay.Tick += (_, _) => { flushDelay.Stop(); _ = RunSync(false, false); };
        NetworkChange.NetworkAvailabilityChanged += Availability;
        StartHousekeeping();
        if (!prefs.Offline && accounts.Count > 0)
            _ = RunSync(true, false);
        _ = Task.Run(() => DesktopIntegration.CollectPackages(DesktopIntegration.Packages, null));
        ScheduleUpdates();
    }

    internal void StartHousekeeping()
    {
        if (heartbeat.IsEnabled) return;
        nextUpdate = Now + 86400;
        heartbeat.Tick += Heartbeat;
        heartbeat.Start();
    }
    partial void StopServices()
    {
        closing = true;
        StopReading();
        updateJob?.Cancel();
        network.Cancel();
        if (!TestMode && readyUpdate is { } update)
        {
            try
            {
                DesktopIntegration.RunStaged(update.File, update.Info);
            }
            catch (Exception ex) { MessageBox.Show(Problems.Describe(ex), AppTitle); }
        }
        NetworkChange.NetworkAvailabilityChanged -= Availability;
        foreach (var t in new[] { heartbeat, flushDelay, autoRead, searchDelay, resizeDelay, toastTimer })
            t.Stop();
        suggestions.IsOpen = false;
        tray?.Dispose();
    }
    partial void BeforeClose(CancelEventArgs e)
    {
        if (applyingSelection)
        {
            e.Cancel = true;
            Toast(L("Finish updating the selected messages before closing.", "انتظر اكتمال تحديث الرسائل المحددة قبل الإغلاق."));
            return;
        }
        if (closing)
            return;
        foreach (var compose in OwnedWindows.OfType<Window>().Where(w => w is IDraftWindow).OfType<IDraftWindow>().ToList())
        {
            try
            {
                compose.Persist();
            }
            catch (Exception ex) { Dialogs.Info(this, AppTitle, Problems.Describe(ex)); e.Cancel = true; return; }
        }
        if (vault.Value<long>("SELECT 1 FROM letters WHERE delivery=2 LIMIT 1") == 1 && !TestMode)
        {
            if (!Dialogs.Confirm(this, L("Mail is being sent", "جارٍ إرسال البريد"),
                L("Closing now may interrupt delivery. On restart, check Sent Items before retrying.", "قد يؤدي الإغلاق الآن إلى مقاطعة الإرسال. تحقق من العناصر المرسلة قبل إعادة المحاولة عند البدء مجددًا."), CloseText))
            {
                e.Cancel = true;
                return;
            }
        }
        closing = true;
    }
    void Availability(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable && !closing)
            Dispatcher.InvokeAsync(() => { if (!prefs.Offline && !closing) _ = RunSync(true, false); });
    }
    partial void NetworkChanged()
    {
        pendingOlder = null;
        if (string.IsNullOrEmpty(prefs.UpdateFolder))
        {
            if (prefs.Offline && readyUpdate == null) CancelUpdate();
            ScheduleUpdates();
        }
        network.Cancel();
        network.Dispose();
        network = new CancellationTokenSource();
        if (!prefs.Offline && !TestMode)
            _ = RunSync(true, false);
    }
    void Heartbeat(object? sender, EventArgs e)
    {
        if (closing || applyingSelection)
            return;
        try
        {
            _ = ReclaimIdle(Environment.TickCount64);
            if (Now >= nextWake)
            {
                nextWake = Now + 25;
                var wake = vault.Wake(Now);
                if (wake.Count > 0)
                {
                    Notify(L("Mail reminders", "تذكيرات البريد"), L($"{wake.Count} messages are due.", $"حان موعد {wake.Count} رسالة."));
                    if (page == Page.Mail)
                        Reload(Selected?.Id);
                }
                CheckOrganizerReminders();
                if (lastDay != DateTime.Today)
                {
                    lastDay = DateTime.Today;
                    DrawDay();
                    if (page != Page.Mail)
                        DrawPage();
                }
            }
            if (!TestMode && Now >= nextUpdate)
            {
                _ = CheckPackageAsync(prefs.UpdateFolder, UpdateAction.Automatic);
            }
            if (prefs.Offline || accounts.Count == 0 || running || olderRequest != null)
                return;
            if (Now >= nextFull)
            {
                _ = RunSync(true, false);
            }
            else if (!queued && backfill.Count > 0 && Now >= nextFill)
                _ = RunSync(true, false, continuing: true);
            else if (queued || vault.HasDue())
                _ = RunSync(false, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Toast(Problems.Describe(ex)); }
    }
    long nextFill;
    partial void QueueSync()
    {
        if (prefs.Offline || TestMode)
            return;
        queued = true;
        flushDelay.Stop();
        flushDelay.Start();
    }
    partial void SyncNow()
    {
        if (accounts.Count == 0)
        {
            AccountEditor();
            return;
        }
        if (prefs.Offline)
        {
            Toast(L("Work offline is on.", "وضع العمل دون اتصال مفعّل."), L("Go online", "الاتصال"), ToggleOffline);
            return;
        }
        if (TestMode)
            return;
        if (running)
        {
            Toast(L("Sync in progress", "المزامنة قيد التقدم"));
            return;
        }
        _ = RunSync(true, true);
    }
    void ReportMail()
    {
        if (Interlocked.Exchange(ref reportingMail, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref reportingMail, 0);
            if (running && !closing && !prefs.Offline && CurrentQuery.IsCompleted && olderRequest == null)
                RefreshReceivedMail();
        }, DispatcherPriority.Background);
    }
    async Task RunSync(bool pull, bool manual, bool continuing = false)
    {
        if (running || closing || prefs.Offline || TestMode)
            return;
        if (olderRequest != null)
        {
            if (pull) nextFull = Now;
            else queued = true;
            return;
        }
        var ct = network.Token;
        running = true;
        queued = false;
        try
        {
            if (pull && !continuing)
            {
                nextFull = Now + Math.Clamp(prefs.Interval, 1, 120) * 60L;
                if (manual)
                    Toast(L("Syncing mail…", "جارٍ مزامنة البريد…"));
            }
            var plan = prefs.Copy();
            // Continuing an unfinished mailbox should never reset the regular
            // refresh clock or make every other account contact its server.
            var senders = pull ? MailCache.SyncTargets(accounts, continuing ? backfill : null)
                : accounts.Where(a => a.Enabled && (vault.Due(a.Id).Count > 0 || vault.PendingFor(a.Id).Count > 0)).ToList();
            if (pull) backfill.Clear();
            using var concurrency = new SemaphoreSlim(3, 3);
            var work = senders.Select(a => Task.Run(async () =>
            {
                await concurrency.WaitAsync(ct);
                try
                {
                    return await syncer.Run(a, plan, pull, manual, ct, pull ? ReportMail : null);
                }
                finally { concurrency.Release(); }
            }, ct)).ToList();
            var results = await Task.WhenAll(work);
            if (closing || ct.IsCancellationRequested)
                return;
            int changes = 0, newItems = 0, issues = 0;
            foreach (var r in results.OfType<SyncResult>())
            {
                changes += r.Modified;
                newItems += r.NewMail;
                issues += r.Problems.Length;
                if (pull && r.More)
                {
                    backfill.Add(r.Account);
                    nextFill = Now + 6;
                }
            }
            if (page == Page.Mail && !applyingSelection && SelectedCount <= 1)
            {
                if (changes > 0 || vault.HasDue() || issues > 0 || manual)
                    RefreshReceivedMail();
                else if (pull && ShowMailFolders)
                    await UpdateFoldersAsync(FolderAccounts(), listGeneration);
            }
            else if (page == Page.Calendar && pull)
                DrawPage();
            if (prefs.MyDay && pull)
                DrawDay();
            if (newItems > 0)
                Notify(AppTitle, L($"{newItems} new unread messages", $"لديك {newItems} رسائل جديدة غير مقروءة"));
            if (issues > 0)
                Toast(L("Some changes need attention.", "تحتاج بعض التغييرات إلى مراجعة."), L("Details", "التفاصيل"), () => Activity(), 8);
            else if (manual)
                Toast(L("Sync finished", "اكتملت المزامنة"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (!closing) Toast(Problems.Describe(ex)); }
        finally
        {
            running = false;
            if (pendingOlder is { } request)
            {
                pendingOlder = null;
                if (!closing && !prefs.Offline && page == Page.Mail && request == ActiveQuery())
                {
                    var refresh = CurrentQuery;
                    await refresh;
                    if (!closing && !prefs.Offline && request == ActiveQuery())
                    {
                        PageButton();
                        RequestMoreMail();
                    }
                }
            }
        }
    }
    void EnsureTray()
    {
        if (tray != null || TestMode)
            return;
        tray = new WindowsTray(this, AppTitle, ShowFromTray,
            () => { if (IsVisible && tray != null) tray.Visible = false; },
            [
                (L("Open LockedIn", "فتح LockedIn"), ShowFromTray),
                (NewMailText, () => { ShowFromTray(); Compose(); }),
                (L("Sync", "مزامنة"), () => SyncNow()),
                (L("Exit", "خروج"), () => { ShowFromTray(); Close(); })
            ]);
    }
    partial void MinimizeToTray()
    {
        EnsureTray();
        if (tray == null)
            return;
        tray.Visible = true;
        if (tray.Visible) Hide();
    }
    void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (tray != null)
            tray.Visible = false;
    }
    void Notify(string title, string body)
    {
        activity.Insert(0, DateTime.Now.ToString("t") + "  " + title + " · " + body);
        if (activity.Count > 24)
            activity.RemoveAt(activity.Count - 1);
        if (TestMode || !prefs.Notifications)
            return;
        if (IsActive)
            Toast(body);
        else
        {
            EnsureTray();
            tray?.ShowBalloonTip(title, body);
        }
        if (prefs.Sounds)
            System.Media.SystemSounds.Asterisk.Play();
    }
    partial void Activity()
    {
        var s = new Sheet(this, L("Reminders and sync activity", "التذكيرات ونشاط المزامنة"), 550);
        s.ReadOnly();
        if (accounts.Count == 0)
            s.Add(Note(L("No accounts connected.", "لا توجد حسابات متصلة.")));
        foreach (var a in accounts)
        {
            var state = vault.Get<SyncResult>("status", a.Id);
            var label = syncer.Busy(a.Id) ? L("Syncing…", "جارٍ التزامن…") : !a.Enabled ? L("Paused", "متوقف مؤقتًا") :
                state == null ? L("No sync yet", "لم تتم المزامنة بعد") : When(state.Completed);
            int pending = vault.PendingFor(a.Id).Count;
            s.Add(Txt(a.Address, 15, "Text", true), Note(label + " · " + L($"{pending} pending changes", $"تغييرات معلقة {pending}")));
            if (pending > 0)
                s.Add(Outline(L("Review pending changes", "مراجعة التغييرات المعلقة"), () => ReviewChanges(s, a)).Space(0, 1, 0, 8));
            if (a.OAuth && syncer.Sessions.NeedsSignIn(a.Id))
                s.Add(Outline(L("Sign in again", "تسجيل الدخول مجددًا"), () =>
                {
                    s.Close();
                    ShowConnection(this, ReconnectDialog(this, a));
                }, SyncIcon).Space(0, 1, 0, 8));
            if (state != null)
            foreach (string issue in state.Problems)
                s.Add(Txt(issue, 13, "Danger", false, true).Space(0, 0, 0, 6));
            s.Add(Line().Space(0, 5, 0, 12));
        }
        if (activity.Count != 0)
            s.Add(Txt(L("Recent notifications", "الإشعارات الأخيرة"), 15, "Text", true));
        foreach (string text in activity)
            s.Add(Note(text));
        if (accounts.Count > 0)
            s.Buttons.Children.Insert(0, Btn(L("Sync now", "مزامنة الآن"), () => { s.Close(); SyncNow(); }, SyncIcon, true).Space(0, 0, 8, 0));
        s.ShowDialog();
    }
    void ReviewChanges(Sheet parent, Account a)
    {
        var list = vault.PendingFor(a.Id);
        if (list.Count == 0)
        {
            parent.Close();
            return;
        }
        var sheet = new Sheet(parent, L("Pending changes", "التغييرات المعلقة"), 540, L("Stop retrying", "إيقاف المحاولات"));
        sheet.Add(Txt(a.Address, 15, "Text", true), Note(L(
            $"Stop retrying all {list.Count} changes for this account? Your next sync will restore server state where available. Already applied changes cannot be undone. Drafts and queued sends are unaffected.",
            $"هل تريد إيقاف محاولات تطبيق كل التغييرات المعلقة وعددها {list.Count} لهذا الحساب؟ ستستعيد المزامنة التالية حالة الخادم حيثما أمكن. لا يمكن التراجع عن التغييرات التي طُبقت. لن تتأثر المسودات أو الرسائل بانتظار الإرسال.")));
        foreach (var p in list.Take(40))
        {
            var description = p.Change switch
            {
                Change.Flag => p.Value == "1" ? L("Flag", "تعليم") : L("Unflag", "إلغاء العلامة"),
                Change.Read => p.Value == "1" ? L("Mark read", "تحديد كمقروء") : L("Mark unread", "تحديد كغير مقروء"),
                Change.Move => L("Move to ", "نقل إلى ") + Folders.Title(p.Value),
                _ => L("Create folder ", "إنشاء مجلد ") + p.Value
            };
            sheet.Add(Txt(description, 14, "Text", true, true));
            if (p.Letter != 0)
                sheet.Add(Note(vault.LetterById(p.Letter)?.Line2 ?? ""));
        }
        if (list.Count > 40)
            sheet.Add(Note(L($"And {list.Count - 40} more…", $"و{list.Count - 40} أخرى…")));
        sheet.Submit = () =>
        {
            if (running || syncer.Busy(a.Id))
                throw new UserProblem(L("Wait for the current sync to finish.", "انتظر انتهاء المزامنة الجارية."));
            vault.StopRetrying(a.Id, list);
            return Task.FromResult(true);
        };
        if (sheet.ShowDialog() == true)
        {
            parent.Close();
            nextFull = 0;
        }
    }
    void AutoReadTick(object? sender, EventArgs e)
    {
        try { MarkViewed(ReadingActive); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Toast(Problems.Describe(ex)); }
    }
    partial void CheckOrganizerReminders();
}
internal interface IDraftWindow
{
    void Persist();
}
