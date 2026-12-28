using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace LockedInSetup
{
    internal static partial class Product
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            try
            {
                string installed = Path.Combine(Location, Remove);
                if (args.Length == 0 && Same(Self, installed))
                {
                    VerifyFiles(Location, false);
                    EnsureClosed();
                    // A running Windows executable is locked. Start a verified temporary
                    // copy so the installed copy can be removed. It accepts no target path.
                    string temp = Path.Combine(Path.GetTempPath(), "LockedIn.Remove." + Guid.NewGuid().ToString("N"));
                    VerifyPath(temp);
                    Directory.CreateDirectory(temp);
                    var helper = Path.Combine(temp, Remove);
                    File.Copy(Self, helper, false);
                    if (Digest(helper) != Digest(Self))
                        throw new InvalidDataException();
                    var start = new ProcessStartInfo(helper, "--remove " + Process.GetCurrentProcess().Id);
                    start.WorkingDirectory = temp;
                    start.UseShellExecute = false;
                    Process.Start(start).Dispose();
                    return 0;
                }
                if (args.Length != 2 || args[0] != "--remove" || Same(Self, installed) || !WaitForExit(args[1]))
                    return 2;
                return Locked(delegate
                {
                    VerifyFiles(Location, false);
                    if (Digest(Self) != Digest(installed))
                        return 3;
                    if (MessageBox.Show(L("Remove LockedIn and its shortcuts? Your encrypted profile, mail, credentials and drafts will stay on this PC.",
                        "هل تريد إزالة التطبيق واختصاراته؟ سيبقى ملفك المشفر بما فيه البريد وبيانات الاعتماد والمسودات على هذا الجهاز."),
                        "LockedIn", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        return 2;
                    EnsureClosed();
                    Unregister();
                    RemoveOwnedFiles(Location);
                    MessageBox.Show(L("LockedIn was removed. The local profile was kept.", "تمت إزالة LockedIn والاحتفاظ بالملف المحلي."), "LockedIn");
                    return 0;
                });
            }
            catch (Exception ex) { return Error(ex); }
        }
    }
}
