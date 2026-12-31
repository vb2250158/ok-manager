# OK-Manager 提示词索引

从用户请求所在工作区的 `AGENTS.md` 开始。它负责设备、账号、顺序、时段和资源授权。公共流程只有一份 [ok-manager-automation](https://github.com/vb2250158/ok-manager/blob/main/.codex/skills/ok-manager-automation/SKILL.md)。本地按下表从维护仓库根目录读原件，网页链接供查阅。

| 要找的内容 | 维护位置 |
|---|---|
| 仓库来源、协作、构建与测试 | [仓库入口](https://github.com/vb2250158/ok-manager/blob/main/AGENTS.md) `AGENTS.md` |
| 今日任务、续跑、查询、分工、周常、邮件、活动、兑换与故障回补 | `.codex/skills/ok-manager-automation/SKILL.md` |
| 安装、脚本来源、运行位置 | [下载与安装](../getting-started.md) · [运行位置](../queue.md#运行位置) · [子会话](../child-session.md) |
| 官方启动、更新、窗口交接 | [官方启动器](../official-launcher.md) · [等待更新和排错](../official-launcher.md#等待更新和排错) |
| 运行次数、重跑、跳过与定时 | [命令行参数](../queue.md#命令行重跑与跳过) · [任务计划](../queue.md#任务计划) · [登录自启](../queue.md#托盘与开机自启动) |
| 逐账号结论、核对缺项、当天回归 | [验收表](../automation-workflow.md) · [回归场景](../automation-workflow.md#当天回归) |
| 领后截图、回放、视频、取证中断 | [单次报告](../run-evidence.md#查看单次报告) · [缺采分段](../run-evidence.md#中间缺采时分段核查) · [本机自动保存](../run-evidence.md#在本机自动保存) |
| 角色身份、已领与待领、模板校准 | [每日领取校验](../claim-verification.md) · [当日原报告只读复验](../claim-verification.md#当日原报告只读复验) · [离线复验](../claim-verification.md#离线回归) |
| 排查旧入口或安装残留 | [迁移检查](../migration-from-yeyugamer.md#迁移检查) |

改规则时只更新归属文件。移动原件时检查联接、引用和目录导航。技能无法读取时先找回维护仓库，不从生成页面、旧提示词或历史产物推定执行权限。
