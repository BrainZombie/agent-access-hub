#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace AdminLauncher;

// Shared by the overview and the embedded workspace. A probe never imports this file.
internal enum DesktopAction { Admin, Standard, Direct, Check, Identity, Recover }
internal sealed record DesktopReply(bool Success, string Text);
internal static class DesktopCommands
{
    internal static string Argument(DesktopAction action) => action switch {
        DesktopAction.Admin => "--launch-admin", DesktopAction.Standard => "--launch-standard",
        DesktopAction.Direct => "--direct", DesktopAction.Check => "--check",
        DesktopAction.Identity => "--check-msix", DesktopAction.Recover => "--ensure-compat",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static Task<DesktopReply> Run(DesktopAction action) => Task.Run(async () => {
        try {
            using var identity=WindowsIdentity.GetCurrent();
            if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return new DesktopReply(false,"需要从管理员面板发起。");
            using var file=TrustedLauncher.Open();
            using var process=Process.Start(new ProcessStartInfo(file.Name,Argument(action)) {
                UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=Path.GetDirectoryName(file.Name)!
            }) ?? throw new InvalidOperationException();
            // A late result must never trigger a retry or terminate an application.
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
            return Explain(action,process.ExitCode);
        }
        catch(TimeoutException){return new DesktopReply(false,"等待超时，请先刷新状态，未自动重试。");}
        catch(SecurityException){return new DesktopReply(false,"启动组件校验失败，请重新解压完整包。");}
        catch(Win32Exception e){return new DesktopReply(false,"Windows 未能启动组件 · "+e.NativeErrorCode);}
        catch{return new DesktopReply(false,"未能确认结果，请检查本机安装。");}
    });

    internal static DesktopReply Explain(DesktopAction action,int code)
    {
        if(code==0 && action==DesktopAction.Recover)return new(true,"已请求恢复，监控状态请查看系统信息。");
        if((code==0 && action==DesktopAction.Standard) || (code==18 && action!=DesktopAction.Standard))
            return new(false,"返回权限与请求不符，请刷新核对。");
        string message=code switch{
            0 => "已确认管理员权限", 1 => "检测到普通权限进程", 2 => "未确认进程状态，请刷新核对",
            3 => "未检测到桌面应用", 4 => "启动组件权限不足", 5 => "已有启动或检查操作，请稍后刷新",
            6 => "未找到商店版 ChatGPT", 7 => "商店包校验失败", 8 => "安装结构不兼容或正在更新",
            9 => "启动失败", 10 => "无法核实桌面账户", 11 => "Windows 拒绝启动",
            12 => "桌面端包身份缺失或不匹配", 13 => "包专用别名校验失败，未自动重试",
            14 => "监控未启用、组件缺失或已暂停", 15 => "无法确认普通权限桌面",
            16 => "监控请求未确认", 17 => "已在运行，未重复启动。切换权限请先保存并从托盘退出",
            18 => "已确认普通权限及应用包身份", 19 => "实际权限与请求不一致，请核对进程链",
            20 => "没有可用的同账户普通桌面，已取消", 64 => "启动组件版本不匹配",
            1223 => "已取消", _ => "无法识别启动组件返回的状态"
        };
        return new(code is 0 or 18,message);
    }
}
