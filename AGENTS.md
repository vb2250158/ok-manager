# OK-Manager fork

本仓库维护 [vb2250158/ok-manager](https://github.com/vb2250158/ok-manager)，上游为 [ok-oldking/ok-manager](https://github.com/ok-oldking/ok-manager)。旧编排器已退役，见 [迁移说明](docs/migration-from-yeyugamer.md)。

## 任务路由

- 用户直接要求 `完成今天任务` 或 `完成今天工作` 时，读取 [ok-manager-automation](.codex/skills/ok-manager-automation/SKILL.md)，按当前进度执行完整流程，不要求重发长提示词。使用发起工作区指定的执行机和账号范围。
- 进度查询只对账。引用口令、编辑提示词、维护代码、模拟或审计不触发游戏。需要继续时，先核实原任务和未决结果。
- 主 Agent 统筹、分派、复核与汇报。远程操作、同步、工具迭代和 PR 交给负责该项的子 Agent。避免重复派发或争用同一桌面。

## 开发与验收

先检查 `git status --short` 和相关 diff，沿当前 `main` 工作，保留已有修改。核实 fork、上游与实际运行版本。私有配置、主机路径、账号、日志、模板和实拍素材不进入公开仓库。

使用 `global.json` 允许的 SDK 先构建整个解决方案，再运行测试。不可用时如实说明，兼容构建不算正式验收。

```powershell
dotnet build ScriptManager.sln -c Release
dotnet test ScriptManager.sln -c Release --no-build
```

影响识别、回放、状态或调度时，当天验证真实素材和反例。源码、测试、实装、实机运行与领取分别报告。保留恢复点，不写操作时间线。
