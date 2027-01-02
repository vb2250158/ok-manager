# 每日领取校验

[运行报告](run-evidence.md)保存同一次执行的原图和时间线。每次派发留下运行次数。完整领取需要独立的角色绑定、每日任务和领奖画面，且程序成功退出。缺少证据时保留未核验状态，队列继续后面的项目。

## 首次配置

1. 在执行机打开报告采集，按游戏内角色页核对区服、完整角色标识、当前登录账号和启用状态。多账号要逐一核实。为不同账号生成独立的不透明标识，避免用手机号、角色名、文件夹名或排队顺序猜测。
2. 用此前独立运行的游戏原图校准。保留待领、领取后、错账号、错误标签和遮挡反例。按报告里实际的 JPEG 尺寸标注像素位置。领取后画面须同时看到唯一身份、每日面板和全部奖励档位。身份被隐藏、奖励被弹窗挡住或只拍到满分时仍需补图。
3. 在程序目录的 `custom/claim-profiles/<脚本 ID>.json` 私下保存规则。图像和规则放同一目录，仅使用文件名。先在隔离目录回归，再用新一轮执行验收。规则和图像必须早于被核验的运行，禁止用本轮图片补签本轮。不要提交真实规则、图片、账号或运行产物。

下方为两个档位的结构示例。占位账号需要替换，区域坐标和任务名称以实际截图与队列历史为准。

```json
{
  "ScriptId": "sample",
  "ResetHour": 4,
  "DailyTasks": ["DailyTask"],
  "Bindings": [
    {
      "TargetKey": "desktop:MainDesktop",
      "Enabled": true,
      "AccountKey": "<随机生成的非零 GUID，N 格式>",
      "Identity": [{"File":"role.png","X":900,"Y":680,"Width":180,"Height":24}]
    }
  ],
  "Panel": [{"File":"daily.png","X":48,"Y":18,"Width":154,"Height":44}],
  "Claimed": [
    {"File":"after.png","X":480,"Y":570,"Width":38,"Height":38},
    {"File":"after.png","X":620,"Y":570,"Width":38,"Height":38}
  ],
  "Pending": [
    {"File":"before.png","X":480,"Y":570,"Width":38,"Height":38},
    {"File":"before.png","X":620,"Y":570,"Width":38,"Height":38}
  ]
}
```

- 项目卡片未单独设置刷新时间时，优先沿用领取配置的 `ResetHour`，省略时跟随全局。更改卡片不会改写领取配置。`DailyTasks` 精确匹配历史中的 `TaskName`。只有确认默认任务是每日流程时才将空字符串加入名单。
- 每个目标只允许一个明确启用的角色。三月七指定单账号任务沿用管理器的 16 位大写十六进制账号摘要。`current` 使用明确的单角色绑定，自动轮换与 `all` 不能按单人领取验收。
- 模板采用全帧图片、左上角原点、固定像素区域。`Identity`、`Panel`、`Claimed` 各自必须全部命中，`Pending` 命中任一项就拒绝。每一档都要标注。身份、标题与已领标志各用独立区域。每个区域至少 5×5 像素，避免纯色、共用前缀、动态特效和跨账号相同头像。
- 校验会复核报告编号、任务、账号、逻辑日、时间范围、回放和所有原图摘要。官方启动器更新或登录跨日时，以助手实际启动回执为准。回执之前的截图仍校验摘要，不计入领奖。没有回执时沿用本次记录的开始时间。助手本身跨日的结果保持未核验。
- 启动后至少需要两个不同的游戏帧。允许游戏窗口出现前和消失后的空档，中间缺帧则保持未核验。最后一次识别到的每日面板必须满足全部条件。
- 历史中的 `ScreenshotMatched` 表示截图核验结果，`PostClaimFile` 指向该报告 `frames/` 中的原图。即使截图匹配，非零退出、取消和超时也无法得到 `Completed=true`。`--skip-if-done` 会重新核验证据，原图、回放或绑定失效后不会依靠旧标志跳过。

## 同一角色的不同光照

通常只需 `Identity`。同一角色在明暗背景下反复漏识别时，可在对应的 `Bindings` 条目内加 `IdentityVariants`。先从独立原图核对区服和完整角色标识，确认每张图都属于这个账号。文件摘要只能证明图片没有改变，不能代替身份核对。

```json
{
  "IdentityVariants": [
    {
      "AccountKey": "<与所在绑定完全一致>",
      "File": "role-dark.png",
      "Sha256": "<role-dark.png 的 SHA-256>",
      "BaseSha256": "<Identity 所用基准原图的 SHA-256>"
    }
  ]
}
```

在私有素材目录用 `Get-FileHash -Algorithm SHA256 -LiteralPath .\role.png, .\role-dark.png` 取得摘要。启用此项时，`Identity` 中所有区域都取自一张基准图。附加原图必须与基准图尺寸相同，直接复用其坐标。每张图都要独立核实，不能混用账号或重复登记同一图片。更换基准图后要重新校准。

验证时，同一游戏帧必须完整匹配其中一张参考图的全部身份区域，相关系数阈值始终为 0.99。不同参考图或前后两帧不能拼成一次匹配。领奖档位、待领标志和回放仍按原规则检查。用另一组未参与校准的明暗图、同分待领图、身份相差一位的反例做回归。缺少可信样本时保留原绑定。

## 同一面板的明暗变化

同一页面的固定标题受背景明暗影响而反复漏识别时，可在私有规则文件中加入与 `Panel` 同级的 `PanelVariants`。先确认运行版支持此字段，旧版会忽略它。仅有一套参考图时省略该字段。

```json
{
  "PanelVariants": [
    {
      "File": "daily-dark.png",
      "Sha256": "<明暗参考图的 SHA-256>",
      "BaseSha256": "<Panel 所用基准原图的 SHA-256>"
    }
  ]
}
```

启用后，`Panel` 的全部区域都要来自同一张基准图。逐张核实附加图的页面和标题，使用早于本次运行的同尺寸独立原图。每项只填写上面三个字段，坐标沿用 `Panel`。若列表为空、图片缺失、摘要不符或重复登记同一张标题参考图，该配置无法通过核验。

同一项目的多个账号可以共用标题。若一张图同时用作标题、身份或奖励参考，各区域应互不重叠，引用同一文件的摘要必须一致。每个账号仍须独立核验身份，共用标题不会把一个账号的身份区域用于另一个账号。

同一帧须完整匹配基准图或其中一张附加图的全部标题区域。每区灰度相关系数至少为 0.93，灰度标准差至少为 8，RGB 各通道绝对差的平均值不超过 18。不能跨图或跨帧拼合。请另取明暗两种画面、相邻页签、错账号、遮挡和待领反例做回归。最后一次匹配面板时若仍有待领标志，较早的成功画面不能代替它。角色、档位、缺帧与退出状态的规则保持不变。

## 全部奖励档位换位置或明暗

固定页面仍用原数组。确认相同的每日页、同一套奖励全部换了位置或明暗后，先在隔离目录把 `Claimed` 改为下方的对象。`Base` 沿用完整原数组，顶层 `Pending` 保持原样。`Layouts` 和 `Variants` 至少选一项，不用的字段直接省略。旧版无法读取这种对象，回退时一并恢复原规则。

```json
{
  "Claimed": {
    "Base": [
      {"File":"after.png","X":480,"Y":570,"Width":38,"Height":38},
      {"File":"after.png","X":620,"Y":570,"Width":38,"Height":38}
    ],
    "Layouts": [
      {
        "Claimed":[{"X":480,"Y":532},{"X":620,"Y":542}],
        "Pending":[{"X":480,"Y":532},{"X":620,"Y":542}]
      }
    ],
    "Variants": [
      {"File":"after-dark.png","Sha256":"<附加原图摘要>","BaseSha256":"<after.png 摘要>"}
    ]
  }
}
```

- 位置变化只移动基准图的比对位置，像素和尺寸沿用原配置。两个坐标数组按原顺序逐项填写全部已领和待领区域，没移动的也填原坐标。各档区域不得重叠，避开身份和标题。每一种位置都要另取真实待领画面核实，不能根据已领图推算待领位置后直接启用。
- 明暗变化要求所有基准已领区域来自同一张原图。附加原图须同尺寸，沿用基准坐标，两个摘要均为 SHA-256。换位置和换参考图分别匹配，不把附加原图套到其他位置。
- 同一帧中要有一整组已领区域达到 0.94。任一已知位置的任一个待领区域达到 0.90 都会否决该帧。逐档、跨图或跨帧拼合无效。账号、页签、对比度、色差和报告校验不变。

## 当日原报告只读复验

在执行机使用 Windows 和 .NET 10 SDK，从源码根运行下列工具。传入现役管家根目录的绝对路径、游戏日和逗号分隔的项目 ID。日期按每个项目的刷新时刻核对。不同游戏日分开查询。

```powershell
dotnet run --file tools/inspect-claim-frames.cs -- --receipts "<管家根目录>" "<yyyy-MM-dd>" "sample-a,sample-b"
```

此命令只读已保存的主桌面任务、启用角色、历史和原始证据。它不启动管家、派发任务或写回历史。每项输出一行 JSON，`Index` 从 1 开始，按输入顺序对应项目。`RunCount` 是当日去重派发数，含清理报告后保留的次数，无法确定时为 `null`。

- `verified` 有同范围原生领取证据。`Unfinished=true` 表示另有未结束记录或派发回执未明，两者可以同时出现。保留已领结论并核对新单，不据此重发。
- `claim-image-only` 表示领后图匹配但进程结果未通过，保留该图供独立核对。人工领取不计作工具完成。
- `count-only` 仅有次数。`unknown`、无匹配记录或零次都不能证明没有扣体力。待领截图只反映拍摄时刻，先核当前角色和档位，有免费领取入口时优先领取。
- 全部通过且无未结项返回 0，有待核项返回 1，参数错误、公共输入不可读或检查中状态变化返回 2。工具不接受派发参数。

## 离线回归

在 Windows 安装 .NET 10 SDK 后，从源码根目录运行。`<测试根目录>` 是隔离目录，其下也按 `custom/claim-profiles/` 组织素材。最后可传多张原图或录像提取帧。

```powershell
dotnet run --file tools/inspect-claim-frames.cs -- "<测试根目录>" sample desktop:MainDesktop - "before.jpg" "after.jpg"
dotnet run --file tools/inspect-claim-frames.cs -- "<测试根目录>" sample - - "partial.jpg"
dotnet test tests/ScriptManager.Tests/ScriptManager.Tests.csproj --filter FullyQualifiedName~DailyClaimVerifierTests
```

首条命令核对绑定，三月七任务可将最后一个 `-` 换成原生账号键。第二条以 `- -` 只检查已有区域，可省略 `Bindings` 和尚无样本的奖励组。缺失区域一律返回未命中。每张图输出一行 `simulation` 观察结果。`IsReferenceFrame=true` 表示和校准图逐字节一致，须另选独立测试帧。输入无效时输出 `Observation=null` 并返回非零退出码。工具不启动游戏、不生成运行记录，模拟结果不能证明实际领取。

### 按清单复验多款游戏

把清单、角色配置和独立测试帧放在仓库外的私有目录。清单是 JSON 数组，每组固定一款游戏、一个目标和一个已启用的账号。以下示例用同一角色的待领报告图和已领客户区原图。

```json
[
  {
    "Root": "sample-build",
    "ScriptId": "sample",
    "TargetKey": "desktop:MainDesktop",
    "AccountKey": "<已核实的私有绑定键>",
    "Frames": [
      {"File":"frames/before.jpg","Expect":{"PanelMatched":true,"IdentityMatched":true,"ClaimedMatched":false,"PendingMatched":true}},
      {"File":"frames/after.png","Input":"client-png","Expect":{"PanelMatched":true,"IdentityMatched":true,"ClaimedMatched":true,"PendingMatched":false}}
    ]
  }
]
```

`Root` 和 `File` 都相对于清单目录。示例从 `sample-build/custom/claim-profiles/sample.json` 读取规则。配置就在清单所在目录下时用 `"Root":"."`。样本限本地目录内的 PNG 或 JPEG，文件后缀须匹配实际格式。禁用上级路径、网络盘和目录联接。仅三月七另填 `"NativeKey":"current"` 或指定的单账号键。批量模式拒绝匿名绑定。

- 省略 `Input` 或填 `"report"` 时直接检查报告图，不再压缩。已经保存的报告应使用此模式。
- `"Input":"client-png"` 只接受完整客户区原始 PNG。按物理像素读入，在内存中复用采集器的等比缩小和 JPEG 编码，宽度上限 1280，不放大，质量 72。不要传入带边框的窗口图、截取的局部或改名的 JPEG。

两种模式都要求最终像素尺寸与模板完全一致。采集器将 3440×1440 缩成 1280×535。传入错误尺寸会报 `size-mismatch`，即使预期为四项未命中也不会通过。原始文件或转换后的 JPEG 命中模板文件摘要会报 `reference-frame`。从裁片拼成校准图时，可在组内的 `CalibrationSourceSha256` 数组中列出校准原图的 SHA-256（每项 64 个十六进制字符），两种摘要都会与此表比对。摘要只能识别字节一致的文件，请另选独立帧。

```powershell
dotnet run --file tools/inspect-claim-frames.cs -- --manifest "<私有目录>\cases.local.json"
pwsh -NoProfile -File tools/test-inspect-claim-frames.ps1
```

第一条命令按清单顺序复验。SDK 已构建该工具且源码未变时，可在 `run` 后加 `--no-build` 离线重复运行。第二条用合成图自测工具。每帧的四个布尔值都要明确填写。尺寸正确但面板不匹配时四项都为 `false`。

错误行只给出从 1 开始的组号和帧号、错误类别以及可用的观察值。缺少角色配置文件或账号键不符时跳过该组，缺帧时继续下一帧，最后汇总实际检查的帧数和失败数。退出码 `0` 表示所有观察符合预期，`1` 表示有组或帧失败，`2` 表示清单无法读取、为空或格式无效。通过回归不写入领取记录。
