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

        static bool Inspect(Row r, SecurityIdentifier own,Access acl) {
            IntPtr process=OpenProcess(0x1000,false,r.Pid);
            if (process==IntPtr.Zero) {r.Error=Marshal.GetLastWin32Error();return r.Error!=87;}
            IntPtr token=IntPtr.Zero, buf=IntPtr.Zero;
            try {
                long born, end, k,u;
                if(!GetProcessTimes(process,out born,out end,out k,out u)) return true;
                if(end!=0 || Math.Abs(born-r.Started)>10000) return false; // exited or PID reused
                if(!OpenProcessToken(process,8,out token)) {r.Error=Marshal.GetLastWin32Error();return true;}
                buf=Marshal.AllocHGlobal(1024);
                int n;
                if(!GetTokenInformation(token,1,buf,1024,out n)) {r.Error=Marshal.GetLastWin32Error();return true;}
                if(!own.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(buf)))) return false;
                if(GetTokenInformation(token,20,buf,4,out n)) r.Elevated=Marshal.ReadInt32(buf)!=0;
                else r.Error=Marshal.GetLastWin32Error();
                if(GetTokenInformation(token,25,buf,1024,out n)){
                    string sid=new SecurityIdentifier(Marshal.ReadIntPtr(buf)).Value;
                    int level;
                    if(sid.StartsWith("S-1-16-") && int.TryParse(sid.Substring(7),out level)) r.Integrity=level;
                } else r.Error=Marshal.GetLastWin32Error();
                if(GetTokenInformation(token,29,buf,4,out n))r.Container=Marshal.ReadInt32(buf)!=0;
                try{acl.Read(r,token);}catch(Exception e){r.Unchecked++;r.Checks.Add("DACL 未确认 · "+e.GetType().Name);}
                return true;
            } finally {
                if(buf!=IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if(token!=IntPtr.Zero) CloseHandle(token);
                CloseHandle(process);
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

        // Only known application names need runtime arguments. Other shell command
        // lines are requested separately, after checking the chain of parents.
        static void ReadCandidates(int session,Dictionary<int,Row> map,SecurityIdentifier own,Access acl,bool shells) {
            var names=new HashSet<string>();
            var ids=new List<int>();
            foreach(var row in map.Values){
                if(shells){
                    if(row.Role!=null || Shell.Kind(row.Image)==null || !Analysis.Anchored(row,map))continue;
                }else if(!Detectors.Candidates.Contains(row.Image))continue;
                ids.Add(row.Pid);
                names.Add(row.Image);
            }
            if(names.Count==0)return;
            // Names passed here have already matched a fixed executable whitelist.
            string query="SELECT ProcessId,Name,CreationDate,CommandLine"+(shells?",ExecutablePath":"")+
                " FROM Win32_Process WHERE SessionId="+session+" AND ("+
                String.Join(" OR ",names.Select(x=>"Name='"+x+"'").ToArray())+")";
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
                        if(shells){
                            r.Role=r.ShellKind=Shell.Kind(r.Image);
                            r.ShellMode=Shell.Mode(r.Image,args);
                            r.Exe=p["ExecutablePath"] as string;
                        }else{
                            r.Role=Detectors.Classify(r.Image,args);
                            if(r.Role=="DSH MCP")r.EntryPoint=Detectors.Entry(args);
                        }
                        if(r.Role!=null && !Inspect(r,own,acl))map.Remove(r.Pid);
                    }
                }
            }
        }

        public static Report Take() {
            var map=new Dictionary<int,Row>();
            int session;
            using(var self=Process.GetCurrentProcess())session=self.SessionId;
            using(var acl=new Access())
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
                ReadCandidates(session,map,identity.User,acl,false);
                ReadCandidates(session,map,identity.User,acl,true);
            }
            return Analysis.Review(map);
        }
    }
}
