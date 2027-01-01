using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StrataOps.Core;

namespace AIHub.Coordination;

// One opt-in pair per Windows user/session. One pending handoff is enough for
// two endpoints. Never accept a command line, PID, URL or file path over IPC.
internal sealed partial class Pair(string profile,int vram,string generation,int? strataMinimum)
{
    readonly object sync=new();
    readonly Queue<string> history=new();
    readonly AutoResetEvent wake=new(false);
    string phase="starting", message="正在检查两个专用入口…", owner="", pending="", previous="", ticket="";
    bool paused,pinned,cancel,committed;
    volatile bool running=true, ready;
    Worker? strata,comfy;
    int strataBusy=-1,comfyBusy=-1;
    string? receiptPath;
    string LastReport="";
    void Note(string stage,string text)
    {
        lock(sync){
            phase=stage; message=text;
            if(LastReport==text)return;
            LastReport=text;
            string line=$"{DateTime.Now:HH:mm:ss}  {ticket}  {text}";
            history.Enqueue(line);
            while(history.Count>25)history.Dequeue();
            if(receiptPath!=null)
            {
                try {
                    File.WriteAllText(receiptPath+".tmp",Program.Encode(new{generation,phase,ticket,owner,pending,history}),Program.Utf8);
                    File.Move(receiptPath+".tmp",receiptPath,true);
                } catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
    string Reply(string? error=null) => Program.Encode(new{ok=error==null,online=true,phase,owner,pending,
        message=error??message,strataPort=strata?.Port??0,comfyPort=comfy?.Port??0,strataBusy,comfyBusy,
        pinned,paused,history=history.ToArray(),profile,generation,ticket,previous,ready});

    string Request(string cmd)
    {
        lock(sync){
            if(cmd.StartsWith('@')){
                if(!cmd.StartsWith("@"+generation+" ",StringComparison.Ordinal))return Reply("专用实例已变更，操作未执行。");
                cmd=cmd[14..];
            }
            if(cmd=="status")return Reply();
            if(!ready)return Reply("专用实例尚未就绪。");
            if(cmd=="pause"){
                paused=true;
                if(!committed) cancel=true;
                return Reply();
            }
            if(cmd=="resume"){paused=false;return Reply();}
            if(cmd=="cancel"){
                if(committed||pending=="")return Reply("没有可取消的等待。已提交的释放或加载不会被打断。");
                cancel=true;return Reply();
            }
            if(cmd=="unpin"){pinned=false;return Reply();}
            if(cmd=="pin"&&owner!=""&&pending==""){pinned=true;return Reply();}
            string next=cmd switch {"restore"=>previous,"use strata"=>"strata","use comfy"=>"comfy",
                "release"=>"none","shutdown"=>"shutdown",_=>""};
            if(next=="")return Reply("没有可恢复的实例或命令无效。");
            if(pending!="")return Reply(next==pending?null:"另一项交接正在等待，请先取消或等它完成。");
            if(next==owner)return Reply();
            if(pinned || paused && next!="shutdown")return Reply("协作已暂停或当前服务固定驻留。");
            if(next=="shutdown"&&(strataBusy!=0||comfyBusy!=0))return Reply("请等两个入口都空闲后再退出。");
            pending=next;ticket=Guid.NewGuid().ToString("N")[..10];cancel=committed=false;
            Note("queued","已排队 · "+next);
            wake.Set();
            return Reply();
        }
    }

    async Task Listen()
    {
        while(running)
        {
            try {
                using var pipe=new NamedPipeServerStream(Program.Pipe,PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var timeout=new CancellationTokenSource(2500);
                byte[] data=new byte[64];int n=0;
                while(n<data.Length){
                    int count=await pipe.ReadAsync(data.AsMemory(n),timeout.Token);
                    if(count==0)break;n+=count;
                    if(data[n-1]==10) break;
                }
                if(n is 0 or 64 ||data[n-1]!=10)continue;
                string result=Request(Encoding.ASCII.GetString(data,0,n).Trim());
                await pipe.WriteAsync(Program.Utf8.GetBytes(result+"\n"),timeout.Token);
            }catch(Exception e) when(e is IOException or OperationCanceledException or UnauthorizedAccessException) {
                await Task.Delay(100);
            }
        }
    }

    internal int Serve()
    {
        using var singleton=new Mutex(false,@"Local\"+Program.Pipe,out bool created);
        if(!created)return 3;
        _=Task.Run(Listen);
        using var operation=LaunchGuard.TryEnter();
        using var fence=new Mutex(false,LaunchGuard.PairName,out bool unique);
        try{
            if(!unique||operation==null)throw new InvalidOperationException("另一个服务操作或专用协作正在进行。");
            Start();
            lock(sync){ready=true;Note("idle","专用实例已就绪，选择一个服务开放准入。");}
            while(running){
                if(!wake.WaitOne(3000)){
                    try { ReadBoth(); }
                    catch(Exception){Note("fault","服务身份或状态失效，停止交接。");lock(sync)paused=true;}
                    continue;
                }
                string next;
                lock(sync)next=pending;
                try{Switch(next);}
                catch(Exception ex){
                    Note("blocked",ex is InvalidOperationException && ex.Source==typeof(Pair).Assembly.GetName().Name
                        ?ex.Message:"交接未获确认，保留当前任务。"+ex.GetType().Name);
                }
                finally{lock(sync){committed=cancel=false;pending="";}}
            }
            return 0;
        } catch(Exception ex){
            ready=false;
            Note("failed",ex is InvalidOperationException&&ex.Source==typeof(Pair).Assembly.GetName().Name
                ?ex.Message:"启动失败 · "+ex.GetType().Name+"，请核对适配版本与安装路径。");
            foreach(var w in new[]{comfy,strata}){
                try{if(w!=null&&!w.Exited&&w.Last is {Sealed:true,Loaded:false,Busy:0})w.Command("shutdown");}
                catch(Exception){}
            }
            Thread.Sleep(9000);
            return 2;
        } finally {running=false;strata?.Disconnect();comfy?.Disconnect();}
    }

    static int VacantPort(){
        var socket=new TcpListener(IPAddress.Loopback,0);
        try {socket.Start();return ((IPEndPoint)socket.LocalEndpoint).Port;}
        finally{socket.Stop();}
    }

    void ReadBoth()
    {
        var s=strata!.Command("status");var c=comfy!.Command("status");
        lock(sync){strataBusy=s.Busy;comfyBusy=c.Busy;}
    }

    Worker Get(string id)=>id switch{"strata"=>strata!,"comfy"=>comfy!,_=>throw new InvalidOperationException("无效实例。")};
}
