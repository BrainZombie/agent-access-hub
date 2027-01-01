using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace AgentPermissions {
    // Only identify known executable names and runtime entry points. No external plugins are executed.
    internal static class Detectors {
        static readonly Dictionary<string,string> Simple=new Dictionary<string,string>{
            {"orca-terminal-host.exe","Orca Terminal"},{"orca-sidecar.exe","Orca Sidecar"},
            {"codex-computer-use.exe","Codex CUA"},{"codex-computer-use-swift.exe","Codex CUA"},
            {"node_repl.exe","Node REPL"},{"codex-code-mode-host.exe","Codex Code Mode"},
            {"dsh-cua-windows.exe","DSH CUA"},{"dsh.exe","DSH CLI"},{"claude.exe","Claude Code"},
            {"pi.exe","Pi"},{"omp.exe","OMP CLI"},{"opencode.exe","OpenCode"},{"gemini.exe","Gemini CLI"}
        };
        static readonly Dictionary<string,string> Desktop=new Dictionary<string,string>{
            {"chatgpt.exe","ChatGPT"},{"orca.exe","Orca"},{"deepseek harness.exe","DeepSeek Harness"},
            {"claude desktop.exe","Claude Desktop"},{"omp studio.exe","OMP Studio"}
        };
        public static readonly HashSet<string> Candidates=new HashSet<string>(
            Simple.Keys.Concat(Desktop.Keys).Concat(new[]{"node.exe","bun.exe","codex.exe","pythonw.exe"}));
        internal static string Scope(string name){
            foreach(string scope in new[]{"Permissions","Shell","Orca","Pi","Claude","Dsh","Cua","ChatGPT","Omp","Codex","OpenCode","Gemini","Strata","Comfy"})
                if(String.Equals(name,scope,StringComparison.OrdinalIgnoreCase))return scope;
            throw new ArgumentException("不支持的权限范围","name");
        }
        internal static bool Matches(string role,string scope){
            if(role==null)return false;
            switch(scope){
                case "Permissions":return true;
                case "ChatGPT":return role.StartsWith("ChatGPT")||role.StartsWith("Codex")||role.StartsWith("CUA Guard")||role=="Node REPL";
                case "Codex":return role.StartsWith("Codex")||role=="Node REPL";
                case "Cua":return role.Contains("CUA")||role=="Node REPL";
                case "Dsh":return role.StartsWith("DeepSeek Harness")||role.StartsWith("DSH");
                case "Omp":return role=="OMP Studio"||role=="OMP Studio (?)"||role=="OMP Studio Host";
                case "Shell":return false;
                default:return role.StartsWith(scope,StringComparison.Ordinal);
            }
        }
        internal static bool MayMatch(string image,string scope){
            if(scope=="Strata" || scope=="Comfy")
                return image=="python.exe"||image=="python3.exe"||image=="pythonw.exe";
            if(!Candidates.Contains(image))return false;
            if(scope=="Permissions" || scope=="Shell")return true;
            if(scope=="Omp")return image=="omp studio.exe"||image=="node.exe";
            if(image=="node.exe" || image=="bun.exe")return scope!="Cua" && scope!="Orca";
            if(image=="pythonw.exe")return scope=="Cua"||scope=="ChatGPT";
            return Matches(Classify(image,new string[0]),scope);
        }
        internal static string Entry(string[] a){
            return a.Skip(1).FirstOrDefault(s=>!s.StartsWith("-"));
        }
        internal static string Dedicated(string image){
            string role;
            if(Simple.TryGetValue(image,out role)&&image!="claude.exe")return role;
            if(Desktop.ContainsKey(image)||image=="codex.exe"||image=="claude.exe")
                return Classify(image,new string[0]);
            return null;
        }
        internal static string RuntimeFilter(string scope){
            string marker;
            switch(scope){
                case "Pi":marker="pi-coding-agent";break;
                case "Claude":marker="anthropic-ai%claude-code";break;
                case "Dsh":marker="dsh-plugin-mcp%server.mjs";break;
                case "Omp":marker="web%host.mjs";break;
                default:return "";
            }
            return " AND ((Name <> 'node.exe' AND Name <> 'bun.exe') OR CommandLine LIKE '%"+marker+"%')";
        }
        static string StudioPath(string part){
            return Workspace.Configured(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\OMP Studio"),part,"AGENTHUB_OMP_HOME");
        }
        static bool SamePath(string file,string expected){
            return !String.IsNullOrEmpty(file)&&!String.IsNullOrEmpty(expected)&&
                String.Equals(file.Replace('/','\\'),expected,StringComparison.OrdinalIgnoreCase);
        }
        internal static string Studio(string image,string exe,string[] args){
            if(image=="omp studio.exe"){
                if(String.IsNullOrWhiteSpace(exe))return "OMP Studio (?)";
                string installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Programs\OMP Studio\OMP Studio.exe");
                if(!SamePath(exe,StudioPath("OMP Studio.exe"))&&!SamePath(exe,installed))return null;
                return Classify(image,args);
            }
            if(image!="node.exe"||args.Length<2||!SamePath(exe,StudioPath(@"node\node.exe")))return null;
            // The Studio launcher passes the full entry path as the first argument.
            return SamePath(args[1],StudioPath(@"web\host.mjs"))?"OMP Studio Host":null;
        }
        // Match only the script argument, never a string embedded in Python
        // source, a module name, or a later argument of another application.
        internal static string Service(string scope,string[] a){
            int i=1;
            while(i<a.Length && a[i].StartsWith("-")){
                string option=a[i++];
                if(option=="--")break;
                if(option.Length<2 || option.Skip(1).Any(c=>"seibuox".IndexOf(c)<0))return null;
            }
            if(i>=a.Length)return null;
            string script=a[i].Replace('\\','/').ToLowerInvariant();
            if(scope=="Strata"){
                if((script=="strata.py"||script.EndsWith("/strata.py",StringComparison.Ordinal)) &&
                   i+1<a.Length && a[i+1]=="serve")return "Strata serve";
            }else if(scope=="Comfy"){
                if(script=="comfyui/main.py"||script.EndsWith("/comfyui/main.py",StringComparison.Ordinal))return "ComfyUI";
                string custom=Workspace.Configured("","main.py","AGENTHUB_COMFY_HOME");
                if(custom.Length>0 && String.Equals(script,custom.Replace('\\','/'),StringComparison.OrdinalIgnoreCase))return "ComfyUI";
            }
            return null;
        }
        public static string Classify(string name,string[] a) {
            string role;
            if(a.Length==0 && name=="codex.exe")return "Codex (?)";
            if(a.Length==0 && name=="claude.exe")return "Claude (?)";
            if(name=="pythonw.exe"){
                string entry=Workspace.Guard().ToLowerInvariant();
                if(entry.Length>0 && a.Length>=3 && a[a.Length-2].Replace('/','\\')==entry){
                    if(a.Last()=="--watch")return "CUA Guard Watch";
                    if(a.Last()=="--worker")return "CUA Guard Worker";
                }
                return null;
            }
            if(name=="claude.exe" && a.Any(arg=>arg.StartsWith("--type=")))return null;
            if(name=="claude.exe" && a.Length>0 && (a[0].Contains(@"\windowsapps\claude") || a[0].Contains(@"\appdata\local\anthropicclaude\")))return "Claude Desktop";
            if(Simple.TryGetValue(name,out role)) return role;
            if(name=="codex.exe") {
                for(int i=1;i<a.Length;i++){
                    string arg=a[i];
                    if(arg=="-c" || arg=="--config" || arg=="--enable" || arg=="--disable"){i++;continue;}
                    if(arg=="exec-server"||arg=="app-server") return "Codex "+arg;
                    if(!arg.StartsWith("-"))break;
                }
                return "Codex CLI";
            }
            if(Desktop.TryGetValue(name,out role)){
                if(a.Length==0) return role+" (?)";
                if(a.Any(x=>x.StartsWith("--type="))) return null;
                if(name=="deepseek harness.exe"){
                    if(a.Skip(1).Any(x=>x.EndsWith("stdio-startup-guard.js"))) return "DSH stdio";
                    if(a.Skip(1).Any(x=>x.EndsWith("runner.js")) && a.Contains("--serve")) return "DSH Runner";
                    if(a.Contains("--expose-internals")) return "DSH Core";
                }
                if(name=="orca.exe"){
                    if(a.Skip(1).Any(x=>x.EndsWith(@"\daemon-entry.js")||x.EndsWith("/daemon-entry.js"))) return "Orca Daemon";
                    if(a[0].Replace('/','\\').EndsWith(@"\bin\orca.exe") || a.Contains("--orca-cli")) return null;
                }
                return role;
            }
            if(name!="node.exe" && name!="bun.exe") return null;
            string file=Entry(a);
            if(String.IsNullOrEmpty(file)) return null;
            file=file.Replace('\\','/');
            if(file.EndsWith("/dsh-plugin-mcp/server.mjs")) return "DSH MCP";
            if(file.Contains("/pi-coding-agent/")) return "Pi";
            if(file.Contains("/oh-my-pi/") || file.Contains("/@oh-my-pi/")) return "OMP CLI";
            if(file.Contains("/@anthropic-ai/claude-code/")) return "Claude Code";
            if(file.Contains("/@google/gemini-cli/")) return "Gemini CLI";
            if(file.Contains("/@openai/codex/")) return "Codex Launcher";
            if(file.Contains("/opencode-ai/")) return "OpenCode";
            return null;
        }
    }
}
