using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace StrataOps.Core;

public static class LogManager
{
    // 所有日志/回显路径共用的单行规范化：\r 与 \n 一律换成空格，控制字符连跑压成一个空格，
    // 超过 MaxLogLineLength 截断并以 … 标记。任何外部文本（profile id、异常消息）都不能借此伪造额外的日志行。
    public static string SanitizeLine(string? text, int maxLength = LogMasking.MaxLogLineLength)
        => LogMasking.Sanitize(text, maxLength);

    // Mask request credentials before displaying or appending diagnostic lines.
    public static string MaskSecrets(string text) => LogMasking.Mask(text);

    // 从文件尾部按块读取，只解码最后 lines 行，不再整文件扫描。
    public static string? TailLog(string filePath, int lines = 12) => LogTail.Read(filePath, lines);

    // 跨进程追加：用 FILE_APPEND_DATA 打开（内核把每次 Write 追加到当时的 EOF），
    // 整行一次 Write 写入；两个写者既不会互相覆盖，也不会把同一行截成两段。
    public static void AppendLine(string filePath, string line)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string formatted = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {SanitizeLine(line)}{Environment.NewLine}";
        byte[] bytes = LogMasking.Utf8NoBom.GetBytes(formatted);

        using SafeFileHandle handle = OpenAppendHandle(filePath);
        using var fs = new FileStream(handle, FileAccess.Write);
        fs.Write(bytes, 0, bytes.Length);
    }

    private static SafeFileHandle OpenAppendHandle(string filePath)
    {
        var security = default(SECURITY_ATTRIBUTES);
        nint raw = NativeMethods.CreateFileW(
            filePath,
            NativeMethods.FileAppendData,
            NativeMethods.FileShareRead | NativeMethods.FileShareWrite | NativeMethods.FileShareDelete,
            ref security,
            NativeMethods.OpenAlways,
            NativeMethods.FileAttributeNormal,
            nint.Zero);

        if (raw == NativeMethods.InvalidHandleValue)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"CreateFileW failed for '{filePath}' (error {err}).");
        }

        return new SafeFileHandle(raw, ownsHandle: true);
    }

    public static int RotateLogs(string logDir, int keepLatest = 30, int maxAgeDays = 14)
        => LogRotation.Delete(logDir, keepLatest, maxAgeDays);
}
