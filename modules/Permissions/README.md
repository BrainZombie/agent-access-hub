# 进程权限与执行链

在权限页选中进程，查看该进程的宿主、执行方式、完整性级别、是否已提升、受限令牌、AppContainer 和文件访问规则。可按角色、PID、执行链和异常状态筛选。页面可见时默认每 25 秒更新一次。独立打开 `AgentPermissions.exe` 时，窗口默认每 10 秒更新一次，双击一行查看详情。

## 常规采样与管理员复查

先看状态栏的观察者身份，再看目标令牌和检查结果。图形面板的常规采样和独立复查均为管理员权限。独立命令行采样沿用调用者权限。

| 证据 | 可以判断的内容 |
| --- | --- |
| 观察受限 | 读取进程或规则时遇到访问限制，不能断言目标已提升或目标操作被拒绝 |
| 未提升 | 已读取目标令牌，提升标志为否。单凭该标志不能判断某项操作会失败 |
| DACL 拒绝 | 用目标令牌评估特定对象的访问位时明确得到拒绝。请核对具体路径和操作 |
| 规则待定 | 目标缺失、路径无效、目录链接、描述符不可读或模拟失败。不能算作明确拒绝 |
| 角色待定 | 启动参数不可见，无法区分客户端、后端或辅助进程 |

如需补充证据，选择“管理员复查”。两份管理员快照不能说明普通权限的可见性。若要对比两种权限，从普通终端运行主程序的 --recheck Permissions 命令。成功后暂停定时刷新，可在两份快照间切换。详情按 PID 和启动时间匹配实例。取消或失败保留旧结果。“退出复查”清除复查快照，恢复常规检查。未接入宿主回调时按钮不可用。

程序是否必须以管理员身份运行取决于具体操作。CUA 并非始终需要管理员权限，兼容监控应以普通权限运行。跨完整性级别操作窗口时，先确认窗口权限和应用授权。

## 工作区

启动时读取 `AGENTHUB_WORKSPACE`。未设置时使用当前 Windows 用户目录。支持本机绝对目录路径。网络位置、文件和目录链接无法作为检查目标。权限页的“切换工作区”只改变当前页面传给监测器的目录，不修改全局环境、概览或其他程序的工作目录。通过“目录属性”可打开 Windows 属性窗口，查看“安全”页。程序不会修改访问规则。

检查按进程令牌和目标对象的 DACL 分别评估列目录、创建文件、读取指定配置或模块和执行程序等权限。只读取安全描述符，不试写文件。规则允许仍可能受路径遍历、完整性、应用沙箱和审批策略限制。结果不证明网络、账号授权、模型调用或命令执行成功。

特定应用采用下列目录，按表中从左到右的顺序选择第一个已配置的变量。如果指定路径无效、不可读取或包含重解析点，标记为未确认，不改用默认目录。所有变量均未设置时才使用用户目录下的默认位置。

| 应用 | 目录变量 |
| --- | --- |
| Pi | `AGENTHUB_PI_HOME`、`PI_CODING_AGENT_DIR` |
| Claude Code | `AGENTHUB_CLAUDE_HOME`、`CLAUDE_CONFIG_DIR` |
| DSH | `AGENTHUB_DSH_HOME`、`DSH_HOME` |
| CUA 兼容监控 | `AGENTHUB_CUA_HOME` |
| Codex 配置与窗口模块 | `CODEX_HOME` |
| Orca | `AGENTHUB_ORCA_HOME` |
| OMP Studio | `AGENTHUB_OMP_HOME` |

## 数据和判断

仅分析当前 Windows 会话。在查询候选进程的命令行前，先排除 Antigravity 及其子树，再核对用户和进程创建时间。已知其他账户的进程直接跳过。无法核实账户时，只为已知专用程序保留名称、PID、启动时间和错误信息，不读取参数或检查目录。输出可能包含本机路径、角色、PID 和关联信息，对外分享前应检查内容。模块不保存完整命令行、终端输出或采样历史。

OMP Studio 桌面程序按安装目录中的可执行文件识别。Web 宿主必须同时匹配同一目录中的 `node\node.exe` 和 `web\host.mjs`。`Omp` 专项复查仅涵盖 Studio 和所属执行壳。独立的 `OMP CLI` 在完整清单中另列。

| 状态 | 含义 |
| --- | --- |
| observed | 已读取进程令牌，未判断上级是否一致 |
| matched | 与上级的完整性级别和提升标志一致 |
| expected | CUA 兼容监控处于预期的普通权限 |
| mismatch | 权限存在差异，请结合预期隔离判断 |
| unknown | 令牌、角色或关联信息不足 |

Orca 守护进程跨桌面重启存活时，若原父进程已不存在且只有一个 Orca 主进程，使用该主进程作推断对照。执行链探针在流式模式下按约 0.5 秒间隔补采样，最多保留 24 条近期启动事件。短时进程可能漏报。WSL 启动进程也无法证明 Linux 内部权限。

### 采样接口

`Inventory.Take()` 对应 `Inventory.Take("Permissions")`。单独复查支持 `Shell`、`Orca`、`Pi`、`Claude`、`Dsh`、`Cua`、`ChatGPT`、`Omp`、`Codex`、`OpenCode`、`Gemini`、`Strata` 和 `Comfy`。指定应用时按目标筛选，父级通过 `Host` 和 `Chain` 提供上下文。只有显式复查 Strata 或 Comfy 时才额外查找同会话、同用户的 Python 服务。核对脚本参数位置和 `strata.py serve` 或 `ComfyUI/main.py`，也支持 `AGENTHUB_COMFY_HOME` 下的绝对入口。未匹配不表示服务一定离线。这些检查不连接服务。

Shell 的普通采样使用 `Inventory.ShellSnapshot()`，保留父 PID、创建时间和令牌信息，跳过 DACL 评估。报告保持 `Schema=1`，提供 `Scope`、`ObserverElevated` 和 `ObserverLimited` 行数。每行包含 `ObserverLimited`、`TokenState`、`RuleState`、`RoleConfirmed` 和 `ElevationAdvice`。跨语言比对进程用 `Pid` 与 `BornUtc`，避免在 JavaScript 中丢失整数 `Started` 的精度。

## 构建与测试

在本目录使用 PowerShell 7、.NET 8 SDK 和系统自带的 .NET Framework x64 编译器。构建会运行规则测试，并输出独立监测器、Shell 探针和主面板视图库。根目录构建另将 `Probe.cs` 编译为权限概览检查器。

```powershell
$out = Join-Path $PWD 'obj\smoke\out'
.\build.ps1 -OutputDir $out
.\verify.ps1 -OutputDir $out
```

在已识别的智能体 PowerShell 7 会话中可给验证脚本增加 `-LiveShell`。它会启动一个隐藏的临时命令行进程，在两次完整采样间退出，并确认启动记录中能找到它。使用 `-LiveScopes` 可运行本次构建生成的范围测试。脚本不会请求提升权限或启动服务。

独立监测器支持 `--json`。GUI 程序的标准输出需通过管道接收。调用端应设置超时并确认 `Schema` 为 1。退出码 0 表示已检查项无告警，1 表示采集失败，2 表示存在差异或规则拒绝，3 表示存在未确认项或未识别进程，64 表示参数不支持。Shell 探针支持单次读取和 `--stream`，流式模式向标准输入逐行发送 `sample` 或 `details`，每次返回一行 UTF-8 JSON。关闭标准输入即退出。
