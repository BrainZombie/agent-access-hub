using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace StrataOps.Core;

public sealed partial class HttpProbeClient : IProbeClient
{
    public static HttpProbeClient Instance { get; } = new();

    // /queue includes each submitted graph. /api/prompt contains only a count.
    private static readonly HttpClient ComfyHttp = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromMilliseconds(300),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15)
    })
    { MaxResponseContentBufferSize = 4096, Timeout = TimeSpan.FromMilliseconds(950) };
    private static int coldProbe = 1;

    public int? ComfyRemaining(int port)
    {
        foreach (string host in new[] { "127.0.0.1", "[::1]" })
        {
            try
            {
                // A fresh CLI process pays the first HTTP/JIT cost too. Keep the
                // normal 350 ms deadline for every subsequent loopback attempt.
                using var deadline = new CancellationTokenSource(Interlocked.Exchange(ref coldProbe, 0) == 1 ? 950 : 350);
                using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{host}:{port}/api/prompt");
                using var response = ComfyHttp.Send(request, deadline.Token);
                if (!response.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(response.Content.ReadAsStream());
                return ParseComfyRemaining(doc.RootElement);
            }
            catch (HttpRequestException) { }
            // On Windows a refused IPv4 connection can time out before we reach ::1.
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException) { return null; }
        }
        return null;
    }

    internal static int? ParseComfyRemaining(JsonElement root) =>
        JsonRead.TryGetObject(root, "exec_info", out var info) &&
        info.TryGetProperty("queue_remaining", out var count) && count.ValueKind == JsonValueKind.Number &&
        count.TryGetInt32(out int n) && n >= 0 ? n : null;

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public bool IsPortOpen(int port, int timeoutMs = 260)
    {
        if (port <= 0 || port > 65535)
        {
            return false;
        }

        // H5: a listener bound to ::1 only (or to the dual-stack wildcard) must be visible too,
        // so probe both loopback families while staying inside the caller's time budget.
        int perFamilyMs = Math.Max(50, timeoutMs / 2);
        return TryConnect(IPAddress.Loopback, port, perFamilyMs) ||
               TryConnect(IPAddress.IPv6Loopback, port, perFamilyMs);
    }

    private static bool TryConnect(IPAddress address, int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient(address.AddressFamily);
            using var cts = new CancellationTokenSource(timeoutMs);
            client.ConnectAsync(address, port, cts.Token).AsTask().GetAwaiter().GetResult();
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public StrataHealth? GetHealth(int port, int timeoutMs = 2000)
    {
        using var doc = GetJson($"http://127.0.0.1:{port}/health", timeoutMs);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ParseHealth(doc.RootElement);
    }

    internal static StrataHealth? ParseHealth(JsonElement root)
    {
        if (!JsonRead.GetBool(root, "loaded").HasValue ||
            (string.IsNullOrWhiteSpace(JsonRead.GetString(root, "model")) && JsonRead.GetInt(root, "max_context") is not > 0))
            return null;
        return new StrataHealth
        {
            Status = JsonRead.GetString(root, "status"),
            Model = JsonRead.GetString(root, "model"),
            MaxContext = JsonRead.GetInt(root, "max_context"),
            Loaded = JsonRead.GetBool(root, "loaded") ?? false,
            Images = JsonRead.GetBool(root, "images") ?? false
        };
    }

    public string? GetFirstModelId(int port, int timeoutMs = 2000)
    {
        using var doc = GetJson($"http://127.0.0.1:{port}/v1/models", timeoutMs);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array ||
            data.GetArrayLength() == 0)
        {
            return null;
        }

        var first = data[0];
        return first.ValueKind == JsonValueKind.Object ? JsonRead.GetString(first, "id") : null;
    }

    public StrataStatusInfo? GetStatus(int port, int timeoutMs = 2000)
    {
        using var doc = GetJson($"http://127.0.0.1:{port}/v1/status", timeoutMs);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ParseStatus(doc.RootElement);
    }

    internal static StrataStatusInfo? ParseStatus(JsonElement root)
    {
        string? engineVersion = JsonRead.GetString(root, "engine");
        if (engineVersion == null && JsonRead.TryGetObject(root, "engine", out var engObj))
        {
            engineVersion = JsonRead.GetString(engObj, "version");
        }

        int? nativeContext = JsonRead.TryGetObject(root, "context", out var ctxObj) ? JsonRead.GetInt(ctxObj, "native") : null;
        int? enginePid = JsonRead.TryGetObject(root, "processes", out var procObj) &&
                         JsonRead.TryGetObject(procObj, "engine", out var procEngObj)
            ? JsonRead.GetInt(procEngObj, "pid")
            : null;

        double? ramUsed = null, ramTotal = null, vramUsed = null, vramTotal = null;
        double? gpuUtil = null, gpuTemp = null, gpuPower = null;
        if (JsonRead.TryGetObject(root, "machine", out var machineObj))
        {
            if (JsonRead.TryGetObject(machineObj, "ram", out var ramObj))
            {
                ramUsed = JsonRead.GetDouble(ramObj, "used_gib");
                ramTotal = JsonRead.GetDouble(ramObj, "total_gib");
            }
            if (JsonRead.TryGetObject(machineObj, "gpu", out var gpuObj))
            {
                vramUsed = JsonRead.GetDouble(gpuObj, "used_mib");
                vramTotal = JsonRead.GetDouble(gpuObj, "total_mib");
                gpuUtil = JsonRead.GetDouble(gpuObj, "util_pct");
                gpuTemp = JsonRead.GetDouble(gpuObj, "temp_c");
                gpuPower = JsonRead.GetDouble(gpuObj, "power_w");
            }
        }

        double? lastPrefill = null, lastDecode = null;
        int? lastDraftAcc = null, lastDraftTot = null;
        if (JsonRead.TryGetObject(root, "last_timings", out var timingsObj))
        {
            lastPrefill = JsonRead.GetDouble(timingsObj, "prompt_per_second");
            lastDecode = JsonRead.GetDouble(timingsObj, "predicted_per_second");
            lastDraftAcc = JsonRead.GetInt(timingsObj, "draft_n_accepted");
            lastDraftTot = JsonRead.GetInt(timingsObj, "draft_n");
        }

        int? reqCount = null, inFlight = null;
        if (JsonRead.TryGetObject(root, "activity", out var actObj))
        {
            reqCount = JsonRead.GetInt(actObj, "requests");
            if (actObj.TryGetProperty("in_flight", out var count) &&
                count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int n) && n >= 0)
                inFlight = n;
        }

        if (!JsonRead.GetBool(root, "loaded").HasValue ||
            (engineVersion == null && enginePid == null && nativeContext == null &&
             string.IsNullOrWhiteSpace(JsonRead.GetString(root, "model"))))
            return null;
        return new StrataStatusInfo
        {
            Model = JsonRead.GetString(root, "model"),
            Loaded = JsonRead.GetBool(root, "loaded") ?? false,
            EngineVersion = engineVersion,
            NativeContext = nativeContext,
            EnginePid = enginePid,
            RamUsedGib = ramUsed,
            RamTotalGib = ramTotal,
            VramUsedMib = vramUsed,
            VramTotalMib = vramTotal,
            UptimeS = JsonRead.GetDouble(root, "uptime_s"),
            LastPrefillTokS = lastPrefill,
            LastDecodeTokS = lastDecode,
            LastDraftAccepted = lastDraftAcc,
            LastDraftTotal = lastDraftTot,
            LastCached = timingsObj.ValueKind == JsonValueKind.Object ? JsonRead.GetInt(timingsObj, "cache_n") : null,
            LastFresh = timingsObj.ValueKind == JsonValueKind.Object ? JsonRead.GetInt(timingsObj, "prompt_n") : null,
            GpuUtilPct = gpuUtil,
            GpuTempC = gpuTemp,
            GpuPowerW = gpuPower,
            RequestCount = reqCount,
            InFlight = inFlight
        };
    }

    public StrataMetricsInfo? GetMetrics(int port, int timeoutMs = 3000)
    {
        using var doc = GetJson($"http://127.0.0.1:{port}/metrics", timeoutMs);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var root = doc.RootElement;
        JsonElement target = JsonRead.TryGetObject(root, "engine", out var engObj) ? engObj : root;
        return new StrataMetricsInfo
        {
            Model = JsonRead.GetString(target, "model"),
            Context = JsonRead.GetInt(target, "context"),
            Kv = JsonRead.GetString(target, "kv"),
            ExpertSlots = JsonRead.GetInt(target, "expert_slots"),
            VramFreeMib = JsonRead.GetInt(target, "vram_free_mib")
        };
    }

    public VramInfo? QueryNvidiaSmiVram(int timeoutMs = 3000) => NvidiaSmi.QueryVram(timeoutMs);

    public List<ComputeApp>? QueryComputeApps(int timeoutMs = 3000) => NvidiaSmi.QueryComputeApps(timeoutMs);

    private static JsonDocument? GetJson(string url, int timeoutMs)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var resp = SharedHttp.GetAsync(url, cts.Token).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            string body = resp.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            return JsonDocument.Parse(body);
        }
        catch
        {
            return null;
        }
    }
}
