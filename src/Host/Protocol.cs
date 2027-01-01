using System.Diagnostics;
using System.Text;
using System.Text.Json;

internal record Definition(string Id,string Name,int Interval,int Timeout,string Open,string Target,bool Stream=false)
{
    public bool LoginCheck=>Id is "ChatGPT" or "Claude";
    public bool HasDetails=>LoginCheck || Target=="details";
    // Only the installed allowlisted adapters are executable. Output cannot supply a path or command.
    public static readonly Definition[] All = [
        new("Strata","Strata",15,6,"模型管理","panel"),
        new("Comfy","ComfyUI",3,6,"实例管理","panel",true),
        new("Omp","OMP Studio",20,18,"服务管理","panel"),
        new("Orca","Orca 编排",45,22,"检查编排","details"),
        new("ChatGPT","ChatGPT · Codex",60,12,"管理","launcher"),
        new("Permissions","进程权限",25,8,"进程列表","monitor"),
        new("Pi","Pi",45,6,"检查目录","details"),
        new("Claude","Claude Code",90,6,"进程权限","monitor"),
        new("Agy","Antigravity",60,5,"适配信息","info"),
        new("Dsh","DSH",30,7,"进程权限","monitor"),
        new("Cua","CUA 兼容监控",60,6,"检查桌面","launcher"),
        new("Shell","执行链",20,8,"进程列表","monitor",true)
    ];
}
// Stagger cold process creation, never completion. A slow or broken adapter owns
// no shared permit, and the per-probe timeout starts only when it is dispatched.
internal static class ProbeBatch
{
    const int GapMs=180;
    public static IEnumerable<(Slot Item,int Delay)> Plan(IEnumerable<Slot> items)
    {
        int next=0;
        // Start the desktop identity check first: its two observations have a
        // built-in wait that can overlap the remaining short-lived processes.
        foreach(var item in items.OrderBy(s=>s.Definition.Id switch{
            "ChatGPT"=>0, "Comfy"=>1, "Shell"=>2, "Permissions"=>3, _=>4
        })){
            // Long-lived GUI streams keep their sample cadence even in a full refresh.
            if(item.Definition.Stream){yield return (item,0);continue;}
            yield return (item,next);
            next+=GapMs;
        }
    }

    public static Task Query(Slot[] items,bool extended) =>
        Task.WhenAll(Plan(items).Select(async job=>{
            if(job.Delay!=0)await Task.Delay(job.Delay);
            await job.Item.Update(extended);
        }));
}

internal record Result(int schema,string module,string state,string title,string primary,string secondary,string[] details)
{
    [System.Text.Json.Serialization.JsonConverter(typeof(OptionalReadiness))]
    public Readiness? readiness {get;init;}
    public static Result Parse(string id,string line)
    {
        var value=JsonSerializer.Deserialize<Result>(line);
        if(value is null || value.schema!=1 || value.module!=id)
            throw new InvalidDataException("模块或接口版本不兼容");
        if(value.state is not ("ok" or "idle" or "busy" or "warning" or "error") ||
           string.IsNullOrWhiteSpace(value.title) || string.IsNullOrWhiteSpace(value.primary) ||
           value.secondary==null || value.details==null || value.details.Length>256 ||
           value.details.Any(s=>s==null))
            throw new InvalidDataException("状态字段不完整");
        // Do not lose the module's original evidence if a newer extension is unsupported.
        return value.readiness?.Valid()==false ? value with {readiness=null} : value;
    }
}

// A future adapter may change just the optional object. Keep the base result usable.
internal sealed class OptionalReadiness : System.Text.Json.Serialization.JsonConverter<Readiness>
{
    public override Readiness? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options){
        using var value=JsonDocument.ParseValue(ref reader);
        try{return value.RootElement.Deserialize<Readiness>();}
        catch(JsonException){return null;}
    }
    public override void Write(Utf8JsonWriter writer,Readiness value,JsonSerializerOptions options)
        =>JsonSerializer.Serialize(writer,value);
}

// One pipe per module. No shared task queue, no inherited input from the console.
internal sealed class Reader(Definition def,string directory) : IDisposable
{
    Process? child;
    readonly object sync=new();
    bool closed;
    static async Task<string> ReadLine(Stream input,CancellationToken token)
    {
        using var line=new MemoryStream();
        var buffer=new byte[4096];
        while(true) {
            int size=await input.ReadAsync(buffer.AsMemory(),token);
            if(size==0)throw new IOException("检查进程已退出或未返回数据");
            int end=Array.IndexOf(buffer,(byte)10,0,size);
            line.Write(buffer,0,end<0?size:end);
            if(line.Length>65536)throw new InvalidDataException("检查结果超出 64 KiB");
            if(end>=0)return Encoding.UTF8.GetString(line.GetBuffer(),0,(int)line.Length).TrimEnd('\r');
        }
    }
    Process Start(bool extended)
    {
        lock(sync){
            ObjectDisposedException.ThrowIf(closed,this);
            if(child is {HasExited:false})return child;
            child?.Dispose();
            string exe=Path.Combine(directory,"HubProbe."+def.Id+".exe");
            if(!File.Exists(exe))throw new FileNotFoundException("未安装检查模块");
            var si=new ProcessStartInfo(exe){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=directory,
                RedirectStandardOutput=true,RedirectStandardInput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false)
            };
            if(def.Stream) si.ArgumentList.Add("--stream");
            else if(extended)si.ArgumentList.Add("--details");
            child=Process.Start(si)??throw new InvalidOperationException();
            _=Drain(child.StandardError.BaseStream);
            return child;
        }
    }
    static async Task Drain(Stream s){try{await s.CopyToAsync(Stream.Null,4096);}catch(Exception){}}
    void End(bool dispose=false){
        Process? finished;
        lock(sync){
            if(dispose)closed=true;
            finished=child;
            child=null;
        }
        if(finished==null)return;
        void Release(){
            using(finished)try{
                if(finished.HasExited)return;
                try{finished.StandardInput.Close();}catch(IOException){}
                if(!finished.WaitForExit(350))finished.Kill(entireProcessTree:true);
            }catch(Exception){}
        }
        if(SynchronizationContext.Current==null)Release();
        else _=Task.Run(Release);
    }
    public async Task<Result> Fetch(bool extended=false)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(def.Timeout));
        try{
            var proc=Start(extended);
            if(def.Stream){
                await proc.StandardInput.WriteLineAsync((extended?"details":"sample").AsMemory(),timeout.Token);
                await proc.StandardInput.FlushAsync(timeout.Token);
            }else proc.StandardInput.Close();
            var s=await ReadLine(proc.StandardOutput.BaseStream,timeout.Token).WaitAsync(timeout.Token);
            if(!def.Stream) {
                await proc.WaitForExitAsync(timeout.Token);
                if(proc.ExitCode!=0)throw new IOException("检查器异常退出 · "+proc.ExitCode);
            }
            var result=Result.Parse(def.Id,s);
            if(!def.Stream)End();
            return result;
        }
        catch {End();throw;}
    }
    public void Suspend(){End();}
    public void Dispose()=>End(true);
}

internal sealed class Slot(Definition def,string directory) : IDisposable
{
    readonly Reader reader=new(def,directory);
    public Definition Definition=>def;
    public Result? Last {get;private set;}
    public Func<string,Task<LoginStatus>>? VerifyLogin {get;init;}
    public string? Error {get;private set;}
    public bool Running {get;private set;}
    public long Due {get;private set;}
    public long Elapsed {get;private set;}
    public DateTime? Sampled {get;private set;}
    public DateTime? Checked {get;private set;}
    public Queue<string> History {get;}=new();
    int failures;
    string? previous;
    public bool Incompatible=>Last?.title=="待适配" || Error?.StartsWith("待适配")==true;
    public bool Paused {get;private set;}
    public void SetPaused(bool value){
        Paused=value;
        if(value)Suspend();
        else Due=0;
    }
    public bool Attention=>Error!=null || Last?.state=="warning";
    public async Task Update(bool extended=false)
    {
        if(Running)return;
        Running=true;
        var watch=Stopwatch.StartNew();
        try{
            var data=await Task.Run(()=>reader.Fetch(extended && !def.LoginCheck));
            if(extended && def.LoginCheck && VerifyLogin!=null && data.state!="error" && data.readiness!=null){
                LoginStatus result;
                try{result=def.Id=="Claude" && data.readiness.installation.state!="yes" ?
                    LoginStatus.Missing : await VerifyLogin(def.Id);}
                catch{result=LoginStatus.Unavailable;}
                data=data with {readiness=result.Merge(data.readiness,def.Id,DateTime.Now)};
            }
            if(data.state=="error")Error=data.primary;
            else {Last=data; Sampled=DateTime.Now; Error=null;}
        }catch(Exception e){
            Error=e switch{
                OperationCanceledException=>"超时 · "+def.Timeout+" 秒",
                FileNotFoundException=>"未安装检查模块",
                InvalidDataException=>"待适配 · "+e.Message,
                IOException=>e.Message,
                JsonException=>"待适配 · 无法识别模块输出",
                System.ComponentModel.Win32Exception w=>"无法启动 · Win32 "+w.NativeErrorCode,
                _=>"检查中断 · "+e.GetType().Name
            };
        }finally{
            Checked=DateTime.Now;
            Elapsed=watch.ElapsedMilliseconds;
            failures=Error==null?0:Math.Min(failures+1,4);
            Due=Environment.TickCount64+1000L*(Incompatible?300:extended?90:Math.Min(120,def.Interval*(1<<failures)));
            Running=false;
        }
        string change=Error??(Last!.title+"  "+Last.primary+(def.Id=="Comfy"?"  "+Last.secondary+"  "+string.Join("  ",Last.details.SkipLast(1)):""));
        if(Error==null && Last?.readiness is {} facts)
            change+="  ·  "+string.Join(" / ",facts.Lines().Select(line=>line.Split("  ·  ")[0]));
        if(previous!=change) {
            previous=change;
            History.Enqueue($"{Checked:HH:mm:ss}    {change}");
            if(History.Count>25) History.Dequeue();
        }
    }
    public object Export()=>new {id=def.Id,error=Error,stale=Error!=null && Last!=null,checkedAt=Checked,sampledAt=Sampled,elapsedMs=Elapsed,data=Last};
    public void Suspend(){if(!Running){reader.Suspend();Due=0;}}
    public void Dispose()=>reader.Dispose();
}
