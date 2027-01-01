using System.Runtime.InteropServices;
using System.Text.Json;
using AdminLauncher;
using Microsoft.Win32.SafeHandles;
using Link = AdminLauncher.ReadOnlyCheck.Link;
using Report = AdminLauncher.ReadOnlyCheck.Summary;

namespace AIHub;

internal sealed record InstanceRow(int Pid, long Born, string Token, string Source,
    string Chain, string State, string[] Details, bool CanClose, bool CanEnd);
internal sealed record InstanceScan(InstanceRow[] Rows, string Summary, bool CanReview, string History);

// Short-lived proof belongs to one dialog. No persistence, external command line or elevated action endpoint.
internal sealed class InstanceGuard
{
    const string Blocked = "身份或进程链已变化，请重新检查";
    const long ValidFor = 120000;
    sealed record Proof(Report Report, long Time);
    sealed record Decision(Link Root, Link Keeper, string Stamp, bool Hidden, bool KeeperActive, int[] Members);
    sealed record Offer(InstanceRow Row, Proof Proof, Decision Decision);
    sealed record Attempt(Proof Proof, Decision Decision, long Time);
    Offer offer;
    Attempt attempted;
    readonly SemaphoreSlim gate = new(1,1);

    static bool Fresh(Proof proof) => proof != null && Environment.TickCount64 - proof.Time < ValidFor;
    static Link[] Desktops(Report report) => report.Links.Where(r => r.Role=="desktop").ToArray();
    static Link[] Related(Report report, int pid) => report.Links.Where(r=>r.DesktopPid==pid).ToArray();
    static Report Local() => ReadOnlyCheck.Describe(ReadOnlyCheck.Sample(
        pkg => ProcessInspector.Capture(pkg, new(), new())), UacPolicy.Read(), ReadOnlyCheck.IsElevated());

    internal static bool SameTarget(Link[] before, Link[] now)
    {
        static string Stamp(Link l)=> $"{l.Pid}/{l.ParentPid}/{l.DesktopPid}/{l.Born}/{l.Role}/{l.Elevated}/{l.PackageVerified}/{l.NoArguments}";
        return before.Length==now.Length && before.Select(Stamp).Order().SequenceEqual(now.Select(Stamp).Order());
    }

    static Decision Evaluate(Proof proof, Link root, Report local, InstanceChecks.Origin origin)
    {
        var report=proof.Report;
        var roots=Desktops(report);
        string blocked=InstanceChecks.PairBlock(roots,report.Links,report.Complete,root.Pid);
        if(blocked.Length!=0)throw new InvalidOperationException(blocked);
        string sourceBlock=InstanceChecks.SourceBlock(root,origin,InstanceChecks.Visible(root.Pid));
        if(sourceBlock.Length!=0)throw new InvalidOperationException(sourceBlock);
        var keeper=roots.Single(r=>r.Elevated==true);
        if(!report.Elevated || !Fresh(proof) || local.Links==null || local.Hidden==null || !ProcessInspector.SameDesktopUser() ||
           local.Hidden.Any(id=>id!=keeper.Pid) ||
           Desktops(local).Any(r=>r.Pid!=root.Pid && r.Pid!=keeper.Pid) ||
           !SameTarget(Related(report,root.Pid),Related(local,root.Pid)))
            throw new InvalidOperationException(!report.Elevated?"请先请求管理员只读复查":Blocked);
        if(root.Born> DateTime.UtcNow.AddMinutes(-1).ToFileTimeUtc())
            throw new InvalidOperationException("普通实例刚启动，请等初始化完成再检查");
        var package=PackageLocator.FindVerifiedPackage() ?? throw new InvalidOperationException(InstanceChecks.NoProof);
        InstanceChecks.ValidateRoot(root,package);
        InstanceChecks.ValidateRoot(keeper,package,reviewedKeeper:report.Elevated);
        InstanceChecks.CheckServers(report.Links);
        var branch=InstanceChecks.InspectBranch(root,report.Links,package.Image);
        if(branch.Block.Length!=0)throw new InvalidOperationException(branch.Block);
        string home=CompatibilityMonitor.CodexHome();
        if(!String.Equals(home,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"),
                          StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("自定义 Codex 目录无法确认通知实例的会话范围，已锁定");
        var owners=SessionLocks.Owners(home);
        if(owners.Overlaps(branch.Members))
            throw new InvalidOperationException("目标进程链占用本机会话记录，禁止关闭");
        if(InstanceChecks.Visible(root.Pid))throw new InvalidOperationException(Blocked);
        bool keeperActive=owners.Overlaps(Related(report,keeper.Pid).Where(l=>l.Role=="app-server").Select(l=>l.Pid));
        return new(root,keeper,branch.Stamp,true,keeperActive,branch.Members);
    }

    internal static bool CanFinish(bool priorHidden,bool hidden,bool keeperActive,bool sameBranch,
        bool priorActive,long elapsed) =>
        priorHidden && hidden && keeperActive && priorActive && sameBranch && elapsed>=0 && elapsed<ValidFor;

    bool MayEnd(Decision d) => attempted!=null && Fresh(attempted.Proof) &&
        attempted.Decision.Root.Pid==d.Root.Pid && attempted.Decision.Root.Born==d.Root.Born &&
        attempted.Decision.Keeper.Pid==d.Keeper.Pid && attempted.Decision.Keeper.Born==d.Keeper.Born &&
        CanFinish(attempted.Decision.Hidden,d.Hidden,d.KeeperActive,attempted.Decision.Stamp==d.Stamp,
                  attempted.Decision.KeeperActive,Environment.TickCount64-attempted.Time);

    public async Task<InstanceScan> InspectAsync(bool requestAdmin=false)
    {
        if(!await gate.WaitAsync(0))throw new InvalidOperationException("检查进行中");
        try{
            offer=null;
            Report raised=null;
            if(requestAdmin){
                if(ChatGPTView.Recheck==null)throw new InvalidOperationException("当前宿主不能复查");
                raised=JsonSerializer.Deserialize<Report>(await ChatGPTView.Recheck(""));
                if(raised?.Elevated!=true || raised.Links==null || raised.Hidden==null)
                    throw new InvalidOperationException("复查证据不完整，请更新完整面板");
            }
            return await Task.Run(()=>Scan(raised));
        }
        finally{gate.Release();}
    }

    InstanceScan Scan(Report raised)
    {
        var local=Local();
        var proof=raised==null && attempted!=null && Fresh(attempted.Proof) &&
            Desktops(local).Any(l=>l.Pid==attempted.Decision.Root.Pid && l.Born==attempted.Decision.Root.Born)
            ? attempted.Proof : new Proof(raised??local,Environment.TickCount64);
        var report=proof.Report;
        var rows=new List<InstanceRow>();
        var roots=Desktops(report);
        foreach(var id in report.Hidden.Except(roots.Select(r=>r.Pid)))
            rows.Add(new(id,0,"未核实","不可见","等待只读复查","已锁定",
                ["无法核对该候选的账户、路径或进程令牌。可请求一次管理员只读复查。"],false,false));
        foreach(var root in roots){
            var origin=InstanceChecks.Identify(root);
            string token=root.Elevated switch {true=>"管理员",false=>"普通权限",_=>"未核实"};
            var details=new List<string>{origin.Note,root.PackageVerified?"商店包身份匹配。":"商店包身份未确认。"};
            var chain=Related(report,root.Pid);
            var servers=String.Join("   ·   ",chain.Where(s=>s.Role!="desktop").Select(s=>$"{s.Role}  {s.Pid}"));
            string label;
            Decision ready=null;
            if(root.Elevated!=false){
                label=root.Elevated==true?"始终保护":"已锁定";
                details.Add("面板禁止关闭管理员及权限未确认的实例。");
            }
            else if(roots.Length==1 && report.Hidden.Length==0){
                label="唯一实例";details.Add("未确认存在独立的管理员实例，保留当前进程。");
            }
            else {
                try{
                    ready=Evaluate(proof,root,local,origin);
                    label="通知后台副本";
                    details.Add("未发现此进程链占用本地会话文件。无法排除云端任务或未保存的输入，请先确认。");
                    details.Add($"将保留管理员 PID {ready.Keeper.Pid}。只向普通实例的根进程请求退出。");
                }
                catch(InvalidOperationException ex){label="已锁定";details.Add(ex.Message);}
                catch(Exception){label="已锁定";details.Add(InstanceChecks.NoProof);}
            }
            bool finish=ready!=null && MayEnd(ready);
            var row=new InstanceRow(root.Pid,root.Born,token,origin.Name,servers,label,details.ToArray(),ready!=null,finish);
            rows.Add(row);
            if(ready!=null)offer=new(row,proof,ready);
        }
        if(offer==null || !offer.Row.CanEnd)attempted=null;
        string source=report.Elevated?"管理员只读结果":"普通权限结果";
        string summary=rows.Count==0?report.Primary:$"{source}   ·   已识别 {roots.Length} 个实例，{rows.Count-roots.Length} 个未核实候选";
        return new(rows.ToArray(),summary,ChatGPTView.Recheck!=null && !local.Elevated, InstanceChecks.RecentActivation());
    }

    static void FinalCheck(Offer selected, Decision current, DesktopPackage package, SafeProcessHandle target)
    {
        if(!Fresh(selected.Proof) || selected.Decision.Stamp!=current.Stamp || selected.Decision.Hidden!=current.Hidden ||
           selected.Decision.KeeperActive!=current.KeeperActive || current.Root.Elevated!=false || current.Keeper.Elevated!=true)
            throw new InvalidOperationException(Blocked);
        InstanceChecks.ValidateRoot(current.Keeper,package,reviewedKeeper:true);
        InstanceChecks.CheckServers(selected.Proof.Report.Links);
        var branch=InstanceChecks.InspectBranch(current.Root,selected.Proof.Report.Links,package.Image);
        if(branch.Block.Length!=0 || branch.Stamp!=current.Stamp ||
           InstanceChecks.SourceBlock(current.Root,InstanceChecks.Identify(current.Root),InstanceChecks.Visible(current.Root.Pid)).Length!=0)
            throw new InvalidOperationException(Blocked);
        InstanceChecks.ValidateRoot(current.Root,package,target);
    }

    public async Task<string> CloseAsync(InstanceRow row, bool force)
    {
        if(!await gate.WaitAsync(0))throw new InvalidOperationException("检查进行中");
        try{
            var chosen=offer;
            offer=null;
            if(chosen==null || !ReferenceEquals(row,chosen.Row) || !Fresh(chosen.Proof) ||
               !row.CanClose || (force && (!row.CanEnd || !MayEnd(chosen.Decision))))
                throw new InvalidOperationException("选择已失效，请重新核实目标。");
            attempted=null;
            return await Task.Run(()=>CloseChecked(chosen,force));
        }
        finally{gate.Release();}
    }

    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(SafeProcessHandle target,uint exitCode);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeProcessHandle target,uint milliseconds);

    async Task<string> CloseChecked(Offer chosen,bool force)
    {
        var root=chosen.Decision.Root;
        var origin=InstanceChecks.Identify(root);
        var current=Evaluate(chosen.Proof,root,Local(),origin);
        var package=PackageLocator.FindVerifiedPackage()??throw new InvalidOperationException(InstanceChecks.NoProof);
        using var handle=OpenProcess(0x1000u|0x100000u|(force?1u:0u),false,root.Pid);
        if(handle.IsInvalid)throw new InvalidOperationException("当前面板无权操作目标，未请求额外权限。");
        FinalCheck(chosen,current,package,handle);
        if(force){
            if(!current.Hidden || !current.KeeperActive || !chosen.Row.CanEnd || !TerminateProcess(handle,1))
                throw new InvalidOperationException("未能结束已确认的后台副本。");
        }
        else if(!InstanceChecks.RequestExit(root.Pid) && WaitForSingleObject(handle,0)!=0)
            throw new InvalidOperationException("没有可核实的隐藏窗口或 Windows 拒绝了退出请求。未执行强制结束。");
        if(WaitForSingleObject(handle,4500)!=0){
            if(!force && current.KeeperActive && current.Hidden)
                attempted=new(chosen.Proof,current,Environment.TickCount64);
            return current.KeeperActive ? "等待退出超时，未进行额外操作。" :
                "等待退出超时。无法确认管理员后端持有会话文件，不提供强制结束。";
        }
        InstanceChecks.ValidateRoot(current.Keeper,package,reviewedKeeper:true);
        await Task.Delay(500);
        var remaining=ProcessInspector.ProcessTree().Count(p=>current.Members.Contains(p.Id) && p.Id!=root.Pid);
        return $"已退出，管理员 PID {current.Keeper.Pid} 仍在运行。"+
            (remaining>0?$"仍可见 {remaining} 个原关联 PID，未对其操作。":"原关联进程已退出。");
    }
}
