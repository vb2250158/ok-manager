# 官方启动器

以下规则适用于本 fork 的 Windows 客户端任务。主桌面和子会话分别在助手所在会话检查游戏窗口。新开游戏只调用官方启动器。已有游戏窗口可复用，仍需核对区服与登录身份。启动器交接成功只表示窗口就绪，领奖另见[每日领取校验](claim-verification.md)。

## 绑定本机安装

在实际运行的 OK-Manager 程序目录下保存 `custom/official-launchers/<项目 ID>.json`。源码调试时使用程序输出目录。字段名使用小驼峰，路径填写本机绝对路径。以下以鸣潮启动器 3.2.0.2 为例，需替换目录占位符和实际版本号，并按下文准备助手。

```json
{
  "launcherPath": "<官方启动器目录>/launcher.exe",
  "arguments": ["--game", "Aki"],
  "uiLauncherPath": "<官方启动器目录>/3.2.0.2/launcher_main.exe",
  "startButton": "进入游戏",
  "clientPath": "<游戏进程所在目录>/Client-Win64-Shipping.exe",
  "timeoutSeconds": 180
}
```

| 游戏 | 项目 ID | `launcherPath` 文件名 | `clientPath` 识别文件名 | `selectedGame` |
| --- | --- | --- | --- | --- |
| 鸣潮 | `okww` | `launcher.exe` | `Client-Win64-Shipping.exe` | 省略 |
| 异环 | `ok-nte` | `NTELauncher.exe` | `HTGame.exe` | 省略 |
| 绝区零 | `zzz-od` | `launcher.exe` | `ZenlessZoneZero.exe` | `绝区零` |
| 白银之城 | `ok-spa` | `launcher.exe` | `SilverPalaceClient-Win64-Shipping.exe` | 省略 |
| 蓝色星原 | `ok-ap` | `launcher.exe` | `AzurPromilia.exe` | 省略 |
| 星铁 | `m7a` | `launcher.exe` | `StarRail.exe` | `崩坏：星穹铁道` |
| 终末地 | `ok-end-field` | `launcher.exe` | `Endfield.exe` | 省略 |
| NIKKE 国服 | `custom-ok-nikke-cn` | `wegame.exe` | `nikke.exe` | `胜利女神：新的希望` |

启动器窗口属于同一安装目录下的其他进程时，用 `uiLauncherPath` 指定窗口程序。异环的 `NTEGame.exe` 仅供识别窗口，启动入口仍是 `NTELauncher.exe`。绝区零和星铁支持 `HYP.exe`，终末地支持 `Games.exe`。需要按标题筛选游戏窗口时填写 `clientTitle`。

鸣潮使用 `launcher_main.exe` 显示窗口时必须填写 `arguments`。其他情况下可省略这个字段。需指定游戏页时，仅接受下表中对应项目的启动器参数。共用启动器仍会复核当前选中的游戏。

| 项目 ID | `arguments` |
| --- | --- |
| `okww` | `["--game", "Aki"]` |
| `zzz-od` | `["--game=nap_cn"]` |
| `m7a` | `["--game=hkrpg_cn"]` |
| `ok-end-field` | `["--game=endfield", "--reason=4"]` |

### 鸣潮的「进入游戏」

只从安装根目录的 `launcher.exe` 启动。新版的 `uiLauncherPath` 指向同一根目录下的 `<四段数字版本号>/launcher_main.exe`。旧版由 `launcher.exe` 显示窗口的绑定可继续使用。两种绑定都省略 `selectedGame`。

首次绑定及启动器升级后，先在本机核对根启动器和窗口程序的数字签名、发布者及版本目录，再填写绑定。管理器检查同一版本目录下的 `KRWebViewRuntime/msedgewebview2.exe`，仅在同一进程中识别到已选中的「鸣潮」和唯一可用的目标按钮时才操作。窗口程序和网页运行时都不能用作启动入口。

### 白银之城的「开始游戏」

从官方启动器安装根目录的 `Launcher.exe` 启动。将 `uiLauncherPath` 填为 `<启动器安装根目录>/<实际四段版本号>/SilverPalaceLauncherCN.exe`，此文件仅用于识别窗口，不能用作启动入口或助手。

已有游戏窗口可直接复核。需要管理器单击「开始游戏」时，还需在本机绑定文件填写 `uiLauncherSha256`。先确认 `uiLauncherPath` 对应的程序来自官方安装包，核对数字签名有效且发布者符合预期。再在 PowerShell 中读取该文件的摘要，把返回的 64 个十六进制字符填入字段。启动器更新后重新核对版本目录、签名和摘要。缺少摘要或内容不符时不会点击。

```powershell
(Get-FileHash -Algorithm SHA256 -LiteralPath "<uiLauncherPath 对应的实际文件>").Hash
```

文字控件报告响应时，游戏可能仍未启动。管理器等待桌面连续 4.2 秒没有输入，必要时临时将启动器置于前台。只有同一进程和窗口内唯一的「开始游戏」位置稳定、前台无遮挡且没有新的用户输入时，才在按钮中心单击一次。每轮不重复点击。连续两次识别到同一 `SilverPalaceClient-Win64-Shipping.exe` 游戏窗口后才交给助手。

## 准备只连接现有窗口的助手

绑定文件、私有助手和账号配置均留在执行机，公开仓库不提供本机实例。表中列出的是可识别的入口，逐项实测后再加入[队列](queue.md)。

- 鸣潮、异环、白银之城、蓝色星原和终末地使用可解析到 `python.exe` 的源码环境或 PyAppify 包，另需 `custom/attach-only/<项目 ID>.py`。按助手版本核对单任务名称或编号。NIKKE 国服使用独立的同名脚本和 WeGame 绑定，不能用 `nkas` 替代。
- 绝区零和星铁需要同版本的源码适配器。原发行包在失去窗口后可能自行启动游戏。缺少适配器时跳过本项，保留原安装包的配置界面。
- 助手须核对当前会话的进程 ID、窗口句柄、进程创建时间与程序路径。窗口丢失或身份变化时终止本项，重新从官方启动器核实。禁止调用游戏本体启动或重启。

绝区零和星铁还需在绑定文件中指定助手源码根目录 `helperWorkingDirectory` 和该目录内的 `.venv/Scripts/python.exe` 路径 `helperPath`，均使用绝对路径。按下表填写 `helperArguments` 数组，将最后一项换成适配器文件的绝对路径。

| 项目 ID | `helperArguments` | 任务范围 |
| --- | --- | --- |
| `zzz-od` | `["-I", "-B", "-u", "-X", "utf8", "<适配器目录>/zzz-od.py"]` | 入口也可命名为 `zzz_attach.py`，运行 `--onedragon`。 |
| `m7a` | `["-X", "utf8", "<助手源码根目录>/tools/ok_manager.py"]` | 本地 PC 当前登录的单账号，使用 `--non-interactive`。不传 `--account`，不开启轮换或云游戏。 |

## 等待更新和排错

有多个游戏的启动器先确认目标页。除白银之城的前台单击外，管理器通过 Windows UI 自动化接口调用唯一可用的更新或开始按钮。默认 `updateButton` 为「更新」，还可选「更新游戏」「立即更新」「开始更新」。默认 `startButton` 为「开始游戏」，其他游戏还可选「启动游戏」「进入游戏」「开始」「启动」。每轮分别最多操作一次。更新后等待启动器刷新，再确认开始按钮。连续两次识别到同一游戏窗口后才交接。

蓝色星原的「启动游戏」可能只显示为文字。此时设置 `"startButton": "启动游戏"`，管理器会在同一启动器窗口内寻找这个标签所属的可调用按钮组。找不到对应按钮组时保留现场。

遇登录提示、停服维护、匹配到多个游戏窗口或等待超时，本项不交给助手，其他就绪项可继续执行。`timeoutSeconds` 允许 1 到 1800 秒，默认 180 秒。检查对应会话、官方更新进度、目标页与按钮名称，修正后仅重试缺项。子会话需使用支持该协议的配套代理。

## 任务结束后关闭游戏

管理器默认保留窗口。设置 `"closeStartedClient": true` 后，只有本轮调用过官方开始按钮、助手成功退出、任务未取消且报告与本轮匹配时，管理器才检查关窗条件。还需满足以下任一项。

- 报告已通过领取校验，保留了领取后截图。
- 助手已核实客户端回到空闲画面，标准输出最后一行非空内容为 `OK_MANAGER_CLIENT_IDLE`。此标志仅允许关窗，不会将奖励记为已领。

管理器只向原窗口发一次关闭请求。复用的窗口、归属已变化的窗口和弹出对话框的窗口均保留。请求发出 3 秒后仍未关闭时继续队列，不强制结束游戏进程。
