# Agent Access Hub

**Windows 上的智能体权限与本地服务面板**　[下载最新便携包](https://github.com/BrainZombie/agent-access-hub/releases/latest) · [适配范围](COMPATIBILITY.md) · [English](README.en.md)

从一个窗口追踪桌面应用、后端、执行壳和具体工作目录的访问权限。还可以检查 ChatGPT 桌面端、诊断 Orca 编排、管理 Strata、OMP Studio 和 ComfyUI。2.0 起原 ChatGPT 管理员助手和 Strata 工具由本项目统一维护。

## 2.9.0 升级提示

从 2.5.0 升级可直接解压新包，保留原有服务目录。Strata、ComfyUI 和 OMP Studio 有各自的页面。单卡双向交接从 **资源调度** 开始，先做只读预演。旧的 GPU 租约命令和独立 DLL 入口已移除，脚本用户请先看[命令迁移](HANDOFF.md)。

点击卡片正文打开详情。**需关注** 逐项打开本页异常，查看不会触发修复。用 **Ctrl + 1–8** 直达侧栏页面，**Ctrl + Tab** 和 **Ctrl + Shift + Tab** 前后切换。两张插画内置于程序，运行时不连接图像生成服务。见[2.9.0 实机验证记录](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/docs/2.9.0-validation.zh-CN.md)。

## 首次使用

1. 在 Releases 下载对应版本的 Windows x64 ZIP 和同名 `.sha256`。核对 SHA-256，完整解压到自己有写权限的可信本地目录。不要在压缩包内双击或单独复制 EXE。
2. 双击 `AgentAccessHub.exe`。图形面板需要管理员权限，Windows 按本机 UAC 策略请求授权。取消即退出。请仅使用同一桌面账户，保护好整个解压目录，不要使用其他人可写的目录。便携包带有私有 .NET 8 桌面运行时。无需注册服务、修改系统 PATH、配置 API 密钥或登录面板。未做商业代码签名，遇到安全提示请先核对下载来源和校验值。
3. 从 **权限概览 → 进程权限** 进入列表，选中实际进程。看右侧的执行链、令牌和每条文件访问结果。要检查自己的项目，点 **切换工作区**。要人工查看 ACL，点 **目录属性** 后进入 Windows 安全页。
4. 打开 **应用状态** 查看其他适配器。默认自动发现。只有自定义安装或需要可选健康查询时，才在 **路径与端口** 填入已信任的目录和本机端口，重新打开后生效。没有安装某个工具时，其他模块仍可用。

Windows 10 22H2 x64、Windows 11 x64 为目标平台。界面以简体中文为主。基础功能需要 Windows 自带的 .NET Framework 4.8 或更新版本、WMI 和桌面会话。增强体检另需 Python 3.11–3.15 和 Tk。具体实测范围和可选依赖见[适配表](COMPATIBILITY.md)。

## 区分安装、配置、登录和可用性

概览卡片从左到右显示四项证据。打开 **详情** 可查看判断依据。只发现命令包装脚本时显示入口线索。用户配置、应用内登录、本机接口和实际模型请求分别判断。局部验证只覆盖详情中列出的能力，例如 DSH 健康接口、Pi 模型目录或 Orca 编排查询。服务卡的接口正常只代表相应状态或队列可读。

**Claude Code** 和 **ChatGPT · Codex** 的 **详情 → 检查 CLI 登录** 仅在手动触发时运行普通桌面账户的签名 CLI。结果注明查询时间，下次常规采样恢复未确认。独立 Codex CLI 的状态不代表桌面账号。检查器不发起登录、不提交推理、不切换提供商。CLI 仍会按自身设计加载本机设置，请只在信任本机配置时执行。

## 先判断哪一层受限

在模块卡片点 **详情 → 本项权限** 查看当前快照。点 **管理员复查** 会启动独立检查器重新采样，面板和目标都保持已有权限。两份管理员快照可对照变化。若需要普通权限与管理员权限对比，可从普通 PowerShell 运行下方的单次复查命令。

| 看到的证据 | 下一步 |
| --- | --- |
| 观察受限、候选未核实 | 检查器没能读取全部字段。用独立复查补充证据。结果仍不可见时核对 WMI、账户和版本。 |
| 普通权限、已提升、权限混合 | 按进程核对实际令牌。桌面端、后台和执行壳可能不同。相同 PID 还要核对创建时间。 |
| 规则拒绝 | 目标令牌在特定对象的 DACL 上被拒绝。先核对操作和路径，优先只授予所需访问。 |
| 规则待定 | 可能是对象缺失、链接路径、不可读取或暂不支持。保留未确认状态。 |

复查通过本机管道返回，不写入结果文件。检查器固定路径和摘要，只允许预设范围。取消请求或检查失败保留原结果。不能使用其他管理员账户代查。**进程权限** 页可切换常规和复查快照，退出复查后恢复轮询。**ChatGPT** 页按桌面 PID 区分多个实例，管理员复查与启动、体检和恢复功能各自独立。Antigravity 不提供权限复查。

CUA 操作同级窗口通常无需提权，向更高完整性的窗口发送输入可能受到 [Windows UIPI](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) 限制。注册自己名下的普通计划任务通常无需提权，注册以最高权限运行的任务通常需要提升，具体取决于[任务主体、UAC 和访问策略](https://learn.microsoft.com/en-us/windows/win32/taskschd/security-contexts-for-running-tasks)。面板不会为复查注册计划任务。

## 一键启动 ChatGPT

在 **权限概览 → ChatGPT · Codex** 选择 **管理员启动** 或 **普通启动**。也可以打开 **ChatGPT** 页，直接点 **管理员启动** 或 **普通权限启动**。启动结果在原处显示，面板本身保持管理员权限。

已有桌面实例时只刷新状态。需要切换权限时，先保存工作，从托盘完全退出 ChatGPT，再选择启动方式。普通启动需要同一账户的普通权限 Windows 桌面，无法确认时会取消。启动不会自动恢复 CUA 监控。

## 处理 ChatGPT 多实例

1. 打开 **ChatGPT → 实例管理**。查看各窗口所属的桌面 PID、权限、启动时间、来源和后端。需要重新核对时，在这里点 **管理员只读复查**，再选择目标。
2. 收到通知时可从任务栏或 Alt + Tab 切回原窗口。点击通知可能触发另一次应用激活。实例管理按需比对过去一天的应用启动和通知清除时间，无法据此确定谁点击了通知。面板不拦截通知、不安装钩子，也不更改派发或启动策略。
3. 只有一个已核实的管理员实例和一个符合条件的隐藏通知副本并存时，才可能开放 **请求正常关闭**。独立 Codex CLI、Orca 等启动的桌面端、可见窗口、来源不明或有任务迹象的实例只读。不会自动退出任何进程。请先核对远程任务、未保存输入等本机无法确认的状态。
4. 超时后不会自动重试。仅在管理员后端持有会话文件、目标仍符合保护条件时，才提供单独输入 PID 的强制结束选项。强制结束可能丢失该副本的工作。详见[保护条件和限制](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/modules/ChatGPT/README.md)。

## 常用操作

| 目标 | 入口和行为 |
| --- | --- |
| 定位一次拒绝 | **权限概览 → 执行链 → 详情** 查看短时进程，再到 **进程权限** 按 PID 筛选。按进程令牌与 DACL 分别判断列目录、创建文件、执行程序或读取特定文件。 |
| 排查 ChatGPT | **ChatGPT** 核对商店包、桌面、后端及 PowerShell。管理员兼容启动、监控恢复和体检修复另行确认。 |
| 检查 Claude Code | **应用状态 → Claude Code** 区分命令入口、用户设置和同名进程。可在 **路径与端口** 指定入口目录供静态检查。CC Switch 预设或直连指针不能证明实际请求去向。 |
| 检查编排 | **Orca → 检查编排** 手动读取本地会话和派单汇总，按记录关联最近派单的协调者、工人、运行模型及释放状态。**Pi → 检查目录** 检查扩展与可选的回环模型目录。均不提交新任务。Strata 服务端口也用于资源预检，仅填写实际的 Strata 端口。 |
| 查看服务 | 在 **Strata** 查看模型档位和资源，在 **ComfyUI** 查看各实例、队列与启动预检，在 **OMP Studio** 单独管理桌面端和主机。组合操作会列明成员并要求确认。切换可能启动引擎并发送本机探活请求。仅使用可信档位与启动脚本。 |
| 协调显存 | **资源调度** 可只读预演两个方向，查看设备余量和等待原因。按需开启单卡双实例，等待已接收任务自然完成，再释放并复测。原有端口不受控。详见[专用入口与限制](HANDOFF.md)。 |
| 控制开销 | **详情 → 暂停本项** 可单独暂停本次面板中的某个检查器。关闭自动刷新会释放流式采样。F5 刷新当前概览，Ctrl + Tab 切换页面。 |
| 上游升级后出现异常 | **适配信息** 查看依赖的接口。遇到“待适配”请记录版本及缺失字段，等待适配器更新。可单独重试。 |

会话压缩监测默认关闭，分别在 Pi 详情和 OMP Studio 页手动开启。工具使用独立进程隔离故障。管理页按需载入，隐藏时停止页面定时刷新。概览主要刷新可见卡片。开启自动刷新时，ComfyUI 发现和执行壳采样可跨页持续，最小化时仅保留 ComfyUI 发现。每项检查有独立超时、退避、过期标记和最多 25 条内存记录。进程隔离不提供安全沙箱，请只运行可信发行包。

## 安全和隐私

- 查看概览不修改 ACL、UAC、智能体配置或模型。图形界面使用管理员令牌。面板启动的子进程可能继承该权限，请只配置可信的程序、目录和启动脚本。监测不会提升已经运行的智能体。
- 检测结果是本地证据。令牌允许不保证应用审批、沙箱、网络和远程账号也允许。0.5 秒快照可能漏掉极短进程。Windows 只能识别 WSL 启动壳，不能判断 Linux 内部权限。
- 设置只存放在 `%LOCALAPPDATA%\AgentAccessHub\paths.json`。修改会备份上一版。没有自动更新、遥测、开机自启或系统服务。仅在明确启动专用协作后，协调器和两端才会独立运行，需在资源调度页退出。手动体检、更新查询和下载可能联网，管理动作可生成本地备份、日志或运行状态。
- 进程命令行仅用于本机候选识别。Antigravity 仅统计当前会话的进程名。不会读取它的凭据、配额、内部协议或注入代码。诊断结果及 CLI 输出可能含本机路径、模型名称和 PID，分享前请脱敏。
- 迁移时将已有的可信 Strata 工作目录指向原 `profiles.json` 所在目录。保留原有数据，无需复制个人配置到应用目录。旧版或外部启动的 ComfyUI 实例只读。竞争服务仍驻留、状态未知或资源不足时，面板会拒绝启动。可用“让路 ComfyUI”手动停止已确认空闲的受管 Strata，然后单独启动 ComfyUI。外部直接执行 Python 或向在线服务提交任务不受启动预检控制。更新时关闭面板，把新包解压到新目录再打开。保留旧包即可回退。

## 命令行

```powershell
Get-FileHash .\AgentAccessHub-*-win-x64.zip -Algorithm SHA256
.\AgentAccessHub.exe --json | ConvertFrom-Json
.\AgentAccessHub.exe --json Permissions | ConvertFrom-Json
.\AgentAccessHub.exe --json Orca --details | ConvertFrom-Json
.\AgentAccessHub.exe --json Claude --details | ConvertFrom-Json
.\AgentAccessHub.exe --json ChatGPT --details | ConvertFrom-Json
.\AgentAccessHub.exe --access Pi | ConvertFrom-Json
# 仅显式使用 --recheck 才请求管理员只读复查
.\AgentAccessHub.exe --recheck ChatGPT | ConvertFrom-Json
$env:DOTNET_ROOT_X64 = (Resolve-Path .\runtime).Path
.\app\tools\Strata\llm.exe --help
.\app\tools\Coordination\HubCoord.exe status
```

`--json` 可选模块 `Permissions Shell ChatGPT Cua Pi Orca Dsh Claude Agy Strata Comfy Omp`。追加 `--details` 可手动检查 Pi 目录、Orca 编排、Claude 或 Codex CLI 登录。常规命令行查询沿用调用方权限。退出码 0 表示检查器返回数据，仍需查看状态和可选的 `data.readiness`。2 表示至少一项检查失败，64 表示参数无效。

`--access <模块>` 只返回常规证据。`--recheck <模块>` 返回常规和管理员两份结果，字段包括 `observerBefore`、`observerAfter`、`baseline`、`review` 和 `error`。两者均支持上述模块，Agy 除外。ChatGPT 返回包身份和桌面链摘要，其他模块返回目标进程与规则。Strata 和 ComfyUI 复查只核对已识别的进程身份与访问规则，不能借此控制服务。独立调用 llm 时可用模块文档中的环境变量。2.9 起，跨服务 GPU 调度统一使用 HubCoord。使用旧脚本前请查看[迁移说明](HANDOFF.md)。

## 源码构建

在 Windows x64 上准备 PowerShell 7、.NET 8 SDK、Go 1.22+（已测 1.26.7）和系统 .NET Framework x64 编译器。源码构建不要求安装任何智能体或下载模型。离线测试和打包检查使用 Python 3.11+，首次打包需联网获取微软运行时并校验固定 SHA-512。

```powershell
.\build.ps1 -Test
.\out\dev\AgentAccessHub.exe --json | ConvertFrom-Json
python -X utf8 .\scripts\audit.py --source
.\scripts\package.ps1
```

执行 `.\scripts\verify-review.ps1` 可验证复查通道及非法范围拒绝。显式增加 `-RequestAdmin -Scopes ChatGPT` 才会在该测试中请求管理员复查。测试会查看当前桌面的进程，不主动启动智能体。

开发构建使用已安装的 .NET 8 Desktop，发布构建在 `out\stage-…` 生成完整 ZIP 和校验文件。用干净检出打包，避免把机器状态放进源树。GitHub 的 Source code 压缩包只含源码。

- [宿主与检查协议](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/src/Host/Protocol.cs) · [智能体适配器](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/modules/Agents/README.md)
- [进程权限](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/modules/Permissions/README.md) · [ChatGPT 管理](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/modules/ChatGPT/README.md) · [本地服务](https://github.com/BrainZombie/agent-access-hub/blob/v2.9.0/modules/Strata/README.md)
- [第三方组件与参考项目](THIRD-PARTY.md)

提交问题请说明 Windows 版本、应用版本、模块、预期行为、实际状态和可复现步骤。请勿附加完整日志、配置、会话内容、账号或密钥。
