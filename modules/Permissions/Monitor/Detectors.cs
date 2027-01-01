using System;
using System.Collections.Generic;
using System.Linq;

namespace AgentPermissions {
    // Only identify known executable names and runtime entry points. No external plugins are executed.
    internal static class Detectors {
        static readonly Dictionary<string,string> Simple=new Dictionary<string,string>{
            {"orca-terminal-host.exe","Orca Terminal"},{"orca-sidecar.exe","Orca Sidecar"},
            {"codex-computer-use.exe","Codex CUA"},{"codex-computer-use-swift.exe","Codex CUA"},
            {"node_repl.exe","Node REPL"},{"codex-code-mode-host.exe","Codex Code Mode"},
            {"dsh-cua-windows.exe","DSH CUA"},{"dsh.exe","DSH CLI"},{"claude.exe","Claude Code"},
            {"pi.exe","Pi"},{"omp.exe","OMP"},{"opencode.exe","OpenCode"},{"gemini.exe","Gemini CLI"}
        };
        static readonly Dictionary<string,string> Desktop=new Dictionary<string,string>{
            {"chatgpt.exe","ChatGPT"},{"orca.exe","Orca"},{"deepseek harness.exe","DeepSeek Harness"},
            {"claude desktop.exe","Claude Desktop"}
        };
        public static readonly HashSet<string> Candidates=new HashSet<string>(
            Simple.Keys.Concat(Desktop.Keys).Concat(new[]{"node.exe","bun.exe","codex.exe","pythonw.exe"}));
        internal static string Entry(string[] a){
            return a.Skip(1).FirstOrDefault(s=>!s.StartsWith("-"));
        }
        public static string Classify(string name,string[] a) {
            string role;
            if(name=="pythonw.exe"){
                string entry=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Codex-CUA-Compatibility\guard.py").ToLowerInvariant();
                if(a.Length>=3 && a[a.Length-2].Replace('/','\\')==entry){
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
            if(file.Contains("/oh-my-pi/") || file.Contains("/@oh-my-pi/")) return "OMP";
            if(file.Contains("/@anthropic-ai/claude-code/")) return "Claude Code";
            if(file.Contains("/@google/gemini-cli/")) return "Gemini CLI";
            if(file.Contains("/@openai/codex/")) return "Codex Launcher";
            if(file.Contains("/opencode-ai/")) return "OpenCode";
            return null;
        }
    }
}
