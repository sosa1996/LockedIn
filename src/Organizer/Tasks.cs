namespace LockedIn;

public sealed partial class MainWindow
{
    string taskFilter = "$my";
    bool showDone = true;
    int dayTab;
    static string NewTaskText => L("New task", "مهمة جديدة");
    static string TaskListTitle(string name) => name switch
    {
        "$my" => MyDayText,
        "$star" => L("Important", "هام"),
        "$due" => L("Planned", "مخطط"),
        "$all" => L("All tasks", "كل المهام"),
        "$done" => L("Completed", "مكتملة"),
        "Tasks" => L("Tasks", "المهام"),
        _ => name
    };
    List<Todo> TaskList(string view, string q = "")
    {
        return vault.All<Todo>("todo").Where(t => view switch
        {
            "$my" => t.MyDay?.Date == DateTime.Today || t.Due?.Date == DateTime.Today,
            "$star" => t.Star,
            "$due" => t.Due != null,
            "$all" => true,
            "$done" => t.Done,
            _ => t.List == view
        })
            .Where(t => q.Length == 0 || (t.Title + " " + t.Notes + " " + t.List).Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(t => t.Done).ThenByDescending(t => t.Star).ThenBy(t => t.Due ?? DateTime.MaxValue).ThenBy(t => t.Title).ToList();
    }
    void NewTaskList()
    {
        string? name = Dialogs.Ask(this, L("New list", "قائمة جديدة"), L("List name", "اسم القائمة"), valid: n => n.Length is > 0 and <= 60 && !n.StartsWith('$') && !prefs.TaskLists.Contains(n, StringComparer.CurrentCultureIgnoreCase));
        if (name == null)
            return;
        prefs.TaskLists.Add(name);
        vault.Save(prefs);
        taskFilter = name;
        if (page == Page.Tasks)
            BuildTasks();
    }
    void TasksChanged()
    {
        if (page == Page.Tasks)
            BuildTasks();
        DrawDay();
    }
    void SaveTask(Todo t)
    {
        vault.Put("todo", t.Id, t);
        TasksChanged();
    }
    void DeleteTask(Todo t)
    {
        if (!Dialogs.Confirm(this, DeleteText, t.Title, DeleteText))
            return;
        vault.Remove("todo", t.Id);
        TasksChanged();
    }
    Todo NewTask(bool myDay = false) => new()
    {
        List = taskFilter.StartsWith('$') ? "Tasks" : taskFilter,
        MyDay = myDay || taskFilter == "$my" ? DateTime.Today : null,
        Star = taskFilter == "$star",
        Due = taskFilter == "$due" ? DateTime.Today : null
    };
    void TaskEditor(Todo? original, bool myDay = false)
    {
        var s = TaskForm(original, myDay);
        if (s.ShowDialog() == true)
            TasksChanged();
    }
    internal Sheet TaskForm(Todo? original, bool myDay = false)
    {
        var item = original == null ? NewTask(myDay) : original with
        {
        };
        var s = new Sheet(this, original == null ? NewTaskText : L("Edit task", "تعديل المهمة"), 465);
        var title = Box(item.Title);
        title.MaxLength = 400;
        var list = Choice(prefs.TaskLists.Select(TaskListTitle), Math.Max(0, prefs.TaskLists.IndexOf(item.List)));
        var due = new DatePicker { SelectedDate = item.Due };
        var repeat = Choice(Enum.GetValues<Repeat>().Select(RepeatText), (int)item.Repeat);
        var star = Tick(TaskListTitle("$star"), item.Star);
        var today = Tick(MyDayText, item.MyDay == DateTime.Today);
        var note = Box(item.Notes, true);
        var fields = Cols(-2, 9, -2);
        Field(L("Due date", "تاريخ الاستحقاق"), due).Pos(fields);
        Field(L("Repeat", "التكرار"), repeat).Pos(fields, 2);
        var reminder = Btn(item.Reminder > 0 ? When(item.Reminder) : L("Remind me", "تذكيري"), () => { }, ClockIcon);
        reminder.Click += (_, _) =>
        {
            var d = Dialogs.PickTime(s, L("Reminder", "تذكير"), item.Reminder > Now ? DateTimeOffset.FromUnixTimeSeconds(item.Reminder) : DateTimeOffset.Now.AddHours(1));
            if (!d.HasValue)
                return;
            item.Reminder = d.Value.ToUnixTimeSeconds();
            reminder.Content = Txt(When(item.Reminder));
        };
        var clear = IB(Cross, L("Clear reminder", "مسح التذكير"), () => { item.Reminder = 0; reminder.Content = Txt(L("Remind me", "تذكيري")); }, 13);
        s.Add(Field(L("Task", "المهمة"), title), Field(L("List", "القائمة"), list), H(star, today.Space(22, 0, 0, 0)), fields,
            H(reminder, clear), Field(L("Notes", "ملاحظات"), note));
        if (original != null)
            s.Buttons.Children.Insert(0, IB(TrashIcon, DeleteText, () => { s.Close(); DeleteTask(original); }, 16, 34, "Danger").Space(0, 0, 8, 0));
        s.Loaded += (_, _) => title.Focus();
        s.Submit = () =>
        {
            item.Title = title.Text.Trim();
            if (item.Title == "")
                throw new UserProblem(L("Enter a task name.", "أدخل اسم المهمة."));
            item.List = prefs.TaskLists[list.SelectedIndex];
            item.Star = star.IsChecked == true;
            item.MyDay = today.IsChecked == true ? DateTime.Today : null;
            item.Notes = note.Text;
            item.Due = due.SelectedDate;
            item.Repeat = (Repeat)repeat.SelectedIndex;
            if (item.Repeat != Repeat.None && item.Due == null)
                item.Due = DateTime.Today;
            vault.Put("todo", item.Id, item);
            s.Tag = item;
            return Task.FromResult(true);
        };
        return s;
    }
    FrameworkElement TodoRow(Todo t, bool compact = false)
    {
        var row = Cols(35, -2, 36);
        var done = new CheckBox { IsChecked = t.Done, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }.Hint(L("Toggle complete", "تبديل حالة الإكمال"));
        done.Click += (_, _) => SaveTask(Schedule.Complete(t));
        done.Pos(row);
        var label = Txt(t.Title, compact ? 14 : 15, "Text", false, true);
        if (t.Done)
        {
            label.TextDecorations = TextDecorations.Strikethrough;
            label.Foreground = B("Muted");
        }
        var details = new List<string>();
        if (!compact)
            details.Add(TaskListTitle(t.List));
        if (t.Due.HasValue)
            details.Add(t.Due.Value.ToString("ddd, d MMM"));
        if (t.Repeat != Repeat.None)
            details.Add(RepeatText(t.Repeat));
        if (t.Reminder > 0)
            details.Add(When(t.Reminder));
        var body = V(label);
        if (details.Count > 0)
            body.Children.Add(Txt(string.Join("  ·  ", details), 12, t.Due < DateTime.Today && !t.Done ? "Danger" : "Muted", false, true).Space(0, 2, 0, 0));
        var b = new Button { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 7, 3, 7) }.Named(t.Title).WithClick(() => TaskEditor(t));
        b.ContextMenu = MenuOf(Item(t.MyDay == DateTime.Today ? L("Remove from My Day", "إزالة من يومي") : L("Add to My Day", "إضافة إلى يومي"),
            () => SaveTask(t with { MyDay = t.MyDay == DateTime.Today ? null : DateTime.Today }), CalendarIcon),
            Item(L("Edit", "تعديل"), () => TaskEditor(t), Edit), Item(DeleteText, () => DeleteTask(t), TrashIcon));
        b.Pos(row, 1);
        IB(t.Star ? "\uE735" : StarIcon, TaskListTitle("$star"), () => SaveTask(t with { Star = !t.Star }), 17, 32, t.Star ? "AccentText" : "Muted").Pos(row, 2);
        return Card(row, 6, 3, "Surface", !compact).Space(0, 0, 0, compact ? 2 : 6);
    }
    partial void BuildTasks()
    {
        bool sidebar = prefs.FolderPane && WorkspaceWidth > 660;
        var container = Cols(sidebar ? 228 : 0, -2).Space(7, 0, 11, 10);
        string[] filters = ["$my", "$star", "$due", "$all", "$done", .. prefs.TaskLists];
        string[] glyphs = ["\uE706", StarIcon, CalendarIcon, TasksIcon, "\uE930"];
        void FilterTasks(string id)
        {
            taskFilter = id;
            BuildTasks();
        }
        var nav = V(Txt(TasksText, 19, "Text", true).Space(11, 12, 0, 14)).Space(0, 0, 10, 0);
        for (int i = 0; i < filters.Length; i++)
        {
            var key = filters[i];
            if (i == 5)
                nav.Children.Add(Line().Space(7, 9, 7, 9));
            nav.Children.Add(SideOption(TaskListTitle(key), i < 5 ? glyphs[i] : "\uE8FD", taskFilter == key, () => FilterTasks(key)));
        }
        nav.Children.Add(Btn(L("New list", "قائمة جديدة"), NewTaskList, Plus, false, "AccentText").Space(0, 10, 0, 0));
        Scroll(nav).Pos(container).ShowIf(sidebar);
        var main = Rows(-1, -1, -2).Space(20, 18, 20, 18);
        var top = Cols(-2, -1).Pos(main);
        var caption = V(Txt(TaskListTitle(taskFilter), 25, "AccentText", true), Txt(DateTime.Today.ToString("D"), 13, "Muted").Space(0, 5, 0, 0));
        if (!sidebar)
            caption.Children.Add(Choice(filters.Select(TaskListTitle), Math.Max(0, Array.IndexOf(filters, taskFilter)), i => FilterTasks(filters[i])));
        caption.Pos(top);
        if (taskFilter != "$done")
            Tick(L("Show completed", "إظهار المكتملة"), showDone, value => { showDone = value; BuildTasks(); }).Pos(top, 1);
        var quick = Cols(-2, -1).Space(0, 17, 0, 14).Pos(main, 0, 1);
        var input = Box();
        input.MaxLength = 400;
        input.Named(NewTaskText).Pos(quick);
        var hint = Txt(L("Add a task", "إضافة مهمة"), 14, "Muted").Space(12, 0, 0, 0).Pos(quick);
        hint.IsHitTestVisible = false;
        input.TextChanged += (_, _) => hint.ShowIf(input.Text == "");
        void Create()
        {
            if (input.Text.Trim().Length == 0)
            {
                TaskEditor(null);
                return;
            }
            var item = NewTask() with
            {
                Title = input.Text.Trim()
            };
            if (taskFilter == "$done")
                taskFilter = "$all";
            SaveTask(item);
        }
        input.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Create(); } };
        Btn(L("Add", "إضافة"), Create, Plus, true).Space(8, 0, 0, 0).Pos(quick, 1);
        var tasks = TaskList(taskFilter, term).Where(t => showDone || !t.Done || taskFilter == "$done").ToArray();
        if (tasks.Length == 0)
            EmptyModule(TasksIcon, L("No tasks here yet", "لا توجد مهام هنا بعد"),
            L("Add a task with a due date, repeat schedule or reminder.", "أضف مهمة مع تاريخ استحقاق أو تكرار أو تذكير."), NewTaskText, () => TaskEditor(null)).Pos(main, 0, 2);
        else
        {
            var list = V();
            foreach (var t in tasks)
                list.Children.Add(TodoRow(t));
            Scroll(list).Pos(main, 0, 2);
        }
        Card(main).Pos(container, 1);
        work.Child = container;
    }
    partial void BuildMyDay(Border destination)
    {
        var pane = Rows(48, 40, 1, -2, -1);
        var top = Cols(-2, 34);
        top.Pos(pane);
        Txt(MyDayText, 19, "Text", true).Space(15, 0, 0, 0).Pos(top);
        IB(Cross, CloseText, ToggleDay, 14, 30).Pos(top, 1);
        var strip = H().Space(6, 0, 0, 0);
        strip.Children.Add(Tab(CalendarText, dayTab == 0, () => { dayTab = 0; DrawDay(); }));
        strip.Children.Add(Tab(TasksText, dayTab == 1, () => { dayTab = 1; DrawDay(); }));
        strip.Pos(pane, 0, 1);
        Line().Pos(pane, 0, 2);
        var body = V().Space(10, 10, 10, 5);
        if (dayTab == 0)
        {
            var events = Events(DateTime.Today, DateTime.Today.AddDays(7));
            for (int i = 0; i < 7; i++)
            {
                var day = DateTime.Today.AddDays(i);
                var items = events.Where(e => e.On(day)).ToList();
                if (i > 0 && items.Count == 0)
                    continue;
                body.Children.Add(Txt(day.ToString("dddd, d MMM"), 14, "Text", true).Space(6, 9, 0, 5));
                if (items.Count == 0)
                    body.Children.Add(Note(L("Nothing scheduled today", "لا توجد مواعيد اليوم")).Space(6, 5, 0, 8));
                foreach (var e in items)
                    body.Children.Add(EventRow(e));
            }
        }
        else
        {
            var tasks = TaskList("$my");
            if (tasks.Count == 0)
                body.Children.Add(Note(L("Add a task for today or give it today's due date.", "أضف مهمة ليومك أو عيّن تاريخ استحقاق اليوم.")));
            foreach (var t in tasks)
                body.Children.Add(TodoRow(t, true));
        }
        Scroll(body).Pos(pane, 0, 3);
        var b = Btn(dayTab == 0 ? NewEventText : NewTaskText, () => { if (dayTab == 0) EventEditor(null, NextHour(DateTime.Today)); else TaskEditor(null, true); }, Plus, true);
        b.Space(13, 9, 13, 14).Pos(pane, 0, 4);
        destination.Child = Card(pane).Space(0, 3, 9, 10);
    }
    partial void CheckOrganizerReminders()
    {
        foreach (var t in vault.All<Todo>("todo").Where(x => !x.Done && x.Reminder is > 0 && x.Reminder <= Now))
        {
            vault.Put("todo", t.Id, t with
            {
                Reminder = 0
            });
            Notify(TasksText, L("A task reminder is due.", "حان وقت تذكير بمهمة."));
        }
        var all = Events(DateTime.Now.AddHours(-1), DateTime.Now.AddDays(8));
        foreach (var occ in all)
        {
            var item = occ.Item;
            if (item.AlertMinutes < 0 || item.Response.Equals("declined", StringComparison.OrdinalIgnoreCase))
                continue;
            var due = occ.Start.AddMinutes(-item.AlertMinutes).ToUnixTimeSeconds();
            if (due <= Now && due > Now - 3600 && due > item.Alerted && occ.End > DateTimeOffset.Now)
            {
                item.Alerted = due;
                vault.Put("event", item.Id, item);
                Notify(CalendarText, L("Upcoming event at ", "موعد قادم في ") + occ.Time);
            }
        }
    }
}
