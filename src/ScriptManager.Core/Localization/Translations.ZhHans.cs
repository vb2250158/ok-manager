namespace ScriptManager.Core.Localization;

internal static partial class Translations
{
    public static readonly IReadOnlyDictionary<string, string> ZhHans = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // App & Navigation
        ["App_Name"] = "OK脚本管家",
        ["App_Subtitle"] = "脚本管理与子会话隔离",
        ["App_WindowTitle"] = "OK脚本管家 v{0}",
        ["Nav_Scripts"] = "项目管理",
        ["Nav_Reports"] = "运行报告",
        ["Nav_Logs"] = "实时日志",
        ["Nav_ChildSession"] = "子会话",
        ["Nav_Emulator"] = "模拟器",
        ["Nav_Settings"] = "设置",
        ["Nav_NewVersionBadge"] = "有新版本",

        ["Nav_About"] = "关于",

        ["About_Title"] = "关于",

        ["About_Subtitle"] = "版本、更新、官网与社区",

        ["About_Version"] = "版本",

        ["About_LinksTitle"] = "链接",
        ["About_LinkFailed"] = "无法打开链接。请复制到浏览器中打开。\n{0}",

        ["About_Website"] = "官网与文档",

        ["About_Community"] = "社区",

        ["About_GitHub"] = "GitHub 源码",

        ["About_Sponsor"] = "爱发电赞助",

        // Common
        ["Common_Ready"] = "就绪",
        ["Common_Ok"] = "确定",
        ["Common_Cancel"] = "取消",
        ["Common_Close"] = "关闭",
        ["Common_Save"] = "保存",
        ["Common_Clear"] = "清除",
        ["Common_Refresh"] = "刷新",
        ["Common_Back"] = "返回",
        ["Common_Select"] = "选择",
        ["Common_Enable"] = "启用",
        ["Common_Start"] = "启动",
        ["Common_Stop"] = "停止",
        ["Common_Unknown"] = "未知",
        ["Common_None"] = "无",
        ["Common_Yes64Bit"] = "是（64位）",
        ["Common_No"] = "否",
        ["Common_Enabled"] = "已启用",
        ["Common_Disabled"] = "未启用",
        ["Common_Connected"] = "已连接",
        ["Common_Disconnected"] = "未连接",
        ["Common_Connecting"] = "连接中...",
        ["Common_ConnectionError"] = "连接出错",
        ["Common_MainDesktop"] = "主桌面",
        ["Common_ChildSession"] = "子会话",
        ["Common_System"] = "系统",

        // Projects / Scripts
        ["Scripts_Title"] = "项目管理",
        ["Scripts_AddProjectBtn"] = "+ 添加内置项目",
        ["Scripts_AddBtn"] = "添加项目",
        ["Scripts_AddBuiltInItem"] = "内置项目…",
        ["Scripts_AddCustomItem"] = "自定义脚本…",
        ["Scripts_GroupQueued"] = "队列中 · {0}",
        ["Scripts_GroupNotQueued"] = "未加入队列 · {0}",
        ["Scripts_GroupDragHint"] = "拖动卡片可调整顺序，或在「队列中」与「未加入队列」之间拖放加入/移出队列",
        ["Scripts_DropToQueueHint"] = "将下方项目卡片拖放到此处加入队列",
        ["Scripts_DropToUnqueuedHint"] = "将项目卡片拖放到此处移出队列",
        ["Scripts_QueueToggleName"] = "加入队列",
        ["Scripts_CheckAllUpdates"] = "检查全部更新",
        ["Scripts_UpdateAllFmt"] = "全部更新 ({0})",
        ["Scripts_Loading"] = "正在加载项目...",
        ["Scripts_EmptyTitle"] = "还没有添加任何项目",
        ["Scripts_EmptyHint"] = "添加内置项目即可下载安装并启动它，也可以添加你自己的脚本。",
        ["Scripts_BannerEmpty"] = "还没有添加任何项目",
        ["Scripts_BannerCount"] = "已添加 {0} 个项目",
        ["Scripts_BannerCountWithWarnings"] = "已添加 {0} 个项目，配置加载时发现 {1} 条警告。",
        ["Scripts_QueueToggleTooltip"] = "加入手动和定时队列。关闭后仍可配置和运行任务。",
        ["Scripts_QueueTaskTooltip"] = "选择手动和队列运行的任务",
        ["Scripts_QueueInstanceTooltip"] = "要执行的实例（在该软件中保存的实例）；默认执行软件中设置为自动执行的实例",
        ["Scripts_QueueBetterGiProfileTooltip"] = "要执行的 BetterGI 一条龙配置（读取自 User/OneDragon）；默认执行 BetterGI 当前选中的配置",
        ["Scripts_ResolutionTooltip"] = "执行任务前调整游戏分辨率",
        ["Scripts_SessionModeTooltip"] = "选择打开界面和运行任务的位置。",
        ["Scripts_DesktopSessionSingle"] = "游戏 PC 端（非模拟器，单选）",
        ["Scripts_PcClientMainDesktop"] = "PC 端 · 主桌面",
        ["Scripts_PcClientChildSession"] = "PC 端 · 子会话",
        ["Scripts_EmulatorInstancesMulti"] = "模拟器实例（可多选，按顺序执行）",
        ["Scripts_NoEmulatorOptionsHint"] = "未检测到模拟器实例，请在「模拟器」页或点击刷新扫描。",
        ["Scripts_RunReport"] = "运行报告",
        ["Scripts_RunReportTooltip"] = "打开最近一次运行的报告：定时截图，重点标出卡住与报错",
        ["Scripts_NoReportYet"] = "还没有运行报告：项目运行后生成",
        ["Scripts_Uninstall"] = "卸载",
        ["Scripts_UninstallTooltip"] = "从管家移除项目，可选择是否删除安装文件",
        ["Scripts_KeepFiles"] = "仅移除，保留文件",
        ["Scripts_DeleteFiles"] = "删除文件",
        ["Scripts_RemoveKeepFiles"] = "仅移除会清除「{0}」在管家中的配置和队列设置，保留下载缓存和以下目录中的所有文件。\n\n{1}",
        ["Scripts_AddDialogTitle"] = "添加内置项目",
        ["Scripts_AddDialogSubtitle"] = "OK脚本管家可以为你下载、安装与更新的项目",
        ["Scripts_SearchProjectsPlaceholder"] = "搜索项目名称或简介...",
        ["Scripts_NoMatchingProjects"] = "没有找到匹配的项目。",
        ["Scripts_AllProjectsAdded"] = "所有可用项目都已添加。",
        ["Scripts_ChooseSourceTitle"] = "选择来源",
        ["Scripts_ChooseSourceSubtitle"] = "{0} 从哪里获取？选择下载来源后会立即开始下载安装。",
        ["Scripts_CdkDialogTitle"] = "填写 Mirror酱 CDK",
        ["Scripts_CdkDialogSubtitle"] = "{0} 通过 Mirror酱 下载与更新，需要有效的 CDK。同一个 CDK 适用于所有 Mirror酱 项目，仅保存在本机。",
        ["Scripts_CdkPlaceholder"] = "请输入 CDK",
        ["Scripts_ShowCdk"] = "显示 CDK",
        ["Scripts_GetCdkLink"] = "还没有 CDK？前往 Mirror酱 获取",
        ["Scripts_QueueDefaultInstance"] = "默认实例",
        ["Scripts_NoResize"] = "不调整分辨率",
        ["Scripts_SelectEmulator"] = "选择模拟器",
        ["Scripts_SelectEmulatorFor"] = "请为 {0} 选择模拟器实例。点击项目卡片上的「选择模拟器」即可设置。",
        ["Scripts_TargetSelect"] = "选择运行目标",
        ["Baah_Emulator"] = "模拟器实例（单选）",
        ["Baah_SavedConnection"] = "使用 BAAH 设置（含 Steam）",
        ["Baah_NoConfig"] = "请先打开 BAAH 界面，新建并保存配置后再运行任务。",
        ["Baah_PcConfig"] = "最近保存的 BAAH 配置为 PC 端。请选择主桌面，或在 BAAH 中保存安卓配置。",
        ["Baah_AdbUnavailable"] = "无法通过 ADB 连接 {0}。请检查模拟器并刷新实例列表。",
        ["Emulator_StatusUnavailable"] = "无法确认 {0} 的状态，请刷新模拟器列表。",
        ["March7th_NoDevice"] = "无法确认 {0} 的实时 ADB 地址。请确认 MuMu 已启动并开启 ADB，再刷新模拟器列表。",
        ["March7th_Config"] = "无法确认三月七连接的是 {0}。请在三月七中选择 ADB，并检查 {1} 中的 control_backend: adb 和 adb_serial: {2}。每项只能出现一次，地址不能留空或使用 auto。",
        ["March7th_Override"] = "无法确认三月七的配置。请使用内置任务参数，取消数据目录、会话布局或桌面分身覆盖后重试。",
        ["March7th_OneDevice"] = "三月七一次只能使用一个 MuMu 实例。请在项目卡片上重新选择一个实例。",
        ["M9a_NoDevice"] = "无法获取 {0} 的 ADB 地址，请刷新模拟器列表。",
        ["M9a_NoProfile"] = "没有匹配 {0}（{1}）的 M9A 实例。请在 M9A 中保存此 ADB 地址，并检查队列所选实例。",
        ["M9a_MultipleProfiles"] = "多个 M9A 实例匹配 {0}（{1}）。请在队列中选择名称唯一的实例。",
        ["Scripts_TargetNone"] = "尚未选择运行目标",
        ["Scripts_TargetEmulatorsCount"] = "{0} 个模拟器",
        ["Scripts_TargetDesktopAndEmulators"] = "{0} + {1} 个模拟器",
        ["Scripts_TargetOrder"] = "执行顺序: {0}",
        ["Scripts_InstallBtn"] = "安装",
        ["Scripts_UpdateBtn"] = "更新",
        ["Scripts_ReinstallBtn"] = "重新安装",
        ["Scripts_BadgeRunning"] = "运行中",
        ["Scripts_BadgeInstalling"] = "安装中...",
        ["Scripts_BadgeChecking"] = "检查中...",
        ["Scripts_BadgeStopping"] = "正在停止...",
        ["Scripts_BadgeUninstalling"] = "卸载中...",
        ["Scripts_BadgeError"] = "出错",
        ["Scripts_BadgeInstalled"] = "已安装",
        ["Scripts_BadgeNotInstalled"] = "未安装",
        ["Scripts_QueueBadgeRunning"] = "执行中",
        ["Scripts_QueueBadgeSucceeded"] = "队列任务已完成",
        ["Scripts_QueueBadgeFailed"] = "执行失败",
        ["Scripts_QueueBadgeCancelled"] = "已取消",
        ["Scripts_QueueBadgeQueued"] = "已加入队列",
        ["Scripts_LocalLabel"] = "本地",
        ["Scripts_InstalledLocal"] = "已安装（本地）",
        ["Scripts_LatestVersionFmt"] = "{0}  ->  最新版本: {1}",
        ["Scripts_CatalogBadgeGameHasApp"] = "该游戏已有项目",
        ["Scripts_CatalogBadgeGameDetected"] = "已检测到游戏",
        ["Scripts_CatalogSourcesPrefix"] = "可选来源: {0}",
        ["Scripts_CatalogLocalInstall"] = "本地安装",
        ["Source_Title_MirrorChyan"] = "从 Mirror酱 下载",
        ["Source_Title_Netdisk"] = "从网盘下载",
        ["Source_ShareBaidu"] = "打开百度网盘",
        ["Source_ShareQuark"] = "打开夸克网盘",
        ["Source_Title_GitHub"] = "从 GitHub 下载",
        ["Source_Title_DirectUrl"] = "从直链下载",
        ["Source_Title_GitCheckout"] = "使用本地 Git Clone",
        ["Source_Title_Local"] = "使用本地已有安装",
        ["Source_Desc_MirrorChyan"] = "国内高速下载，支持在线更新，需要 Mirror酱 CDK。",
        ["Source_Desc_Netdisk"] = "从网盘下载手动安装后, 再点击使用本地已有安装.",
        ["Source_Desc_GitHub_OkScript"] = "从 GitHub Releases（{0}）免费下载完整安装包，之后通过 git 增量更新。",
        ["Source_Desc_GitHub_Other"] = "从 GitHub Releases（{0}）免费下载完整安装包，更新时重新下载。",
        ["Source_Desc_GitCheckout"] = "选择 git clone 下来的源码仓库，用 git 拉取更新、pip 安装依赖（需要 Git 和 Python）。",
        ["Source_Desc_Local"] = "选择电脑上已安装的文件夹（如网盘下载安装或解压的安装包），不重新下载，支持在线更新。",
        ["Source_Action_Netdisk"] = "从网盘下载",
        ["Source_Action_Local"] = "选择文件夹",
        ["Source_Action_GitCheckout"] = "选择仓库",
        ["Source_Action_Download"] = "添加并下载",
        ["Source_Short_MirrorChyan"] = "Mirror酱",
        ["Source_Short_GitHub"] = "GitHub",
        ["Source_Short_DirectUrl"] = "直链",
        ["Source_Short_GitCheckout"] = "Git Clone",
        ["Source_Short_Local"] = "本地",
        ["Source_Describe_MirrorChyan"] = "Mirror酱: {0}",
        ["Source_Describe_Local"] = "本地已有安装",
        ["Source_Describe_GitCheckout"] = "本地 Git Clone",
        ["Source_Describe_GitHub"] = "GitHub 仓库: {0}",
        ["Source_Describe_DirectUrl"] = "直链下载: {0}",
        ["Scripts_PickGitFolder"] = "选择 {0} 的 git 仓库文件夹",
        ["Scripts_PickInstallFolder"] = "选择 {0} 的安装文件夹",
        ["Scripts_LocalExeNotFound"] = "在「{0}」中未找到 {1}，请选择 {2} 的安装文件夹。",
        ["Scripts_DownloadCancelledRetry"] = "已取消下载，可重新选择来源。",
        ["Scripts_DownloadFailedFmt"] = "下载安装失败: {0}",
        ["Scripts_UninstallUnsafeFmt"] = "无法卸载: {0}",
        ["Scripts_UninstallConfirmFiles"] = "将永久删除「{0}」的安装文件夹及其中的所有文件（包括配置），且无法恢复：\n\n{1}",
        ["Scripts_UninstallConfirmGit"] = "将从列表中移除「{0}」。git 仓库中的文件不会被删除：\n\n{1}",
        ["Custom_AddScriptBtn"] = "+ 添加自定义脚本",
        ["Custom_AddScriptTooltip"] = "运行你自己的 .exe、.bat、.cmd、.ps1、.py 文件或它们的快捷方式",
        ["Scripts_AddProjectTooltip"] = "从 OK脚本管家可下载、安装与更新的项目中选择",
        ["Custom_AddTitle"] = "添加自定义脚本",
        ["Custom_EditTitle"] = "编辑自定义脚本",
        ["Custom_AddButton"] = "添加",
        ["Custom_FormSubtitle"] = "已根据文件自动填写，一般直接点击「添加」即可。",
        ["Custom_NameLabel"] = "名称",
        ["Custom_NotesLabel"] = "备注（可选）",
        ["Custom_NotesPlaceholder"] = "如：大号日常 / 一条龙配置B（直接显示在项目卡片上，方便区分）",
        ["Custom_ScriptLabel"] = "脚本",
        ["Custom_Change"] = "更换…",
        ["Custom_ArgumentsLabel"] = "启动参数",
        ["Custom_ArgumentsPlaceholder"] = "可选",
        ["Custom_WorkingDirLabel"] = "工作目录",
        ["Custom_Browse"] = "浏览…",
        ["Custom_GameLabel"] = "跟踪的游戏（可选）",
        ["Custom_GameHint"] = "与内置项目相同：运行报告会截取游戏窗口，脚本结束后不会等待游戏退出。",
        ["Custom_GamePlaceholder"] = "游戏进程，例如 StarRail.exe",
        ["Custom_GameChoose"] = "选择…",
        ["Custom_GameNoSuggestions"] = "未找到已打开的游戏窗口。请先启动游戏，或点击「浏览」选择游戏程序。",
        ["Custom_GameBrowseTooltip"] = "选择游戏的 .exe",
        ["Custom_GameClear"] = "清除",
        ["Custom_GameRunningFmt"] = "{0} — 已打开：{1}",
        ["Custom_GameInstalledFmt"] = "{0} — 已安装，{1} 使用",
        ["Custom_GameKnownFmt"] = "{0} — {1} 使用",
        ["Custom_Advanced"] = "高级",
        ["Custom_GameTitleLabel"] = "游戏窗口标题",
        ["Custom_GameTitlePlaceholder"] = "可选，多个用 | 分隔",
        ["Custom_CompletionLabel"] = "输出匹配时视为完成",
        ["Custom_CompletionHint"] = "适用于不会自行退出的脚本：队列运行时输出的某一行匹配此正则表达式后，即结束脚本并视为成功。",
        ["Custom_FailureLabel"] = "输出匹配时视为失败",
        ["Custom_FailureHint"] = "队列运行时输出的某一行匹配此正则表达式后，即结束脚本并标记为失败。",
        ["Custom_FailurePlaceholder"] = "可选，正则表达式，例如 ERROR|FAILED",
        ["Custom_EncodingLabel"] = "输出编码（可选）",
        ["Custom_EncodingHint"] = "留空使用默认编码（.py 为 utf-8，其他为系统编码）；若日志中文乱码，可填写 utf-8。",
        ["Custom_EncodingPlaceholder"] = "例如 utf-8 或 gbk",
        ["Custom_BadEncoding"] = "不支持的输出编码：{0}",
        ["Custom_CompletionPlaceholder"] = "可选，正则表达式",
        ["Custom_PickScript"] = "选择要运行的脚本",
        ["Custom_PickWorkingDir"] = "选择工作目录",
        ["Custom_PickGame"] = "选择游戏程序",
        ["Custom_Edit"] = "编辑",
        ["Custom_EditTooltip"] = "修改此自定义脚本的设置",
        ["Custom_EditWhileRunning"] = "请先停止运行或队列再编辑。",
        ["Custom_Remove"] = "移除",
        ["Custom_RemoveTooltip"] = "从列表移除，不会删除脚本文件",
        ["Custom_RemoveDialogTitle"] = "移除 {0}",
        ["Custom_RemoveConfirm"] = "将从列表中移除「{0}」。脚本文件不会被删除：\n\n{1}",
        ["Custom_SourceSummary"] = "自定义脚本：{0}",
        ["Custom_FileNotFound"] = "找不到文件：{0}",
        ["Custom_ShortcutUnreadable"] = "无法找到此快捷方式指向的程序：{0}",
        ["Custom_UnsupportedType"] = "无法将 {0} 作为脚本运行。支持：{1}",
        ["Custom_NameRequired"] = "请填写名称。",
        ["Custom_WorkingDirNotFound"] = "找不到工作目录：{0}",
        ["Custom_BadPattern"] = "正则表达式无效：{0}",
        ["Custom_PythonNotFound"] = "找不到运行 {0} 所需的 Python。请安装 Python，或在脚本旁创建 .venv 虚拟环境。",
        ["Scripts_UninstallConfirmNoFiles"] = "「{0}」没有已安装的文件，将从列表中移除。",
        ["Scripts_UninstallDialogTitle"] = "卸载 {0}",
        ["Scripts_DeletingFiles"] = "正在删除安装文件...",
        ["Scripts_UninstallFailedFmt"] = "卸载失败: {0}（请确认程序已关闭）",
        ["Scripts_DailyCompletedIssues"] = "今日 {0} 已完成（发现 {1} 个问题）",
        ["Scripts_DailyCompleted"] = "今日 {0} 已完成",
        ["Scripts_DailyFailedCode"] = "今日 {0} 失败（退出码 {1}）",
        ["Scripts_DailyFailedMsg"] = "今日 {0} 失败: {1}",
        ["Scripts_DailyStopped"] = "今日 {0} 已停止",
        ["Scripts_OpenReportFailed"] = "无法打开运行报告: {0}",

        // Queue
        ["Queue_Title"] = "执行队列",
        ["Scripts_Launch"] = "启动程序",
        ["Scripts_LaunchTip"] = "在{1}启动「{0}」",
        ["Scripts_DefaultWorkflow"] = "默认流程",
        ["Scripts_March7thFullRun"] = "完整运行",
        ["Scripts_Account"] = "账号",
        ["Scripts_AccountAuto"] = "自动（跟随三月七设置）",
        ["Scripts_AccountCurrent"] = "当前登录账号",
        ["Scripts_AccountAll"] = "全部账号轮流运行",
        ["Scripts_AccountTip"] = "自动模式沿用三月七的轮流设置。全部账号轮流运行只会执行在三月七中勾选参与轮流的账号。",
        ["Scripts_AccountTaskUnsupported"] = "此任务不支持所选账号模式，请改用当前登录账号或选择其他任务。",
        ["Scripts_AccountLoadFailed"] = "无法读取账号，请检查 m7a.exe 后重新展开账号列表。",
        ["Scripts_AccountSetup"] = "请在三月七中选择本地客户端，添加账号并开启「多账号轮流运行」，然后重新展开账号列表。",
        ["Scripts_AccountNoRotation"] = "请在三月七中勾选至少一个参与轮流的账号，然后重新展开账号列表。",
        ["Scripts_AccountMissing"] = "所选账号已不可用，请重新选择账号。",
        ["Scripts_LoadingTasks"] = "正在读取任务列表…",
        ["Scripts_March7thListFailed"] = "无法读取任务列表，请检查或更新三月七小助手",
        ["Scripts_MissingTask"] = "{0} 不可用，请重新选择任务或实例",
        ["Scripts_TaskTarget"] = "任务运行位置",
        ["Scripts_TaskLabel"] = "任务 / 实例",
        ["Scripts_RunAlone"] = "打开界面",
        ["Scripts_RunAloneTip"] = "在{1}打开「{0}」的界面，不执行任务",
        ["Scripts_RunTasks"] = "运行任务",
        ["Scripts_RunTasksTip"] = "运行任务 · {0} · {1} · {2}",
        ["Scripts_InstallTip"] = "下载并安装{0}",
        ["Scripts_UpdateTip"] = "将{0}更新到最新版本",
        ["Scripts_ReinstallTip"] = "重新下载并安装{0}",
        ["Scripts_StopTip"] = "停止{0}，结束它的所有进程",
        ["Scripts_MoreTip"] = "展开或收起项目选项",
        ["Queue_StartBlockedTip"] = "有项目正在单独运行，结束后才能开始队列",
        ["Queue_StopTip"] = "停止正在运行的项目，并取消队列中剩余的项目",
        ["Scripts_QueueTimeoutTooltip"] = "超过此时间后终止任务",
        ["Scripts_ResetInherit"] = "刷新跟随全局",
        ["Scripts_ResetProfile"] = "领取配置 {0}",
        ["Scripts_ResetHour"] = "每日 {0} 刷新",
        ["Scripts_ResetTooltip"] = "按本机时间划分今日进度、领取核验和「每天成功一次」周期。单独设置后优先于领取配置和全局时间。",
        ["Scripts_QueueTimeoutNoLimit"] = "不限时",
        ["Scripts_QueueTimeoutMinutes"] = "超时 {0} 分钟",
        ["Scripts_QueueTimeoutHours"] = "超时 {0} 小时",
        ["Scripts_AutoUpdateBeforeQueue"] = "运行前自动更新",
        ["Scripts_AutoUpdateBeforeQueueTooltip"] = "手动运行任务或执行队列前自动检查并更新项目",
        ["Main_QueueCheckingUpdate"] = "正在检查「{0}」更新...",
        ["Main_QueueUpdating"] = "正在更新「{0}」...",
        ["Scripts_More"] = "更多",
        ["Scripts_OpenHomepage"] = "在 GitHub 上打开项目主页",
        ["Scripts_OfficialWebsite"] = "官网",
        ["Queue_StopBtn"] = "停止队列",
        ["Queue_StoppingBtn"] = "正在停止…",
        ["Queue_StartTip"] = "按列表顺序运行已加入队列的项目",
        ["Queue_ViewChildSession"] = "查看子会话",
        ["Queue_ViewChildSessionTip"] = "显示子会话预览窗口，查看正在运行的项目",
        ["Queue_StartBtn"] = "开始队列",
        ["Queue_Idle"] = "队列空闲",
        ["Queue_EmptyHint"] = "打开项目右侧的「加入队列」开关",
        ["Queue_AllCompleted"] = "{0} 个项目 · 今日已全部完成",
        ["Queue_PendingAndSkipped"] = "{0} 个项目 · {1} 个待执行 · {2} 个今日已完成",
        ["Queue_QueuedOrder"] = "{0} 个项目 · 按列表顺序执行",
        ["Queue_AutoRun_Never"] = "仅手动运行",
        ["Queue_AutoRun_Immediate"] = "启动{0}后运行",
        ["Queue_AutoRun_After15Min"] = "启动{0} 15 分钟后运行",
        ["Queue_AutoRun_After1Hour"] = "启动{0} 1 小时后运行",
        ["Queue_AutoRun_After15MinIdle"] = "电脑空闲 15 分钟后",
        ["Queue_AutoRunTriggeredLog"] = "已触发自动执行队列（{0}）。",

        // Tray
        ["Tray_ShowWindow"] = "显示主窗口",
        ["Tray_StartQueue"] = "开始队列",
        ["Tray_StopQueue"] = "停止队列",
        ["Tray_Exit"] = "退出",
        ["Close_DialogTitle"] = "关闭提示",
        ["Close_DialogMessage"] = "是否最小化到系统托盘？默认将直接退出程序。",
        ["Close_MinimizeToTray"] = "最小化到托盘",
        ["Close_ExitApp"] = "退出程序",
        ["Close_DontAskAgain"] = "不再提示",
        ["Close_RunningTasksTitle"] = "仍有运行中的任务",
        ["Close_RunningTasksMessage"] = "当前仍有任务正在运行，退出程序将停止所有运行中的任务。确定要停止并退出吗？",
        ["Close_StopAndExit"] = "停止并退出",

        // Reports
        ["Reports_AccountProgress"] = "账号进度",
        ["Reports_ProgressUnavailable"] = "暂时无法查看账号进度，请稍后重试。",
        ["Reports_CleanMenu"] = "清理报告 ▾",
        ["Reports_Clean"] = "清理报告",
        ["Reports_All"] = "清理全部报告",
        ["Reports_ThreeDays"] = "清理 3 天前的报告",
        ["Reports_SevenDays"] = "清理 7 天前的报告",
        ["Reports_OneMonth"] = "清理 1 个月前的报告",
        ["Reports_Confirm"] = "确认要{0}吗？对应的运行记录、报告和截图将永久删除。当天已完成的定时任务不会重置。",
        ["Reports_Busy"] = "任务运行中，请在结束后清理报告。",
        ["Reports_CleanResult"] = "已清理 {0} 条记录、{1} 个报告文件夹，{2} 个文件夹清理失败。",
        ["Reports_CleanError"] = "清理报告失败：{0}",
        ["Reports_Title"] = "运行报告",
        ["Reports_OpenFolder"] = "打开报告目录",
        ["Settings_ExtendReports"] = "将运行记录保留期从 7 天延长至 90 天（每个项目最多 20 份报告）",
        ["Reports_EmptyTitle"] = "暂无运行记录",
        ["Reports_EmptyHint"] = "在「项目管理」中运行单个项目或执行队列后，这里会按日汇总每次运行结果并支持展开查看各项目报告。",
        ["Reports_ViewReport"] = "查看报告",
        ["Reports_SubtitleEmpty"] = "每天 {0} 刷新日期，保留最近 {1} 天的运行记录，运行后可在此查看每次运行的汇总与各项目报告。",
        ["Reports_SubtitleCount"] = "最近 {2} 天共 {0} 次运行（每天 {1} 刷新日期），点击任意一次运行可展开查看各项目报告。",
        ["Reports_Expand"] = "展开详情",
        ["Reports_Collapse"] = "收起",
        ["Reports_QueueRun"] = "队列运行",
        ["Reports_MultiProjectRun"] = "多项运行",
        ["Reports_SingleRun"] = "单项运行",
        ["Reports_QueueRunTitle"] = "队列运行 · {0} 个项目",
        ["Reports_OutcomeSucceeded"] = "执行完成",
        ["Reports_OutcomePartialFailed"] = "部分失败",
        ["Reports_OutcomeFailed"] = "失败",
        ["Reports_OutcomeCancelled"] = "已停止",
        ["Reports_ItemSucceeded"] = "脚本成功",
        ["Reports_ItemFailed"] = "执行失败",
        ["Reports_ItemCancelled"] = "执行已取消",
        ["Reports_HelperNotStarted"] = "未启动助手 · 不计次",
        ["Reports_StartUnconfirmed"] = "启动未确认",
        ["Reports_GameDayAttempt"] = "游戏日 {0} · 第 {1} 次尝试",
        ["Reports_ClaimVerified"] = "本次已核实领取每日奖励",
        ["Reports_ClaimUnverified"] = "每日奖励领取未确认",
        ["Reports_ClaimAccountUnknown"] = "账号未确认，领奖待核实",
        ["Reports_ClaimOutsideDailyTask"] = "此任务未配置每日核验",
        ["Reports_ClaimUnchecked"] = "未核验领奖",
        ["Reports_Unavailable"] = "报告不可用",
        ["Reports_IssueFound"] = "发现 {0} 个问题",
        ["Reports_NoIssues"] = "无问题",
        ["Reports_DayRuns"] = "{0} 次运行",
        ["Reports_DayOk"] = "{0} 次执行成功",
        ["Reports_DayFail"] = "{0} 失败",
        ["Reports_DayStop"] = "{0} 已停止",
        ["Reports_DurationHms"] = "{0} 小时 {1} 分 {2} 秒",
        ["Reports_DurationMs"] = "{0} 分 {1} 秒",
        ["Reports_DurationS"] = "{0} 秒",
        ["Reports_FileNotFound"] = "未找到该项目的运行报告文件（可能已被清理或未开启报告）。",
        ["Reports_OpenFailed"] = "无法打开运行报告: {0}",
        ["Reports_OpenFolderFailed"] = "无法打开报告目录: {0}",
        ["Date_Today"] = "今天",
        ["Date_Yesterday"] = "昨天",
        ["Date_Mon"] = "周一",
        ["Date_Tue"] = "周二",
        ["Date_Wed"] = "周三",
        ["Date_Thu"] = "周四",
        ["Date_Fri"] = "周五",
        ["Date_Sat"] = "周六",
        ["Date_Sun"] = "周日",

        // Logs
        ["Logs_Title"] = "实时日志",
        ["Logs_Subtitle"] = "实时输出标准输出与错误日志，并按天自动保存到本地文件。",
        ["Logs_ClearView"] = "清空视图",
        ["Logs_ExportLogs"] = "导出日志",
        ["Logs_Exporting"] = "正在打包最新一天日志和报告...",
        ["Logs_ExportDone"] = "已导出日志: {0}（{1:F2} MB）",
        ["Logs_ExportDoneTrimmed"] = "已导出日志: {0}（{1:F2} MB，为保持 20 MB 以内已移除 {2} 份旧报告）",
        ["Logs_ExportNoFiles"] = "未找到可导出的日志或报告文件。",
        ["Logs_ExportFailed"] = "导出日志失败: {0}",
        ["Logs_OpenFolder"] = "打开日志目录",
        ["Logs_ScriptLabel"] = "脚本:",
        ["Logs_LevelLabel"] = "级别:",
        ["Logs_SearchPlaceholder"] = "搜索日志关键词...",
        ["Logs_AutoScroll"] = "自动滚动",
        ["Logs_FilterAll"] = "全部",
        ["Logs_LevelInfo"] = "信息",
        ["Logs_LevelStdOut"] = "标准输出",
        ["Logs_LevelStdErr"] = "标准错误",
        ["Logs_LevelWarning"] = "警告",
        ["Logs_LevelError"] = "错误",

        // Child Session
        ["Child_Title"] = "Windows 子会话",
        ["Child_CheckEnv"] = "检测环境",
        ["Child_RepairEnv"] = "一键修复",
        ["Child_EnvCardTitle"] = "环境检测",
        ["Child_Label64Bit"] = "Windows 64位系统:",
        ["Child_LabelSystemVersion"] = "Windows 版本:",
        ["Child_LabelWts"] = "子会话功能 (WTS):",
        ["Child_LabelRdpHardwareGpu"] = "远程桌面硬件 GPU:",
        ["Child_LabelTermService"] = "远程桌面服务 (TermService):",
        ["Child_LabelScheduleService"] = "任务计划服务 (Schedule):",
        ["Child_LabelActiveSession"] = "当前子会话 ID:",
        ["Child_LabelAgentPipe"] = "子会话代理 (命名管道):",
        ["Child_RdpCardTitle"] = "RDP 会话控制",
        ["Child_ShowFpsOption"] = "在预览标题栏显示帧率",
        ["Child_DirectViewOption"] = "直连画面：在子会话内捕获画面，以完整帧率显示预览",
        ["Child_LabelConnectionState"] = "连接状态:",
        ["Child_LabelResolution"] = "桌面分辨率:",        ["Child_LabelFrameRate"] = "帧率:",        ["Child_FrameRateHint"] = "下次登录子会话时生效。帧率越高，占用的 GPU 和 CPU 越多。",        ["Child_FrameRateSet"] = "子会话帧率已设为 {0} FPS，下次登录子会话时生效。",        ["Child_FrameRateSetSignOut"] = "子会话帧率已设为 {0} FPS。请注销子会话后重新启动以生效。",        ["Child_FrameRateSetLog"] = "子会话帧率已设为 {0} FPS。",        ["Child_FrameRateFailed"] = "修改子会话帧率失败：{0}",        ["Child_VideoEncodingSetLog"] = "已为子会话启用 GPU 视频编码与高画质（{0}），下次登录子会话时生效。",        ["Child_VideoEncodingFailed"] = "为子会话启用 GPU 视频编码失败：{0}",
        ["Child_ConnectBtn"] = "连接子会话",
        ["Child_DisconnectBtn"] = "断开连接",
        ["Child_LogoffOtherSessionsBtn"] = "关闭其他子会话",
        ["Child_NoOtherSessions"] = "当前没有其他可关闭的用户会话。",
        ["Child_LogoffOtherConfirmTitle"] = "确认关闭其他子会话",
        ["Child_LogoffOtherConfirmMsg"] = "检测到以下 {0} 个属于当前用户的其他会话（不含主桌面与系统服务）：\n\n{1}\n\n确认注销这些会话吗？正在其中运行的脚本或程序将被关闭。",
        ["Child_LogoffOtherConfirmBtn"] = "确认注销",
        ["Child_UuLogonMessage"] = "UU 远程和 MuMu 模拟器正在运行。即使已禁用 UU 自启动，登录新子会话也可能关闭 MuMu。如需保留模拟器，请取消本次登录，下次先登录子会话再启动模拟器。管家不会关闭 UU 远程。\n\n仍要登录吗？",
        ["Child_UuLogonSkipped"] = "检测到 UU 远程正在运行，为避免关闭 MuMu 模拟器，已跳过本次子会话登录。",
        ["Child_MuMuWarnTitle"] = "MuMu 模拟器正在运行",
        ["Child_MuMuWarnMessage"] = "检测到 MuMu 模拟器正在运行。Windows 子会话启动几秒后，MuMu 会自行关闭正在运行的模拟器，其中运行的脚本（如 MAA、ALAS）也会中断。\n\n如需保留，可先启动子会话再打开 MuMu，或把这些项目改为「主桌面」模式。\n\n仍要启动子会话吗？",
        ["Child_MuMuWarnContinueBtn"] = "仍然启动",
        ["Child_MuMuWarnToast"] = "检测到 MuMu 模拟器正在运行，自动运行启动子会话时它可能会被关闭。",
        ["Child_MuMuWarnAutoLog"] = "检测到 MuMu 模拟器正在运行，自动运行启动子会话时 MuMu 可能会关闭该模拟器。",
        ["Child_LogoffOtherSuccess"] = "已请求注销 {0} 个会话：{1}。",
        ["Child_LogoffOtherPartial"] = "已请求注销 {0} 个会话，{1} 个失败，请查看日志。",
        ["Child_ShowPreviewBtn"] = "显示预览",
        ["Child_PreviewWindowTitle"] = "OK脚本管家 — Windows 子会话预览",
        ["Child_PreviewTitleShort"] = "子会话",
        ["Child_PreviewDisplayGpu"] = "桌面 {0}",
        ["Child_PreviewGameGpu"] = "游戏 {0}",
        ["Child_PreviewFullScreen"] = "全屏",
        ["Child_PreviewSwitchWindow"] = "切换窗口",
        ["Child_PreviewSwitchWindowTip"] = "在子会话中打开窗口切换器（Alt+Tab 只作用于你自己的桌面），点击窗口即可切换",
        ["Child_PreviewStart"] = "开始",
        ["Child_PreviewStartTip"] = "在子会话中按下 Win 键，打开子会话的开始菜单",
        ["Child_PreviewGameMouse"] = "游戏鼠标",
        ["Child_PreviewGameMouseOn"] = "游戏鼠标 · 按住 Alt 释放鼠标",
        ["Child_PreviewGameMouseOnTip"] = "游戏鼠标已开启：子会话画面处于焦点时，鼠标移动会像真实鼠标一样发送到子会话，游戏可以转动视角，游戏隐藏鼠标时鼠标会被锁定在此窗口内，游戏菜单中照常使用。按住 Alt 可临时释放鼠标。点击关闭。",
        ["Child_PreviewGameMouseOffTip"] = "开启游戏鼠标：让鼠标移动能在子会话中转动游戏视角。游戏隐藏鼠标时鼠标会被锁定在此窗口内，按住 Alt 可临时释放。",
        ["Child_PreviewReadOnly"] = "只读",
        ["Child_PreviewReadOnlyOnTip"] = "只读模式已开启：鼠标移动、点击与键盘输入不会发送到子会话。点击关闭。",
        ["Child_PreviewReadOnlyOffTip"] = "开启只读模式：仅观看子会话画面，不向子会话发送鼠标移动、点击或键盘输入。",
        ["Child_PreviewDirectViewTip"] = "直连画面：在子会话内捕获画面并按子会话的完整帧率显示，替代远程桌面画面。输入仍经由远程桌面。",
        ["Child_RdpServiceRestartWaiting"] = "远程桌面服务意外停止。Windows 重启该服务后（约 1 分钟）将自动重新连接子会话…",
        ["Child_RdpServiceRestartTimeout"] = "Windows 未在 3 分钟内重启远程桌面服务。",
        ["Child_RdpServiceReconnected"] = "远程桌面服务重启后，已重新连接子会话。",
        ["Child_RdpServiceReconnectFailed"] = "远程桌面服务停止后未能重新连接子会话：{0}",
        ["Child_PreviewMuteTip"] = "子会话声音已开启，点击静音（此窗口隐藏或不在前台时始终静音）",
        ["Child_PreviewUnmuteTip"] = "子会话已静音，点击开启声音（此窗口隐藏或不在前台时仍保持静音）",
        ["Child_PreviewPinTip"] = "置顶预览窗口（始终显示在最前）",
        ["Child_PreviewUnpinTip"] = "取消窗口置顶",
        ["Child_PreviewMiniTip"] = "切换到置顶迷你小窗",
        ["Child_PreviewExitMiniTip"] = "恢复正常预览窗口",
        ["Child_QuickStart"] = "启动",
        ["Child_QuickStartTip"] = "启动子会话并打开画面",
        ["Child_QuickView"] = "查看",
        ["Child_QuickHide"] = "隐藏",
        ["Child_QuickViewTip"] = "显示或隐藏子会话画面",
        ["Child_QuickClose"] = "关闭",
        ["Child_QuickCloseTip"] = "关闭子会话",
        ["Child_PreviewExitFullScreen"] = "退出全屏",
        ["Child_HidePreviewBtn"] = "隐藏预览",
        ["Child_NotChecked"] = "未检测",
        ["Child_InitialStatus"] = "请点击“检测环境”查看子会话就绪状态。",
        ["Child_EnvReady"] = "环境检测通过，可以连接 Windows 子会话。",
        ["Child_EnvNotReady"] = "环境未就绪，请前往「子会话 -> 一键修复」进行修复。",
        ["Child_EnvNotReadyToRun"] = "Windows 子会话环境未就绪，请先前往「子会话 -> 一键修复」。",
        ["Child_RepairPromptTitle"] = "子会话环境需要修复",
        ["Child_RepairPromptMessage"] = "子会话运行失败，当前环境尚未就绪，需要执行「子会话 -> 一键修复」：\n\n{0}\n\n是否立即执行一键修复？",
        ["Child_RepairNowBtn"] = "立即一键修复",
        ["Child_RestartPromptTitle"] = "建议重启电脑",
        ["Child_RestartPromptMessage"] = "子会话一键修复已完成：\n{0}\n\n部分系统策略与远程桌面服务设置需要重启电脑后才能完全生效。是否立即重启电脑？",
        ["Child_RestartNowBtn"] = "立即重启电脑",
        ["Child_RestartFailed"] = "触发系统重启失败: {0}",
        ["Child_SessionIdFmt"] = "会话 #{0}",
        ["Child_Res1080p"] = "1920 x 1080（推荐）",
        ["Child_Res720p"] = "1280 x 720（标清）",
        ["Child_Res720pWarning"] = "大多数游戏无法在 1280 x 720 分辨率下运行，请确认后再选择。",
        ["Child_Res1440p"] = "2560 x 1440（2K）",
        ["Child_ResMatchPrimary"] = "跟随主显示器",
        ["Child_SystemUnsupportedShort"] = "系统不支持",
        ["Child_UnsupportedAlertTitle"] = "当前系统不支持子会话",
        ["Child_UnsupportedAlertMessage"] = "您当前的系统（{0}）不支持 Windows 子会话功能。子会话需要 64 位 Windows 10/11。",
        ["Child_DiagSystemUnsupported"] = "当前系统（{0}）不支持 Windows 子会话功能，需要 64 位 Windows 10/11。",
        ["Child_DiagHomeEdition"] = "{0} 为家庭版。家庭版不能作为远程桌面主机供其他电脑连接，但本机子会话通常仍可使用；如果连接失败，请留意显示的错误码。",
        ["Child_DiagTermServiceDllReplaced"] = "远程桌面服务没有使用 Windows 自带的 termsrv.dll，而是“{0}”，通常是 RDP Wrapper 等补丁留下的。存在该补丁时子会话无法连接：请卸载该补丁，或将 HKLM\\SYSTEM\\CurrentControlSet\\Services\\TermService\\Parameters\\ServiceDll 改回 %SystemRoot%\\System32\\termsrv.dll，然后重启电脑。",
        ["Child_ConnectSocketFailed"] = "子会话无法连接到 Windows 远程桌面服务（错误码 516），这不是密码问题。请确认“远程桌面服务”（TermService）正在运行，且没有被 RDP Wrapper 等工具修改，然后执行一键修复并重启电脑。如果仍然失败，请导出日志发给我们。",
        ["Child_CredCaptionMicrosoft"] = "OK-Manager — Microsoft 账户登录",
        ["Child_CredMessageMicrosoft"] = "请输入您的 Microsoft 账户密码（非 Windows Hello PIN 码）以登录本地子会话。如果无法登录，请在「Windows 设置 → 账户 → 登录选项」中关闭「仅允许对此设备上的 Microsoft 账户使用 Windows Hello 登录」，然后注销并使用 Microsoft 账户密码重新登录一次。",
        ["Child_CredCaptionAzureAd"] = "OK-Manager — 工作或学校账户登录",
        ["Child_CredMessageAzureAd"] = "请输入您的工作或学校账户密码（非 Windows Hello PIN 码）以登录本地子会话。",
        ["Child_CredCaptionLocal"] = "OK-Manager — 本地账户登录",
        ["Child_CredMessageLocal"] = "请输入您的本地 Windows 账户密码（非 Windows Hello PIN 码）以登录本地子会话。",
        ["Child_BlankPasswordBlocked"] = "子会话无法登录：Windows 账户没有密码，且未允许无密码登录。",
        ["Child_BlankPasswordPromptTitle"] = "账户未设置密码",
        ["Child_BlankPasswordPromptMessage"] = "您的 Windows 账户没有设置密码，而 Windows 默认禁止无密码账户通过远程桌面登录，子会话正是使用这种方式登录的。\n\n推荐：设置密码（设置 > 账户 > 登录选项 > 密码）后重新连接。\n\n也可以由 OK-Manager 关闭 Windows 策略“帐户: 使用空密码的本地帐户只允许进行控制台登录”。警告：这会降低安全性，局域网中的其他设备可能无需密码即可登录本机的无密码账户（例如通过文件共享）。之后可随时在“子会话”页面重新开启该策略。\n\n是否允许无密码登录并立即连接？",
        ["Child_BlankPasswordAllowBtn"] = "允许并连接",
        ["Child_BlankPasswordAllowedLog"] = "已按用户要求关闭 Windows 策略“使用空密码的本地帐户只允许进行控制台登录”（LimitBlankPasswordUse = 0）。",
        ["Child_BlankPasswordRestoredLog"] = "已重新开启 Windows 策略“使用空密码的本地帐户只允许进行控制台登录”（LimitBlankPasswordUse = 1）。",
        ["Child_BlankPasswordPolicyFailed"] = "修改空密码登录策略失败：{0}",
        ["Child_BlankPasswordAllowedNotice"] = "本机当前允许无密码账户远程登录（无密码使用子会话所需）。这会降低安全性；设置密码或不再使用子会话后，请重新禁止。",
        ["Child_BlankPasswordRestoreBtn"] = "重新禁止无密码远程登录",

        // Emulator
        ["Emulator_Title"] = "模拟器管理",
        ["Emulator_ScanRefresh"] = "扫描刷新",
        ["Emulator_InstancesTitle"] = "模拟器实例",
        ["Emulator_EmptyHint"] = "未检测到模拟器实例。安装 MuMu 模拟器或雷电模拟器后点击右上角「扫描刷新」。",
        ["Emulator_AutoHideWindow"] = "启动模拟器后自动隐藏窗口",
        ["Emulator_AutoHideWindowDesc"] = "目前支持 MuMu 模拟器 12。启用后，由 OK-Manager 启动的模拟器会自动隐藏窗口到后台，不影响 ADB 截图与脚本运行。",
        ["Emulator_ResolutionPrefix"] = "分辨率: ",
        ["Emulator_StatusOnline"] = "运行中",
        ["Emulator_StatusStarting"] = "启动中...",
        ["Emulator_StatusStartingShort"] = "启动中",
        ["Emulator_StatusStopping"] = "停止中...",
        ["Emulator_StatusStoppingShort"] = "停止中",
        ["Emulator_StatusOffline"] = "已停止",
        ["Emulator_StatusError"] = "异常",
        ["Emulator_InitialStatus"] = "点击「扫描刷新」自动识别本机模拟器实例。",
        ["Emulator_Scanning"] = "正在扫描本机模拟器实例...",
        ["Emulator_NoneDetected"] = "未检测到模拟器实例（支持 MuMu、雷电模拟器）。",
        ["Emulator_DetectedCount"] = "共识别 {0} 个实例（{1} 个运行中）。",
        ["Emulator_ScanFailed"] = "扫描模拟器实例失败: {0}",
        ["Emulator_StartingInstance"] = "正在启动 {0} 实例 #{1}（{2}）...",
        ["Emulator_StartedInstance"] = "{0} 实例 #{1}（{2}）已启动。",
        ["Emulator_StartFailed"] = "启动 {0} 实例 #{1} 失败: {2}",
        ["Emulator_StoppingInstance"] = "正在停止 {0} 实例 #{1}（{2}）...",
        ["Emulator_StoppedInstance"] = "{0} 实例 #{1}（{2}）已停止。",
        ["Emulator_StopFailed"] = "停止 {0} 实例 #{1} 失败: {2}",

        // Settings
        ["Settings_Title"] = "设置",
        ["Settings_Subtitle"] = "全局设置，适用于所有项目",
        ["Settings_LanguageTitle"] = "界面语言",
        ["Settings_LanguageSubtitle"] = "切换应用显示语言（立即生效）",
        ["Settings_LangSystem"] = "跟随系统",
        ["Settings_UpdateTitle"] = "OK脚本管家 更新",
        ["Settings_CheckUpdate"] = "检查更新",
        ["Settings_UpdateAndRestart"] = "更新并重启",
        ["Settings_ViewReleasePage"] = "查看发布页",
        ["Settings_LogonTasksTitle"] = "子会话中不启动",
        ["Settings_LogonTasksDesc"] = "连接子会话会再次触发登录计划任务，可能使 Clash Verge 等程序的窗口弹到前台。勾选的任务会在连接时临时禁用（最多 3 分钟），随后自动恢复。",
        ["Settings_LogonTasksEmpty"] = "未找到当前账户的登录计划任务。",
        ["Settings_LogonTasksFailed"] = "读取登录计划任务失败: {0}",
        ["Settings_AutoStartTitle"] = "登录 Windows 时启动管家",
        ["Settings_AutoStartDesc"] = "仅在主会话中自动打开管家。队列按上方选择的方式运行。",
        ["Settings_AutoStartSyncFailed"] = "更新开机自启动设置失败: {0}",
        ["Settings_AutoCheckUpdate"] = "启动时自动检查更新",
        ["Settings_RunReportTitle"] = "运行报告",
        ["Settings_RunReportDesc"] = "运行时定时截取程序窗口（无界面时跳过）与游戏窗口，结束后生成报告，重点标出画面卡住、日志停滞与报错。在项目卡片上点「运行报告」查看。",
        ["Settings_ScreenshotInterval"] = "截图间隔",
        ["Settings_StuckThreshold"] = "多久无变化算卡住",
        ["Settings_DailyResetTitle"] = "每日刷新时间",
        ["Settings_DailyResetDesc"] = "按本机时间为运行报告分组，并作为项目的默认刷新时间。可在项目卡片的「更多」中单独设置。",
        ["Settings_GameGpuTitle"] = "游戏显卡",
        ["Settings_GameGpuDesc"] = "一键设置所有已支持游戏的 Windows 图形首选项（设置 → 系统 → 屏幕 → 显示卡）。主桌面和子会话都生效，无论游戏由哪个启动器启动，下次启动游戏时生效。「让 Windows 决定」会让每个桌面的游戏使用驱动该桌面屏幕的显卡，避免画面在显卡之间复制。在应用启动和修改此选项时检查；Windows 已有该游戏的设置，或当时游戏正在运行，即可识别。",
        ["Settings_GameGpuUnchanged"] = "不修改",
        ["Settings_GameGpuAuto"] = "让 Windows 决定",
        ["Settings_GameGpuHigh"] = "高性能",
        ["Settings_GameGpuPower"] = "节能",
        ["Settings_GameGpuGames"] = "已应用于：{0}",
        ["Settings_GameGpuNoGames"] = "尚未找到已支持的游戏。启动游戏后，重新打开本程序或再次选择此选项即可。",
        ["Settings_GameGpuApplied"] = "已设置游戏显卡：{0}（{1}），下次启动游戏时生效。",
        ["Settings_GameGpuFailed"] = "设置游戏显卡失败：{0}",
        ["Settings_GameGpuConfirmTitle"] = "修改游戏显卡？",
        ["Settings_GameGpuConfirmMessage"] = "所有已支持的游戏都将在 Windows 图形设置中设为「{0}」，在主桌面玩游戏时同样生效，下次启动游戏时生效。之后改回「不修改」不会撤销此设置，可在 设置 → 系统 → 屏幕 → 显示卡 中单独改回。",
        ["Settings_GameGpuConfirmBtn"] = "修改",
        ["Settings_ThemeTitle"] = "界面主题",
        ["Settings_ThemeSubtitle"] = "切换深色、浅色或跟随系统",
        ["Settings_ThemeSystem"] = "跟随系统",
        ["Settings_ThemeDark"] = "深色",
        ["Settings_ThemeLight"] = "浅色",
        ["Settings_Proxy"] = "更新代理",
        ["Settings_ProxyHint"] = "用于管家和项目的更新检查与下载。输入 HTTP 或 HTTPS 代理地址，保存后生效。关闭后沿用系统设置。",
        ["Settings_ProxyInvalid"] = "请输入有效的代理地址，如 127.0.0.1:7897。",
        ["Settings_ProxySaved"] = "更新代理设置已保存。",
        ["Settings_CdkTitle"] = "Mirror酱 CDK",
        ["Settings_CdkDesc"] = "通过 Mirror酱 下载与更新项目时使用。同一个 CDK 适用于所有项目，仅保存在本机。",
        ["Settings_CurrentVersion"] = "当前版本 v{0}",
        ["Settings_CdkSet"] = "已设置 CDK。",
        ["Settings_CdkNotSet"] = "尚未设置 CDK。",
        ["Settings_CdkSaved"] = "CDK 已保存。",
        ["Settings_CdkCleared"] = "CDK 已清除。",
        ["Settings_CdkValidating"] = "正在验证 CDK...",
        ["Cdk_InvalidAlertTitle"] = "Mirror酱 CDK 无效",
        ["Settings_NewVersionFmt"] = "新版本 {0}",
        ["Settings_EveryNSeconds"] = "每 {0} 秒",
        ["Settings_NMinutes"] = "{0} 分钟",
        ["Settings_CheckingUpdate"] = "正在检查更新...",
        ["Settings_UpToDate"] = "已是最新版本。",
        ["Settings_NoUpdatePackage"] = "该版本没有更新包，请前往发布页下载完整安装包。",
        ["Settings_UpdateFoundFmt"] = "发现新版本 {0}（{1}更新包 {2}）。",
        ["Settings_UpdateFoundUpToFmt"] = "发现新版本 {0}（{1}只下载有变化的文件，最多 {2}）。",
        ["Settings_UpdateFoundSourceFmt"] = "发现新版本 {0}（{1}）。",
        ["Settings_UpdateFoundNoSizeFmt"] = "发现新版本 {0}。",
        ["Settings_CheckUpdateFailed"] = "检查更新失败: {0}",
        ["Settings_ConfirmUpdateTitle"] = "更新 OK脚本管家",
        ["Settings_ConfirmUpdateBusy"] = "更新到 {0} 后 OK脚本管家 会自动重启，正在运行的项目和队列将被停止。是否继续？",
        ["Settings_ConfirmUpdateIdle"] = "更新到 {0} 后 OK脚本管家 会自动重启。是否继续？",
        ["Settings_ReplacingFiles"] = "正在替换文件...",
        ["Settings_UpdateRestarting"] = "更新完成，正在重启...",
        ["Settings_UpdateFailed"] = "更新失败: {0}",
        ["Settings_NoReleaseNotes"] = "（此版本没有更新说明）",

        // Install Dialog & Main Runtime
        ["Install_TitleFmt"] = "安装 {0}",
        ["Install_FetchingVersion"] = "正在获取版本信息...",
        ["Install_Failed"] = "安装失败",
        ["Install_Cancelling"] = "正在取消...",
        ["Install_GitHubSlow"] = "按当前速度，从 GitHub 下载还需超过 1 小时。要换个下载方式吗？",
        ["Install_GitHubFailed"] = "GitHub 下载失败。要尝试其他下载方式吗？",
        ["Install_SwitchHint"] = "在浏览器中打开其他下载来源后，将停止当前下载。",
        ["Install_BuyCdk"] = "购买 Mirror酱 CDK",
        ["Install_OpenMirror"] = "打开 Mirror酱",
        ["Install_KeepDownloading"] = "继续从 GitHub 下载",
        ["Main_StateReadFailed"] = "无法读取 state.json，原文件未改动。请关闭占用文件的程序，检查读取权限和 JSON 格式后重新启动管家。",
        ["Main_StartedLog"] = "{0} {1} 已启动（{2}），已添加 {3} 个项目。",
        ["Main_DetectedAppOne"] = "自动检测到已安装项目「{0}」。",
        ["Main_DetectedAppMany"] = "自动检测到 {0} 个已安装项目。",
        ["Main_UpdatedFromTo"] = "{0} 已从 v{1} 更新到 v{2}。",
        ["Main_ProjectAdded"] = "已添加项目「{0}」。",
        ["Main_AppUpdateFound"] = "发现 {0} 新版本 {1}，可在「关于」中更新。",
        ["Main_CheckingLatest"] = "正在检查最新版本...",
        ["Main_CheckingProjectUpdate"] = "正在检查「{0}」更新...",
        ["Main_NewVersionDetail"] = "发现新版本: {0}（{1}）",
        ["Main_UpToDateVersion"] = "已是最新版本（{0}）",
        ["Main_CheckUpdateFailedStatus"] = "{0}: 检查更新失败。",
        ["Main_InstallingProject"] = "正在安装「{0}」...",
        ["Main_UpdatingTo"] = "正在更新到 {0}...",
        ["Main_InstallingDeps"] = "正在安装依赖...",
        ["Main_IncrementalUpdatingTo"] = "正在增量更新到 {0}...",
        ["Main_PreparingDownload"] = "准备下载 {0}...",
        ["Main_InstalledVersion"] = "已安装 {0}",
        ["Main_ProjectReady"] = "「{0}」已就绪（{1}）。",
        ["Main_InstallCancelled"] = "已取消安装。",
        ["Main_InstallCancelledStatus"] = "{0}: 已取消安装。",
        ["Git_PreviousCommit"] = "当前 Git 提交与更新前一致（{0}）。",
        ["Git_InstallStalled"] = "更新进程连续 {0} 分钟没有读写或计算进展，已停止。",
        ["Git_InstallTimeout"] = "队列前自动安装已达到本项目的 {0} 分钟时限，已停止。",
        ["Git_InstallExitUnconfirmed"] = "未能确认更新进程已退出。请先核对进程和本地仓库。",
        ["Git_RecoveryUnconfirmed"] = "未能确认 Git 已恢复。请核对当前分支和提交后再运行。",
        ["Git_CheckDependencies"] = "虚拟环境可能已变化，请检查依赖后再运行。",
        ["Git_RepairPending"] = "上次更新未完成",
        ["Git_RepairButton"] = "修复",
        ["Git_RepairTip"] = "核对当前版本，补齐上次未完成的子模块或依赖。",
        ["Git_RepairBusy"] = "该 Git 目录正在使用，请等项目结束后再修复。",
        ["Git_RepairInputs"] = "安装配置或依赖文件已更改，请先核对本地改动。",
        ["Git_RepairModules"] = "有子模块尚未就绪，请检查其配置、版本与本地改动。",
        ["Git_RepairChecking"] = "正在检查上次未完成的更新",
        ["Git_RepairNotSaved"] = "未能保存更新中断记录。请检查配置文件是否可写。",
        ["Git_CheckoutChanged"] = "Git 分支、提交或文件状态与预期不符。",
        ["Main_InstallFailedFmt"] = "安装失败: {0}",
        ["Main_InstallFailedStatus"] = "{0}: 安装失败。",
        ["Main_RunningInMode"] = "正在{0}中运行...",
        ["Main_StartedInMode"] = "已启动「{0}」（{1}）。",
        ["Main_ManuallyStopped"] = "执行已取消。",
        ["Main_ErrorFmt"] = "错误: {0}",
        ["Handoff_AlreadyForeground"] = "游戏窗口已在前台。",
        ["Handoff_LeftAlone"] = "保留当前前台窗口，由助手检查游戏是否就绪。",
        ["Handoff_Activated"] = "已将游戏切换到前台。",
        ["Handoff_NotConfirmed"] = "未确认游戏已切换到前台，由助手检查游戏是否就绪。",
        ["Handoff_ClientChanged"] = "原游戏窗口已退出或发生变化，助手未启动。",
        ["Main_ExitedWithCode"] = "已退出（退出码 {0}）。",
        ["Main_StoppingProcessTree"] = "正在结束进程树...",
        ["Main_QueueAllAlreadyDone"] = "队列中的所有项目均已完成，无需重复执行。",
        ["Main_QueueRunningCount"] = "正在执行队列，共 {0} 个项目...",
        ["Main_QueueSkipBusy"] = "队列跳过：项目正忙或已在运行。",
        ["Main_QueueSkipNotInstalled"] = "队列跳过：项目尚未安装。",
        ["Main_QueueSkipNoTarget"] = "队列跳过：未选择运行目标（请先选择桌面会话或模拟器实例）。",
        ["Main_TargetUnselected"] = "未选择",
        ["Main_QueueTaskPart"] = "任务 {0}，",
        ["Main_QueueTaskResizePart"] = "任务 {0}，分辨率 {1}，",
        ["Main_QueueExecutingItem"] = "队列执行中（{0}{1}{2}）...",
        ["Main_QueueStatusExecuting"] = "正在执行「{0}」（{1}{2}{3}）...",
        ["Main_QueueStartingEmulator"] = "队列执行中（{0}正在启动模拟器 {1}...）",
        ["Main_QueueStatusStartingEmulator"] = "正在启动模拟器 {0}（用于「{1}」）...",
        ["Main_QueueStoppingEmulator"] = "队列执行中（{0}正在关闭模拟器 {1}...）",
        ["Main_ExitCodeFmt"] = "退出码 {0}",
        ["Main_ExecFailedFmt"] = "执行失败（{0}，退出码 {1}）。",
        ["Main_Stopped"] = "已停止。",
        ["Main_CompletedAllTargets"] = "已完成全部 {0} 个运行目标。",
        ["Main_CompletedExit0"] = "已完成（退出码 0）。",
        ["Main_ExecFailed"] = "执行失败。",
        ["Main_QueueTimeoutMsg"] = "运行超过 {0} 分钟，已终止并跳过。",
        ["Main_QueueStopped"] = "队列已停止。",
        ["Main_QueueFilteredTarget"] = "按本次命令行条件跳过 {0}。",
        ["Main_ProjectList"] = "本次指定 {0} 个项目",
        ["Main_ProjectListMissing"] = "项目「{0}」未添加或已移除，本次未启动。",
        ["Main_ProjectCardMissing"] = "「{0}」未启动，未加载项目卡片。请检查项目清单。",
        ["Main_ProjectCardDuplicate"] = "「{0}」未启动，同一 ID 有多张卡片。请检查重复项。",
        ["Main_ProjectGameDay"] = "未继续启动助手，请核对游戏日 {0} 和刷新时间 {1}。",
        ["Main_ProjectListInvalid"] = "「{0}」未运行，请核对主桌面、每日任务、安装目录和唯一启用的账号。",
        ["Main_QueueFilteredCount"] = "本次按条件跳过 {0} 个目标。",
        ["Reports_Incomplete"] = "未结束",
        ["Reports_CheckpointSummary"] = "已保存 {0} 个目标的记录，尚无整轮结果。",
        ["Main_QueueAllDone"] = "队列已全部执行完成。",
        ["Main_QueuePartialFailed"] = "队列执行完成，部分项目失败。",
        ["Main_QueueStopping"] = "正在停止当前队列任务...",
        ["Main_ChildRepairing"] = "正在修复子会话环境...",
        ["Main_ChildRepairDone"] = "子会话环境修复完成。",
        ["Main_ChildConnecting"] = "正在连接本地回环 RDP 子会话并启动代理...",
        ["Main_ChildConnected"] = "子会话已连接，运行代理已就绪。",
        ["HY_Binding"] = "请核对绝区零国服启动器与页面校准。",
        ["HY_Version"] = "米哈游启动器已变更，请核对官方版本。",
        ["HY_Window"] = "等待已绑定的米哈游启动器窗口",
        ["HY_Size"] = "等待已校准的窗口尺寸和缩放",
        ["HY_Selected"] = "请在米哈游启动器中选择绝区零国服",
        ["HY_Start"] = "未确认绝区零页面和唯一的「开始游戏」按钮",
        ["HY_Dx12"] = "未能确认 DX12 选项保持未勾选，已保留原设置",
        ["HY_Changed"] = "启动器或桌面输入已变化，未点击。",
        ["HY_Idle"] = "等待启动器就绪和桌面空闲",
        ["HY_Visible"] = "等待米哈游启动器在前台完整显示",
        ["HY_Client"] = "等待米哈游启动器打开绝区零",
        ["HY_Capture"] = "无法读取启动器画面，未点击。",
        ["HY_Stale"] = "启动器复核超时，未点击。",
        ["AP_MultipleFmt"] = "蓝色星原同一安装目录登记了 {0} 和 {1} 两个版本，未切换启动器。",
        ["AP_Registration"] = "蓝色星原旧启动器已移除，未找到同一安装目录的官方版本登记。",
        ["AP_Conflict"] = "蓝色星原启动器的目录、版本或在用进程与安装登记不一致，请核对绑定。",
        ["AP_Signature"] = "蓝色星原启动器的签名、文件版本或路径未通过验证。",
        ["AP_ResolvedFmt"] = "蓝色星原本次使用已验签的官方启动器 {0}，保留原绑定。",
        ["AP_Shell"] = "等待蓝色星原启动器显示可用控件",
        ["AP_Retiring"] = "蓝色星原旧启动器未拉起游戏，尝试正常退出启动器。",
        ["AP_Reopened"] = "蓝色星原旧启动器组已全部退出，已重新打开官方启动器一次。",
        ["AP_Retained"] = "无法确认蓝色星原启动器、更新或桌面状态，已停止本次恢复。",
        ["AP_TimeoutFmt"] = "蓝色星原启动超时。{0}{1}",
        ["AP_Calling"] = "启动调用尚未返回，请先检查启动器。",
        ["AP_Returned"] = "启动调用已返回，未观察到游戏进程。",
        ["AP_Running"] = "已观察到游戏进程，窗口尚未就绪。",
        ["AP_Window"] = "已观察到游戏窗口，尚未连续确认。",
        ["AP_Missing"] = "曾观察到游戏进程，最后未见，退出待核。",
        ["AP_Exited"] = "原游戏进程已退出，未确认稳定窗口。",
        ["AP_Covered"] = "调用前启动控件中心被其他窗口遮挡。",
        ["HY_NoControls"] = "米哈游启动器缺少可用控件，游戏页未确认",
        ["HY_Page"] = "等待米哈游启动器确认目标游戏页",
        ["HY_PagePending"] = "米哈游启动器尚未返回打开或选页结果",
        ["HY_StartPending"] = "开始游戏请求尚未返回",
        ["HY_UpdatePending"] = "更新请求尚未返回",
        ["HY_ProcessOnly"] = "已检测到游戏进程，尚未发现匹配窗口",
        ["HY_WindowOnly"] = "游戏窗口尚未稳定",
        ["HY_HostTimeoutFmt"] = "米哈游启动超时，已跳过此项（{0}）。",
        ["HY_TimeoutFmt"] = "绝区零启动超时，已跳过此项（{0}）。",
        ["NTE_Client"] = "已点击「开始游戏」，但未等到异环游戏窗口。",
        ["NTE_Changed"] = "未能确认异环启动器按钮可安全点击。",
        ["NTE_UpdateSent"] = "已点击「开始更新」，尚未确认异环可以启动。请核对更新进度。",
        ["NTE_Version"] = "异环启动器文件指纹不符，请核对官方版本并更新绑定。",
        ["NTE_TimeoutFmt"] = "{0}本次启动超时，已跳过此项。",
        ["SP_TimeoutFmt"] = "白银之城启动超时，已跳过此项。{0}{1}",
        ["SP_Inspecting"] = "启动器检查未返回，尚未点击「开始游戏」。",
        ["SP_Button"] = "尚未确认可用的「开始游戏」按钮，未点击。",
        ["SP_Waiting"] = "启动器显示「等待中」，未点击「开始游戏」。请先核对游戏和更新状态，空闲时退出启动器再重试。",
        ["SP_Closing"] = "上次的白银之城启动器仍在退出，未重新启动或点击。",
        ["SP_Retiring"] = "白银之城旧启动器持续等待，已请求正常退出，正在核实。",
        ["SP_Reopened"] = "已确认白银之城旧进程退出，已从官方入口重新打开一次。",
        ["SP_Retained"] = "未确认白银之城旧启动器空闲或签名一致，保留原窗口。",
        ["SP_Changed"] = "白银之城恢复时窗口、进程或输入已变化，未继续操作。",
        ["SP_CloseRequested"] = "已请求退出本次打开的白银之城启动器，尚未确认退出。",
        ["SP_Kept"] = "未请求退出白银之城启动器。",
        ["SP_Dialog"] = "未点击「开始游戏」，正在等待启动器对话框关闭。",
        ["SP_Update"] = "未点击「开始游戏」，正在等待官方更新完成。",
        ["SP_Existing"] = "本次未点击「开始游戏」，已有客户端尚未通过窗口复核。",
        ["SP_Verifying"] = "「开始游戏」点击前复核未完成，未点击。",
        ["SP_Idle"] = "桌面尚未连续空闲 4.2 秒，未点击「开始游戏」。",
        ["SP_Pressing"] = "「开始游戏」点击过程中断，结果未确认。请先检查客户端。",
        ["SP_Client"] = "已点击一次「开始游戏」，尚未确认游戏窗口就绪。",
        ["SP_OtherWindow"] = "超时时前台与观察到的启动器窗口不同。",
        ["WG_DailyOnly"] = "NIKKE 国服仅支持整套每日任务。参数不受支持，本次未启动。",
        ["WG_Binding"] = "请核对国服 WeGame 专页入口和启动按钮配置。",
        ["WG_Version"] = "WeGame 文件已变更，请核对官方版本。",
        ["WG_Ocr"] = "请核对同版本管理器代理和 Windows 简体中文光学字符识别组件。",
        ["WG_Window"] = "等待国服 WeGame 专页窗口",
        ["WG_Size"] = "等待 WeGame 恢复已验证的尺寸和缩放",
        ["WG_Selected"] = "等待胜利女神国服首页和 QQ 渠道标识",
        ["WG_Controls"] = "WeGame 按钮层级或位置与已核页面不符。",
        ["WG_Attention"] = "未确认唯一启动按钮，或 WeGame 显示登录、更新等提示。",
        ["WG_Stale"] = "WeGame 控件复核超时，未点击。",
        ["WG_UpdateCheck"] = "正在核对 WeGame 更新按钮和下载大小",
        ["WG_Updating"] = "WeGame 正在更新，等待原专页恢复启动",
        ["WG_UpdateSent"] = "已请求 WeGame 更新，请核对进度",
        ["WG_ResourceRestart"] = "已核实资源更新和原客户端退出，等待 WeGame",
        ["WG_ResourceReady"] = "客户端资源检查完成，等待助手启动",
        ["WG_ResourceInput"] = "桌面输入尚未释放，请等资源检查结束后重试。",
        ["WG_ResourceStop"] = "未能核实资源进度或客户端，未启动助手",
        ["WG_Start"] = "等待 WeGame 显示可用的「启动」按钮",
        ["WG_Changed"] = "WeGame 窗口、页面或桌面输入已变化，未点击。",
        ["WG_Idle"] = "等待 WeGame 窗口可用和桌面空闲",
        ["WG_Visible"] = "等待 WeGame 前台显示且无遮挡",
        ["WG_Client"] = "等待确认 WeGame 启动的国服客户端",
        ["WG_Background"] = "游戏已启动，但不在前台，尚未交给助手",
        ["WG_Capture"] = "无法读取 WeGame 窗口，未点击。",
        ["WG_TimeoutFmt"] = "WeGame 超时，已跳过此项（{0}）。",
        ["EF_Binding"] = "请核对终末地的官方启动器和页面配置。",
        ["EF_Version"] = "终末地启动器已变更，请核对官方版本。",
        ["EF_Window"] = "等待终末地启动器主窗口",
        ["EF_Size"] = "等待终末地启动器恢复已验证的尺寸和缩放",
        ["EF_Selected"] = "等待选中终末地并显示游戏标题",
        ["EF_Start"] = "等待终末地唯一可用的开始游戏按钮",
        ["EF_Changed"] = "终末地窗口或桌面输入已变化，未点击。",
        ["EF_Idle"] = "等待终末地启动器可用和桌面空闲",
        ["EF_Hung"] = "终末地启动器暂时无响应",
        ["EF_Reopened"] = "原启动器已退出，已重新打开终末地官方启动器。",
        ["EF_Recovered"] = "已确认终末地游戏窗口就绪。",
        ["EF_Visible"] = "等待终末地启动器前台显示且无遮挡",
        ["EF_Client"] = "等待官方启动器打开终末地",
        ["EF_Capture"] = "无法读取终末地启动器画面，未点击。",
        ["EF_TimeoutFmt"] = "终末地超时，已跳过此项（{0}）。",
        ["Main_ChildDisconnectError"] = "子会话断开异常，任务结果不变。",
        ["Main_ChildDisconnectWithFailures"] = "有任务失败，子会话断开异常。",
        ["Main_ChildDisconnectAfterStop"] = "任务已停止，子会话断开异常。",
        ["Main_ChildDisconnected"] = "子会话已断开连接。",

        // Notifications
        ["Nav_Notifications"] = "消息通知",
        ["Notify_Title"] = "消息通知",
        ["Notify_Subtitle"] = "运行结束后把结果推送到手机、邮箱或群聊。",
        ["Notify_WhenTitle"] = "何时通知",
        ["Notify_QueueRuns"] = "队列运行结束后",
        ["Notify_SingleRuns"] = "单个项目运行结束后",
        ["Notify_ProjectStart"] = "每个项目开始运行时",
        ["Notify_ProjectStartTip"] = "队列或项目卡片的「运行」按钮开始运行项目时也推送一条通知（「打开」不推送），不受发送条件限制",
        ["Notify_StartTitle"] = "{0}：{1} · 开始运行",
        ["Notify_StartLine"] = "「{0}」开始运行",
        ["Notify_TriggerLabel"] = "发送条件",
        ["Notify_TriggerAlways"] = "每次都发送",
        ["Notify_TriggerProblems"] = "失败或发现问题时",
        ["Notify_TriggerFailures"] = "仅失败时",
        ["Notify_DetailedReport"] = "发送详细报告",
        ["Notify_DetailedReportDesc"] = "邮件和 Discord 会附带每个项目带截图的 HTML 运行报告；PushPlus 发送 HTML 汇总。",
        ["Notify_ChannelsTitle"] = "通知渠道",
        ["Notify_ChannelsDesc"] = "可添加多个渠道。密钥和密码仅保存在本机。",
        ["Notify_AddChannel"] = "添加",
        ["Notify_NoChannels"] = "还没有通知渠道。选择类型后点击「添加」。",
        ["Notify_Test"] = "发送测试",
        ["Notify_Delete"] = "删除",
        ["Notify_Testing"] = "正在发送…",
        ["Notify_TestOk"] = "测试消息已发送。",
        ["Notify_TestFailed"] = "发送失败：{0}",
        ["Notify_TestTitle"] = "{0} 测试通知",
        ["Notify_TestBody"] = "收到这条消息说明通知渠道配置正确。（{0}）",
        ["Notify_SentLog"] = "已推送通知：{0}",
        ["Notify_SendFailedLog"] = "推送通知失败（{0}）：{1}",
        ["Notify_ShowSecrets"] = "显示密钥",
        ["Notify_FieldName"] = "名称",
        ["Notify_FieldUrl"] = "Webhook 地址",
        ["Notify_FieldSendKey"] = "SendKey",
        ["Notify_FieldToken"] = "Token",
        ["Notify_FieldTopic"] = "群组编码（可选）",
        ["Notify_FieldSecret"] = "加签密钥（可选）",
        ["Notify_FieldDeviceKey"] = "设备 Key",
        ["Notify_FieldBarkServer"] = "服务器（可选）",
        ["Notify_FieldSmtpPreset"] = "邮箱类型",
        ["Notify_FieldSmtpHost"] = "SMTP 服务器",
        ["Notify_FieldSmtpPort"] = "端口",
        ["Notify_FieldSmtpUser"] = "发件邮箱",
        ["Notify_FieldSmtpPassword"] = "授权码 / 密码",
        ["Notify_FieldSmtpTo"] = "收件邮箱（留空则发给自己）",
        ["Notify_FieldMethod"] = "请求方法",
        ["Notify_FieldHeaders"] = "请求头（JSON）",
        ["Notify_FieldTemplate"] = "消息模板",
        ["Notify_SmtpPresetQQ"] = "QQ 邮箱",
        ["Notify_SmtpPreset163"] = "163 邮箱",
        ["Notify_SmtpPresetCustom"] = "其他",
        ["Notify_Type_System"] = "系统通知",
        ["Notify_Type_Smtp"] = "邮件（SMTP）",
        ["Notify_Type_ServerChan"] = "Server酱",
        ["Notify_Type_PushPlus"] = "PushPlus",
        ["Notify_Type_WeCom"] = "企业微信机器人",
        ["Notify_Type_DingTalk"] = "钉钉机器人",
        ["Notify_Type_Feishu"] = "飞书机器人",
        ["Notify_Type_Bark"] = "Bark",
        ["Notify_Type_Discord"] = "Discord",
        ["Notify_Type_CustomWebhook"] = "自定义 Webhook",
        ["Notify_Hint_System"] = "在本机弹出 Windows 通知。",
        ["Notify_Hint_Smtp"] = "QQ/163 邮箱需在邮箱设置中开启 SMTP 服务，并填写生成的授权码（不是登录密码）。",
        ["Notify_Hint_ServerChan"] = "在 sct.ftqq.com 获取 SendKey，也支持 Server酱³（sctp 开头）。",
        ["Notify_Hint_PushPlus"] = "在 pushplus.plus 获取 token。",
        ["Notify_Hint_WeCom"] = "群机器人 Webhook 地址：https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=…",
        ["Notify_Hint_DingTalk"] = "机器人 Webhook 地址。若安全设置选择了「加签」，请填写 SEC 开头的密钥。",
        ["Notify_Hint_Feishu"] = "自定义机器人 Webhook 地址。若开启了签名校验，请填写密钥。",
        ["Notify_Hint_Bark"] = "Bark App 中的设备 Key。服务器留空则使用 https://api.day.app。",
        ["Notify_Hint_Discord"] = "频道设置 → 整合 → Webhook → 复制 Webhook 地址。",
        ["Notify_Hint_CustomWebhook"] = "可用占位符：{title} {content} {markdown} {html} {short} {outcome} {datetime} {date} {time}",
        ["Notify_FieldOneBotUrl"] = "HTTP API 地址",
        ["Notify_FieldAccessToken"] = "Access Token（可选）",
        ["Notify_FieldQqUsers"] = "私聊 QQ 号",
        ["Notify_FieldQqGroups"] = "QQ 群号",
        ["Notify_Type_OneBot"] = "QQ 机器人（OneBot）",
        ["Notify_Hint_OneBot"] = "请在 NapCat、LLOneBot 或 Lagrange 中开启 OneBot v11 HTTP 服务，填写完整地址和数字 QQ 号或群号，多个号码用逗号分隔。此渠道不支持直接使用 QQ 开放平台的应用凭据。",
        ["Notify_OneBotInvalidUrl"] = "请填写 OneBot v11 服务的完整 HTTP 或 HTTPS 地址，例如 http://127.0.0.1:3000。",
        ["Notify_OneBotInvalidRecipient"] = "请填写数字 QQ 号或群号。OneBot v11 渠道不支持 QQ 开放平台的 OpenID。",
        ["Notify_OneBotInvalidResponse"] = "返回内容异常，请确认地址指向 OneBot v11 HTTP 服务。",
        ["Notify_OneBotRequestFailed"] = "请检查 OneBot HTTP 服务和访问令牌（{0}）。",

        // Scheduling
        ["Nav_Scheduling"] = "任务计划",
        ["Queue_EditSchedule"] = "任务计划…",
        ["Sched_Groups"] = "我的计划",
        ["Sched_GroupsHint"] = "新建一个计划，选择按时间点或按步骤执行。计划与手动队列分别保存。",
        ["Sched_AddGroup"] = "＋ 新建计划",
        ["Sched_GroupName"] = "计划 {0}",
        ["Sched_DefaultGroup"] = "原定时队列",
        ["Sched_GroupPlaceholder"] = "计划名称",
        ["Sched_Members"] = "＋ 选择任务",
        ["Sched_EmptyGroup"] = "尚未选择任务",
        ["Sched_RemoveGroup"] = "删除计划",
        ["Sched_ConfirmRemove"] = "删除计划「{0}」及其所有步骤和时间点？项目和文件都会保留。",
        ["Sched_Once"] = "每天成功一次",
        ["Sched_Every"] = "每次都执行",
        ["Sched_AddTime"] = "＋ 添加时间点",
        ["Sched_EnableTime"] = "启用此时间点",
        ["Sched_RemoveTime"] = "删除时间点",
        ["Sched_LastPower"] = "当天只有最后一个有效时间点的任务全部结束后才执行电源操作。",
        ["Sched_GroupHelp"] = "选择任务并启用时间点。{0}",
        ["Sched_ManualHint"] = "可在同一天重复执行已勾选的项目。任务计划不受影响。",
        ["Sched_RemoveSuccessful"] = "运行结束后自动移出队列中全部目标均成功的项目",
        ["Plan_Follow"] = "跟随项目卡片",
        ["Plan_FollowTarget"] = "位置跟随项目卡片",
        ["Plan_TargetMissingLabel"] = "{0} 不可用，请重新选择",
        ["Plan_TargetMissing"] = "计划中选择的运行位置不可用，请在「任务计划」中重新选择。",
        ["Plan_Step"] = "第 {0} 步",
        ["Plan_Timeline"] = "按时间点",
        ["Plan_Sequence"] = "按步骤",
        ["Plan_On"] = "已启用",
        ["Plan_Paused"] = "已暂停",
        ["Plan_Run"] = "▶ 立即执行",
        ["Plan_Parallel"] = "并行执行",
        ["Plan_AddStep"] = "＋ 添加步骤",
        ["Plan_Up"] = "上移一步",
        ["Plan_Down"] = "下移一步",
        ["Plan_DeleteRow"] = "删除此行",
        ["Plan_TimelineHint"] = "同一时间点选中的任务同时启动，不等待上一行。相同项目或同一模拟器实例会依次执行。",
        ["Plan_SequenceHint"] = "同一步的任务并行，全部结束后进入下一步。同一模拟器实例依次执行。用 ↑ ↓ 调整顺序。",
        ["Plan_Off"] = "自动触发已关闭。将启动方式改为「按任务计划运行」后才会按时执行。",
        ["Plan_NoActive"] = "暂无有效时间点。请启用计划、选择任务并打开对应时间开关。",
        ["Plan_TargetsChanged"] = "所选模拟器已更改或不可用，请检查项目的运行位置后重试。",
        ["Plan_Busy"] = "当前有任务运行，请结束后再手动启动计划。",
        ["Plan_Shared"] = "共用模拟器 · 依次执行",
        ["Plan_EmptyPicker"] = "请先在项目管理中添加项目",
        ["Queue_RunPlan"] = "执行计划",
        ["Queue_AllSlots"] = "按时间顺序执行全部已启用任务",
        ["Queue_NoPlans"] = "暂无计划",
        ["Queue_NoTasks"] = "未设置任务",
        ["Queue_ManagePlans"] = "管理任务计划…",
        ["Sched_Title"] = "任务计划",
        ["Sched_Subtitle"] = "为每个时间点指定任务，或编排按顺序执行的步骤。",
        ["Sched_Advanced"] = "高级模式",
        ["Sched_AdvancedDesc"] = "关闭时，每天在一个时间运行「项目管理」中的当前队列。开启后可编排多个计划、时间点和步骤，到点改为运行这些计划。",
        ["Sched_KeptPlans"] = "已保留 {0} 个高级计划，关闭高级模式期间不会运行。",
        ["Sched_SimpleSubtitle"] = "每天到点运行「项目管理」中的队列。",
        ["Sched_SimpleTime"] = "每天运行时间",
        ["Sched_SimpleTimeDesc"] = "到点时按「项目管理」当前加入队列的项目、顺序和任务运行。",
        ["Sched_SimpleEnable"] = "启用 {0}",
        ["Sched_SimplePaused"] = "原计划的时间已保留，但尚未启用：它原本未启用，或者当前队列与原计划不同。请先检查「项目管理」中的队列，再点击下方的启用按钮。",
        ["Sched_SimpleAmbiguous"] = "无法从已保留的高级计划中确定唯一的运行时间，目前不会自动运行。请在下方选择时间，或开启高级模式继续使用原计划。",
        ["Sched_SimpleChoose"] = "请在下方选择每天运行时间。",
        ["Sched_SimpleCatchUpDesc"] = "管家未打开，或电脑关机、睡眠时错过运行时间，会在打开管家或电脑恢复后按当时的队列补跑一次，超过时限则跳过。",
        ["Sched_NextRunLabel"] = "下次启动",
        ["Sched_NoTimesHint"] = "点击运行按钮启动队列。打开管家时不会自动运行。",
        ["Sched_Today"] = "今天",
        ["Sched_Tomorrow"] = "明天",
        ["Sched_DayLong_Monday"] = "周一",
        ["Sched_DayLong_Tuesday"] = "周二",
        ["Sched_DayLong_Wednesday"] = "周三",
        ["Sched_DayLong_Thursday"] = "周四",
        ["Sched_DayLong_Friday"] = "周五",
        ["Sched_DayLong_Saturday"] = "周六",
        ["Sched_DayLong_Sunday"] = "周日",
        ["Sched_InUnderMinute"] = "不到 1 分钟后",
        ["Sched_InMinutes"] = "{0} 分钟后",
        ["Sched_InHoursMinutes"] = "{0} 小时 {1} 分钟后",
        ["Sched_InDaysHours"] = "{0} 天 {1} 小时后",
        ["Sched_DetailWakeAt"] = "{0} 唤醒电脑",
        ["Sched_DetailThen"] = "完成后：{0}",
        ["Sched_DetailThenNothing"] = "完成后电脑保持开启",
        ["Sched_QueueSummaryNext"] = "下次运行：{0}",
        ["Sched_QueueSummaryManual"] = "未设置自动运行",
        ["Sched_QueueSummaryAuto"] = "自动运行：{0}",
        ["Sched_WarnQueueEmpty"] = "队列为空。请在项目卡片上选择要运行的任务，否则自动运行时无事可做。",
        ["Sched_WarnWakeTimersOff"] = "Windows 唤醒定时器已关闭，电脑不会为定时运行而唤醒。请在下方「唤醒电脑」中开启。",
        ["Sched_WarnShutdownWake"] = "关机后的电脑无法被定时唤醒。如需为下次定时运行唤醒，请选择「睡眠」或「休眠」。",
        ["Sched_DailyTimeLabel"] = "启动时间",
        ["Sched_TimesTitle"] = "按任务计划运行",
        ["Sched_TimesDesc"] = "可在 {0} 唤醒电脑，{1} 启动任务。{2}",
        ["Sched_MissedCaughtUp"] = "错过的时间点会在 {0} 小时内补跑。",
        ["Sched_MissedSkipped"] = "错过的时间点不补跑。",
        ["Sched_CatchUpTitle"] = "补跑错过的时间点",
        ["Sched_CatchUpDesc"] = "适用于所有计划。管家未打开，或电脑关机、睡眠时错过的时间点，会在打开管家或电脑恢复后补跑。每个计划只补跑最近一次，超过时限则跳过。",
        ["Sched_CatchUpHour"] = "错过 1 小时以内",
        ["Sched_CatchUpHours"] = "错过 {0} 小时以内",
        ["Sched_CatchUpLog"] = "{0} 已请求补跑错过的定时任务。",
        ["Sched_AutoRunTitle"] = "队列启动方式",
        ["Sched_AutoRunDesc"] = "每天最多自动运行一次，以设置中的「每日刷新时间」为准。",
        ["Sched_WakeTitle"] = "唤醒电脑",
        ["Sched_WakeDesc"] = "在每次定时运行前，把电脑从睡眠或休眠中唤醒。",
        ["Sched_WakeLeadLabel"] = "唤醒时间",
        ["Sched_MinutesBefore"] = "运行前 {0} 分钟",
        ["Sched_WakeTimersOn"] = "✓ 当前电源计划已允许 Windows 唤醒定时器。",
        ["Sched_WakeTimersOff"] = "当前电源计划已关闭 Windows 唤醒定时器，电脑不会被唤醒。",
        ["Sched_WakeTimersImportant"] = "当前电源计划只允许「重要的唤醒定时器」，电脑可能不会被唤醒。",
        ["Sched_WakeTimersUnknown"] = "无法读取 Windows 唤醒定时器设置。",
        ["Sched_WakeTimersEnableBtn"] = "允许唤醒定时器",
        ["Sched_WakeTimersEnableFailed"] = "无法开启唤醒定时器: {0}",
        ["Sched_WakeSyncFailed"] = "无法设置唤醒任务: {0}",
        ["Sched_WakeNote"] = "在已登录 Windows 时，可从睡眠和休眠中唤醒；已关机的电脑无法唤醒。部分电脑还需在 BIOS 中允许定时唤醒。",
        ["Sched_Parallel"] = "队列并行设置",
        ["Sched_ParallelDesc"] = "适用于项目管理中的队列，包括每天定时运行。高级计划按每行的项目并行执行。",
        ["Sched_ParallelHint"] = "只要项目包含未勾选的运行位置，整个项目就会在并行任务结束后依次执行。设置从下次队列开始生效。",
        ["Main_ParallelRunning"] = "并行执行中 · {0}",
        ["Sched_AfterTitle"] = "队列完成后",
        ["Sched_AfterDesc"] = "队列中的所有项目运行完毕后，电脑要做什么。",
        ["Sched_Power_None"] = "不操作",
        ["Sched_Power_Sleep"] = "睡眠",
        ["Sched_Power_Hibernate"] = "休眠",
        ["Sched_Power_Shutdown"] = "关机",
        ["Sched_HintSleep"] = "低功耗，几秒即可恢复。搭配「唤醒电脑」可在下次定时自动唤醒运行。",
        ["Sched_HintSleepUnavailable"] = "这台电脑未报告支持睡眠，可能无法进入睡眠。",
        ["Sched_HintModernStandby"] = "这台电脑使用新式待机：将关闭屏幕并进入待机。",
        ["Sched_HintHibernate"] = "把当前状态保存到硬盘后断电；仍可为下次定时运行唤醒。",
        ["Sched_HintHibernateUnavailable"] = "这台电脑未开启休眠（以管理员身份运行「powercfg /hibernate on」开启），操作可能失败。",
        ["Sched_HintShutdown"] = "关闭所有程序并关闭电脑。",
        ["Sched_CountdownLabel"] = "执行前等待",
        ["Sched_Seconds"] = "{0} 秒",
        ["Sched_Minutes"] = "{0} 分钟",
        ["Sched_OnlyAfterAuto"] = "仅在自动运行后执行",
        ["Sched_OnlyAfterAutoDesc"] = "手动启动队列时不执行此操作，避免关掉你正在使用的电脑。",
        ["Sched_ExitOnSuccess"] = "队列成功完成后退出 OK脚本管家",
        ["Sched_ExitOnSuccessDesc"] = "队列中所有项目都成功完成后自动退出软件；有项目失败、手动停止或已触发上方电源操作时不退出。",
        ["Sched_ExitOnSuccessLog"] = "队列已全部成功完成，正在退出 OK脚本管家。",
        ["Sched_KeepAwake"] = "队列运行时阻止电脑睡眠",
        ["Sched_KeepAwakeDesc"] = "防止运行途中电脑睡眠或关闭屏幕。不会修改电源设置。",
        ["Sched_CountdownTitle"] = "队列已完成 · {0}",
        ["Sched_CountdownText"] = "电脑将在 {1} 秒后{0}。",
        ["Sched_CountdownRunNow"] = "立即{0}",
        ["Sched_PowerCancelledLog"] = "已取消队列完成后的{0}。",
        ["Sched_PowerCountdownLog"] = "队列已完成，{1} 秒后{0}（可取消）。",
        ["Sched_PowerCountdownToast"] = "{1} 秒后{0}。打开 OK脚本管家 可取消。",
        ["Sched_PowerSkippedBusy"] = "已跳过电源操作：倒计时期间有任务开始运行。",
        ["Sched_PowerExecutingLog"] = "正在执行电源操作：{0}。",
        ["Sched_PowerFailed"] = "{0}失败: {1}",
        ["Sched_SkippedBusyLog"] = "{0} 检查时队列忙，本次已跳过。",
        ["Sched_SkippedPriorLog"] = "{0} 计划日或当前游戏日已有队列成功记录，本次已跳过。",
        ["Sched_SkippedEmptyLog"] = "已跳过 {0} 的定时运行：队列为空。",
        ["Sched_SkippedDoneLog"] = "{0} 当天已有队列成功记录，本次已跳过。",
        ["Sched_TriggeredLog"] = "{0} 已请求启动定时队列。",
    };
}
