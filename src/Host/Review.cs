using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

internal static class Review
{
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    public static bool Elevated {
        get {
            using var identity=WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
    public static readonly string ActionName=Elevated?"管理员复查":"提权复查";
    public static string Observer=>Elevated?"管理员":"普通权限";
    static FileStream Verify(string path){
        if(path.StartsWith(@"\\",StringComparison.Ordinal)||new DriveInfo(path[..3]).DriveType is not
            (DriveType.Fixed or DriveType.Removable or DriveType.Ram))throw new InvalidDataException("请在本地磁盘复查。");
        for(FileSystemInfo? f=new FileInfo(path);f!=null;f=f is FileInfo file?file.Directory:((DirectoryInfo)f).Parent)
            if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("检查器缺失或路径含链接。请重新解压。");
        if(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!).Any(p=>!p.Equals(path,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("复查目录含额外文件，请重新解压到空目录。");
        var held=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(held),Convert.FromHexString(ReviewDigest.Value)))
                throw new InvalidDataException("复查程序校验失败，已阻止启动。请重新解压完整包。");
            return held;
        }catch{held.Dispose();throw;}
    }
    static Exception Failed(int code)=>new InvalidOperationException(code switch{
        5=>"无法核对同一桌面账户与面板身份。请使用相同 Windows 账户。",
        6=>"Windows 没有提供管理员令牌，原检查结果仍保留。",
        124=>"只读复查超时，未更改目标。",
        _=>"未取得可用证据，检查器退出码 "+code+"。请检查 WMI 与模块版本。"
    });
    public static Task<string> Fetch(string scope,string workspace="",bool admin=true)
        =>Task.Run(async()=>{
            try{return await Run(scope,workspace,admin);}
            catch(Win32Exception e) when(e.NativeErrorCode==1223){throw new OperationCanceledException("已取消 Windows 提权请求，原状态保留。");}
            catch(OperationCanceledException){throw new TimeoutException("本次复查超时，原状态保留。");}
            catch(Win32Exception e){throw new InvalidOperationException("Windows 拒绝或无法启动复查 · "+e.NativeErrorCode);}
            catch(UnauthorizedAccessException){throw new InvalidOperationException("复查通信或程序文件不可访问。请核对桌面账户与目录权限。");}
            catch(IOException){throw new InvalidOperationException("复查程序或返回通道不可用。请使用同一账户，核对文件和版本。");}
        });
    static async Task<string> Run(string scope,string workspace,bool admin){
        if(!ReviewContract.Supports(scope))throw new ArgumentException("此模块不允许提权复查。");
        var exe=Path.Combine(AppContext.BaseDirectory,"tools","Review","HubReview.exe");
        using var file=Verify(exe);
        var options=ReviewContract.Keys.Select(k=>k=="AGENTHUB_WORKSPACE"&&!string.IsNullOrWhiteSpace(workspace)
            ?workspace:Environment.GetEnvironmentVariable(k)).ToArray();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(options);
        if(bytes.Length>65536)throw new InvalidDataException("本地路径设置过长。");
        string nonce=Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream(ReviewContract.Prefix+nonce,PipeDirection.InOut,1,
            PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
        bool raise=admin&&!Elevated;
        var info=new ProcessStartInfo(exe){
            WorkingDirectory=Environment.SystemDirectory,UseShellExecute=raise,CreateNoWindow=true,
            Arguments=$"{nonce} {Environment.ProcessId} {scope} {(admin?"admin":"current")}"};
        if(raise)info.Verb="runas";
        using var proc=Process.Start(info)??throw new InvalidOperationException("检查器未启动。");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(23));
        var token=deadline.Token;
        var connected=pipe.WaitForConnectionAsync(token);
        var exited=proc.WaitForExitAsync(token);
        if(await Task.WhenAny(connected,exited)==exited&&!connected.IsCompleted){
            await exited;
            throw Failed(proc.ExitCode);
        }
        await connected;
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out int pid)||pid!=proc.Id)
            throw new InvalidDataException("拒绝接收来源不明的检查结果。");
        byte[] data;
        try {
            await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length),token);
            await pipe.WriteAsync(bytes,token);
            var length=new byte[4];
            await pipe.ReadExactlyAsync(length,token);
            int n=BitConverter.ToInt32(length);
            if(n is <2 or >ReviewContract.Limit)throw new InvalidDataException("检查结果超出限制。");
            data=new byte[n];
            await pipe.ReadExactlyAsync(data,token);
        }catch(IOException){await exited;throw Failed(proc.ExitCode);}
        await exited;
        if(proc.ExitCode!=0)throw Failed(proc.ExitCode);
        using var doc=JsonDocument.Parse(data);
        var root=doc.RootElement;
        bool chat=scope=="ChatGPT";
        if((!chat&&(root.GetProperty("Schema").GetInt32()!=1||root.GetProperty("Scope").GetString()!=scope))||
            root.GetProperty(chat?"Elevated":"ObserverElevated").GetBoolean()!=(admin||Elevated))
            throw new InvalidDataException("检查范围或实际令牌不符，结果已丢弃。");
        return Encoding.UTF8.GetString(data);
    }
    public static async Task<int> Command(string scope,bool request){
        using var writer=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false));
        bool before=Elevated;
        JsonElement? baseline=null,review=null;
        string? error=null;
        try{
            baseline=JsonSerializer.Deserialize<JsonElement>(await Fetch(scope,"",false));
            if(request)review=JsonSerializer.Deserialize<JsonElement>(await Fetch(scope));
        }catch(Exception ex){error=ex.Message;}
        writer.WriteLine(JsonSerializer.Serialize(new {schema=1,module=scope,observerBefore=before,observerAfter=Elevated,baseline,review,error}));
        return error==null?0:2;
    }
}
