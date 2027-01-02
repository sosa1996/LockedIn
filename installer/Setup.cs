using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace LockedInSetup
{
    internal static partial class Product
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--verify")
            {
                try
                {
                    return VerifyInIsolation();
                }
                catch (Exception) { return 28; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (!Environment.Is64BitOperatingSystem || Environment.OSVersion.Version.Major < 10)
                    Fail(L("Windows 10 or later (x64) is required.", "يلزم Windows 10 أو إصدار أحدث (x64)."));
                if ((args.Length == 2 && args[0] == "--update") || (args.Length == 3 && args[0] == "--update-portable"))
                {
                    if (!WaitForExit(args[1]))
                        Fail(L("LockedIn is still running.", "لا يزال LockedIn قيد التشغيل."));
                    return Locked(delegate
                    {
                        if (args[0] == "--update-portable")
                        {
                            EnsureClosed(delegate { ReplacePortable(args[2], new Version(VersionText)); });
                        }
                        else
                        {
                            VerifyFiles(Location, false);
                            Install(false);
                        }
                        return 0;
                    });
                }
                if (args.Length != 0)
                    return 2;
                return Locked(delegate
                {
                    using (var setup = new Wizard())
                    {
                        Application.Run(setup);
                        return setup.Result;
                    }
                });
            }
            catch (Exception ex) { return Error(ex); }
        }
        static void Install(bool desktop)
        {
            EnsureClosed(delegate
            {
                InstallFiles(Location, delegate { Register(desktop); });
            });
        }
        // Compact only the new executable under our exclusive handle, before the
        // normal hash check. Windows can map its pages without unpacking the
        // entire runtime at launch. Other filesystems keep the ordinary copy.
        [StructLayout(LayoutKind.Sequential)]
        struct CompressionInfo { public uint Algorithm, Flags; }
        [DllImport("WofUtil.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int WofSetFileDataLocation(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint provider,
            ref CompressionInfo info, uint length);
        static void CompactExecutable(FileStream file)
        {
            const uint FileProvider = 2, Lzx = 1;
            var info = new CompressionInfo { Algorithm = Lzx, Flags = 0 };
            try { WofSetFileDataLocation(file.SafeFileHandle, FileProvider, ref info, (uint)Marshal.SizeOf(info)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        static void Extract(string stage, bool portable = false)
        {
            foreach (string name in Files)
            {
                bool packed = name == "LockedIn.exe";
                using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(packed ? name + ".lzms" : name))
                using (var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    if (input == null)
                        throw new InvalidDataException();
                    if (packed) Payload.Extract(input, output);
                    else input.CopyTo(output);
                    output.Flush(true);
                    if (packed && !portable) CompactExecutable(output);
                }
            }
            VerifyFiles(stage, false, portable);
            string[] manifest = File.ReadAllLines(Path.Combine(stage, Marker));
            if (manifest[0] != MarkerId || manifest[1] != VersionText)
                throw new InvalidDataException();
        }
        // No registration or shortcuts for portable copies. Only replace a
        // genuine, older LockedIn executable, never a directory or its siblings.
        static void VerifyPortable(string exe, Version incoming)
        {
            if (!Same(exe, Path.GetFullPath(exe)) || !Same(Path.GetFileName(exe), App) ||
                !File.Exists(exe) || Same(exe, Path.Combine(Location, App))) throw new InvalidDataException();
            string directory = Path.GetDirectoryName(exe);
            VerifyPath(directory, true);
            if (File.Exists(Path.Combine(directory, Marker))) throw new InvalidDataException();
            Regular(exe);
            FileVersionInfo file = FileVersionInfo.GetVersionInfo(exe);
            if (file.ProductName != "LockedIn" || file.OriginalFilename != "LockedIn.dll" ||
                new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart) >= incoming)
                Fail(L("This portable copy cannot be updated.", "لا يمكن تحديث هذه النسخة المحمولة."));
        }
        static void CompactPortable(string path, string expected)
        {
            // ReplaceFile preserves the old file's compression attributes.
            // Compact the verified replacement while the backup still exists.
            Regular(path);
            FileStream file;
            try { file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (UnauthorizedAccessException) { return; }
            catch (IOException) { return; }
            using (file)
            {
                if (Digest(file) != expected) throw new InvalidDataException();
                CompactExecutable(file);
            }
        }
        static void ReplacePortable(string exe, Version incoming)
        {
            VerifyPortable(exe, incoming);
            string directory = Path.GetDirectoryName(exe);
            string stage = Path.Combine(directory, ".LockedIn.Stage." + Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(stage, "previous.exe");
            string original = Digest(exe);
            try
            {
                Directory.CreateDirectory(stage);
                Extract(stage, true);
                string replacement = Path.Combine(stage, App);
                string expected = Digest(replacement);
                VerifyPortable(exe, incoming);
                if (Digest(exe) != original) throw new InvalidDataException();
                File.Replace(replacement, exe, backup);
                try
                {
                    CompactPortable(exe, expected);
                    if (Digest(exe) != expected) throw new InvalidDataException();
                }
                catch
                {
                    File.Replace(backup, exe, null);
                    throw;
                }
                File.Delete(backup);
            }
            finally { CleanupStage(stage); }
        }
        static void CleanupStage(string stage)
        {
            try
            {
                if (!Directory.Exists(stage))
                    return;
                Regular(stage);
                foreach (string name in Files)
                    File.Delete(Path.Combine(stage, name));
                Directory.Delete(stage, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // Use same-volume moves. Never recursively delete an existing installation.
        internal static void InstallFiles(string directory, Action afterCopy)
        {
            VerifyFiles(directory, true);
            var parent = Directory.GetParent(directory).FullName;
            var stage = Path.Combine(parent, ".LockedIn.Stage." + Guid.NewGuid().ToString("N"));
            var backup = Path.Combine(parent, ".LockedIn.Backup." + Guid.NewGuid().ToString("N"));
            var moved = new List<string>();
            var copied = new List<string>();
            bool success = false;
            try
            {
                Directory.CreateDirectory(stage);
                Extract(stage);
                Directory.CreateDirectory(directory);
                VerifyFiles(directory, true);
                if (File.Exists(Path.Combine(directory, Marker)))
                {
                    Directory.CreateDirectory(backup);
                    foreach (var name in Files)
                    {
                        File.Move(Path.Combine(directory, name), Path.Combine(backup, name));
                        moved.Add(name);
                    }
                }
                foreach (var name in Files)
                {
                    File.Move(Path.Combine(stage, name), Path.Combine(directory, name));
                    copied.Add(name);
                }
                VerifyFiles(directory, false);
                afterCopy();
                success = true;
            }
            catch
            {
                foreach (var name in copied)
                    File.Delete(Path.Combine(directory, name));
                foreach (var name in moved)
                    File.Move(Path.Combine(backup, name), Path.Combine(directory, name));
                if (Directory.Exists(backup))
                    Directory.Delete(backup, false);
                throw;
            }
            finally
            {
                CleanupStage(stage);
                if (success)
                    CleanupStage(backup);
            }
        }
        static int VerifyInIsolation()
        {
            // No HKCU, Start menu, desktop or profile writes on this path. Both
            // successful installs and rollback use a new, empty temporary directory.
            string root = Path.Combine(Path.GetTempPath(), "LockedIn.SetupCheck." + Guid.NewGuid().ToString("N"));
            string target = Path.Combine(root, "program");
            string portable = Path.Combine(root, App);
            string link = Path.Combine(root, "check.lnk"), exe = Path.Combine(target, App);
            string extra = Path.Combine(target, "unrelated.txt");
            int progress = 20;
            try
            {
                Directory.CreateDirectory(root);
                InstallFiles(target, delegate
                {
                });
                progress = 21;
                if (InstalledKiB(target) <= 0) return progress;
                if (!Link(link, exe, true) || Link(link, exe, true))
                    return progress;
                Link(link, exe, false);
                if (File.Exists(link))
                    return progress;
                progress = 22;
                var start = new ProcessStartInfo(exe, "--self-test");
                start.WorkingDirectory = target;
                start.UseShellExecute = false;
                start.WindowStyle = ProcessWindowStyle.Hidden;
                using (var app = Process.Start(start))
                {
                    if (!app.WaitForExit(60000) || app.ExitCode != 0)
                        return progress;
                }
                progress = 23;
                var previous = Digest(exe);
                File.WriteAllText(extra, "preserve me");
                bool rolledBack = false;
                try
                {
                    InstallFiles(target, delegate
                    {
                        throw new OperationCanceledException();
                    });
                }
                catch (OperationCanceledException) { rolledBack = true; }
                if (!rolledBack || Digest(exe) != previous || !File.Exists(extra))
                    return progress;
                progress = 24;
                InstallFiles(target, delegate
                {
                });
                VerifyFiles(target, false);
                string marker = Path.Combine(target, Marker);
                string original = File.ReadAllText(marker);
                progress = 27;
                string[] testMarker = File.ReadAllLines(marker);
                testMarker[0] = LegacyMarker;
                testMarker[1] = "1.7.4";
                File.WriteAllLines(marker, testMarker);
                InstallFiles(target, delegate { });
                VerifyFiles(target, false);
                if (File.ReadAllText(marker) != original || File.ReadAllText(extra) != "preserve me")
                    return progress;
                testMarker[1] = "65535.0.0";
                File.WriteAllLines(marker, testMarker);
                try { VerifyFiles(target, false); return progress; }
                catch (InvalidDataException) { }
                testMarker[0] = MarkerId;
                File.WriteAllLines(marker, testMarker);
                try { InstallFiles(target, delegate { }); return progress; }
                catch (InvalidDataException) { }
                if (File.ReadAllLines(marker)[1] != testMarker[1] || Digest(exe) != previous)
                    return progress;
                File.WriteAllText(marker, original);
                progress = 29;
                File.Copy(exe, portable);
                try { VerifyPortable(portable, new Version(VersionText)); return progress; }
                catch (InvalidDataException) { }
                try { VerifyPortable(exe, new Version(65535, 0, 0)); return progress; }
                catch (InvalidDataException) { }
                ReplacePortable(portable, new Version(65535, 0, 0));
                if (Digest(portable) != previous || File.Exists(Path.Combine(root, Marker)) || !File.Exists(extra)) return progress;
                File.WriteAllText(marker, "modified");
                progress = 25;
                bool refused = false;
                try
                {
                    InstallFiles(target, delegate
                    {
                    });
                }
                catch (InvalidDataException) { refused = true; }
                if (!refused || File.ReadAllText(marker) != "modified")
                    return progress;
                File.WriteAllText(marker, original);
                progress = 26;
                RemoveOwnedFiles(target);
                if (File.Exists(exe) || File.Exists(marker) || File.ReadAllText(extra) != "preserve me")
                    return progress;
                return 0;
            }
            catch (Exception) { return progress; }
            finally
            {
                try
                {
                    File.Delete(link);
                    File.Delete(portable);
                    File.Delete(extra);
                    CleanupStage(target);
                    if (Directory.Exists(root))
                        Directory.Delete(root, false);
                }
                catch (IOException) { }
            }
        }

        sealed class Wizard : Form
        {
            readonly CheckBox desktop, launch;
            readonly Button install, cancel;
            readonly ProgressBar progress;
            bool running;
            internal int Result = 2;
            internal Wizard()
            {
                SuspendLayout();
                AutoScaleDimensions = new SizeF(96, 96);
                AutoScaleMode = AutoScaleMode.Dpi;
                Font = new Font("Segoe UI", 10);
                Icon = Icon.ExtractAssociatedIcon(Self);
                Text = L("Install LockedIn", "تثبيت LockedIn");
                StartPosition = FormStartPosition.CenterScreen;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MinimizeBox = false;
                MaximizeBox = false;
                BackColor = Color.White;
                ForeColor = Color.FromArgb(33, 35, 39);
                ClientSize = new Size(534, 322);
                if (Arabic)
                {
                    RightToLeft = RightToLeft.Yes;
                    RightToLeftLayout = true;
                }
                var banner = new Panel { Bounds = new Rectangle(0, 0, 534, 78), BackColor = Color.FromArgb(228, 241, 252) };
                banner.Controls.Add(new PictureBox { Image = Icon.ToBitmap(), Bounds = new Rectangle(26, 17, 44, 44), SizeMode = PictureBoxSizeMode.Zoom });
                banner.Controls.Add(new Label { Text = "LockedIn", Bounds = new Rectangle(82, 9, 345, 39), Font = new Font("Segoe UI Semibold", 18) });
                banner.Controls.Add(new Label { Text = "Windows x64  ·  " + VersionText, Bounds = new Rectangle(84, 48, 345, 24), ForeColor = Color.FromArgb(53, 82, 113) });
                Controls.Add(banner);
                Controls.Add(new Label
                {
                    Text = L("Install for your Windows account", "تثبيت لحساب Windows الخاص بك"),
                    Font = new Font("Segoe UI Semibold", 12),
                    Bounds = new Rectangle(23, 92, 490, 29)
                });
                Controls.Add(new Label
                {
                    Text = Product.Location,
                    AutoEllipsis = true,
                    Bounds = new Rectangle(25, 122, 484, 27),
                    RightToLeft = RightToLeft.No,
                    ForeColor = Color.FromArgb(67, 72, 83)
                });
                desktop = new CheckBox { Text = L("Create a desktop shortcut", "إنشاء اختصار على سطح المكتب"), Bounds = new Rectangle(27, 159, 475, 28) };
                launch = new CheckBox { Text = L("Open LockedIn after installation", "فتح LockedIn بعد التثبيت"), Checked = true, Bounds = new Rectangle(27, 189, 475, 28) };
                Controls.Add(desktop);
                Controls.Add(launch);
                progress = new ProgressBar { Bounds = new Rectangle(25, 228, 484, 6), Style = ProgressBarStyle.Marquee, Visible = false };
                Controls.Add(progress);
                var footer = new Panel { Bounds = new Rectangle(0, 250, 534, 72), BackColor = Color.FromArgb(246, 247, 249) };
                cancel = new Button { Text = L("Cancel", "إلغاء"), Bounds = new Rectangle(272, 18, 112, 35), BackColor = Color.White, FlatStyle = FlatStyle.Flat };
                cancel.FlatAppearance.BorderColor = Color.FromArgb(195, 200, 207);
                install = new Button { Text = L("Install", "تثبيت"), Bounds = new Rectangle(397, 18, 112, 35), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(15, 108, 189), ForeColor = Color.White };
                install.FlatAppearance.BorderSize = 0;
                cancel.Click += delegate
                {
                    Close();
                };
                install.Click += StartInstall;
                footer.Controls.Add(cancel);
                footer.Controls.Add(install);
                Controls.Add(footer);
                CancelButton = cancel;
                AcceptButton = install;
                FormClosing += delegate (object unused, FormClosingEventArgs e)
                {
                    if (running)
                        e.Cancel = true;
                };
                ResumeLayout(false);
            }
            async void StartInstall(object sender, EventArgs e)
            {
                running = true;
                progress.Visible = true;
                install.Enabled = cancel.Enabled = desktop.Enabled = launch.Enabled = false;
                bool addDesktop = desktop.Checked;
                try
                {
                    await Task.Run(delegate
                    {
                        Install(addDesktop);
                    });
                    Result = 0;
                }
                catch (Exception ex) { Result = Error(ex); }
                finally
                {
                    running = false;
                    progress.Visible = false;
                    install.Enabled = cancel.Enabled = desktop.Enabled = launch.Enabled = true;
                }
                if (Result == 0)
                {
                    if (launch.Checked)
                    {
                        try
                        {
                            var info = new ProcessStartInfo(Path.Combine(Product.Location, App));
                            info.WorkingDirectory = Product.Location;
                            info.UseShellExecute = false;
                            Process.Start(info).Dispose();
                        }
                        catch (Exception) { MessageBox.Show(L("Installed. Open LockedIn from the Start menu.", "تم التثبيت. افتح التطبيق من قائمة ابدأ."), "LockedIn"); }
                    }
                    else
                        MessageBox.Show(L("LockedIn is ready in your Start menu.", "تطبيق LockedIn جاهز في قائمة ابدأ."), "LockedIn");
                    Close();
                }
            }
        }
    }
}
