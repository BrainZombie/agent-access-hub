# Agent Access Hub

**Windows 上的智能体权限与本地服务面板**　[下载最新便携包](https://github.com/BrainZombie/agent-access-hub/releases/latest) · [适配范围](COMPATIBILITY.md) · [English](README.en.md)

从一个窗口追踪桌面应用、后端、执行壳和具体工作目录的访问权限。还可以检查 ChatGPT 桌面端、诊断 Orca 编排、管理 Strata、OMP Studio 和 ComfyUI。2.0 起原 ChatGPT 管理员助手和 Strata 工具由本项目统一维护。

## 首次使用

1. 在 Releases 下载 `AgentAccessHub-2.0.0-win-x64.zip` 和同名 `.sha256`。核对 SHA-256，完整解压到自己有写权限的可信本地目录。不要在压缩包内双击或单独复制 EXE。
2. 用普通权限打开 `AgentAccessHub.exe`。便携包带有私有 .NET 8 桌面运行时。无需注册服务、修改系统 PATH、配置 API 密钥或登录面板。未做商业代码签名，遇到安全提示请先核对下载来源和校验值。
3. 从 **权限概览 → 进程权限** 进入列表，选中实际进程。看右侧的执行链、令牌和每条文件访问结果。要检查自己的项目，点 **切换工作区**。要人工查看 ACL，点 **目录属性** 后进入 Windows 安全页。
4. 打开 **应用状态** 查看其他适配器。默认自动发现。只有自定义安装或需要可选健康查询时，才在 **路径与端口** 填入已信任的目录和本机端口，重新打开后生效。没有安装某个工具时，其他模块仍可用。

Windows 10 22H2 x64、Windows 11 x64 为目标平台。界面以简体中文为主。基础功能需要 Windows 自带的 .NET Framework 4.8 或更新版本、WMI 和桌面会话。增强体检另需 Python 3.11–3.15 和 Tk。具体实测范围和可选依赖见[适配表](COMPATIBILITY.md)。

## 常用操作

| 目标 | 入口和行为 |
| --- | --- |
| 定位一次拒绝 | **权限概览 → 执行链 → 详情** 查看短时进程，再到 **进程权限** 按 PID 筛选。按进程令牌与 DACL 分别判断列目录、创建文件、执行程序或读取特定文件。 |
| 排查 ChatGPT | **ChatGPT** 核对商店包、桌面、后端及 PowerShell。管理员启动、直接启动、复查、监控恢复和体检修复分别确认。 |
| 检查编排 | **Orca → 检查编排** 手动读取本地会话和派单汇总。**Pi → 检查目录** 检查扩展与可选的回环模型目录。均不提交新任务。 |
| 查看服务 | **模型与服务** 显示资源、档位、队列、忙闲和日志，提供预检、切换、停止、批量操作与只读诊断。切换可能启动引擎并发送本机探活请求。仅使用可信档位与启动脚本。 |
| 控制开销 | **详情 → 暂停本项** 可单独暂停本次面板中的某个检查器。关闭自动刷新会释放流式采样。F5 刷新当前概览，Ctrl + Tab 切换页面。 |
| 上游升级后出现异常 | **适配信息** 查看依赖的接口。遇到“待适配”请记录版本及缺失字段，等待适配器更新。可单独重试。 |

工具使用独立进程隔离故障。管理页按需载入，隐藏时停止页面定时刷新。概览主要刷新可见卡片。开启自动刷新时，ComfyUI 发现和执行壳采样可跨页持续，最小化时仅保留 ComfyUI 发现。每项检查有独立超时、退避、过期标记和最多 25 条内存记录。进程隔离不提供安全沙箱，请只运行可信发行包。

## 安全和隐私

- 查看概览不修改 ACL、UAC、智能体配置或模型。不要为监控所有工具长期提升整个面板。需要更高权限的操作会单独说明，已有高权限父进程可能让子进程继承其权限。
- 检测结果是本地证据。令牌允许不保证应用审批、沙箱、网络和远程账号也允许。0.5 秒快照可能漏掉极短进程。Windows 只能识别 WSL 启动壳，不能判断 Linux 内部权限。
- 设置只存放在 `%LOCALAPPDATA%\AgentAccessHub\paths.json`。修改会备份上一版。没有自动更新、遥测、开机自启或驻留服务。手动体检、更新查询和下载可能联网，管理动作可生成本地备份、日志或运行状态。
- 进程命令行仅用于本机候选识别。Antigravity 仅统计当前会话的进程名。不会读取它的凭据、配额、内部协议或注入代码。诊断结果及 CLI 输出可能含本机路径、模型名称和 PID，分享前请脱敏。
- 迁移时将已有的可信 Strata 工作目录指向原 `profiles.json` 所在目录。保留原有数据，无需复制个人配置到应用目录。旧版或外部启动的 ComfyUI 实例只读。更新时关闭面板，把新包解压到新目录再打开。保留旧包即可回退。

## 命令行

```powershell
Get-FileHash .\AgentAccessHub-2.0.0-win-x64.zip -Algorithm SHA256
.\AgentAccessHub.exe --json | ConvertFrom-Json
.\AgentAccessHub.exe --json Permissions | ConvertFrom-Json
.\AgentAccessHub.exe --json Orca --details | ConvertFrom-Json
.\runtime\dotnet.exe .\app\tools\Strata\llm.dll --help
```

`--json` 可选模块 `Permissions Shell ChatGPT Cua Pi Orca Dsh Claude Agy Strata Comfy Omp`。仅 Pi、Orca 支持追加 `--details`。退出码 0 表示检查器返回数据，仍需查看状态。2 表示至少一项检查失败，64 表示参数无效。独立调用 llm 时可用模块文档中的环境变量。

## 源码构建

在 Windows x64 上准备 PowerShell 7、.NET 8 SDK 和系统 .NET Framework x64 编译器。源码构建不要求安装任何智能体或下载模型。打包检查使用 Python 3.9+，首次打包需联网获取微软运行时并校验固定 SHA-512。

```powershell
.\build.ps1 -Test
.\out\dev\AgentAccessHub.exe --json | ConvertFrom-Json
python -X utf8 .\scripts\audit.py --source
.\scripts\package.ps1
```

开发构建使用已安装的 .NET 8 Desktop，发布构建在 `out\stage-…` 生成完整 ZIP 和校验文件。用干净检出打包，避免把机器状态放进源树。GitHub 的 Source code 压缩包只含源码。

- [宿主与检查协议](src/Host/Protocol.cs) · [智能体适配器](modules/Agents/README.md)
- [进程权限](modules/Permissions/README.md) · [ChatGPT 管理](modules/ChatGPT/README.md) · [本地服务](modules/Strata/README.md)
- [第三方组件与参考项目](THIRD-PARTY.md)

提交问题请说明 Windows 版本、应用版本、模块、预期行为、实际状态和可复现步骤。请勿附加完整日志、配置、会话内容、账号或密钥。
