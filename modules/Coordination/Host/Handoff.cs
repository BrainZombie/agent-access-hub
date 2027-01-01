using System.Diagnostics;
using StrataOps.Core;

namespace AIHub.Coordination;

internal sealed partial class Pair
{
    bool Cancelled {get{lock(sync)return cancel;}}
    bool Idle()
    {
        ReadBoth();
        Require(strata!.Last.Sealed&&comfy!.Last.Sealed,"专用入口未封闭。");
        if(strataBusy!=0||comfyBusy!=0)return false;
        var probe=HttpProbeClient.Instance;
        int? count=probe.ComfyRemaining(comfy!.Port);
        Require(count!=null,"ComfyUI 队列不可读，交接已阻止。");
        if(count!=0)return false;
        if(strata.Last.Loaded){
            var health=probe.GetHealth(strata.Port);
            var status=probe.GetStatus(strata.Port);
            Require(health is {Loaded:true} && status is {Loaded:true,InFlight:>=0} &&
                !string.IsNullOrWhiteSpace(status.Model) && status.Model==health.Model,"Strata 健康、模型或在途状态不一致。");
            if(status!.InFlight!=0)return false;
        }
        return true;
    }

    void Switch(string next)
    {
        string before=owner;
        string target=next=="shutdown"?"none":next;
        string? stage="seal";
        bool sealedPair=false,parked=false,opened=false;
        var clock=Stopwatch.StartNew();
        const int seconds=300;
        var info=Worker.StartInfo(Path.Combine(Program.Root,"BerthSafe.exe"),Program.Root);
        using var runner=Process.Start(info)??throw new IOException();
        _=runner.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var input=runner.StandardInput;input.AutoFlush=true;
        input.WriteLine(target+" "+seconds);
        try{
            while(true){
                string? op=runner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
                if(op=="refused" || (!opened && (Cancelled || clock.Elapsed.TotalSeconds>=seconds))){
                    Note("blocked",Cancelled?"已取消等待，未中断任何任务。":"等待超时或未确认交接，停止推进。");
                    return;
                }
                Require(op!=null&&op==stage,"Berth 协议不兼容，已停止。");
                switch(op){
                    case "seal":
                        CheckPair();
                        Require(strata!.Command("seal").Sealed && comfy!.Command("seal").Sealed,"无法确认入口关闭。");
                        sealedPair=true;
                        stage="observe";input.WriteLine("ok");break;
                    case "observe":
                        bool idle=Idle();
                        if(!idle){
                            Note("draining",$"等待自然完成 · Strata 在途 {strataBusy} · ComfyUI 未完成 {comfyBusy}");
                            if(next=="shutdown")throw new InvalidOperationException("退出前有新任务抵达，已取消退出。");
                        }else stage="park";
                        input.WriteLine(idle?"idle":"busy");break;
                    case "park":
                        CheckPair();
                        if(target!="none") {
                            var latest=Sample();
                            Require(latest.TotalMiB[0]>=budgets[target].VramMiB.Value,"目标超过设备容量，保留原服务。");
                            if(target=="strata")CheckAssets();
                        }
                        Require(Idle(),"交接前任务状态改变。");
                        lock(sync){
                            Require(!cancel&&!pinned&&(!paused||next=="shutdown"),"等待已撤销。");
                            if(before!="")committed=true;
                        }
                        if(before!=""){
                            Note("releasing","已排空 · 正在请求 "+before+" 原生卸载并核对结果。");
                            var w=Get(before);
                            Require(w.Command("release",120) is {Busy:0,Loaded:false,Sealed:true},"原服务未确认卸载。");
                            lock(sync){previous=before;owner="";committed=false;}
                        }
                        parked=true;
                        Require(Idle()&&!strata!.Last.Loaded&&!comfy!.Last.Loaded,"资源释放尚未确认。");
                        stage=target=="none"?"released":"measure";input.WriteLine("off");break;
                    case "measure":
                        Require(parked,"交接尚未释放。");
                        var r=Sample();
                        bool enough=Enough(budgets[target],r);
                        Note("measuring",$"复测 · 可用显存 {r.FreeMiB[0]:0} MiB · RAM {r.RamGiB:0.0} GiB · 提交 {r.CommitGiB:0.0} GiB");
                        streak=enough?streak+1:0;
                        if(streak>=2)stage="load";
                        input.WriteLine(enough?"ready":"low");break;
                    case "load":
                        CheckPair();
                        Require(streak>=2&&Idle()&&Enough(budgets[target],Sample()),"准入前余量或队列已变化。");
                        lock(sync){Require(!cancel&&!paused,"已取消目标激活。");committed=true;}
                        Note("loading","预算已确认 · 正在激活 "+target+"。");
                        var activated=Get(target).Command("activate",240);
                        Require(activated.Sealed&&activated.Busy==0&&(target!="strata"||activated.Loaded),"目标激活未获确认。");
                        stage="admit";input.WriteLine("ready");break;
                    case "admit":
                        CheckPair();
                        Require(Idle(),"目标状态不稳定。");
                        Require(!Get(target).Command("open").Sealed,"目标未开放。");
                        lock(sync){owner=target;opened=true;}
                        stage="granted";input.WriteLine("ok");break;
                    case "released":
                        if(next=="shutdown"){
                            Require(Idle(),"退出前无法确认空闲。");
                            ready=false;
                            Note("closing","已释放资源，正在关闭专用实例。");
                            comfy!.Command("shutdown",35);strata!.Command("shutdown",35);running=false;
                        }
                        Note("idle","资源已释放，两个提交入口均已关闭。");return;
                    case "granted":
                        Note("active","已开放 "+target+" · 另一个入口保持关闭。");return;
                }
            }
        }finally{
            try{input.Close();}catch(IOException){}
            streak=0;
            if(!opened&&sealedPair&&!parked&&before!=""){
                // On cancellation or a failed precondition, never reload as a
                // side effect. Reopen only the same, still-resident instance.
                var w=Get(before);
                var report=w.Command("status");
                if(!committed&&report.Sealed&&(before!="strata"||report.Loaded))w.Command("open");
                else if(committed)lock(sync)paused=true;
            }
            if(!opened&&parked&&target!="none"&&Get(target).Last.Loaded){
                lock(sync){owner=target;paused=true;}
                Note("fault","目标已加载但未开放，暂停调度。请检查后释放。");
            }
        }
    }
    int streak;
}
