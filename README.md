# Starward Plus

Starward Plus 是基于 [Starward](https://github.com/Scighost/Starward) 的第三方 Windows 游戏启动器。项目在原版基础上加入游戏概览、实时便笺、游玩记录、界面动效和独立安装等功能。

本项目由 lithium_carp 与 Codex 开发维护，与 Starward 原作者及米哈游没有官方关联。

## 获取和使用

目前公开的是源码。安装包和发布版本请以本仓库的 Releases 页面为准。安装器将 Plus 的程序和数据独立存放，可选择数据目录。升级前请退出正在运行的 Plus。详情见 [安装与更新](docs/INSTALLER.md)。

## 源码构建

需要 Windows x64、PowerShell 7、Git 和项目所要求的 .NET SDK，SDK 版本见 [global.json](global.json)。在源码根目录运行：

```powershell
./scripts/build-plus.ps1
```

可通过环境变量 DOTNET_ROOT 指定 SDK 目录，通过 NUGET_PACKAGES 指定 NuGet 缓存。默认使用当前用户的 NuGet 缓存。编译会还原项目依赖。生成安装器需要 Inno Setup 和单独的构建与验证流程。

公开源码不附带游戏字体。未提供字体时自动使用默认字体。请勿自行重新分发未取得授权的字体，见 [字体说明](docs/GAME-FONTS.md)。

## 同步上游

原版跟踪分支为 `main`，Plus 开发分支为 `plus`。更新步骤和冲突处理原则见 [同步 Starward 上游](docs/UPSTREAM.md)。

## 上游与许可

感谢 Scighost 和 Starward 的所有贡献者。原项目的版权声明及 MIT 许可证保留在 [LICENSE](LICENSE)。第三方组件见 [鸣谢](docs/ThirdParty.md)，各依赖的许可仍分别适用。游戏名称及相关资源的权利归各自权利人所有。
