namespace LockedIn;

public sealed partial class MainWindow
{
    // Production always uses the dedicated client with address filtering. An
    // offline test window can inject an in-memory handler, never the live client.
    internal HttpClient? PictureFixture { get; set; }
    internal Task CurrentPictures { get; private set; } = Task.CompletedTask;

    static string TrustPictureNotice(string address) => address + "\n\n" +
        L("Add this address to Safe Senders and show pictures from authenticated messages. Image sites may see your IP address and when you read mail.",
            "أضف العنوان إلى المرسلين الآمنين واعرض الصور من الرسائل الموثّقة. قد ترى مواقع الصور عنوان IP ووقت القراءة.");

    void ConfigurePictures(Window owner, Grid view, StackPanel header, ParsedMail mail, ReaderGraphics graphics)
    {
        var message = mail.Summary;
        var previewToken = owner == this ? reading?.Token ?? lifetime.Token : lifetime.Token;
        var provider = accounts.FirstOrDefault(a => a.Id == message.Account)?.Provider;
        bool automatic = RemotePictures.Trusted(prefs, mail, provider);
        bool unavailable = mail.Body.UnsupportedPictures > 0 || graphics.Missing > 0;
        string unsupported = L("Some content is unavailable or was blocked for safety.", "بعض المحتوى غير متاح أو محظور للحماية.");
        bool eligible = graphics.Targets.Count > 0 && RemotePictures.MayRequest(prefs, message);
        string blocked = graphics.Targets.Count == 0 ? unavailable ? unsupported : "" : prefs.Offline
            ? L("External content is hidden while working offline.", "المحتوى الخارجي مخفي أثناء العمل دون اتصال.")
            : L("External content is blocked for this message.", "المحتوى الخارجي محظور لهذه الرسالة.");
        string hidden = L("External content is hidden.", "المحتوى الخارجي مخفي.");
        string status = !eligible ? blocked : automatic ? "" : hidden;
        var strip = new WrapPanel { Margin = new Thickness(17, 2, 16, 7) };
        var options = new WrapPanel { Margin = new Thickness(17, 0, 16, 7), Visibility = Visibility.Collapsed };
        var note = Txt(status, 13, "Muted", false, true);
        header.Children.Add(strip);
        header.Children.Add(options);
        CancellationTokenSource? pending = null;
        bool started = false;
        int budget = RemotePictures.MessageBudget, remainingPixels = graphics.RemainingPixels;
        var completed = new HashSet<int>();
        var groups = graphics.Targets.GroupBy(x => x.Index).ToArray();
        static int Weight(IGrouping<int, PictureTarget> group) => Math.Clamp(group.Max(t => t.Width), 64, 640);
        // The same visible action works before, during and after loading.
        // Revealing locally hidden graphics never contacts their hosts again.
        bool initial = eligible && !automatic;
        var title = L("Show content", "إظهار المحتوى");
        Button load = null!, retry = null!, colors = null!, hide = null!;
        FrameworkElement arrow = null!;
        Button? trust = null;
        load = Outline(title, () =>
        {
            if (initial) CurrentPictures = LoadPictures();
            else if (graphics.RemoteHidden)
            {
                graphics.ShowRemote(true);
                Refresh();
            }
            else options.ShowIf(options.Visibility != Visibility.Visible);
        }, "\uEB9F");
        load.Name = "LoadExternalPictures";
        load.Padding = new Thickness(9, 3, 9, 3);
        load.MinHeight = 26;
        arrow = Icon(Down, 10, "Muted").Space(7, 0, 0, 0);
        ((StackPanel)load.Content).Children.Add(arrow);
        strip.Children.Add(load.Space(0, 0, 10, 0));
        retry = Btn(L("Try again", "حاول مجددًا"), () => CurrentPictures = LoadPictures(), "\uE72C");
        retry.Name = "RetryExternalContent";
        retry.ShowIf(false);
        strip.Children.Add(retry.Space(0, 0, 8, 0));
        strip.Children.Add(note.Space(0, 0, 6, 0));
        colors = Btn("", () =>
        {
            graphics.UseOriginalColors(!graphics.OriginalColors);
            Refresh();
        });
        colors.Name = "ReaderColors";
        colors.ShowIf(graphics.CanSwitchColors);
        options.Children.Add(colors);
        hide = Btn(L("Hide external content", "إخفاء المحتوى الخارجي"), () =>
        {
            graphics.ShowRemote(false);
            options.ShowIf(false);
            Refresh();
        });
        hide.Name = "HideExternalContent";
        options.Children.Add(hide);
        options.Children.Add(Btn(L("View as text", "عرض كنص"), () =>
            Dialogs.TextView(owner, L("Message text", "نص الرسالة"), mail.Body.Text)));
        if (initial && prefs.SafePictures && prefs.ListedPicturesOnly && RemotePictures.Verified(mail, provider) &&
            !SyncBatch.Match(prefs.Safe, message.Address))
        {
            trust = Btn(L("Trust sender", "الثقة بالمرسل"), () =>
            {
                if (!Dialogs.Confirm(owner, L("Trust this sender?", "الثقة بهذا المرسل؟"), TrustPictureNotice(message.Address))) return;
                Dialogs.Guard(owner, () =>
                {
                    var updated = prefs.Copy();
                    if (!SyncBatch.Match(updated.Safe, message.Address)) updated.Safe.Add(message.Address);
                    vault.Save(updated);
                    prefs.Safe = updated.Safe;
                    CurrentPictures = LoadPictures();
                });
            });
            trust.Name = "TrustPictureSender";
            strip.Children.Add(trust);
        }
        void Refresh()
        {
            bool direct = initial || graphics.RemoteHidden;
            load.Hint(initial
                ? L("Load once. Image sites may see your IP address and when you read this message.",
                    "تحميل لهذه المرة فقط. قد ترى مواقع الصور عنوان IP ووقت قراءة هذه الرسالة.")
                : graphics.RemoteHidden ? L("Show downloaded content again", "إظهار المحتوى المحمّل مجددًا")
                : L("Message display options", "خيارات عرض الرسالة"));
            arrow.ShowIf(!direct);
            load.SetResourceReference(Control.BackgroundProperty, direct ? "Brand" : "Surface");
            load.Foreground = direct ? Brushes.White : B("AccentText");
            note.Text = graphics.RemoteHidden ? hidden : status;
            note.ShowIf(note.Text.Length > 0);
            trust?.ShowIf(initial);
            hide.ShowIf(completed.Count != 0);
            string tint = graphics.OriginalColors ? L("Use dark colors", "استخدام الألوان الداكنة")
                : L("Use original colors", "استخدام الألوان الأصلية");
            colors.Content = tint;
            colors.Named(tint);
        }
        Refresh();
        if (!eligible) return;
        view.Loaded += (_, _) =>
        {
            if (automatic && !started) CurrentPictures = LoadPictures();
        };
        view.Unloaded += (_, _) => pending?.Cancel();

        async Task<(byte[]? Data, int Charge)> Download(int index, int allowance, CancellationToken token)
        {
            bool readingBody = false;
            try
            {
                var bytes = await RemotePictures.Fetch(mail.Body.Pictures[index], allowance, token,
                    TestMode ? PictureFixture : null, () => readingBody = true).ConfigureAwait(false);
                return (bytes, bytes?.Length ?? 0);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A failed connection, unlike an incomplete response body,
                // hasn't used the byte budget. Keep addresses out of diagnostics.
                return (null, readingBody ? allowance : 0);
            }
        }

        async Task LoadPictures()
        {
            if (started || closing || previewToken.IsCancellationRequested || !view.IsLoaded || !RemotePictures.MayRequest(prefs, message) ||
                TestMode && PictureFixture == null) return;
            started = true;
            initial = false;
            status = L("Loading content…", "جارٍ تحميل المحتوى…");
            retry.ShowIf(false);
            options.ShowIf(false);
            Refresh();
            using var lifetimeOfView = CancellationTokenSource.CreateLinkedTokenSource(previewToken, network.Token);
            lifetimeOfView.CancelAfter(TimeSpan.FromSeconds(30));
            pending = lifetimeOfView;
            var ct = pending.Token;
            bool Active() => !ct.IsCancellationRequested && view.IsLoaded && !closing && RemotePictures.MayRequest(prefs, message);
            try
            {
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                double dpi = VisualTreeHelper.GetDpi(view).DpiScaleX;
                var queue = new Queue<IGrouping<int, PictureTarget>>(groups.Where(g => !completed.Contains(g.Key)));
                int outstanding = queue.Sum(Weight);
                while (queue.Count > 0 && Active() && budget > 0 && remainingPixels > 0)
                {
                    // Reserve space before starting each anonymous request. A
                    // single slow CDN must not block the rest of the newsletter.
                    int count = Math.Min(queue.Count, Math.Clamp(budget / RemotePictures.MaxBytes, 1, 3));
                    int allowance = Math.Min(RemotePictures.MaxBytes, budget / count);
                    var batch = new List<(IGrouping<int, PictureTarget> Group, Task<(byte[]? Data, int Charge)> Work)>();
                    for (int i = 0; i < count; i++)
                    {
                        var group = queue.Dequeue();
                        batch.Add((group, Download(group.Key, allowance, ct)));
                    }
                    while (batch.Count > 0)
                    {
                        var done = await Task.WhenAny(batch.Select(x => x.Work));
                        var current = batch.First(x => x.Work == done);
                        batch.Remove(current);
                        var (bytes, charge) = await done;
                        budget -= charge;
                        int weight = Weight(current.Group);
                        outstanding -= weight;
                        if (!Active() || bytes == null || remainingPixels == 0) continue;
                        int width = (int)Math.Clamp(Math.Ceiling(current.Group.Max(x => x.Width) * dpi), 48, 900);
                        // Leave a proportional share for later rows, then reuse
                        // unspent pixels from banners and small thumbnails.
                        int limit = Math.Min(1_600_000, (int)((long)remainingPixels * weight / (outstanding + weight)));
                        var bitmap = await Task.Run(() => FileSafety.Decode(bytes, width, external: true, maxPixels: limit), ct);
                        if (bitmap == null || !Active()) continue;
                        remainingPixels -= bitmap.PixelWidth * bitmap.PixelHeight;
                        graphics.Display(current.Group, bytes, bitmap);
                        completed.Add(current.Group.Key);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            finally
            {
                pending = null;
                graphics.ViewportChanged();
                if (view.IsLoaded && !previewToken.IsCancellationRequested && !closing)
                {
                    bool canRetry = completed.Count < groups.Length && budget > 0 && remainingPixels > 0 && RemotePictures.MayRequest(prefs, message);
                    status = completed.Count == groups.Length && !unavailable ? "" : !canRetry ? unsupported : completed.Count == 0
                        ? L("Content couldn’t load.", "تعذّر تحميل المحتوى.")
                        : L("Some content couldn’t load.", "تعذّر تحميل بعض المحتوى.");
                    retry.ShowIf(canRetry);
                    started = !canRetry;
                    Refresh();
                }
            }
        }
    }
}
