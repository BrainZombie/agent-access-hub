## 体检探测修复

- 网络测速的 HTTPS HEAD 请求会携带助手名称和版本。若站点拒绝根路径请求，面板会保留 HTTP 403，并说明业务状态仍需另行确认。
- 如果代理影响 GitHub 更新检查且网络允许直连，可创建空文件 `%LOCALAPPDATA%\ChatGPTAdminLauncher\direct-github-doctor.enabled`，再点「重新体检」。仅桌面内置核心和独立 CLI 的 `doctor` 子进程会在 `NO_PROXY` 中追加 `api.github.com`。删除空文件并重新体检即可恢复默认行为。
- 导出报告会注明是否请求了 GitHub 直连。此选项默认关闭，升级会保留已有选择。系统代理、启动权限检查、CUA 应用授权和兼容监控联动保持原样。

下载 `ChatGPTAdminLauncher.exe`，对照 `SHA256SUMS.txt` 验证后关闭旧版助手并替换 EXE。ChatGPT 可以保持运行。助手未签名。可选的体检窗口需要 Python 3.11+ 和 Tk。

## Health probe fixes

- HTTPS HEAD requests identify the launcher and its version. If a site denies a request to its root path, the panel reports HTTP 403 and leaves service availability undetermined.
- Where direct access is permitted, create an empty `%LOCALAPPDATA%\ChatGPTAdminLauncher\direct-github-doctor.enabled` file and rescan to append `api.github.com` to `NO_PROXY` only for the two Codex `doctor` subprocesses. Remove the file and rescan to opt out.
- JSON reports indicate whether direct access was requested. The default is off. Upgrades preserve existing choices, system proxy settings, launcher checks, CUA approvals and monitor integration.

Verify the unsigned EXE against `SHA256SUMS.txt`, close the old launcher and replace it. ChatGPT can stay open. The optional health panel requires Python 3.11+ with Tk.
