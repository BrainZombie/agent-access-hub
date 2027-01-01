using System.Text.Json;

// Only this closed set crosses the desktop boundary. Never return raw CLI output.
internal enum LoginStatus : byte { Unavailable, SignedIn, SignedOut, ApiKey, Unrecognized, Untrusted, Missing, Custom }

internal static class LoginEvidence
{
    public static LoginStatus Parse(string id,int exit,string stdout,string stderr)
    {
        if(id=="Claude"){
            try{
                using var doc=JsonDocument.Parse(stdout);
                if(doc.RootElement.ValueKind==JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("loggedIn",out var flag)){
                    if(flag.ValueKind==JsonValueKind.False && exit==1)return LoginStatus.SignedOut;
                    if(flag.ValueKind==JsonValueKind.True && exit==0){
                        if(!doc.RootElement.TryGetProperty("authMethod",out var method))return LoginStatus.SignedIn;
                        if(method.ValueKind!=JsonValueKind.String)return LoginStatus.Unrecognized;
                        return method.GetString() switch{
                            "claude.ai" or "console" or "oauth" => LoginStatus.SignedIn,
                            "api_key" or "apiKey" or "api-key" or "apiKeyHelper" or "auth_token" => LoginStatus.ApiKey,
                            _=>LoginStatus.Unrecognized
                        };
                    }
                }
            }catch(JsonException){}
        }
        if(id=="ChatGPT"){
            var lines=(stdout+"\n"+stderr).Split(new[]{'\r','\n'},StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            if(lines.Length==1){
                if(exit==0 && lines[0]=="Logged in using ChatGPT")return LoginStatus.SignedIn;
                if(exit==0 && lines[0].StartsWith("Logged in using an API key",StringComparison.Ordinal))return LoginStatus.ApiKey;
                if(exit==1 && lines[0]=="Not logged in")return LoginStatus.SignedOut;
            }
        }
        return LoginStatus.Unrecognized;
    }
    public static Readiness Merge(this LoginStatus state,Readiness current,string id,DateTime time)
    {
        var label=(id=="ChatGPT"?"Codex CLI（不代表桌面账号）":"Claude Code CLI")+" · "+time.ToString("HH:mm:ss");
        var login=state switch{
            LoginStatus.SignedIn=>Signal.Yes(label+" 状态命令确认"),
            LoginStatus.SignedOut=>Signal.No(label+" 明确返回未登录"),
            LoginStatus.ApiKey=>Signal.Part(label+" 报告密钥或令牌方式，未验证有效性"),
            LoginStatus.Unrecognized=>Signal.Unknown("CLI 返回格式或退出码不匹配，等待适配"),
            LoginStatus.Untrusted=>Signal.Unknown("本机未能核实文件路径或发行者，未执行"),
            LoginStatus.Missing=>Signal.Unknown("未找到支持的独立 CLI，未执行"),
            LoginStatus.Custom=>Signal.Unknown("自定义入口或配置与普通桌面范围不一致，已跳过"),
            _=>Signal.Unknown("普通桌面检查未完成，可从同一账户的普通终端复查")
        };
        if(state is not (LoginStatus.SignedIn or LoginStatus.SignedOut or LoginStatus.ApiKey))
            return current with {authentication=login};
        return current with {authentication=login,
            availability=Signal.Part("本机 CLI 状态命令可用，未验证模型调用")};
    }
}
