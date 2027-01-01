#if !HUB_READONLY
#error This file requires HUB_READONLY. Do not include activation code.
#endif
#if !HUB_ELEVATED_CHECK
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security;
using System.Threading;

namespace AdminLauncher
{
    // Compiled into the dashboard probe and pane, and separately into the
    // Framework checker. Expose typed identity evidence without paths or arguments.
    public static class ReadOnlyCheck
    {
        internal sealed class Link
        {
            public int Pid { get; set; }
            public int ParentPid { get; set; }
            public int DesktopPid { get; set; }
            public long Born { get; set; }
            public string Role { get; set; }
            public bool? Elevated { get; set; }
            public bool PackageVerified { get; set; }
            public bool NoArguments { get; set; }
        }

        internal sealed class Summary
        {
            public Link[] Links { get; set; }
            public int[] Hidden { get; set; }
            public bool Complete { get; set; }
            public string State { get; set; }
            public string Title { get; set; }
            public string Primary { get; set; }
            public string Secondary { get; set; }
            public string[] Details { get; set; }
            public bool ObserverLimited { get; set; }
            public bool Elevated { get; set; }
        }

        internal static bool IsElevated()
        {
            using (Process self = Process.GetCurrentProcess())
                return ProcessInspector.ReadElevation(self.Handle) == ProcessInspector.Token.Elevated;
        }

        internal static Result Sample(Func<DesktopPackage, Snapshot> capture)
        {
            try
            {
                if (!ProcessInspector.SameDesktopUser()) return new Result(Status.UserMismatch);
                DesktopPackage package = PackageLocator.FindVerifiedPackage();
                if (package == null) return new Result(Status.Missing);
                Snapshot first = capture(package);
                if (!first.Running && !first.Ambiguous) return new Result(Status.NotRunning, first);
                if (first.Standard) return ClassifyKnownAccess(first);
                Thread.Sleep(first.Verified ? 300 : 650);
                Snapshot last = capture(package);
                if (last.Standard) return ClassifyKnownAccess(last);
                if (last.SameServers(first))
                {
                    if (last.Identity == DesktopIdentity.Verified) return new Result(Status.Verified, last);
                    if (last.Identity == DesktopIdentity.None || last.Identity == DesktopIdentity.Mismatch)
                        return new Result(Status.IdentityMismatch, last);
                }
                return new Result(Status.Unknown, last);
            }
            catch (UnauthorizedAccessException) { return new Result(Status.AccessDenied); }
            catch (SecurityException) { return new Result(Status.Untrusted); }
            catch (InvalidOperationException) { return new Result(Status.Unsupported); }
            catch (Exception ex)
            {
                if (ex.HResult == unchecked((int)0x80041003) || ex.HResult == unchecked((int)0x80070005))
                    return new Result(Status.AccessDenied);
                return new Result(Status.Unknown, new Snapshot { InventoryUnavailable = true });
            }
        }

        private static Result ClassifyKnownAccess(Snapshot state)
        {
            return new Result(state.HiddenFields || state.AccessDenied || state.Ambiguous ?
                Status.Unknown : Status.Standard, state);
        }

        internal static Summary Describe(Result result, UacSetting policy, bool elevated)
        {
            Snapshot state = result.State;
            bool hidden = result.Code == Status.AccessDenied || state.AccessDenied ||
                state.HiddenFields || state.HiddenCandidates.Count != 0;
            var output = new Summary { Elevated = elevated, ObserverLimited = hidden && !elevated,
                State = "warning", Title = "待核实" };
            string identity = state.Identity == DesktopIdentity.Verified ? "MSIX 身份匹配" :
                state.Identity == DesktopIdentity.Mismatch ? "MSIX 身份不匹配" :
                state.Identity == DesktopIdentity.None ? "无包身份" : "包身份未确认";
            string uac = policy == UacSetting.Disabled ? "UAC 配置为关闭" :
                policy == UacSetting.SilentAdmins ? "管理员提权免提示" :
                policy == UacSetting.PromptPolicy ? "已配置提示策略" : "UAC 策略未知";
            output.Secondary = identity + "  ·  " + uac;
            if (hidden && state.Identity == DesktopIdentity.Verified)
                output.Secondary = "可见实例 MSIX 匹配  ·  " + uac;
            string reason;
            if (hidden)
            {
                output.Title = output.ObserverLimited ? "可见性受限" : "读取受限";
                output.Primary = output.ObserverLimited ? "普通检查器看不到完整进程信息" : "管理员检查器仍无法读取完整信息";
                reason = output.ObserverLimited ? "可用管理员权限只读复查，当前结果无法判断应用是否已提权。" :
                    "部分字段或令牌不可读。请检查访问策略和 WMI 服务。";
                if (state.Standard)
                {
                    output.Primary = "已见普通权限进程，其他候选未核实";
                    reason = output.ObserverLimited ? "可见进程中已确认普通权限，建议管理员只读复查其余候选。" :
                        "可见进程中已确认普通权限，其他候选的权限仍无法核实。";
                }
            }
            else switch (result.Code)
            {
                case Status.Verified:
                    output.State = "ok";
                    output.Title = "已验证";
                    output.Primary = "桌面端与 Codex 后端已提权";
                    reason = "连续两次核对了相同的桌面端和后端，桌面端包身份匹配。";
                    break;
                case Status.Standard:
                    output.State = "ok";
                    bool mixed = state.Rows.Any(row => row.Elevated == true);
                    output.Title = mixed ? "权限混合" : "普通权限";
                    output.Primary = mixed ? "同时检测到管理员和普通权限进程" : "已确认关联进程使用普通权限";
                    reason = mixed ? "请按桌面 PID 核对各条进程链，复查不会改变任何进程的权限。" :
                        "已读取到普通权限令牌。复查不会改变正在运行的进程权限。";
                    break;
                case Status.Missing:
                case Status.NotRunning:
                    output.State = "idle";
                    output.Title = result.Code == Status.Missing ? "未安装" : "未运行";
                    output.Primary = result.Code == Status.Missing ? "未找到支持的商店包" : "未检测到 ChatGPT 桌面端";
                    reason = "如需启动，请使用下方管理操作。";
                    break;
                case Status.Untrusted:
                    output.Primary = "无法离线验证商店来源或签名";
                    reason = "检查仅使用本地证书缓存。请核对商店安装状态。";
                    break;
                case Status.Unsupported:
                    output.Title = "待适配";
                    output.Primary = "桌面安装结构暂时无法识别";
                    reason = "请等待商店更新完成后再检查。";
                    break;
                case Status.UserMismatch:
                    output.Primary = "无法核对当前桌面账户";
                    reason = "请确认检查器与桌面处于同一 Windows 账户。";
                    break;
                case Status.IdentityMismatch:
                    output.Primary = "桌面包身份缺失或不匹配";
                    reason = "进程的管理员权限和应用包身份需分别核对。";
                    break;
                default:
                    output.Primary = state.InventoryUnavailable ? "进程清单暂不可用" :
                        !state.Has("app-server") ? "尚未识别完整的 Codex 进程链" : "进程状态或身份尚未稳定";
                    reason = "请等待桌面与 Codex 就绪后再检查。应用结构变化也可能影响识别。";
                    break;
            }
            var details = new List<string> { reason, elevated ? "检查器权限：管理员" : "检查器权限：普通" };
            foreach (int id in state.HiddenCandidates.OrderBy(pid => pid))
                details.Add("未核实桌面候选 PID " + id + "  ·  无法确认账户、映像、启动参数或令牌");
            foreach (var chain in state.Rows.GroupBy(row => row.DesktopPid))
            {
                var desktop = chain.FirstOrDefault(row => row.Role == "desktop");
                if (desktop == null) continue;
                details.Add("桌面 PID " + desktop.Pid + "  ·  " + Access(desktop));
                var bridges = new HashSet<int>();
                foreach (var row in chain)
                {
                    if (row.Role != "app-server" && row.Role != "exec-server" &&
                        row.Role != "pwsh" && row.Role != "powershell") continue;
                    if (row.ParentPid != desktop.Pid && !chain.Any(x => x.Pid == row.ParentPid) &&
                        bridges.Add(row.ParentPid))
                        details.Add("    " + desktop.Pid + " → utility " + row.ParentPid);
                    details.Add("    " + row.ParentPid + " → " + row.Role + " " + row.Pid + "  ·  " + Access(row));
                }
            }
            details.Add("只读检查，未启动、关闭或重启 ChatGPT。");
            output.Links = state.Rows.Select(row => new Link {
                Pid = row.Pid, ParentPid = row.ParentPid, DesktopPid = row.DesktopPid, Role = row.Role,
                Elevated = row.Elevated, Born = row.Born, NoArguments = row.NoArguments,
                PackageVerified = row.Identity == DesktopIdentity.Verified
            }).ToArray();
            output.Hidden = state.HiddenCandidates.OrderBy(id => id).ToArray();
            output.Complete = !hidden && !state.Ambiguous && !state.InventoryUnavailable &&
                (result.Code == Status.Verified || result.Code == Status.Standard) &&
                state.Identity == DesktopIdentity.Verified && output.Links.All(link => link.Born > 0 && link.Elevated.HasValue);
            if (output.Links.Count(link => link.Role == "desktop") > 1) {
                details.Add("检测到多个桌面实例。请在 ChatGPT 页打开实例管理，核对各自来源与占用。");
                output.State = "warning";
                if (!hidden && output.Title != "权限混合") output.Title = "多个实例";
            }
            output.Details = details.ToArray();
            return output;
        }

        private static string Access(ProcessRow row)
        {
            return row.Elevated == true ? "管理员" : row.Elevated == false ? "普通权限" : "权限未确认";
        }

#if HUB_ELEVATED_CHECK
        public static string Json()
        {
            var summary = Describe(Sample(ProcessInspector.Capture), UacPolicy.Read(), IsElevated());
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(summary);
        }
#endif
    }
}
