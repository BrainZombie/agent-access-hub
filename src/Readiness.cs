// Optional schema-1 extension. Absence of a signal is distinct from a negative response.
internal record Signal(string state, string reason)
{
    public static Signal Yes(string reason) => new("yes",reason);
    public static Signal No(string reason) => new("no",reason);
    public static Signal Part(string reason) => new("partial",reason);
    public static Signal Unknown(string reason) => new("unknown",reason);
    public static Signal NA(string reason) => new("not_applicable",reason);
    public bool Valid() => (state is "yes" or "no" or "partial" or "unknown" or "not_applicable")
        && !string.IsNullOrWhiteSpace(reason) && reason.Length<=180 && !reason.Any(char.IsControl);
}

internal record Readiness(Signal installation, Signal configuration, Signal authentication, Signal availability)
{
    public static Signal NoLogin => Signal.Unknown("未调用登录接口，不从进程和凭据文件推断");
    public static Signal NotTested => Signal.Unknown("未验证实际任务，未发送模型请求");
    public bool Valid() => new[]{installation,configuration,authentication,availability}.All(s=>s?.Valid()==true);
    static string Label(Signal signal,string yes,string no) => signal.state switch
    {
        "yes"=>yes, "no"=>no, "partial"=>"部分确认", "not_applicable"=>"不适用", _=>"未确认"
    };
    public string[] Summary() => [
        Label(installation,"已安装","未安装"), Label(configuration,"已配置","未配置"),
        Label(authentication,"已登录","未登录"), Label(availability,"已验证","不可用")
    ];
    public string[] Lines() => [
        "安装    "+Label(installation,"已安装","未安装")+"  ·  "+installation.reason,
        "配置    "+Label(configuration,"已配置","未配置")+"  ·  "+configuration.reason,
        "登录    "+Label(authentication,"已登录","未登录")+"  ·  "+authentication.reason,
        "可用    "+Label(availability,"已验证","不可用")+"  ·  "+availability.reason
    ];
}
