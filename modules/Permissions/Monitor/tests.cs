using System;
using System.Linq;
using System.Collections.Generic;
namespace AgentPermissions {
    class Tests {
        static int n;
        static void Check(bool result,string text){if(!result)throw new Exception(text);n++;}
        static Row P(int pid,int parent,string name,int level,long born){
            return new Row {Pid=pid,Parent=parent,Role=name,Integrity=level,Elevated=level>8192,Started=born};
        }
        static Report Run(params Row[] rows){return Analysis.Review(rows.ToDictionary(r=>r.Pid));}
        static void VerifyEvidence(){
            var blocked=new Row {Pid=1,Role="Codex (?)",Error=5};
            var report=Run(blocked);
            Check(report.ObserverLimited==1 && report.Denied==0 && blocked.TokenState=="unknown" &&
                blocked.State=="unknown" && !blocked.RoleConfirmed && blocked.RuleState=="none","observer blocked");
            var standard=P(1,0,"Pi",8192,10);
            standard.Checks.Add("读取配置 · 允许");
            Check(standard.TokenState=="standard" && standard.RuleState=="allowed" && !standard.ObserverLimited,"standard token");
            standard.Denied=1;
            Check(standard.RuleState=="denied" && Run(standard).ObserverLimited==0,"target denied independently");
            var partial=P(1,0,"Pi",12288,11);
            partial.Unchecked=1;
            Check(partial.RuleState=="unchecked" && partial.TokenState=="elevated" && partial.Denied==0,"unconfirmed rules");
            Check(P(1,0,"Codex CUA",8192,1).ElevationAdvice.Contains("并非总要"),"CUA does not imply admin");
            Check(Detectors.Classify("codex.exe",new string[0])=="Codex (?)","hidden codex command");
            Check(Detectors.Classify("claude.exe",new string[0])=="Claude (?)","hidden claude command");
            Check(Detectors.Classify("node.exe",new string[0])==null,"hidden generic node");
            var unknown=new Row{Pid=44,Parent=10,Image="codex.exe",Error=5};
            Check(Inventory.KeepMetadata(unknown)&&unknown.MetadataOnly&&!unknown.RoleConfirmed&&unknown.Parent==0&&
                unknown.ObserverLimited&&unknown.Role=="Codex (?)","dedicated name survives inaccessible token");
            Check(!Inventory.KeepMetadata(new Row{Image="node.exe",Error=5}),"unverified generic host omitted");
            Check(!Inventory.KeepMetadata(new Row{Image="claude.exe"}),"known foreign account omitted");
            Check(!Inventory.KeepMetadata(new Row{Image="pi.exe",Error=87}),"exited pid omitted");
            Check(!Detectors.MayMatch("omp.exe","Omp")&&Detectors.MayMatch("omp studio.exe","Omp")&&
                !Detectors.Matches("OMP CLI","Omp")&&Detectors.Classify("omp.exe",new string[0])=="OMP CLI","Studio separate from CLI");
            foreach(var key in new[]{"Pi","Claude","Dsh","Omp"})
                Check(Detectors.RuntimeFilter(key).Contains("CommandLine LIKE"),"script marker "+key);
            string ompHome=Environment.GetEnvironmentVariable("AGENTHUB_OMP_HOME");
            try{
                string root=AppDomain.CurrentDomain.BaseDirectory;
                Environment.SetEnvironmentVariable("AGENTHUB_OMP_HOME",root);
                string desktop=System.IO.Path.Combine(root,"OMP Studio.exe"),node=System.IO.Path.Combine(root,@"node\node.exe");
                string entry=System.IO.Path.Combine(root,@"web\host.mjs");
                Check(Detectors.Studio("omp studio.exe",desktop,new[]{desktop})=="OMP Studio","desktop image");
                Check(Detectors.Studio("omp studio.exe",node,new[]{desktop})==null,"desktop path mismatch");
                Check(Detectors.Studio("node.exe",node,new[]{node,entry,"serve"})=="OMP Studio Host","Studio host");
                Check(Detectors.Studio("node.exe",desktop,new[]{node,entry})==null,"wrong node image");
                Check(Detectors.Studio("node.exe",node,new[]{node,"other/web/host.mjs"})==null,"foreign entry");
                Check(Detectors.Studio("node.exe",node,new[]{node,"-e",entry})==null,"node inline string");
            }finally{Environment.SetEnvironmentVariable("AGENTHUB_OMP_HOME",ompHome);}
            Check(!Detectors.MayMatch("python.exe","Permissions")&&!Detectors.MayMatch("python.exe","Shell")&&
                Detectors.MayMatch("python.exe","Comfy"),"service scope is opt in only");
            Check(Detectors.Service("Strata",new[]{"python",@"sample\strata.py","serve","--profile","demo"})=="Strata serve","standard serve");
            Check(Detectors.Service("Strata",new[]{"python","strata.py","stop"})==null,"not a server");
            Check(Detectors.Service("Strata",new[]{"python","other.py","strata.py","serve"})==null,"not the service entry");
            Check(Detectors.Service("Comfy",new[]{"python","-s",@".\ComfyUI\main.py"})=="ComfyUI","Comfy portable");
            Check(Detectors.Service("Comfy",new[]{"python","other/main.py","--port","8188"})==null,"unrelated script");
            Check(Detectors.Service("Comfy",new[]{"python","-c","comfyui/main.py"})==null,"embedded source");
            Check(Detectors.Service("Comfy",new[]{"python","-m","comfyui/main.py"})==null,"module not script");
            Check(!Detectors.MayMatch("orca.exe","Claude") && Detectors.MayMatch("node.exe","Claude"),"limit initial candidates");
            var app=P(1,0,"Orca",8192,1);
            var runtime=P(2,1,"Pi",8192,2);
            var shell=P(3,2,"pwsh",8192,3);shell.ShellKind="pwsh";
            var map=new[]{app,runtime,shell}.ToDictionary(r=>r.Pid);
            var selected=Analysis.Review(map).Processes.Where(x=>Inventory.Selected(x,map,"Pi")).ToArray();
            Check(selected.Length==2 && selected.Contains(shell) && selected.Contains(runtime) &&
                runtime.Host=="Orca #1" && shell.Chain.Contains("Orca #1"),"scope keeps parent context");
            Check(Inventory.Selected(shell,map,"Shell") && !Inventory.Selected(runtime,map,"Shell") &&
                !Inventory.Selected(shell,map,"Orca"),"scope nearest host");
            Check(Detectors.Matches("Codex CUA","Cua") && Detectors.Matches("DSH Core","Dsh") &&
                Detectors.Matches("ChatGPT","ChatGPT") && Detectors.Matches("Claude Desktop","Claude"),"scope families");
            bool refused=false;
            try{Inventory.Take("not-a-scope");}catch(ArgumentException){refused=true;}
            Check(refused,"invalid scope");
            const string first="AGENTHUB_TEST_PERMISSION_OVERRIDE",second="AGENTHUB_TEST_PERMISSION_ALT";
            string a=Environment.GetEnvironmentVariable(first),b=Environment.GetEnvironmentVariable(second);
            try{
                string fallback=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                Environment.SetEnvironmentVariable(first,"relative");
                Environment.SetEnvironmentVariable(second,fallback);
                Check(Workspace.Configured(fallback,"settings.json",first,second)=="","invalid override never falls back");
                Environment.SetEnvironmentVariable(first,null);
                Check(Workspace.Configured("relative","settings.json",first,second)==System.IO.Path.Combine(fallback,"settings.json"),"secondary override");
            }finally{Environment.SetEnvironmentVariable(first,a);Environment.SetEnvironmentVariable(second,b);}
        }
        static void VerifyLive(){
            var light=Inventory.ShellSnapshot();
            Check(light.Processes.All(r=>r.Checks.Count==0 && r.Denied==0 && r.Unchecked==0 && r.Started>0),"no passive DACL checks");
            foreach(string scope in new[]{"Shell","Orca","Pi","Claude","Dsh","Cua","ChatGPT","Strata","Comfy","Omp"}){
                var report=Inventory.Take(scope);
                Check(report.Scope==scope && report.Processes.All(r=>scope=="Shell"?r.ShellKind!=null:
                    r.ShellKind!=null || Detectors.Matches(r.Role,scope)),"live filtered "+scope);
                Console.WriteLine("PASS "+scope+" rows "+report.Processes.Count);
            }
        }
        static void Main(string[] args){
            VerifyEvidence();
            if(args.Length==1&&args[0]=="--live")VerifyLive();
            Check(Run(P(1,0,"Orca",12288,5),P(2,9,"Orca Daemon",8192,2)).Warnings==1,"surviving older daemon");
            Check(Run(P(1,0,"Orca",8192,5),P(2,1,"Orca Daemon",8192,6)).Warnings==0,"standard pair");
            Check(Run(P(1,0,"Orca",12288,5),P(2,1,"Orca Daemon",12288,6)).Warnings==0,"high pair");
            Check(Run(P(2,1,"Orca Daemon",8192,6)).Unknown==1,"absent host");
            Check(Run(P(1,0,"Orca",8192,3),P(3,0,"Orca",12288,5),P(2,8,"Orca Daemon",8192,6)).Unknown==1,"ambiguous");
            Check(Run(P(1,0,"Orca",12288,3),P(2,1,null,12288,4),P(3,2,"Pi",8192,5)).Warnings==1,"intermediate shell");
            Check(Run(P(2,1,"Pi",8192,4),P(1,0,"Orca",12288,5)).Warnings==0,"reused parent pid");
            var missing=P(2,0,"Pi",8192,6);missing.Integrity=null;Check(Run(missing).Unknown==1,"unreadable");
            Check(Detectors.Classify("node.exe",new[]{"node",@"sample\pi-coding-agent\dist\cli.js"})=="Pi","pi");
            Check(Detectors.Classify("orca.exe",new[]{"orca","--type=renderer"})==null,"renderer");
            Check(Detectors.Classify("orca.exe",new[]{"orca",@"sample\bin\daemon-entry.js"})=="Orca Daemon","daemon");
            Check(Detectors.Classify("node.exe",new[]{"node","app.js","/pi-coding-agent/other"})==null,"no prompt matches");
            Check(Detectors.Classify("codex.exe",new[]{"codex","-c","key=true","-c","key2=true","exec-server"})=="Codex exec-server","configured exec server");
            Check(Detectors.Classify("codex.exe",new[]{"codex","-c","key=true","app-server"})=="Codex app-server","configured app server");
            Check(Detectors.Classify("codex.exe",new[]{"codex","exec","exec-server"})=="Codex CLI","not a server");
            Check(Detectors.Classify("deepseek harness.exe",new[]{"dsh","runner.js","--serve"})=="DSH Runner","DSH runner");
            foreach(string name in new[]{"agy.exe","antigravity.exe","antigravity-tools.exe"}){
                Check(!Detectors.Candidates.Contains(name) && Detectors.Classify(name,new string[0])==null
                       && Shell.Kind(name)==null,"excluded name");
            }
            var branches=new[]{new Row{Pid=10,Image="agy.exe"},new Row{Pid=11,Parent=10,Image="node.exe"},
                new Row{Pid=12,Parent=11,Image="cmd.exe"},new Row{Pid=13,Image="node.exe"}}.ToDictionary(r=>r.Pid);
            Inventory.ExcludeSubtrees(branches);
            Check(branches.Count==1&&branches.ContainsKey(13),"exclude protected descendants");
            Check(Shell.Mode("pwsh.exe",new[]{"pwsh","-noprofile","-file","x"})=="脚本","pwsh file");
            Check(Shell.Mode("bash.exe",new[]{"bash","-lc","x"})=="命令","bash");
            Check(Shell.Mode("cmd.exe",new[]{"cmd","/s","/c","x"})=="/c","cmd");
            var tree=new[]{P(1,0,"Orca",8192,3),P(2,1,null,8192,4),P(3,2,null,8192,5)}.ToDictionary(r=>r.Pid);
            Check(Analysis.Anchored(tree[3],tree),"valid ancestor");
            tree[1].Started=8;Check(!Analysis.Anchored(tree[3],tree),"stale ancestor");
            tree[2].Parent=3;Check(!Analysis.Anchored(tree[3],tree),"invalid cycle");
            var mcp=new[]{"node","--no-warnings",@"/sample/dsh-plugin-mcp/server.mjs"};
            Check(Detectors.Classify("node.exe",mcp)=="DSH MCP" && Detectors.Entry(mcp)==mcp[2],"mcp");
            Check(!Workspace.LocalTarget(@"\\server\share") && !Workspace.LocalTarget("relative") && !Workspace.LocalTarget(null),"skip network and relative paths");
            string folder;
            Check(Workspace.DirectoryOnly(Environment.GetFolderPath(Environment.SpecialFolder.Windows),out folder),"local Windows folder");
            Check(!Workspace.DirectoryOnly(typeof(Tests).Assembly.Location,out folder),"cannot target an executable");
            Check(!Workspace.DirectoryOnly(@"\\server\share",out folder),"cannot target a share");
            Check(!Workspace.DirectoryOnly(@"shell:AppsFolder",out folder),"cannot target a shell namespace");
            using(var self=System.Diagnostics.Process.GetCurrentProcess()){
                string exe=typeof(Tests).Assembly.Location;
                string name=System.IO.Path.GetFileName(exe);
                Check(String.Equals(Inventory.ProcessImage(self.Handle,name.ToLowerInvariant(),@"\\server\share\alias.exe"),exe,
                    StringComparison.OrdinalIgnoreCase),"verified process image replaces a launch alias");
                Check(Inventory.ProcessImage(self.Handle,"unrelated.exe",exe)==null,"mismatched process stays unconfirmed");
                Check(Inventory.ProcessImage(IntPtr.Zero,name,exe)==exe,"unavailable image uses guarded WMI path");
            }
            Check(Run(P(1,0,"ChatGPT",12288,2),P(2,1,"CUA Guard Worker",8192,4)).Warnings==0,"separate guard");
            Check(Run(P(2,1,"CUA Guard Worker",12288,4)).Warnings==1,"elevated guard");
            using(var who=System.Security.Principal.WindowsIdentity.GetCurrent())
            using(var acl=new Access()){
                var desc=new System.Security.AccessControl.RawSecurityDescriptor("O:SYG:SYD:(D;;0x2;;;WD)(A;;0x1;;;WD)");
                var sd=new byte[desc.BinaryLength];desc.GetBinaryForm(sd,0);
                Check(acl.Simulate(who.Token,sd,1)==0,"read allowed");
                Check(acl.Simulate(who.Token,sd,2)==5,"create denied");
            }
            Console.WriteLine(n+" checks passed");
        }
    }
}
