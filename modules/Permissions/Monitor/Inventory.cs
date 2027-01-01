using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AgentPermissions {
    // Command lines are used for role detection in memory only. Do not put them into reports.
    internal static class Inventory {
        [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern bool QueryFullProcessImageNameW(IntPtr process,uint flags,System.Text.StringBuilder path,ref int size);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long start, out long end, out long k, out long u);
        [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr h, int kind, IntPtr p, int length, out int used);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
        [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] static extern IntPtr CommandLineToArgvW(string args, out int count);

        static string[] Arguments(string command) {
            if (String.IsNullOrWhiteSpace(command)) return new string[0];
            int n;
            IntPtr argv = CommandLineToArgvW(command, out n);
            if (argv==IntPtr.Zero) return new string[0];
            try {
                var a=new string[Math.Min(12,n)];
                for (int i=0; i<a.Length; i++)
                    a[i]=(Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv,i*IntPtr.Size))??"").ToLowerInvariant();
                return a;
            } finally { LocalFree(argv); }
        }

        static bool? IsElevated(IntPtr token){
            IntPtr flag=Marshal.AllocHGlobal(4);
            try{
                int n;
                if(GetTokenInformation(token,20,flag,4,out n))return Marshal.ReadInt32(flag)!=0;
                return null;
            }finally{Marshal.FreeHGlobal(flag);}
        }
        // WMI may retain a launch alias (e.g. a uv junction). Ask the already verified
        // process for its loaded image. Never resolve a configured path or follow a link.
        internal static string ProcessImage(IntPtr process,string image,string fallback) {
            int length=512;
            var path=new System.Text.StringBuilder(length);
            if(!QueryFullProcessImageNameW(process,0,path,ref length)){
                if(Marshal.GetLastWin32Error()!=122)return fallback;
                length=32768;
                path.EnsureCapacity(length);
                if(!QueryFullProcessImageNameW(process,0,path,ref length))return fallback;
            }
            var value=path.ToString();
            if(!Workspace.LocalTarget(value) ||
               !String.Equals(System.IO.Path.GetFileName(value),image,StringComparison.OrdinalIgnoreCase))return null;
            return value;
        }
        static bool Inspect(Row r, SecurityIdentifier own,Access acl,bool checkRules,List<IntPtr> held=null) {
            bool ownerOnly=held!=null;
            IntPtr process=OpenProcess(0x1000,false,r.Pid);
            if (process==IntPtr.Zero) {r.Error=Marshal.GetLastWin32Error();return !ownerOnly&&r.Error!=87;}
            IntPtr token=IntPtr.Zero, buf=IntPtr.Zero;
            try {
                long born, end, k,u;
                if(!GetProcessTimes(process,out born,out end,out k,out u)){r.Error=Marshal.GetLastWin32Error();return !ownerOnly;}
                if(end!=0 || Math.Abs(born-r.Started)>10000) return false; // exited or PID reused
                if(!OpenProcessToken(process,8,out token)) {r.Error=Marshal.GetLastWin32Error();return !ownerOnly;}
                buf=Marshal.AllocHGlobal(1024);
                int n;
                if(!GetTokenInformation(token,1,buf,1024,out n)) {r.Error=Marshal.GetLastWin32Error();return !ownerOnly;}
                if(!own.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(buf)))) return false;
                // Hold the verified process object across the WMI request.
                if(ownerOnly){held.Add(process);process=IntPtr.Zero;return true;}
                if(GetTokenInformation(token,20,buf,4,out n)) r.Elevated=Marshal.ReadInt32(buf)!=0;
                else r.Error=Marshal.GetLastWin32Error();
                if(GetTokenInformation(token,25,buf,1024,out n)){
                    string sid=new SecurityIdentifier(Marshal.ReadIntPtr(buf)).Value;
                    int level;
                    if(sid.StartsWith("S-1-16-") && int.TryParse(sid.Substring(7),out level)) r.Integrity=level;
                } else r.Error=Marshal.GetLastWin32Error();
                if(GetTokenInformation(token,29,buf,4,out n))r.Container=Marshal.ReadInt32(buf)!=0;
                if(checkRules)try{acl.Read(r,token,process);}catch(Exception e){r.Unchecked++;r.Checks.Add("DACL 未确认 · "+e.GetType().Name);}
                return true;
            } finally {
                if(buf!=IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if(token!=IntPtr.Zero) CloseHandle(token);
                if(process!=IntPtr.Zero)CloseHandle(process);
            }
        }

        // Exclude descendants before asking WMI for any candidate command line.
        internal static void ExcludeSubtrees(Dictionary<int,Row> map) {
            var skip=new HashSet<int>(map.Values.Where(r=>r.Image=="agy.exe" ||
                r.Image.StartsWith("agy-") || r.Image.StartsWith("agy_") ||
                r.Image.Contains("antigravity")).Select(r=>r.Pid));
            if(skip.Count==0)return;
            int before;
            do{
                before=skip.Count;
                foreach(var r in map.Values)if(skip.Contains(r.Parent))skip.Add(r.Pid);
            }while(before<skip.Count);
            foreach(var id in skip)map.Remove(id);
        }

        static IEnumerable<Row> Parents(Row row,Dictionary<int,Row> map){
            var seen=new HashSet<int>{row.Pid};
            Row p;
            while(map.TryGetValue(row.Parent,out p)&&p.Started<=row.Started&&seen.Add(p.Pid)){
                yield return p;
                row=p;
            }
        }
        internal static bool Selected(Row row,Dictionary<int,Row> map,string scope){
            if(row.Role==null)return false;
            if(scope=="Permissions")return true;
            if(scope=="Shell")return row.ShellKind!=null;
            if(row.ShellKind==null)return Detectors.Matches(row.Role,scope);
            var owner=Parents(row,map).FirstOrDefault(p=>p.Role!=null&&p.ShellKind==null);
            return owner!=null&&Detectors.Matches(owner.Role,scope);
        }
        static HashSet<int> ContextSet(Dictionary<int,Row> map,string scope){
            var roots=new HashSet<int>(map.Values.Where(x=>!x.MetadataOnly&&Detectors.Matches(x.Role,scope)).Select(x=>x.Pid));
            var ids=new HashSet<int>();
            if(roots.Count==0)return ids;
            foreach(int id in roots)
                foreach(var p in Parents(map[id],map))
                    if(Detectors.Candidates.Contains(p.Image)&&p.Role==null)ids.Add(p.Pid);
            // A nested runtime may belong to another agent. Identify the owner
            // before deciding whether its shell should appear in this result.
            foreach(var r in map.Values)
                if(Detectors.Candidates.Contains(r.Image)&&r.Role==null&&Parents(r,map).Any(p=>roots.Contains(p.Pid)))ids.Add(r.Pid);
            return ids;
        }
        internal static bool KeepMetadata(Row row){
            // A known foreign owner or a recycled PID has no access error.
            if(!row.Error.HasValue||row.Error==87)return false;
            row.Role=Detectors.Dedicated(row.Image);
            if(row.Role==null)return false;
            row.Parent=0;
            row.MetadataOnly=true;
            return true;
        }
        // Only known application names need runtime arguments. Other shell command
        // lines are requested separately, after checking the chain of parents.
        static void ReadCandidates(int session,Dictionary<int,Row> map,string scope,SecurityIdentifier own,bool shells,HashSet<int> context=null) {
            var held=new List<IntPtr>();
            try{ReadVerified(session,map,scope,own,shells,context,held);}
            finally{foreach(var handle in held)CloseHandle(handle);}
        }
        static void ReadVerified(int session,Dictionary<int,Row> map,string scope,SecurityIdentifier own,bool shells,HashSet<int> context,List<IntPtr> held) {
            bool service=scope=="Strata"||scope=="Comfy";
            var names=new HashSet<string>();
            var ids=new List<int>();
            foreach(var row in map.Values.ToArray()){
                if(row.MetadataOnly)continue;
                if(shells){
                    if(row.Role!=null || Shell.Kind(row.Image)==null || !Analysis.Anchored(row,map))continue;
                    if(scope!="Shell"&&scope!="Permissions"){
                        var owner=Parents(row,map).FirstOrDefault(p=>p.Role!=null && p.ShellKind==null);
                        if(owner==null||!Detectors.Matches(owner.Role,scope))continue;
                    }
                }else if(context==null?!Detectors.MayMatch(row.Image,scope):!context.Contains(row.Pid))continue;
                if(!Inspect(row,own,null,false,held)){
                    if(!KeepMetadata(row))map.Remove(row.Pid);
                    continue;
                }
                string dedicated=Detectors.Dedicated(row.Image);
                if(dedicated!=null&&!dedicated.EndsWith("(?)")){
                    row.Role=dedicated;
                    continue;
                }
                ids.Add(row.Pid);
                names.Add(row.Image);
            }
            if(names.Count==0)return;
            // Names passed here have already matched a fixed executable whitelist.
            string query="SELECT ProcessId,Name,CreationDate,CommandLine,ExecutablePath"+
                " FROM Win32_Process WHERE SessionId="+session+" AND ("+
                String.Join(" OR ",names.Select(x=>"Name='"+x+"'").ToArray())+")";
            if(service)query+=scope=="Strata"?
                " AND CommandLine LIKE '%strata.py%serve%'":" AND CommandLine LIKE '%main.py%'";
            else if(!shells && context==null)query+=Detectors.RuntimeFilter(scope);
            for(int pos=0;pos<ids.Count;pos+=64){
                string restricted=query+" AND ("+String.Join(" OR ",ids.Skip(pos).Take(64).Select(x=>"ProcessId="+x).ToArray())+")";
                using(var search=new ManagementObjectSearcher(restricted))
                using(var results=search.Get()){
                    foreach(ManagementObject p in results)using(p){
                        Row r;
                        if(!map.TryGetValue(Convert.ToInt32(p["ProcessId"]),out r) || p["CreationDate"]==null ||
                           !String.Equals(r.Image,(string)p["Name"],StringComparison.OrdinalIgnoreCase))continue;
                        long born=ManagementDateTimeConverter.ToDateTime((string)p["CreationDate"]).ToUniversalTime().ToFileTimeUtc();
                        if(r.Started!=born)continue;
                        var args=Arguments(p["CommandLine"] as string);
                        if(service){
                            r.Role=Detectors.Service(scope,args);
                            if(r.Role!=null)r.Exe=p["ExecutablePath"] as string;
                        }else if(shells){
                            r.Role=r.ShellKind=Shell.Kind(r.Image);
                            r.ShellMode=Shell.Mode(r.Image,args);
                            r.Exe=p["ExecutablePath"] as string;
                        }else{
                            string exe=p["ExecutablePath"] as string;
                            string studio=Detectors.Studio(r.Image,exe,args);
                            r.Role=studio??(r.Image=="omp studio.exe"?null:Detectors.Classify(r.Image,args));
                            if(studio!=null){
                                r.Exe=exe;
                                if(studio=="OMP Studio Host")r.EntryPoint=args[1];
                            }
                            if(r.Role=="DSH MCP")r.EntryPoint=Detectors.Entry(args);
                        }
                    }
                }
            }
        }

        public static Report Take(){return Take("Permissions");}
        public static Report Take(string scope){return Collect(scope,true);}
        // Keep potential parents for the next short-lived shell event, without
        // looking up any file security descriptors during passive monitoring.
        internal static Report ShellSnapshot(){return Collect("Permissions",false);}
        static Report Collect(string scope,bool rules) {
            scope=Detectors.Scope(scope);
            var map=new Dictionary<int,Row>();
            int session;
            using(var self=Process.GetCurrentProcess())session=self.SessionId;
            using(var acl=rules?new Access():null)
            using(var identity=WindowsIdentity.GetCurrent())
            using(var search=new ManagementObjectSearcher(
                "SELECT ProcessId,ParentProcessId,Name,CreationDate FROM Win32_Process WHERE SessionId="+session))
            using(var results=search.Get()) {
                foreach(ManagementObject p in results) using(p) {
                    var r=new Row { Pid=Convert.ToInt32(p["ProcessId"]), Parent=Convert.ToInt32(p["ParentProcessId"]),
                        Image=((string)p["Name"]).ToLowerInvariant() };
                    if(r.Pid<=0 || p["CreationDate"]==null) continue;
                    r.Started=ManagementDateTimeConverter.ToDateTime((string)p["CreationDate"]).ToUniversalTime().ToFileTimeUtc();
                    map[r.Pid]=r;
                }
                ExcludeSubtrees(map);
                if(scope=="Strata" || scope=="Comfy"){
                    ReadCandidates(session,map,scope,identity.User,false);
                }else{
                    ReadCandidates(session,map,scope,identity.User,false);
                    if(scope!="Permissions"&&scope!="Shell"){
                        var related=ContextSet(map,scope);
                        if(related.Count>0)ReadCandidates(session,map,scope,identity.User,false,related);
                    }
                    ReadCandidates(session,map,scope,identity.User,true);
                }
                var targets=map.Values.Where(x=>Selected(x,map,scope)).ToArray();
                var targetIds=new HashSet<int>(targets.Select(x=>x.Pid));
                var context=new HashSet<int>(targets.SelectMany(x=>Parents(x,map)).Where(p=>p.Role!=null).Select(x=>x.Pid));
                foreach(var row in map.Values.Where(x=>x.Role!=null).ToArray()){
                    bool direct=targetIds.Contains(row.Pid);
                    if(row.MetadataOnly || (!direct && !context.Contains(row.Pid)))continue;
                    if(!Inspect(row,identity.User,acl,rules&&direct))map.Remove(row.Pid);
                }
                var report=Analysis.Review(map);
                report.Processes.RemoveAll(r=>!targetIds.Contains(r.Pid) ||
                    (r.ShellKind!=null&&!Analysis.Anchored(r,map)) || !Selected(r,map,scope));
                report.Scope=scope;
                report.ObserverElevated=IsElevated(identity.Token);
                return report;
            }
        }
    }
}
