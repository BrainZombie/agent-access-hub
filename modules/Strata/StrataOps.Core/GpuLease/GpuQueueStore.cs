using System.Globalization;
using System.Text.Json;

namespace StrataOps.Core;

/// <summary>
/// <c>state\gpu-queue.json</c> and <c>state\gpu-switch-samples.jsonl</c>: the waiting line and the
/// measured switch costs.
/// </summary>
/// <remarks>
/// The queue is a single small JSON document published the way every other state file here is
/// (sibling <c>.tmp</c> → flush → rename), so a reader never sees half a queue. Every mutation runs
/// inside <see cref="GpuQueueLock"/>, which is an OS file lock: the same primitive the switch lock uses,
/// and the reason two <c>llm</c> processes cannot both decide they are next.
/// </remarks>
public sealed class GpuQueueStore
{
    private readonly string _dir;

    public GpuQueueStore(string stateDir)
    {
        if (string.IsNullOrWhiteSpace(stateDir))
        {
            throw new ArgumentException("state dir is required", nameof(stateDir));
        }

        _dir = stateDir;
        QueuePath = Path.Combine(_dir, "gpu-queue.json");
        SamplesPath = Path.Combine(_dir, "gpu-switch-samples.jsonl");
    }

    public string QueuePath { get; }

    public string SamplesPath { get; }

    public GpuQueueFile Read()
    {
        if (!File.Exists(QueuePath))
        {
            return new GpuQueueFile();
        }

        try
        {
            using var stream = new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text))
            {
                return new GpuQueueFile();
            }

            var file = JsonSerializer.Deserialize<GpuQueueFile>(text, GpuQueueCodec.JsonOptions);
            if (file == null)
            {
                return new GpuQueueFile();
            }

            file.Items ??= new List<GpuQueueItem>();
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable queue must not read as an empty one to a caller that is about to write it:
            // the caller decides, and <see cref="Corrupt"/> is what tells it.
            return new GpuQueueFile { Corrupt = true };
        }
    }

    public void Write(GpuQueueFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        Directory.CreateDirectory(_dir);
        file.Schema = "strata-ops/gpu-queue-file/1";
        file.UpdatedAt = GpuQueueCodec.Now();
        PublishAtomically(QueuePath, JsonSerializer.Serialize(file, GpuQueueCodec.JsonOptions));
    }

    /// <summary>
    /// Appends one measured sample. Append-only: a sample is evidence and is never rewritten, so the
    /// budget table can always be re-derived from what actually happened.
    /// </summary>
    public void AppendSample(GpuSwitchSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        Directory.CreateDirectory(_dir);
        string line = JsonSerializer.Serialize(sample, GpuQueueCodec.JsonOptions);

        // The line must be one line: WriteIndented inserts newlines into the JSON itself.
        line = line.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        using var stream = new FileStream(SamplesPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream);
        writer.Write(line);
        writer.Write('\n');
        writer.Flush();
        stream.Flush(true);
    }

    public List<GpuSwitchSample> ReadSamples()
    {
        var samples = new List<GpuSwitchSample>();
        if (!File.Exists(SamplesPath))
        {
            return samples;
        }

        try
        {
            using var stream = new FileStream(SamplesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var sample = JsonSerializer.Deserialize<GpuSwitchSample>(line, GpuQueueCodec.JsonOptions);
                    if (sample != null)
                    {
                        samples.Add(sample);
                    }
                }
                catch (JsonException)
                {
                    // One damaged line never hides the rest of the measurements.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return samples;
        }

        return samples;
    }

    private static void PublishAtomically(string target, string content)
    {
        string dir = Path.GetDirectoryName(target)!;
        string tmp = Path.Combine(dir, $"{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(true);
            }

            File.Move(tmp, target, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Inert: readers only open the published name.
            }
        }
    }

    /// <summary>
    /// True when the queue document exists but could not be parsed. The caller refuses to write over it:
    /// silently replacing a corrupt queue with an empty one would drop every waiting ticket.
    /// </summary>
    public bool CorruptOnDisk()
    {
        if (!File.Exists(QueuePath))
        {
            return false;
        }

        return Read().Corrupt;
    }
}

public sealed class GpuQueueFile
{
    public string Schema { get; set; } = "strata-ops/gpu-queue-file/1";

    public string UpdatedAt { get; set; } = "";

    /// <summary>Last sequence number handed out. Never decreases, so a ticket can never be reused.</summary>
    public long LastSequence { get; set; }

    /// <summary>The last sequence the gate actually served; a loop detector and a fairness guard.</summary>
    public long? LastServedSequence { get; set; }

    public List<GpuQueueItem> Items { get; set; } = new();

    /// <summary>Set by <see cref="GpuQueueStore.Read"/> only; never written.</summary>
    public bool Corrupt { get; set; }

    public IEnumerable<GpuQueueItem> Waiting
        => Items.Where(i => i.Status == GpuQueueStatus.Queued).OrderBy(i => i.Sequence);
}

/// <summary>
/// The OS-backed mutex that serializes every queue mutation across processes.
/// </summary>
/// <remarks>
/// A named mutex would do, but this one is a lock file with a timeout because the queue is a document on
/// disk: a process that dies while "holding" a mutex the kernel knows about releases it automatically,
/// while a lock <em>file</em> would need stale detection. Using the kernel primitive means there is no
/// stale-marker problem to reason about here at all — the same reasoning
/// <see cref="GpuLeaseSession"/> uses for its fence.
/// </remarks>
public sealed class GpuQueueLock : IDisposable
{
    public const string MutexName = @"Global\strata-ops.gpu-queue";

    /// <summary>Per-test override so a suite does not queue behind a live CLI.</summary>
    public static string Name { get; set; } = MutexName;

    private readonly Mutex _mutex;
    private bool _held;

    private GpuQueueLock(Mutex mutex, bool held)
    {
        _mutex = mutex;
        _held = held;
    }

    public static GpuQueueLock? TryEnter(TimeSpan timeout, out bool abandoned)
    {
        abandoned = false;
        var mutex = new Mutex(false, Name);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
            abandoned = true;
        }
        catch (UnauthorizedAccessException)
        {
            mutex.Dispose();
            return null;
        }

        if (!acquired)
        {
            mutex.Dispose();
            return null;
        }

        return new GpuQueueLock(mutex, held: true);
    }

    public void Dispose()
    {
        if (!_held)
        {
            return;
        }

        _held = false;
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Owned by another thread; the handle going away still lets the kernel release it.
        }

        _mutex.Dispose();
    }

    public static string Describe() => string.Format(CultureInfo.InvariantCulture, "queue mutex {0}", Name);
}
