<div align="center">
  
[English](README_EN.md) | [简体中文](README.md)

<img src="Assets/MuseDashTOOL.ico" width="120" height="120" alt="MuseDashTOOL Logo" />

# MuseDashTOOL (喵斯兔)

**一个为《喵斯快跑》(Muse Dash) 设计的现代、功能强大且易于使用的模组管理平台。**

[![release](https://img.shields.io/github/v/release/Suzimo506/MuseDashTOOL?color=31c2f2&label=release)](https://github.com/Suzimo506/MuseDashTOOL/releases/latest)
[![downloads](https://img.shields.io/github/downloads/Suzimo506/MuseDashTOOL/total?color=4EC94E&label=downloads)](https://github.com/Suzimo506/MuseDashTOOL/releases)
[![license](https://img.shields.io/badge/license-GPL--3.0-bd93f9)](LICENSE)

---

### 🎨 界面预览

<!-- 这里可以放你的截图 -->
![主界面预览](Assets/Preview.png)
![主界面预览2](Assets/Preview2.png)

</div>

## ✨ 核心特性

- 🚀 **极速体验**：深度优化的文件扫描与列表加载逻辑。
- 📦 **模组管理**：支持一键导入、启用/禁用、批量删除、在线模组市场与联机模组依赖下载。
- 🎵 **谱面管理**：支持快速下载、试听 MDMC 社区谱面，并整合 QQ 群谱面与国内谱师曲包。
- 🔎 **全局搜索**：同时检索 MDMC 与 QQ 群谱面，快速定位想玩的谱面。
- 📁 **谱面分组**：支持自由创建与管理谱面分组，实现多维度的谱面整理，并可将新谱默认下载到候选区。
- 🌐 **联机大厅**：查看 Ensemble 联机节点与房间状态，浏览房间成员、观众聊天与游戏内回应，并可跳转下载联机模组。
- 🔧 **配置编辑**：内置直观的模组配置文件编辑器，无需手动翻找 JSON/cfg。
- 🌍 **智能翻译**：自动调用在线翻译服务，轻松阅读外语模组描述。
- 🎨 **个性化**：支持自定义背景图片、模糊度、字体以及主题色调。
- 🌐 **多语言支持**：原生支持中文与英文界面，可在设置中无缝切换。

## 🛠️ 快速开始

### 环境要求
- Windows 10/11 (x64)
- 游戏版本：Steam 版 Muse Dash
- 已安装 [MelonLoader](https://melonwiki.xyz/#/) (MuseDashTOOL也可协助你一键安装)

### 安装步骤
1. 前往 [Releases](https://github.com/Suzimo506/MuseDashTOOL/releases) 页面下载最新的压缩包。
2. 解压到任意目录（**请勿解压到游戏根目录**）。
3. 运行 `MuseDashTOOL.exe`，首次启动请按提示选择游戏所在目录。

### 从源码构建

在 Windows x64 上安装 .NET 9 SDK。联机大厅依赖外部的 `MDEN.Protocol`，需使用支持大厅增量快照（`MdtSnapshotCodec`）和服务端观察票据的兼容版本。协议源码和 DLL 均不随本仓库分发。

若已有单独构建的协议库，请从仓库根目录运行下面的 PowerShell 命令，并将示例路径替换为实际路径。

```powershell
dotnet publish MuseDashTOOL.csproj -c Release -r win-x64 --self-contained true -p:MdenProtocolDll="C:\deps\MDEN.Protocol.dll"
```

若协议项目位于 `..\MuseDashEnsemble\MDEN\MDEN.Protocol\MDEN.Protocol.csproj`，省略 `-p:MdenProtocolDll` 即可使用项目引用。生成的单文件程序位于 `publish_output\MuseDashTOOL.exe`。上传页随客户端编译，修改 `timing-zone/web` 后需要重新构建。

## ☕ 打赏支持

如果你觉得喵斯兔对你有帮助，并且希望支持它的后续维护（如QQ群谱面云存储、加速域名租赁、CDN和后续开发等），可以通过以下方式打赏作者。即使不打赏，作者也承诺**喵斯兔将永久免费并长期维护**！(๑>◡<๑)

> 💡 **提示**：由于微信/支付宝不支持自动获取打赏者姓名，如果您转账时备注了姓名，作者会手动将您的名字加入到软件的赞助者名单中。感谢您的支持！

| 支付宝 (Alipay) | 微信支付 (WeChat Pay) |
| :---: | :---: |
| <img src="Assets/zfb.jpg" width="220" alt="支付宝" /> | <img src="Assets/wx.jpg" width="220" alt="微信支付" /> |

## 🤝 参与贡献

如果你有好的想法或发现了 Bug，欢迎提交 [Issue](https://github.com/Suzimo506/MuseDashTOOL/issues) 或发起 [Pull Request](https://github.com/Suzimo506/MuseDashTOOL/pulls)。

---

<div align="center">
An open-source initiative dedicated to the Muse Dash modding ecosystem.
</div>
