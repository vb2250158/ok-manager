# OK-Manager fork

本仓库维护 [vb2250158/ok-manager](https://github.com/vb2250158/ok-manager)，上游为 [ok-oldking/ok-manager](https://github.com/ok-oldking/ok-manager)。旧编排器已退役，见 [迁移说明](docs/migration-from-yeyugamer.md)。

## 提示词入口

游戏执行、续跑和进度核验只用 [ok-manager-automation](.codex/skills/ok-manager-automation/SKILL.md)。先取发起工作区的实际授权和目标。查询、引用口令、修改规则、审计或模拟保持原范围，不新开游戏。

按[提示词索引](docs/prompts/ok-manager-operator.md)找到每项规则的维护位置。只改原件，不从旧项目、生成站点或安装副本复制提示词。

## 开发与验收

先检查 `git status --short` 和相关 diff，沿当前 `main` 工作，保留已有修改。核实 fork、上游与实际运行版本。私有配置、主机路径、账号、日志、模板和实拍素材不进入公开仓库。

使用 `global.json` 允许的 SDK 先构建整个解决方案，再运行测试。不可用时如实说明，兼容构建不算正式验收。

```powershell
dotnet build ScriptManager.sln -c Release
dotnet test ScriptManager.sln -c Release --no-build
```

影响识别、回放、状态或调度时，按[当天回归](docs/automation-workflow.md#当天回归)验证。源码、测试、实装、实机运行与领取分别报告。保留恢复点，不写操作时间线。
