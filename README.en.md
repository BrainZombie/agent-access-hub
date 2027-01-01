# Agent Access Hub

[Download the Windows x64 portable ZIP](https://github.com/BrainZombie/agent-access-hub/releases/latest) · [中文说明](README.md)

A Windows desktop console for tracing local agent privileges from a desktop process through its backend and execution shell to a workspace. The current interface is primarily Simplified Chinese.

1. Verify the ZIP against the published SHA-256. Extract the entire folder to a trusted local directory. Open `AgentAccessHub.exe`. The graphical dashboard requires administrator access. Cancelling the Windows elevation request exits the launcher. Use the same desktop account and protect the entire extraction directory. Child processes may inherit the elevated token. No installer, service, cloud login or provider key is needed. The application is unsigned.
2. Open **进程权限** to select a PID, inspect its chain and evaluate access to a workspace. **切换工作区** chooses another folder. **目录属性** opens Windows properties for review. The monitor does not automatically edit ACLs.
3. Open **路径与端口** for nonstandard installations and optional loopback ports. Settings are per user. Restart the panel after saving. Use **适配信息** for capability checks. **待适配** means the observed format needs review. A failed probe does not block the others.
4. Run `.\AgentAccessHub.exe --json | ConvertFrom-Json` from PowerShell for a local report. Scrub paths, PIDs and model names before sharing.

Choose **详情 → 本项权限** for current-token evidence. **管理员复查** starts an independent read-only check. Both GUI samples are elevated. For comparison, run the explicit review command in a standard PowerShell session. Opening **Orca → 检查编排** checks the most recent dispatch and available runtime evidence. Worker completion alone does not confirm that the coordinator summarized the result. An unreadable field is a visibility gap. A standard token alone does not imply a denied operation. The read-only review never starts a service, schedules a task, or elevates Antigravity. Pi and OMP session event monitoring is opt-in.

**ChatGPT → 实例管理** lists desktop roots, launch evidence, token visibility and associated backends. Use the taskbar to switch back to an existing window without activating a notification. A close request requires a verified elevated instance and a separate, hidden, idle-looking standard desktop started by the Windows notification service with a matching event. Independent Codex CLI workers and desktops started directly by orchestration tools are excluded. The panel never intercepts dispatch or automatically closes an application. A manual force option requires a timed-out request, renewed checks, evidence of session ownership by the protected backend and explicit PID entry. Check for remote work and unsaved input first. Local file ownership cannot detect all tasks.

PowerShell users can run `AgentAccessHub.exe --access Pi` or explicitly request elevation with `AgentAccessHub.exe --recheck Pi`. Both accept individual dashboard module IDs except Agy. The response contains the panel elevation flags before and after inspection, the baseline, any review and any error. Results can contain private local paths.

Targets Windows 10 22H2 and Windows 11 x64. Tested locally on Windows 10 build 19045. The archive includes a private .NET 8 Desktop runtime. Windows .NET Framework 4.8, WMI and an interactive desktop are assumed. Optional ChatGPT health tools require Python 3.11–3.15 with Tk. Users supply their own applications, models and trusted service profiles.

The dashboard checks process tokens and selected DACLs. It cannot prove remote account permissions or sandbox policy. Short-lived processes may be missed. Service controls and explicit repairs can change state. Check for active work before using them. Unzip updates into a separate directory. Keep the previous package to roll back.
