using System.Text;
using System.Text.RegularExpressions;

namespace StrataOps.Core;

internal static class LogMasking
{
    internal static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Authorization 头：Authorization: Bearer <token> / Authorization=Basic <blob>
    private static readonly Regex AuthHeaderPattern = new(
        @"(?i)(authorization[ \t]*[""']?[ \t]*[:=][ \t]*[""']?)(?:bearer[ \t]+)?[^\s""',;]+",
        RegexOptions.Compiled);

    // 凭据键值：password / token / secret / api_key …，值若带引号则整段引号内容一并掩码。
    private static readonly Regex SecretPattern = new(
        @"(?i)(password|passwd|token|secret|api[_-]?key)([ \t]*[""']?[ \t]*[:=][ \t]*|[ \t]+)(""[^""\r\n]*""|'[^'\r\n]*'|[^\s""']+)",
        RegexOptions.Compiled);

    // 裸 OpenAI 风格密钥：sk- 前缀后至少 12 个字符。
    private static readonly Regex BareKeyPattern = new(
        @"(?<![A-Za-z0-9_])sk-[A-Za-z0-9_-]{12,}",
        RegexOptions.Compiled);

    // 单行日志上限；超长内容截断并以 … 结尾，避免一条消息淹没整屏/整个日志文件。
    internal const int MaxLogLineLength = 2000;

    // 已展开 \r/\n 之后，把剩余的 C0 控制字符（如制表符）连跑压成一个空格。
    private static readonly Regex ControlRunPattern = new(
        @"[\x00-\x1F\x7F]+",
        RegexOptions.Compiled);

    internal static string Sanitize(string? text, int maxLength = MaxLogLineLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string flat = text.Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ");
        flat = ControlRunPattern.Replace(flat, " ");
        if (flat.Length > maxLength)
        {
            flat = string.Concat(flat.AsSpan(0, maxLength - 1), "…".AsSpan());
        }

        return flat;
    }

    internal static string Mask(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string masked = AuthHeaderPattern.Replace(text, "$1***");
        masked = SecretPattern.Replace(masked, "$1$2***");
        return BareKeyPattern.Replace(masked, "***");
    }
}
