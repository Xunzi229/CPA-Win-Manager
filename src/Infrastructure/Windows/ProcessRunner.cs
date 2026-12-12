using System.Diagnostics;
using System.Text;
using System.Threading;

namespace CpaManager
{
    public static class ProcessRunner
    {
        public static int Run(
            string fileName,
            string arguments,
            string workingDirectory,
            int timeoutMs,
            Encoding encoding,
            out string stdout,
            out string stderr,
            out bool timedOut)
        {
            ProcessStartInfo psi = new ProcessStartInfo(fileName, arguments ?? "");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (!string.IsNullOrEmpty(workingDirectory))
            {
                psi.WorkingDirectory = workingDirectory;
            }
            if (encoding != null)
            {
                psi.StandardOutputEncoding = encoding;
                psi.StandardErrorEncoding = encoding;
            }

            string outStr = "";
            string errStr = "";
            timedOut = false;
            using (Process p = Process.Start(psi))
            {
                Thread outReader = new Thread(delegate()
                {
                    try { outStr = p.StandardOutput.ReadToEnd(); } catch { }
                });
                Thread errReader = new Thread(delegate()
                {
                    try { errStr = p.StandardError.ReadToEnd(); } catch { }
                });
                outReader.IsBackground = true;
                errReader.IsBackground = true;
                outReader.Start();
                errReader.Start();

                if (!p.WaitForExit(timeoutMs))
                {
                    timedOut = true;
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(3000); } catch { }
                    outReader.Join(1000);
                    errReader.Join(1000);
                    stdout = outStr ?? "";
                    stderr = errStr ?? "";
                    return -1;
                }
                outReader.Join(2000);
                errReader.Join(2000);
                stdout = outStr ?? "";
                stderr = errStr ?? "";
                return p.ExitCode;
            }
        }
    }
}
