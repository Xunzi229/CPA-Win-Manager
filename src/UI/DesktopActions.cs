using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace CpaManager
{
    internal static class DesktopActions
    {
        public static bool Open(OperationLog log, string target, string context, Action<string> status = null)
        {
            try
            {
                string path = (target ?? "").Trim();
                Uri uri;
                if (Uri.TryCreate(path, UriKind.Absolute, out uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    path = uri.AbsoluteUri;
                else if (!File.Exists(path) && !Directory.Exists(path))
                    throw new FileNotFoundException("文件或目录不存在：" + path);

                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
                return true;
            }
            catch (Exception error)
            {
                string message = log.Report(context, error, status == null);
                if (status != null) status(message);
                return false;
            }
        }

        public static bool Copy(OperationLog log, string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                return true;
            }
            catch (Exception error)
            {
                log.Report("复制到剪贴板失败", error, true);
                return false;
            }
        }
    }
}
