using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StrataOps.Core.Download;

public sealed record DownloadRequest
{
    public string Url { get; init; } = "";
    public string DestinationPath { get; init; } = "";
    public string? ExpectedSha256 { get; init; }
    public long? ExpectedSize { get; init; }
    public int Connections { get; init; } = 16;
    public long ChunkSizeBytes { get; init; } = 4L * 1024 * 1024;
    public string ProxyMode { get; init; } = "auto";
    public bool Force { get; init; }
    public int MaxRetriesPerChunk { get; init; } = 5;
}

public sealed record DownloadResult
{
    public string Status { get; init; } = "";
    public string Url { get; init; } = "";
    public string DestinationPath { get; init; } = "";
    public long Bytes { get; init; }
    public string Sha256 { get; init; } = "";
    public int ConnectionsUsed { get; init; }
    public int ChunksTotal { get; init; }
    public int ChunksResumed { get; init; }
    public string ProxyUsed { get; init; } = "direct";
    public double ElapsedSeconds { get; init; }
    public double MegabytesPerSecond { get; init; }
}

internal sealed class PartialDownloadMeta
{
    public string Url { get; set; } = "";
    public long TotalBytes { get; set; }
    public string? ETag { get; set; }
    public long ChunkSizeBytes { get; set; }
    public List<ChunkState> Chunks { get; set; } = new();
}

internal sealed class ChunkState
{
    public int Index { get; set; }
    public long Start { get; set; }
    public long End { get; set; }
    public bool Done { get; set; }
}

/// <summary>
/// High-throughput multi-segment HTTP Range downloader with `.part` resume, proxy routing,
/// SHA-256 verification, and atomic destination replacement that never overwrites verified originals.
/// </summary>
public static class ParallelDownloader
{
    private const long RangeThresholdBytes = 2L * 1024 * 1024;
    private static readonly JsonSerializerOptions MetaJsonOptions = new() { WriteIndented = false };

    public static string BuildHuggingFaceUrl(string repoAndPath, string? revision = null, bool mirror = false)
    {
        if (string.IsNullOrWhiteSpace(repoAndPath))
        {
            throw new ArgumentException("HF specification cannot be empty.", nameof(repoAndPath));
        }

        int sep = repoAndPath.IndexOf(':');
        if (sep <= 0 || sep >= repoAndPath.Length - 1)
        {
            throw new ArgumentException($"Invalid HF specification \"{repoAndPath}\". Expected <owner/repo>:<path>.", nameof(repoAndPath));
        }

        string repo = repoAndPath[..sep].Trim().Trim('/');
        string filePath = repoAndPath[(sep + 1)..].Trim().TrimStart('/');
        string rev = string.IsNullOrWhiteSpace(revision) ? "main" : revision.Trim();
        string host = mirror ? "https://hf-mirror.com" : "https://huggingface.co";
        return $"{host}/{repo}/resolve/{Uri.EscapeDataString(rev)}/{filePath}";
    }

    public static string? ResolveProxy(Uri targetUri, string proxyMode)
    {
        string mode = string.IsNullOrWhiteSpace(proxyMode) ? "auto" : proxyMode.Trim();
        if (string.Equals(mode, "direct", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, "none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return mode;
        }

        string host = targetUri.Host;
        if (targetUri.IsLoopback ||
            string.Equals(host, "hf-mirror.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".hf-mirror.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? envProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY")
                           ?? Environment.GetEnvironmentVariable("https_proxy")
                           ?? Environment.GetEnvironmentVariable("HTTP_PROXY")
                           ?? Environment.GetEnvironmentVariable("http_proxy");
        if (!string.IsNullOrWhiteSpace(envProxy))
        {
            return envProxy.Trim();
        }

        return null;
    }

    public static async Task<DownloadResult> DownloadAsync(DownloadRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Url))
        {
            throw new ArgumentException("URL is required.", nameof(req));
        }

        if (string.IsNullOrWhiteSpace(req.DestinationPath))
        {
            throw new ArgumentException("DestinationPath is required.", nameof(req));
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        string destPath = Path.GetFullPath(req.DestinationPath);
        string? normalizedExpectedSha = NormalizeSha256(req.ExpectedSha256);

        if (File.Exists(destPath))
        {
            var existingInfo = new FileInfo(destPath);
            bool sizeMatches = req.ExpectedSize == null || existingInfo.Length == req.ExpectedSize.Value;
            if (sizeMatches)
            {
                if (normalizedExpectedSha != null)
                {
                    string existingSha = await ComputeFileSha256Async(destPath, ct).ConfigureAwait(false);
                    if (string.Equals(existingSha, normalizedExpectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        sw.Stop();
                        return new DownloadResult
                        {
                            Status = "VERIFIED_SKIP",
                            Url = req.Url,
                            DestinationPath = destPath,
                            Bytes = existingInfo.Length,
                            Sha256 = existingSha,
                            ConnectionsUsed = 0,
                            ChunksTotal = 0,
                            ChunksResumed = 0,
                            ProxyUsed = "none",
                            ElapsedSeconds = sw.Elapsed.TotalSeconds,
                            MegabytesPerSecond = 0
                        };
                    }
                }
                else if (!req.Force && req.ExpectedSize != null)
                {
                    string existingSha = await ComputeFileSha256Async(destPath, ct).ConfigureAwait(false);
                    sw.Stop();
                    return new DownloadResult
                    {
                        Status = "VERIFIED_SKIP",
                        Url = req.Url,
                        DestinationPath = destPath,
                        Bytes = existingInfo.Length,
                        Sha256 = existingSha,
                        ConnectionsUsed = 0,
                        ChunksTotal = 0,
                        ChunksResumed = 0,
                        ProxyUsed = "none",
                        ElapsedSeconds = sw.Elapsed.TotalSeconds,
                        MegabytesPerSecond = 0
                    };
                }
            }
        }

        if (!req.Force && File.Exists(destPath))
        {
            throw new IOException($"Destination already exists and was not verified: {destPath}. Choose another output path or use --force to replace it.");
        }

        string destDir = Path.GetDirectoryName(destPath) ?? ".";
        Directory.CreateDirectory(destDir);

        string partPath = destPath + ".part";
        string metaPath = destPath + ".part.meta.json";

        using var destinationLock = new FileStream(partPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var uri = new Uri(req.Url);
        string? proxyUrl = ResolveProxy(uri, req.ProxyMode);
        using HttpClient client = CreateHttpClient(proxyUrl, Math.Clamp(req.Connections, 1, 32));

        var probe = await ProbeRemoteAsync(client, uri, ct).ConfigureAwait(false);
        long? remoteSize = probe.TotalBytes ?? req.ExpectedSize;

        if (req.ExpectedSize != null && probe.TotalBytes != null && req.ExpectedSize.Value != probe.TotalBytes.Value)
        {
            throw new InvalidOperationException(
                $"Remote size mismatch for {req.Url}: expected {req.ExpectedSize.Value} bytes, server reported {probe.TotalBytes.Value} bytes.");
        }

        int conns = Math.Clamp(req.Connections, 1, 32);
        int chunksTotal = 1;
        int chunksResumed = 0;

        if (probe.SupportsRange && remoteSize is long totalBytes && totalBytes >= RangeThresholdBytes && conns > 1)
        {
            long chunkSize = Math.Max(256 * 1024, req.ChunkSizeBytes);
            if (totalBytes / chunkSize < conns)
            {
                chunkSize = Math.Max(256 * 1024, (totalBytes + conns - 1) / conns);
            }

            PartialDownloadMeta meta = LoadOrCreateMeta(metaPath, partPath, req.Url, totalBytes, probe.ETag, chunkSize, req.Force, normalizedExpectedSha != null);
            chunksTotal = meta.Chunks.Count;
            chunksResumed = meta.Chunks.FindAll(c => c.Done).Count;

            await DownloadParallelChunksAsync(client, uri, partPath, metaPath, meta, conns, req.MaxRetriesPerChunk, ct)
                .ConfigureAwait(false);
        }
        else
        {
            conns = 1;
            TryDeleteFile(metaPath);
            await DownloadSingleStreamAsync(client, uri, partPath, req.MaxRetriesPerChunk, ct).ConfigureAwait(false);
        }

        long downloadedBytes = new FileInfo(partPath).Length;
        if (remoteSize != null && downloadedBytes != remoteSize.Value)
        {
            TryDeleteFile(partPath);
            TryDeleteFile(metaPath);
            throw new InvalidDataException(
                $"Downloaded byte length mismatch for {destPath}: expected {remoteSize.Value}, got {downloadedBytes}. Existing destination left untouched.");
        }

        string actualSha = await ComputeFileSha256Async(partPath, ct).ConfigureAwait(false);
        if (normalizedExpectedSha != null && !string.Equals(actualSha, normalizedExpectedSha, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(partPath);
            TryDeleteFile(metaPath);
            throw new InvalidDataException(
                $"SHA-256 verification failed for {destPath}: expected {normalizedExpectedSha}, got {actualSha}. Existing destination left untouched.");
        }

        File.Move(partPath, destPath, overwrite: req.Force);
        TryDeleteFile(metaPath);

        sw.Stop();
        double secs = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        double mib = downloadedBytes / (1024.0 * 1024.0);

        return new DownloadResult
        {
            Status = "DOWNLOADED",
            Url = req.Url,
            DestinationPath = destPath,
            Bytes = downloadedBytes,
            Sha256 = actualSha,
            ConnectionsUsed = conns,
            ChunksTotal = chunksTotal,
            ChunksResumed = chunksResumed,
            ProxyUsed = proxyUrl == null ? "direct" : "configured",
            ElapsedSeconds = secs,
            MegabytesPerSecond = mib / secs
        };
    }

    private static HttpClient CreateHttpClient(string? proxyUrl, int maxConnections)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = Math.Max(32, maxConnections * 2),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(20)
        };

        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            handler.Proxy = new WebProxy(proxyUrl);
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("StrataOps-ParallelDownloader/1.0");
        return client;
    }

    private sealed record RemoteProbe(long? TotalBytes, bool SupportsRange, string? ETag);

    private static async Task<RemoteProbe> ProbeRemoteAsync(HttpClient client, Uri uri, CancellationToken ct)
    {
        long? total = null;
        bool supportsRange = false;
        string? etag = null;

        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, uri);
            using HttpResponseMessage headResp = await client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (headResp.IsSuccessStatusCode)
            {
                total = headResp.Content.Headers.ContentLength;
                etag = headResp.Headers.ETag?.Tag;
                foreach (string ar in headResp.Headers.AcceptRanges)
                {
                    if (string.Equals(ar, "bytes", StringComparison.OrdinalIgnoreCase))
                    {
                        supportsRange = true;
                        break;
                    }
                }
            }
        }
        catch
        {
            // Fall through to 0-0 GET probe if HEAD is blocked or uninformative.
        }

        if (!supportsRange || total == null)
        {
            try
            {
                using var rangeReq = new HttpRequestMessage(HttpMethod.Get, uri);
                rangeReq.Headers.Range = new RangeHeaderValue(0, 0);
                using HttpResponseMessage rangeResp = await client.SendAsync(rangeReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (rangeResp.StatusCode == HttpStatusCode.PartialContent &&
                    rangeResp.Content.Headers.ContentRange is { Length: long crLen })
                {
                    supportsRange = true;
                    total ??= crLen;
                    etag ??= rangeResp.Headers.ETag?.Tag;
                }
            }
            catch
            {
                // Ignore; single-stream download will report real HTTP failures.
            }
        }

        return new RemoteProbe(total, supportsRange, etag);
    }

    private static PartialDownloadMeta LoadOrCreateMeta(
        string metaPath,
        string partPath,
        string url,
        long totalBytes,
        string? etag,
        long chunkSize,
        bool force,
        bool hashRequired)
    {
        if (!force && File.Exists(metaPath) && File.Exists(partPath))
        {
            try
            {
                var partInfo = new FileInfo(partPath);
                if (partInfo.Length == totalBytes)
                {
                    var existing = JsonSerializer.Deserialize<PartialDownloadMeta>(File.ReadAllText(metaPath));
                    if (existing != null &&
                        existing.TotalBytes == totalBytes &&
                        string.Equals(existing.Url, url, StringComparison.Ordinal) &&
                        (hashRequired || !string.IsNullOrEmpty(etag)) &&
                        (string.Equals(existing.ETag, etag, StringComparison.Ordinal) || (hashRequired && existing.ETag == null)) &&
                        HasCompletePartition(existing))
                    {
                        existing.ETag = etag;
                        return existing;
                    }
                }
            }
            catch
            {
                // Rebuild corrupted metadata cleanly.
            }
        }

        var meta = new PartialDownloadMeta
        {
            Url = url,
            TotalBytes = totalBytes,
            ETag = etag,
            ChunkSizeBytes = chunkSize
        };

        int idx = 0;
        for (long start = 0; start < totalBytes; start += chunkSize)
        {
            long end = Math.Min(totalBytes - 1, start + chunkSize - 1);
            meta.Chunks.Add(new ChunkState
            {
                Index = idx++,
                Start = start,
                End = end,
                Done = false
            });
        }

        using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            fs.SetLength(totalBytes);
        }

        SaveMeta(metaPath, meta);
        return meta;
    }

    private static void SaveMeta(string path, PartialDownloadMeta meta)
    {
        string next = path + ".tmp";
        File.WriteAllText(next, JsonSerializer.Serialize(meta, MetaJsonOptions));
        File.Move(next, path, overwrite: true);
    }

    private static bool HasCompletePartition(PartialDownloadMeta meta)
    {
        long next = 0;
        for (int i = 0; i < meta.Chunks.Count; i++)
        {
            ChunkState chunk = meta.Chunks[i];
            if (chunk.Index != i || chunk.Start != next || chunk.End < next || chunk.End >= meta.TotalBytes)
            {
                return false;
            }
            next = chunk.End + 1;
        }
        return next == meta.TotalBytes;
    }

    private static async Task DownloadParallelChunksAsync(
        HttpClient client,
        Uri uri,
        string partPath,
        string metaPath,
        PartialDownloadMeta meta,
        int connections,
        int maxRetries,
        CancellationToken ct)
    {
        var pending = new Queue<ChunkState>(meta.Chunks.FindAll(c => !c.Done));
        if (pending.Count == 0)
        {
            return;
        }

        object queueLock = new();
        object metaLock = new();

        using var handle = File.OpenHandle(partPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);

        int workerCount = Math.Min(connections, pending.Count);
        var workers = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                byte[] copyBuf = new byte[256 * 1024];
                while (true)
                {
                    ChunkState? chunk;
                    lock (queueLock)
                    {
                        if (pending.Count == 0)
                        {
                            return;
                        }
                        chunk = pending.Dequeue();
                    }

                    await DownloadChunkWithRetryAsync(client, uri, handle, chunk, meta, copyBuf, maxRetries, ct).ConfigureAwait(false);

                    lock (metaLock)
                    {
                        chunk.Done = true;
                        SaveMeta(metaPath, meta);
                    }
                }
            }, ct);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private static async Task DownloadChunkWithRetryAsync(
        HttpClient client,
        Uri uri,
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        ChunkState chunk,
        PartialDownloadMeta meta,
        byte[] copyBuf,
        int maxRetries,
        CancellationToken ct)
    {
        long expectedLen = chunk.End - chunk.Start + 1;
        Exception? lastEx = null;

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Range = new RangeHeaderValue(chunk.Start, chunk.End);

                using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                ContentRangeHeaderValue? range = resp.Content.Headers.ContentRange;
                if (resp.StatusCode != HttpStatusCode.PartialContent || range == null ||
                    !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                    range.From != chunk.Start || range.To != chunk.End || range.Length != meta.TotalBytes ||
                    (resp.Content.Headers.ContentLength is long length && length != expectedLen))
                {
                    throw new InvalidDataException($"Expected 206 bytes {chunk.Start}-{chunk.End}/{meta.TotalBytes}, got {(int)resp.StatusCode} {range}.");
                }
                if (meta.ETag != null && resp.Headers.ETag is { } tag && tag.Tag != meta.ETag)
                {
                    throw new InvalidDataException("Remote object changed during download.");
                }

                await using Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                long offset = chunk.Start;
                long remaining = expectedLen;
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(copyBuf.Length, remaining);
                    int read = await netStream.ReadAsync(copyBuf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        throw new EndOfStreamException($"Premature EOF on chunk {chunk.Index} ({remaining} bytes left).");
                    }

                    await RandomAccess.WriteAsync(handle, copyBuf.AsMemory(0, read), offset, ct).ConfigureAwait(false);
                    offset += read;
                    remaining -= read;
                }

                return;
            }
            catch (Exception ex) when (attempt < maxRetries && !ct.IsCancellationRequested)
            {
                lastEx = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt)), ct).ConfigureAwait(false);
            }
        }

        throw new IOException($"Chunk {chunk.Index} ({chunk.Start}-{chunk.End}) failed after retries.", lastEx);
    }

    private static async Task DownloadSingleStreamAsync(
        HttpClient client,
        Uri uri,
        string partPath,
        int maxRetries,
        CancellationToken ct)
    {
        Exception? lastEx = null;
        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                using HttpResponseMessage resp = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                if (resp.StatusCode != HttpStatusCode.OK)
                {
                    throw new InvalidDataException("Expected a complete HTTP 200 response.");
                }

                await using Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true);
                await netStream.CopyToAsync(fs, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < maxRetries && !ct.IsCancellationRequested)
            {
                lastEx = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt)), ct).ConfigureAwait(false);
            }
        }

        throw new IOException($"Single-stream download failed for {uri}.", lastEx);
    }

    public static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? NormalizeSha256(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string s = raw.Trim().ToLowerInvariant();
        if (s.Length != 64)
        {
            throw new ArgumentException($"Invalid SHA-256 hex length ({s.Length}): expected 64 hex chars.");
        }

        foreach (char c in s)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                throw new ArgumentException($"Invalid character '{c}' in SHA-256 hex string.");
            }
        }

        return s;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore best-effort cleanup.
        }
    }
}
