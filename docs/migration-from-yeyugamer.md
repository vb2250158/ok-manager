# YeYuGamer 迁移说明

YeYuGamer 已标记为废弃。它保留历史文档、日志、截图和录像供审计，不再承载新的代码、提示词、每日运行或维护任务。

活动主线是本仓库的 `vb2250158/ok-manager` fork，远端上游为 `ok-oldking/ok-manager`。维护前先核对 fork 与 upstream 的提交差异、工作树和实际运行版本，再修改源码并验证运行入口。

旧目录中的提示词和报告不删除，因为它们是历史证据。新任务只能使用 `docs/prompts/ok-manager-operator.md` 和 `docs/automation-workflow.md`。新的报告按 OK-Manager 的 `report.html`、`replay.html`、`evidence.json` 和截图结构保存，不能继续在旧目录追加流水账。

Yeyu 机上的旧 `D:\Game\Tools\catalog\tools.json` 和 `toolctl.py` 已改为只读遗留入口。清单带有 `lifecycle.status=deprecated`，旧编排器会明确拒绝执行并指向 `D:\Game\Automation\ok-manager`。旧 `\YeYuGamer\` 计划任务以及根目录的 `AgentStartVenvHost`、`Probe0405_Daily` 已导出到 `D:\Game\Temp\YeYuGamer-scheduled-tasks-archive-20261224` 后删除，旧路径动作复核为 0，避免两套调度链再次并行。

迁移完成的标准是源码测试、离线模拟、实际启动入口和证据文件分别通过。任一层未验证，都必须如实标注未验证范围。
