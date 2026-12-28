using MimeKit;
namespace LockedIn;

public sealed partial class MainWindow
{
    bool groupsOnly;
    internal string selectedPerson = "";
    static string NewPersonText => L("New contact", "جهة اتصال جديدة");
    static string NewGroupText => L("New contact list", "قائمة جهات اتصال جديدة");
    static string GroupText => L("Contact lists", "قوائم جهات الاتصال");
    static string ContactsText => L("Contacts", "جهات الاتصال");
    partial void NewContact(string name, string address)
    {
        EditPerson(new Person { Name = name, Email = address }, false, true);
    }
    internal static string PersonAddresses(Person p) => p.Group ? string.Join(", ", p.Members) : new MailboxAddress(p.Name, p.Email).ToString();
    void MailPerson(Person p)
    {
        var a = CurrentAccount;
        Compose(new Composition { To = PersonAddresses(p), Account = a?.Id ?? Ids.Local, From = a?.Address ?? "" });
    }
    internal Sheet ContactForm(Person person, bool group, bool create)
    {
        var edit = person with
        {
        };
        var s = new Sheet(this, create ? (group ? NewGroupText : NewPersonText) : L("Edit contact", "تحرير جهة اتصال"), 500);
        var name = Box(edit.Name);
        name.MaxLength = 160;
        var email = Box(edit.Email, ltr: true);
        var phone = Box(edit.Phone, ltr: true);
        var company = Box(edit.Organization);
        var notes = Box(edit.Notes, true);
        var members = Box(string.Join(", ", edit.Members), true, true);
        s.Add(Field(L("Name", "الاسم"), name));
        if (group)
        {
            var contacts = vault.All<Person>("person").Where(p => !p.Group).OrderBy(p => p.Name).ToList();
            s.Add(Field(L("Members (email addresses)", "الأعضاء (عناوين البريد)"), members));
            if (contacts.Count > 0)
            {
                var add = Choice(contacts.Select(c => c.ToString()), -1);
                add.SelectionChanged += (_, _) =>
                {
                    if (add.SelectedIndex < 0)
                        return;
                    var c = contacts[add.SelectedIndex];
                    members.Text = string.Join(", ", new[] { members.Text.Trim().TrimEnd(',', ';'), c.Email }.Where(x => x != ""));
                    add.SelectedIndex = -1;
                };
                s.Add(Field(L("Add a contact", "إضافة جهة اتصال"), add));
            }
        }
        else
            s.Add(Field(L("Email", "البريد الإلكتروني"), email), Field(L("Phone", "الهاتف"), phone), Field(L("Company", "الشركة"), company));
        s.Add(Field(L("Notes", "ملاحظات"), notes));
        s.Loaded += (_, _) => name.Focus();
        s.Submit = () =>
        {
            edit.Name = Clean(name.Text, 160);
            edit.Notes = notes.Text;
            if (edit.Name.Length == 0)
                throw new UserProblem(L("Enter a name.", "أدخل اسمًا."));
            if (group)
            {
                edit.Members = MailCodec.Recipients(members.Text.Replace("\r", "").Replace("\n", ",").Trim().TrimEnd(','), true)
                    .Mailboxes.Select(m => m.Address).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            else
            {
                edit.Email = email.Text.Trim();
                edit.Organization = Clean(company.Text);
                edit.Phone = Clean(phone.Text, 100);
                if (!ProviderOptions.AddressValid(edit.Email))
                    throw new UserProblem(L("Enter a valid email address.", "أدخل عنوان بريد صالحًا."));
            }
            vault.Put("person", edit.Id, edit);
            s.Tag = edit;
            return Task.FromResult(true);
        };
        return s;
    }
    void EditPerson(Person p, bool group, bool create = false)
    {
        var s = ContactForm(p, group, create);
        if (s.ShowDialog() != true)
            return;
        selectedPerson = p.Id;
        if (page == Page.People)
        {
            groupsOnly = group;
            term = "";
            search.Text = "";
            BuildPeople();
        }
        else
            Toast(L("Contact saved", "تم حفظ جهة الاتصال"));
    }
    void RemovePerson(Person p)
    {
        if (!Dialogs.Confirm(this, DeleteText, p.Name + "\n" + L("Remove this local entry? Existing mailing lists keep their own copies of addresses.", "هل تريد إزالة هذا الإدخال المحلي؟ تحتفظ قوائم البريد الحالية بنسخها من العناوين.")))
            return;
        vault.Remove("person", p.Id);
        selectedPerson = "";
        BuildPeople();
    }
    internal static Button SideOption(string name, string glyph, bool active, Action action, int? count = null)
    {
        var g = Cols(25, -2, -1);
        Icon(glyph, 16, active ? "AccentText" : "Muted").Pos(g);
        Txt(name, 14, "Text", active).Space(7, 0, 4, 0).Pos(g, 1);
        if (count != null)
            Txt(count.ToString()!, 13, "Muted").Pos(g, 2);
        return new Button
        {
            Content = g,
            Background = active ? B("Selected") : Brushes.Transparent,
            Padding = new Thickness(8, 9, 10, 9),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        }.Named(name).WithClick(action);
    }
    static FrameworkElement EmptyModule(string icon, string heading, string subtitle, string caption, Action action)
    {
        var body = V(Icon(icon, 44, "AccentText").Space(0, 7, 0, 17), Txt(heading, 21, "Text", true, true),
            Note(subtitle).Space(0, 8, 0, 19), Btn(caption, action, Plus, true));
        body.MaxWidth = 310;
        foreach (FrameworkElement e in body.Children)
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            if (e is TextBlock t)
                t.TextAlignment = TextAlignment.Center;
        }
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.VerticalAlignment = VerticalAlignment.Center;
        return new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = body, Margin = new Thickness(20) };
    }
    partial void BuildPeople()
    {
        var people = vault.All<Person>("person");
        var visible = people.Where(p => p.Group == groupsOnly &&
            (term == "" || (p + " " + p.Phone + " " + p.Organization + " " + string.Join(" ", p.Members)).Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(p => prefs.SortSurname ? p.Name.Split(' ').LastOrDefault() : p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        bool hasSide = prefs.FolderPane && WorkspaceWidth > 850;
        double w = WorkspaceWidth - (hasSide ? 215 : 0);
        var grid = Cols(hasSide ? 214 : 0, Math.Min(315, w * .44), -2).Space(6, 0, 10, 10);
        void Switch(bool group)
        {
            groupsOnly = group;
            selectedPerson = "";
            BuildPeople();
        }
        V(Txt(PeopleText, 19, "Text", true).Space(10, 10, 0, 15),
            SideOption(ContactsText, "\uE77B", !groupsOnly, () => Switch(false), people.Count(p => !p.Group)),
            SideOption(GroupText, PeopleIcon, groupsOnly, () => Switch(true), people.Count(p => p.Group)))
            .Space(2, 0, 11, 0).Pos(grid).ShowIf(hasSide);
        var left = Rows(50, 1, -2);
        if (hasSide)
            Txt(groupsOnly ? GroupText : ContactsText, 17, "Text", true).Space(15, 0, 8, 0).Pos(left);
        else
            Choice([ContactsText, GroupText], groupsOnly ? 1 : 0, i => Switch(i == 1)).Space(8, 3, 8, 3).Pos(left);
        Line().Pos(left, 0, 1);
        var list = new ListBox { Margin = new Thickness(4, 4, 4, 4) }.Named(ContactsText).Pos(left, 0, 2);
        var detail = new Border().Space(9, 0, 0, 0).Pos(grid, 2);
        list.ItemTemplate = (DataTemplate)FindResource("ContactRow");
        list.ItemsSource = visible;
        list.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { Content: Person p } row)
            {
                row.IsSelected = true;
                row.ContextMenu = MenuOf(Item(NewMailText, () => MailPerson(p), MailIcon), Item(L("Edit", "تعديل"), () => EditPerson(p, p.Group), Edit), Item(DeleteText, () => RemovePerson(p), TrashIcon));
                row.ContextMenu.Closed += (_, _) => row.ContextMenu = null;
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not Person p)
                return;
            selectedPerson = p.Id;
            detail.Child = ContactDetails(p);
        };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is Person p) EditPerson(p, p.Group); };
        if (visible.Count > 0)
        {
            list.SelectedIndex = Math.Max(0, visible.FindIndex(p => p.Id == selectedPerson));
            list.ScrollIntoView(list.SelectedItem);
        }
        else
            detail.Child = EmptyModule(PeopleIcon, term != "" ? L("No contacts found", "لا توجد نتائج") : groupsOnly ? GroupText : ContactsText,
            L("Keep addresses and contact lists on this computer.", "احتفظ بالعناوين وقوائم جهات الاتصال على هذا الكمبيوتر."), groupsOnly ? NewGroupText : NewPersonText, () => EditPerson(new Person(), groupsOnly, true));
        Card(left).Pos(grid, 1);
        work.Child = grid;
    }
    FrameworkElement ContactDetails(Person p)
    {
        var stack = V().Space(25, 24, 25, 20);
        var name = Cols(76, -2);
        AvatarView(p.Name, 68).Pos(name);
        V(Txt(p.Name, 23, "Text", true, true), Note(p.Group ? GroupText : p.Organization)).Space(13, 6, 0, 3).Pos(name, 1);
        stack.Children.Add(name);
        var buttons = new WrapPanel().Space(0, 18, 0, 22);
        buttons.Children.Add(Btn(NewMailText, () => MailPerson(p), MailIcon, true).Space(0, 2, 7, 2));
        buttons.Children.Add(Outline(L("Edit", "تعديل"), () => EditPerson(p, p.Group), Edit).Space(0, 2, 7, 2));
        buttons.Children.Add(IB(TrashIcon, DeleteText, () => RemovePerson(p), 15, 34, "Danger").Space(0, 2, 7, 2));
        stack.Children.Add(buttons);
        stack.Children.Add(Line());
        void FieldRead(string key, string value)
        {
            if (value == "")
                return;
            var b = Box(value, true);
            b.IsReadOnly = true;
            b.BorderThickness = new Thickness(0);
            b.MinHeight = 28;
            b.Padding = new Thickness(0);
            b.MaxHeight = 220;
            stack.Children.Add(Txt(key, 13, "Muted", true).Space(0, 15, 0, 2));
            stack.Children.Add(b);
        }
        if (p.Group)
            FieldRead(GroupText, string.Join("\n", p.Members));
        else
        {
            FieldRead(L("Email", "البريد الإلكتروني"), p.Email);
            FieldRead(L("Phone", "الهاتف"), p.Phone);
        }
        FieldRead(L("Notes", "ملاحظات"), p.Notes);
        return Card(Scroll(stack));
    }
}
