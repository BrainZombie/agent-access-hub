# 组件与致谢

便携包包含 Microsoft .NET Runtime 和 Windows Desktop Runtime 8.0.34 x64。构建脚本从[微软发布元数据](https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json)核对发行版并锁定归档 SHA-512。运行时的许可和第三方声明随包放在 `runtime/LICENSE.txt` 和 `runtime/ThirdPartyNotices.txt`。更新运行时需重新核对两个归档的版本与摘要并整体打包。

显存采样采用 [Berth 的 ParseDevices](https://github.com/T-Crypt/berth/blob/411c80312f20b4bfb5f619a30e503dccf0ae1d6a/internal/gpu/gpu.go#L431-L470) 的 C# 移植，并改编了对应的解析测试。Copyright 2026 Trevin Tindall (T-Crypt)。本项目保留 MiB 单位，增加设备编号去重、异常读数拒绝与最小余量选择。随附 [Apache-2.0 许可](third_party/berth/LICENSE)、[NOTICE](third_party/berth/NOTICE) 和上游第三方声明。

`BerthSafe.exe` 还采用同一提交中 [runner](https://github.com/T-Crypt/berth/blob/411c80312f20b4bfb5f619a30e503dccf0ae1d6a/internal/runner/runner.go) 的任务边界等待代码。修改版以标准输入输出协商封闭、排空、卸载、复测和准入，去掉进程控制与强制终止路径。未分发原守护程序或品牌资源。Go 编译的运行时与标准库按随包 [LICENSE](third_party/go/LICENSE) 和 [PATENTS](third_party/go/PATENTS) 声明提供。

专用 Worker 通过本机现有 Strata 和 ComfyUI 安装导入其服务接口。发行包只含本项目的适配脚本，不包含上游服务、解释器和模型。

两张概览插画以提供的角色参考图为基础，分别使用 OpenAI 图像生成工具和 Google Antigravity 的图像生成工具制作。运行时从本地资源加载。角色插画不代表相关厂商的认可或合作。

以下项目作为设计参考，未把它们的源码、模型、账号服务或二进制编译进本程序。

- [PowerToys 模块设计](https://github.com/microsoft/PowerToys/blob/main/doc/devdocs/modules/readme.md) 与 [Flow Launcher](https://github.com/Flow-Launcher/Flow.Launcher) 提供模块分工和便携交付参考。
- [AntdUI](https://github.com/AntdUI/AntdUI) 提供 WinForms 绘制和交互参考。宿主使用系统绘图、自绘按钮、按需动画和系统字体。
- [Orca](https://github.com/stablyai/orca/blob/main/src/main/agent-hooks/README.md)、[CC Switch](https://github.com/farion1231/cc-switch) 和 [Magpie](https://github.com/yetone/magpie) 提供事件分层、按应用汇总和独立适配器的参考。
- [Windows AuthzAccessCheck](https://learn.microsoft.com/en-us/windows/win32/api/authz/nf-authz-authzaccesscheck) 说明基于安全描述符的访问判断。各应用名称和商标均属于各自所有者。本项目独立维护。
