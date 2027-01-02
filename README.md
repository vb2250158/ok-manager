<div align="center">

<a href="https://www.bilibili.com/video/BV1GKCTzeEmB/"><img src="docs/images/video-cover.jpg" width="640" alt="OK脚本管家介绍视频（点击在B站观看）"></a>

<p><a href="https://www.bilibili.com/video/BV1GKCTzeEmB/"><img src="docs/images/bilibili.svg" width="16" height="16" align="absmiddle" alt=""> 点击在B站观看介绍视频</a></p>

# OK脚本管家（OK-Manager）

**把你的游戏日常脚本放在一起：一键安装、自动更新、排队执行。**

[**维护版提示词索引**](docs/prompts/ok-manager-operator.md) · [从源码构建](AGENTS.md#开发与验收) · [逐账号验收](docs/automation-workflow.md)

本仓库是 `vb2250158/ok-manager`。下方安装包与镜像由上游发布。需要本分支功能时，请保留现有配置并从本仓库构建。

[**下载上游最新版**](https://github.com/ok-oldking/ok-manager/releases/latest) · [更新日志](CHANGELOG.zh-CN.md) · [上游反馈](https://github.com/ok-oldking/ok-manager/issues) · [上游文档](https://ok-script.com/ok-manager/)

国内下载：[Mirror酱](https://mirrorchyan.com/zh/projects?rid=ok-manager&source=ok-manager_readme) · [百度网盘（提取码 2b7c）](https://pan.baidu.com/s/11YqrgJnz6R07uhFeL9Ay9Q?pwd=2b7c) · [夸克网盘](https://pan.quark.cn/s/dc3d3d611082)

[加入社区](https://ok-script.com/community/?project=ok-manager)

上游发行版的代码签名由 [SignPath.io](https://signpath.io/) 免费赞助，证书由 [SignPath Foundation](https://signpath.org/) 提供。查看[代码签名政策 / Code signing policy](#code-signing-policy)。

</div>

## 它能帮你做什么

- **一处管理所有脚本**：不用到处找下载页，在软件里选好游戏就能安装、更新和启动。
- **一键清日常**：把多个游戏排进队列，点一次「开始队列」，依次自动完成；默认保留勾选，可当天重复执行。任务计划可以选择每天成功一次或每次都执行。
- **不占用你的桌面**：支持的项目可以在 Windows 子会话（相当于本机的另一个独立桌面）里运行，你可以继续用电脑做别的事。
- **支持安卓模拟器**：自动识别 MuMu 和雷电模拟器，MAA 可以按顺序在多个模拟器实例上运行。
- **跑得怎么样一看便知**：运行后生成带截图的报告、离线回放 `replay.html` 和机器可读的 `evidence.json`，标出画面卡住、日志停滞和报错的地方。

## 支持的游戏

| | 游戏 | 项目 | | 游戏 | 项目 |
|:-:|---|---|:-:|---|---|
| <img src="scripts/icons/okww.png" width="40" alt=""> | 鸣潮 | [OK-WW](https://github.com/ok-oldking/ok-wuthering-waves) | <img src="scripts/icons/bettergi.png" width="40" alt=""> | 原神 | [BetterGI](https://github.com/babalae/better-genshin-impact) |
| <img src="scripts/icons/m7a.webp" width="40" alt=""> | 崩坏：星穹铁道 | [三月七小助手](https://github.com/moesnow/March7thAssistant) | <img src="scripts/icons/zzz-od.png" width="40" alt=""> | 绝区零 | [绝区零一条龙](https://github.com/OneDragon-Anything/ZenlessZoneZero-OneDragon) |
| <img src="scripts/icons/maa.png" width="40" alt=""> | 明日方舟 | [MAA](https://github.com/MaaAssistantArknights/MaaAssistantArknights) | <img src="scripts/icons/m9a.png" width="40" alt=""> | 重返未来：1999 | [M9A](https://github.com/MAA1999/M9A) |
| <img src="scripts/icons/nkas.png" width="40" alt=""> | 胜利女神：NIKKE | [NKAS](https://github.com/megumiss/NIKKEAutoScript) | <img src="scripts/icons/aalc.png" width="40" alt=""> | 边狱公司 | [AALC](https://github.com/KIYI671/AhabAssistantLimbusCompany) |
| <img src="scripts/icons/baah.png" width="40" alt=""> | 蔚蓝档案 | [BAAH](https://github.com/sanmusen214/BAAH) | <img src="scripts/icons/alas.png" width="40" alt=""> | 碧蓝航线 | [ALAS](https://github.com/LmeSzinc/AzurLaneAutoScript) |
| <img src="scripts/icons/ok-end-field.png" width="40" alt=""> | 明日方舟：终末地 | [OK-EndField](https://github.com/AliceJump/ok-end-field) | <img src="scripts/icons/maaend.png" width="40" alt=""> | 明日方舟：终末地 | [MaaEnd](https://maaend.com/) |
| <img src="scripts/icons/ok-nte.png" width="40" alt=""> | 异环 | [OK-NTE](https://github.com/BnanZ0/ok-nte) | <img src="scripts/icons/ok-duet-night-abyss.png" width="40" alt=""> | 二重螺旋 | [OK-DNA](https://github.com/BnanZ0/ok-duet-night-abyss) |
| <img src="scripts/icons/ok-gf2.png" width="40" alt=""> | 少女前线2：追放 | [OK-GF2](https://github.com/ok-oldking/ok-gf2) | <img src="scripts/icons/ok-ap.png" width="40" alt=""> | 蓝色星原：旅谣 | [OK-AP](https://github.com/longer-sausage/ok-ap) |
| <img src="scripts/icons/azurpilot.png" width="40" alt=""> | 碧蓝航线 | [AzurPilot](https://github.com/wess09/AzurPilot) | <img src="scripts/icons/maanikki.png" width="40" alt=""> | 无限暖暖 | [MaaNikki](https://maanikki.cn/) |
| <img src="scripts/icons/ok-bd2.png" width="40" alt=""> | 棕色尘埃2 | [OK-BD2](https://github.com/GodRaymond233/ok-bd2) | <img src="scripts/icons/ok-kes.png" width="40" alt=""> | 卡厄思梦境 | [OK-KES](https://github.com/baoxin1100/ok-kes) |
| <img src="scripts/icons/ok-star-resonance.png" width="40" alt=""> | 星痕共鸣 | [OK-Star-Resonance](https://github.com/Sanheiii/ok-star-resonance) | <img src="scripts/icons/ok-onmyoji.png" width="40" alt=""> | 阴阳师 | [OK-Onmyoji](https://github.com/YunLiuZ/ok-Onmyoji) |
| <img src="scripts/icons/whimbox.png" width="40" alt=""> | 无限暖暖 | [奇想盒](https://nikkigallery.vip/whimbox/) | <img src="scripts/icons/maa-punish.png" width="40" alt=""> | 战双帕弥什 | [MAA_Punish](https://github.com/overflow65537/MAA_Punish) |
| <img src="scripts/icons/maapetit.png" width="40" alt=""> | 星布谷地 | [MaaPetit](https://github.com/architect9331/MaaPetit) | <img src="scripts/icons/maafgo.png" width="40" alt=""> | 命运-冠位指定 | [MaaFgo](https://github.com/xlxyvergil/MaaFgo) |
| <img src="scripts/icons/maa-bbb.png" width="40" alt=""> | 崩坏3 | [Maa_bbb](https://github.com/miaojiuqing/Maa_bbb) | <img src="scripts/icons/mra.png" width="40" alt=""> | 战舰少女R | [MRA](https://github.com/Saratoga-Official/MRA) |
| <img src="scripts/icons/maa-auto-naruto.png" width="40" alt=""> | 火影忍者手游 | [MaaAutoNaruto](https://github.com/duorua/narutomobile) | <img src="scripts/icons/ok-sp.png" width="40" alt=""> | 白银之城 | [ok-sp（Els00Qan）](https://github.com/Els00Qan/ok-sp) |
| <img src="scripts/icons/ok-sp-xicheng-z.png" width="40" alt=""> | 白银之城 | [ok-sp（Xicheng-Z）](https://github.com/Xicheng-Z/ok-sp) | <img src="scripts/icons/ok-spa.png" width="40" alt=""> | 白银之城 | [ok-spa（yiboTvT）](https://github.com/yiboTvT/ok-spa) |
| <img src="scripts/icons/maasp.png" width="40" alt=""> | 白银之城 | [MaaSP](https://maasp.arsvine.com/) | <img src="scripts/icons/ok-hbr.png" width="40" alt=""> | 炽焰天穹 | [OK-HBR](https://github.com/HSLix/ok-hbr) |
| ➕ | 任意游戏 | [自定义脚本](docs/getting-started.md#添加自定义脚本) | | | |

除 M9A、MaaFgo、MRA、MaaAutoNaruto、NKAS、ALAS、AzurPilot 与 BAAH 外，其余项目都支持在[子会话](docs/child-session.md)中运行；MAA、MAA_Punish 与 Maa_bbb 在子会话中运行的是对应的 PC 端。

列表里没有你的脚本？可以[添加自定义脚本](#添加自定义脚本)。

## 下载与安装

需要 64 位 Windows 10 或 Windows 11，推荐使用已更新到最新版本的 **Windows 11 专业版**。

| 系统（64 位） | 主桌面、模拟器 | 子会话 |
|---|:-:|:-:|
| Windows 10 / 11 专业版、企业版、教育版 | ✅ | ✅ |
| Windows 10 / 11 家庭版 | ✅ | ⚠️ 通常可用，连接失败时建议升级到专业版 |

1. 打开[上游下载页面](https://github.com/ok-oldking/ok-manager/releases/latest)，在 Assets 中下载文件名以 **`-setup.exe`** 结尾的安装包。
2. 运行安装包，按提示完成安装。
3. 启动软件。每次启动时 Windows 会询问是否允许以管理员身份运行，请选择「是」。

GitHub 下载慢时，可以从 [Mirror酱](https://mirrorchyan.com/zh/projects?rid=ok-manager&source=ok-manager_readme) 下载，或使用 v0.1.31 安装包的[百度网盘（提取码 2b7c）](https://pan.baidu.com/s/11YqrgJnz6R07uhFeL9Ay9Q?pwd=2b7c)和[夸克网盘](https://pan.quark.cn/s/dc3d3d611082)，安装后在软件内更新到最新版。

## 快速上手

1. **添加项目**：在「项目管理」页点击「添加项目」→「内置项目…」，选择你的游戏。
2. **选择来源**：选择 GitHub 或 Mirror酱，自动下载并安装。如果项目提供百度网盘或夸克网盘链接，也可以在浏览器中下载安装包，安装后选择「使用本地已有安装」。
3. 点击「**打开界面**」完成项目的首次设置。将鼠标悬停在按钮上可确认打开位置。
4. 选择任务或实例（如有）和运行位置，点击「**运行任务**」即可单独测试，无需加入队列。
5. 为需要一起执行的项目开启「**加入队列**」，点击「**开始队列**」，剩下的交给它。

### 添加自定义脚本

在「项目管理」页点击「添加项目」→「自定义脚本…」，选择你自己的 `.exe`、`.bat`、`.cmd`、`.ps1` 或 `.py`（也可以是快捷方式），通常直接点「添加」即可。自定义脚本和内置项目一样可以加入队列、在子会话中运行并生成运行报告；移除时不会删除你的文件。详见[添加自定义脚本](docs/getting-started.md#添加自定义脚本)。

### 在子会话中运行

1. 打开「子会话」页，点击「检测环境」；未就绪时点击「一键修复」。
2. 点击「连接子会话」，在 Windows 凭据窗口中输入**账户密码**（不是 PIN 码）。
3. 在项目卡片上把运行位置选为「子会话」。

本地账户没有密码、Microsoft 账户只用 PIN 登录等情况，请看[登录子会话](docs/child-session.md#登录子会话)，或看视频教程：<a href="https://www.bilibili.com/video/BV1GqUFzZEi6/"><img src="docs/images/bilibili.svg" width="16" height="16" align="absmiddle" alt=""> 子会话登录密码错误怎么办？</a>

### 每天自动运行

在「任务计划」页设置每天运行的时间、唤醒电脑和队列完成后关机等，详见[任务计划](docs/queue.md#任务计划)。

## 文档

| 页面 | 内容 |
|---|---|
| [下载与安装](docs/getting-started.md) | 系统要求、安装、快速上手、添加自定义脚本 |
| [队列与运行位置](docs/queue.md) | 执行队列、运行位置、运行超时、任务计划、模拟器、运行报告 |
| [子会话](docs/child-session.md) | 第一次连接、登录密码、预览与游戏鼠标、显卡设置 |
| [常见问题](docs/faq.md) | 下载更新、队列不执行或卡住、子会话连接失败、反馈问题 |

上游版本的使用说明见[官网](https://ok-script.com/ok-manager/)。

## 常见问题

<details>
<summary><b>子会话连接失败，或黑屏后断开？</b></summary>

1. 在「子会话」页点击「检测环境」，未就绪时点击「一键修复」，并按提示重启电脑。
2. 密码被拒绝时，请看[登录子会话](docs/child-session.md#登录子会话)。
3. 如果装过 RDP Wrapper 等修改远程桌面的工具（常见报错为错误码 516），请先卸载，再执行一键修复。
4. 用 Windows 自带的「远程桌面连接」（mstsc）连接 `127.0.0.2`，用同一个账户登录。如果它也黑屏或断开，就是 Windows 远程桌面本身的问题。

不想用子会话时，把项目的运行位置改为「主桌面」即可。

</details>

<details>
<summary><b>加入队列后只打开了界面，不执行任务？</b></summary>

- 先单独启动一次项目，在它自己的界面里完成首次设置。
- MaaEnd、MaaFgo 等基于 MXU 界面的项目：确认「启动后自动执行」的实例（没有设置时为第一个实例）里勾选了要执行的任务。
- MAA_Punish、Maa_bbb：在它们的设置中开启「任务完成后退出」。

</details>

<details>
<summary><b>项目卡住了，队列不往下走？</b></summary>

在项目卡片底部的超时下拉框中设置运行超时（默认 1 小时）。超时后该项目会被结束并记为失败，队列继续执行后面的项目。

</details>

<details>
<summary><b>GitHub 下载很慢？</b></summary>

改用 [Mirror酱](https://mirrorchyan.com/zh/projects?rid=ok-manager&source=ok-manager_readme) 高速下载。它需要 CDK，同一个 CDK 适用于所有支持 Mirror酱 的项目，在「设置」中填写即可。

</details>

更多问题见[常见问题](docs/faq.md)。

## 反馈与参与

遇到问题或有建议，欢迎[提交 Issue](https://github.com/ok-oldking/ok-manager/issues)：在「实时日志」页点击「导出日志」，把 `.zip` 日志包上传到 Issue（请先遮住账号等个人信息）。某个脚本自身的功能问题，请到「支持的游戏」中对应的项目页面反馈。

想自行编译、参与开发或添加新项目？请看[开发者文档](docs/DEVELOPMENT.md)。

## Code signing policy

以下为[上游项目](https://github.com/ok-oldking/ok-manager#code-signing-policy)的签名政策，适用于上游发行流程。请分别核验自行构建的文件。

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- 提交者与审核者 (Committers and reviewers)：[成员 / Members](https://github.com/ok-oldking/ok-manager/graphs/contributors)
- 签名审批人 (Approvers)：[ok-oldking](https://github.com/ok-oldking)

仅对 GitHub Actions 从本仓库源码构建的 OK-Manager 主程序、子会话代理、自有程序库及安装包进行签名。正式签名前，审批人在 GitHub 一次批准该版本的程序文件与安装包，工作流再分别将审批结果提交给 SignPath。使用自签名测试证书的构建仅保留在 Actions 中。

Only the OK-Manager app, child session agent, first-party libraries and installer built from this repository by GitHub Actions are eligible for signing. A reviewer approves the tagged release in GitHub for both the application files and the installer. The workflow forwards that decision to SignPath for each request. Builds signed with the self-signed test certificate stay in Actions.

### 隐私政策 (Privacy policy)

本程序不会收集或上传任何个人数据或使用统计。它只在以下情况访问网络：检查与下载 OK脚本管家及你所选项目的更新（GitHub、Mirror酱），以及你自行配置的通知（发往你选择的邮件服务器或推送服务，如企业微信、钉钉、飞书、Discord、Bark、Server酱、PushPlus）。

This program does not collect or upload any personal data or usage statistics. It only connects to the network to check for and download updates of OK-Manager and the projects you choose (GitHub, MirrorChyan), and to send notifications you set up yourself, through the mail server or push service you choose (such as WeCom, DingTalk, Feishu, Discord, Bark, ServerChan or PushPlus).

## 许可证 (License)

[GNU Affero General Public License v3.0](LICENSE)
