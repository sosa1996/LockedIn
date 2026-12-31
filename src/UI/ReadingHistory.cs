namespace LockedIn;

public sealed partial class MainWindow
{
    sealed partial class ReaderProfiles
    {
        FrameworkElement History(Grid title, StackPanel contact, ProfileAddress address, List<Vault.HistoryEntry> recent, double width)
        {
            var root = Rows(-1, -1, -2);
            title.Pos(root);
            var tabs = new WrapPanel().Space(0, 12, 0, 0);
            var bar = V(tabs, Line()).Pos(root, 0, 1);
            var viewport = Scroll(contact).Pos(root, 0, 2);
            var heading = L("Recent messages", "الرسائل الأخيرة");
            contact.Children.Add(Line().Space(0, 16, 0, 12));
            contact.Children.Add(Txt(heading, 15, "Text", true));
            if (recent.Count == 0)
            {
                bar.Margin = new Thickness(0, 12, 0, 0);
                contact.Children.Add(Note(L("No other messages from this address in this mailbox.",
                    "لا توجد رسائل أخرى من هذا العنوان في علبة البريد هذه.")));
                return root;
            }

            var buttons = new List<Button>();
            var pages = new Stack<Vault.HistoryEntry?>();
            Vault.HistoryEntry? cursor = null;
            int selected = 0;
            void Select(int index)
            {
                selected = index;
                cursor = null;
                pages.Clear();
                Render();
                if (owner.IsActive) buttons[index].Focus();
            }
            void Tab(string id, string title)
            {
                int index = buttons.Count;
                var button = Btn(title, () => Select(index)).Space(0, 0, 8, 0);
                button.Name = id;
                button.Padding = new Thickness(6, 5, 6, 6);
                button.BorderThickness = new Thickness(0, 0, 0, 3);
                buttons.Add(button);
                tabs.Children.Add(button);
            }
            Tab("ProfileOverview", L("Overview", "نظرة عامة"));
            Tab("ProfileMessages", L("Messages", "الرسائل"));
            Tab("ProfileFiles", L("With files", "مع مرفقات"));

            bool tiles = width >= 612;
            var strip = new UniformGrid { Columns = tiles ? 3 : 1, Margin = new Thickness(-4, 8, -4, 0) };
            foreach (var item in recent.Take(3))
                strip.Children.Add(Summary(address, item, tiles));
            contact.Children.Add(strip);
            if (recent.Count > 3)
            {
                var more = Btn(L("Show more messages", "إظهار المزيد من الرسائل"), () => Select(1));
                more.Name = "MoreProfileMessages";
                more.HorizontalAlignment = HorizontalAlignment.Left;
                more.Foreground = B("AccentText");
                more.Padding = new Thickness(2, 4, 5, 4);
                contact.Children.Add(more.Space(0, 6, 0, 0));
            }
            void Render()
            {
                for (int i = 0; i < buttons.Count; i++)
                {
                    var tab = buttons[i];
                    tab.BorderBrush = i == selected ? B("AccentText") : Brushes.Transparent;
                    tab.Foreground = i == selected ? B("Text") : B("Muted");
                    tab.FontWeight = i == selected ? FontWeights.SemiBold : FontWeights.Normal;
                }
                if (selected == 0) viewport.Content = contact;
                else
                {
                    const int size = 10;
                    var entries = app.vault.SenderHistory(message, address.Email, size + 1, cursor, selected == 2);
                    var page = V().Space(0, 8, 0, 0);
                    if (entries.Count == 0)
                        page.Children.Add(Note(selected == 2 ? L("No messages with attachments from this address.", "لا توجد رسائل بمرفقات من هذا العنوان.")
                            : L("No more messages.", "لا توجد رسائل أخرى.")));
                    foreach (var entry in entries.Take(size)) page.Children.Add(Summary(address, entry, false));
                    var nav = new WrapPanel().Space(0, 8, 0, 0);
                    if (pages.Count != 0)
                    {
                        var newer = Outline(L("Newer messages", "رسائل أحدث"), () =>
                        {
                            cursor = pages.Pop();
                            Render();
                            if (owner.IsActive) buttons[selected].Focus();
                        });
                        newer.Name = "NewerProfileMessages";
                        nav.Children.Add(newer.Space(0, 0, 8, 0));
                    }
                    if (entries.Count > size)
                    {
                        var older = Outline(L("Older messages", "رسائل أقدم"), () =>
                        {
                            pages.Push(cursor);
                            cursor = entries[size - 1];
                            Render();
                            if (owner.IsActive) buttons[selected].Focus();
                        });
                        older.Name = "OlderProfileMessages";
                        nav.Children.Add(older);
                    }
                    page.Children.Add(nav);
                    viewport.Content = page;
                }
                viewport.ScrollToTop();
            }
            Render();
            return root;
        }

        Button Summary(ProfileAddress address, Vault.HistoryEntry entry, bool tile)
        {
            var subject = string.IsNullOrWhiteSpace(entry.Subject) ? L("(No subject)", "(بلا موضوع)") : entry.Subject;
            var date = DateTimeOffset.FromUnixTimeSeconds(entry.Stamp).LocalDateTime;
            var stamp = date.Date == DateTime.Today ? L("Today", "اليوم") + " " + date.ToString("t") : date.ToString("g");
            var title = Cols(37, -2, -1);
            AvatarView(address.Name.Length == 0 ? address.Email : address.Name, 30).Pos(title);
            var name = Txt(subject, 14, "AccentText", !entry.Read);
            var sub = Txt(stamp, 12, "Muted");
            V(name, sub).Pos(title, 1);
            if (entry.Files) Icon(Attach, 14, "Muted").Space(5, 0, 0, 0).Pos(title, 2);
            var excerpt = Txt(Clean(entry.Preview, 240), 13, "Text", false, tile);
            excerpt.TextTrimming = TextTrimming.CharacterEllipsis;
            excerpt.MaxHeight = tile ? 39 : 21;
            var text = V(title);
            if (tile)
                text.Children.Add(Txt(Folders.Title(entry.Folder), 12, "Muted", true).Space(0, 10, 0, 0));
            if (entry.Preview.Length > 0) text.Children.Add(excerpt.Space(tile ? 0 : 37, 5, 0, 0));
            var row = new Button
            {
                Name = "ProfileMessage", Tag = entry.Id, Content = text, Padding = new Thickness(11, 10, 11, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                Background = B(Dark ? "Surface" : "Canvas"), BorderBrush = B("Stroke")
            }.Named(subject + " · " + stamp).Hint(subject + "\n" + Folders.Title(entry.Folder) + " · " + When(entry.Stamp));
            row.Click += (_, _) => Dialogs.Guard(owner, () =>
            {
                var current = app.vault.LetterById(entry.Id);
                Close();
                // A sync or rule may have moved this row since the card opened.
                if (current == null || current.Account != message.Account || current.Id == message.Id ||
                    !current.Address.Equals(address.Email, StringComparison.OrdinalIgnoreCase) ||
                    current.Folder is Folders.Trash or Folders.Junk or Folders.Drafts or Folders.Outbox)
                {
                    app.Toast(L("That message is no longer available.", "لم تعد هذه الرسالة متاحة."));
                    return;
                }
                app.PopOut(current);
            });
            return row.Space(4, 4, 4, 4);
        }
    }
}
