using System.Globalization;
using StrataOps.Core;

namespace StrataCtl;

internal static partial class Program
{
    private static int RunStatus(string[] args, ProfileStore store, StrataController strata, OmpController omp)
    {
        bool json = false;
        int? requestedPort = null;

        for (int i = 0; i < args.Length; i++)
        {
            SplitInlineValue(args[i], out string name, out string? inline);
            if (IsFlag(name, "--json", "-json"))
            {
                if (inline != null)
                {
                    Console.Error.WriteLine(NoValueError(name));
                    return 2;
                }
                json = true;
            }
            else if (IsFlag(name, "--port", "-port"))
            {
                if (!TryReadIntValue(args, ref i, name, inline, PortMin, PortMax, out int port, out string? err))
                {
                    Console.Error.WriteLine(err);
                    return 2;
                }
                requestedPort = port;
            }
            else
            {
                Console.Error.WriteLine($"未知参数: {name}");
                Console.Error.WriteLine("用法: llm status [--json] [--port N]");
                return 2;
            }
        }

        int resolvedPort = ResolvePort(requestedPort, store, out string portSource);
        AnnouncePort(resolvedPort, portSource, toStdErr: json);

        var snap = strata.GetSnapshot(resolvedPort);
        string contextState = DescribeContextState(
            snap,
            out int? expectedCtx,
            out int? observedCtx,
            out bool contextVerified);
        var ompStatus = omp.GetStatus();
        ProfileRegistry reg;
        List<ResolvedProfile> resolved;
        try
        {
            reg = store.LoadRegistry();
            resolved = store.ResolveAll(reg);
        }
        catch
        {
            reg = new ProfileRegistry();
            resolved = new List<ResolvedProfile>();
        }

        if (json)
        {
            var payload = new
            {
                strata = snap,
                context = new
                {
                    state = contextState,
                    context_verified = contextVerified,
                    expected_context = expectedCtx,
                    observed_context = observedCtx,
                    port_open = snap.PortOpen
                },
                omp = ompStatus,
                default_profile = reg.DefaultProfile,
                profiles = resolved.Select(r => new
                {
                    id = r.Entry.Id,
                    label = r.Entry.Label,
                    tier = r.Entry.Tier,
                    compare_only = r.Entry.CompareOnly,
                    aliases = r.Entry.Aliases,
                    ready = r.Ready,
                    reason = r.Reason,
                    model_name = r.ModelName,
                    max_context = r.MaxContext,
                    port = r.EffectivePort,
                    control_dir = r.ControlDir
                }).ToList()
            };
            WriteJson(payload);
            return 0;
        }

        Console.WriteLine($"=== Strata 引擎 :{snap.Port} ===");
        if (snap.PortOpen)
        {
            int pid = snap.Listener?.Pid ?? snap.Status?.EnginePid ?? 0;
            string managedTag = snap.IsManagedStrata
                ? "受管 Strata"
                : (snap.IsElevationMismatch ? "受管 Strata · 需管理员权限控制" : "外部进程 (非受管)");
            Console.WriteLine($"  状态   : {(snap.CanControl ? "运行中" : "已监听 · 忙碌或只读")} ({managedTag})  PID={pid}");

            string model = snap.Status?.Model ?? snap.Health?.Model ?? "(未知)";
            Console.WriteLine($"  模型   : {model}");

            string ctxText = observedCtx.HasValue ? $"{FN0(observedCtx.Value)} tokens ({FormatCtxShort(observedCtx.Value)})" : "未知";
            string contextTag = contextState switch
            {
                "verified" => "  [已验证]",
                "mismatch" => $"  [不符: 期望 {FN0(expectedCtx!.Value)}]",
                "unknown" when expectedCtx.HasValue => $"  [未验证: 引擎未上报, 期望 {FN0(expectedCtx.Value)}]",
                "unknown" when observedCtx.HasValue => "  [未验证: 无匹配期望记录]",
                "unknown" => "  [未验证: 引擎未上报]",
                _ => ""
            };
            string ver = !string.IsNullOrWhiteSpace(snap.Status?.EngineVersion) ? $"  引擎 {snap.Status!.EngineVersion}" : "";
            string loaded = snap.Health != null ? (snap.Health.Loaded ? "  [已加载]" : "  [加载中]") : "";
            Console.WriteLine($"  上下文 : {ctxText}{ver}{loaded}{contextTag}");

            if (snap.MatchedProfile != null)
            {
                string tierTag = snap.MatchedProfile.CompareOnly || !string.Equals(snap.MatchedProfile.Tier, "daily", StringComparison.OrdinalIgnoreCase)
                    ? " [仅对照]"
                    : " [日常]";
                bool matchCtxVerified = contextState == "verified"
                    && snap.MatchedProfile.MaxContext > 0
                    && observedCtx == snap.MatchedProfile.MaxContext;
                string matchCtxTag = matchCtxVerified
                    ? ""
                    : contextState == "mismatch"
                        ? "  [上下文不符]"
                        : "  [上下文未验证]";
                Console.WriteLine($"  匹配档 : {snap.MatchedProfile.Id} ({snap.MatchedProfile.Label}){tierTag}{matchCtxTag}");
            }
            else if (snap.ActiveRecord != null && !string.IsNullOrWhiteSpace(snap.ActiveRecord.Profile))
            {
                Console.WriteLine($"  记录档 : {snap.ActiveRecord.Profile}");
            }
        }
        else
        {
            Console.WriteLine("  状态   : 未运行");
            Console.WriteLine("  上下文 : 未验证（引擎未运行）");
        }

        double ramUsed = snap.Status?.RamUsedGib ?? snap.Memory.UsedGib;
        double ramTotal = snap.Status?.RamTotalGib ?? snap.Memory.TotalGib;
        Console.WriteLine($"  内存   : {F1(ramUsed)} / {F1(ramTotal)} GiB  (可用 {F1(snap.Memory.AvailableGib)} GiB, 占用 {snap.Memory.MemoryLoadPct.ToString(CultureInfo.InvariantCulture)}%)");

        if (snap.Status?.VramUsedMib is double vu && snap.Status?.VramTotalMib is double vt && vt > 0)
        {
            double vf = Math.Max(0, vt - vu);
            string gpu = !string.IsNullOrWhiteSpace(snap.Vram?.GpuName) ? $"  [{snap.Vram!.GpuName}]" : "";
            Console.WriteLine($"  显存   : {F0(vu)} / {F0(vt)} MiB  (空闲 {F0(vf)} MiB){gpu}");
        }
        else if (snap.Vram != null && snap.Vram.TotalMib > 0)
        {
            string gpu = !string.IsNullOrWhiteSpace(snap.Vram.GpuName) ? $"  [{snap.Vram.GpuName}]" : "";
            Console.WriteLine($"  显存   : {F0(snap.Vram.UsedMib)} / {F0(snap.Vram.TotalMib)} MiB  (空闲 {F0(snap.Vram.FreeMib)} MiB){gpu}");
        }
        else
        {
            Console.WriteLine("  显存   : —");
        }

        if (snap.ArenaHealth is { } ah)
        {
            if (ah.ArenaDegraded)
            {
                string how = ah.MmapFallback ? "可用 RAM 不足，已回退 mmap/盘读，未能加载完整 Expert Arena！" : "可用 RAM 不足，未能加载完整 Expert Arena！";
                Console.WriteLine($"  Arena  : [降级] {how}");
            }
            else if (ah.ArenaOk)
            {
                var arenaParts = new List<string>(8);
                if (ah.ArenaLoadedGib is double lg) arenaParts.Add($"加载 {F1(lg)} GiB");
                if (ah.PinnedSlices is int ps && ah.PinnedGib is double pg)
                {
                    arenaParts.Add($"锁页 {ps}片/{F0(pg)} GiB");
                }
                else if (ah.PinnedAll && ah.PinnedGib is double pgAll)
                {
                    arenaParts.Add($"锁页 全量/{F1(pgAll)} GiB");
                }
                if (ah.PleInRam) arenaParts.Add("PLE=RAM");
                if (!string.IsNullOrEmpty(ah.KvMode))
                {
                    arenaParts.Add(ah.KvStreamingCells is int cells ? $"KV={ah.KvMode}(流{cells / 1024}K)" : $"KV={ah.KvMode}");
                }
                if (!string.IsNullOrEmpty(ah.DraftMode)) arenaParts.Add(ah.DraftMode);
                if (ah.ExpertSlots is int slots) arenaParts.Add(ah.ExpertCacheShrunk ? $"专家槽 {FN0(slots)}(自动收缩)" : $"专家槽 {FN0(slots)}");
                if (ah.AdaptFetch is int af) arenaParts.Add($"ADAPT_FETCH={af}");
                arenaParts.Add(ah.HcQ8Enabled ? "HC_Q8=开" : "HC_Q8=关");
                if (ah.TokenEmbedding is string embedding) arenaParts.Add($"词嵌入={embedding}");
                if (ah.PromptChunkTokens is int chunk) arenaParts.Add(ah.PromptChunkThrottled ? $"chunk {chunk / 1024.0:0.#}K(受限)" : $"chunk {chunk / 1024.0:0.#}K");
                arenaParts.Add(ah.PageStatus);
                Console.WriteLine($"  Arena  : [正常] {string.Join("  |  ", arenaParts)}");
            }
        }

        if (snap.Status is { } st && (st.LastDecodeTokS is > 0 || st.LastPrefillTokS is > 0 || st.GpuTempC != null || st.GpuPowerW != null))
        {
            var perfParts = new List<string>(5);
            if (st.LastPrefillTokS is > 0) perfParts.Add($"Prefill {F1(st.LastPrefillTokS.Value)} t/s");
            if (st.LastDecodeTokS is > 0) perfParts.Add($"Decode {F1(st.LastDecodeTokS.Value)} t/s");
            if (st.LastDraftTotal is > 0 && st.LastDraftAccepted != null)
            {
                double rate = st.LastDraftAccepted.Value * 100.0 / st.LastDraftTotal.Value;
                string draftMode = snap.ArenaHealth?.DraftMode ?? "草稿";
                perfParts.Add($"{draftMode} {st.LastDraftAccepted.Value}/{st.LastDraftTotal.Value} ({F1(rate)}%)");
            }
            if (st.GpuUtilPct != null || st.GpuTempC != null || st.GpuPowerW != null)
            {
                var gParts = new List<string>(3);
                if (st.GpuUtilPct != null) gParts.Add($"{F0(st.GpuUtilPct.Value)}%");
                if (st.GpuTempC != null) gParts.Add($"{F0(st.GpuTempC.Value)}°C");
                if (st.GpuPowerW != null) gParts.Add($"{F0(st.GpuPowerW.Value)}W");
                perfParts.Add($"GPU {string.Join("/", gParts)}");
            }
            if (st.RequestCount != null) perfParts.Add($"请求 {st.RequestCount.Value} (并发 {st.InFlight ?? 0})");
            Console.WriteLine($"  性能   : {string.Join("  |  ", perfParts)}");
        }

        Console.WriteLine();
        Console.WriteLine($"=== OMP Studio :{OmpController.DefaultPort} ===");
        if (ompStatus.PortOpen)
        {
            string rt = string.IsNullOrWhiteSpace(ompStatus.RuntimeStatus) ? "unknown" : ompStatus.RuntimeStatus!;
            Console.WriteLine($"  状态   : 已监听  PID={ompStatus.Pid}  runtime={rt}  ({ompStatus.Activity})");
            if (!string.IsNullOrWhiteSpace(ompStatus.Origin))
                Console.WriteLine($"  入口   : {ompStatus.Origin}");
            if (!string.IsNullOrWhiteSpace(ompStatus.RestartBlocker))
                Console.WriteLine($"  阻塞   : {ompStatus.RestartBlocker}");
        }
        else
        {
            Console.WriteLine("  状态   : 未运行");
        }

        if (resolved.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("=== 可用配置档 ===");
            PrintProfileTable(resolved, snap.MatchedProfile?.Id);
        }

        return 0;
    }

    // Context is only "verified" when the engine reports a positive context on the live port and that
    // value equals active.json's expected_context for the same model and port. Missing probes, a stale
    // record from another model/port, or a missing baseline stay unknown; active.json's configured ctx
    // is never promoted to the live observation.
    private static string DescribeContextState(
        StrataLiveSnapshot snap,
        out int? expectedCtx,
        out int? observedCtx,
        out bool verified)
    {
        string? liveModel = snap.Status?.Model ?? snap.Health?.Model;
        ActiveState? active = snap.ActiveRecord;

        // A previous active record from another port or model is not a baseline for this live engine.
        bool activeMatchesLive = active != null
            && active.Port == snap.Port
            && !string.IsNullOrWhiteSpace(liveModel)
            && string.Equals(active.ModelName, liveModel, StringComparison.Ordinal);

        expectedCtx = activeMatchesLive && active is not null && active.ExpectedContext > 0
            ? active.ExpectedContext
            : null;
        observedCtx = snap.Status?.NativeContext is > 0
            ? snap.Status.NativeContext
            : snap.Health?.MaxContext is > 0 ? snap.Health.MaxContext : null;
        verified = false;

        if (!snap.PortOpen)
            return "offline";
        if (observedCtx is null || expectedCtx is null)
            return "unknown";
        if (observedCtx.Value != expectedCtx.Value)
            return "mismatch";

        verified = true;
        return "verified";
    }
}
