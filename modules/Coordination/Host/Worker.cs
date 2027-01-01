using System.Diagnostics;
using System.Threading.Channels;
using System.Text.Json;
using StrataOps.Core;

namespace AIHub.Coordination;

internal sealed record Report(int Busy, bool Loaded, bool Sealed);
internal sealed class Worker
{
    readonly Process child;
    readonly long started;
    readonly string model;
    readonly Channel<JsonElement> replies = Channel.CreateBounded<JsonElement>(4);
    readonly object writer = new();
    readonly Func<string,int,bool> check;
    internal readonly string Kind;
    internal readonly int Port;
    internal int Pid => child.Id;
    internal Report Last { get; private set; } = new(-1,false,true);
    internal bool Exited => child.HasExited;
    internal bool Broken {get; private set;}
    internal Worker(string kind, int port, string python, string work, string expectedModel, object init,
        Func<string,int,bool> checkAdmission)
    {
        Kind=kind; Port=port; model=expectedModel;
        check=checkAdmission;
        var info=StartInfo(python,work);
        info.ArgumentList.Add("-B");info.ArgumentList.Add("-I");
        info.ArgumentList.Add(Path.Combine(Program.Root,"runtime","hub_worker.py"));
        info.Environment["TEMP"]=info.Environment["TMP"]=work;
        info.Environment["PYTHONNOUSERSITE"]="1";
        foreach(string key in new[]{"PYTHONHOME","PYTHONPATH","PYTHONSTARTUP","PYTHONINSPECT"}) info.Environment.Remove(key);
        child=Process.Start(info) ?? throw new IOException();
        started=child.StartTime.ToFileTimeUtc();
        _=child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        _=Task.Run(Pump);
        Send(init);
    }

    internal static ProcessStartInfo StartInfo(string file,string cwd) => new(file) {
        UseShellExecute=false,CreateNoWindow=true, WorkingDirectory=cwd,
        RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
        StandardInputEncoding=Program.Utf8, StandardOutputEncoding=Program.Utf8
    };

    void Send(object cmd)
    {
        lock(writer) { child.StandardInput.WriteLine(Program.Encode(cmd)); child.StandardInput.Flush(); }
    }

    async Task Pump()
    {
        try {
            while(await child.StandardOutput.ReadLineAsync() is string line && line.Length<4096) {
                using var doc=JsonDocument.Parse(line);
                var msg=doc.RootElement;
                if(msg.TryGetProperty("check",out var id)){
                    int ticket=id.GetInt32();
                    bool ok=false;
                    try { ok=check(Kind,msg.GetProperty("reserveMiB").GetInt32()); } catch(Exception) { }
                    Send(new{op="permit",ticket,ok});
                } else await replies.Writer.WriteAsync(msg.Clone());
            }
        } catch(Exception) { }
        finally { replies.Writer.TryComplete(); }
    }

    internal void Verify()
    {
        if(Broken || child.HasExited || child.StartTime.ToFileTimeUtc()!=started ||
            Win32SystemOps.Instance.GetPortOwnerPid(Port)!=Pid)
            throw new InvalidOperationException(Kind+" 的端口、创建时间或管道身份失效。");
    }

    internal Report Command(string op, int seconds=15)
    {
        if (op!="boot") { Verify(); Send(new {op}); }
        JsonElement data;
        try {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            data=replies.Reader.ReadAsync(deadline.Token).AsTask().GetAwaiter().GetResult();
        }catch(Exception) {
            Broken=true;
            throw new InvalidOperationException(Kind+" "+op+" 回执超时或管道已断开，禁止继续交接。");
        }
        if(!data.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True)
            throw new InvalidOperationException(Kind+" "+op+" 已拒绝。请检查版本、依赖或未完成任务。");
        if(op=="shutdown"){
            if(!data.GetProperty("closed").GetBoolean()||!child.WaitForExit(15000))
                throw new InvalidOperationException(Kind+" 尚未有序退出。");
            return Last;
        }
        Verify();
        if(data.GetProperty("pid").GetInt32()!=Pid || data.GetProperty("model").GetString()!=model)
            throw new InvalidOperationException(Kind+" 的返回身份不符。");
        var sample=new Report(data.GetProperty("busy").GetInt32(),data.GetProperty("loaded").GetBoolean(),data.GetProperty("sealed").GetBoolean());
        if(sample.Busy<0) throw new InvalidOperationException("任务计数异常。");
        Last=sample; return sample;
    }

    internal void Disconnect()
    {
        lock(writer) { try{child.StandardInput.Close();}catch(Exception){} }
    }
}
