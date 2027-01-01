using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

// Manual only. The dashboard sends one acknowledgement, receives one status byte.
// The desktop helper chooses the executable and arguments, never the caller.
internal static class LoginProbe
{
    const string Prefix="AgentAccessHub.Login.";
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);

    static bool SameDesktopAccount(Process peer)
    {
        using var self=Process.GetCurrentProcess();
        if(peer.SessionId!=self.SessionId || !OpenProcessToken(peer.SafeHandle,8,out var token))return false;
        using(token)
        using(var other=new WindowsIdentity(token.DangerousGetHandle()))
        using(var current=WindowsIdentity.GetCurrent())
            return current.User!=null && current.User==other.User;
    }

    static bool DefaultScope(string id) => (id=="Claude" ?
        new[]{"AGENTHUB_CLAUDE_HOME","AGENTHUB_CLAUDE_BIN","CLAUDE_CONFIG_DIR"} :
        new[]{"CODEX_HOME"}).All(key=>string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)) ||
            (key=="CODEX_HOME" && string.Equals(Environment.GetEnvironmentVariable(key)?.TrimEnd('\\'),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"),StringComparison.OrdinalIgnoreCase)));
    internal static Task<LoginStatus> Check(string id)=>Task.Run(async ()=>{
        if(id is not ("Claude" or "ChatGPT"))return LoginStatus.Unavailable;
        if(!DefaultScope(id))return LoginStatus.Custom;
        if(!Review.Elevated)return await Local(id);
        string nonce=Guid.NewGuid().ToString("N");
        var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start=new Thread(()=>{
            try{
                string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
                dynamic windows=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
                object location=0,folder=null!;
                int hwnd=0;
                dynamic desktop=windows.FindWindowSW(ref location,ref folder,8,out hwnd,1);
                if(hwnd==0 || GetWindowThreadProcessId((IntPtr)hwnd,out int desktopPid)==0)throw new InvalidOperationException();
                using var explorer=Process.GetProcessById(desktopPid);
                if(!SameDesktopAccount(explorer))throw new UnauthorizedAccessException();
                desktop.Document.Application.ShellExecute(Path.Combine(root,"AgentAccessHub.exe"),
                    "--login-result "+id+" "+nonce,root,"open",0);
                started.TrySetResult(true);
            }catch{started.TrySetResult(false);}
        }){IsBackground=true};
        start.SetApartmentState(ApartmentState.STA);
        start.Start();
        if(!await started.Task.WaitAsync(TimeSpan.FromSeconds(4)))return LoginStatus.Unavailable;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(13));
        // The elevated token's default owner may be Administrators. Compare actual user
        // SIDs instead of the client-side CurrentUserOnly owner comparison.
        using var pipe=new NamedPipeClientStream(".",Prefix+nonce,PipeDirection.InOut,
            PipeOptions.Asynchronous,TokenImpersonationLevel.Anonymous);
        await pipe.ConnectAsync(4500,timeout.Token);
        if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out int pid))return LoginStatus.Unavailable;
        using var child=Process.GetProcessById(pid);
        if(!SameDesktopAccount(child) || !string.Equals(child.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))
            return LoginStatus.Unavailable;
        await pipe.WriteAsync(new byte[]{1},timeout.Token);
        var reply=new byte[1];
        await pipe.ReadExactlyAsync(reply,timeout.Token);
        return Enum.IsDefined((LoginStatus)reply[0])?(LoginStatus)reply[0]:LoginStatus.Unavailable;
    });

    internal static async Task<int> Reply(string id,string nonce)
    {
        if(Review.Elevated || id is not ("Claude" or "ChatGPT") || !Guid.TryParseExact(nonce,"N",out _))return 64;
        try{
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var pipe=new NamedPipeServerStream(Prefix+nonce,PipeDirection.InOut,1,
                PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(deadline.Token);
            var ack=new byte[1];
            await pipe.ReadExactlyAsync(ack,deadline.Token);
            if(ack[0]!=1)return 2;
            var state=DefaultScope(id)?await Local(id):LoginStatus.Custom;
            await pipe.WriteAsync(new byte[]{(byte)state});
            return 0;
        }catch{return 2;}
    }

    static async Task<LoginStatus> Local(string id)
    {
        if(Review.Elevated)return LoginStatus.Unavailable;
        bool claude=id=="Claude";
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string modules=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"npm","node_modules");
        string[] files=claude
            ? [Path.Combine(profile,".local","bin","claude.exe"),Path.Combine(modules,@"@anthropic-ai\claude-code\bin\claude.exe")]
            : [Path.Combine(profile,".local","bin","codex.exe"),Path.Combine(modules,@"@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe")];
        foreach(var file in files){
            if(file.Length<3 || file[1]!=':' || new DriveInfo(file[..3]).DriveType!=DriveType.Fixed)continue;
            try{
                var path=file[..3];
                foreach(var part in file[3..].Split('\\')){
                    path=Path.Combine(path,part);
                    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return LoginStatus.Untrusted;
                }
            }catch(FileNotFoundException){continue;}
             catch(DirectoryNotFoundException){continue;}
             catch{return LoginStatus.Untrusted;}
            using var locked=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            try{
                if(AdminLauncher.PackageLocator.VerifiedSigner(file)!=(claude?"Anthropic, PBC":"OpenAI OpCo, LLC"))
                    return LoginStatus.Untrusted;
            }catch{return LoginStatus.Untrusted;}
            var info=new ProcessStartInfo(file){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            info.Environment["DISABLE_AUTOUPDATER"]="1";
            info.Environment["DISABLE_TELEMETRY"]="1";
            info.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"]="1";
            foreach(var arg in claude?new[]{"auth","status","--json"}:new[]{"login","status"})info.ArgumentList.Add(arg);
            using var child=Process.Start(info)??throw new IOException();
            child.StandardInput.Close();
            try{
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(7));
                var stdout=Bounded(child.StandardOutput,limit.Token);
                var stderr=Bounded(child.StandardError,limit.Token);
                await Task.WhenAll(stdout,stderr,child.WaitForExitAsync(limit.Token)).WaitAsync(limit.Token);
                return LoginEvidence.Parse(id,child.ExitCode,await stdout,await stderr);
            }finally{if(!child.HasExited)child.Kill(false);}
        }
        return LoginStatus.Missing;
    }

    static async Task<string> Bounded(StreamReader reader,CancellationToken token)
    {
        char[] data=new char[8192];
        int n=await reader.ReadBlockAsync(data.AsMemory(),token);
        if(n==data.Length)throw new InvalidDataException();
        return new string(data,0,n);
    }
}
