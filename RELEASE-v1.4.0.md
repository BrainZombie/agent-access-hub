## ChatGPT 体检与修复 / Health panel

下载单文件 ChatGPTAdminLauncher.exe 并对照 SHA256SUMS.txt。启动助手未签名。主面板完成权限检查后点击「体检与修复」。基础启动仍只需 Windows 和 .NET Framework 4.8。可选体检窗口需要当前账户的普通权限桌面和已安装的 Python 3.11+（含 Tk）。

- 内置核心与独立 CLI 分别检查严格启动和 doctor，支持指定可信的独立 CLI 路径。
- 查看插件、浏览器 MCP 进程、CUA 授权计数、历史索引、兼容监控和日志。按需测速和导出脱敏 JSON。
- 可确认后修复特定 Node REPL 静态变量回写，或停用独立浏览器 MCP 的默认启动。保留同目录备份，支持撤销本窗口最近一次修改。备份可能包含敏感信息。
- 可请求恢复单独安装并启用的兼容监控。此组件不随 EXE 安装。原有会话保持运行。

Windows 实测覆盖原有权限和 MSIX 检查、图形入口、双核心探测、网络响应和报告导出。配置写入与撤销在隔离文件上验证。

**English** — Click Health after the initial check. The optional standard-user panel requires Python 3.11+ with Tk. It offers dual-core diagnostics, MCP and CUA checks, opt-in HTTPS timing, redacted JSON export, scoped configuration edits with backups and last-edit undo, and recovery of a separately installed monitor. Basic launch remains independent of Python. See the bilingual README for prerequisites and limitations.
