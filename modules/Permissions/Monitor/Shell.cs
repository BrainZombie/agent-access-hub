using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace AgentPermissions {
    // Fast samples contain no argument strings. Keep only verified agent descendants in memory.
    internal sealed class Shell : IDisposable {
        readonly object sync=new object();
        readonly List<string> events=new List<string>();
        Dictionary<int,string> known=new Dictionary<int,string>();
        System.Threading.Timer timer;
        volatile string mode="单次快照";
        public static string Kind(string name){
            switch(name.ToLowerInvariant()){
                case "pwsh.exe": case "powershell.exe":case "cmd.exe":case "bash.exe":case "sh.exe":
                case "git-bash.exe":case "wsl.exe":case "zsh.exe":case "nu.exe":case "python.exe":
                case "python3.exe":case "node.exe":case "bun.exe":case "deno.exe":case "ruby.exe":
                    return Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
                default:return null;
            }
        }
        public static string Mode(string name,string[] a){
            var k=Kind(name);
            bool ps=k=="pwsh"||k=="powershell";
            for(int i=1;i<a.Length;i++){
                string v=a[i];
                if(k=="cmd" && (v=="/c"||v=="/k"))return v;
                if(ps && (v=="-file"||v=="-f"))return "脚本";
                if(ps && (v=="-encodedcommand"||v=="-enc"))return "编码命令";
                if(v=="-c"||v=="-lc"||v=="-command"||v=="-e"||v=="--eval")return "命令";
                if(v=="-m")return "模块";
                if(v.EndsWith(".js")||v.EndsWith(".mjs")||v.EndsWith(".py")||v.EndsWith(".ps1"))return "脚本";
                if(!v.StartsWith("-")&&!v.StartsWith("/"))break;
            }
            return "方式未确认";
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Snapshot {
            public uint Size,Usage,Pid;
            public UIntPtr Heap;
            public uint Module,Threads,Parent;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Exe;
        }
        [DllImport("kernel32",SetLastError=true)]static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
        [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern bool Process32First(IntPtr snapshot,ref Snapshot p);
        [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern bool Process32Next(IntPtr snapshot,ref Snapshot p);
        [DllImport("kernel32")]static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32")]static extern IntPtr OpenProcess(uint access,bool inherit,int id);
        [DllImport("kernel32")]static extern bool GetProcessTimes(IntPtr proc,out long born,out long end,out long kernel,out long user);
        static long Birth(int pid){
            var proc=OpenProcess(0x1000,false,pid);
            if(proc==IntPtr.Zero)return 0;
            try{
                long born,end,kernel,user;
                return GetProcessTimes(proc,out born,out end,out kernel,out user)&&end==0?born:0;
            }finally{CloseHandle(proc);}
        }
        int pending;
        void Tick(object unused){
            if(System.Threading.Interlocked.Exchange(ref pending,1)==1)return;
            try{
                var snap=CreateToolhelp32Snapshot(2,0);
                if(snap==new IntPtr(-1)){mode="仅全量快照 · Win32 "+Marshal.GetLastWin32Error();return;}
                try{
                    var p=new Snapshot{Size=(uint)Marshal.SizeOf(typeof(Snapshot))};
                    if(!Process32First(snap,ref p)){mode="仅全量快照 · 无法列举";return;}
                    var candidates=new Dictionary<int,Snapshot>();
                    do{if(Kind(p.Exe)!=null)candidates[(int)p.Pid]=p;}while(Process32Next(snap,ref p));
                    lock(sync){
                        mode="0.5 秒快照";
                        // Examine only shell children of a known, still-live parent. PID reuse is checked via birth time.
                        for(int pass=0;pass<3;pass++){
                            bool added=false;
                            foreach(var item in candidates){
                                int pid=item.Key,parent=(int)item.Value.Parent;
                                string who;
                                if(!known.TryGetValue(parent,out who) || known.Count>512)continue;
                                try{
                                    {
                                        long created=Birth(pid);
                                        if(created==0)continue;
                                        string prior;
                                        if(known.TryGetValue(pid,out prior)&&prior.EndsWith("|"+created))continue;
                                        long born=Birth(parent);
                                        if(born==0||born>created||!who.EndsWith("|"+born))continue;
                                        string kind=Kind(item.Value.Exe);
                                        if(Birth(pid)!=created)continue;
                                        string label=who.Substring(0,who.LastIndexOf('|'));
                                        known[pid]=kind+"|"+created; added=true;
                                        if(created<started)continue;
                                        string line=DateTime.FromFileTimeUtc(created).ToLocalTime().ToString("HH:mm:ss")+"   "+label+" #"+parent+" → "+kind+" #"+pid;
                                        if(!events.Contains(line))events.Insert(0,line);
                                        if(events.Count>24)events.RemoveAt(24);
                                    }
                                }catch(Exception){}
                            }
                            if(!added)break;
                        }
                    }
                }finally{CloseHandle(snap);}
            }catch(Exception){mode="仅全量快照 · 采样异常";}
            finally{System.Threading.Interlocked.Exchange(ref pending,0);}
        }
        readonly long started=DateTime.UtcNow.ToFileTimeUtc();
        public void Dispose(){if(timer!=null)timer.Dispose();}
        public void Seed(IEnumerable<Row> rows){
            var fresh=new Dictionary<int,string>();
            foreach(var row in rows){
                if(row.Role.StartsWith("CUA Guard")||row.State=="unknown")continue;
                try{
                    long birth=Birth(row.Pid);
                    if(birth!=0 && Math.Abs(birth-row.Started)<=10000)fresh[row.Pid]=row.Role+"|"+birth;
                }catch(Exception){}
            }
            lock(sync)known=fresh;
            if(timer==null){Tick(null);timer=new System.Threading.Timer(Tick,null,500,500);}
        }
        public static int Main(string[] args){
            bool stream=args.Length==1 && args[0]=="--stream";
            var utf=new UTF8Encoding(false);
            using(var log=new Shell())
            using(var output=new StreamWriter(Console.OpenStandardOutput(),utf){AutoFlush=true}){
                var json=new JavaScriptSerializer();
                while(true){
                    if(stream){
                        string request=Console.ReadLine();
                        if(request!="sample" && request!="details")break;
                    }
                    try{
                        var report=Inventory.ShellSnapshot();
                        if(stream)log.Seed(report.Processes);
                        var shells=report.Processes.Where(r=>r.ShellKind!=null).ToArray();
                        var lines=new List<string>();
                        string[] history;
                        lock(log.sync)history=log.events.ToArray();
                        lines.Add("近期启动记录 · "+log.mode+" · 最多 24 条");
                        lines.AddRange(history);
                        if(history.Length==0)lines.Add("暂未捕获启动事件。已结束的进程不会补记。");
                        lines.Add("");lines.Add("当前执行链 · 仅列已识别宿主的后代");
                        int budget=60000,shown=0;
                        foreach(var row in shells.OrderByDescending(x=>x.Denied+x.Unchecked).Take(40)){
                            var group=new List<string>{row.Chain+"  ·  "+row.ShellMode+"  ·  "+row.Level};
                            if(!String.IsNullOrEmpty(row.Exe))group.Add("    "+row.Exe);
                            foreach(string s in row.Checks.Where(x=>!x.Contains(" · 允许 · ")))group.Add("    "+s);
                            budget-=utf.GetByteCount(json.Serialize(group));
                            if(budget<0)break;
                            lines.AddRange(group);shown++;
                        }
                        if(shown<shells.Length)lines.Add("另有 "+(shells.Length-shown)+" 个进程，请在进程权限页查看。");
                        lines.Add("轻量采样仅核对进程与令牌。目录规则请在权限页查看。短时进程可能漏报，不记录命令内容或输出。");
                        bool warn=shells.Any(r=>r.Denied+r.Unchecked>0||r.State=="mismatch"||r.State=="unknown") || log.mode.StartsWith("仅");
                        output.WriteLine(json.Serialize(new{schema=1,module="Shell",state=warn?"warning":shells.Length==0?"idle":"ok",
                            title=warn?"需核对":shells.Length==0?"待捕获":"已识别",primary=String.Format("{0} 个执行进程  ·  {1} 条启动记录",shells.Length,history.Length),
                            secondary=log.mode+"  ·  "+String.Join(" / ",shells.Select(x=>x.ShellKind).Distinct().Take(5)),details=lines.ToArray()}));
                    }catch(Exception e){output.WriteLine(json.Serialize(new{schema=1,module="Shell",state="error",title="未确认",primary=e.GetType().Name,secondary="",details=new string[0]}));}
                    if(!stream)break;
                }
            }
            return 0;
        }
    }
}
