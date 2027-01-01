# Strata、OMP Studio 与 ComfyUI

Strata、OMP Studio、ComfyUI 分别提供控制器、检查器和独立进程中的 WinForms 页面。共享的系统接口在 Platform，服务命令由 llm.exe 提供，跨服务交接统一由[资源调度](../../HANDOFF.md)处理。面板和检查器共用服务识别规则。安装包不含模型、档位、服务程序、会话内容或凭据。未配置时可以观察本机服务与资源。切换模型、启动应用等操作需要你已有的相应软件。

## 设置

在主窗口的路径设置中选择本地目录，保存后重开应用。CLI 同样读取本机路径设置，显式环境变量优先。可用 `llm paths` 核对生效路径。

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
- **GPU** 启动前检查显存、内存、系统提交余量和外部任务。专用实例通过 HubCoord 让路。llm 不再维护队列或执行跨服务回收。

## 启动保护

- 运行 llm comfy-check 只做检查。默认要求可用 RAM 和 GPU 显存分别达到各自容量的 10%，提交余量至少达到 RAM 门槛。使用 AGENTHUB_COMFY_MIN_RAM_GIB、AGENTHUB_COMFY_MIN_COMMIT_GIB、AGENTHUB_COMFY_MIN_VRAM_MIB 可以提高或降低门槛。也兼容 COMFY_MIN_FREE_RAM_GIB 和 COMFY_MIN_FREE_VRAM_MIB。工作流峰值可能超过启动门槛。
- GPU 启动脚本可调用 ComfyCheck.exe --launcher "脚本绝对路径" --port 8188。它需要可访问的 .NET 8 运行时。仅 0 允许继续，10 表示服务已就绪，其他结果均应中止。COMFY_STRATA_WAIT_SEC 仅对已知在途请求等待，最多 300 秒，服务仍驻留时会拒绝启动。脚本内的资源限制也会生效。
- 受管实例记录存放在 %LOCALAPPDATA%\AgentAccessHub\comfy\state，可用 AGENTHUB_COMFY_STATE 指向独立目录。兼容读取旧工作目录下的记录。脚本预检不会取得实例的控制权。直接启动 Python、第三方脚本和已上线服务接收的请求不能靠本检查同步。
- “让路 ComfyUI”只在确认目标脚本存在后手动停止空闲、归属明确的 Strata。不会启动另一项服务。启动操作不会自动卸载模型、抢占外部实例或清队列。

## 使用与集成

`llm list --json` 查询档位，`llm doctor --json` 体检，`llm check <id>` 预检，`llm dry <id>` 演练。使用 `llm panel --help` 查看三项服务的命令行操作。批量启停仅涉及 Strata 和 OMP Studio。面板没有启动时的日志轮转。主动切换成功后沿用 Core 的日志轮转。仅主动操作期间的界面日志会脱敏后写入工作目录下的 `logs`。引擎提示从日志中提取重复截停等信号。Pi 和 OMP 会话压缩监测默认关闭。手动勾选后，仅在页面可见时监听文件变化并从变化文件末尾提取压缩时间。取消勾选或切页后释放监听器。

在模块目录执行以下命令。编译需要 .NET 8 Windows Desktop SDK，运行需要 x64 桌面运行时。

```powershell
.\build.ps1 -OutputDir (Join-Path $PWD 'obj\smoke')
dotnet run --project .\OfflineChecks\OfflineChecks.csproj -c Release
```

输出包括 `views\Strata\HubView.Strata.dll`、`tools\Strata\llm.exe` 和 `views\Strata\StrataOps.Core.dll`。保留各自目录中的依赖。宿主在 STA 线程调用 `AIHub.StrataView.Create()` 挂载子窗，切页时隐藏并复用。页面可见时，有服务在线每 5 秒刷新，无服务在线每 8 秒刷新。隐藏页面和执行管理操作期间暂停轮询。退出时通过页面关闭钩子判断是否仍有操作，任务执行时可拒绝关闭。

从仓库根目录运行 .\build.ps1 -WithoutService Omp -OutputDir .\out\no-omp 可以在没有 OMP 源码的情况下构建其余模块。同样支持 Strata 和 Comfy。精简构建需使用全新输出目录，省略依赖完整服务集的 CLI、组合操作和跨模块测试。

## 验证范围

离线检查覆盖多项断言，包括空目录、随机端口、多实例、未知队列、错误字段类型、模型不一致、OMP 未知状态与启动配置缺失。测试使用合成数据和模拟进程表。另已运行真实 CLI，验证空目录返回空档位列表、缺失档位返回退出码 2、已有档位目录可只读解析。离线测试未变更服务或执行 GPU 交接。这些检查不能证明任一上游新版本已通过端到端测试。
