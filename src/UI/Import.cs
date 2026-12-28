using Microsoft.Win32;

namespace LockedIn;

public sealed partial class MainWindow
{
    bool importing;
    partial void ImportMail()
    {
        var picker = new OpenFileDialog
        {
            Title = L("Open mail files", "فتح ملفات بريد"),
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Email (*.eml, *.msg, *.pst)|*.eml;*.msg;*.pst|EML (*.eml)|*.eml|Outlook message (*.msg)|*.msg|Outlook archive (*.pst)|*.pst"
        };
        if (picker.ShowDialog(this) == true)
            ImportPaths(picker.FileNames);
    }
    partial void ImportPaths(string[] paths)
    {
        if (importing)
        {
            Toast(L("An import is in progress.", "عملية استيراد قيد التنفيذ."));
            return;
        }
        if (paths.Any(p => p.EndsWith(".pst", StringComparison.OrdinalIgnoreCase)) &&
            !Dialogs.Confirm(this, L("Import a PST archive", "استيراد أرشيف PST"),
                L("Use only a trusted, unprotected archive. LockedIn copies supported messages into local folders. Signed, encrypted or unsupported items may be skipped. The archive is opened read-only.",
                    "استخدم أرشيفًا موثوقًا غير محمي. ينسخ التطبيق الرسائل المدعومة إلى مجلدات محلية وقد يتخطى العناصر الموقّعة أو المشفرة أو غير المدعومة. يُفتح الأرشيف للقراءة فقط."), L("Import", "استيراد")))
            return;
        _ = Dialogs.GuardAsync(this, async () =>
        {
            importing = true;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            bool active = true;
            void Stop()
            {
                if (active)
                    cancel.Cancel();
            }
            try
            {
                var progress = new Progress<int>(n =>
                {
                    if (active && !closing)
                        Toast(L($"Imported {n} messages…", $"تم استيراد {n} رسالة…"), CancelText, Stop, 30);
                });
                Toast(L("Opening mail…", "جارٍ فتح البريد…"), CancelText, Stop, 30);
                var result = await Task.Run(() => Importer.Files(vault, paths, cancel.Token, progress), cancel.Token);
                active = false;
                if (closing)
                    return;
                toastTimer.Stop();
                toast.Visibility = Visibility.Collapsed;
                if (result.Last > 0)
                {
                    OpenFolder(Ids.Local, result.Folder);
                    Reload(result.Last);
                    await CurrentQuery;
                    if (Selected == null && vault.LetterById(result.Last) is { } m)
                        PopOut(m);
                }
                var info = L($"{result.Added} imported, {result.Duplicates} already present, {result.Skipped} skipped.",
                    $"تم استيراد {result.Added}، الموجود مسبقًا {result.Duplicates}، المتخطى {result.Skipped}.");
                if (result.Skipped > 0)
                    Dialogs.Info(this, L("Import results", "نتائج الاستيراد"), info + "\n" + string.Join("\n", result.Errors));
                else
                    Toast(info);
            }
            catch (OperationCanceledException) { if (!closing) { Toast(L("Import stopped. Completed items were kept.", "توقف الاستيراد وتم الاحتفاظ بالعناصر المكتملة.")); DrawPage(); } }
            finally { active = false; importing = false; }
        });
    }
}
