"""User-initiated checks. No model calls or changes to running applications."""
import base64
import ctypes
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import queue
import re
import subprocess
import sys
import tempfile
import threading
import time
import tkinter as tk
from tkinter import ttk, messagebox, filedialog
import tomllib
import urllib.request
from urllib.error import HTTPError

from codex_health import FLAG, config_report, log_report, inspect, probe

VERSION = "source"
DEFAULT_HOME = Path.home() / ".codex"
HOME = Path(os.environ.get("CODEX_HOME") or DEFAULT_HOME)
LOCAL = Path(os.environ["LOCALAPPDATA"])
MONITOR = LOCAL / "Codex-CUA-Compatibility"
GUARD_ALLOWED = False
RUNTIME = LOCAL / "OpenAI/Codex/runtimes/cua_node"
SYSTEM = Path(os.environ["SystemRoot"]) / "System32"
PS = SYSTEM / "WindowsPowerShell/v1.0/powershell.exe"


def local_home(raw):
    """Reject relative, remote, redirected or unavailable profile directories."""
    if not re.match(r"^[A-Za-z]:[\\/]", raw) or ":" in raw[2:] or "\0" in raw:
        raise ValueError
    path = Path(os.path.abspath(raw))
    if path == Path(path.anchor) or ctypes.windll.kernel32.GetDriveTypeW(path.anchor) not in (2, 3, 6):
        raise ValueError
    for part in (*reversed(path.parents), path):
        if part.lstat().st_file_attributes & 1024:
            raise ValueError
    if not path.is_dir():
        raise ValueError
    return path


def health_scope(argv):
    # Only a complete bundle hand-off may override Explorer's environment.
    if (len(argv) != 6 or argv[1] not in ("--zh", "--en") or not re.fullmatch(r"[0-9]{1,4}", argv[2])
            or argv[4] not in ("default", "restricted") or not re.fullmatch(r"\d+(?:\.\d+){1,3}", argv[5])):
        raise ValueError
    path = local_home(base64.b64decode(argv[3], validate=True).decode("utf-8"))
    selected = os.environ.get("AGENTHUB_CUA_HOME", "").strip(' "')
    allowed = (argv[4] == "default" and path == DEFAULT_HOME
               and (not selected or Path(selected) == MONITOR))
    return path, allowed, argv[5]


def verify_config_target(path, identity):
    parent = local_home(str(path.parent))
    if path.name != "config.toml" or parent != HOME or not os.path.samestat(parent.stat(), identity):
        raise ValueError


def plan(raw, runtime=RUNTIME):
    """Only remove the desktop-injected requirement from a matching static array."""
    data = tomllib.loads(raw.decode("utf-8-sig"))
    node = data.get("mcp_servers", {}).get("node_repl", {})
    command = Path(node.get("command", ""))
    env = node.get("env", {})
    names = node.get("env_vars", [])
    if (not isinstance(names, list) or names.count(FLAG) != 1 or FLAG in env
            or FLAG not in env.get("NODE_REPL_UNTRUSTED_ENV_ALLOWLIST", "").split(",")
            or command.name.lower() != "node_repl.exe" or command.parent.name != "bin"
            or command.parent.parent.parent != runtime or node.get("enabled") is False):
        return None
    section = re.search(rb"(?m)^(?:\xef\xbb\xbf)?\[mcp_servers\.node_repl\][ \t]*\r?$", raw)
    if not section:
        return None
    body = re.split(rb"(?m)^[ \t]*\[", raw[section.end():], maxsplit=1)[0]
    line = re.search(rb"(?m)^env_vars[ \t]*=[ \t]*\[([^\]\r\n#]*)\][ \t]*(?:#[^\r\n]*)?\r?$", body)
    if not line:
        return None
    token = rb"""["']CODEX_WINDOWS_REGISTERED_CORE["']"""
    match = re.search(rb"(?:,[ \t]*" + token + rb"|" + token + rb"[ \t]*,?)", line[1])
    if not match:
        return None
    offset = section.end() + line.start(1)
    new = raw[:offset + match.start()] + raw[offset + match.end():]
    names.remove(FLAG)
    return new if tomllib.loads(new.decode("utf-8-sig")) == data else None


def browser_plan(raw, name):
    if name not in ("playwright", "chrome-devtools", "chrome_devtools"):
        raise ValueError
    data = tomllib.loads(raw.decode("utf-8-sig"))
    item = data.get("mcp_servers", {}).get(name)
    if not item or item.get("enabled", True) is not True:
        return None
    section = re.search(rb"(?m)^(?:\xef\xbb\xbf)?\[mcp_servers\." + name.encode() + rb"\][ \t]*\r?\n", raw)
    if not section:
        return None
    pos = section.end()
    if "enabled" in item:
        part = re.split(rb"(?m)^[ \t]*\[", raw[pos:], maxsplit=1)[0]
        line = re.search(rb"(?m)^[ \t]*enabled[ \t]*=[ \t]*(true)[ \t]*(?:#[^\r\n]*)?\r?$", part)
        if not line:
            return None
        new = raw[:pos+line.start(1)] + b"false" + raw[pos+line.end(1):]
    else:
        new = raw[:pos] + b"enabled = false" + (b"\r\n" if section[0].endswith(b"\r\n") else b"\n") + raw[pos:]
    item["enabled"] = False
    return new if tomllib.loads(new.decode("utf-8-sig")) == data else None


def read_config(path):
    st = path.lstat()
    if (st.st_size > 4194304 or st.st_nlink != 1 or st.st_file_attributes & 1024
            or path.parent.lstat().st_file_attributes & 1024):
        raise ValueError
    return path.read_bytes()


def replace(path, expected, new):
    # Windows ReplaceFile preserves the target DACL and saves the actual replaced file.
    if read_config(path) != expected:
        raise ValueError
    tomllib.loads(new.decode("utf-8-sig"))
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
        tmp.write(new)
        tmp.flush()
        os.fsync(tmp.fileno())
    temp = Path(tmp.name)
    backup = temp.with_name("launcher-" + temp.name + ".bak")
    try:
        if read_config(path) != expected or backup.exists():
            raise ValueError
        if not ctypes.windll.kernel32.ReplaceFileW(str(path), str(temp), str(backup), 0, None, None):
            raise ctypes.WinError()
        if backup.read_bytes() != expected or read_config(path) != new:
            raise RuntimeError("Concurrent change")
        return backup
    finally:
        temp.unlink(missing_ok=True)


def ps(code):
    result = subprocess.run([str(PS), "-NoProfile", "-NonInteractive", "-Command",
                             "[Console]::OutputEncoding=[Text.Encoding]::UTF8;$ErrorActionPreference='Stop';" + code],
                            capture_output=True, timeout=15, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise OSError
    return result.stdout.decode("utf-8-sig").strip()


def inventory():
    raw = ps(r"""
    $package = Get-AppxPackage OpenAI.Codex -PackageTypeFilter Main |
        Where-Object { $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0' -and
                       $_.SignatureKind -eq 'Store' -and -not $_.IsDevelopmentMode } |
        Sort-Object Version -Descending | Select-Object -First 1
    $session = (Get-Process -Id $PID).SessionId
    $tree = @(Get-CimInstance Win32_Process -Filter "SessionId=$session" -Property Name,ProcessId,ParentProcessId,CreationDate)
    $skip = @{}
    foreach ($row in $tree) {
        if ($row.Name -match '(^agy(?:\.exe$|[-_])|antigravity)') { $skip[$row.ProcessId] = $true }
    }
    do {
        $before = $skip.Count
        foreach ($row in $tree) { if ($skip[$row.ParentProcessId]) { $skip[$row.ProcessId] = $true } }
    } while ($skip.Count -gt $before)
    $rows = @($tree | Where-Object { -not $skip[$_.ProcessId] })
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $mcp = @(foreach ($row in $rows) {
        if ($row.Name -ne 'node.exe') {continue}
        try { $owner = Invoke-CimMethod -InputObject $row -MethodName GetOwnerSid -ErrorAction Stop }
        catch { continue }
        if ($owner.ReturnValue -ne 0 -or $owner.Sid -ne $sid) {continue}
        $filter = "SessionId=$session AND Name='node.exe' AND ProcessId=$($row.ProcessId) AND ParentProcessId=$($row.ParentProcessId)"
        $node = Get-CimInstance Win32_Process -Filter $filter -Property CommandLine,CreationDate
        if ($node -and $node.CreationDate -eq $row.CreationDate -and
            $node.CommandLine -match 'playwright[-\\/]mcp|@playwright[\\/]mcp|chrome-devtools-mcp') { $row }
    })
    [ordered]@{
      location=$package.InstallLocation
      node=@($rows | Where-Object Name -eq 'node_repl.exe').Count
      cua=@($rows | Where-Object Name -like 'codex-computer-use*.exe').Count
      browser_mcp=$mcp.Count
      parents=@($mcp.ParentProcessId | Sort-Object -Unique).Count
    } | ConvertTo-Json -Compress""")
    parsed = json.loads(raw)
    if not isinstance(parsed, dict):
        raise ValueError
    # Keep unexpected future fields out of reports, including local paths.
    location = parsed.get("location")
    info = {key: parsed[key] for key in ("node", "cua", "browser_mcp", "parents")
            if type(parsed.get(key)) is int and parsed[key] >= 0}
    if isinstance(location, str) and re.fullmatch(
            r"[A-Za-z]:\\(?:[^\\]+\\)*WindowsApps\\OpenAI\.Codex_[0-9.]+_[a-zA-Z0-9]+__2p2nqsd0c76g0", location, re.I):
        info["location"] = location
    return info


def cli_path():
    root = Path(os.environ["APPDATA"]) / "npm/node_modules/@openai/codex"
    found = list(root.glob("node_modules/@openai/codex-win32-*/vendor/*/bin/codex.exe"))
    return found[0] if len(found) == 1 else None


WINDOW_REASONS = {
    "ready": ("批量读取与遮挡保护已核对", "Batched reads and capture checks verified"),
    "pending": ("等待升级或文件写入完成", "Waiting for updates or file writes"),
    "helper": ("窗口模块有本地改动", "Local adapter edits"),
    "instructions": ("调用规则有本地改动", "Local instruction edits"),
    "api": ("插件接口已变化", "Plugin API changed"),
    "plugin": ("检查插件缓存", "Check plugin cache"),
    "runtime": ("检查 Node REPL 和 Sky", "Check Node REPL and Sky"),
    "release": ("检查桌面版和 CLI 兼容状态", "Check Desktop and CLI compatibility"),
    "disabled": ("插件或 Node REPL 已停用", "Plugin or Node REPL disabled"),
    "policy": ("检查本地恢复模板", "Check local recovery templates"),
    "off": ("未启用或旧版监控", "Not enrolled or older monitor"),
    "unavailable": ("检查本地监控和文件完整性", "Check monitor and file integrity"),
}


def monitor_summary(data):
    result = {key: data.get(key) is True for key in ("watcher", "supervisor", "conflict", "node_pending")}
    state = data.get("window_guard", "off")
    if not isinstance(state, str) or state not in WINDOW_REASONS:
        state = "unavailable"
    if state == "ready" and not (result["watcher"] and result["supervisor"]):
        state = "unavailable"
    result["window_guard"] = state
    return result


def monitor():
    if not GUARD_ALLOWED:
        return {"restricted": True}
    guard = MONITOR / "guard.py"
    marker = MONITOR / "launcher-v1.enabled"
    if not guard.is_file() or not marker.is_file() or marker.stat().st_size:
        return {"installed": False}
    if (MONITOR / "STOP").exists():
        return {"paused": True}
    result = subprocess.run([str(Path(sys.executable).with_name("python.exe")),
                             "-I", "-B", "-X", "utf8", str(guard), "--status"],
                            env=dict(os.environ, CODEX_HOME=str(HOME)), capture_output=True,
                            timeout=12, creationflags=subprocess.CREATE_NO_WINDOW)
    data = json.loads(result.stdout)
    if result.returncode != 0:
        raise ValueError("monitor status")
    return monitor_summary(data)


def network():
    result = {}
    for host in ("chatgpt.com", "ab.chatgpt.com"):
        start = time.monotonic()
        try:
            request = urllib.request.Request("https://" + host, method="HEAD", headers={
                "User-Agent": f"ChatGPTAdminLauncher/{VERSION}"})
            with urllib.request.urlopen(request, timeout=5) as response:
                status = response.status
        except HTTPError as error:
            status = error.code
            error.close()
        except OSError:
            result[host] = "unavailable"
            continue
        result[host] = "HTTP %d / %d ms" % (status, (time.monotonic() - start) * 1000)
    return result


def approvals():
    with (HOME / "computer-use/config.toml").open("rb") as fp:
        data = tomllib.loads(fp.read(4194304).decode("utf-8-sig"))
    allowed = data["apps"]["allowed"]
    if not isinstance(allowed, list):
        raise ValueError
    return {"count": len(allowed)}


def scan(progress, custom):
    report = {"time": datetime.now().astimezone().isoformat(timespec="seconds")}
    if len(sys.argv) == 6 and sys.argv[1] in ("--zh", "--en") and re.fullmatch("[0-9]{1,4}", sys.argv[2]):
        report["launcher_exit_at_open"] = int(sys.argv[2])
    progress("Config / MCP")
    report["config"] = inspect(config_report, HOME)
    report["logs"] = inspect(log_report, HOME)
    report["monitor"] = inspect(monitor)
    report["approvals"] = inspect(approvals)
    info = inspect(inventory)
    location = info.pop("location", None)
    report["processes"] = info
    desktop = Path(location) / "app/resources/codex.exe" if location else None
    direct = (LOCAL / "ChatGPTAdminLauncher/direct-github-doctor.enabled").is_file()
    for key, exe in (("Desktop", desktop), ("CLI", custom or cli_path())):
        progress(key + "  /  strict + doctor")
        report[key] = inspect(probe, HOME, exe, direct_updates=direct) if exe else {"unavailable": "NotFound"}
    return report


def diagnostic_label(name, status, reason, t):
    if status == "warning":
        if reason == "host_only":
            return t("宿主环境", "Host context"), t("仅探测进程缺少三项浏览器变量", "Only browser host variables absent in probe")
        if reason == "indexed_segments":
            return t("已核对分段", "Indexed segments"), t("额外文件均有分段索引，保留原件", "Extra files have segment indexes. Keep them.")
        if reason == "inventory_mismatch":
            return status, t("文件与索引未对应，复检并保留原件", "Inventory mismatch. Rescan and keep files.")
        if reason == "inventory_issue":
            return status, t("历史索引异常，检查路径与扫描结果", "Check rollout paths and scan errors.")
    return status, {
        "mcp.config": t("核对 MCP 服务、路径及环境变量", "Review MCP services, paths and variables"),
        "terminal.env": t("检查探测进程终端环境", "Check terminal environment"),
        "updates.status": t("检查 GitHub API 额度与商店更新源", "Check GitHub API quota and Store"),
        "state.rollout_db_parity": t("分段未核实，请检查索引并保留原件", "Unverified history. Check index. Keep files.")
    }.get(name, "—")


def lines(report, t):
    if "launcher_exit_at_open" in report:
        code = report["launcher_exit_at_open"]
        yield t("启动时权限检查", "Launcher at open"), str(code), (
            t("已确认管理员权限", "Administrator verified") if code == 0 else
            t("请查看主面板与退出码说明", "See launcher status and exit codes"))
    for key in ("Desktop", "CLI"):
        item = report[key]
        doctor = item.get("doctor", {})
        ok = item.get("strict_exit") == 0 and item.get("startup_output")
        yield key, item.get("version") or "—", (
            (t("严格启动通过", "Strict OK") if ok else t("未通过或不可用", "Failed or unavailable"))
            + "   ·   doctor %s/%s" % (doctor.get("ok", "—"), doctor.get("total", "—")))
        if ok and (item.get("doctor_exit") != 0 or not doctor.get("total")):
            yield "    doctor", "error", t("诊断未正常完成，请核对原始输出", "Incomplete diagnostic. Check raw output.")
        for name, status in doctor.get("checks", {}).items():
            if status == "ok":
                continue
            reason = doctor.get("context", {}).get(name)
            label, hint = diagnostic_label(name, status, reason, t)
            yield "    " + name, label, hint
        d = doctor.get("rollout", {})
        if d:
            yield "    " + t("历史索引", "History"), "%s / %s" % (d.get("active rows"), d.get("active files")), (
                t("失效 %s   ·   无独立会话行 %s（含分段）", "Stale %s   ·   No own row %s (incl. segments)") %
                (d.get("stale rows"), d.get("missing active rows")))
        if doctor.get("node_missing_in_probe"):
            scoped = doctor.get("context", {}).get("mcp.config") == "host_only"
            yield "    Node REPL", str(len(doctor["node_missing_in_probe"])), (
                t("未验证桌面注入，请勿全局填充", "Desktop injection untested. Keep values local.")
                if scoped else t("探测缺少变量，检查 MCP 全部详情", "Missing variables. Review all MCP details."))
    cfg, procs = report["config"], report["processes"]
    yield "MCP", str(cfg.get("mcp_enabled_entries", "—")), t("配置中启用的服务", "Enabled config entries")
    yield t("插件", "Plugins"), "%s / %s" % (cfg.get("plugins_explicitly_enabled", "—"), cfg.get("plugin_entries", "—")), t("显式启用 / 配置总数", "Explicitly enabled / configured")
    yield t("浏览器 MCP 进程", "Browser MCP processes"), str(procs.get("browser_mcp", "—")), (
        t("父进程 %s，重复时可改按需启动", "%s parents. Consider on-demand start") % procs.get("parents", "—"))
    yield "CUA / Node REPL", "%s / %s" % (procs.get("cua", "—"), procs.get("node", "—")), t("当前桌面进程数，含其他会话", "Session processes, including other clients")
    yield t("CUA 应用授权", "CUA approvals"), str(report["approvals"].get("count", "—")), t("仅统计本地 apps.allowed", "Local apps.allowed entries")
    for key, label in (("cua_inline_app_table", "CUA"), ("node_static_flag_requested", "Node REPL")):
        yield label, str(cfg.get(key, "—")), t("主配置内联授权表" if label == "CUA" else "静态请求桌面标志",
                                              "Inline consent table" if label == "CUA" else "Static desktop flag")
    m = report["monitor"]
    yield t("升级兼容监控", "Upgrade monitor"), (
        t("自定义目录，已禁用联动", "Custom location, hand-off disabled") if m.get("restricted") else
        t("运行中", "Running") if m.get("watcher") and m.get("supervisor") else
        t("已暂停", "Paused") if m.get("paused") else t("未启用或不可用", "Off / unavailable")), t("可选本机组件", "Optional local component")
    state = m.get("window_guard", "off" if m.get("restricted") or m.get("paused") or m.get("installed") is False else "unavailable")
    yield t("CUA 窗口保护", "CUA window guard"), (
        "ok" if state == "ready" else "off" if state == "off" else "warning"), t(*WINDOW_REASONS[state])
    logs = report["logs"]
    yield t("近期日志", "Recent logs"), str(logs.get("rows", "—")), t("以下是历史匹配次数", "Historical matches below")
    for key, count in logs.get("matching_rows", {}).items():
        stamp = logs["last_seen_ts"].get(key)
        try:
            shown = datetime.fromtimestamp(stamp).strftime("%Y-%m-%d %H:%M") if stamp else "—"
        except (OverflowError, OSError, ValueError):
            shown = "—"
        yield "    " + key, str(count), shown
    for host, value in report.get("network", {}).items():
        yield host, value, (t("站点拒绝根路径探测，业务状态未知", "Root probe denied, service status unknown")
                            if value.startswith("HTTP 403 ") else
                            t("当前用户网络，非浏览器计时", "User network, not browser timing"))


def exported(report, t):
    return {"version": VERSION, "summary": list(lines(report, t)), "checks": report}


def main(zh):
    global HOME, GUARD_ALLOWED, VERSION
    def t(cn, en):
        return cn if zh else en

    try:
        HOME, GUARD_ALLOWED, VERSION = health_scope(sys.argv)
        identity = HOME.stat()
    except (OSError, ValueError):
        ctypes.windll.user32.MessageBoxW(0, t("无法确认本机 CODEX_HOME，已停止体检。",
                                              "Could not verify the local CODEX_HOME. Stopped."), "ChatGPT Health", 16)
        return
    ctypes.windll.user32.SetProcessDPIAware()
    root = tk.Tk()
    root.title(t("ChatGPT 体检与修复", "ChatGPT Health") + f"  ·  v{VERSION}")
    root.configure(bg="white")
    unit = root.winfo_fpixels("1i") / 96
    w = min(root.winfo_screenwidth() - 40, int(890 * unit))
    h = min(root.winfo_screenheight() - 90, int(655 * unit))
    root.geometry("%dx%d+%d+%d" % (w, h, (root.winfo_screenwidth()-w)//2, (root.winfo_screenheight()-h)//2))
    style = ttk.Style()
    style.theme_use("clam")
    face = "Microsoft YaHei UI" if zh else "Segoe UI"
    ink, accent = "#192D38", "#176B60"
    style.configure("TButton", font=(face, 10), background="#F3F6FA", foreground=ink, padding=(10, 7))
    style.configure("Run.TButton", foreground="white", background=accent)
    style.map("Run.TButton", background=[("active", "#00554e"), ("disabled", "#9aabaa")])
    style.configure("Treeview", font=(face, 10), rowheight=int(28*unit), foreground=ink, borderwidth=0)
    style.configure("Treeview.Heading", font=(face, 10, "bold"), foreground=ink, background="#e9f1f2")
    tk.Label(root, text=t("ChatGPT  体检与修复", "ChatGPT  Health"), font=(face, 17, "bold"),
             fg=ink, bg="white").pack(anchor="w", padx=20, pady=(15, 2))
    tk.Label(root, text="CODEX_HOME  ·  " + str(HOME), font=(face, 10), fg=ink, bg="white",
             wraplength=w-40, justify="left").pack(anchor="w", padx=20)
    status = tk.StringVar(value=t("普通权限", "Standard access"))
    tk.Label(root, textvariable=status, font=(face, 10), fg=accent, bg="white").pack(anchor="w", padx=20)
    bar = tk.Frame(root, bg="white")
    bar.pack(fill="x", padx=20, pady=12)
    bottom = tk.Frame(root, bg="white")
    bottom.pack(side="bottom", fill="x", padx=20, pady=12)
    box = tk.Frame(root)
    box.pack(fill="both", expand=True, padx=20)
    tree = ttk.Treeview(box, columns=("a", "b", "c"), show="headings")
    scroll = ttk.Scrollbar(box, command=tree.yview)
    scroll.pack(side="right", fill="y")
    tree.configure(yscrollcommand=scroll.set)
    tree.pack(fill="both", expand=True)
    for key, name, size in zip("abc", (t("检查项", "Check"), t("结果", "Result"), t("说明", "Details")), (225, 200, 365)):
        tree.heading(key, text=name, anchor="w")
        tree.column(key, width=int(size*unit), minwidth=60)
    tree.tag_configure("warn", foreground="#984511", background="#fff7eb")
    tree.tag_configure("core", foreground=accent, background="#eef8f6")
    report = {}
    custom = None
    undo = None
    buttons = []
    events = queue.Queue()
    config = HOME / "config.toml"

    def render():
        tree.delete(*tree.get_children())
        for row in lines(report, t):
            tag = "warn" if row[1] in ("warning", "error", "fail", "unknown", "—", "unavailable") else "core" if row[0] in ("Desktop", "CLI") else ""
            tree.insert("", "end", values=row, tags=(tag,))
        status.set(t("检查完成  ·  ", "Done  ·  ") + report["time"])

    def run(job):
        for b in buttons:
            b.state(["disabled"])

        def work():
            try:
                events.put(("done", job()))
            except Exception as e:
                events.put(("error", type(e).__name__))

        def poll():
            try:
                what, data = events.get_nowait()
            except queue.Empty:
                root.after(100, poll)
                return
            if what == "progress":
                status.set(t("检查中   /   ", "Checking   /   ") + data)
                root.after(100, poll)
                return
            if what == "done":
                report.update(data)
                render()
            else:
                status.set(t("未能完成检查  ·  ", "Check failed  ·  ") + data)
            for b in buttons:
                b.state(["!disabled"])
            if undo is None:
                restore.state(["disabled"])
            if not GUARD_ALLOWED:
                recover_button.state(["disabled"])

        threading.Thread(target=work, daemon=True).start()
        root.after(100, poll)

    def refresh():
        report.clear()
        tree.delete(*tree.get_children())
        run(lambda: scan(lambda s: events.put(("progress", s)), custom))

    def select():
        nonlocal custom
        path = filedialog.askopenfilename(title=t("选择可信的独立 codex.exe", "Select trusted standalone codex.exe"),
                                          filetypes=[("Codex", "codex.exe")])
        if path and Path(path).name.lower() == "codex.exe":
            custom = Path(path)
            refresh()

    def ping():
        status.set(t("正在测试两个站点的 HTTPS 响应…", "Testing HTTPS response times…"))
        run(lambda: {"network": network()})

    def save():
        if "Desktop" not in report:
            return
        name = filedialog.asksaveasfilename(initialfile="ChatGPT-health.json", defaultextension=".json",
                                            filetypes=[("JSON", "*.json")], confirmoverwrite=True)
        if name:
            try:
                Path(name).write_text(json.dumps(exported(report, t), ensure_ascii=False, indent=2), encoding="utf-8")
                status.set(t("已导出脱敏报告", "Redacted report saved"))
            except OSError:
                messagebox.showerror("ChatGPT", t("导出失败", "Export failed"))

    def repair(rollback=False, server=None):
        nonlocal undo
        try:
            verify_config_target(config, identity)
            current = read_config(config)
            if rollback:
                path, digest, applied = undo
                candidate = read_config(path)
                if hashlib.sha256(candidate).digest() != digest or hashlib.sha256(current).digest() != applied:
                    raise ValueError
                description = t("还原本窗口上次修复前的配置？", "Restore the configuration before this window's last repair?")
            elif server:
                candidate = browser_plan(current, server)
                if candidate is None:
                    raise ValueError
                description = t("关闭此浏览器 MCP 的默认启动？已有进程不受影响。", "Disable this browser MCP for new sessions? Running processes are preserved.") + "\n" + server + "  ·  enabled = false"
            else:
                candidate = plan(current)
                if candidate is None:
                    messagebox.showinfo("ChatGPT", t("未发现可安全移除的 Node REPL 静态标志。配置未改动。",
                                                      "No eligible static Node REPL flag. No changes."))
                    return
                description = t("仅从 node_repl.env_vars 移除以下静态要求，保留授权与其他配置。",
                                "Remove only this requirement from node_repl.env_vars. Preserve approvals.") + "\n" + FLAG
            if not messagebox.askyesno("ChatGPT", description + "\n\n" + str(config) + "\n" +
                                       t("将备份并重新检查。", "A backup and rescan will follow."), default="no"):
                return
            verify_config_target(config, identity)
            backup = replace(config, current, candidate)
            undo = None if rollback else (backup, hashlib.sha256(current).digest(), hashlib.sha256(candidate).digest())
            messagebox.showinfo("ChatGPT", t("已保存。请妥善保管备份，可能含凭据。", "Saved. Keep this potentially sensitive backup private.") + "\n" + str(backup))
            refresh()
        except Exception as e:
            messagebox.showerror("ChatGPT", t("已停止。请核对配置与同目录备份。", "Stopped. Inspect config and adjacent backups.") + "\n" + type(e).__name__)

    def manage():
        choices = report.get("config", {}).get("browser_mcp_candidates", [])
        if not choices:
            messagebox.showinfo("MCP", t("未找到已启用的 Playwright 或 Chrome DevTools 独立配置。", "No enabled Playwright or Chrome DevTools entries."))
            return
        menu = tk.Menu(root, tearoff=False)
        for name in choices:
            menu.add_command(label=t("停用默认启动  ·  ", "Disable startup  ·  ") + name,
                             command=lambda key=name: repair(server=key))
        menu.tk_popup(root.winfo_pointerx(), root.winfo_pointery())

    def recover():
        if not GUARD_ALLOWED:
            return
        marker = MONITOR / "launcher-v1.enabled"
        if not marker.is_file() or marker.stat().st_size or not (MONITOR / "guard.py").is_file() or (MONITOR / "STOP").exists():
            messagebox.showinfo("ChatGPT", t("未启用或已暂停本机兼容监控。", "Monitor not enabled or paused."))
            return
        if not messagebox.askyesno("ChatGPT", t("启动或复核兼容监控？本机规则可备份并迁移配置，恢复已登记的窗口模块和调用规则。",
                                                "Start or recheck the monitor? Local rules may back up and migrate settings and restore enrolled window files.")):
            return
        try:
            subprocess.Popen([str(Path(sys.executable).with_name("pythonw.exe")), "-I", "-B", "-X", "utf8",
                              str(MONITOR / "guard.py"), "--watch"], cwd=MONITOR,
                             env=dict(os.environ, CODEX_HOME=str(HOME)))
            refresh()
        except OSError:
            messagebox.showerror("ChatGPT", t("未能启动监控", "Monitor launch failed"))

    def button(parent, name, fn, primary=False):
        b = ttk.Button(parent, text=name, command=fn, style="Run.TButton" if primary else "TButton")
        b.pack(side="left", padx=(0, 7))
        buttons.append(b)
        return b

    button(bar, t("重新体检", "Rescan"), refresh, True)
    button(bar, t("选择 CLI", "Select CLI"), select)
    button(bar, t("浏览器 MCP", "Browser MCP"), manage)
    button(bar, t("网络测速", "HTTPS test"), ping)
    button(bar, t("导出报告", "Export JSON"), save)
    button(bottom, t("修复 Node REPL", "Repair Node REPL"), repair, True)
    restore = button(bottom, t("撤销修复", "Undo repair"), lambda: repair(True))
    recover_button = button(bottom, t("恢复兼容监控", "Recover monitor"), recover)
    ttk.Button(bottom, text=t("关闭", "Close"), command=root.destroy).pack(side="right")
    refresh()
    root.mainloop()
