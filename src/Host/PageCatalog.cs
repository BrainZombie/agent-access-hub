// The pane loader and navigation use the same closed list. No probe can set a DLL path.
internal sealed record PageCatalog(string Id, string Title, string Caption, string Icon, int MinWidth, int MinHeight)
{
    public static readonly PageCatalog[] All = [
        new("Strata","Strata","Strata   /   模型与资源","\uE7F8",740,570),
        new("Comfy","ComfyUI","ComfyUI   /   实例与队列","\uE91B",680,480),
        new("Coordination","资源调度","资源调度   /   预演与协作","\uE8F1",750,550),
        new("Omp","OMP Studio","OMP Studio   /   运行与维护","\uE756",680,480),
        new("ChatGPT","ChatGPT","ChatGPT   /   启动与权限","\uE8BD",520,650),
        new("Permissions","进程权限","Windows   /   进程与执行链","\uE72E",880,480)
    ];

    public static int IndexFor(Definition d)
    {
        string? id = d.Target switch {
            "monitor" => "Permissions", "launcher" => "ChatGPT", "panel" => d.Id, _ => null
        };
        return Array.FindIndex(All, p=>p.Id==id);
    }
}
