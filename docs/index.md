# OK脚本管家（OK-Manager）

把你的游戏日常脚本放在一起：一键安装、自动更新、排队执行。

维护版从[提示词索引](prompts/ok-manager-operator.md)进入。需要本分支功能时，请按[源码构建说明](https://github.com/vb2250158/ok-manager/blob/main/AGENTS.md)操作。

[**下载上游最新版**](https://github.com/ok-oldking/ok-manager/releases/latest) · [上游更新日志](https://github.com/ok-oldking/ok-manager/blob/main/CHANGELOG.zh-CN.md) · [加入社区](https://ok-script.com/community/?project=ok-manager)

## 它能帮你做什么

- **一处管理所有脚本**：不用到处找下载页，在软件里选好游戏就能安装、更新和启动。
- **一键清日常**：把多个游戏排进队列，点一次「开始队列」，依次自动完成；默认保留勾选，可当天重复执行。任务计划可以选择每天成功一次或每次都执行。
- **不占用你的桌面**：支持的项目可以在 Windows 子会话（相当于本机的另一个独立桌面）里运行，你可以继续用电脑做别的事。
- **支持安卓模拟器**：自动识别 MuMu 和雷电模拟器，MAA 可以按顺序在多个模拟器实例上运行，也可以运行明日方舟 PC 端。
- **跑得怎么样一看便知**：运行后生成带截图的报告、离线回放和机器可读证据清单，标出画面卡住、日志停滞和报错的地方。

## 支持的游戏

| 游戏 | 项目 | 游戏 | 项目 |
|---|---|---|---|
| 鸣潮 | [OK-WW](https://github.com/ok-oldking/ok-wuthering-waves) | 原神 | [BetterGI](https://github.com/babalae/better-genshin-impact) |
| 崩坏：星穹铁道 | [三月七小助手](https://github.com/moesnow/March7thAssistant) | 绝区零 | [绝区零一条龙](https://github.com/OneDragon-Anything/ZenlessZoneZero-OneDragon) |
| 明日方舟 | [MAA](https://github.com/MaaAssistantArknights/MaaAssistantArknights) | 重返未来：1999 | [M9A](https://github.com/MAA1999/M9A) |
| 胜利女神：NIKKE | [NKAS](https://github.com/megumiss/NIKKEAutoScript) | 边狱公司 | [AALC](https://github.com/KIYI671/AhabAssistantLimbusCompany) |
| 蔚蓝档案 | [BAAH](https://github.com/sanmusen214/BAAH) | 碧蓝航线 | [ALAS](https://github.com/LmeSzinc/AzurLaneAutoScript) |
| 明日方舟：终末地 | [OK-EndField](https://github.com/AliceJump/ok-end-field) | 明日方舟：终末地 | [MaaEnd](https://maaend.com/) |
| 异环 | [OK-NTE](https://github.com/BnanZ0/ok-nte) | 二重螺旋 | [OK-DNA](https://github.com/BnanZ0/ok-duet-night-abyss) |
| 少女前线2：追放 | [OK-GF2](https://github.com/ok-oldking/ok-gf2) | 蓝色星原：旅谣 | [OK-AP](https://github.com/longer-sausage/ok-ap) |
| 碧蓝航线 | [AzurPilot](https://github.com/wess09/AzurPilot) | 无限暖暖 | [MaaNikki](https://maanikki.cn/) |
| 棕色尘埃2 | [OK-BD2](https://github.com/GodRaymond233/ok-bd2) | 卡厄思梦境 | [OK-KES](https://github.com/baoxin1100/ok-kes) |
| 星痕共鸣 | [OK-Star-Resonance](https://github.com/Sanheiii/ok-star-resonance) | 阴阳师 | [OK-Onmyoji](https://github.com/YunLiuZ/ok-Onmyoji) |
| 无限暖暖 | [奇想盒](https://nikkigallery.vip/whimbox/) | 战双帕弥什 | [MAA_Punish](https://github.com/overflow65537/MAA_Punish) |
| 星布谷地 | [MaaPetit](https://github.com/architect9331/MaaPetit) | 命运-冠位指定 | [MaaFgo](https://github.com/xlxyvergil/MaaFgo) |
| 崩坏3 | [Maa_bbb](https://github.com/miaojiuqing/Maa_bbb) | 战舰少女R | [MRA](https://github.com/Saratoga-Official/MRA) |
| 火影忍者手游 | [MaaAutoNaruto](https://github.com/duorua/narutomobile) | 白银之城 | [ok-sp（Els00Qan）](https://github.com/Els00Qan/ok-sp) |
| 白银之城 | [ok-sp（Xicheng-Z）](https://github.com/Xicheng-Z/ok-sp) | 白银之城 | [ok-spa（yiboTvT）](https://github.com/yiboTvT/ok-spa) |
| 白银之城 | [MaaSP](https://maasp.arsvine.com/) | 炽焰天穹 | [OK-HBR](https://github.com/HSLix/ok-hbr) |
| 任意游戏 | [自定义脚本](getting-started.md#添加自定义脚本) | | |

除 M9A、MaaFgo、MRA、MaaAutoNaruto、NKAS、ALAS、AzurPilot 与 BAAH 外，其余项目都支持在[子会话](child-session.md)中运行；MAA、MAA_Punish 与 Maa_bbb 在子会话中运行的是对应的 PC 端。

列表里没有你的脚本？可以[添加自定义脚本](getting-started.md#添加自定义脚本)。

## 下一步

| 页面 | 内容 |
|---|---|
| [下载与安装](getting-started.md) | 系统要求、安装、快速上手、添加自定义脚本 |
| [队列与运行位置](queue.md) | 执行队列、运行位置、运行超时、任务计划、模拟器、运行报告 |
| [子会话](child-session.md) | 第一次连接、登录密码、预览与游戏鼠标、显卡设置 |
| [常见问题](faq.md) | 下载更新、队列不执行或卡住、子会话连接失败、反馈问题 |
| [运行证据](run-evidence.md) | 截图、离线回放和证据清单 |
| [游戏自动化验收](automation-workflow.md) | 按账号核对运行、领取、定时派发和回归结果 |

## 反馈与参与

遇到问题或有建议，欢迎到[社区](https://ok-script.com/community/?project=ok-manager)交流，或[提交 Issue](https://github.com/ok-oldking/ok-manager/issues)，并附上运行报告或日志截图（请先遮住账号等个人信息）。某个脚本自身的功能问题，请到「支持的游戏」中对应的项目页面反馈。

想自行编译、参与开发或添加新项目？请看[开发者文档](https://github.com/vb2250158/ok-manager/blob/main/docs/DEVELOPMENT.md)。

## 代码签名政策 (Code signing policy)

以下政策适用于[上游项目](https://github.com/ok-oldking/ok-manager#code-signing-policy)的发行流程。自行构建的文件需单独核验。

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- 提交者与审核者：[成员](https://github.com/ok-oldking/ok-manager/graphs/contributors)
- 签名审批人：[ok-oldking](https://github.com/ok-oldking)

仅对 GitHub Actions 从本仓库源码构建的 OK-Manager 主程序、子会话代理、自有程序库及安装包进行签名。正式签名须经人工审批。使用自签名测试证书的构建仅保留在 Actions 中。

**隐私政策：**本程序不会收集或上传任何个人数据或使用统计。它只在以下情况访问网络：检查与下载 OK脚本管家及你所选项目的更新（GitHub、Mirror酱），以及你自行配置的通知（发往你选择的邮件服务器或推送服务，如企业微信、钉钉、飞书、Discord、Bark、Server酱、PushPlus）。

## 许可证

OK脚本管家以 [GNU AGPL v3.0](https://github.com/ok-oldking/ok-manager/blob/main/LICENSE) 开源。
