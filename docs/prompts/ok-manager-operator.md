# OK-Manager 操作入口

从执行工作区读取任务范围和设备绑定，再读取维护仓库的 `AGENTS.md` 和 `.codex/skills/ok-manager-automation/SKILL.md`。

收到“完成今天任务”或“完成今天工作”时，依活动技能执行并核对既有进度、每日、周常和奖励。若请求仅为查询、维护或模拟，保持该范围。旧工程和历史文档只用于取证。

逐账号按 [工作流](../automation-workflow.md) 和 [运行证据](../run-evidence.md) 汇报。无法读取活动技能时，先恢复正确仓库或路径，不从旧提示词推测账号与运行权限。
