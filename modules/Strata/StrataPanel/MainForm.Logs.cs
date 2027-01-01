using System.Collections.Concurrent;
using StrataOps.Core;

namespace StrataPanel;

internal sealed partial class MainForm
{
    // ---------- Logging ----------

    private const int MaxLogLines = 2000;

    private readonly BlockingCollection<string> logQueue = new(new ConcurrentQueue<string>(), 4000);
    private Thread? logWriter;

    private void StartLogWriter()
    {
        if (logWriter != null) return;
        logWriter = new Thread(LogWriterLoop)
        {
            IsBackground = true,
            Name = "StrataPanel.LogWriter"
        };
        logWriter.Start();
    }

    private void LogWriterLoop()
    {
        foreach (string line in logQueue.GetConsumingEnumerable())
        {
            try
            {
                // LogManager stamps the line once; disk work stays off the UI thread.
                LogManager.AppendLine(uiLogPath, line);
            }
            catch
            {
                // Disk trouble must never break the UI or the writer thread.
            }
        }
    }

    private void StopLogWriter()
    {
        try
        {
            logQueue.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
        }

        Thread? writer = logWriter;
        logWriter = null;
        writer?.Join(TimeSpan.FromSeconds(2));
    }

    private void EnqueueLogLine(string masked)
    {
        if (logQueue.IsAddingCompleted) return;
        try
        {
            // Never block the UI thread on a slow writer; drop the line when the backlog is full.
            logQueue.TryAdd(masked);
        }
        catch (InvalidOperationException)
        {
            // Writer already shut down (ObjectDisposedException derives from this).
        }
    }

    private void SafeAppend(string text, Color color)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke((Action)(() => Append(text, color)));
        }
        catch
        {
            // Ignore shutdown races.
        }
    }

    private void Append(string line, Color color)
    {
        if (IsDisposed) return;

        string masked = LogManager.MaskSecrets(line);
        if (busy)
        {
            StartLogWriter();
            EnqueueLogLine(masked);
        }
        TrimLog();

        log.SelectionStart = log.TextLength;
        log.SelectionColor = Color.FromArgb(91, 100, 116);
        log.AppendText($"{DateTime.Now:HH:mm:ss}  ");
        log.SelectionColor = color;
        log.AppendText(masked + Environment.NewLine);
        log.SelectionStart = log.TextLength;
        log.ScrollToCaret();
    }

    /// <summary>Drops the oldest lines instead of clearing the box, keeping the remaining run colors intact.</summary>
    private void TrimLog()
    {
        int lastLine = log.GetLineFromCharIndex(log.TextLength);
        if (lastLine < MaxLogLines) return;

        int firstKeepLine = lastLine - MaxLogLines + 1;
        int cut = log.GetFirstCharIndexFromLine(firstKeepLine);
        if (cut <= 0) return;

        int selStart = Math.Max(0, log.SelectionStart - cut);
        int selLength = Math.Max(0, Math.Min(log.SelectionLength, log.TextLength - cut));

        log.Select(0, cut);
        log.SelectedText = string.Empty;

        selStart = Math.Min(selStart, log.TextLength);
        selLength = Math.Min(selLength, log.TextLength - selStart);
        log.Select(selStart, selLength);
    }
}
