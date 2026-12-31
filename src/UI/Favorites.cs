namespace LockedIn;

public sealed partial class MainWindow
{
    bool favoriteSelected;
    sealed record FavoriteRow(Favorite Item, string Label, string Detail);
    static string FolderLeaf(string path) => Folders.Title(path[(path.LastIndexOf('/') + 1)..]);
    static string FavoriteTitle(Favorite item) => string.IsNullOrWhiteSpace(item.Label) ? FolderLeaf(item.Folder) : item.Label;

    IEnumerable<FavoriteRow> FavoriteRows()
    {
        // A shortcut is identified only by account and folder. Compute captions
        // on display so changing language or removing a duplicate updates both.
        var visible = prefs.Favorites.Where(f => f.Account is Ids.All or Ids.Local || accounts.Any(a => a.Id == f.Account))
            .DistinctBy(f => (f.Account, f.Folder)).ToList();
        var titles = visible.ToLookup(FavoriteTitle, StringComparer.OrdinalIgnoreCase);
        foreach (var item in visible)
        {
            string label = FavoriteTitle(item);
            var group = titles[label];
            string detail = "";
            if (group.Skip(1).Any())
            {
                detail = AccountTitle(item.Account);
                if (group.Any(f => f.Account == item.Account && f.Folder != item.Folder))
                {
                    // A renamed root folder can have exactly the same caption
                    // as a child. In that case parent names alone can collide.
                    bool allNested = group.Where(f => f.Account == item.Account)
                        .All(f => f.Label == null && f.Folder.Contains('/'));
                    string path = allNested ? item.Folder[..item.Folder.LastIndexOf('/')] : Folders.Title(item.Folder);
                    detail = path + " · " + detail;
                }
            }
            yield return new FavoriteRow(item, label, detail);
        }
    }

    void SaveShortcuts(Action<List<Favorite>> change)
    {
        var updated = prefs.Copy();
        change(updated.Favorites);
        vault.Save(updated);
        prefs.Favorites = updated.Favorites;
        if (!prefs.Favorites.Any(f => f.PointsTo(account, folder))) favoriteSelected = false;
        DrawFolders(true);
    }

    void SetFavoriteName(Favorite item, string? label) => SaveShortcuts(list =>
    {
        int index = list.FindIndex(f => f.PointsTo(item.Account, item.Folder));
        if (index >= 0) list[index] = list[index] with { Label = label };
    });

    internal Sheet FavoriteEditor(Favorite item)
    {
        var dialog = new Sheet(this, L("Rename favorite", "إعادة تسمية المفضلة"), 445);
        var name = Box(FavoriteTitle(item));
        name.MaxLength = 80;
        dialog.Add(Txt(Folders.Title(item.Folder) + " · " + AccountTitle(item.Account), 13, "Muted", false, true).Space(0, 0, 0, 14),
            Field(L("Favorite name", "اسم المفضلة"), name),
            Note(L("This name appears only in Favorites on this PC. The original folder keeps its name.",
                "يظهر هذا الاسم في المفضلة فقط على هذا الكمبيوتر. يحتفظ المجلد الأصلي باسمه.")));
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        name.TextChanged += (_, _) => dialog.Error.Visibility = Visibility.Collapsed;
        dialog.Submit = () =>
        {
            string value = name.Text.Trim();
            if (value.Length is 0 or > 80 || value.Any(c => char.IsControl(c) || IsDirectionControl(c)) ||
                value.EnumerateRunes().All(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.SpaceSeparator))
            {
                dialog.Warn(L("Enter a visible name of up to 80 characters.", "أدخل اسمًا ظاهرًا لا يزيد عن ٨٠ حرفًا."));
                return Task.FromResult(false);
            }
            SetFavoriteName(item, value == FolderLeaf(item.Folder) ? null : value);
            return Task.FromResult(true);
        };
        return dialog;
    }

    internal void AddFavoriteActions(ContextMenu menu, string id, string name, bool shortcut)
    {
        var current = prefs.Favorites.FirstOrDefault(f => f.PointsTo(id, name));
        if (shortcut && current != null)
        {
            menu.Items.Add(Item(L("Rename favorite", "إعادة تسمية المفضلة"), () => FavoriteEditor(current).ShowDialog(),
                Edit, shortcut: prefs.Shortcuts ? "F2" : ""));
            if (!string.IsNullOrEmpty(current.Label))
                menu.Items.Add(Item(L("Reset name", "استعادة الاسم الأصلي"), () =>
                    Dialogs.Guard(this, () => SetFavoriteName(current, null)), "\uE7A7"));
        }
        menu.Items.Add(Item(current != null ? L("Remove from Favorites", "إزالة من المفضلة") : L("Add to Favorites", "إضافة إلى المفضلة"),
            () => Dialogs.Guard(this, () => SaveShortcuts(items =>
            {
                if (current != null) items.RemoveAll(f => f.PointsTo(id, name));
                else if (!items.Any(f => f.PointsTo(id, name))) items.Add(new Favorite(id, name));
            })), current != null ? "\uE8D9" : StarIcon));
    }
}
