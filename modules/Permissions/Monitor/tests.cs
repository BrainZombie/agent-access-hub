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
        static void Main(){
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
