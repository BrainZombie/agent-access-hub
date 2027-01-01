using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Collections.Generic;

namespace AgentPermissions {
    // Authorization simulation only. No impersonation or write requests on the filesystem.
    internal sealed class Access : IDisposable {
        [StructLayout(LayoutKind.Sequential)]
        struct Request { public uint Mask; public IntPtr Self,Types; public uint Count; public IntPtr Args; }
        [StructLayout(LayoutKind.Sequential)]
        struct Reply { public uint Count; public IntPtr Mask,Sacl,Error; }
        [DllImport("authz.dll",SetLastError=true)] static extern bool AuthzInitializeResourceManager(uint flags,IntPtr check,IntPtr groups,IntPtr free,string name,out IntPtr rm);
        [DllImport("authz.dll",SetLastError=true)] static extern bool AuthzInitializeContextFromToken(uint flags,IntPtr token,IntPtr rm,IntPtr expiration,long luid,IntPtr args,out IntPtr ctx);
        [DllImport("authz.dll",SetLastError=true)] static extern bool AuthzAccessCheck(uint flags,IntPtr context,ref Request req,IntPtr audit,byte[] sd,IntPtr more,uint count,ref Reply reply,IntPtr cache);
        [DllImport("authz.dll")] static extern bool AuthzFreeContext(IntPtr ctx);
        [DllImport("authz.dll")] static extern bool AuthzFreeResourceManager(IntPtr rm);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool IsTokenRestricted(IntPtr t);
        IntPtr rm;
        readonly string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        readonly string workspace;
        readonly Dictionary<string,byte[]> descriptors=new Dictionary<string,byte[]>();
        public Access() {
            workspace=Workspace.Initial();
            AuthzInitializeResourceManager(1,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,null,out rm);
        }
        public void Dispose(){if(rm!=IntPtr.Zero)AuthzFreeResourceManager(rm);rm=IntPtr.Zero;}
        byte[] Descriptor(string file,bool dir){
            byte[] sd;
            if(!descriptors.TryGetValue(file,out sd)){
                string folder;
                bool denied;
                if(!Workspace.DirectoryOnly(dir?file:Path.GetDirectoryName(file),out folder,out denied)){
                    if(denied)throw new UnauthorizedAccessException();
                    throw new IOException("不可访问或链接目标");
                }
                if(!dir&&(File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                    throw new IOException("不可访问或链接目标");
                var part=AccessControlSections.Owner|AccessControlSections.Group|AccessControlSections.Access;
                sd=dir?Directory.GetAccessControl(file,part).GetSecurityDescriptorBinaryForm():File.GetAccessControl(file,part).GetSecurityDescriptorBinaryForm();
                descriptors.Add(file,sd);
            }
            return sd;
        }
        internal static int Evaluate(IntPtr ctx,byte[] sd,uint mask){
            IntPtr mem=Marshal.AllocHGlobal(12);
            try{
                var ask=new Request{Mask=mask};
                var answer=new Reply{Count=1,Mask=mem,Sacl=IntPtr.Add(mem,4),Error=IntPtr.Add(mem,8)};
                if(!AuthzAccessCheck(0,ctx,ref ask,IntPtr.Zero,sd,IntPtr.Zero,0,ref answer,IntPtr.Zero))return -Math.Max(1,Marshal.GetLastWin32Error());
                int err=Marshal.ReadInt32(answer.Error);
                if(err!=0)return err;
                return ((uint)Marshal.ReadInt32(mem)&mask)==mask?0:-1;
            }finally{Marshal.FreeHGlobal(mem);}
        }
        public int Simulate(IntPtr t,byte[] sd,uint mask){
            IntPtr ctx;
            if(!AuthzInitializeContextFromToken(0,t,rm,IntPtr.Zero,0,IntPtr.Zero,out ctx))return -1;
            try{return Evaluate(ctx,sd,mask);}finally{AuthzFreeContext(ctx);}
        }
        void Test(Row row,IntPtr ctx,string file,bool dir,uint mask,string label,bool optional=false){
            try{
                if(!Workspace.LocalTarget(file)){
                    row.Unchecked++;
                    row.Checks.Add(label+" · 未确认 · 需要可访问的本机路径，不支持链接目标");
                    return;
                }
                int result=Evaluate(ctx,Descriptor(file,dir),mask);
                string note=result==0?"允许":result==5?"拒绝":"未确认 ("+result+")";
                if(result==5)row.Denied++;
                else if(result!=0)row.Unchecked++;
                row.Checks.Add(label+" · "+note+" · "+file);
            }catch(FileNotFoundException){
                if(!optional)row.Unchecked++;
                row.Checks.Add(label+(optional?" · 可选文件不存在 · ":" · 未确认，文件不存在 · ")+file);
            }catch(Exception e){
                bool denied=e is UnauthorizedAccessException || e is System.Security.SecurityException;
                if(denied)row.ObserverLimited=true;
                row.Unchecked++;
                row.Checks.Add(label+(denied?" · 观察者无权读取规则":" · 未确认 "+e.GetType().Name)+" · "+file);
            }
        }
        public void Read(Row row,IntPtr token,IntPtr process){
            row.Restricted=IsTokenRestricted(token);
            IntPtr ctx;
            if(rm==IntPtr.Zero || !AuthzInitializeContextFromToken(0,token,rm,IntPtr.Zero,0,IntPtr.Zero,out ctx)){
                if(rm!=IntPtr.Zero && Marshal.GetLastWin32Error()==5)row.ObserverLimited=true;
                row.Unchecked++;row.Checks.Add("DACL 上下文不可用");return;
            }
            try{
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string codex=Path.Combine(home,".codex");
                if(row.Role.StartsWith("CUA Guard")){
                    Test(row,ctx,Workspace.Guard(),false,1,"读取监控脚本");
                    Test(row,ctx,Workspace.Configured(codex,"cua-window.mjs","CODEX_HOME"),false,1,"读取窗口模块");
                    return;
                }
                Test(row,ctx,workspace,true,1,"列工作区目录");
                Test(row,ctx,workspace,true,2,"在工作区新建文件");
                if(row.ShellKind!=null || row.Role=="Strata serve" || row.Role=="ComfyUI" || row.Role.StartsWith("OMP Studio"))
                    Test(row,ctx,Inventory.ProcessImage(process,row.Image,row.Exe),false,32,"执行当前程序");
                if(row.Role=="OMP Studio Host")Test(row,ctx,row.EntryPoint,false,1,"读取 Studio 宿主入口");
                string check=null;
                switch(row.Role){
                    case "Pi":check=Workspace.Configured(Path.Combine(home,@".pi\agent"),"settings.json","AGENTHUB_PI_HOME","PI_CODING_AGENT_DIR");break;
                    case "Claude Code":check=Workspace.Configured(Path.Combine(home,".claude"),"settings.json","AGENTHUB_CLAUDE_HOME","CLAUDE_CONFIG_DIR");break;
                    case "Codex app-server": case "Codex CLI":check=Workspace.Configured(codex,"config.toml","CODEX_HOME");break;
                    case "Node REPL":check=Workspace.Configured(codex,"cua-window.mjs","CODEX_HOME");break;
                }
                if(check!=null)Test(row,ctx,check,false,1,"读取配置或模块",row.Role=="Claude Code");
                if(row.Role=="DSH Runner" || row.Role=="DSH Core")
                    Test(row,ctx,Workspace.Configured(Path.Combine(home,".dsh"),"","AGENTHUB_DSH_HOME","DSH_HOME"),true,2,"主目录新建文件");
                if(row.Role=="DSH MCP")
                    Test(row,ctx,row.EntryPoint,false,1,"加载 MCP 入口");
                if(row.Role=="Pi" || row.Role=="Orca Daemon")
                    Test(row,ctx,Workspace.Configured(Path.Combine(local,@"Programs\Orca"),@"resources\bin\orca.exe","AGENTHUB_ORCA_HOME"),false,32,"执行 Orca CLI");
            }finally{AuthzFreeContext(ctx);}
        }
    }
}
