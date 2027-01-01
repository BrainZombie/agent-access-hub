# Codex 可选体检工具

以下命令用于独立运行 codex_health.py。请在普通用户终端进入仓库根目录，使用 Python 3.11 或更高版本，无第三方依赖。图形体检复用该模块，另需 Tk。图形窗口固定检查当前用户的 .codex。

```powershell
py -3.12 -I -B scripts\codex_health.py
py -3.12 -I -B scripts\codex_health.py --home "$HOME\.codex"
py -3.12 -I -B tests\test_codex_health.py
py -3.12 -I -B tests\test_health_panel.py
```

默认使用 CODEX_HOME，未设置时使用用户目录下的 .codex。多账户环境请显式选择目标。默认只解析该目录的 config.toml 和以只读连接打开的 logs_2.sqlite。仅统计最近 30000 行中 WARN/ERROR 正文前 4096 字符的特征，时间为 Unix 秒。匹配数可能重复或漏报。unavailable 表示检查没有完成。输出到标准输出，退出码 0 仅表示报告已生成。

## 双核心检查

可额外传入 --desktop 和 --cli，两者可单独使用。只传自己核实过的 codex.exe 绝对路径，勿使用陌生项目提供的程序。此模式会实际执行指定程序，可能产生 Codex 自身日志、缓存及联网更新探测。脚本不调用启动包装器，不修改配置，不发模型请求。请在可信目录运行。

```powershell
# 将两个变量设为已验证的桌面内置、独立 CLI 可执行文件绝对路径
py -3.12 -I -B scripts\codex_health.py --home "$HOME\.codex" --desktop $desktopCore --cli $standaloneCore
```

每个核心先检查版本和 app-server --strict-config --print-startup-config。严格检查成功且有输出时再运行 --strict-config doctor --json。每条命令最多 30 秒。只输出选定字段及计数。doctor 的 ok 是全部检查的正常项数量，checks 只列部分关注项。缺失字段或旧版不支持时不能推断健康。

图形体检从 v1.4.1 起支持[可选的 GitHub 直连设置](../README.md)。报告中的 `github_direct_requested` 只表示为该次 doctor 请求了直连，实际线路由网络环境决定。上面的独立命令不读取这个开关。

## 如何处理信号

| 信号 | 下一步 |
| --- | --- |
| strict_exit 非零、unrecognized_config | 对照当前核心版本和最近发生时间，先备份再核对字段。CUA 授权单独保存，不能直接删表。 |
| node_static_flag_requested、node_missing_in_probe | 对照桌面实际 Node REPL 调用。浏览器进程变量可能只在宿主内注入，勿把会话值写进全局环境。 |
| stale rows、missing active rows | 分开检查路径失效和同一线程的历史分段。备份数据库与原始记录，核对引用后再决定是否修复。 |
| instructions_truncated | 核对具体项目指令链和字节预算。配置未显式设置时返回 null。 |
| hook_failure、mcp_timeout | 复核失败命令、依赖与启动时间。配置条目数量不能代表实际运行进程数量。 |
| history_unknown_turn | 对照时间和会话恢复记录，不能单凭日志条数判定数据丢失。 |
| analytics_delivery、updates.status | 分别验证网络、更新探测及实际工具调用。避免自动改代理、审批策略和服务端功能开关。 |

## Optional Codex diagnostics

Run the examples above from a trusted checkout with Python 3.11+ as a standard user. The default scan reads local configuration and a bounded log sample. Pass trusted absolute executable paths only for optional live probes. Those probes can create Codex logs, update caches and contact update services. A zero exit code indicates report generation only. Missing browser variables in a standalone shell and extra history segments require separate verification before making changes.
