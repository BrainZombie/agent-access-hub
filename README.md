# ChatGPT Admin Launcher

**Windows 版 ChatGPT / Codex 管理员启动助手**　·　[English](README.en.md)

[下载单文件 EXE](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest/download/ChatGPTAdminLauncher.exe)　·　[查看发布说明和校验值](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest)

双击后，助手通过 Windows UAC 请求管理员权限。如果 ChatGPT 已经打开，助手只检查运行中的进程。如果尚未打开，助手会尝试启动商店版应用，再确认桌面端和 Codex 后端是否都取得了管理员权限。

<img src="assets/preview-zh.png" width="508" alt="助手界面示例，显示桌面端、app-server、exec-server 和 PowerShell 的权限">

*界面用模拟数据渲染。没有运行终端命令时，PowerShell 一栏可能显示“未观测到”。*

## 快速使用

1. 确认当前 Windows 管理员账户已安装带 Codex 的 Microsoft Store 版 ChatGPT，应用包为 `OpenAI.Codex`。目标环境为 Windows 10 / 11、.NET Framework 4.8 或更高版本和标准 Windows 桌面。
2. 下载 `ChatGPTAdminLauncher.exe` 到可信目录，核对同一版本的 [SHA-256](https://github.com/BrainZombie/chatgpt-admin-launcher/releases/latest/download/SHA256SUMS.txt)。无需安装助手、配置路径或安装 PowerShell 7。
3. 双击 EXE，用当前登录账户确认 UAC。启动助手本身未签名，Windows 可能显示“未知发布者”。请确认来源和校验值后再运行。
4. 看到“已确认管理员权限”后，助手会在 6 秒后关闭。若检测到普通权限，请保存工作，从托盘完全退出 ChatGPT，再双击助手。**重新检查**只读取状态，不会启动、重启或结束应用。

> 这是独立工具，与 OpenAI 无隶属关系。管理员权限会扩大本地命令能修改的范围，请仅在可信项目确有需要时使用。助手不会替你授权 CUA、修改 Codex 审批与沙箱、改变 UAC、添加自启动项或计划任务。

## 如何判断权限

- 每次从系统查询当前账户的正式商店包，按版本选择主包，核对安装目录、应用清单中的 `App` 入口和 Windows 验证的 OpenAI 签名。支持清单指向 `app\ChatGPT.exe` 或旧版 `app\Codex.exe`。签名、路径或账户无法确认时停止。
- 只在确认应用未运行后请求一次 `runas`，传入固定参数 `--do-not-de-elevate`。这是可能随桌面应用更新而变化的实现细节。若 Windows 拒绝直接启动，助手显示错误，不会修改应用目录或系统策略。
- 通过 WMI 查看当前会话中的候选进程，在内存中分析命令行、父子关系及创建时间，再读取关联进程的账户和 Windows `TokenElevation`。排除独立 CLI。连续两次确认同一桌面主进程和 `app-server` 已提权，且观测到的关联后端与直接子终端均已提权，才显示成功。
- 只反映采样时刻。没有观测到的进程、其他终端、以后新开的终端、WSL 和远程主机均不在结论内。进入 Codex 后可点击“重新检查”。系统若禁用了 WMI 或刚完成商店更新，可能暂时无法确认。
- 无遥测、无常驻服务，不保存命令行、进程列表或日志。Windows 在验证证书链时可能访问证书服务，离线且缺少有效缓存时可能无法通过校验。

## 校验、诊断与构建

在文件所在目录执行以下 PowerShell 命令可查看 SHA-256。与发布页的 `SHA256SUMS.txt` 逐字比较。

```powershell
Get-FileHash -LiteralPath .\ChatGPTAdminLauncher.exe -Algorithm SHA256
```

`--check` 只检查，仍需管理员权限，不显示助手窗口。下面的命令在管理员 PowerShell 里返回退出码。图形界面默认跟随系统语言，可用 `--zh` 或 `--en` 切换。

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
| 9 / 10 / 11 | 启动失败 / 无法确认桌面账户一致 / Windows 拒绝直接启动 |
| 64 / 1223 | 参数无效 / 检查中关闭窗口或应用启动请求被取消 |

在项目根目录运行 `.\build.ps1 -Test` 即可编译并运行合成测试。脚本使用系统 .NET Framework C# 编译器，不下载依赖。产物位于 `dist`。测试覆盖主包选择、进程识别、启动决策和失败情形，不会实际启动 ChatGPT。

**验证范围**　已在 Windows 11 x64 上验证已运行实例的权限检查、重复启动保护及自动退出。未在真实冷启动、Windows 10、ARM64 或不同安装卷上完成端到端验证。
