# Strata、OMP Studio 与 ComfyUI

此模块包含共享控制器、WinForms 视图和命令行工具。面板和检查器共用服务识别规则。安装包不含模型、档位、服务程序、会话内容或凭据。未配置时可以观察本机服务与资源。切换模型、启动应用等操作需要你已有的相应软件。

## 设置

在主窗口的路径设置中选择本地目录，保存后重开应用。单独运行 `llm.exe` 时可以在启动它的进程中设置下列环境变量。可用 `llm paths` 核对生效路径。

| 变量 | 目录约定 |
| --- | --- |
| `AGENTHUB_STRATA_HOME` | 默认 `%LOCALAPPDATA%\AgentAccessHub\strata`。读取 `profiles.json`、`profiles` 和 `state\active.json`。可设置为已有的可信 Strata 工作目录。 |
| `AGENTHUB_STRATA_CLI_HOME` | 可选的 Strata 引擎控制目录，单个档位的设置优先。 |
| `AGENTHUB_OMP_HOME` | OMP Studio 桌面端或主机目录。识别 `OMP Studio.exe`，主机需有 `node\node.exe` 与 `web\host.mjs`，或 `omp-studio-web.cmd`。也会在当前用户的标准安装位置查找桌面端。 |
| `AGENTHUB_COMFY_HOME` | 含 `launch_comfyui.cmd` 或 `run_nvidia_gpu.bat` 的根目录。无需填写即可发现临时 Python 实例及随机端口。 |

Strata 档位清单使用 `strata-ops/3` 系列结构，支持 `default_profile` 与 `profiles` 数组。每档指定 `id`、`model_name`、`profile_file` 和可选的 `control_dir`。后两个路径可相对于工作目录。默认控制目录为工作目录下的 `strata-cli`，需提供 `strata.py` 与 `python\python.exe`。档位引用的引擎可执行文件、分词器和启动参数由本机管理，请仅使用可信清单。

## 接口兼容与只读降级

按实际响应中的字段和进程归属判断兼容性。版本号不能单独证明兼容。缺失关键字段时保留可验证的状态，并禁用依赖它的控制操作。

- **Strata** 通过本机 `/health` 和 `/v1/status` 交叉检查。只允许停止或替换归属已确认、两端均报告 `loaded: true`、模型名相同且 `activity.in_flight` 为整数 0 的引擎。状态缺失、模型不一致或忙碌时禁止切换和停止。即使使用强制参数也不会按程序名清理其他实例。资源与上下文显示以实时字段为准。
- **OMP Studio** 读取主机 `status` 的 `runtimeStatus` 或 `runtime_status`，并要求 `busy` 为布尔值。只有运行时为 `ready`、明确不忙且没有重启阻止项时才允许控制。停止前重新确认本会话的端口 PID 和程序路径。仅调用主机普通停止，不强制清理其他进程。缺主机、命令失败、未知状态或字段变化时显示只读提示。
- **ComfyUI** 结合进程、监听端口与本机 `/api/prompt` 返回的 `exec_info.queue_remaining` 判断。只读取队列数量。多实例、外部脚本、临时端口、队列未知或忙碌时禁止停止与重启。只管理由本版面板或 CLI 启动、端口和进程创建信息均匹配的实例。仅有端口监听不会认定为 ComfyUI。
- **GPU** 保留显存、内存、提交量门槛与租约调度。未配置目标服务启动参数时，自动启动型租约会在回收其他服务前拒绝执行。单独申请租约、切换、回收或释放均可能改变服务状态。

## 使用与集成

`llm list --json` 查询档位，`llm doctor --json` 体检，`llm check <id>` 预检，`llm dry <id>` 演练。使用 `llm panel --help` 查看三项服务的命令行操作。批量启停仅涉及 Strata 和 OMP Studio。面板没有启动时的日志轮转。主动切换成功后沿用 Core 的日志轮转。仅主动操作期间的界面日志会脱敏后写入工作目录下的 `logs`。引擎提示从日志中提取重复截停等信号。Pi 和 OMP 会话压缩监测默认关闭。手动勾选后，仅在页面可见时监听文件变化并从变化文件末尾提取压缩时间。取消勾选或切页后释放监听器。

在模块目录执行以下命令。编译需要 .NET 8 Windows Desktop SDK，运行需要 x64 桌面运行时。

```powershell
.\build.ps1 -OutputDir (Join-Path $PWD 'obj\smoke')
dotnet run --project .\OfflineChecks\OfflineChecks.csproj -c Release
```

输出包括 `views\Strata\HubView.Strata.dll`、`tools\Strata\llm.exe` 和 `lib\StrataOps.Core.dll`。保留各自目录中的依赖。宿主在 STA 线程调用 `AIHub.StrataView.Create()` 挂载子窗，切页时隐藏并复用。页面可见时，有服务在线每 5 秒刷新，无服务在线每 8 秒刷新。隐藏页面和执行管理操作期间暂停轮询。退出时通过页面关闭钩子判断是否仍有操作，任务执行时可拒绝关闭。

## 验证范围

离线检查已通过 31 项断言，包括空目录、随机端口、多实例、未知队列、错误字段类型、模型不一致、OMP 未知状态与启动配置缺失。测试使用合成数据和模拟进程表。另已运行真实 CLI，验证空目录返回空档位列表、缺失档位返回退出码 2、已有档位目录可只读解析。离线测试未变更服务或实际执行 GPU 租约操作。这些检查不能证明任一上游新版本已通过端到端测试。
