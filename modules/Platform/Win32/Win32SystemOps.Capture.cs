using System.Diagnostics;
using System.Text;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    /// <summary>Capture output, exit status and timeout. Start and read failures return -1.</summary>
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

public sealed class CaptureResult
{
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = "";
    public string StdErr { get; set; } = "";
    public bool TimedOut { get; set; }
    public string Text => StdOut + StdErr;
}
