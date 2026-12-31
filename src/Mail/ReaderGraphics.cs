namespace LockedIn;

// Images and backgrounds share the URL cache, request policy, decode limits and
// cancellation lifetime of this reader. No URI is given to an Image or a brush.
internal sealed record PictureTarget(int Index, Action<BitmapSource> Show, int Width, Image? Image);

internal readonly record struct MailArea(double Share, double Gutter, bool Dark, bool Table = false, bool Adapted = false)
{
    internal MailArea Inside(Thickness padding) => this with { Gutter = Gutter + padding.Left + padding.Right };
    internal MailArea Column(double ratio) => this with { Share = Share * ratio, Gutter = Gutter * ratio, Table = true };
    internal MailArea Fixed(double pixels) => this with { Share = 0, Gutter = -pixels, Table = true };
}

internal sealed class ReaderGraphics(SafeBody body, IReadOnlyCollection<FilePart> files, bool junk)
{
    readonly Dictionary<string, BitmapSource?> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Action<double>> sizing = [];
    readonly List<Action<bool>> remoteVisibility = [];
    readonly List<Action<bool>> palette = [];
    internal bool RemoteHidden { get; private set; }
    internal bool OriginalColors { get; private set; }
    internal bool CanSwitchColors => palette.Count != 0;
    internal void ShowRemote(bool visible)
    {
        RemoteHidden = !visible;
        foreach (var update in remoteVisibility) update(visible);
        if (visible) ViewportChanged();
    }
    internal void UseOriginalColors(bool value)
    {
        OriginalColors = value;
        foreach (var update in palette) update(value);
    }

    // Keep images and saturated brand colors. Adjust only light neutral
    // paper colors, with a reversible per-message choice in dark mode.
    internal static bool Paper(MediaColor c) => Dark && c.R >= 225 && c.G >= 225 && c.B >= 225 &&
        Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 18;
    internal static MediaColor Shade(MediaColor c)
    {
        if (Math.Min(c.R, Math.Min(c.G, c.B)) >= 252) return Parse("#282828");
        return Blend(c, Colors.Black, .66);
    }
    internal void ColorsFor(Action<bool> paint)
    {
        palette.Add(paint);
        paint(OriginalColors);
    }
    internal void Ink(TextElement element, MediaColor color, MailArea area)
    {
        if (!area.Adapted) element.Foreground = Solid(Readable(color, area.Dark));
        else
        {
            // The generic accent conversion leaves dark grays too faint on
            // a darkened sheet. Preserve the contrast hierarchy of body text.
            int light = Math.Max(color.R, Math.Max(color.G, color.B));
            int dark = Math.Min(color.R, Math.Min(color.G, color.B));
            byte neutral = (byte)Math.Clamp(248 - light * .28, 182, 244);
            var adapted = light - dark <= 18 ? MediaColor.FromRgb(neutral, neutral, neutral) : Readable(color, true);
            ColorsFor(original => element.Foreground = Solid(original ? Readable(color, false) : adapted));
        }
    }
    int remainingPixels = 3_200_000;
    double width = 560;
    int maxWidth;
    internal int Missing { get; private set; }
    internal List<PictureTarget> Targets { get; } = [];
    internal int RemainingPixels => remainingPixels;
    readonly List<Photo> photos = [];
    RichTextBox? reader;
    bool sleeping, pending;
    Task resizing = Task.CompletedTask;
    sealed record Photo(PictureTarget[] Slots, byte[] Data, int Width)
    {
        public bool Full { get; set; } = true;
    }

    internal void Display(IGrouping<int, PictureTarget> targets, byte[] data, BitmapSource bitmap)
    {
        foreach (var target in targets) target.Show(bitmap);
        // Keep the original compressed response in this preview only. Large
        // off-screen photos can return to full detail without contacting a site.
        if (bitmap.PixelWidth >= 260 && bitmap.PixelWidth * bitmap.PixelHeight > 80_000)
            photos.Add(new(targets.ToArray(), data, bitmap.PixelWidth));
    }

    internal bool CanReduce => !sleeping && photos.Any(p => p.Full);
    internal Task SleepImages(bool sleep)
    {
        if (sleeping != sleep)
        {
            sleeping = sleep;
            ViewportChanged();
        }
        return resizing;
    }

    internal void ViewportChanged()
    {
        if (reader?.IsLoaded != true || photos.Count == 0) return;
        pending = true;
        if (resizing.IsCompleted) resizing = AdjustResolution(reader);
    }

    async Task AdjustResolution(RichTextBox viewer)
    {
        bool Near(PictureTarget target)
        {
            if (sleeping) return false;
            if (target.Image is not { } slot) return true;
            if (!slot.IsLoaded || !viewer.IsAncestorOf(slot)) return false;
            if (photos.Count < 3) return true;
            double y = slot.TranslatePoint(new Point(), viewer).Y;
            return y < viewer.ActualHeight + 150 && y + slot.ActualHeight > -150;
        }
        try
        {
            while (pending && viewer.IsLoaded)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                pending = false;
                // Upgrade newly visible pictures first. A preview of exactly
                // the same size stays painted throughout a fast scroll.
                foreach (var photo in photos.OrderBy(x => x.Full).ToArray())
                {
                    if (pending || !viewer.IsLoaded) break;
                    bool full = photo.Slots.Any(Near);
                    if (photo.Full == full) continue;
                    var bitmap = await Task.Run(() => FileSafety.Decode(photo.Data, full ? photo.Width : 112, external: true));
                    if (bitmap == null || !viewer.IsLoaded || full != photo.Slots.Any(Near)) continue;
                    foreach (var slot in photo.Slots)
                    {
                        if (slot.Image != null) slot.Image.Source = bitmap;
                        else slot.Show(bitmap);
                    }
                    photo.Full = full;
                }
            }
        }
        catch (InvalidOperationException) { /* A visual was detached during navigation. */ }
    }

    internal void TemplateWidth(int declared, double inset = 0)
    {
        if (declared is >= 360 and <= 900) maxWidth = Math.Max(maxWidth, declared + (int)Math.Clamp(inset, 0, 80));
    }

    internal void SizeLabel(Border border, MailLayout box, MailArea area)
    {
        void Size(double content)
        {
            double room = Math.Max(1, Math.Floor(content * area.Share - area.Gutter - box.Margin.Left - box.Margin.Right - 2));
            border.MaxWidth = Math.Min(room, 640);
            if (box.Percent > 0 || box.Width > 0 || box.DisplayBlock)
            {
                double requested = box.Percent > 0 ? room * box.Percent / 100d : box.Width > 0 ? box.Width : room;
                border.Width = Math.Min(border.MaxWidth, requested);
            }
        }
        sizing.Add(Size);
        Size(width);
    }

    internal void Attach(RichTextBox viewer)
    {
        if (body.Nodes is [{ Layout: { Page: true, Fill: { } page } }])
        {
            var paper = Parse(page);
            if (Paper(paper)) ColorsFor(original => viewer.Background = Solid(original ? paper : Shade(paper)));
            else viewer.Background = Solid(paper);
        }
        if (sizing.Count == 0 && maxWidth == 0) return;
        reader = viewer;
        double previous = -1;
        void Fit()
        {
            if (viewer.ActualWidth <= 0) return;
            double available = Math.Max(40, viewer.ActualWidth - 34 - (viewer.ExtentHeight > viewer.ViewportHeight + .5 ? SystemParameters.VerticalScrollBarWidth : 0) - 10);
            if (Math.Abs(available - previous) < 0.5) return;
            previous = available;
            double side = maxWidth > 0 ? Math.Floor(Math.Max(0, (available - maxWidth) / 2)) : 0;
            viewer.Padding = new Thickness(17 + side, 19, 17 + side, 12);
            width = available - side * 2;
            foreach (var resize in sizing) resize(width);
        }
        viewer.SizeChanged += (_, _) => { Fit(); ViewportChanged(); };
        viewer.Loaded += (_, _) => { Fit(); ViewportChanged(); };
        viewer.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ViewportWidthChange != 0) Fit();
            if (e.VerticalChange != 0 || e.ViewportHeightChange != 0 || e.ExtentHeightChange != 0) ViewportChanged();
        }));
    }

    void Resolve(PictureReference reference, Action<BitmapSource> show, int requested = 600, Image? image = null)
    {
        if (reference.External)
        {
            if (reference.Index < body.Pictures.Count)
                Targets.Add(new(reference.Index, show, requested, image));
            return;
        }
        if (junk) return;
        if (!cache.TryGetValue(reference.Key, out var picture))
        {
            byte[]? data = null;
            if (body.Embedded?.TryGetValue(reference.Key, out data) != true)
                data = files.FirstOrDefault(x => x.ContentId.Equals(reference.Key, StringComparison.OrdinalIgnoreCase))?.Data;
            if (data != null && remainingPixels > 0)
                picture = FileSafety.Decode(data, 900, maxPixels: Math.Min(1_600_000, remainingPixels));
            if (picture != null) remainingPixels -= picture.PixelWidth * picture.PixelHeight;
            else Missing++;
            cache[reference.Key] = picture;
        }
        if (picture != null) show(picture);
    }

    internal InlineUIContainer Inline(SafeNode node, PictureReference reference, MailArea area)
    {
        var image = new Image
        {
            Visibility = Visibility.Collapsed, Stretch = Stretch.Uniform, ToolTip = node.Style.Length == 0 ? null : node.Style,
            HorizontalAlignment = HorizontalAlignment.Center, SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(image, node.Style);
        int requested = node.Layout?.Width ?? 0, percent = node.Layout?.Percent ?? 0, height = node.Layout?.Height ?? 0;
        var padding = node.Layout?.Padding ?? default;
        image.Margin = padding;
        if (reference.External)
            remoteVisibility.Add(visible => image.Visibility = visible && image.Source != null ? Visibility.Visible : Visibility.Collapsed);
        int naturalWidth = 0, naturalHeight = 0;
        void Size(double content)
        {
            if (naturalWidth == 0) return;
            double available = Math.Max(1, Math.Floor(content * area.Share - area.Gutter - padding.Left - padding.Right));
            if (percent > 0) available *= percent / 100d;
            double desired = requested > 0 ? requested : percent > 0 ? available :
                height > 0 ? height * naturalWidth / (double)naturalHeight : naturalWidth;
            double scale = Math.Min(Math.Min(available, desired) / naturalWidth, 3200d / naturalHeight);
            image.Width = Math.Max(1, Math.Floor(naturalWidth * scale));
            image.Height = Math.Max(1, Math.Round(naturalHeight * image.Width / naturalWidth));
            if (node.Layout is { Radius: > 0 } layout)
            {
                double radius = Math.Min(layout.Radius, Math.Min(image.Width, image.Height) / 2);
                var clip = new RectangleGeometry(new Rect(0, 0, image.Width, image.Height), radius, radius);
                clip.Freeze();
                image.Clip = clip;
            }
        }
        sizing.Add(Size);
        Resolve(reference, bitmap =>
        {
            image.Source = bitmap;
            naturalWidth = bitmap.PixelWidth;
            naturalHeight = bitmap.PixelHeight;
            Size(width);
            image.Visibility = reference.External && RemoteHidden ? Visibility.Collapsed : Visibility.Visible;
        }, requested > 0 ? requested : (int)Math.Ceiling(600 * area.Share), image);
        return new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center };
    }

    internal MailArea Paint(TextElement element, MailLayout? box, MailArea area)
    {
        if (box == null || !box.Painted) return area;
        if (box.Gradient != null || box.Fill != null)
        {
            MediaColor color;
            if (box.Gradient is { } gradient)
            {
                var from = Parse(gradient.From);
                var to = Parse(gradient.To);
                var brush = new LinearGradientBrush(from, to, gradient.Angle);
                brush.Freeze();
                element.Background = brush;
                color = Blend(from, to, .5);
            }
            else
            {
                color = Parse(box.Fill!);
                element.Background = Solid(color);
            }
            bool adapt = box.Gradient == null && box.Backdrop == null && Paper(color);
            bool dim = adapt || .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB < .18;
            if (adapt)
                ColorsFor(original =>
                {
                    element.Background = Solid(original ? color : Shade(color));
                    element.Foreground = original ? Solid("#202632") : Solid("#f5f5f5");
                });
            else if (dim != area.Dark || area.Adapted)
                element.Foreground = dim ? Brushes.White : Solid("#202632");
            area = area with { Dark = dim, Adapted = adapt };
        }
        if (box.Backdrop is { } background)
        {
            // Keep a single reference to the current brush even when a large
            // photo is used as both a background and a normal image.
            var fallback = element.Background;
            ImageBrush? current = null;
            void Visible(bool show) => element.Background = show && current != null ? current : fallback;
            if (background.External) remoteVisibility.Add(Visible);
            Resolve(background, bitmap =>
            {
                var source = box.HasText ? BackdropForText(bitmap, area.Dark) : bitmap;
                var brush = new ImageBrush(source) { Stretch = box.Fit, AlignmentX = box.X, AlignmentY = box.Y };
                brush.Freeze();
                current = brush;
                Visible(!background.External || !RemoteHidden);
            });
        }
        return area;
    }

    static ImageSource BackdropForText(BitmapSource bitmap, bool lightText)
    {
        // A bright photo can replace a dark fallback (or vice versa). Sample
        // the central band and add a translucent underlay only when needed.
        var thumbnail = new TransformedBitmap(bitmap, new ScaleTransform(12d / bitmap.PixelWidth, 8d / bitmap.PixelHeight));
        var sample = new FormatConvertedBitmap(thumbnail, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[4 * sample.PixelWidth * sample.PixelHeight];
        sample.CopyPixels(pixels, 4 * sample.PixelWidth, 0);
        double luminance = 0;
        int samples = 0;
        for (int y = sample.PixelHeight / 4; y < sample.PixelHeight * 3 / 4; ++y)
            for (int x = 0; x < sample.PixelWidth; ++x)
            {
                int i = 4 * (y * sample.PixelWidth + x);
                if (pixels[i + 3] < 120) continue;
                luminance += .2126 * pixels[i + 2] + .7152 * pixels[i + 1] + .0722 * pixels[i];
                samples++;
            }
        if (samples == 0 || (lightText ? luminance / samples <= 112 : luminance / samples >= 150)) return bitmap;
        var bounds = new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawImage(bitmap, bounds);
            dc.PushOpacity(lightText ? .55 : .62);
            dc.DrawRectangle(lightText ? Brushes.Black : Brushes.White, null, bounds);
            dc.Pop();
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    internal static Thickness Insets(MailLayout? box, int cellPadding, bool hasText)
    {
        var inset = box?.Padding ?? new Thickness(cellPadding);
        if (box is not { Height: > 0 } || box.HasGraphics || !box.Painted && hasText) return inset;
        // WPF flow cells have no height property. Reserve the painted area
        // with padding, including empty cells used as graphic strips.
        double spare = Math.Max(0, box.Height - inset.Top - inset.Bottom - (hasText ? 28 : 1));
        inset.Top += Math.Floor(spare / 2);
        inset.Bottom += Math.Ceiling(spare / 2);
        return inset;
    }
}

