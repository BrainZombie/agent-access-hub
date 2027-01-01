using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace StrataOps.Core;

/// <summary>
/// Out-of-process CUDA alloc/free smoke test.
/// </summary>
/// <remarks>
/// The point is to test the driver, not this process: a fresh child loads the NVML runtime, allocates
/// a buffer on the device, frees it, and exits. If the previous owner left the context wedged (a
/// stuck kernel, a leaked context, a driver that refuses new allocations) the child fails even though
/// "free VRAM" may look fine in nvidia-smi, because nvidia-smi reports memory the driver has already
/// given up on. That difference is why a timed-out reclaim runs this probe before the side is marked
/// faulted instead of being retried against the same number.
///
/// NVML initialization alone does not verify device allocation. The allocation test
/// requires a CUDA runtime and reports when one is unavailable.
/// </remarks>
public sealed class CudaSmokeResult
{
    public bool Ok { get; set; }

    public bool NvmlLoaded { get; set; }

    public bool DriverReady { get; set; }

    public bool AllocOk { get; set; }

    public bool FreeOk { get; set; }

    public double? FreeBeforeMib { get; set; }

    public double? FreeAfterMib { get; set; }

    public int Pid { get; set; }

    public int ExitCode { get; set; }

    public string Output { get; set; } = "";

    public string Verdict => Ok ? "PASS" : "FAIL";

    /// <summary>
    /// True when the allocation leg actually ran (CUDA runtime present). An init-only run is evidence
    /// that the driver loads, not that it can still allocate — the two are reported separately.
    /// </summary>
    public bool AllocLegAvailable { get; set; }
}

public sealed class CudaSmokeProbe
{
    private const string SwitchName = "--gpu-lease-cuda-smoke";

    /// <summary>
    /// How the child is started. Defaults to <see cref="Environment.ProcessPath"/>; a host that is not
    /// an apphost (a dotnet-hosted test run, where ProcessPath is the dotnet.exe muxer) replaces it.
    /// </summary>
    public static Func<ProcessStartInfo>? StartInfoFactory { get; set; }

    /// <summary>Handles the child-side probe when this executable was started as the probe.</summary>
    public static int RunChildIfRequested(string[] args)
    {
        if (args == null || args.Length == 0 || !string.Equals(args[0], SwitchName, StringComparison.Ordinal))
        {
            return -1;
        }

        int mib = 32;
        if (args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
        {
            mib = parsed;
        }

        int exit = RunChild(mib);
        return exit;
    }

    private static int RunChild(int mib)
    {
        var started = Stopwatch.StartNew();
        var report = new StringBuilder();
        nint nvml = nint.Zero;
        nint cudart = nint.Zero;
        nint device = nint.Zero;
        nint deviceBuffer = nint.Zero;
        int code = 1;
        try
        {
            nvml = NativeLibrary.Load("nvml.dll");
            report.Append("nvml=loaded ");

            var init = Get<NvmlInitV2>(nvml, "nvmlInit_v2");
            var shutdown = Get<NvmlShutdown>(nvml, "nvmlShutdown");
            var getHandle = Get<NvmlDeviceGetHandleByIndexV2>(nvml, "nvmlDeviceGetHandleByIndex_v2");
            var getMemory = Get<NvmlDeviceGetMemoryInfo>(nvml, "nvmlDeviceGetMemoryInfo");

            int st = init();
            if (st != 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"init={st} ");
                Console.WriteLine(report.ToString());
                return 2;
            }

            report.Append("driver=ready ");
            st = getHandle(0, ref device);
            if (st != 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"handle={st} ");
                shutdown();
                Console.WriteLine(report.ToString());
                return 3;
            }

            var before = default(NvmlMemory);
            if (getMemory(device, ref before) == 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"free_before_mib={before.Free / 1048576.0:0.0} ");
            }

            // Allocation leg: CUDA runtime only. Located on PATH or under the usual toolkit roots,
            // because a machine that runs CUDA workloads this way need not export it globally.
            string? cudartPath = LocateCudart();
            if (cudartPath == null)
            {
                report.Append("alloc_leg=unavailable(no cudart64_*.dll) ");
                shutdown();
                report.Append("ok=1 init_only=1");
                code = 0;
                Console.WriteLine(report.ToString());
                return 0;
            }

            cudart = NativeLibrary.Load(cudartPath);
            report.Append("cudart=loaded ");
            var setDevice = Get<CuSetDevice>(cudart, "cudaSetDevice");
            var memGetInfo = Get<CuMemGetInfo>(cudart, "cudaMemGetInfo");
            var memAlloc = Get<CuMemAlloc>(cudart, "cudaMalloc");
            var memFree = Get<CuMemFree>(cudart, "cudaFree");
            var lastError = Get<CuLastError>(cudart, "cudaGetErrorString");

            st = setDevice(0);
            if (st != 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"set_device={st}({lastError(st)}) ");
                shutdown();
                Console.WriteLine(report.ToString());
                return 4;
            }

            nuint freeBytes = 0;
            nuint totalBytes = 0;
            st = memGetInfo(ref freeBytes, ref totalBytes);
            report.Append(CultureInfo.InvariantCulture, $"cudart_free_mib={freeBytes / 1048576.0:0.0} ");
            if (st != 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"meminfo={st}({lastError(st)}) ");
                shutdown();
                Console.WriteLine(report.ToString());
                return 5;
            }

            st = memAlloc(ref deviceBuffer, (nuint)mib * 1024u * 1024u);
            report.Append(CultureInfo.InvariantCulture, $"alloc({mib}MiB)={st} ");
            if (st != 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"error={lastError(st)} ");
                shutdown();
                Console.WriteLine(report.ToString());
                return 6;
            }

            st = memFree(deviceBuffer);
            report.Append(CultureInfo.InvariantCulture, $"free={st} ");
            if (st == 0)
            {
                deviceBuffer = nint.Zero;
            }

            if (st != 0)
            {
                shutdown();
                Console.WriteLine(report.ToString());
                return 7;
            }

            var after = default(NvmlMemory);
            if (getMemory(device, ref after) == 0)
            {
                report.Append(CultureInfo.InvariantCulture, $"free_after_mib={after.Free / 1048576.0:0.0} ");
            }

            shutdown();
            report.Append("ok=1");
            code = 0;
        }
        catch (DllNotFoundException)
        {
            report.Append("nvml=missing");
            code = 8;
        }
        catch (EntryPointNotFoundException ex)
        {
            report.Append("nvml=entry-missing:").Append(ex.Message);
            code = 9;
        }
        finally
        {
            if (deviceBuffer != nint.Zero && cudart != nint.Zero)
            {
                try
                {
                    Get<CuMemFree>(cudart, "cudaFree")(deviceBuffer);
                }
                catch (EntryPointNotFoundException)
                {
                    // reported above
                }
            }

            if (cudart != nint.Zero)
            {
                NativeLibrary.Free(cudart);
            }

            if (nvml != nint.Zero)
            {
                NativeLibrary.Free(nvml);
            }

            report.Append(CultureInfo.InvariantCulture, $" elapsed_ms={started.ElapsedMilliseconds}");
            Console.WriteLine(report.ToString());
        }

        return code;
    }

    private static string? LocateCudart()
    {
        IEnumerable<string> roots = new[]
        {
            Environment.GetEnvironmentVariable("CUDA_PATH") ?? "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA GPU Computing Toolkit", "CUDA")
        };

        var candidates = new List<string>();
        foreach (string root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                candidates.AddRange(Directory.GetFiles(root, "cudart64_*.dll", SearchOption.AllDirectories));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // an unreadable toolkit folder simply contributes nothing
            }
        }

        if (candidates.Count > 0)
        {
            return candidates.OrderByDescending(c => c, StringComparer.OrdinalIgnoreCase).First();
        }

        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var hit = Directory.GetFiles(dir, "cudart64_*.dll").FirstOrDefault();
                if (hit != null)
                {
                    return hit;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a PATH entry that cannot be listed is skipped
            }
        }

        return null;
    }

    private static T Get<T>(nint lib, string name) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));

    /// <summary>
    /// Runs the probe as a NEW process. Running it in-process would answer the wrong question: the
    /// lease holder's own address space is not the one whose driver state is in doubt.
    /// </summary>
    public static CudaSmokeResult Run(int timeoutMs = 20000, int mib = 32)
    {
        var result = new CudaSmokeResult();
        var psi = StartInfoFactory?.Invoke();
        if (psi == null)
        {
            string exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(exe))
            {
                result.Output = "cannot locate own executable";
                return result;
            }

            psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory
            };
        }

        psi.ArgumentList.Add(SwitchName);
        psi.ArgumentList.Add(mib.ToString(CultureInfo.InvariantCulture));

        var sw = Stopwatch.StartNew();
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                result.Output = "Process.Start returned null";
                return result;
            }

            result.Pid = proc.Id;
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // already gone
                }

                result.Output = $"timeout after {timeoutMs}ms; {stdout}{stderr}".Trim();
                return result;
            }

            result.ExitCode = proc.ExitCode;
            result.Output = (stdout + stderr).Trim();
            result.NvmlLoaded = result.Output.Contains("nvml=loaded", StringComparison.Ordinal);
            result.DriverReady = result.Output.Contains("driver=ready", StringComparison.Ordinal);
            result.AllocLegAvailable = result.Output.Contains("cudart_free_mib=", StringComparison.Ordinal);
            result.AllocOk = result.AllocLegAvailable && result.Output.Contains($"alloc({mib}MiB)=0", StringComparison.Ordinal);
            result.FreeOk = result.AllocLegAvailable && result.Output.Contains(" free=0", StringComparison.Ordinal);
            result.FreeBeforeMib = ParseMetric(result.Output, "free_before_mib=");
            result.FreeAfterMib = ParseMetric(result.Output, "free_after_mib=");
            result.Ok = result.ExitCode == 0 && result.DriverReady && (!result.AllocLegAvailable || (result.AllocOk && result.FreeOk));
            return result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            result.Output = $"failed to start probe: {ex.Message}";
            return result;
        }
        finally
        {
            _ = sw.Elapsed;
        }
    }

    private static double? ParseMetric(string text, string key)
    {
        int at = text.IndexOf(key, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        int start = at + key.Length;
        int end = start;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.'))
        {
            end++;
        }

        return double.TryParse(text[start..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;
    }

    private delegate int NvmlInitV2();

    private delegate int NvmlShutdown();

    private delegate int NvmlDeviceGetHandleByIndexV2(uint index, ref nint device);

    private delegate int NvmlDeviceGetMemoryInfo(nint device, ref NvmlMemory memory);

    private delegate int CuSetDevice(int device);

    private delegate int CuMemGetInfo(ref nuint freeBytes, ref nuint totalBytes);

    private delegate int CuMemAlloc(ref nint devPtr, nuint size);

    private delegate int CuMemFree(nint devPtr);

    private delegate string CuLastError(int error);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }
}
