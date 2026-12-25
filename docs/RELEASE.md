# 发布新版暮屏

应用内更新仅在用户主动点击时进行。检查地址固定在 [LemonPenis/Dusk 的最新稳定版](https://api.github.com/repos/LemonPenis/Dusk/releases/latest)。如果派生自己的版本，发布前请将 `src/ReleaseClient.cs` 中的 Repository 和说明里的下载链接指向自己的仓库。

1. 更新 `src/Program.cs` 的 AssemblyVersion 和 AssemblyFileVersion，以及 `src/Dusk.manifest` 的 version。使用四段数字，末段必须为 0。例如 `1.2.0.0` 对应 Git 标签 `v1.2.0`，前三段必须比上一版高。
2. 撰写 `docs/releases/v版本号.md`，在 Windows 工作区运行 `.\build.ps1 -Stage -Test -Package`。例如使用本地可信的旧程序运行 `.\build\VerifyUpgrade.exe dist\Dusk.exe 1.1.1 build\release\Dusk.exe`。它在隔离目录使用旧程序的更新器测试版本校验、替换和还原，不启动新文件。
3. 将经过检查的变更提交到 main。拉取请求和 main 提交会在 Windows 上执行自动构建测试。测试通过后在目标提交上创建新标签并推送，例如 `git tag v1.1.1` 和 `git push origin v1.1.1`。每个版本独立使用新标签。
4. 标签触发 [.github/workflows/windows.yml](../.github/workflows/windows.yml)。运行器重新构建和测试，使用 `tools/Publish.ps1` 检查标签、提交、版本和更新顺序，创建草稿并上传 Dusk.exe、Dusk-Windows.zip、Dusk-Source.zip 和 SHA256SUMS.txt。四个附件与 GitHub 返回的长度和 SHA-256 均一致后才发布。发生上传错误时检查草稿，避免发布不完整的版本。
5. 发布后运行器自动执行 `.\tools\VerifyRelease.ps1`，使用应用的匿名更新逻辑对比发布文件。可在本机运行 `.\build\VerifyUpgrade.exe dist\Dusk.exe 1.1.1` 验收从可信旧版下载最新正式版并回滚的路径。框架编译器生成的不同构建可能摘要不同，应以发布构建的 SHA256SUMS.txt 为准。

发布权限决定了哪些文件会被客户端信任。SHA-256 用于核对 GitHub 发布的原始内容，不提供独立的发布者身份证明。请妥善保护具有写入和发布权限的账户。
