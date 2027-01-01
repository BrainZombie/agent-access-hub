using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AdminLauncher;
using Link = AdminLauncher.ReadOnlyCheck.Link;

namespace AIHub;

static class ChatGPTView
{
    public static Func<string, Task<string>> Recheck => null;
}

static class Checks
{
    static int passed;
    static void Require(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        passed++;
    }

    static void Rules()
    {
        const string image = @"X:\Example\app\ChatGPT.exe";
        const string cli = @"X:\Example\bin\codex.exe";
        ProcessInspector.Entry Row(int pid,int parent,string path,string command) =>
            new() { Id=pid, Parent=parent, Image=path, Name=Path.GetFileName(path), Created=pid*10L, Command=command };
        var rows = new[] {
            Row(10, 1, image, "ChatGPT.exe --do-not-de-elevate"),
            Row(11, 10, cli, "codex.exe app-server"),
            Row(12, 10, cli, "codex.exe exec-server"),
            Row(20, 2, image, "ChatGPT.exe"),
            Row(21, 20, cli, "codex.exe app-server"),
            Row(22, 21, cli, "codex.exe exec-server"),
            Row(30, 3, @"X:\Example\orca.exe", "orca.exe"),
            Row(31, 30, cli, "codex.exe app-server"),
            Row(32, 31, cli, "codex.exe exec-server"),
            Row(33, 30, cli, "codex.exe exec"),
        };
        ReadOnlyCheck.Summary Read()
        {
            var snap=ProcessInspector.InspectAll(image,rows.Reverse().ToList(), row=>{
                row.Identity=DesktopIdentity.Verified;
                return row.Id<20 ? ProcessInspector.Token.Elevated : ProcessInspector.Token.Standard;
            });
            return JsonSerializer.Deserialize<ReadOnlyCheck.Summary>(JsonSerializer.Serialize(
                ReadOnlyCheck.Describe(new Result(Status.Standard,snap),UacSetting.Unknown,true)));
        }
        var report=Read();
        var all=report.Links;
        var roots=all.Where(r=>r.Role=="desktop").ToArray();
        var target=roots.Single(l=>l.Pid==20);
        var keeper=roots.Single(l=>l.Pid==10);
        var wpn=new InstanceChecks.Origin("Service",true,"",true);
        bool Source(Link r,InstanceChecks.Origin o,bool visible=false)=>InstanceChecks.SourceBlock(r,o,visible)=="";
        bool Pair(int id,Link[] links)=>InstanceChecks.PairBlock(roots,links,true,id)=="";
        Require(report.State=="warning" && report.Complete && all.Length==6 && all.All(l=>l.Pid<30),"Orca subtree isolation");
        Require(Pair(20,all) && Source(target,wpn),"verified pair");
        Require(!Pair(10,all) && !Source(keeper,wpn),"admin");
        Require(!Pair(31,all) && !Pair(33,all),"independent Codex CLI");
        Require(!Source(all.Single(l=>l.Pid==21),wpn),"backend");
        Require(!Source(target,new("orca.exe",false,"",true)),"Orca desktop plus coincidental toast");
        Require(!Source(target,new("unknown",false,"")),"unknown origin");
        Require(!Source(target,new("Service",true,"")),"unconfirmed event");
        Require(!Source(target,wpn,true),"visible window");
        Require(InstanceChecks.PairBlock([target],all,true,20)!="","sole root");
        Require(InstanceChecks.PairBlock([target,keeper,target],all,true,20)!="","third root");
        Require(InstanceChecks.PairBlock(roots,all,false,20)!="","partial inventory");
        Require(!Pair(20,all.Where(l=>l.Pid!=22).ToArray()),"missing exec-server");
        Require(!Pair(20,[..all,new Link{DesktopPid=20,Pid=23,Role="pwsh",Born=230,Elevated=false}]),"active shell");
        Require(!Pair(20,[..all,target]),"duplicate identity");
        var copy=Read().Links;
        Require(InstanceGuard.SameTarget(all,copy.Reverse().ToArray()),"stable reordered");
        copy[0].Born++;
        Require(!InstanceGuard.SameTarget(all,copy),"PID reuse");
        Require(InstanceChecks.SameBirth(1009,1000) && !InstanceChecks.SameBirth(1010,1000),"FILETIME precision");
        target.Elevated=null;
        Require(!Pair(20,all) && !Source(target,wpn),"hidden token");
        target.Elevated=false;
        target.PackageVerified=false;
        Require(!Pair(20,all) && !Source(target,wpn),"unverified MSIX");
        rows[3].Command="ChatGPT.exe --single-argument example";
        var protocol=Read().Links.Single(l=>l.Pid==20);
        Require(!Source(protocol,wpn),"protocol activation");
        var why=InstanceChecks.SourceBlock(protocol,wpn,true);
        Require(why.Contains("可见窗口") && why.Contains("参数"),"explain independent safeguards");
        Require(InstanceGuard.CanFinish(true,true,true,true,true,1000),"second step eligible");
        for(int bit=0;bit<5;bit++)
            Require(!InstanceGuard.CanFinish(bit!=0,bit!=1,bit!=2,bit!=3,bit!=4,0),"second step guard "+bit);
        Require(!InstanceGuard.CanFinish(true,true,true,true,true,120000),"expired");
        var forged=new InstanceRow(20,200,"","","","",[],true,true);
        foreach(bool force in new[]{false,true}){
            bool rejected=false;
            try { new InstanceGuard().CloseAsync(forged,force).GetAwaiter().GetResult(); }
            catch(InvalidOperationException){ rejected=true; }
            Require(rejected,"no live offer");
        }
    }

    static void Native()
    {
        var dir=Directory.CreateTempSubdirectory("hub-checks-");
        var sessions=dir.CreateSubdirectory("sessions");
        var path=Path.Combine(sessions.FullName,"rollout-fixture.jsonl");
        try {
            bool missing=false;
            try { SessionLocks.Owners(dir.FullName); }
            catch(InvalidOperationException) { missing=true; }
            Require(missing,"no rollout evidence");
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.ReadWrite);
            Require(SessionLocks.Owners(dir.FullName).Contains(Environment.ProcessId),"own session lock");
        } finally {
            File.Delete(path);
            sessions.Delete();
            dir.Delete();
        }
        // Own, hidden, auto-expiring test form. No caller-supplied PID, executable or application name.
        var start=new ProcessStartInfo(Environment.ProcessPath){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
        };
        if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--fixture");
        using var form=Process.Start(start);
        Require(form.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult()=="ready" &&
                !form.HasExited && !InstanceChecks.Visible(form.Id),"hidden fixture ready");
        bool accepted=InstanceChecks.RequestExit(form.Id);
        bool exited=form.WaitForExit(5000);
        Require(accepted && exited && form.ExitCode==0,$"graceful fixture exit (accepted={accepted}, exited={exited})");
    }

    sealed class FixtureWindow : Form
    {
        public bool ReceivedClose;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x10) {
                ReceivedClose=true;
                Application.ExitThread();
                return;
            }
            base.WndProc(ref m);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--fixture"]){
            using var form=new FixtureWindow();
            using var timer=new System.Windows.Forms.Timer{Interval=15000};
            timer.Tick+=(_,_)=>Application.ExitThread();
            timer.Start();
            _=form.Handle;
            Console.WriteLine("ready");
            Application.Run();
            return form.ReceivedClose?0:1;
        }
        Require(DesktopCommands.Argument(DesktopAction.Admin) == "--launch-admin" &&
                DesktopCommands.Argument(DesktopAction.Standard) == "--launch-standard" &&
                DesktopCommands.Argument(DesktopAction.Direct) == "--direct", "distinct launch modes");
        foreach (var action in new[] { DesktopAction.Admin, DesktopAction.Standard })
        {
            int expected = action == DesktopAction.Standard ? 18 : 0;
            Require(DesktopCommands.Explain(action, expected).Success, "matching token");
            Require(!DesktopCommands.Explain(action, 18 - expected).Success, "opposite token rejected");
            Require(!DesktopCommands.Explain(action, 17).Success &&
                    DesktopCommands.Explain(action, 17).Text.Contains("未重复启动"), "existing desktop");
            Require(!DesktopCommands.Explain(action, 20).Success, "unverified shell");
        }
        Rules();
        if(args is ["--native"])Native();
        Console.WriteLine($"Instance management checks passed: {passed}");
        return 0;
    }
}
