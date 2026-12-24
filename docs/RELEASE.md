# 发布新版暮屏

应用内更新仅在用户主动点击时进行。检查地址固定在 [LemonPenis/Dusk 的最新稳定版](https://api.github.com/repos/LemonPenis/Dusk/releases/latest)。如果派生自己的版本，发布前请将 `src/ReleaseClient.cs` 中的 Repository 和说明里的下载链接指向自己的仓库。

1. 更新 `src/Program.cs` 的 AssemblyVersion 和 AssemblyFileVersion，以及 `src/Dusk.manifest` 的 version。使用四段数字，末段必须为 0。例如 `1.2.0.0` 对应 Git 标签 `v1.2.0`，前三段必须比上一版高。
2. 在干净的 Windows 工作区运行 `.\build.ps1 -Test -Package`。确认下载、替换、回滚、UI 与原有调光功能测试通过。提交源代码并推送至 main。
3. 在对应提交上创建 GitHub Release 草稿，使用上述标签。上传 `dist` 中的 Dusk.exe、Dusk-Windows.zip、Dusk-Source.zip 和 SHA256SUMS.txt。必须包含单独的 Dusk.exe，不能只上传 ZIP。每个版本使用新标签。
4. 核对 GitHub 返回的 Dusk.exe 大小和 sha256 摘要与本地一致。附件完备后发布为最新正式版。草稿和预发布不会作为更新来源。
5. 在同一份构建目录运行 `.\tools\VerifyRelease.ps1`。该命令调用程序使用的匿名下载逻辑，将远端文件与本地发布文件比对。检查不执行下载的文件。

发布权限决定了哪些文件会被客户端信任。SHA-256 用于核对 GitHub 发布的原始内容，不提供独立的发布者身份证明。请妥善保护具有写入和发布权限的账户。
