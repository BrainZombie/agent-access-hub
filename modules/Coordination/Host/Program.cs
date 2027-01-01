using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Security.Principal;
using StrataOps.Core;

namespace AIHub.Coordination;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Root => AppContext.BaseDirectory;
    internal static readonly string Pipe = "AgentAccessHub.Coord.1." + Process.GetCurrentProcess().SessionId
        + "." + WindowsIdentity.GetCurrent().User!.Value;
    internal static readonly UTF8Encoding Utf8 = new(false);
    internal static string Encode(object data) => JsonSerializer.Serialize(data, Json);
    internal static string? Ask(string cmd, int ms = 700)
    {
        using var conn = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try { conn.Connect(ms); }
        catch (TimeoutException) { return null; }
        using var io = new StreamWriter(conn, Utf8, leaveOpen:true) { AutoFlush=true };
        using var reader = new StreamReader(conn, Utf8, leaveOpen:true);
        io.WriteLine(cmd);
        return reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult()
            ?? throw new IOException();
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args is ["--serve", var profile, var mib, var generation, var strataMib] && ValidId(generation) &&
                int.TryParse(mib, out var mb) && mb is >0 and <=1000000 &&
                int.TryParse(strataMib,out var smb) && smb is >=0 and <=1000000)
                return new Pair(profile, mb, generation, smb==0?null:smb).Serve();
            try { Console.OutputEncoding=Utf8; } catch (IOException) { }
            if (args is ["profiles"]) { Console.WriteLine(Encode(new { profiles=ResourcePlanner.Profiles() })); return 0; }
            if (args is ["plan","strata" or "comfy"] or ["plan","strata" or "comfy",_] or ["plan","strata",_,_])
            {
                int? minimum=null;
                if(args.Length==4||args[1]=="comfy"&&args.Length==3) {
                    if(!int.TryParse(args[^1],out int value)||value is <=0 or >1000000)
                        return Error("请指定正整数显存预算（MiB）。");
                    minimum=value;
                }
                var report=ResourcePlanner.Observe(args[1],args[1]=="strata"?args.ElementAtOrDefault(2):null,vramMiB:minimum);
                if(LaunchGuard.DedicatedPairActive()){
                    const string why="专用协作正在运行，请在资源调度页查看专用入口。";
                    report=report with {Decision="wait",Summary=why,Reasons=[why,..report.Reasons],Details=[why,..report.Details]};
                }
                Console.WriteLine(Encode(report)); return 0;
            }
            if (args.Length is 2 or 3 or 4 && args[0] == "start")
            {
                if (!ResourcePlanner.Profiles().Contains(args[1], StringComparer.OrdinalIgnoreCase))
                    return Error("请选择有效的本地 Strata 档位。");
                if (!int.TryParse(args.ElementAtOrDefault(2) ?? "5120",out int vram) || vram<=0 || vram>1000000)
                    return Error("请指定正整数显存预算（MiB）。");
                int minimum=0;
                if(args.Length==4&&(!int.TryParse(args[3],out minimum)||minimum is <=0 or >1000000))
                    return Error("请指定正整数 Strata 显存预算（MiB）。");
                string? existing = Ask("status",150);
                if (existing != null) return Error("已有专用实例，未另行创建。请刷新状态。");
                string id=Guid.NewGuid().ToString("N")[..12];
                string target=Path.Combine(Root,"HubCoord.exe");
                int pid=Win32SystemOps.Instance.LaunchDetachedProcess(new DetachedLaunchRequest{
                    FileName=target, WorkingDirectory=Root, NullStandardHandles=true,
                    Arguments="--serve "+Win32SystemOps.QuoteArgument(args[1])+" "+vram+" "+id+" "+minimum
                });
                for (int i=0;i<16;i++)
                {
                    if (Ask("status",250) is string started) {
                        var reply=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(started)!;
                        if(reply["generation"].GetString()!=id)return Error("另一个入口已先启动，未接管。");
                        reply["created"]=JsonSerializer.SerializeToElement(true);
                        Console.WriteLine(Encode(reply));return 0;
                    }
                    if (!Win32SystemOps.Instance.IsProcessAlive(pid)) break;
                }
                return Error("协调器未启动。请核对服务占用、运行时及启动权限。");
            }
            if (args is ["status" or "release" or "restore" or "cancel" or "pause" or "resume" or "pin" or "unpin" or "shutdown"]
                or ["use", "strata" or "comfy"])
            {
                string? expected=Environment.GetEnvironmentVariable("AGENTHUB_EXPECT_GENERATION");
                if(expected!=null&&!ValidId(expected))return Error("实例批次无效。");
                string? reply=Ask((expected==null?"":"@"+expected+" ")+string.Join(' ',args),350);
                if (reply==null) return Error("专用协作未启用。常规实例保持观察与启动保护。",args[0]=="status"?0:2);
                Console.WriteLine(reply);
                using var doc=JsonDocument.Parse(reply);
                return doc.RootElement.GetProperty("ok").GetBoolean()?0:3;
            }
            return Error("profiles | plan strata [profile [StrataMiB]] | plan comfy [ComfyMiB] | start <profile> [ComfyMiB [StrataMiB]] | status | use strata|comfy | release | restore | pin | unpin | cancel | pause | resume | shutdown",64);
        }
        catch (Exception e) { return Error("协调器不可用，未确认结果。"+e.GetType().Name); }
    }

    static bool ValidId(string id)=>id.Length==12 && id.All(char.IsAsciiHexDigit);
    static int Error(string message,int rc=2)
    {
        Console.WriteLine(Encode(new{online=false,ok=rc==0,message}));return rc;
    }
}
