using System.Text;

namespace StrataOps.Core;

internal static class LogTail
{
    internal static string? Read(string filePath, int lines)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        if (lines <= 0)
        {
            return "";
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = fs.Length;
            if (length == 0)
            {
                return "";
            }

            const int blockSize = 8192;
            var blocks = new List<byte[]>();   // 由文件尾部往前收集
            var buffer = new byte[blockSize];
            long position = length;
            int newlineCount = 0;
            bool startReached = false;

            while (position > 0)
            {
                int toRead = (int)Math.Min(blockSize, position);
                position -= toRead;
                fs.Position = position;

                int read = 0;
                while (read < toRead)
                {
                    int n = fs.Read(buffer, read, toRead - read);
                    if (n <= 0)
                    {
                        break;
                    }
                    read += n;
                }

                if (read <= 0)
                {
                    break;
                }

                var block = new byte[read];
                Buffer.BlockCopy(buffer, 0, block, 0, read);
                blocks.Add(block);

                for (int i = read - 1; i >= 0; i--)
                {
                    if (block[i] == (byte)'\n')
                    {
                        newlineCount++;
                    }
                }

                startReached = position == 0;

                // 多找一行：块边界处的那一行可能被截断，必须丢弃。
                if (newlineCount > lines)
                {
                    break;
                }
            }

            if (blocks.Count == 0)
            {
                return "";
            }

            int total = 0;
            foreach (var block in blocks)
            {
                total += block.Length;
            }

            var tail = new byte[total];
            int offset = total;
            foreach (var block in blocks)
            {
                offset -= block.Length;
                Buffer.BlockCopy(block, 0, tail, offset, block.Length);
            }

            int start = 0;
            if (!startReached)
            {
                int firstNewline = Array.IndexOf(tail, (byte)'\n');
                start = firstNewline < 0 ? tail.Length : firstNewline + 1;
            }
            else if (tail.Length >= 3 && tail[0] == 0xEF && tail[1] == 0xBB && tail[2] == 0xBF)
            {
                start = 3;
            }

            string text = LogMasking.Utf8NoBom.GetString(tail, start, tail.Length - start);
            string[] raw = text.Split('\n');
            int end = raw.Length;
            if (end > 0 && raw[end - 1].Length == 0)
            {
                end--;   // 文件以换行结尾时 split 产生的空串
            }

            int begin = Math.Max(0, end - lines);
            var sb = new StringBuilder();
            for (int i = begin; i < end; i++)
            {
                string line = raw[i];
                if (line.Length > 0 && line[line.Length - 1] == '\r')
                {
                    line = line[..^1];
                }

                if (sb.Length > 0)
                {
                    sb.Append(Environment.NewLine);
                }

                sb.Append(LogMasking.Mask(line));
            }

            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }
}
