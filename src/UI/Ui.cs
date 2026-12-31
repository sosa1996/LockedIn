using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;

namespace LockedIn;

public sealed class CategoryColor : IValueConverter
{
    public static CategoryColor Instance { get; } = new();
    public static List<Category> Categories { get; set; } = [];
    public object Convert(object value, Type type, object param, CultureInfo culture)
    {
        var color = Categories.FirstOrDefault(c => c.Name == value as string)?.Color;
        return color == null ? B("Muted") : Solid(Readable(Parse(color), Dark));
    }
    public object ConvertBack(object value, Type type, object param, CultureInfo culture) => throw new NotSupportedException();
}

public static class Ui
{
    public const string Plus = "\uE710", Edit = "\uE70F", TrashIcon = "\uE74D", Arrow = "\uE76C", Down = "\uE70D", More = "\uE712",
        CheckMark = "\uE73E", Cross = "\uE711", SettingsIcon = "\uE713", CalendarIcon = "\uE787", PeopleIcon = "\uE716",
        SendIcon = "\uE724", Attach = "\uE723", FolderIcon = "\uE8B7", FlagIcon = "\uE7C1", PinIcon = "\uE718",
        MailIcon = "\uE715", SyncIcon = "\uE895", SearchIcon = "\uE721", ClockIcon = "\uE823", ArchiveIcon = "\uE7B8",
        StarIcon = "\uE734", TasksIcon = "\uE9D5";
    public static readonly FontFamily GlyphFont = new("Segoe MDL2 Assets");
    public static readonly FontFamily UiFont = new("Segoe UI");
    public static bool Dark
    {
        get; private set;
    }
    public static MediaColor Parse(string c) => Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$")
        ? (MediaColor)ColorConverter.ConvertFromString(c) : MediaColor.FromRgb(15, 108, 189);
    public static SolidColorBrush Solid(string c) => Solid(Parse(c));
    public static SolidColorBrush Solid(MediaColor c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
    public static Brush B(string key) => (Brush)Application.Current.Resources[key];
    public static MediaColor Blend(MediaColor a, MediaColor b, double t) =>
        MediaColor.FromRgb((byte)(a.R * (1 - t) + b.R * t), (byte)(a.G * (1 - t) + b.G * t), (byte)(a.B * (1 - t) + b.B * t));
    public static MediaColor Readable(MediaColor c, bool dark)
    {
        double lum = .2126 * c.ScR + .7152 * c.ScG + .0722 * c.ScB;
        return dark ? lum < .38 ? Blend(c, Colors.White, .50) : c :
            lum > .185 ? Blend(c, Colors.Black, 1 - Math.Pow(.175 / lum, .48)) : c;
    }
    public static void ApplyTheme(Preferences p)
    {
        Use(p);
        bool systemDark = false;
        try
        {
            systemDark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        }
        catch (System.Security.SecurityException) { }
        Dark = p.Theme == Theme.Dark || p.Theme == Theme.System && systemDark;
        var app = Application.Current;
#pragma warning disable WPF0001
        app.ThemeMode = Dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        var r = app.Resources;
        void Set(string key, string light, string dark) => r[key] = Solid(Dark ? dark : light);
        Set("Text", "#202632", "#F5F7FA");
        Set("Muted", "#586473", "#C0C8D4");
        Set("Inactive", "#707070", "#A4A4A4");
        Set("Canvas", "#F3F6FA", "#191D23");
        Set("Rail", "#E9EFF6", "#16191E");
        Set("Surface", "#FFFFFF", "#242932");
        Set("Hot", "#EBEBEB", "#393939");
        Set("Stroke", "#E2E8F0", "#383F4B");
        Set("Border", "#C7C7C7", "#636363");
        Set("Danger", "#B4233D", "#FF919D");
        Set("Success", "#107C41", "#62D6A5");
        Set("Search", "#FFFFFF", "#393939");
        r["HoverWash"] = Solid(Dark ? MediaColor.FromArgb(19, 255, 255, 255) : MediaColor.FromArgb(12, 28, 64, 116));
        var color = Parse(p.Accent);
        r["Brand"] = Solid(Readable(color, false));
        r["AccentText"] = Solid(Readable(color, Dark));
        r["Selected"] = Solid(Blend(Dark ? Parse("#272727") : Colors.White, color, Dark ? .52 : .19));
        r["Tint"] = Solid(Blend(Dark ? Parse("#282828") : Colors.White, color, Dark ? .24 : .075));
        r["TitleBar"] = Solid(Blend(Dark ? Parse("#1F1F1F") : Colors.White, color, Dark ? .13 : .117));
        r["RowHeight"] = p.Density switch
        {
            Density.Compact => 51d,
            Density.Roomy => 95d,
            _ => 79d
        };
        r["SenderSize"] = p.Density == Density.Compact ? 14d : 15d;
        r["RowPadding"] = p.Density switch
        {
            Density.Compact => new Thickness(12, 4, 12, 4),
            Density.Roomy => new Thickness(16, 14, 16, 14),
            _ => new Thickness(14, 9, 14, 9)
        };
        r["ShowPreview"] = p.Preview && p.Density != Density.Compact ? Visibility.Visible : Visibility.Collapsed;
        r["ShowAvatar"] = p.Avatars ? Visibility.Visible : Visibility.Collapsed;
        CategoryColor.Categories = p.Categories;
    }
    static readonly Brush[] avatarColors = new[] { "#0F6CBD", "#007C83", "#BD4646", "#7851A9", "#007953", "#C45515", "#B14678", "#455E95", "#5F7063", "#714A86" }.Select(Solid).Cast<Brush>().ToArray();
    public static Brush AvatarBrush(string s) => avatarColors[(int)((uint)s.Aggregate(17, (v, c) => unchecked(v * 31 + c)) % avatarColors.Length)];
    public static string SizeString(long n) => n < 1024 ? $"{n} B" : n < 1048576 ? $"{n / 1024d:0.#} KB" : n < 1073741824 ? $"{n / 1048576d:0.#} MB" : $"{n / 1073741824d:0.##} GB";
    public static T Space<T>(this T item, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        item.Margin = new Thickness(left, top, right, bottom);
        return item;
    }
    public static T ShowIf<T>(this T item, bool condition) where T : FrameworkElement
    {
        item.Visibility = condition ? Visibility.Visible : Visibility.Collapsed;
        return item;
    }
    public static T Hint<T>(this T item, string hint) where T : FrameworkElement
    {
        item.ToolTip = hint;
        // A tooltip can explain a command without replacing the command's
        // accessible name. Icon-only controls still use the hint as their name.
        if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(item))) AutomationProperties.SetName(item, hint);
        else if (AutomationProperties.GetName(item) != hint) AutomationProperties.SetHelpText(item, hint);
        return item;
    }
    public static T Named<T>(this T item, string name) where T : FrameworkElement
    {
        AutomationProperties.SetName(item, name);
        return item;
    }
    public static T Pos<T>(this T item, Grid grid, int col = 0, int row = 0, int span = 1) where T : UIElement
    {
        Grid.SetColumn(item, col);
        Grid.SetRow(item, row);
        Grid.SetColumnSpan(item, span);
        grid.Children.Add(item);
        return item;
    }
    public static T DockAt<T>(this T item, DockPanel parent, Dock dock) where T : UIElement
    {
        DockPanel.SetDock(item, dock);
        parent.Children.Add(item);
        return item;
    }
    public static GridLength Units(double n) => n == -1 ? GridLength.Auto : n < 0 ? new GridLength(-n - 1, GridUnitType.Star) : new GridLength(n);
    public static Grid Cols(params double[] widths)
    {
        var grid = new Grid();
        foreach (var n in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Units(n) });
        return grid;
    }
    public static Grid Rows(params double[] heights)
    {
        var grid = new Grid();
        foreach (var n in heights)
            grid.RowDefinitions.Add(new RowDefinition { Height = Units(n) });
        return grid;
    }
    public static StackPanel V(params UIElement[] items)
    {
        var p = new StackPanel();
        foreach (var i in items)
            p.Children.Add(i);
        return p;
    }
    public static StackPanel H(params UIElement[] items)
    {
        var p = V(items);
        p.Orientation = Orientation.Horizontal;
        return p;
    }
    public static ScrollViewer Scroll(UIElement child) => new() { Content = child, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly };
    public static TextBlock Txt(string text, double size = 14, string? color = null, bool bold = false, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        if (color != null)
            t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }
    public static TextBlock Note(string text) => Txt(text, 13, "Muted", false, true).Space(0, 6, 0, 9);
    public static TextBlock Icon(string glyph, double size = 16, string? color = null)
    {
        var i = Txt(glyph, size, color);
        i.FontFamily = GlyphFont;
        i.FlowDirection = FlowDirection.LeftToRight;
        i.TextTrimming = TextTrimming.None;
        i.HorizontalAlignment = HorizontalAlignment.Center;
        return i;
    }
    public static Border AvatarView(string title, double size = 36) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = AvatarBrush(Initials(title)),
        Child = new TextBlock { Text = Initials(title), FontWeight = FontWeights.SemiBold, FontSize = Math.Max(11, size * .36), Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
    };
    public static Button Btn(string text, Action action, string glyph = "", bool primary = false, string? glyphColor = null)
    {
        var button = new Button().Named(text);
        var label = Txt(text, 14, null, primary);
        button.Content = glyph.Length > 0 ? H(Icon(glyph, 16, primary ? null : glyphColor).Space(0, 0, 8, 0), label) : label;
        if (primary)
        {
            button.SetResourceReference(Control.BackgroundProperty, "Brand");
            button.Foreground = Brushes.White;
            button.Padding = new Thickness(14, 6, 14, 6);
        }
        button.Click += (_, _) => action();
        return button;
    }
    public static Button Outline(string text, Action action, string glyph = "")
    {
        var b = Btn(text, action, glyph);
        b.SetResourceReference(Control.BorderBrushProperty, "Border");
        b.SetResourceReference(Control.BackgroundProperty, "Surface");
        return b;
    }
    public static Button IB(string glyph, string tip, Action action, double size = 17, double width = 34, string? color = null)
    {
        var b = new Button { Content = Icon(glyph, size, color), Width = width, Padding = new Thickness(1), MinHeight = 30 }.Hint(tip);
        b.Click += (_, _) => action();
        return b;
    }
    public static Border Card(UIElement? child, double radius = 8, double padding = 0, string background = "Surface", bool border = true)
    {
        var b = new Border
        {
            Child = child,
            CornerRadius = new CornerRadius(radius),
            Padding = new Thickness(padding),
            BorderThickness = new Thickness(border ? 1 : 0),
            SnapsToDevicePixels = true
        };
        b.SetResourceReference(Border.BackgroundProperty, background);
        b.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        return b;
    }
    public static Border Line(bool vertical = false)
    {
        var l = new Border { Background = B("Stroke") };
        if (vertical)
        {
            l.Width = 1;
            l.Margin = new Thickness(6, 5, 6, 5);
        }
        else
            l.Height = 1;
        return l;
    }
    public static TextBox Box(string value = "", bool multi = false, bool ltr = false)
    {
        var b = new TextBox
        {
            Text = value,
            AcceptsReturn = multi,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            MinHeight = multi ? 88 : 32,
            VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center
        };
        if (ltr)
            b.FlowDirection = FlowDirection.LeftToRight;
        return b;
    }
    public static StackPanel Field(string label, FrameworkElement control)
    {
        control.Named(label);
        return V(Txt(label, 13, "Text", true).Space(0, 0, 0, 5), control).Space(0, 6, 0, 9);
    }
    public static CheckBox Tick(string label, bool value, Action<bool>? changed = null)
    {
        var box = new CheckBox { Content = Txt(label, 14, "Text", false, true), IsChecked = value, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 32 }.Named(label);
        if (changed != null)
            box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }
    public static ComboBox Choice(IEnumerable<string> options, int selected = 0, Action<int>? changed = null)
    {
        var b = new ComboBox
        {
            ItemsSource = options.ToArray(),
            MinHeight = 32,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = selected,
            MaxDropDownHeight = 320,
            FontSize = 14
        };
        if (changed != null)
            b.SelectionChanged += (_, _) => { if (b.SelectedIndex >= 0) changed(b.SelectedIndex); };
        return b;
    }
    public static MenuItem Item(string text, Action action, string glyph = "", bool enabled = true, bool check = false, string shortcut = "")
    {
        var m = new MenuItem { Header = text.Replace("_", "__"), IsEnabled = enabled, InputGestureText = shortcut, IsChecked = check };
        if (glyph.Length > 0)
            m.Icon = Icon(glyph, 15);
        m.Click += (_, e) => { if (e.OriginalSource == m) action(); };
        return m;
    }
    public static MenuItem Sub(string text, IEnumerable<Control> items, string glyph = "")
    {
        var m = new MenuItem { Header = text.Replace("_", "__") };
        if (glyph.Length > 0)
            m.Icon = Icon(glyph, 15);
        foreach (var i in items)
            m.Items.Add(i);
        m.IsEnabled = m.Items.Count != 0;
        return m;
    }
    public static ContextMenu MenuOf(params Control[] entries)
    {
        var m = new ContextMenu { FlowDirection = Direction, FontFamily = UiFont, FontSize = 14, MinWidth = 165 };
        foreach (var e in entries)
            m.Items.Add(e);
        return m;
    }
    public static void PopupMenu(FrameworkElement anchor, params Control[] entries)
    {
        var m = MenuOf(entries);
        m.Closed += (_, _) => m.Items.Clear();
        m.PlacementTarget = anchor;
        m.Placement = PlacementMode.Bottom;
        m.IsOpen = true;
    }
    public static Button Dropdown(string title, string glyph, Func<Control[]> content, string? iconColor = null)
    {
        Button b = null!;
        b = Btn(title, () => PopupMenu(b, content()), glyph, false, iconColor);
        var original = (UIElement)b.Content;
        b.Content = null;
        b.Content = H(original, Icon(Down, 10).Space(8, 1, 0, 0));
        return b;
    }
    public static T? Ancestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null && source is not T)
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        return source as T;
    }
    public static void Fade(FrameworkElement element)
    {
        if (SystemParameters.ClientAreaAnimation)
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.68, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop });
    }
    public static void StyleWindow(Window w, string title, Window? owner = null)
    {
        w.Title = title;
        w.FontFamily = UiFont;
        w.FontSize = 14;
        w.FlowDirection = Direction;
        w.UseLayoutRounding = true;
        w.SnapsToDevicePixels = true;
        w.SetResourceReference(Control.BackgroundProperty, "Canvas");
        w.SetResourceReference(Control.ForegroundProperty, "Text");
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        w.Icon = new BitmapImage(new Uri("pack://application:,,,/LockedIn;component/Assets/LockedIn.ico"));
        if (owner != null)
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            w.ShowInTaskbar = false;
        }
        else
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }
}
