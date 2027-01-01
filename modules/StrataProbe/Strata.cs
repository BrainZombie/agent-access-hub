using StrataOps.Core;
internal static class Module
{
    public static Task<Reading> Sample()
    {
        var paths=OpsPaths.Default;
        var a=new ProfileStore(paths).ReadActiveState();
        int port=a!=null && PortRules.IsValid(a.Port)?a.Port:PortRules.Default;
        var s=new StrataController(paths).GetSnapshot(port);
        var context=s.Status?.NativeContext ?? s.Health?.MaxContext;
        string size=context.HasValue?(context%1024==0?$"{context/1024}K":context.ToString()!):"未知";
        string? model=s.Status?.Model??s.Health?.Model;
        bool loaded=s.Status?.Loaded==true || s.Health?.Loaded==true;
        bool busy=s.Status?.InFlight>0;
        bool changed=loaded && (s.Status?.InFlight is null || s.Health?.Loaded!=true || s.Status?.Loaded!=true ||
            string.IsNullOrWhiteSpace(model)||s.Health.Model!=s.Status.Model);
        string vram=s.Vram is {TotalMib:>0} g?$"显存 {g.UsedMib/1024:0.0} / {g.TotalMib/1024:0.0} GiB":"显存未知";
        string pid=$"端口 {port}  ·  PID {s.Listener?.Pid??s.Status?.EnginePid}";
        Reading data=!s.PortOpen?new("idle","未运行","未发现监听服务",$"检测端口 {port}",[])
            : (s.Status==null && s.Health==null) ? new("warning","未确认","端口已监听，接口未确认",pid,[])
            : changed ? new("warning","待适配",model??"服务状态不完整","模型信息或忙闲无法交叉验证 · 只读",[pid,"等待服务恢复或更新接口适配。"])
            : new(s.IsElevationMismatch?"warning":!loaded || busy?"busy":"ok",
                s.IsElevationMismatch?"权限差异":!loaded?"加载中":busy?"推理中":"已加载",
                model??"未报告模型名称",$"上下文 {size}  ·  {vram}",
                [pid, "模型  ·  "+model,"上下文  ·  "+size,vram, s.IsManagedStrata?"Strata 面板托管":"外部进程或归属未知",s.CanControl?"当前状态支持管理":"只读或操作受限"]);
        return Task.FromResult(data with {readiness=new(
            File.Exists(Path.Combine(paths.DefaultControlDir,"strata.py")) ? Signal.Part("发现本机引擎脚本") :
                loaded ? Signal.Part("检测到服务，未核实安装位置") : Signal.Unknown("未定位默认引擎"),
            File.Exists(paths.ProfilesConfigPath)?Signal.Part("发现配置清单，未验证所选模型"):Signal.Unknown("未见面板配置清单"),
            Signal.NA("本机引擎状态不要求账号登录"),
            s.PortOpen && loaded && !changed?Signal.Yes("状态与健康接口一致，模型已加载，未试推理"):Signal.Unknown("未确认模型已加载"))});
    }
}
