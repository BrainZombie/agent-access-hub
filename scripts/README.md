# Codex 可选体检工具

以下命令用于独立运行 codex_health.py。请在普通用户终端进入仓库根目录，使用 Python 3.11 或更高版本，无第三方依赖。图形体检复用该模块，另需 Tk。图形窗口固定检查当前用户的 .codex。

```powershell
py -3.12 -I -B scripts\codex_health.py
py -3.12 -I -B scripts\codex_health.py --home "$HOME\.codex"
py -3.12 -I -B tests\test_codex_health.py
py -3.12 -I -B tests\test_health_panel.py
py -3.12 -I -B tests\test_doctor_context.py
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

## 如何看待两项警告

从 v1.4.2 起，体检保留 doctor 的原始 `ok`、`total` 和 `checks`。图形界面和 JSON 的 `context` 另行解释已核对的情况。

- **宿主环境**（`host_only`）表示普通探测只缺少三项已知浏览器变量，且 Node REPL 指向现有桌面运行时。这里未验证桌面宿主的实际注入。其他 MCP 问题、缺失部分变量或混合报错会保留告警。
- **已核对分段**（`indexed_segments`）表示额外历史文件的分段 ID 均有索引。只有出现相关警告时才以只读方式核对 `state_5.sqlite`、`thread_history_1.sqlite`、活动文件名和文件头。检查不读取对话正文，不保证整份文件可恢复。发现失效路径、扫描不完整、归档记录、超过 4096 个文件或证据不足时，保留告警。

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

## 可选的 CUA 窗口保护

启动助手沿用普通用户的 `guard.py --watch`，复用已运行的监控。体检只调用 `--status`。旧监控不返回 `window_guard` 时显示未启用。启动助手不会自动安装监控或更改应用授权。

- `cua-window.mjs` 把唯一窗口定位、句柄确认和读文字合并在一次 Node REPL 调用内。截图前后检查目标身份和窗口顺序。后台窗口返回 `not-front` 和文字。只有获得切换焦点的许可才传 `activate: true`。窗口列表的排序可能因宿主变化，仍需目视核对截图。模块不会拦截其他工具直接发起的截图。
- `window_guard.py` 供已部署的兼容监控加载。由普通用户进程提供安全读取、事务锁、备份目录和原子替换。用 `enrollment` 在本机登记已审核模块和指令段，把策略和模块摘要固定在监控中。只在本机保存模板、`window-policy.json` 和空的 `window-v1.enabled` 标记。移除这个标记只停用窗口保护。
- 监控复核桌面版、独立 CLI、Node REPL、Sky 和所有已缓存的 Computer Use 版本。连续两次检查稳定后，才能补回缺失的模块或原位置缺失的整段规则。恢复规则要求其余文件与登记时逐字节一致。修改过的文件、覆盖指令、未知接口或硬链接均保留并提示复核。体检的 `ready` 表示本地文件和接口检查通过。它不能证明新宿主的实际截图行为或远程延迟。

在仓库根目录运行 `py -3.12 -I -B -m unittest discover -s tests` 和 `node --test tests/window.test.mjs`。测试仅使用临时数据和模拟窗口。

## Optional Codex diagnostics

The optional window guard uses the existing standard-user monitor. Launch requests reuse its watcher, and Health exports only an enumerated window state. The adapter batches selection and text reads into one Node REPL call. Background targets fall back to text. Always check the returned image visually. The monitor validates cached API shapes and restores only enrolled missing files or an exact missing instruction section after a stable check and backup. Changed files and unknown interfaces require review. Local enrollment data stays outside this repository. A ready state does not measure latency or prove screen capture behavior.

Run the examples above from a trusted checkout with Python 3.11+ as a standard user. The default scan reads local configuration and a bounded log sample. Pass trusted absolute executable paths only for optional live probes. Those probes can create Codex logs, update caches and contact update services. A zero exit code indicates report generation only. Version 1.4.2 preserves the doctor score and explains two warnings separately. Host context requires the exact set of three missing browser variables and a matching desktop runtime. Indexed segments requires matching file identities, thread paths and segment indexes in read-only SQLite checks. This verifies inventory only. Incomplete scans, archived records and inventories over 4,096 files retain warnings.
