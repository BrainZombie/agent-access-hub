# 组件与致谢

便携包包含 Microsoft .NET Runtime 和 Windows Desktop Runtime 8.0.34 x64。构建脚本从[微软发布元数据](https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json)核对发行版并锁定归档 SHA-512。运行时的许可和第三方声明随包放在 `runtime/LICENSE.txt` 和 `runtime/ThirdPartyNotices.txt`。更新运行时需重新核对两个归档的版本与摘要并整体打包。

以下项目作为设计参考，未把它们的源码、模型、账号服务或二进制编译进本程序。

- [PowerToys 模块设计](https://github.com/microsoft/PowerToys/blob/main/doc/devdocs/modules/readme.md) 与 [Flow Launcher](https://github.com/Flow-Launcher/Flow.Launcher) 提供模块分工和便携交付参考。
- [AntdUI](https://github.com/AntdUI/AntdUI) 提供 WinForms 绘制和交互参考。宿主使用系统绘图、自绘按钮、按需动画和系统字体。
- [Orca](https://github.com/stablyai/orca/blob/main/src/main/agent-hooks/README.md)、[CC Switch](https://github.com/farion1231/cc-switch) 和 [Magpie](https://github.com/yetone/magpie) 提供事件分层、按应用汇总和独立适配器的参考。
- [Windows AuthzAccessCheck](https://learn.microsoft.com/en-us/windows/win32/api/authz/nf-authz-authzaccesscheck) 说明基于安全描述符的访问判断。各应用名称和商标均属于各自所有者。本项目独立维护。
