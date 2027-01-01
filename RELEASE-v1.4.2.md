## 体检警告分类

启动助手保留 Codex doctor 的原始分数和检查状态，在体检窗口和导出的 JSON 中补充判断依据。

- **宿主环境** 仅在独立探测缺少三个已知浏览器变量、桌面运行时匹配且没有其他 MCP 问题时显示。桌面宿主实际注入情况仍需单独验证。
- **已核对分段** 表示额外历史文件能够对应到分段索引。助手只读核对文件名、文件头和两个 SQLite 索引。核对范围限于索引关系，无法保证每条对话都可恢复。
- 其他 MCP 故障、失效路径、索引不符和证据不足的情况仍显示告警。此次更新保留已有启动方式、授权和兼容监控设置。

下载 `ChatGPTAdminLauncher.exe` 并核对 `SHA256SUMS.txt`，关闭旧版助手后替换 EXE。ChatGPT 可保持运行。助手未签名。可选体检窗口需要 Python 3.11+ 和 Tk。

## Health check explanations

The panel and JSON report retain the original Codex doctor score and check statuses.

- **Host context** identifies a standalone probe missing exactly three known browser variables with a matching desktop runtime and no other MCP issues. It does not verify injection by the desktop host.
- **Indexed segments** confirms that extra history files have corresponding segment indexes. The launcher checks filenames, file headers and two SQLite indexes in read-only mode. This checks inventory only.
- Other MCP failures, stale paths, mismatches and incomplete checks still raise warnings. Launch behavior, app approvals and monitor integration remain unchanged.

Verify the unsigned EXE against `SHA256SUMS.txt`, close the old launcher and replace it. ChatGPT can stay open. The optional health panel requires Python 3.11+ with Tk.
