#nullable enable

using System.Globalization;
using AndroidX.Core.Content;
using Avalonia.Threading;
using global::Android.Content;

namespace MajMusic.Android.Storage
{
    /// <summary>Stages a diagnostic snapshot and opens Android's system chooser for that file.</summary>
    internal static class AndroidDiagnosticShare
    {
        internal static async Task ShareAsync(Context context, string logText, CancellationToken cancellationToken)
        {
            var path = await Task.Run(() => StageAsync(context, logText, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => OpenChooser(context, path),
                DispatcherPriority.Normal, cancellationToken);
        }

        private static async Task<string> StageAsync(Context context, string logText, CancellationToken cancellationToken)
        {
            using var cache = context.CacheDir;
            var root = cache?.AbsolutePath ?? throw new IOException("Android 的临时文件目录不可用。");
            var directory = Directory.CreateDirectory(Path.Combine(root, "DiagnosticLogs"));
            var now = DateTimeOffset.UtcNow;
            var expires = now.UtcDateTime.AddDays(-2);
            foreach (var old in directory.EnumerateFiles("MajMusic-diagnostics-*.txt"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (old.LastWriteTimeUtc < expires)
                {
                    try { old.Delete(); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            var timestamp = now.ToString("yyyyMMdd-HHmmss-fffffff'Z'", CultureInfo.InvariantCulture);
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var path = Path.Combine(directory.FullName, $"MajMusic-diagnostics-{timestamp}-{suffix}.txt");
            await File.WriteAllTextAsync(path, logText, cancellationToken).ConfigureAwait(false);
            return path;
        }

        private static void OpenChooser(Context context, string path)
        {
            using var file = new Java.IO.File(path);
            using var uri = FileProvider.GetUriForFile(context, context.PackageName + ".diagnosticlogs", file)
                ?? throw new IOException("无法生成诊断日志的分享地址。");
            using var send = new Intent(Intent.ActionSend);
            send.SetType("text/plain");
            send.PutExtra(Intent.ExtraStream, uri);
            using var clip = ClipData.NewRawUri(Path.GetFileName(path), uri);
            send.ClipData = clip;
            send.AddFlags(ActivityFlags.GrantReadUriPermission);
            using var chooser = Intent.CreateChooser(send, "分享诊断日志")
                ?? throw new IOException("无法打开系统分享面板。");
            chooser.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(chooser);
        }
    }
}
