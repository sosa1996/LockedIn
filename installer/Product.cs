// Compiled with the inbox Windows .NET Framework compiler. No elevation or device-wide registration.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace LockedInSetup
{
    internal static partial class Product
    {
        internal const string App = "LockedIn.exe", Remove = "Uninstall.exe", Marker = "LockedIn.install";
        internal const string MarkerId = "LockedIn per-user x64 v2", LegacyMarker = "LockedIn per-user x64";
        internal static readonly string[] Files = { App, Remove, Marker };
        internal static readonly string Location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LockedIn");
        internal static readonly string VersionText = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        internal static readonly string Self = Assembly.GetExecutingAssembly().Location;
        static readonly bool Arabic = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
        internal static string L(string en, string ar)
        {
            return Arabic ? ar : en;
        }
        static string StartLink
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "LockedIn.lnk");
            }
        }
        static string DesktopLink
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LockedIn.lnk");
            }
        }
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LockedIn";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        static void Fail(string reason)
        {
            throw new InvalidDataException(reason);
        }
        internal static string Digest(string path)
        {
            using (var file = File.OpenRead(path))
                return Digest(file);
        }
        static string Digest(Stream file)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
        }
        static void Regular(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                Fail(L("A symbolic link or junction is in the installation path.", "يحتوي مسار التثبيت على رابط رمزي أو نقطة اتصال."));
        }
        internal static void VerifyPath(string path, bool portable = false)
        {
            var directory = new DirectoryInfo(path);
            if (directory.FullName.StartsWith(@"\\"))
                Fail(L("Use a local drive.", "استخدم قرصًا محليًا."));
            var drive = new DriveInfo(directory.Root.FullName).DriveType;
            if (drive != DriveType.Fixed && (!portable || drive != DriveType.Removable))
                Fail(L("Use a local drive.", "استخدم قرصًا محليًا."));
            while (directory != null)
            {
                if (directory.Exists)
                    Regular(directory.FullName);
                directory = directory.Parent;
            }
        }
        // Ownership is intentionally narrow. Extra files are never enumerated for removal.
        internal static void VerifyFiles(string directory, bool allowEmpty, bool portable = false)
        {
            VerifyPath(directory, portable);
            if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                if (allowEmpty)
                    return;
                Fail(L("No installation was found.", "لم يتم العثور على تثبيت."));
            }
            var fail = L("This folder is occupied or contains a modified installation. Its files have been left alone.",
                "هذا المجلد مشغول أو يحتوي على تثبيت معدّل. تم ترك ملفاته دون تغيير.");
            foreach (string name in Files)
            {
                string path = Path.Combine(directory, name);
                if (!File.Exists(path))
                    Fail(fail);
                Regular(path);
            }
            string marker = Path.Combine(directory, Marker);
            if (new FileInfo(marker).Length > 500)
                Fail(fail);
            string[] lines = File.ReadAllLines(marker);
            if (lines.Length != 4 || (lines[0] != MarkerId && lines[0] != LegacyMarker) || lines[2] != Digest(Path.Combine(directory, App)) ||
                lines[3] != Digest(Path.Combine(directory, Remove)))
                Fail(fail);
            Version installed;
            // Only an intact installation from the old numbering series may
            // cross the version reset. All new installers write a v2 marker.
            if (!Version.TryParse(lines[1], out installed) || installed.Build < 0 || installed.Revision != -1 ||
                (installed > new Version(VersionText) &&
                 !(lines[0] == LegacyMarker && installed <= new Version(1, 7, 4))))
                Fail(L("A newer or incompatible version is already installed.", "يوجد إصدار أحدث أو غير متوافق مثبت بالفعل."));
        }
        internal static bool WaitForExit(string value)
        {
            int id;
            if (!int.TryParse(value, out id) || id <= 0 || id == Process.GetCurrentProcess().Id)
                return false;
            try
            {
                using (var p = Process.GetProcessById(id))
                    return p.WaitForExit(30000);
            }
            catch (ArgumentException) { return true; }
        }
        // Hold the same lock as the desktop app through the entire file swap.
        // A second launch must not open the profile while setup replaces files.
        internal static void EnsureClosed(Action work = null)
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            using (var app = new System.Threading.Mutex(false, @"Local\LockedIn.Desktop." + sid))
            {
                try
                {
                    if (!app.WaitOne(0))
                        Fail(L("Exit LockedIn first, including its notification area icon.", "أغلق LockedIn أولًا بما في ذلك أيقونة منطقة الإعلام."));
                }
                catch (System.Threading.AbandonedMutexException) { }
                try { if (work != null) work(); }
                finally { app.ReleaseMutex(); }
            }
        }
        internal static void RemoveOwnedFiles(string directory)
        {
            VerifyFiles(directory, false);
            foreach (string name in Files)
                File.Delete(Path.Combine(directory, name));
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory, false);
        }
        // Use the Windows Shell Link interface. Only links whose targets match this installation are ours.
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink
        {
        }
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int length, IntPtr detail, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription(IntPtr description, int length);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory(IntPtr directory, int length);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            void GetArguments(IntPtr args, int length);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation(IntPtr name, int length, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr owner, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
        internal static bool Link(string path, string exe, bool create)
        {
            if (!File.Exists(path) && !create)
                return false;
            var shortcut = (IShellLinkW)new ShellLink();
            var file = (System.Runtime.InteropServices.ComTypes.IPersistFile)shortcut;
            try
            {
                if (File.Exists(path))
                {
                    Regular(path);
                    file.Load(path, 0);
                    var target = new System.Text.StringBuilder(2048);
                    shortcut.GetPath(target, target.Capacity, IntPtr.Zero, 4);
                    if (!Same(target.ToString(), exe))
                    {
                        if (create)
                            Fail(L("Another shortcut named LockedIn already exists.", "يوجد اختصار آخر باسم LockedIn."));
                        return false;
                    }
                    if (!create)
                        File.Delete(path);
                    return false;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                shortcut.SetPath(exe);
                shortcut.SetWorkingDirectory(Path.GetDirectoryName(exe));
                shortcut.SetIconLocation(exe, 0);
                shortcut.SetDescription("LockedIn");
                file.Save(path, true);
                return true;
            }
            finally { Marshal.ReleaseComObject(shortcut); }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetCompressedFileSizeW(string path, IntPtr high);
        internal static int InstalledKiB(string directory)
        {
            long bytes = 0;
            foreach (string name in Files)
            {
                string path = Path.Combine(directory, name);
                // All three payloads are bounded below 4 GiB. On volumes
                // without transparent compression this reports the normal size.
                uint size = GetCompressedFileSizeW(path, IntPtr.Zero);
                bytes += size == uint.MaxValue ? new FileInfo(path).Length : size;
            }
            return checked((int)((bytes + 1023) / 1024));
        }
        internal static void Register(bool desktop)
        {
            bool startMade = false, desktopMade = false, existing;
            string exe = Path.Combine(Location, App);
            using (var old = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                existing = old != null;
                if (existing && !Same(old.GetValue("InstallLocation") as string, Location))
                    Fail(L("Another product owns this installation entry.", "قيد التثبيت هذا تابع لمنتج آخر."));
            }
            try
            {
                startMade = Link(StartLink, exe, true);
                if (desktop)
                    desktopMade = Link(DesktopLink, exe, true);
                using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    key.SetValue("InstallLocation", Location);
                    key.SetValue("DisplayName", "LockedIn");
                    key.SetValue("DisplayVersion", VersionText);
                    key.SetValue("Publisher", "LockedIn");
                    key.SetValue("DisplayIcon", exe);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("EstimatedSize", InstalledKiB(Location), RegistryValueKind.DWord);
                    key.SetValue("UninstallString", "\"" + Path.Combine(Location, Remove) + "\"");
                }
            }
            catch
            {
                if (startMade)
                    Link(StartLink, exe, false);
                if (desktopMade)
                    Link(DesktopLink, exe, false);
                if (!existing)
                    Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
                throw;
            }
        }
        internal static void Unregister()
        {
            string exe = Path.Combine(Location, App);
            Link(StartLink, exe, false);
            Link(DesktopLink, exe, false);
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (run != null && Same(run.GetValue("LockedIn") as string, "\"" + exe + "\" --minimized"))
                    run.DeleteValue("LockedIn", false);
            }
            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                if (key == null || !Same(key.GetValue("InstallLocation") as string, Location))
                    return;
            }
            Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
        }
        internal static int Error(Exception ex)
        {
            MessageBox.Show(ex is InvalidDataException ? ex.Message :
                L("The operation could not finish. Exit LockedIn and check the available space and folder permissions.",
                "تعذّر إكمال العملية. أغلق LockedIn وتحقق من المساحة المتوفرة وأذونات المجلد."),
                "LockedIn", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        internal static int Locked(Func<int> action)
        {
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            bool first;
            using (var guard = new System.Threading.Mutex(true, @"Local\LockedIn.Setup." + sid, out first))
            {
                if (!first)
                    Fail(L("Setup is already running.", "التثبيت قيد التشغيل بالفعل."));
                try
                {
                    return action();
                }
                finally { guard.ReleaseMutex(); }
            }
        }
    }
}
