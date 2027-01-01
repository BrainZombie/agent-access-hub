using System.Text;

namespace StrataOps.Core;

public sealed partial class Win32SystemOps
{
    private static readonly char[] QuoteTriggerChars = { ' ', '\t', '"' };

    /// <summary>
    /// Quotes one argument so CommandLineToArgvW (and the C runtime) parses it back unchanged.
    /// Unquoted when the value has no space/tab/quote; otherwise wrapped in quotes, with every
    /// backslash run doubled before a quote character and before the closing quote.
    /// Expected results:
    ///   ""               -> ""
    ///   a b              -> "a b"
    ///   a"b              -> "a\"b"
    ///   a\               -> a\           (no quoting needed)
    ///   a b\             -> "a b\\"
    /// </summary>
    public static string QuoteArgument(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Length == 0)
        {
            return "\"\"";
        }

        if (value.IndexOfAny(QuoteTriggerChars) < 0)
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 8);
        sb.Append('"');
        int backslashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
                continue;
            }

            if (backslashes > 0)
            {
                sb.Append('\\', backslashes);
                backslashes = 0;
            }

            sb.Append(c);
        }

        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}

/// <summary>
/// Detailed result of a captured child process run (M14); kept beside RunCapture so callers can
/// migrate without the legacy string-only contract changing.
/// </summary>
public sealed class CaptureResult
{
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = "";
    public string StdErr { get; set; } = "";
    public bool TimedOut { get; set; }
    public string Text => StdOut + StdErr;
}
