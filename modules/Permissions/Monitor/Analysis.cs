using System;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace AgentPermissions {
    public sealed class Row {
        public int Pid, Parent;
        public string Image,Role;
        public string ShellKind,ShellMode,Exe,Chain;
        public int? Integrity, Error;
        public bool? Elevated;
        public bool? Restricted,Container;
        bool limited;
        public bool ObserverLimited {get{return limited||Error==5;}set{limited=value;}}
        public bool RoleConfirmed {get{return !MetadataOnly && Role!=null && !Role.EndsWith("(?)");}}
        public string TokenState {get{return !Elevated.HasValue?"unknown":Elevated.Value?"elevated":"standard";}}
        public string RuleState {get{return Denied>0?"denied":Unchecked>0?"unchecked":Checks.Count>0?"allowed":"none";}}
        public string ElevationAdvice {get{
            if(Role!=null && Role.Contains("CUA"))
                return Role.StartsWith("CUA Guard")?"兼容监控应以普通权限运行。请检查启动方式，无需为它提权。":
                    "CUA 并非总要管理员权限。先确认目标窗口的完整性级别和应用授权。";
            if(Denied>0)return "该令牌被拒绝的操作见下方。先核对目标和最小所需权限，无法据此确定需要管理员。";
            if(ObserverLimited)return "观察者访问受限。可单次复查以补充证据，目标进程的权限不会改变。";
            if(TokenState=="unknown" || !RoleConfirmed || Unchecked>0 || State=="unknown")
                return "证据不足。请先补全身份和访问规则，再判断具体操作需要的权限。";
            if(State=="mismatch")return "上级与当前权限不同。请先核对是否为预期隔离，差异本身不能证明需要提权。";
            return Elevated==true?"已提升运行，尚未在普通权限下对照，无法判断提升是否必要。":
                "当前未提升。已检查项未显示需要管理员权限，应用内操作仍需单独验证。";
        }}
        public int Denied,Unchecked;
        public List<string> Checks=new List<string>();
        public long Started;
        [ScriptIgnore] public string EntryPoint;
        [ScriptIgnore] public bool MetadataOnly;
        public string BornUtc { get { return DateTime.FromFileTimeUtc(Started).ToString("o"); } }
        public string Level {get {
            if(!Integrity.HasValue)return "?";
            int i=Integrity.Value;
            return i>=16384?"System":i>=12288?"High":i>=8192?"Medium":i>=4096?"Low":"Untrusted";
        }}
        public string Host="";
        public string State="observed";
        public string Note="已读取令牌";
    }
    public sealed class Report {
        public int Schema=1;
        public string Scope="Permissions";
        public bool? ObserverElevated;
        public int ObserverLimited {get{return Processes.Count(x=>x.ObserverLimited);}}
        public string CapturedUtc=DateTime.UtcNow.ToString("o");
        public List<Row> Processes;
        public int Warnings { get{return Processes.Count(x=>x.State=="mismatch");} }
        public int Unknown { get{return Processes.Count(x=>x.State=="unknown");} }
        public int Denied {get{return Processes.Sum(x=>x.Denied);}}
        public int Unchecked {get{return Processes.Sum(x=>x.Unchecked);}}
    }
    internal static class Analysis {
        public static bool Anchored(Row row,Dictionary<int,Row> map){
            var seen=new HashSet<int>();
            Row p;
            while(seen.Add(row.Pid)&&map.TryGetValue(row.Parent,out p)&&p.Started<=row.Started){
                if(p.Role!=null && p.ShellKind==null)return !p.MetadataOnly&&!p.Role.StartsWith("CUA Guard");
                row=p;
            }
            return false;
        }
        static string ChainOf(Row r,Dictionary<int,Row> map){
            var seen=new HashSet<int>();var labels=new List<string>();Row p;
            while(seen.Add(r.Pid) && labels.Count<8){
                if(r.Role!=null)labels.Add(r.Role+" #"+r.Pid);
                if(!map.TryGetValue(r.Parent,out p)||p.Started>r.Started)break;
                r=p;
            }
            labels.Reverse();return String.Join(" → ",labels.ToArray());
        }
        static Row Host(Row row,Dictionary<int,Row> map,Row[] apps) {
            Row cur=row,parent;
            var seen=new HashSet<int>();
            while(seen.Add(cur.Pid) && map.TryGetValue(cur.Parent,out parent) && parent.Started<=cur.Started) {
                if(parent.Role!=null && parent.Pid!=row.Pid) return parent;
                cur=parent;
            }
            // A surviving daemon can predate the desktop it currently serves.
            if(row.Role=="Orca Daemon" && apps.Length==1) return apps[0];
            return null;
        }
        public static Report Review(Dictionary<int,Row> map){
            foreach(var r in map.Values.Where(x=>x.Role!=null && x.Role.StartsWith("CUA Guard")).ToArray()){
                Row p;
                if(map.TryGetValue(r.Parent,out p) && p.Started<=r.Started && p.Role==r.Role)p.Role=null;
            }
            var rows=map.Values.Where(x=>x.Role!=null).OrderBy(x=>x.Role).ThenBy(x=>x.Pid).ToList();
            var apps=rows.Where(x=>x.Role=="Orca").ToArray();
            foreach(var r in rows){
                r.Chain=ChainOf(r,map);
                var h=Host(r,map,apps);
                if(h!=null) r.Host=h.Role+" #"+h.Pid;
                if(!r.Integrity.HasValue || !r.Elevated.HasValue || r.Role.EndsWith("(?)")){
                    r.State="unknown";
                    r.Note=(r.MetadataOnly?"仅识别进程名称，无法核实所属账户或令牌":r.ObserverLimited?"观察者访问受限，目标权限待确认":
                        !r.RoleConfirmed?"启动参数不可见，具体角色待确认":"进程令牌未确认")+
                        (r.Error.HasValue?" · Win32 "+r.Error:""); continue;
                }
                if(r.Role.StartsWith("CUA Guard")){
                    bool ok=r.Level=="Medium" && r.Elevated==false;
                    r.State=ok?"expected":"mismatch";
                    r.Note=ok?"普通权限符合监控设计":"监控进程应以普通权限运行";continue;
                }
                if(h==null && r.Role=="Orca Daemon"){
                    r.State="unknown"; r.Note="无法唯一定位 Orca 主进程"; continue;
                }
                if(h==null) continue;
                if(!h.Integrity.HasValue || !h.Elevated.HasValue){
                    r.State="unknown"; r.Note=h.ObserverLimited?"观察者无法读取上级令牌":"上级令牌未确认";continue;
                }
                if(h.Integrity!=r.Integrity || h.Elevated!=r.Elevated) {
                    r.State="mismatch";
                    r.Note=h.Level+" → "+r.Level+" · "+
                        (r.Role=="Orca Daemon"?"检查 Orca 命名管道访问":"权限不同，核对是否预期隔离");
                } else {r.State="matched";r.Note="与上级一致";}
            }
            return new Report {Processes=rows};
        }
    }
}
