using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

internal record Reading(string state, string title, string primary, string secondary, string[] details)
{
    public Readiness? readiness { get; init; }
    public int schema => 1;
    public string module => typeof(Reading).Assembly.GetName().Name!["HubProbe.".Length..];
    public static Reading Error(string reason) => new("error", "未确认", reason, "其他模块可独立运行", []);
    public static Reading Unsupported(string primary, string source, IEnumerable<string> details) =>
        new("warning", "待适配", primary, source + " 格式未识别", [..details, "保留基础状态。请核对数据格式或更新对应检查器。"]);
}
internal sealed class ProbeFault(string reason) : Exception(reason);

internal static class Entry
{
    public static bool Details { get; private set; }

    public static async Task Main(string[] args)
    {
        // GUI-subsystem workers have redirected handles but no console code page.
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        bool stream = args is ["--stream"];
        using var input = stream ? new StreamReader(Console.OpenStandardInput(), Encoding.UTF8) : null;
        do
        {
            string? request = input != null ? input.ReadLine() : args is ["--details"] ? "details" : "sample";
            if (request is not ("sample" or "details")) return;
            Details = request == "details";
            Reading value;
            try { value = await Module.Sample(); }
            catch (ProbeFault e) { value = Reading.Error(e.Message); }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 740)
            { value = Reading.Error("检查器需要管理员权限"); }
            catch (Exception e) { value = Reading.Error("检测失败 · " + e.GetType().Name); }
            string line = JsonSerializer.Serialize(value);
            if (Encoding.UTF8.GetByteCount(line) > 65536)
                line = JsonSerializer.Serialize(Reading.Error("检查结果超过 64 KiB"));
            output.WriteLine(line);
        } while (stream);
    }
}

internal static class Local
{
    public static string Home(params string[] parts) => Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ..parts]);
    public static string Data(params string[] parts) => Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ..parts]);
    public static string Roam(params string[] parts) => Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ..parts]);
    public static string App(params string[] parts) => Data(["Programs", ..parts]);
    public static string Tools => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    public static string VersionSuffix(string? exe)
    {
        if (!string.Equals(Path.GetExtension(exe), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return "";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (info.FileMajorPart == 0 && info.FileMinorPart == 0 && info.FileBuildPart == 0 && info.FilePrivatePart == 0) return "";
            return $" {info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return ""; }
    }

    public static bool FormatMismatch(Exception e) =>
        e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException;

    // Never follow UNC or mapped network entries supplied by PATH or overrides.
    public static bool IsLocal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return false;
        try { return new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    public static string Folder(string fallback, params string[] variables)
    {
        foreach (var key in variables)
        {
            string? path = Environment.GetEnvironmentVariable(key)?.Trim(' ', '"');
            if (string.IsNullOrEmpty(path)) continue;
            if (!IsLocal(path)) throw new ProbeFault(key + " 需要本机绝对路径");
            return Path.GetFullPath(path);
        }
        if (!IsLocal(fallback)) throw new ProbeFault("未找到本机用户目录");
        return fallback;
    }

    public static IEnumerable<string> Bins(params string[] first) => first
        .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(x => x.Trim(' ', '"')))
        .Distinct(StringComparer.OrdinalIgnoreCase).Where(IsLocal);

    public static int Count(string name)
    {
        int n = 0;
        using var own = Process.GetCurrentProcess();
        int session = own.SessionId;
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try { if (process.SessionId == session) n++; }
                catch (InvalidOperationException) { }
            }
        }
        return n;
    }

    public static bool Live(int pid, DateTime at, string? name = null)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            using var own = Process.GetCurrentProcess();
            return process.SessionId == own.SessionId &&
                (name == null || name.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase)) &&
                process.StartTime.ToUniversalTime() <= at.ToUniversalTime().AddSeconds(2);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static byte[] Bytes(string path, int limit = 1048576)
    {
        using var io = Open(path);
        if (io.Length > limit) throw new ProbeFault("状态文件过大");
        byte[] data = new byte[io.Length];
        io.ReadExactly(data);
        return data;
    }

    public static JsonElement ReadJson(string path)
    {
        byte[] bytes = Bytes(path);
        int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        using var doc = JsonDocument.Parse(bytes.AsMemory(offset));
        return doc.RootElement.Clone();
    }

    // Only visit a matching object member. Skip unrelated values without converting them to strings.
    public static bool Member(ref Utf8JsonReader reader, string key)
    {
        if (reader.TokenType == JsonTokenType.None && !reader.Read()) throw new JsonException();
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool match = reader.ValueTextEquals(key);
            if (!reader.Read()) return false;
            if (match) return true;
            reader.Skip();
        }
        return false;
    }

    public static Utf8JsonReader Reader(byte[] bytes) => new(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(3) : bytes.AsSpan());

    public static string[] Tail(string path)
    {
        using var input = Open(path);
        int count = (int)Math.Min(input.Length, 32768);
        input.Position = input.Length - count;
        byte[] bytes = new byte[count];
        input.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public static int? Port(string key)
    {
        string? text = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!ushort.TryParse(text, out ushort value) || value == 0) throw new ProbeFault(key + " 端口无效");
        return value;
    }

    static readonly Lazy<HttpClient> Client = new(() => new HttpClient(new HttpClientHandler
        { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 262144 });

    public static Task<JsonElement> Loopback(int port, string route) =>
        Loopback(new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), port, route).Uri.AbsoluteUri);

    public static async Task<JsonElement> Loopback(string url)
    {
        var uri = new Uri(url);
        if (uri.Scheme != "http" || uri.Host != IPAddress.Loopback.ToString() || uri.UserInfo != "" ||
            uri.Query != "" || uri.Fragment != "") throw new ProbeFault("仅允许本机状态接口");
        using var res = await Client.Value.GetAsync(uri);
        if (!res.IsSuccessStatusCode) throw new ProbeFault("HTTP " + (int)res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync());
        return doc.RootElement.Clone();
    }

    public static async Task<(int code, string body)> Run(string exe, params string[] args)
    {
        if (!File.Exists(exe)) throw new ProbeFault("未找到 " + Path.GetFileName(exe));
        var info = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardInput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var p = Process.Start(info) ?? throw new ProbeFault("本机检查未启动");
        p.StandardInput.Close();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        try
        {
            var stdout = ReadBounded(p.StandardOutput, limit.Token);
            var stderr = p.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token);
            var exit = p.WaitForExitAsync(limit.Token);
            await Task.WhenAll(stdout, stderr, exit).WaitAsync(limit.Token);
            return (p.ExitCode, await stdout);
        }
        catch (OperationCanceledException) { throw new ProbeFault("本机检查超时"); }
        finally { try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { } }
    }

    static async Task<string> ReadBounded(StreamReader input, CancellationToken ct)
    {
        char[] chunk = new char[4096];
        var text = new StringBuilder();
        int n;
        while ((n = await input.ReadAsync(chunk.AsMemory(), ct)) > 0)
        {
            if (text.Length + n > 2 * 1024 * 1024) throw new ProbeFault("返回内容过长");
            text.Append(chunk, 0, n);
        }
        return text.ToString();
    }
}
