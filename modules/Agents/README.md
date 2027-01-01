# Agent 检查器

每个程序由 `Common.cs`、共享的 `src/Readiness.cs` 和对应名称的源文件编译，标准输出每行一条 UTF-8 JSON，`schema=1`，上限 64 KiB。默认检查一次后退出。`--stream` 每收到一行 `sample` 就采样一次，`details` 只对该次查询生效。管道关闭时退出。

检查器以 `WinExe` 运行，避免每次采样都启动隐藏的控制台宿主。在 PowerShell 中手工调用时，请用管道接收标准输出。在发行包的 `app\modules` 目录执行以下命令可连续采样两次，再关闭输入管道。

```powershell
'sample','sample' | .\HubProbe.Agy.exe --stream | ConvertFrom-Json
```

## 发现与兼容

检查器按实际数据结构判断兼容性，允许新增字段。必需字段缺失或类型不兼容时，保留能核实的基础信息，返回 `state=warning` 和标题“待适配”。连接失败、工具未安装、没有启动记录独立报告。仅在有可靠的可执行文件数字版本或 npm 包版本时显示版本，不根据版本号推断是否兼容。

| 程序 | 发现方式和可选覆盖项 | 依赖的数据 |
| --- | --- | --- |
| Agy | 当前登录会话的 `Antigravity` 和 `agy` 进程名 | 仅计数，包含桌面辅助进程。未查文件、版本、参数或接口。 |
| Claude | 可用 `AGENTHUB_CLAUDE_BIN` 单独指定终端入口目录。默认检查进程及系统、用户 PATH 和常见用户安装目录。设置目录依次为 `AGENTHUB_CLAUDE_HOME`、`CLAUDE_CONFIG_DIR`、`%USERPROFILE%\.claude` | 识别 npm 的 `bin/claude.exe` 文件头和旧版 `cli.js`，不运行 CLI，不读取 CC Switch 数据库。`settings.json` 可省略。仅统计 `permissions` 下 `deny`、`ask`、`allow` 字符串数组的条数与已知工具类别。 |
| Pi | npm、用户目录、本机 PATH。配置目录依次为 `AGENTHUB_PI_HOME`、`PI_CODING_AGENT_DIR`、`%USERPROFILE%\.pi\agent` | 检查 CLI、Node.js、npm 包 `package.json` 的 `version`、可选 Orca 扩展文件及用户设置的 `defaultProvider` 字符串。手动查询只统计 `data` 数组包含的模型条目。 |
| Dsh | 当前会话的 `DeepSeek Harness` 进程。状态目录依次为 `AGENTHUB_DSH_HOME`、`DSH_HOME`、`%USERPROFILE%\.dsh` | ACL 记录 `event/pid/at`，桥接登记 `pid/port` 和可选 `updatedAt`。设置 `AGENTHUB_DSH_PORT` 且 DSH 在运行时才查询本机 `/health`，检查布尔值 `ok` 和成功响应的 `routes`。 |
| Cua | `AGENTHUB_CUA_HOME` 或 `%LOCALAPPDATA%\Codex-CUA-Compatibility`。实际模块目录采用 `CODEX_HOME` 或 `%USERPROFILE%\.codex` | 监控开关、`window-status.json` 的 `checked/caches`、`activity.jsonl` 的启动与就绪事件、`cua-window.mjs` 的内容一致性。 |
| Orca | `AGENTHUB_ORCA_HOME` 指向包含 `resources\bin\orca.exe` 的可信安装根目录。默认检查当前用户 Programs 和系统 Program Files 下的 Orca | 自动刷新只检查文件元数据与进程数。手动查询要求 Orca 已运行，检查 `ok`、`result.agents[]` 的 `agent/state`、`result.workers[]` 的 `state/terminalState`。不输出会话内容、派单 ID 或自定义名字。 |

覆盖目录需使用本机绝对路径。端口范围为 1 至 65535，HTTP 只访问 IPv4 回环，不使用代理、Cookie 或重定向。状态文件最多 1 MiB，相关事件记录只取末尾 32 KiB。检查器不写入配置，不执行修复。已发现入口或已核实进程无法证明应用内授权。

Claude 检查器仅从 CC Switch 的 `settings.json` 和 `live-state.json` 判断是否有直连指针和已知路由模式。不读取供应商数据库、密钥或会话内容。没有设置指针时，数据库仍可能有回退项。DSH 只核对命令入口与桌面配置文件是否存在，不解析该文件。

## 手动检查

手动检查登录由宿主单独完成。从发行包根目录运行 `.\AgentAccessHub.exe --json Claude --details` 或 `.\AgentAccessHub.exe --json ChatGPT --details`。它只为本次采样合并登录证据，不通过检查器的流式请求运行命令。见[适配范围](../../COMPATIBILITY.md)。

在发行包的 `app\modules` 目录执行以下命令。Orca 会发起 `agent list` 和 `orchestration worker-list` 两次本机只读查询。若最近的工人有可靠的任务和派单标识，再并发查询 dispatch-show 和 worker-show --full，以确认同一派单的协调者、工人、运行模型和强度。仅使用匹配的元数据。响应不落盘，不展示参数、任务正文或标识。运行记录缺失时不推测型号。工人完成、资源释放和协调者收到结果是不同的状态。面板不消费邮箱。手动详情可能含本机模型名称。Pi 仅在已设置 `AGENTHUB_STRATA_PORT` 时查询本机 `/v1/models`，不读取 `models.json`，不推理，也不校验个人模型是否存在。

```powershell
.\HubProbe.Orca.exe --details | ConvertFrom-Json
.\HubProbe.Pi.exe --details | ConvertFrom-Json
```

从源码根目录构建后运行 `.\modules\Agents\test.ps1 -Modules .\out\dev\app\modules`。测试使用 `obj\smoke` 下独立的模拟状态文件，覆盖六模块管道、缺失配置、输出脱敏、无效路径、手动采样隔离及 Pi、Claude、CUA 的格式变化。不会连接真实服务或运行第三方 CLI。
