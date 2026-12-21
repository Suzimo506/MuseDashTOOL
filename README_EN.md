<div align="center">
  
[English](README_EN.md) | [简体中文](README.md)

<img src="Assets/MuseDashTOOL.ico" width="120" height="120" alt="MuseDashTOOL Logo" />

# MuseDashTOOL

**A modern, powerful, and easy-to-use modding platform designed for Muse Dash.**

[![release](https://img.shields.io/github/v/release/Suzimo506/MuseDashTOOL?color=31c2f2&label=release)](https://github.com/Suzimo506/MuseDashTOOL/releases/latest)
[![downloads](https://img.shields.io/github/downloads/Suzimo506/MuseDashTOOL/total?color=4EC94E&label=downloads)](https://github.com/Suzimo506/MuseDashTOOL/releases)
[![license](https://img.shields.io/badge/license-GPL--3.0-bd93f9)](LICENSE)

---

### 🎨 Preview

![Main Preview](Assets/Preview.png)

</div>

## ✨ Key Features

- 🚀 **Blazing Fast**: Deeply optimized file scanning and list loading logic.
- 📦 **Mod Management**: One-click import, enable/disable, batch deletion, online mod catalog, and online-play dependency downloads.
- 🎵 **Chart Management**: Fast download and preview for MDMC charts, plus integrated QQ group chart packs and local charter collections.
- 🔎 **Global Search**: Search MDMC and QQ group chart sources together to quickly find charts.
- 📁 **Chart Grouping**: Create and manage chart groups freely, organize charts across categories, and optionally download new charts to the candidate library by default.
- 🌐 **Online Lobby**: View Ensemble online nodes and rooms, inspect players, viewer chat, and in-game replies, and jump directly to online mod downloads.
- 🔧 **Config Editor**: Built-in intuitive mod configuration editor, no need to manually edit JSON/cfg files.
- 🌍 **Smart Translation**: Automatically use online translation services to easily read foreign mod descriptions.
- 🎨 **Personalization**: Support custom background images, blur, fonts, and theme colors.
- 🌐 **Multilingual UI**: Native Chinese and English interface, switchable in settings.

## 🛠️ Quick Start

### Requirements
- Windows 10/11 (x64)
- Game Version: Steam version of Muse Dash
- [MelonLoader](https://melonwiki.xyz/#/) installed (MuseDashTOOL can also help you install it with one click)

### Installation
1. Go to the [Releases](https://github.com/Suzimo506/MuseDashTOOL/releases) page and download the latest package.
2. Extract to any directory (**Do NOT extract to the game root directory**).
3. Run `MuseDashTOOL.exe`, and follow the prompts to select your game directory on first launch.

### Building from source

Install the .NET 9 SDK on Windows x64. The lobby requires an external version of `MDEN.Protocol` that supports snapshot deltas (`MdtSnapshotCodec`) and server-issued observer tickets. This repository excludes both the protocol source and the DLL.

To use a separately built library, run the following PowerShell command from the repository root with the actual DLL path.

```powershell
dotnet publish MuseDashTOOL.csproj -c Release -r win-x64 --self-contained true -p:MdenProtocolDll="C:\deps\MDEN.Protocol.dll"
```

If the protocol project is at `..\MuseDashEnsemble\MDEN\MDEN.Protocol\MDEN.Protocol.csproj`, omit `-p:MdenProtocolDll` to use the project reference. The single-file build produces `publish_output\MuseDashTOOL.exe`. Rebuild the client after editing the embedded upload page in `timing-zone/web`.

## ☕ Support & Donation

If you find MuseDashTOOL helpful and would like to support its ongoing maintenance (such as QQ group cloud storage, mirror domain rentals, CDN, and subsequent development), you can support the author through the following payment methods. Even without donation, the author promises that **MuseDashTOOL will remain permanently free and continuously maintained**! (๑>◡<๑)

> 💡 **Tip**: Since WeChat and Alipay do not support automatically retrieving the donor's name, if you add your name as a remark during transfer, the author will manually add your name to the sponsor list inside the app. Thank you for your generosity!

| Alipay (支付宝) | WeChat Pay (微信支付) |
| :---: | :---: |
| <img src="Assets/zfb.jpg" width="220" alt="Alipay" /> | <img src="Assets/wx.jpg" width="220" alt="WeChat Pay" /> |

## 🤝 Contributing

If you have great ideas or find a bug, feel free to submit an [Issue](https://github.com/Suzimo506/MuseDashTOOL/issues) or a [Pull Request](https://github.com/Suzimo506/MuseDashTOOL/pulls).

---

<div align="center">
An open-source initiative dedicated to the Muse Dash modding ecosystem.
</div>
