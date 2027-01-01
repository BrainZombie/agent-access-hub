using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text;
using AdminLauncher;
using Microsoft.Win32.SafeHandles;
using Link = AdminLauncher.ReadOnlyCheck.Link;

namespace AIHub;

// This file is compiled only in the interactive pane, never the runas reader.
internal static class InstanceChecks
{
    internal sealed record Origin(string Name, bool NotificationService, string Note, bool ToastMatched = false);
    internal sealed record Branch(int[] Members, string Stamp, string Block);
    internal const string NoProof = "进程身份或访问范围未核实，已锁定";
    internal static bool SameBirth(long actual, long expected) =>
        actual > 0 && expected > 0 && Math.Abs(actual - expected) < 10;

    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle handle, out long born, out long end, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int pid, out int session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags, StringBuilder path, ref int size);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr data);
    delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    // Post exactly one WM_CLOSE to the selected desktop's own hidden window. Never broadcast to a process tree.
    internal static bool RequestExit(int pid)
    {
        IntPtr best=IntPtr.Zero;
        int rank=0;
        bool visible=false;
        bool complete=EnumWindows((window, _) => {
            if(GetWindowThreadProcessId(window,out int owner)==0 || owner!=pid) return true;
            if(IsWindowVisible(window)){ visible=true; return true; }
            if(GetWindow(window,4)!=IntPtr.Zero) return true; // GW_OWNER
            var name=new StringBuilder(256);
            if(GetClassName(window,name,name.Capacity)==0)return true;
            string kind=name.ToString();
            int score=kind=="Chrome_WidgetWin_1"?3:kind=="Chrome_WidgetWin_0"?2:
                kind.StartsWith("WindowsForms10.Window.",StringComparison.Ordinal)?1:0;
            if(score>rank){ best=window; rank=score; }
            return true;
        },IntPtr.Zero);
        return complete && !visible && best!=IntPtr.Zero && !IsWindowVisible(best) &&
            GetWindowThreadProcessId(best,out int owner)!=0 && owner==pid &&
            PostMessage(best,0x10,IntPtr.Zero,IntPtr.Zero);
    }

    static long Created(SafeProcessHandle handle)
    {
        if (handle.IsInvalid || !GetProcessTimes(handle, out var born, out var end, out _, out _) || end != 0)
            throw new InvalidOperationException(NoProof);
        return born;
    }
    static string Image(SafeProcessHandle handle)
    {
        int n = 32768;
        var path = new StringBuilder(n);
        return QueryFullProcessImageName(handle, 0, path, ref n) ? path.ToString() : "";
    }
    internal static bool Visible(int pid)
    {
        bool visible = false;
        if (!EnumWindows((hwnd, _) => {
            if (IsWindowVisible(hwnd) && GetWindowThreadProcessId(hwnd, out int owner) != 0 && owner == pid)
                visible = true;
            return true;
        }, IntPtr.Zero)) throw new InvalidOperationException("无法确认目标窗口状态");
        return visible;
    }

    // Open with query-only rights. Keep the birth check and the token check on the SAME handle.
    internal static void ValidateRoot(Link root, DesktopPackage package, SafeProcessHandle pinned = null, bool reviewedKeeper = false)
    {
        using var temporary = pinned == null ? OpenProcess(0x1000, false, root.Pid) : null;
        var handle = pinned ?? temporary;
        using var self = Process.GetCurrentProcess();
        if (!root.PackageVerified || root.Role != "desktop" || root.DesktopPid != root.Pid ||
            !root.Elevated.HasValue || !SameBirth(Created(handle), root.Born) ||
            !ProcessIdToSessionId(root.Pid, out int session) || session != self.SessionId ||
            !String.Equals(Image(handle), package.Image, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(NoProof);
        var expected = root.Elevated.Value ? ProcessInspector.Token.Elevated : ProcessInspector.Token.Standard;
        var access = ProcessInspector.ReadElevation(handle.DangerousGetHandle());
        var identity = PackageActivation.ReadIdentity(handle.DangerousGetHandle(), package.FullName);
        GC.KeepAlive(handle);
        // A standard observer can pin the protected process by image, PID, session and birth,
        // even if the OS hides its primary token. Only a verified read-only review can fill this gap.
        bool protectedOnly = reviewedKeeper && root.Elevated == true && pinned == null;
        if (access != expected && !(protectedOnly && access == ProcessInspector.Token.AccessDenied) ||
            identity != DesktopIdentity.Verified && !(protectedOnly && identity == DesktopIdentity.Unknown))
            throw new InvalidOperationException(NoProof);
    }

    internal static void CheckServers(Link[] links)
    {
        foreach (var server in links.Where(l => l.Role is "app-server" or "exec-server"))
        {
            using var handle = OpenProcess(0x1000, false, server.Pid);
            if (!SameBirth(Created(handle), server.Born))
                throw new InvalidOperationException("后端已经变化，请刷新");
        }
    }

    internal static string SourceBlock(Link root, Origin origin, bool visible)
    {
        if (root.Role != "desktop" || root.Elevated != false || !root.PackageVerified)
            return "未核实为普通权限商店桌面实例，仅可查看。";
        if (!origin.NotificationService || !origin.ToastMatched)
            return "无法同时确认 Windows 通知服务来源和同应用通知事件，仅可查看。";
        if (visible) return root.NoArguments ? "实例有可见窗口，请回到原窗口处理。" :
            "实例有可见窗口，且启动时带有参数，仅可查看。请回到原窗口处理。";
        if (!root.NoArguments) return "实例启动时带有参数。为保护外部调用，仅可查看。";
        return "";
    }

    internal static string PairBlock(Link[] roots, Link[] all, bool complete, int selected)
    {
        if (roots.Length != 2 || roots.Count(r => r.Elevated == true) != 1 ||
            roots.Count(r => r.Elevated == false && r.Pid == selected) != 1)
            return "仅处理一个普通实例与一个管理员实例并存的情况";
        if (!complete || roots.Any(r => !r.PackageVerified || r.Pid <= 0 || r.Born <= 0 ||
            r.DesktopPid != r.Pid || r.Role != "desktop") ||
            roots[0].Pid == roots[1].Pid || all.Select(r => r.Pid).Distinct().Count() != all.Length ||
            all.Any(l => !roots.Any(r => r.Pid == l.DesktopPid)) ||
            roots.Any(r => !all.Contains(r))) return NoProof;
        foreach (var root in roots)
        {
            var chain = all.Where(l => l.DesktopPid == root.Pid).ToArray();
            if (chain.Count(l => l.Role == "app-server") != 1 || chain.Count(l => l.Role == "exec-server") != 1 ||
                chain.Any(l => l.Born < root.Born || l.Pid <= 0 || l.Elevated != root.Elevated))
                return "后端缺失、重复或权限混合，已锁定";
            if (root.Pid == selected && chain.Any(l => l.Role is not ("desktop" or "app-server" or "exec-server")))
                return "该实例仍有关联终端或其他任务";
        }
        return "";
    }

    // Keep unknown descendants as blockers. Never inspect their arguments or issue tree-wide exits.
    internal static Branch InspectBranch(Link root, Link[] links, string image)
    {
        var tree = ProcessInspector.ProcessTree();
        var excluded = ProcessInspector.Excluded(tree);
        var byParent = tree.ToLookup(x => x.Parent);
        var members = new HashSet<int> { root.Pid };
        var queue = new Queue<int>();
        queue.Enqueue(root.Pid);
        var stamps = new List<string>();
        if (!tree.Any(p => p.Id == root.Pid && p.Parent == root.ParentPid) || excluded.Contains(root.Pid))
            return new([], "", NoProof);
        while (queue.TryDequeue(out var parent))
        {
            foreach (var item in byParent[parent])
            {
                if (excluded.Contains(item.Id) || !members.Add(item.Id) || members.Count > 128)
                    return new([], "", NoProof);
                if (item.Id == Environment.ProcessId || links.Any(l => l.DesktopPid != root.Pid && l.Pid == item.Id))
                    return new([], "", "目标链包含面板或受保护实例");
                using var handle = OpenProcess(0x1000, false, item.Id);
                long born = Created(handle);
                if (born < root.Born || ProcessInspector.ReadElevation(handle.DangerousGetHandle()) != ProcessInspector.Token.Standard)
                    return new([], "", NoProof);
                GC.KeepAlive(handle);
                var name = item.Name.ToLowerInvariant();
                bool server = links.Any(l => l.DesktopPid == root.Pid && l.Pid == item.Id &&
                    l.ParentPid == item.Parent && l.Role is "app-server" or "exec-server" && SameBirth(born, l.Born));
                string path = Image(handle);
                bool startup = parent == root.Pid && born - root.Born < TimeSpan.TicksPerMinute &&
                    (name == "node.exe" && path.EndsWith(@"\codex-primary-runtime\dependencies\node\bin\node.exe",
                        StringComparison.OrdinalIgnoreCase) ||
                     name is "codex-computer-use-swift.exe" or "codex-computer-use.exe" &&
                        path.Contains(@"\@oai\sky\bin\windows\",StringComparison.OrdinalIgnoreCase));
                bool helper = name == "chatgpt.exe" && path.Equals(image, StringComparison.OrdinalIgnoreCase) ||
                    name == "conhost.exe" && path.Equals(Path.Combine(Environment.SystemDirectory,name),StringComparison.OrdinalIgnoreCase);
                if (!server && !startup && !helper)
                    return new([], "", "仍有执行壳、工具或未知子进程，请先在原实例确认任务已结束");
                stamps.Add($"{item.Id}/{item.Parent}/{born}");
                queue.Enqueue(item.Id);
            }
        }
        if (links.Any(l => l.DesktopPid == root.Pid && !members.Contains(l.Pid))) return new([], "", NoProof);
        return new(members.ToArray(), String.Join(",", stamps.Order(StringComparer.Ordinal)), "");
    }

    static bool IsNotificationService(int pid)
    {
        dynamic locator = null, services = null, result = null;
        try
        {
            locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true));
            services = locator.ConnectServer(".", @"root\cimv2");
            result = services.ExecQuery("SELECT Name FROM Win32_Service WHERE ProcessId=" + pid);
            if (result.Count != 1) return false;
            dynamic item = result.ItemIndex(0);
            try {
                string name = item.Name;
                return name.StartsWith("WpnUserService_", StringComparison.OrdinalIgnoreCase);
            } finally { Marshal.ReleaseComObject(item); }
        }
        finally
        {
            if (result != null) Marshal.ReleaseComObject(result);
            if (services != null) Marshal.ReleaseComObject(services);
            if (locator != null) Marshal.ReleaseComObject(locator);
        }
    }

    internal static Origin Identify(Link root)
    {
        const string unknown = "父进程已退出、PID 变化或来源不可读。";
        try
        {
            using var parent = OpenProcess(0x1000, false, root.ParentPid);
            if (Created(parent) > root.Born) return new("来源未知", false, unknown);
            string path = Image(parent);
            if (String.IsNullOrWhiteSpace(path)) return new("来源未知", false, unknown);
            if (!String.Equals(path, Path.Combine(Environment.SystemDirectory, "svchost.exe"), StringComparison.OrdinalIgnoreCase)
                || !IsNotificationService(root.ParentPid))
                return new(Path.GetFileName(path), false, "直接父进程名称仅供参考，不能证明实际操作人。");
            bool matched=ToastMatched(root.ParentPid, root.Born);
            return new("Windows 通知服务", true, "由 WpnUserService 创建。"+(matched?
                "创建前后两秒内有同应用的通知清除事件，无法确认是否点击。":"通知交互记录未核实。"), matched);
        }
        catch { return new("来源未知", false, unknown); }
    }

    const string PushLog = "Microsoft-Windows-PushNotification-Platform/Operational";
    static bool OwnToast(EventRecord entry, int session)
    {
        var data=entry.Properties;
        using var user=System.Security.Principal.WindowsIdentity.GetCurrent();
        return entry.UserId==user.User && data.Count>=3 && (string)data[1].Value==PackageLocator.Family+"!App"
            && Convert.ToInt32(data[2].Value)==session;
    }

    // Bounded on-demand correlation. Never read notification payloads. Historical events cannot authorize actions.
    internal static string RecentActivation()
    {
        try
        {
            using var self=Process.GetCurrentProcess();
            const string launches="Microsoft-Windows-AppModel-Runtime/Admin";
            var filter=$"*[System[EventID=201 and TimeCreated[timediff(@SystemTime)<=86400000]] and EventData[Data[@Name='ApplicationName']='{PackageLocator.Family}!App']]";
            using var apps=new EventLogReader(new EventLogQuery(launches,PathType.LogName,filter){ReverseDirection=true});
            for(int i=0;i<6;i++){
                using var app=apps.ReadEvent();
                if(app==null)break;
                if(app.TimeCreated is not DateTime stamp || app.Properties.Count!=5 ||
                   (string)app.Properties[2].Value!="ChatGPT.exe" || (string)app.Properties[4].Value!="[LaunchProcess]")continue;
                var utc=stamp.ToUniversalTime();
                var query=$"*[System[EventID=3054 and TimeCreated[@SystemTime>='{utc.AddSeconds(-2):O}' and @SystemTime<='{utc.AddSeconds(2):O}']]]";
                using var toasts=new EventLogReader(new EventLogQuery(PushLog,PathType.LogName,query));
                for(int j=0;j<16;j++){
                    using var toast=toasts.ReadEvent();
                    if(toast==null)break;
                    if(!OwnToast(toast,self.SessionId))continue;
                    var id=Convert.ToUInt32(toast.Properties[0].Value);
                    string delivery="";
                    var match=$"*[System[EventID=3052 and Execution[@ProcessID={toast.ProcessId}] and TimeCreated[timediff(@SystemTime)<=172800000 and @SystemTime<='{utc:O}']] and EventData[Data[@Name='TrackingId']={id}]]";
                    using var events=new EventLogReader(new EventLogQuery(PushLog,PathType.LogName,match){ReverseDirection=true});
                    using var sent=events.ReadEvent();
                    if(sent!=null && OwnToast(sent,self.SessionId) && sent.TimeCreated is DateTime start)
                        delivery=$"{start:MM-dd HH:mm:ss} 通知送达，";
                    return $"{delivery}{stamp:MM-dd HH:mm:ss} 应用启动与通知清除相隔不到 2 秒，无法确认是否点击。";
                }
            }
        }
        catch { } // Logs may be disabled, inaccessible or have a different schema.
        return "";
    }

    // Only toast dismissal metadata is used to supplement a live service match.
    internal static bool ToastMatched(int parent, long born)
    {
        try
        {
            var time = DateTime.FromFileTimeUtc(born);
            var query = $"*[System[EventID=3054 and Execution[@ProcessID={parent}] and TimeCreated[@SystemTime>='{time.AddSeconds(-2):O}' and @SystemTime<='{time.AddSeconds(2):O}']]]";
            using var reader = new EventLogReader(new EventLogQuery(PushLog, PathType.LogName, query));
            using var self = Process.GetCurrentProcess();
            for (int i=0;i<32;i++)
            {
                using var entry=reader.ReadEvent();
                if(entry==null)break;
                if(OwnToast(entry,self.SessionId))
                    return true;
            }
        }
        catch { }
        return false;
    }
}
