using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AIHub;

public static class CoordinationView
{
    public static Form Create() => new CoordinationForm();
    public static string? CaptureIdle(Form view) => ((CoordinationForm)view).CanUnload ? "" : null;
    public static bool CanClose(Form view, CloseReason reason) => ((CoordinationForm)view).CanClose(reason);
    public static bool Close(Form view, CloseReason reason) => ((CoordinationForm)view).CloseInHub(reason);
}

internal sealed partial class CoordinationForm : Form
{
    private sealed record Reply(
        string[]? Profiles, string? Decision, string? Summary, string[]? Details,
        bool? Online, string? Phase, string? Owner, string? Pending, string? Message,
        int? StrataPort, int? ComfyPort, int? StrataBusy, int? ComfyBusy,
        bool Pinned, bool Paused, string[]? History, string? Profile,
        bool Ready, string? Generation, string? Previous);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };
    private Reply? current;
    private bool closed, running, acting, checkOnReturn;
    private CloseReason? hostReason;
    private long startingUntil;
    private string? SelectedProfile => profiles.SelectedIndex > 0 ? profiles.SelectedItem as string : null;
    private bool Starting => Environment.TickCount64 < startingUntil;

    internal CoordinationForm()
    {
        BuildLayout();
        profiles.SelectedIndexChanged += (_, _) => { strataVram.Value=0; SetCommands(); };
        refresh.Click += async (_, _) => await Run("status");
        reload.Click += async (_, _) => await Run("profiles");
        planStrata.Click += async (_, _) => await Run("plan", "strata", SelectedProfile);
        planComfy.Click += async (_, _) => await Run("plan", "comfy", vram.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.Click += async (_, _) => await Run("start", SelectedProfile,
            vram.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        strata.Click += async (_, _) => await Run("use", "strata");
        comfy.Click += async (_, _) => await Run("use", "comfy");
        release.Click += async (_, _) => await Run("release");
        restore.Click += async (_, _) => await Run("restore");
        cancel.Click += async (_, _) => await Run("cancel");
        pin.Click += async (_, _) => await Run(current?.Pinned == true ? "unpin" : "pin");
        pause.Click += async (_, _) => await Run(current?.Paused == true ? "resume" : "pause");
        shutdown.Click += async (_, _) => await Run("shutdown");
        timer.Tick += async (_, _) =>
        {
            if (profiles.DroppedDown) return;
            if (current?.Online == true || Starting) await Run("status");
            else { timer.Stop(); SetCommands(); }
        };
        VisibleChanged += async (_, _) =>
        {
            if (closed) return;
            timer.Stop();
            checkOnReturn = Visible;
            SetCommands();
            if (Visible && !running) await Run("status");
        };
        SetCommands();
    }

    private static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);

    private void SetCommands()
    {
        bool ready = !closed && Visible && !running && !checkOnReturn;
        bool online = ready && current is { Online:true, Ready:true, Generation.Length:12 };
        bool pending = Present(current?.Pending);
        bool hasOwner = Present(current?.Owner);
        bool canQueue = online && !pending && current is { Paused: false, Pinned: false };
        profiles.Enabled = refresh.Enabled = reload.Enabled = planStrata.Enabled = planComfy.Enabled = ready;
        vram.Enabled = ready && current?.Online == false && !Starting;
        strataVram.Enabled = vram.Enabled && SelectedProfile!=null;
        start.Enabled = vram.Enabled && SelectedProfile != null;
        strata.Enabled = canQueue && current!.Owner!="strata";
        comfy.Enabled = canQueue && current!.Owner!="comfy";
        restore.Enabled = canQueue && Present(current!.Previous) && current.Previous!=current.Owner;
        release.Enabled = canQueue && hasOwner;
        cancel.Enabled = online && pending;
        pin.Enabled = online && (current!.Pinned || hasOwner && !pending);
        pin.Text = current?.Pinned == true ? "解除固定" : "固定驻留";
        pause.Enabled = online;
        pause.Text = current?.Paused == true ? "继续调度" : "暂停调度";
        shutdown.Enabled = online && !pending && current is { StrataBusy: 0, ComfyBusy: 0, Pinned:false };
    }

    private bool Confirm(string command, string? target)
    {
        string prompt = command switch
        {
            "start" => $"使用档位「{target}」启动专用 Strata 和 ComfyUI？\n" +
                $"ComfyUI 显存预算为 {vram.Value} MiB。Strata {(strataVram.Value==0?"沿用档位":$"至少 {strataVram.Value} MiB")}。请按峰值估计，预检不能保证运行时显存充足。\n\n" +
                "仅使用可信安装。两个服务继承面板权限，仅开放受管回环端口。仅支持单卡、每种服务一个实例，禁用 ComfyUI 自定义节点。\n\n" +
                "启动时不加载模型，请随后点击切换。关闭页面不会退出服务，使用完毕请点「退出专用实例」。",
            "use" => $"等待已接收的任务完成后，将资源切到 {NameOf(target)}？可能释放当前闲置模型。",
            "release" => "仅释放当前持有者的空闲模型？专用服务会保留。",
            "restore" => "申请将资源交还上次持有者？不会重放之前的任务。",
            "cancel" => "取消尚未执行的等待？正在运行的任务不受影响。",
            "pin" => "固定当前持有者，阻止自动让路？",
            "unpin" => "解除当前持有者的驻留保护？",
            "pause" => "暂停后续调度？已在执行的操作可能继续完成。",
            "resume" => "继续专用实例之间的资源调度？",
            "shutdown" => "安全退出两套空闲的专用实例？外部实例保持原状。",
            _ => throw new InvalidOperationException("无法识别操作。")
        };
        return MessageBox.Show(this, prompt, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private static async Task<Reply> InvokeCli(string command, string? target, string? option, string? generation, string? extra)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "tools", "Coordination");
        var info = new ProcessStartInfo(Path.Combine(directory, "HubCoord.exe"))
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add(command);
        if(generation!=null)info.Environment["AGENTHUB_EXPECT_GENERATION"]=generation;
        if (target != null) info.ArgumentList.Add(target);
        if (option != null) info.ArgumentList.Add(option);
        if (extra != null) info.ArgumentList.Add(extra);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动 HubCoord。");
        var output = process.StandardOutput.ReadLineAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var reply = JsonSerializer.Deserialize<Reply>(await output.ConfigureAwait(false) ?? "null", Json);
        if (reply == null || process.ExitCode != 0)
            throw new InvalidOperationException(reply?.Message ?? $"HubCoord 退出码 {process.ExitCode}。");
        return reply;
    }

    private async Task Run(string command, string? target = null, string? option = null)
    {
        if (closed || !Visible || running) return;
        timer.Stop();
        running = true;
        acting = command is not ("profiles" or "plan" or "status");
        checkOnReturn = false;
        SetCommands();
        try
        {
            if (acting && (!Confirm(command, target) || closed || !Visible || checkOnReturn)) return;
            if (command == "start") startingUntil = Environment.TickCount64 + 45000;
            if (command is "plan" or "profiles")
            {
                decision.ForeColor = Dim;
                decision.Text = command == "plan" ? "正在检查资源与实例…" : "正在读取本机档位…";
                report.Clear();
            }
            if (acting) state.Text = "专用协作  ·  正在处理…";
            var generation=acting&&command!="start"?current?.Generation:null;
            var extra = strataVram.Value>0 && (command=="start" || command=="plan"&&target=="strata"&&option!=null)
                ? strataVram.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            var request = Task.Run(() => InvokeCli(command, target, option, generation, extra));
            Reply result;
            try { result = await request.WaitAsync(TimeSpan.FromSeconds(acting ? 60 : 20)); }
            catch (TimeoutException)
            {
                // Keep draining stdout and serialize later calls, even after the UI stops waiting.
                acting = false;
                if (!closed) Failed(command, "等待超时，未终止进程。命令退出后可重新检查。");
                try { await request; } catch { }
                if (!closed && Visible && command is not ("plan" or "profiles" or "status")) checkOnReturn = true;
                return;
            }
            if (closed) return;
            if (command == "profiles" && result.Profiles != null)
            {
                string? old = SelectedProfile;
                profiles.Items.Clear();
                profiles.Items.Add("默认档位（仅预演）");
                profiles.Items.AddRange(result.Profiles.Where(Present).Distinct().ToArray());
                profiles.SelectedIndex = old == null ? 0 : Math.Max(0, profiles.Items.IndexOf(old));
                decision.Text = $"已读取 {profiles.Items.Count - 1} 个档位。启动专用实例前请先选择具体档位。";
            }
            else if (command == "plan" && result.Decision != null)
                ShowPlan(result, target, option);
            else if (command is not ("profiles" or "plan") && result.Online.HasValue)
                ShowStatus(result);
            else throw new InvalidOperationException(result.Message ?? "响应缺少必要字段，请检查 HubCoord 版本。");
        }
        catch (Exception ex)
        {
            if (!closed) Failed(command, ex.Message);
        }
        finally
        {
            running = acting = false;
            if (!closed)
            {
                SetCommands();
                if (Visible && checkOnReturn) await Run("status");
                else if (Visible && (current?.Online == true || Starting)) timer.Start();
            }
        }
    }

    private void Failed(string command, string message)
    {
        if (command is "profiles" or "plan")
        {
            decision.Text = command == "profiles" ? "档位读取失败" : "预演失败";
            decision.ForeColor = Bad;
            report.Text = message;
            return;
        }
        current = null;
        state.Text = "专用协作  ·  状态未确认";
        state.ForeColor = Bad;
        owner.Text = ports.Text = "";
        events.Text = message;
    }

    private static string NameOf(string? value) => value switch
    {
        "strata" => "Strata", "comfy" => "ComfyUI", "none" => "释放模型", "shutdown" => "退出实例",
        _ => Present(value) ? value! : "无"
    };

    private void ShowPlan(Reply result, string? target, string? profile)
    {
        string label = result.Decision switch
        {
            "already_running" => "目标已在线", "ready" => "可启动", "wait" => "等待",
            "unknown" => "证据不足", "release" => "需释放资源", "impossible" => "无法容纳",
            _ => result.Decision ?? "未确认"
        };
        decision.ForeColor = result.Decision is "ready" or "already_running" ? Good : Warn;
        decision.Text = $"{NameOf(target)}  ·  {label}  ·  {result.Summary}";
        string selection = target == "strata" ? $"  ·  {profile ?? "默认档位"}" : "";
        report.Text = $"{DateTime.Now:HH:mm:ss}  ·  {NameOf(target)}{selection}  ·  {result.Summary}\n" +
            string.Join("\n", result.Details ?? []);
    }

    private void ShowStatus(Reply result)
    {
        string? lastFailure = current?.Phase=="failed" ? current.Message : null;
        current = result;
        bool online = result.Online == true;
        if (online) startingUntil = 0;
        string title=result.Phase switch {
            "starting"=>"启动检查","idle"=>"两个入口均已封闭","active"=>"已开放",
            "queued"=>"已排队","draining"=>"等待已有任务完成","releasing"=>"释放模型",
            "measuring"=>"复测资源","loading"=>"激活目标","closing"=>"正在退出",
            "blocked"=>"已停止交接","fault"=>"状态失效","failed"=>"启动失败",
            _=>online?"在线":"未连接"
        };
        state.Text = "专用协作  ·  " + title +
            (result.Paused ? "  ·  已暂停" : "") + (result.Pinned ? "  ·  已固定" : "");
        state.ForeColor = !online ? Dim : result.Phase is "failed" or "fault" or "blocked" ? Bad :
            result.Paused || !result.Ready || Present(result.Pending) ? Warn : Good;
        owner.Text = online
            ? $"持有者  {NameOf(result.Owner)}      等待  {NameOf(result.Pending)}      档位  {result.Profile}"
            : "仅观察  ·  专用协作尚未就绪";
        static string Endpoint(int? port, int? count) =>
            (port > 0 ? $"127.0.0.1:{port}" : "端口未知") + (count >= 0 ? $"  ·  {count} 项" : "  ·  忙闲未知");
        ports.Text = online
            ? $"Strata  {Endpoint(result.StrataPort, result.StrataBusy)}        ComfyUI  {Endpoint(result.ComfyPort, result.ComfyBusy)}"
            : "请仅通过受管入口使用专用实例。绕过入口的任务不受调度保护。";
        string text = string.Join("\n", new[] { !online ? lastFailure : null, result.Message }.Concat((result.History ?? []).Reverse()).Where(Present));
        if (events.Text != text) events.Text = text;
    }

    internal bool CanUnload => !Visible && !closed && !running && SelectedProfile == null &&
        vram.Value == 5120 && strataVram.Value == 0 && report.TextLength == 0;

    internal bool CanClose(CloseReason reason) => !acting || closed ||
        reason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing;

    internal bool CloseInHub(CloseReason reason)
    {
        if (IsDisposed) return true;
        hostReason = reason;
        try { Close(); return IsDisposed; }
        finally { hostReason = null; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || CanClose(hostReason ?? e.CloseReason)) return;
        e.Cancel = true;
        MessageBox.Show(this, "请等待当前操作完成后再关闭面板。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !closed)
        {
            closed = true;
            timer.Dispose();
            heading.Dispose();
            body.Dispose();
        }
        base.Dispose(disposing);
    }
}
