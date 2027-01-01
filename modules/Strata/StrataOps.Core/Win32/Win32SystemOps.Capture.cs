using System.Diagnostics;
using System.Text;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    // Kept for callers that only need the combined text; the detailed contract lives in
    // RunCaptureDetailed below.
    public string RunCapture(string fileName, string arguments, string workingDirectory, int timeoutMs = 15000)
        => RunCaptureDetailed(fileName, arguments, workingDirectory, timeoutMs).Text;

    /// <summary>
    /// Same capture contract as <see cref="RunCapture"/> but keeps the exit code, stderr and the
    /// timeout outcome. Start/read failures surface as ExitCode = -1 with the message in StdErr.
    /// </summary>
    public CaptureResult RunCaptureDetailed(string fileName, string arguments, string workingDirectory, int timeoutMs = 15000)
    {
        var result = new CaptureResult();
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                psi.WorkingDirectory = workingDirectory;
            }

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                result.ExitCode = -1;
                return result;
            }

            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();

            bool exited = proc.WaitForExit(timeoutMs);
            if (!exited)
            {
                result.TimedOut = true;
                try { proc.Kill(entireProcessTree: true); } catch { }
                try { Task.WaitAll(new Task[] { outTask, errTask }, 1000); } catch { }
            }
            else
            {
                try { Task.WaitAll(new Task[] { outTask, errTask }, 2000); } catch { }
            }

            result.StdOut = outTask.IsCompletedSuccessfully ? outTask.Result : "";
            result.StdErr = errTask.IsCompletedSuccessfully ? errTask.Result : "";
            result.ExitCode = exited ? proc.ExitCode : -1;
            return result;
        }
        catch (Exception ex)
        {
            result.ExitCode = -1;
            result.StdErr = ex.Message;
            return result;
        }
    }
}
