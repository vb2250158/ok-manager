# 开发者文档

面向想要参与开发、自行编译或添加项目配置的用户。使用说明请看 [README](../README.md)。

基于 **C# (.NET 10, x64) + Avalonia UI 12 (MVVM / Fluent2)** 构建的 Windows 自动化脚本管理工具，支持统一安装、更新与运行各类自动化脚本（如 OK-WW、MAA、三月七小助手），并可在**主桌面**或隔离的 **Windows 子会话（Child Session）** 中执行。

## 核心特性

- **声明式脚本配置（`scripts/*.json`）**：通过 JSON 配置脚本仓库来源（GitHub Releases 或直链）、资源匹配规则（`.zip` / `.7z` / `.exe` / `.msi`）、安装目录、启动参数、管理员权限及子会话支持情况；内置项目配置均位于该目录；仅 ok-script 项目（`"isOkScript": true`）可从本地 Git Clone 源码添加，`queueExecutable` / `queueArguments` 可为队列指定单独的命令行程序；不会自行退出的调度器（如 NKAS）可用 `queueCompletionPattern` 指定完成标志正则，队列运行的输出匹配后即结束程序并视为成功；说明不会执行任何任务却不退出的程序（如 MXU 的「任务启动失败: 没有启用的任务」）可用 `queueFailurePattern` 指定失败标志正则，匹配后即结束程序并视为失败，队列继续下一个项目；只由自带启动器更新的项目（如 NKAS）可用 `queueUpdate`（`executable` / `arguments` / `enabledSetting` / `timeoutSeconds`）在队列运行前先执行更新程序，`enabledSetting`（如 `config/deploy.yaml:AutoUpdate`）为 `false` 时跳过。`environmentVariables` 可为程序设置环境变量（如 Python 程序的 `PYTHONIOENCODING`）。会自行更新或从已有目录添加的项目，OK-Manager 从安装目录读取实际版本（pyappify 的 app.json、MaaFramework 的 `interface.json`、`assets/config/version.txt`），其他位置可用 `versionFile` 指定（.exe/.dll 读产品版本，.py 读 `__version__`，.json 读 `version`，其他文件读第一行）。
- **安装与更新管理**：对接 GitHub Releases API 自动检测最新版本，支持带进度的流式下载、`.zip`/`.7z` 自动解压（支持防路径穿越与单层目录展平）以及 Inno Setup / NSIS / MSI 静默安装。
- **运行报告**：主桌面由 OK-Manager 截取 `gameWindow` 指定的游戏窗口，子会话由会话内代理截取。每次运行在独立目录 `logs/reports/<项目>~<报告编号>-<时间>/` 保存 `report.html`、离线截图回放 `replay.html`、机器可读的 `evidence.json` 和 JPEG。报告标出画面停滞、日志停滞、异常和截图缺口。默认保留全部采样帧，每个项目最多保留 20 份报告。详见[运行证据](run-evidence.md)。
- **执行引擎与任务队列**：支持单脚本运行与顺序队列执行，内置实时日志流与按天本地日志持久化；所有子进程均绑定 Windows Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`），停止时彻底清理整个进程树。
- **等待失败清理**。如果脚本报告失败后还要自行关闭游戏（如 `zzz-od`），可同时设置 `queueFailurePattern` 和 `"queueWaitForExitOnFailure": true`。只匹配最终任务失败的输出。管理器会保留进程实际退出码，在脚本退出后将任务记为失败。手动停止和超时仍然生效。
- **Windows 子会话隔离运行**：
  - 一键检测并修复 Windows 64 位、子会话功能（`WTSEnableChildSessions`）及系统服务（`TermService`、`Schedule`）。
  - 通过独立 STA 线程承载本地回环 RDP（`ConnectToChildSession = true`），支持分辨率预设与无节流「显示/隐藏预览」。
  - 通过轻量级子会话运行代理（`ScriptManager.Agent`）与主程序经本地命名管道通信，无需常驻 Windows 服务。
- **多语言界面与 UAC 权限**：支持简体中文 / 繁体中文 / English（`ScriptManager.Core/Localization`）；默认以管理员权限（`requireAdministrator`）启动，支持深色 / 浅色 / 跟随系统主题切换。

## PyAppify 安装与更新

- GitHub 上的 NSIS 项目在同一配置下优先选择 `*-http-update.exe`，旧版保留原有安装包匹配规则。OK-WW、OK-NTE、OK-AP、OK-HBR 和三个《白银之城》项目直接安装完整 ZIP。
- OK-HBR 的便携 ZIP 只带 `pyappify-portable.json`，没有 `pyappify-package.json`，`git_url` 也为空，因此通过清单中的下载源更新，跳过 Git 和 PyAppify 包更新。Mirror 酱须指定 `os=win` 且省略 `arch` 才返回 ZIP，加 `arch=x64` 返回安装程序。
- Xicheng-Z 的 ok-sp 和 yiboTvT 的 ok-spa 在 Mirror 酱上用 `os=win` 下载完整 ZIP，指定 `arch=x64` 会下载网盘用的安装程序。两个 ok-sp 共用启动器文件名，配置 `requireRepositoryMatch` 后，自动发现时会核对 PyAppify 元数据或 Git origin 中的仓库所有者和名称。
- 安装后，若存在 `data/apps/<应用名>/pyappify-package.json`，版本和更新源以该文件为准。即使根目录存在同名 EXE 或配置中保留了 Git 地址，也走 ZIP 更新。仅在执行更新时调用内置 Python。
- Mirror 酱的安装包和更新包可以使用不同的 RID 和平台参数。OK-WW 使用 `okww` 并省略 `os` 和 `arch` 获取 ZIP。请勿把网页安装包的 `win/x64` 参数复制到更新源。
- 检查包版本时无需 CDK。使用管理器的 CDK 下载时，由管理器请求并校验文件，再将本地路径交给 PyAppify 应用更新。增量包失败时会重试完整 ZIP。

## 项目结构

```text
ScriptManager.sln
├── scripts/                    # 声明式脚本清单（每个项目一个 JSON）与图标
├── src/
│   ├── ScriptManager.Core/     # 模型、配置加载、GitHub 更新、安装器、运行器与命名管道协议
│   ├── ScriptManager.Win32/    # Job Object、WTS 子会话检测修复、回环 RDP 宿主、子会话启动器
│   ├── ScriptManager.Agent/    # 运行在子会话内的轻量级命名管道代理
│   └── ScriptManager.App/      # Avalonia 12 MVVM 桌面应用
└── tests/
    └── ScriptManager.Tests/    # xUnit 单元测试与端到端管道测试
```

## 构建与测试

环境要求：Windows 10/11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/)。

```powershell
# 编译解决方案
dotnet build ScriptManager.sln

# 运行测试
dotnet test ScriptManager.sln

# 运行应用（将弹出 UAC 提权确认）
dotnet run --project src/ScriptManager.App/ScriptManager.App.csproj
```

### Mirror 酱在线测试

使用项目维护者提供的专用测试 CDK 进行 Mirror 酱在线检查和测试下载不会产生费用。请将密钥保存在仓库根目录下 `mirrorchyan.local.json` 的 `cdk` 字段中。Git 已忽略该文件。请勿提交密钥或临时下载链接，也不要将其写入日志。

## 发布与更新

版本号统一在 `Directory.Build.props` 中维护，发布时由 git 标签覆盖。

1. 在 `CHANGELOG.zh-CN.md` 与 `CHANGELOG.md` 顶部新增 `## vX.Y.Z (YYYY-MM-DD)` 小节（格式与 ok-wuthering-waves 一致）。
2. 推送标签 `vX.Y.Z`，GitHub Actions（`.github/workflows/build.yml`）会测试、打包并发布 Release：
   - `OK-Manager-vX.Y.Z-setup.exe`：完整安装包（Inno Setup，`installer/ok-manager.iss`）
   - `OK-Manager-vX.Y.Z-update.7z`：更新包，只含相对上一个 Release 有变化的文件（通常仅几百 KB；.NET 运行时等未变化的文件不包含在内）及完整文件清单
   - `OK-Manager-vX.Y.Z-full.7z`：完整包（整个程序目录），更新包不够用时的后备，也可作绿色版使用
   - `OK-Manager-vX.Y.Z-files.json`：文件清单（含 SHA-256），下一个版本据此计算更新包
   - Release 说明由 `.github/scripts/generate_release_notes.py` 从两份更新日志中提取；标签缺少对应小节时发布会失败。
3. 用户在「关于」页中检查更新，界面会显示当前版本之后所有版本的更新日志；确认后下载更新包并校验 SHA-256，再按清单核对本地其余文件的哈希。若用户跳过了更改过其他文件的版本，则自动改为下载完整包。最后替换程序文件并自动重启。已安装的项目、`state.json`、日志与下载目录不会被改动。

.NET SDK 版本固定在 `global.json`，因此运行时只会在主动升级 SDK 的那个版本进入更新包。

### SignPath 代码签名

- 测试签名使用 `vX.Y.Z-signpath.1` 形式的标签，重测时递增末尾数字。工作流使用 `test-signing` 自签名证书，产物仅保留在 GitHub Actions，跳过发布日志检查、GitHub Release 和 Mirror酱上传。
- 用 `vX.Y.Z-signpath.approval.1` 标签和 `test-approval` 策略测试完整审批流程。此类构建使用测试证书，也只保留在 Actions 中。
- 正式证书生效后，将仓库变量 `SIGNPATH_RELEASE_ENABLED` 设为 `true`，普通发布标签才会使用 `release-signing`。启用前普通发布沿用原有的无签名流程。
- 对于正式签名和审批测试，审批人先在 GitHub Actions 的 `signpath-release` 环境核对标签和提交，一次批准该版本的程序文件与安装包。工作流用仓库机密 `SIGNPATH_API_TOKEN` 分别提交两个请求，待每个请求进入 `WaitingForApproval` 后，再用环境机密 `SIGNPATH_APPROVER_TOKEN` 调用 SignPath 的 `POST /Approve`。任一步失败均停止发布。审批令牌仅保存在受保护的环境中。
- `.github/signpath/` 中的 XML 与 SignPath 项目的同名配置同步维护。先签名主程序、代理和自有 DLL，再生成文件清单、更新包和安装包。安装包单独签名后才计算 `SHA256SUMS.txt`。更换测试证书时须同步更新 `.github/actions/sign/action.yml` 中的指纹。

### 本地打包

本地打包需要 7-Zip 与 [Inno Setup 6](https://jrsoftware.org/isinfo.php)。可加 `-SkipSetup` 跳过安装包。仅当 `-BaseManifest` 指向上一版本的 `-files.json` 时才会生成更新包。

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Version 1.2.3 -BaseManifest .\OK-Manager-v1.2.2-files.json
```
