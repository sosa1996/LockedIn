namespace LockedIn;

public sealed partial class MainWindow
{
    internal sealed partial class SettingsDialog
    {
        void Rules()
        {
            Section(L("Inbox rules", "قواعد علبة الوارد"), L("Rules run on this computer when new Inbox mail is downloaded. The first enabled match wins. Moves and flags sync back to supported providers.",
                "تعمل القواعد على هذا الكمبيوتر عند تنزيل بريد جديد. يتم تنفيذ أول قاعدة مفعّلة مطابقة. تتم مزامنة عمليات النقل والعلامات مع المزوّدين المدعومين."));
            Add(ActionButton(L("Add rule", "إضافة قاعدة"), () => RuleEditor(null), Plus, true));
            foreach (var r in edit.Rules)
            {
                int pos = edit.Rules.IndexOf(r);
                var row = Cols(-2, -1, -1, -1, -1);
                var enabled = Tick(r.Name, r.Enabled, b => edit.Rules[pos] = edit.Rules[pos] with { Enabled = b });
                var details = string.Join(" · ", new[]{parent.AccountTitle(r.Account),r.Sender,r.Subject,Folders.Title(r.Folder),r.Category,r.Flag?Folders.Title(Folders.Flagged):"",
                    r.Read?L("Read","مقروء"):""}.Where(x => x.Length > 0));
                V(enabled, Txt(details, 12, "Muted", false, true)).Pos(row);
                void Move(int delta)
                {
                    var index = pos + delta;
                    if (index < 0 || index >= edit.Rules.Count)
                        return;
                    (edit.Rules[pos], edit.Rules[index]) = (edit.Rules[index], edit.Rules[pos]);
                    ShowSection(selected);
                }
                var up = IB("\uE70E", L("Move up", "تحريك لأعلى"), () => Move(-1), 13, 26);
                up.IsEnabled = pos > 0;
                up.Pos(row, 1);
                var down = IB(Down, L("Move down", "تحريك لأسفل"), () => Move(1), 13, 26);
                down.IsEnabled = pos < edit.Rules.Count - 1;
                down.Pos(row, 2);
                IB(Edit, L("Edit", "تعديل"), () => RuleEditor(edit.Rules[pos]), 15, 32).Pos(row, 3);
                IB(TrashIcon, DeleteText, () => { edit.Rules.RemoveAt(pos); ShowSection(selected); }, 15, 32, "Danger").Pos(row, 4);
                Add(Card(row, 6, 10).Space(0, 8, 0, 0));
            }
        }
        internal Sheet MakeRuleEditor(Rule? previous)
        {
            var s = new Sheet(this, L("Inbox rule", "قاعدة علبة الوارد"), 515);
            var name = Box(previous?.Name ?? "");
            name.MaxLength = 90;
            var sender = Box(previous?.Sender ?? "", ltr: true);
            var sub = Box(previous?.Subject ?? "");
            var ids = new[] { Ids.All }.Concat(Accounts.Select(x => x.Id)).ToList();
            var account = Choice(ids.Select(parent.AccountTitle), Math.Max(0, ids.IndexOf(previous?.Account ?? Ids.All)));
            var flag = Tick(L("Flag message", "وضع علامة"), previous?.Flag == true);
            var read = Tick(L("Mark as read", "وضع علامة كمقروء"), previous?.Read == true);
            var targets = new List<string>();
            var move = Choice([]);
            string none = L("No change", "بلا تغيير");
            void Locations()
            {
                targets = ["", Folders.Archive, Folders.Trash, Folders.Junk];
                if (account.SelectedIndex > 0)
                    targets.AddRange(db.FolderList(ids[account.SelectedIndex]).Select(f => f.Name).Where(n => !Folders.Standard.Contains(n) && !Folders.Virtual(n)));
                move.ItemsSource = targets.Select(x => x == "" ? none : Folders.Title(x)).ToList();
                move.SelectedIndex = Math.Max(0, targets.IndexOf(previous?.Folder ?? ""));
            }
            Locations();
            account.SelectionChanged += (_, _) => Locations();
            var cat = new[] { "" }.Concat(edit.Categories.Select(c => c.Name)).ToList();
            var color = Choice(cat.Select(c => c == "" ? none : c), Math.Max(0, cat.IndexOf(previous?.Category ?? "")));
            s.Add(Field(L("Rule name", "اسم القاعدة"), name), Field(L("Account", "الحساب"), account),
                Field(L("From address or @domain", "عنوان المرسل أو ‎@النطاق"), sender), Field(L("Subject contains", "الموضوع يتضمن"), sub),
                Field(L("Move to", "نقل إلى"), move), Field(L("Category", "الفئة"), color), H(flag, read.Space(16, 0, 0, 0)));
            s.Submit = () =>
            {
                string source = sender.Text.Trim();
                if (name.Text.Trim() == "" || source == "" && sub.Text.Trim() == "")
                    throw new UserProblem(L("Name the rule and supply a condition.", "أدخل اسم القاعدة وشرطًا."));
                if (source != "" && !ValidSender(source))
                    throw new UserProblem(L("Enter an email address or @domain.", "أدخل بريدًا أو ‎@نطاقًا."));
                if (move.SelectedIndex == 0 && color.SelectedIndex == 0 && read.IsChecked != true && flag.IsChecked != true)
                    throw new UserProblem(L("Choose an action.", "اختر إجراءً."));
                var rule = new Rule(previous?.Id ?? Ids.New(), name.Text.Trim(), ids[account.SelectedIndex], source, sub.Text.Trim(),
                    targets[move.SelectedIndex], cat[color.SelectedIndex], read.IsChecked == true, flag.IsChecked == true, previous?.Enabled ?? true);
                if (previous == null)
                    edit.Rules.Add(rule);
                else
                    edit.Rules[edit.Rules.IndexOf(previous)] = rule;
                return Task.FromResult(true);
            };
            return s;
        }
        void RuleEditor(Rule? previous)
        {
            if (MakeRuleEditor(previous).ShowDialog() == true)
                ShowSection(selected);
        }
        static bool ValidSender(string s) => s.StartsWith('@') ? ProviderOptions.HostValid(s[1..]) : ProviderOptions.AddressValid(s);
    }
}
