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
