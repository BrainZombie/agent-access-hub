# ChatGPT Admin Launcher

**Windows 版 ChatGPT / Codex 管理员启动助手**　·　[English](README.en.md)

[下载单文件 EXE](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest/download/ChatGPTAdminLauncher.exe)　·　[查看发布说明和校验值](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest)

双击后，助手通过 Windows UAC 请求管理员权限。如果 ChatGPT 已经打开，助手只检查运行中的进程。如果尚未打开，助手会尝试启动商店版应用，再确认桌面端和 Codex 后端是否都取得了管理员权限。

<img src="assets/preview-zh.png" width="508" alt="助手界面示例，分别显示进程权限、桌面端 MSIX 身份和系统 UAC 策略">

*界面用模拟数据渲染。没有运行终端命令时，PowerShell 一栏可能显示“未观测到”。*

## 快速使用

1. 确认当前 Windows 管理员账户已安装带 Codex 的 Microsoft Store 版 ChatGPT，应用包为 `OpenAI.Codex`。目标环境为 Windows 10 / 11、.NET Framework 4.8 或更高版本和标准 Windows 桌面。
2. 下载 `ChatGPTAdminLauncher.exe` 到可信目录，核对同一版本的 [SHA-256](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest/download/SHA256SUMS.txt)。无需安装助手、配置路径或安装 PowerShell 7。
3. 双击 EXE，用当前登录账户确认 UAC。启动助手本身未签名，Windows 可能显示“未知发布者”。请确认来源和校验值后再运行。
4. 检查完成后，面板会保留结果，直到你点 **关闭**、点窗口右上角的 **×** 或按 **Esc**。关闭助手不会关闭 ChatGPT。面板等待期间不会轮询进程，点 **重新检查** 才会刷新结果。
5. 若检测到普通权限，请先保存工作，关闭助手，从托盘完全退出 ChatGPT，再双击助手。

> 这是独立工具，与 OpenAI 无隶属关系。管理员权限会扩大本地命令能修改的范围，请仅在可信项目确有需要时使用。助手不会替你授权 CUA、修改 Codex 审批与沙箱、改变 UAC、添加自启动项或计划任务。

## 体检与修复 · v1.4.2

主面板检查结束后点 **体检与修复**。单文件 EXE 内含体检代码，只有此窗口需要 Python 3.11+ 和 Tk。优先使用 `%USERPROFILE%\.venvs\codex\Scripts\pythonw.exe`，其次查找常规注册的 Python 3.11–3.15。请确认解释器、CLI 和本地监控来源可信。助手通过同账户普通权限桌面打开体检窗口。基础启动与权限检查不依赖 Python。

- 默认检查当前 Windows 用户的 `.codex`，不跟随其他工具的账户目录。运行商店版内置核心和默认 npm 目录中的独立核心，分别检查严格启动与 doctor。其他安装位置可点 **选择 CLI** 指定可信的 codex.exe。检查可能产生核心自身的缓存、日志和更新请求。
- 查看插件配置、浏览器 MCP 进程、CUA 授权条目数、历史分段、兼容监控和近期警告。进程按当前 Windows 会话计数。独立探测缺少浏览器变量或历史文件数超过索引行数时，请结合宿主实际行为判断。升级后点 **重新体检** 核对新版本。
- 体检保留 doctor 的原始分数。**宿主环境** 表示本次探测仅缺少三个已知浏览器变量，桌面宿主的实际注入仍需单独验证。**已核对分段** 表示额外历史文件均有对应的分段索引。其他故障或证据不足时仍显示告警。详见[判断依据](scripts/README.md)。
- **网络测速** 按需向 chatgpt.com 和 ab.chatgpt.com 发出 HTTPS HEAD 请求，请求标明助手版本。根路径返回 HTTP 403 时会显示拒绝结果，无法据此判断业务可用性。**导出报告** 保存含中英文摘要及指标的本地 JSON，省略命令行、路径、应用名单和原始日志。详见[指标说明](scripts/README.md)。
- 如果代理导致 GitHub 更新检查失败，且网络允许直连，可创建空文件 `%LOCALAPPDATA%\ChatGPTAdminLauncher\direct-github-doctor.enabled`。重新体检时，仅为两个核心的 `doctor` 子进程在 `NO_PROXY` 中追加 `api.github.com`。删除该文件后重新体检即可恢复默认行为。系统代理和网络测速保持原样。
- **修复 Node REPL** 只处理可识别的桌面运行时静态变量回写。**浏览器 MCP** 可逐个停用独立 Playwright 或 Chrome DevTools 服务的默认启动。两项均先确认，再由 Windows 替换配置并保留同目录 `launcher-*.bak` 备份，随后复检。备份可能含凭据，请妥善保管。**撤销修复** 仅适用于本窗口最近一次修改，备份或当前内容变化时会停止。已有进程保持运行。
- **恢复兼容监控** 只请求本机已启用的可选组件，其迁移和备份由该组件管理，无法通过窗口撤销。体检不会重建数据库、改代理或批量添加授权。

## 管理员权限和 MSIX 身份

管理员令牌决定进程能否以提升的权限运行。包身份让 Windows 把进程关联到已注册的应用。部分 Windows 功能依赖包身份，例如 WNS 后台推送。应用也可能按身份选择数据位置。缺少包身份并不会自动增加管理员权限。参见微软的[进程身份说明](https://learn.microsoft.com/windows/msix/detect-package-identity)和[功能清单](https://learn.microsoft.com/windows/apps/desktop/modernize/modernize-packaged-apps)。

| 使用方式 | 行为 |
| --- | --- |
| 双击 | 已有会话只检查。冷启动优先使用应用清单声明的包专用别名，要求桌面端同时具备管理员权限和预期包身份。 |
| `--direct` | 沿用 v1.0 的直接启动方式，可能没有包身份。旧安装包没有声明支持的别名时也使用此方式。 |
| `--check` | 仅检查管理员权限。已提权但没有包身份的现有会话可返回 0。 |
| `--check-msix` | 仅检查，要求管理员权限和桌面端包身份都通过。可在启动后再次运行以确认最终状态。 |
| `--ensure-compat` | 单独请求恢复已启用的兼容监控，不启动或关闭 ChatGPT。可在助手面板打开时使用。 |

已运行进程无法由助手原地切换身份。要切换启动方式，先保存工作并从托盘退出 ChatGPT。身份检查仅针对桌面主进程，后端与终端分开检查权限。

从 v1.2.0 起，面板增加“系统 UAC 策略”一行，只读显示 Windows 保存的 `EnableLUA` 和 `ConsentPromptBehaviorAdmin` 设置。关闭 UAC 或允许管理员静默提权时会显示橙色提示。更改 UAC 设置可能需要重启才能生效。判断当前会话是否已提权，请看上方各进程的结果。策略提示不影响启动决策和检查退出码。详见[微软 UAC 配置说明](https://learn.microsoft.com/windows/security/application-security/application-control/user-account-control/settings-and-configuration/)。

## 可选的本机兼容监控

从 v1.3.0 起，图形界面首次检查前会尝试唤起已启用的本机监控。普通用户无需配置。监控脚本和 Python 环境由本机单独维护。启动流程不安装这些组件，也不创建计划任务。监控缺失或调用失败时，助手仍会正常检查或启动 ChatGPT。

只有配置了以下文件的用户才需要这个功能。请先确认脚本和解释器来源可信。

- 解释器位于 `%USERPROFILE%\.venvs\codex\Scripts\pythonw.exe`。
- 监控目录为 `%LOCALAPPDATA%\Codex-CUA-Compatibility`。其中需有 `guard.py` 和用于启用联动的空文件 `launcher-v1.enabled`。目录内有 `STOP` 文件时跳过请求。
- 助手只通过同一账户、普通权限的 Windows 桌面外壳请求运行 `pythonw.exe -I -B -X utf8 "<监控目录>\guard.py" --watch`。脚本需自行避免重复运行。助手最多等待两秒，不会用管理员令牌直接运行脚本。

单独使用 `--ensure-compat` 时，退出码 `0` 表示请求已交给外壳，监控健康状态需另行确认。`14` 表示尚未启用、缺少组件或已暂停，`15` 表示未能确认同账户普通权限的桌面，`16` 表示请求失败或超时。`--check`、`--check-msix` 和面板中的“重新检查”只检查应用权限和身份，不触发恢复。

## 如何判断权限

- 每次从系统查询当前账户的正式商店包，按版本选择主包，核对安装目录、应用清单中的 `App` 入口和 Windows 验证的 OpenAI 签名。支持清单指向 `app\ChatGPT.exe` 或旧版 `app\Codex.exe`。签名、路径或账户无法确认时停止。
- 商店版支持时，按[微软文档](https://devblogs.microsoft.com/insidemsix/activation-via-command-line/)使用包族目录里的 `chatgpt-desktop.exe`，避免同名默认别名冲突。通过挂起方式创建新进程，通过同一个进程句柄核对实际映像、完整包名、应用 ID、账户和管理员令牌，成功后才允许应用代码运行。验证失败只清理本次未运行的新进程，不自动改走其他入口。
- 启动时只传固定参数 `--do-not-de-elevate`。它可能随应用更新改变。应用启动后再次读取实际桌面进程的身份，核对完整包名和 `!App`。别名启动后若发生身份变化，助手会报告问题。
- 通过 WMI 查看当前会话中的候选进程，在内存中分析命令行、父子关系及创建时间，再读取关联进程的账户和 Windows `TokenElevation`。排除独立 CLI。连续两次确认同一桌面主进程和 `app-server` 已提权，且观测到的关联后端与直接子终端均已提权，才显示成功。
- 只反映采样时刻。没有观测到的进程、其他终端、以后新开的终端、WSL 和远程主机均不在结论内。进入 Codex 后可点击“重新检查”。系统若禁用了 WMI 或刚完成商店更新，可能暂时无法确认。
- 无遥测、无常驻服务，不保存命令行、进程列表或日志。Windows 在验证证书链时可能访问证书服务，离线且缺少有效缓存时可能无法通过校验。

## 校验、诊断与构建

在文件所在目录执行以下 PowerShell 命令可查看 SHA-256。与发布页的 `SHA256SUMS.txt` 逐字比较。

```powershell
Get-FileHash -LiteralPath .\ChatGPTAdminLauncher.exe -Algorithm SHA256
```

`--check` 和 `--check-msix` 仍需管理员权限，检查后直接返回退出码，不显示窗口。请先关闭已打开的助手面板，再在管理员 PowerShell 中运行。图形界面默认跟随系统语言，可用 `--zh` 或 `--en` 切换。

```powershell
(Start-Process -FilePath .\ChatGPTAdminLauncher.exe -ArgumentList '--check' -Wait -PassThru).ExitCode
```

| 退出码 | 含义 |
| --- | --- |
| 0 | 已确认管理员权限 |
| 1 | 检测到普通权限 |
| 2 | 信息不足或状态不稳定 |
| 3 | 只检查时未发现桌面应用 |
| 4 / 5 | 助手自身没有管理员权限 / 已有助手运行 |
| 6 / 7 / 8 | 未安装目标包 / 来源或签名不可信 / 安装结构不支持 |
| 9 / 10 / 11 | 启动失败 / 无法确认桌面账户一致 / Windows 拒绝启动 |
| 12 / 13 | 所需包身份缺失或不符 / 无法安全使用包专用别名 |
| 64 / 1223 | 参数无效 / 检查中关闭窗口或应用启动请求被取消 |

在项目根目录运行 `.\build.ps1 -Test` 即可编译并运行合成测试。脚本使用系统 .NET Framework C# 编译器，不下载依赖。产物位于 `dist`。测试覆盖主包选择、进程识别、启动决策和失败情形，不会实际启动 ChatGPT。

可选实机检查需要管理员 PowerShell。在构建后运行 `.\build\Tests.exe --probe-msix`，它会通过包专用别名创建一个挂起的测试进程，验证身份和权限，然后在应用代码执行之前结束该测试进程。仅在没有其他助手运行时执行。

## 实机验证

**v1.1.0 在 Windows 11 x64 上通过冷启动验证。** 完全退出 ChatGPT 后重新启动，待 Codex 后端就绪，在新会话里运行 PowerShell 命令并核对 Windows 进程令牌。

| 检查对象 | 结果 |
| --- | --- |
| ChatGPT 桌面端 | 管理员权限，MSIX 完整包名和应用 ID 均与已安装的商店应用匹配 |
| `app-server` 和 `exec-server` | 均已提权 |
| 本次命令使用的 `pwsh` | 由 `app-server` 启动，已提权。终端本身无包身份，符合检查条件 |
| 启动助手 | `--check` 和 `--check-msix` 均返回 `0` |

v1.1.1 沿用相同的启动和权限检查逻辑。已验证结果面板保持打开、重新检查和手动关闭。运行 `.\build\Tests.exe --test-window` 可用模拟数据复测中英文面板，无需启动 ChatGPT。

以上结果仅覆盖实际测试的环境，尚未在 Windows 10、ARM64 或不同安装卷上完成端到端验证。

**致谢**　[同类项目的别名启动与检查思路](https://github.com/moligod/Codex-APP-CLI-Administrator)提供了参考。本项目使用 C# 实现，不需要计划任务。
