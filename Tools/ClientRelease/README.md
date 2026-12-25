# 喵斯兔增量发布

1.6.0 是第一份基线。保存实际发给用户的单文件 MuseDashTOOL.exe 及对应的 client.json。相同版本重新编译的文件可能不同，不能覆盖已发布的基线。

每次发布先提升项目版本、程序集版本和文件版本，发布 Windows x64 单文件。用上一个正式版原件和新文件生成差量并验证。

```powershell
dotnet run -c Release --project Tools/ClientRelease -- next 上一版/client.json 上一版/MuseDashTOOL.exe 新版/MuseDashTOOL.exe 新的输出目录
```

输出为 update.mdt 和带签名的 client.json。发布端将补丁写入私有 COS 的 charts/client/updates/ 目录，读回验证后再切换清单。保留历史补丁，跨版本用户将按顺序补齐。首次安装仍需完整程序。客户端找不到完全匹配的起点时会提示手动安装。

发布签名使用发布者 Windows 用户的 CNG 密钥 MuseDashTOOL.Publisher.v1。这里仅含公钥。请保管好该用户的密钥，换机或删除密钥前需安排信任迁移。独立分支可使用自己的密钥，并同步更换客户端和服务端公钥。

只测试生成与还原，不签名、不上传，可执行以下命令。

```powershell
dotnet run -c Release --project Tools/ClientRelease -- test 旧版.exe 新版.exe
```

## 单独更新 MelonLoader 安装包

仅替换签名清单中的 MelonLoader 0.7.5 组件，保持程序基线、增量链、运行库和 BetterMD 不变。准备以下原件，构建工具会检查每个文件的 SHA-256。

- MelonLoader 0.7.5 的 `MelonLoader.x64.zip`
- 懒人包内配套的 Cpp2IL 2022.1.0-pre-release.19 程序 `Cpp2IL.exe` 和 `Cpp2IL.Plugin.StrippedCodeRegSupport.dll`，不混用旧版 .10 或其他版本的插件
- Unity 2019.4.41 的依赖压缩包 `UnityDependencies_2019.4.41.zip`

```powershell
dotnet run -c Release --project Tools/ClientRelease -- loader 当前版/client.json 原件目录 新的输出目录
```

先在临时游戏目录检查全新安装、升级、补缺和首次解压后的状态。将输出的 client.json 和 melonloader.zip 交给服务端的 `publish_client.py --loader 输出目录`。发布后验证线上清单、签名下载和文件哈希，备份并同步当前版归档中的 client.json，保留原始可执行文件。

### 生成按需修复包

```powershell
dotnet run -c Release --project Tools/ClientRelease -- parts 当前版/client.json 当前版/melonloader.zip 新的输出目录
```

用已签名清单对应的整包生成 core、entry、cpp2il、unity 四个 ZIP。核对文件集合、内容哈希和安装结果后，使用 `publish_client.py --parts 输出目录`。只增加可选的 LoaderParts 字段，保留原有整包和升级路径。更新整包会清除旧分包，需要重新生成。
