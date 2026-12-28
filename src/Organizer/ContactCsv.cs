using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace LockedIn;

internal record ContactBatch(List<Person> Contacts, int Invalid, int Duplicate);

internal static class ContactCsv
{
    static bool Formula(string value) => value.TrimStart() is ['=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠', ..];
    static string Quote(string value)
    {
        // Quote every field and shield leading formula characters from spreadsheet apps.
        if (Formula(value) || value.StartsWith('\'') || value.StartsWith('\t'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
    internal static byte[] Export(IEnumerable<Person> contacts)
    {
        var data = new StringBuilder("\uFEFFName,E-mail Address,Company,Mobile Phone,Notes,LockedIn Members\r\n");
        foreach (var p in contacts)
        {
            string[] row = [p.Name, p.Email, p.Organization, p.Phone, p.Notes, string.Join(";", p.Members)];
            data.Append(string.Join(",", row.Select(Quote))).Append("\r\n");
        }
        return Encoding.UTF8.GetBytes(data.ToString());
    }
    internal static ContactBatch Read(string path, IEnumerable<Person> existing)
    {
        using var source = File.Open(FileSafety.RequireLocal(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (source.Length > 10 * 1024 * 1024)
            throw new UserProblem(L("Choose a CSV under 10 MB.", "اختر ملف CSV أصغر من 10 ميغابايت."));
        using var parser = new TextFieldParser(source, new UTF8Encoding(false, true), true);
        parser.SetDelimiters(",");
        parser.TrimWhiteSpace = false;
        parser.HasFieldsEnclosedInQuotes = true;
        var header = parser.ReadFields() ?? throw new FormatException();
        int Column(params string[] keys) => Array.FindIndex(header, h => keys.Contains(h.Trim(), StringComparer.OrdinalIgnoreCase));
        int email = Column("E-mail Address", "Email Address", "E-mail 1 - Value", "Email 1 - Value", "Email", "البريد الإلكتروني", "عنوان البريد الإلكتروني");
        int name = Column("Name", "Full Name", "Display Name", "الاسم");
        int first = Column("First Name", "Given Name", "الاسم الأول");
        int last = Column("Last Name", "Family Name", "اسم العائلة");
        int phone = Column("Mobile Phone", "Phone 1 - Value", "Phone", "Business Phone", "الهاتف", "الهاتف المحمول");
        int company = Column("Company", "Organization 1 - Name", "Organization Name", "الشركة");
        int notes = Column("Notes", "ملاحظات");
        int group = Column("LockedIn Members");
        if (email < 0)
            throw new UserProblem(L("Include a header row with an Email column.", "أضف صف عناوين يحتوي على عمود البريد الإلكتروني."));
        static string Key(Person c) => c.Group ? "group:" + c.Name : c.Email;
        var known = existing.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<Person>();
        int invalid = 0, duplicate = 0;
        while (!parser.EndOfData)
        {
            if (results.Count + invalid + duplicate >= 25000)
                throw new UserProblem(L("Import at most 25,000 rows at once.", "استورد حتى 25,000 صف في كل مرة."));
            string[] row;
            try
            {
                row = parser.ReadFields() ?? [];
            }
            catch (MalformedLineException) { invalid++; continue; }
            string Field(int index)
            {
                var s = index >= 0 && index < row.Length ? row[index] : "";
                if (group >= 0 && s.StartsWith('\'') && (s.StartsWith("''") || s.StartsWith("'\t") || Formula(s[1..])))
                    return s[1..];
                return s;
            }
            var p = new Person
            {
                Name = Clean(Field(name), 160),
                Email = Field(email).Trim(),
                Phone = Clean(Field(phone), 100),
                Organization = Clean(Field(company)),
                Notes = Field(notes)
            };
            if (p.Name == "")
                p.Name = Clean(Field(first) + " " + Field(last), 160);
            if (p.Name == "")
                p.Name = p.Email;
            if (Field(group).Trim().Length != 0 && p.Email.Length == 0)
                p.Members = Field(group).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (p.Name == "" || p.Notes.Length > 65536 || (p.Group ? p.Members.Length > 500 || p.Members.Any(s => !ProviderOptions.AddressValid(s)) : !ProviderOptions.AddressValid(p.Email)))
            {
                invalid++;
                continue;
            }
            if (!known.Add(Key(p)))
            {
                duplicate++;
                continue;
            }
            results.Add(p);
        }
        return new(results, invalid, duplicate);
    }
}

public sealed partial class MainWindow
{
    void ImportContacts()
    {
        var open = new OpenFileDialog { Filter = "CSV (*.csv)|*.csv", Multiselect = false };
        if (open.ShowDialog(this) != true)
            return;
        var s = new Sheet(this, L("Import contacts", "استيراد جهات الاتصال"), 480, L("Import", "استيراد"));
        s.Accept.IsEnabled = false;
        s.Add(Note(L("Read a UTF-8 CSV from Outlook, Google or LockedIn. Existing entries are kept.", "قراءة ملف CSV بترميز UTF-8 من Outlook أو Google أو LockedIn. سيتم الاحتفاظ بالإدخالات الموجودة.")));
        s.Loaded += async (_, _) =>
        {
            try
            {
                var batch = await Task.Run(() => ContactCsv.Read(open.FileName, vault.All<Person>("person")));
                if (!s.IsVisible)
                    return;
                s.Add(Txt(L($"{batch.Contacts.Count} new entries", $"إدخالات جديدة {batch.Contacts.Count}"), 18, "Text", true),
                    Note(L($"Skipped {batch.Duplicate} duplicates and {batch.Invalid} invalid rows.", $"تم تجاوز {batch.Duplicate} صفوف مكررة و{batch.Invalid} صفوف غير صالحة.")));
                foreach (var item in batch.Contacts.Take(5))
                    s.Add(Txt(item.ToString(), 14, "Text", false, true));
                s.Submit = () =>
                {
                    vault.Atomic(() => { foreach (var p in batch.Contacts) vault.Put("person", p.Id, p); });
                    groupsOnly = batch.Contacts[0].Group;
                    selectedPerson = batch.Contacts[0].Id;
                    return Task.FromResult(true);
                };
                s.Accept.IsEnabled = batch.Contacts.Count > 0;
            }
            catch (Exception ex) { if (s.IsVisible) s.Warn(Problems.Describe(ex)); }
        };
        if (s.ShowDialog() == true)
        {
            term = "";
            search.Text = "";
            BuildPeople();
        }
    }
    void ExportContacts()
    {
        var save = new SaveFileDialog { FileName = "LockedIn-contacts.csv", Filter = "CSV (*.csv)|*.csv", DefaultExt = ".csv" };
        if (!Dialogs.Confirm(this, L("Export contacts", "تصدير جهات الاتصال"), L("Save all contacts, lists and notes in an unencrypted file?", "هل تريد حفظ كل جهات الاتصال والقوائم والملاحظات في ملف غير مشفر؟")) || save.ShowDialog(this) != true)
            return;
        Dialogs.Guard(this, () =>
        {
            if (!save.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                throw new UserProblem(L("Use a .csv filename.", "استخدم امتداد ‎.csv"));
            FileSafety.Download(save.FileName, ContactCsv.Export(vault.All<Person>("person")));
            Toast(L("Contacts exported", "تم تصدير جهات الاتصال"));
        });
    }
}
