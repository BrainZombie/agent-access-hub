using System;
using System.IO;

namespace AgentPermissions {
    // Shared by both the .NET Framework monitor and the .NET desktop pane.
    internal static class Workspace {
        public const string Key="AGENTHUB_WORKSPACE";
        public static string Initial(){
            return Configured(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"",Key);
        }
        internal static string Configured(string fallback,string relative,params string[] variables){
            string folder=fallback;
            foreach(string name in variables){
                string value=Environment.GetEnvironmentVariable(name)??"";
                if(value.Length==0)continue;
                folder=value.Trim(' ','"');
                break;
            }
            if(!LocalTarget(folder))return "";
            try{return Path.GetFullPath(Path.Combine(folder,relative));}
            catch(Exception){return "";}
        }
        internal static string Guard(){
            return Configured(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Codex-CUA-Compatibility"),"guard.py","AGENTHUB_CUA_HOME");
        }
        internal static bool LocalTarget(string path){
            if(String.IsNullOrWhiteSpace(path) || path.Length<3 || path[1]!=':' ||
               (path[2]!='\\' && path[2]!='/'))return false;
            try{
                DriveType type=new DriveInfo(path.Substring(0,3)).DriveType;
                return type==DriveType.Fixed || type==DriveType.Removable || type==DriveType.Ram;
            }catch(Exception){return false;}
        }
        // Verify from root to leaf. Never follow a junction to a remote share or open a file.
        internal static bool DirectoryOnly(string path,out string folder){
            bool denied;
            return DirectoryOnly(path,out folder,out denied);
        }
        internal static bool DirectoryOnly(string path,out string folder,out bool denied){
            denied=false;
            folder="";
            if(!LocalTarget(path))return false;
            try{
                string full=Path.GetFullPath(path);
                string current=full.Substring(0,3);
                if(!Directory.Exists(current))return false;
                foreach(string part in full.Substring(3).Split('\\')){
                    if(part.Length==0)continue;
                    if(part.Contains(":") || part.EndsWith(".") || part.EndsWith(" "))return false;
                    current=Path.Combine(current,part);
                    var attributes=File.GetAttributes(current);
                    if((attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)return false;
                }
                folder=current;
                return true;
            }catch(Exception ex){
                denied=ex is UnauthorizedAccessException || ex is System.Security.SecurityException;
                return false;
            }
        }
    }
}
