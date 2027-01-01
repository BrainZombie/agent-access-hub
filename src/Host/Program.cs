using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class Program
{
    public static readonly string ModuleDir=Path.Combine(AppContext.BaseDirectory,"modules");
    [STAThread] static int Main(string[] args)
    {
        if (args.Length==0 && !Review.Elevated) return 5;
        Preferences.Load();
        if(args is ["--login-result",var agent,var nonce])
            return LoginProbe.Reply(agent,nonce).GetAwaiter().GetResult();
        if(args is ["--access" or "--recheck",var module]){
            var scope=Definition.All.FirstOrDefault(d=>d.Id.Equals(module,StringComparison.OrdinalIgnoreCase))?.Id;
            if(scope==null||!ReviewContract.Supports(scope))return 64;
            return Review.Command(scope,args[0]=="--recheck").GetAwaiter().GetResult();
        }
        if(args is ["--pane",var name,var parent,var handle])return PaneHost.Run(name,parent,handle);
        if(args is ["--json"] or ["--json",_] or ["--json",_,"--details"]){
            bool extended=args.Length==3;
            var defs=Definition.All.Where(d=>args.Length==1 || args[1].Equals(d.Id,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(defs.Length==0 || extended&&!defs[0].HasDetails)return 64;
            var states=defs.Select(d=>new Slot(d with {Stream=false},ModuleDir){VerifyLogin=LoginProbe.Check}).ToArray();
            try{
                Task.WhenAll(states.Select(s=>s.Update(extended))).GetAwaiter().GetResult();
                using var writer=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false));
                writer.WriteLine(JsonSerializer.Serialize(new {schema=1,modules=states.Select(s=>s.Export())}));
                return states.Any(s=>s.Error!=null)?2:0;
            } finally {foreach(var s in states)s.Dispose();}
        }
        if(args.Length!=0)return 64;
        using var singleton=new Mutex(true,@"Local\AgentAccessHub.Gui.2",out bool owner);
        if(!owner){Actions.Focus(Environment.ProcessPath!);return 0;}
        ApplicationConfiguration.Initialize();
        Application.Run(new Dashboard());
        return 0;
    }
}
internal static class Actions
{
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr h,int cmd);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
    public static bool Focus(string file)
    {
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))using(p){
            try{
                if(p.Id==Environment.ProcessId || p.MainWindowHandle==IntPtr.Zero ||
                   !file.Equals(p.MainModule?.FileName,StringComparison.OrdinalIgnoreCase))continue;
                if(IsIconic(p.MainWindowHandle))ShowWindowAsync(p.MainWindowHandle,9);
                SetForegroundWindow(p.MainWindowHandle);
                return true;
            }catch(Exception){}
        }
        return false;
    }
}
