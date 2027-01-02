namespace ScriptManager.Core.Localization;

internal static partial class Translations
{
    public static readonly IReadOnlyDictionary<string, string> ZhHant = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // App & Navigation
        ["App_Name"] = "OK腳本管家",
        ["App_Subtitle"] = "腳本管理與子工作階段隔離",
        ["App_WindowTitle"] = "OK腳本管家 v{0}",
        ["Nav_Scripts"] = "專案管理",
        ["Nav_Reports"] = "執行報告",
        ["Nav_Logs"] = "即時日誌",
        ["Nav_ChildSession"] = "子工作階段",
        ["Nav_Emulator"] = "模擬器",
        ["Nav_Settings"] = "設定",
        ["Nav_NewVersionBadge"] = "有新版本",

        ["Nav_About"] = "關於",

        ["About_Title"] = "關於",

        ["About_Subtitle"] = "版本、更新、官網與社群",

        ["About_Version"] = "版本",

        ["About_LinksTitle"] = "連結",
        ["About_LinkFailed"] = "無法開啟連結。請複製到瀏覽器中開啟。\n{0}",

        ["About_Website"] = "官網與文件",

        ["About_Community"] = "社群",

        ["About_GitHub"] = "GitHub 原始碼",

        ["About_Sponsor"] = "愛發電贊助",

        // Common
        ["Common_Ready"] = "就緒",
        ["Common_Ok"] = "確定",
        ["Common_Cancel"] = "取消",
        ["Common_Close"] = "關閉",
        ["Common_Save"] = "儲存",
        ["Common_Clear"] = "清除",
        ["Common_Refresh"] = "重新整理",
        ["Common_Back"] = "返回",
        ["Common_Select"] = "選擇",
        ["Common_Enable"] = "啟用",
        ["Common_Start"] = "啟動",
        ["Common_Stop"] = "停止",
        ["Common_Unknown"] = "未知",
        ["Common_None"] = "無",
        ["Common_Yes64Bit"] = "是（64位元）",
        ["Common_No"] = "否",
        ["Common_Enabled"] = "已啟用",
        ["Common_Disabled"] = "未啟用",
        ["Common_Connected"] = "已連線",
        ["Common_Disconnected"] = "未連線",
        ["Common_Connecting"] = "連線中...",
        ["Common_ConnectionError"] = "連線錯誤",
        ["Common_MainDesktop"] = "主桌面",
        ["Common_ChildSession"] = "子工作階段",
        ["Common_System"] = "系統",

        // Projects / Scripts
        ["Scripts_Title"] = "專案管理",
        ["Scripts_AddProjectBtn"] = "+ 新增內建專案",
        ["Scripts_AddBtn"] = "新增專案",
        ["Scripts_AddBuiltInItem"] = "內建專案…",
        ["Scripts_AddCustomItem"] = "自訂腳本…",
        ["Scripts_GroupQueued"] = "佇列中 · {0}",
        ["Scripts_GroupNotQueued"] = "未加入佇列 · {0}",
        ["Scripts_GroupDragHint"] = "拖曳卡片可調整順序，或在「佇列中」與「未加入佇列」之間拖放加入/移出佇列",
        ["Scripts_DropToQueueHint"] = "將下方專案卡片拖放到此處加入佇列",
        ["Scripts_DropToUnqueuedHint"] = "將專案卡片拖放到此處移出佇列",
        ["Scripts_QueueToggleName"] = "加入佇列",
        ["Scripts_CheckAllUpdates"] = "檢查全部更新",
        ["Scripts_UpdateAllFmt"] = "全部更新 ({0})",
        ["Scripts_Loading"] = "正在載入專案...",
        ["Scripts_EmptyTitle"] = "尚未新增任何專案",
        ["Scripts_EmptyHint"] = "新增內建專案即可下載安裝並啟動它，也可以新增你自己的腳本。",
        ["Scripts_BannerEmpty"] = "尚未新增任何專案",
        ["Scripts_BannerCount"] = "已新增 {0} 個專案",
        ["Scripts_BannerCountWithWarnings"] = "已新增 {0} 個專案，載入設定時發現 {1} 條警告。",
        ["Scripts_QueueToggleTooltip"] = "加入手動和排程佇列。關閉後仍可設定和執行任務。",
        ["Scripts_QueueTaskTooltip"] = "選擇手動和佇列執行的任務",
        ["Scripts_QueueInstanceTooltip"] = "要執行的實例（在該軟體中儲存的實例）；預設執行軟體中設定為自動執行的實例",
        ["Scripts_QueueBetterGiProfileTooltip"] = "要執行的 BetterGI 一條龍設定（讀取自 User/OneDragon）；預設執行 BetterGI 目前選取的設定",
        ["Scripts_ResolutionTooltip"] = "執行任務前調整遊戲解析度",
        ["Scripts_SessionModeTooltip"] = "選擇開啟介面和執行任務的位置。",
        ["Scripts_DesktopSessionSingle"] = "遊戲 PC 端（非模擬器，單選）",
        ["Scripts_PcClientMainDesktop"] = "PC 端 · 主桌面",
        ["Scripts_PcClientChildSession"] = "PC 端 · 子工作階段",
        ["Scripts_EmulatorInstancesMulti"] = "模擬器執行個體（可多選，依序執行）",
        ["Scripts_NoEmulatorOptionsHint"] = "未偵測到模擬器執行個體，請在「模擬器」頁面或點擊重新整理掃描。",
        ["Scripts_RunReport"] = "執行報告",
        ["Scripts_RunReportTooltip"] = "開啟最近一次執行的報告：定時截圖，重點標示卡住與錯誤",
        ["Scripts_NoReportYet"] = "還沒有執行報告：專案執行後產生",
        ["Scripts_Uninstall"] = "解除安裝",
        ["Scripts_UninstallTooltip"] = "從管家移除專案，可選擇是否刪除安裝檔案",
        ["Scripts_KeepFiles"] = "僅移除，保留檔案",
        ["Scripts_DeleteFiles"] = "刪除檔案",
        ["Scripts_RemoveKeepFiles"] = "僅移除會清除「{0}」在管家中的設定和佇列設定，保留下載快取和以下目錄中的所有檔案。\n\n{1}",
        ["Scripts_AddDialogTitle"] = "新增內建專案",
        ["Scripts_AddDialogSubtitle"] = "OK腳本管家可以為你下載、安裝與更新的專案",
        ["Scripts_SearchProjectsPlaceholder"] = "搜尋專案名稱或簡介...",
        ["Scripts_NoMatchingProjects"] = "沒有找到相符的專案。",
        ["Scripts_AllProjectsAdded"] = "所有可用專案都已新增。",
        ["Scripts_ChooseSourceTitle"] = "選擇來源",
        ["Scripts_ChooseSourceSubtitle"] = "{0} 從哪裡取得？選擇下載來源後會立即開始下載安裝。",
        ["Scripts_CdkDialogTitle"] = "填寫 Mirror醬 CDK",
        ["Scripts_CdkDialogSubtitle"] = "{0} 透過 Mirror醬 下載與更新，需要有效的 CDK。同一個 CDK 適用於所有 Mirror醬 專案，僅儲存在本機。",
        ["Scripts_CdkPlaceholder"] = "請輸入 CDK",
        ["Scripts_ShowCdk"] = "顯示 CDK",
        ["Scripts_GetCdkLink"] = "還沒有 CDK？前往 Mirror醬 取得",
        ["Scripts_QueueDefaultInstance"] = "預設實例",
        ["Scripts_NoResize"] = "不調整解析度",
        ["Scripts_SelectEmulator"] = "選擇模擬器",
        ["Scripts_SelectEmulatorFor"] = "請為 {0} 選擇模擬器執行個體。點選專案卡片上的「選擇模擬器」即可設定。",
        ["Scripts_TargetSelect"] = "選擇執行目標",
        ["Baah_Emulator"] = "模擬器執行個體（單選）",
        ["Baah_SavedConnection"] = "使用 BAAH 設定（含 Steam）",
        ["Baah_NoConfig"] = "請先開啟 BAAH 介面，新增並儲存設定後再執行任務。",
        ["Baah_PcConfig"] = "最近儲存的 BAAH 設定為 PC 版。請選擇主桌面，或在 BAAH 中儲存安卓設定。",
        ["Baah_AdbUnavailable"] = "無法透過 ADB 連線至 {0}。請檢查模擬器並重新整理執行個體清單。",
        ["Emulator_StatusUnavailable"] = "無法確認 {0} 的狀態，請重新整理模擬器清單。",
        ["March7th_NoDevice"] = "無法確認 {0} 的即時 ADB 位址。請確認 MuMu 已啟動並開啟 ADB，再重新整理模擬器清單。",
        ["March7th_Config"] = "無法確認三月七連線的是 {0}。請在三月七中選擇 ADB，並檢查 {1} 中的 control_backend: adb 和 adb_serial: {2}。每項只能出現一次，位址不能留空或使用 auto。",
        ["March7th_Override"] = "無法確認三月七的設定。請使用內建任務參數，取消資料目錄、工作階段配置或桌面分身覆寫後重試。",
        ["March7th_OneDevice"] = "三月七一次只能使用一個 MuMu 執行個體。請在專案卡片上重新選擇一個執行個體。",
        ["M9a_NoDevice"] = "無法取得 {0} 的 ADB 位址，請重新整理模擬器清單。",
        ["M9a_NoProfile"] = "沒有符合 {0}（{1}）的 M9A 實例。請在 M9A 中儲存此 ADB 位址，並檢查佇列所選實例。",
        ["M9a_MultipleProfiles"] = "多個 M9A 實例符合 {0}（{1}）。請在佇列中選擇名稱唯一的實例。",
        ["Scripts_TargetNone"] = "尚未選擇執行目標",
        ["Scripts_TargetEmulatorsCount"] = "{0} 個模擬器",
        ["Scripts_TargetDesktopAndEmulators"] = "{0} + {1} 個模擬器",
        ["Scripts_TargetOrder"] = "執行順序: {0}",
        ["Scripts_InstallBtn"] = "安裝",
        ["Scripts_UpdateBtn"] = "更新",
        ["Scripts_ReinstallBtn"] = "重新安裝",
        ["Scripts_BadgeRunning"] = "執行中",
        ["Scripts_BadgeInstalling"] = "安裝中...",
        ["Scripts_BadgeChecking"] = "檢查中...",
        ["Scripts_BadgeStopping"] = "正在停止...",
        ["Scripts_BadgeUninstalling"] = "解除安裝中...",
        ["Scripts_BadgeError"] = "錯誤",
        ["Scripts_BadgeInstalled"] = "已安裝",
        ["Scripts_BadgeNotInstalled"] = "未安裝",
        ["Scripts_QueueBadgeRunning"] = "執行中",
        ["Scripts_QueueBadgeSucceeded"] = "佇列任務已完成",
        ["Scripts_QueueBadgeFailed"] = "執行失敗",
        ["Scripts_QueueBadgeCancelled"] = "已取消",
        ["Scripts_QueueBadgeQueued"] = "已加入佇列",
        ["Scripts_LocalLabel"] = "本機",
        ["Scripts_InstalledLocal"] = "已安裝（本機）",
        ["Scripts_LatestVersionFmt"] = "{0}  ->  最新版本: {1}",
        ["Scripts_CatalogBadgeGameHasApp"] = "該遊戲已有專案",
        ["Scripts_CatalogBadgeGameDetected"] = "已偵測到遊戲",
        ["Scripts_CatalogSourcesPrefix"] = "可選來源: {0}",
        ["Scripts_CatalogLocalInstall"] = "本機安裝",
        ["Source_Title_MirrorChyan"] = "從 Mirror醬 下載",
        ["Source_Title_Netdisk"] = "從網盤下載",
        ["Source_ShareBaidu"] = "開啟百度網盤",
        ["Source_ShareQuark"] = "開啟夸克網盤",
        ["Source_Title_GitHub"] = "從 GitHub 下載",
        ["Source_Title_DirectUrl"] = "從直連下載",
        ["Source_Title_GitCheckout"] = "使用本機 Git Clone",
        ["Source_Title_Local"] = "使用本機已有安裝",
        ["Source_Desc_MirrorChyan"] = "高速下載，支援線上更新，需要 Mirror醬 CDK。",
        ["Source_Desc_Netdisk"] = "從網盤下載手動安裝後，再點擊使用本機已有安裝。",
        ["Source_Desc_GitHub_OkScript"] = "從 GitHub Releases（{0}）免費下載完整安裝包，之後透過 git 增量更新。",
        ["Source_Desc_GitHub_Other"] = "從 GitHub Releases（{0}）免費下載完整安裝包，更新時重新下載。",
        ["Source_Desc_GitCheckout"] = "選擇 git clone 下來的原始碼儲存庫，用 git 拉取更新、pip 安裝相依套件（需要 Git 與 Python）。",
        ["Source_Desc_Local"] = "選擇電腦上已安裝的資料夾（如網盤下載安裝或解壓的安裝包），不重新下載，支援線上更新。",
        ["Source_Action_Netdisk"] = "從網盤下載",
        ["Source_Action_Local"] = "選擇資料夾",
        ["Source_Action_GitCheckout"] = "選擇儲存庫",
        ["Source_Action_Download"] = "新增並下載",
        ["Source_Short_MirrorChyan"] = "Mirror醬",
        ["Source_Short_GitHub"] = "GitHub",
        ["Source_Short_DirectUrl"] = "直連",
        ["Source_Short_GitCheckout"] = "Git Clone",
        ["Source_Short_Local"] = "本機",
        ["Source_Describe_MirrorChyan"] = "Mirror醬: {0}",
        ["Source_Describe_Local"] = "本機已有安裝",
        ["Source_Describe_GitCheckout"] = "本機 Git Clone",
        ["Source_Describe_GitHub"] = "GitHub 儲存庫: {0}",
        ["Source_Describe_DirectUrl"] = "直連下載: {0}",
        ["Scripts_PickGitFolder"] = "選擇 {0} 的 git 儲存庫資料夾",
        ["Scripts_PickInstallFolder"] = "選擇 {0} 的安裝資料夾",
        ["Scripts_LocalExeNotFound"] = "在「{0}」中未找到 {1}，請選擇 {2} 的安裝資料夾。",
        ["Scripts_DownloadCancelledRetry"] = "已取消下載，可重新選擇來源。",
        ["Scripts_DownloadFailedFmt"] = "下載安裝失敗: {0}",
        ["Scripts_UninstallUnsafeFmt"] = "無法解除安裝: {0}",
        ["Scripts_UninstallConfirmFiles"] = "將永久刪除「{0}」的安裝資料夾及其中的所有檔案（包含設定），且無法復原：\n\n{1}",
        ["Scripts_UninstallConfirmGit"] = "將從清單中移除「{0}」。git 儲存庫中的檔案不會被刪除：\n\n{1}",
        ["Custom_AddScriptBtn"] = "+ 新增自訂腳本",
        ["Custom_AddScriptTooltip"] = "執行你自己的 .exe、.bat、.cmd、.ps1、.py 檔案或它們的捷徑",
        ["Scripts_AddProjectTooltip"] = "從 OK腳本管家可下載、安裝與更新的專案中選擇",
        ["Custom_AddTitle"] = "新增自訂腳本",
        ["Custom_EditTitle"] = "編輯自訂腳本",
        ["Custom_AddButton"] = "新增",
        ["Custom_FormSubtitle"] = "已依據檔案自動填寫，一般直接點選「新增」即可。",
        ["Custom_NameLabel"] = "名稱",
        ["Custom_NotesLabel"] = "備註（選填）",
        ["Custom_NotesPlaceholder"] = "如：主帳號日常 / 一條龍設定B（直接顯示在專案卡片上，方便區分）",
        ["Custom_ScriptLabel"] = "腳本",
        ["Custom_Change"] = "更換…",
        ["Custom_ArgumentsLabel"] = "啟動參數",
        ["Custom_ArgumentsPlaceholder"] = "選填",
        ["Custom_WorkingDirLabel"] = "工作目錄",
        ["Custom_Browse"] = "瀏覽…",
        ["Custom_GameLabel"] = "追蹤的遊戲（選填）",
        ["Custom_GameHint"] = "與內建專案相同：執行報告會擷取遊戲視窗，腳本結束後不會等待遊戲結束。",
        ["Custom_GamePlaceholder"] = "遊戲處理程序，例如 StarRail.exe",
        ["Custom_GameChoose"] = "選擇…",
        ["Custom_GameNoSuggestions"] = "未找到已開啟的遊戲視窗。請先啟動遊戲，或點選「瀏覽」選擇遊戲程式。",
        ["Custom_GameBrowseTooltip"] = "選擇遊戲的 .exe",
        ["Custom_GameClear"] = "清除",
        ["Custom_GameRunningFmt"] = "{0} — 已開啟：{1}",
        ["Custom_GameInstalledFmt"] = "{0} — 已安裝，{1} 使用",
        ["Custom_GameKnownFmt"] = "{0} — {1} 使用",
        ["Custom_Advanced"] = "進階",
        ["Custom_GameTitleLabel"] = "遊戲視窗標題",
        ["Custom_GameTitlePlaceholder"] = "選填，多個以 | 分隔",
        ["Custom_CompletionLabel"] = "輸出符合時視為完成",
        ["Custom_CompletionHint"] = "適用於不會自行結束的腳本：佇列執行時輸出的某一行符合此正規表示式後，即結束腳本並視為成功。",
        ["Custom_FailureLabel"] = "輸出符合時視為失敗",
        ["Custom_FailureHint"] = "佇列執行時輸出的某一行符合此正規表示式後，即結束腳本並標記為失敗。",
        ["Custom_FailurePlaceholder"] = "選填，正規表示式，例如 ERROR|FAILED",
        ["Custom_EncodingLabel"] = "輸出編碼（可選）",
        ["Custom_EncodingHint"] = "留空使用預設編碼（.py 為 utf-8，其他為系統編碼）；若日誌中文亂碼，可填寫 utf-8。",
        ["Custom_EncodingPlaceholder"] = "例如 utf-8 或 gbk",
        ["Custom_BadEncoding"] = "不支援的輸出編碼：{0}",
        ["Custom_CompletionPlaceholder"] = "選填，正規表示式",
        ["Custom_PickScript"] = "選擇要執行的腳本",
        ["Custom_PickWorkingDir"] = "選擇工作目錄",
        ["Custom_PickGame"] = "選擇遊戲程式",
        ["Custom_Edit"] = "編輯",
        ["Custom_EditTooltip"] = "修改此自訂腳本的設定",
        ["Custom_EditWhileRunning"] = "請先停止執行或佇列再編輯。",
        ["Custom_Remove"] = "移除",
        ["Custom_RemoveTooltip"] = "從清單移除，不會刪除腳本檔案",
        ["Custom_RemoveDialogTitle"] = "移除 {0}",
        ["Custom_RemoveConfirm"] = "將從清單中移除「{0}」。腳本檔案不會被刪除：\n\n{1}",
        ["Custom_SourceSummary"] = "自訂腳本：{0}",
        ["Custom_FileNotFound"] = "找不到檔案：{0}",
        ["Custom_ShortcutUnreadable"] = "無法找到此捷徑指向的程式：{0}",
        ["Custom_UnsupportedType"] = "無法將 {0} 作為腳本執行。支援：{1}",
        ["Custom_NameRequired"] = "請填寫名稱。",
        ["Custom_WorkingDirNotFound"] = "找不到工作目錄：{0}",
        ["Custom_BadPattern"] = "正規表示式無效：{0}",
        ["Custom_PythonNotFound"] = "找不到執行 {0} 所需的 Python。請安裝 Python，或在腳本旁建立 .venv 虛擬環境。",
        ["Scripts_UninstallConfirmNoFiles"] = "「{0}」沒有已安裝的檔案，將從清單中移除。",
        ["Scripts_UninstallDialogTitle"] = "解除安裝 {0}",
        ["Scripts_DeletingFiles"] = "正在刪除安裝檔案...",
        ["Scripts_UninstallFailedFmt"] = "解除安裝失敗: {0}（請確認程式已關閉）",
        ["Scripts_DailyCompletedIssues"] = "今日 {0} 已完成（發現 {1} 個問題）",
        ["Scripts_DailyCompleted"] = "今日 {0} 已完成",
        ["Scripts_DailyFailedCode"] = "今日 {0} 失敗（結束碼 {1}）",
        ["Scripts_DailyFailedMsg"] = "今日 {0} 失敗: {1}",
        ["Scripts_DailyStopped"] = "今日 {0} 已停止",
        ["Scripts_OpenReportFailed"] = "無法開啟執行報告: {0}",

        // Queue
        ["Queue_Title"] = "執行佇列",
        ["Scripts_Launch"] = "啟動程式",
        ["Scripts_LaunchTip"] = "在{1}啟動「{0}」",
        ["Scripts_DefaultWorkflow"] = "預設流程",
        ["Scripts_March7thFullRun"] = "完整執行",
        ["Scripts_Account"] = "帳號",
        ["Scripts_AccountAuto"] = "自動（依照三月七設定）",
        ["Scripts_AccountCurrent"] = "目前登入的帳號",
        ["Scripts_AccountAll"] = "全部帳號輪流執行",
        ["Scripts_AccountTip"] = "自動模式沿用三月七的輪流設定。全部帳號輪流執行只會執行在三月七中勾選參與輪流的帳號。",
        ["Scripts_AccountTaskUnsupported"] = "此任務不支援所選帳號模式，請改用目前登入的帳號或選擇其他任務。",
        ["Scripts_AccountLoadFailed"] = "無法讀取帳號，請檢查 m7a.exe 後重新展開帳號清單。",
        ["Scripts_AccountSetup"] = "請在三月七中選擇本機用戶端，新增帳號並開啟「多帳號輪流執行」，然後重新展開帳號清單。",
        ["Scripts_AccountNoRotation"] = "請在三月七中勾選至少一個參與輪流的帳號，然後重新展開帳號清單。",
        ["Scripts_AccountMissing"] = "所選帳號已無法使用，請重新選擇帳號。",
        ["Scripts_LoadingTasks"] = "正在讀取任務清單…",
        ["Scripts_March7thListFailed"] = "無法讀取任務清單，請檢查或更新三月七小助手",
        ["Scripts_MissingTask"] = "{0} 無法使用，請重新選擇任務或執行個體",
        ["Scripts_TaskTarget"] = "任務執行位置",
        ["Scripts_TaskLabel"] = "任務 / 執行個體",
        ["Scripts_RunAlone"] = "開啟介面",
        ["Scripts_RunAloneTip"] = "在{1}開啟「{0}」的介面，不執行任務",
        ["Scripts_RunTasks"] = "執行任務",
        ["Scripts_RunTasksTip"] = "執行任務 · {0} · {1} · {2}",
        ["Scripts_InstallTip"] = "下載並安裝{0}",
        ["Scripts_UpdateTip"] = "將{0}更新到最新版本",
        ["Scripts_ReinstallTip"] = "重新下載並安裝{0}",
        ["Scripts_StopTip"] = "停止{0}，結束它的所有處理程序",
        ["Scripts_MoreTip"] = "展開或收起專案選項",
        ["Queue_StartBlockedTip"] = "有專案正在單獨執行，結束後才能開始佇列",
        ["Queue_StopTip"] = "停止正在執行的專案，並取消佇列中剩餘的專案",
        ["Scripts_QueueTimeoutTooltip"] = "超過此時間後終止任務",
        ["Scripts_ResetInherit"] = "重新整理跟隨全域",
        ["Scripts_ResetProfile"] = "領取設定 {0}",
        ["Scripts_ResetHour"] = "每日 {0} 重新整理",
        ["Scripts_ResetTooltip"] = "依本機時間界定今日進度、領取驗證和「每天成功一次」週期。個別設定優先於領取設定和全域時間。",
        ["Scripts_QueueTimeoutNoLimit"] = "不限時",
        ["Scripts_QueueTimeoutMinutes"] = "逾時 {0} 分鐘",
        ["Scripts_QueueTimeoutHours"] = "逾時 {0} 小時",
        ["Scripts_AutoUpdateBeforeQueue"] = "執行前自動更新",
        ["Scripts_AutoUpdateBeforeQueueTooltip"] = "手動執行任務或執行佇列前自動檢查並更新專案",
        ["Main_QueueCheckingUpdate"] = "正在檢查「{0}」更新...",
        ["Main_QueueUpdating"] = "正在更新「{0}」...",
        ["Scripts_More"] = "更多",
        ["Scripts_OpenHomepage"] = "在 GitHub 上開啟專案主頁",
        ["Scripts_OfficialWebsite"] = "官網",
        ["Queue_StopBtn"] = "停止佇列",
        ["Queue_StoppingBtn"] = "正在停止…",
        ["Queue_StartTip"] = "依清單順序執行已加入佇列的專案",
        ["Queue_ViewChildSession"] = "檢視子工作階段",
        ["Queue_ViewChildSessionTip"] = "顯示子工作階段預覽視窗，查看正在執行的專案",
        ["Queue_StartBtn"] = "開始佇列",
        ["Queue_Idle"] = "佇列閒置",
        ["Queue_EmptyHint"] = "開啟專案右側的「加入佇列」開關",
        ["Queue_AllCompleted"] = "{0} 個專案 · 今日已全部完成",
        ["Queue_PendingAndSkipped"] = "{0} 個專案 · {1} 個待執行 · {2} 個今日已完成",
        ["Queue_QueuedOrder"] = "{0} 個專案 · 依清單順序執行",
        ["Queue_AutoRun_Never"] = "僅手動執行",
        ["Queue_AutoRun_Immediate"] = "啟動{0}後執行",
        ["Queue_AutoRun_After15Min"] = "啟動{0} 15 分鐘後執行",
        ["Queue_AutoRun_After1Hour"] = "啟動{0} 1 小時後執行",
        ["Queue_AutoRun_After15MinIdle"] = "電腦閒置 15 分鐘後",
        ["Queue_AutoRunTriggeredLog"] = "已觸發自動執行佇列（{0}）。",

        // Tray
        ["Tray_ShowWindow"] = "顯示主視窗",
        ["Tray_StartQueue"] = "開始佇列",
        ["Tray_StopQueue"] = "停止佇列",
        ["Tray_Exit"] = "結束",
        ["Close_DialogTitle"] = "關閉提示",
        ["Close_DialogMessage"] = "是否最小化到系統匣？預設將直接結束程式。",
        ["Close_MinimizeToTray"] = "最小化到系統匣",
        ["Close_ExitApp"] = "結束程式",
        ["Close_DontAskAgain"] = "不再提示",
        ["Close_RunningTasksTitle"] = "仍有執行中的任務",
        ["Close_RunningTasksMessage"] = "目前仍有任務正在執行，結束程式將停止所有執行中的任務。確定要停止並結束嗎？",
        ["Close_StopAndExit"] = "停止並結束",

        // Reports
        ["Reports_AccountProgress"] = "帳號進度",
        ["Reports_ProgressUnavailable"] = "暫時無法查看帳號進度，請稍後再試。",
        ["Reports_CleanMenu"] = "清理報告 ▾",
        ["Reports_Clean"] = "清理報告",
        ["Reports_All"] = "清理全部報告",
        ["Reports_ThreeDays"] = "清理 3 天前的報告",
        ["Reports_SevenDays"] = "清理 7 天前的報告",
        ["Reports_OneMonth"] = "清理 1 個月前的報告",
        ["Reports_Confirm"] = "確認要{0}嗎？對應的執行記錄、報告和截圖將永久刪除。當天已完成的排程任務不會重設。",
        ["Reports_Busy"] = "任務執行中，請在結束後清理報告。",
        ["Reports_CleanResult"] = "已清理 {0} 筆記錄、{1} 個報告資料夾，{2} 個資料夾清理失敗。",
        ["Reports_CleanError"] = "清理報告失敗：{0}",
        ["Reports_Title"] = "執行報告",
        ["Reports_OpenFolder"] = "開啟報告資料夾",
        ["Settings_ExtendReports"] = "將執行記錄保留期從 7 天延長至 90 天（每個專案最多 20 份報告）",
        ["Reports_EmptyTitle"] = "暫無執行記錄",
        ["Reports_EmptyHint"] = "在「專案管理」中執行單個專案或執行佇列後，這裡會按日彙總每次執行結果並支援展開查看各專案報告。",
        ["Reports_ViewReport"] = "查看報告",
        ["Reports_SubtitleEmpty"] = "每天 {0} 重新整理日期，保留最近 {1} 天的執行記錄，執行後可在此查看每次執行的彙總與各專案報告。",
        ["Reports_SubtitleCount"] = "最近 {2} 天共 {0} 次執行（每天 {1} 重新整理日期），點擊任意一次執行可展開查看各專案報告。",
        ["Reports_Expand"] = "展開詳情",
        ["Reports_Collapse"] = "收合",
        ["Reports_QueueRun"] = "佇列執行",
        ["Reports_MultiProjectRun"] = "多項執行",
        ["Reports_SingleRun"] = "單項執行",
        ["Reports_QueueRunTitle"] = "佇列執行 · {0} 個專案",
        ["Reports_OutcomeSucceeded"] = "執行完成",
        ["Reports_OutcomePartialFailed"] = "部分失敗",
        ["Reports_OutcomeFailed"] = "失敗",
        ["Reports_OutcomeCancelled"] = "已停止",
        ["Reports_ItemSucceeded"] = "腳本成功",
        ["Reports_ItemFailed"] = "執行失敗",
        ["Reports_ItemCancelled"] = "執行已取消",
        ["Reports_HelperNotStarted"] = "未啟動助手 · 不計次",
        ["Reports_StartUnconfirmed"] = "啟動未確認",
        ["Reports_GameDayAttempt"] = "遊戲日 {0} · 第 {1} 次嘗試",
        ["Reports_ClaimVerified"] = "本次已核實領取每日獎勵",
        ["Reports_ClaimUnverified"] = "每日獎勵領取未確認",
        ["Reports_ClaimAccountUnknown"] = "帳號未確認，領獎待核實",
        ["Reports_ClaimOutsideDailyTask"] = "此任務未設定每日核驗",
        ["Reports_ClaimUnchecked"] = "未核驗領獎",
        ["Reports_Unavailable"] = "報告無法使用",
        ["Reports_IssueFound"] = "發現 {0} 個問題",
        ["Reports_NoIssues"] = "無問題",
        ["Reports_DayRuns"] = "{0} 次執行",
        ["Reports_DayOk"] = "{0} 次執行成功",
        ["Reports_DayFail"] = "{0} 失敗",
        ["Reports_DayStop"] = "{0} 已停止",
        ["Reports_DurationHms"] = "{0} 小時 {1} 分 {2} 秒",
        ["Reports_DurationMs"] = "{0} 分 {1} 秒",
        ["Reports_DurationS"] = "{0} 秒",
        ["Reports_FileNotFound"] = "未找到該專案的執行報告檔案（可能已被清理或未開啟報告）。",
        ["Reports_OpenFailed"] = "無法開啟執行報告: {0}",
        ["Reports_OpenFolderFailed"] = "無法開啟報告資料夾: {0}",
        ["Date_Today"] = "今天",
        ["Date_Yesterday"] = "昨天",
        ["Date_Mon"] = "週一",
        ["Date_Tue"] = "週二",
        ["Date_Wed"] = "週三",
        ["Date_Thu"] = "週四",
        ["Date_Fri"] = "週五",
        ["Date_Sat"] = "週六",
        ["Date_Sun"] = "週日",

        // Logs
        ["Logs_Title"] = "即時日誌",
        ["Logs_Subtitle"] = "即時輸出標準輸出與錯誤日誌，並按天自動儲存至本機檔案。",
        ["Logs_ClearView"] = "清空檢視",
        ["Logs_ExportLogs"] = "匯出日誌",
        ["Logs_Exporting"] = "正在封裝最新一天日誌與報告...",
        ["Logs_ExportDone"] = "已匯出日誌: {0}（{1:F2} MB）",
        ["Logs_ExportDoneTrimmed"] = "已匯出日誌: {0}（{1:F2} MB，為保持 20 MB 以內已移除 {2} 份舊報告）",
        ["Logs_ExportNoFiles"] = "未找到可匯出的日誌或報告檔案。",
        ["Logs_ExportFailed"] = "匯出日誌失敗: {0}",
        ["Logs_OpenFolder"] = "開啟日誌資料夾",
        ["Logs_ScriptLabel"] = "腳本:",
        ["Logs_LevelLabel"] = "層級:",
        ["Logs_SearchPlaceholder"] = "搜尋日誌關鍵字...",
        ["Logs_AutoScroll"] = "自動捲動",
        ["Logs_FilterAll"] = "全部",
        ["Logs_LevelInfo"] = "資訊",
        ["Logs_LevelStdOut"] = "標準輸出",
        ["Logs_LevelStdErr"] = "標準錯誤",
        ["Logs_LevelWarning"] = "警告",
        ["Logs_LevelError"] = "錯誤",

        // Child Session
        ["Child_Title"] = "Windows 子工作階段",
        ["Child_CheckEnv"] = "偵測環境",
        ["Child_RepairEnv"] = "一鍵修復",
        ["Child_EnvCardTitle"] = "環境偵測",
        ["Child_Label64Bit"] = "Windows 64位元系統:",
        ["Child_LabelSystemVersion"] = "Windows 版本:",
        ["Child_LabelWts"] = "子工作階段功能 (WTS):",
        ["Child_LabelRdpHardwareGpu"] = "遠端桌面硬體 GPU:",
        ["Child_LabelTermService"] = "遠端桌面服務 (TermService):",
        ["Child_LabelScheduleService"] = "工作排程服務 (Schedule):",
        ["Child_LabelActiveSession"] = "目前子工作階段 ID:",
        ["Child_LabelAgentPipe"] = "子工作階段代理 (具名管道):",
        ["Child_RdpCardTitle"] = "RDP 工作階段控制",
        ["Child_ShowFpsOption"] = "在預覽標題列顯示影格率",
        ["Child_DirectViewOption"] = "直連畫面：在子工作階段內擷取畫面，以完整影格率顯示預覽",
        ["Child_LabelConnectionState"] = "連線狀態:",
        ["Child_LabelResolution"] = "桌面解析度:",        ["Child_LabelFrameRate"] = "影格率:",        ["Child_FrameRateHint"] = "下次登入子工作階段時生效。影格率越高，佔用的 GPU 和 CPU 越多。",        ["Child_FrameRateSet"] = "子工作階段影格率已設為 {0} FPS，下次登入子工作階段時生效。",        ["Child_FrameRateSetSignOut"] = "子工作階段影格率已設為 {0} FPS。請登出子工作階段後重新啟動以生效。",        ["Child_FrameRateSetLog"] = "子工作階段影格率已設為 {0} FPS。",        ["Child_FrameRateFailed"] = "修改子工作階段影格率失敗：{0}",        ["Child_VideoEncodingSetLog"] = "已為子工作階段啟用 GPU 視訊編碼與高畫質（{0}），下次登入子工作階段時生效。",        ["Child_VideoEncodingFailed"] = "為子工作階段啟用 GPU 視訊編碼失敗：{0}",
        ["Child_ConnectBtn"] = "連線子工作階段",
        ["Child_DisconnectBtn"] = "中斷連線",
        ["Child_LogoffOtherSessionsBtn"] = "關閉其他子工作階段",
        ["Child_NoOtherSessions"] = "目前沒有其他可關閉的使用者工作階段。",
        ["Child_LogoffOtherConfirmTitle"] = "確認關閉其他子工作階段",
        ["Child_LogoffOtherConfirmMsg"] = "偵測到以下 {0} 個屬於目前使用者的其他工作階段（不含主桌面與系統服務）：\n\n{1}\n\n確認登出這些工作階段嗎？其中執行中的腳本或程式將會關閉。",
        ["Child_LogoffOtherConfirmBtn"] = "確認登出",
        ["Child_UuLogonMessage"] = "UU 遠端和 MuMu 模擬器正在執行。即使已停用 UU 自動啟動，登入新子工作階段也可能關閉 MuMu。如需保留模擬器，請取消本次登入，下次先登入子工作階段再啟動模擬器。管家不會關閉 UU 遠端。\n\n仍要登入嗎？",
        ["Child_UuLogonSkipped"] = "偵測到 UU 遠端正在執行，為避免關閉 MuMu 模擬器，已略過本次子工作階段登入。",
        ["Child_MuMuWarnTitle"] = "MuMu 模擬器正在執行",
        ["Child_MuMuWarnMessage"] = "偵測到 MuMu 模擬器正在執行。Windows 子工作階段啟動幾秒後，MuMu 會自行關閉正在執行的模擬器，其中執行的腳本（如 MAA、ALAS）也會中斷。\n\n如需保留，可先啟動子工作階段再開啟 MuMu，或將這些項目改為「主桌面」模式。\n\n仍要啟動子工作階段嗎？",
        ["Child_MuMuWarnContinueBtn"] = "仍然啟動",
        ["Child_MuMuWarnToast"] = "偵測到 MuMu 模擬器正在執行，自動執行啟動子工作階段時它可能會被關閉。",
        ["Child_MuMuWarnAutoLog"] = "偵測到 MuMu 模擬器正在執行，自動執行啟動子工作階段時 MuMu 可能會關閉該模擬器。",
        ["Child_LogoffOtherSuccess"] = "已請求登出 {0} 個工作階段：{1}。",
        ["Child_LogoffOtherPartial"] = "已請求登出 {0} 個工作階段，{1} 個失敗，請查看日誌。",
        ["Child_ShowPreviewBtn"] = "顯示預覽",
        ["Child_PreviewWindowTitle"] = "OK腳本管家 — Windows 子工作階段預覽",
        ["Child_PreviewTitleShort"] = "子工作階段",
        ["Child_PreviewDisplayGpu"] = "桌面 {0}",
        ["Child_PreviewGameGpu"] = "遊戲 {0}",
        ["Child_PreviewFullScreen"] = "全螢幕",
        ["Child_PreviewSwitchWindow"] = "切換視窗",
        ["Child_PreviewSwitchWindowTip"] = "在子工作階段中開啟視窗切換器（Alt+Tab 只作用於你自己的桌面），點擊視窗即可切換",
        ["Child_PreviewStart"] = "開始",
        ["Child_PreviewStartTip"] = "在子工作階段中按下 Win 鍵，開啟子工作階段的開始功能表",
        ["Child_PreviewGameMouse"] = "遊戲滑鼠",
        ["Child_PreviewGameMouseOn"] = "遊戲滑鼠 · 按住 Alt 釋放滑鼠",
        ["Child_PreviewGameMouseOnTip"] = "遊戲滑鼠已開啟：子工作階段畫面處於焦點時，滑鼠移動會像真實滑鼠一樣傳送到子工作階段，遊戲可以轉動視角，遊戲隱藏滑鼠時滑鼠會被鎖定在此視窗內，遊戲選單中照常使用。按住 Alt 可暫時釋放滑鼠。點擊關閉。",
        ["Child_PreviewGameMouseOffTip"] = "開啟遊戲滑鼠：讓滑鼠移動能在子工作階段中轉動遊戲視角。遊戲隱藏滑鼠時滑鼠會被鎖定在此視窗內，按住 Alt 可暫時釋放。",
        ["Child_PreviewReadOnly"] = "唯讀",
        ["Child_PreviewReadOnlyOnTip"] = "唯讀模式已開啟：滑鼠移動、點擊與鍵盤輸入不會傳送到子工作階段。點擊關閉。",
        ["Child_PreviewReadOnlyOffTip"] = "開啟唯讀模式：僅觀看子工作階段畫面，不向子工作階段傳送滑鼠移動、點擊或鍵盤輸入。",
        ["Child_PreviewDirectViewTip"] = "直連畫面：在子工作階段內擷取畫面並依子工作階段的完整影格率顯示，取代遠端桌面畫面。輸入仍經由遠端桌面。",
        ["Child_RdpServiceRestartWaiting"] = "遠端桌面服務意外停止。Windows 重新啟動該服務後（約 1 分鐘）將自動重新連線子工作階段…",
        ["Child_RdpServiceRestartTimeout"] = "Windows 未在 3 分鐘內重新啟動遠端桌面服務。",
        ["Child_RdpServiceReconnected"] = "遠端桌面服務重新啟動後，已重新連線子工作階段。",
        ["Child_RdpServiceReconnectFailed"] = "遠端桌面服務停止後未能重新連線子工作階段：{0}",
        ["Child_PreviewMuteTip"] = "子工作階段聲音已開啟，點擊靜音（此視窗隱藏或不在前景時一律靜音）",
        ["Child_PreviewUnmuteTip"] = "子工作階段已靜音，點擊開啟聲音（此視窗隱藏或不在前景時仍保持靜音）",
        ["Child_PreviewPinTip"] = "置頂預覽視窗（一律顯示在最前）",
        ["Child_PreviewUnpinTip"] = "取消視窗置頂",
        ["Child_PreviewMiniTip"] = "切換至置頂迷你小窗",
        ["Child_PreviewExitMiniTip"] = "恢復正常預覽視窗",
        ["Child_QuickStart"] = "啟動",
        ["Child_QuickStartTip"] = "啟動子工作階段並開啟畫面",
        ["Child_QuickView"] = "查看",
        ["Child_QuickHide"] = "隱藏",
        ["Child_QuickViewTip"] = "顯示或隱藏子工作階段畫面",
        ["Child_QuickClose"] = "關閉",
        ["Child_QuickCloseTip"] = "關閉子工作階段",
        ["Child_PreviewExitFullScreen"] = "結束全螢幕",
        ["Child_HidePreviewBtn"] = "隱藏預覽",
        ["Child_NotChecked"] = "未偵測",
        ["Child_InitialStatus"] = "請點擊「偵測環境」查看子工作階段就緒狀態。",
        ["Child_EnvReady"] = "環境偵測通過，可以連線 Windows 子工作階段。",
        ["Child_EnvNotReady"] = "環境未就緒，請前往「子工作階段 -> 一鍵修復」進行修復。",
        ["Child_EnvNotReadyToRun"] = "Windows 子工作階段環境未就緒，請先前往「子工作階段 -> 一鍵修復」。",
        ["Child_RepairPromptTitle"] = "子工作階段環境需要修復",
        ["Child_RepairPromptMessage"] = "子工作階段執行失敗，目前環境尚未就緒，需要執行「子工作階段 -> 一鍵修復」：\n\n{0}\n\n是否立即執行一鍵修復？",
        ["Child_RepairNowBtn"] = "立即一鍵修復",
        ["Child_RestartPromptTitle"] = "建議重新啟動電腦",
        ["Child_RestartPromptMessage"] = "子工作階段一鍵修復已完成：\n{0}\n\n部分系統原則與遠端桌面服務設定需要重新啟動電腦後才能完全生效。是否立即重新啟動電腦？",
        ["Child_RestartNowBtn"] = "立即重新啟動",
        ["Child_RestartFailed"] = "觸發系統重新啟動失敗: {0}",
        ["Child_SessionIdFmt"] = "工作階段 #{0}",
        ["Child_Res1080p"] = "1920 x 1080（建議）",
        ["Child_Res720p"] = "1280 x 720（高畫質）",
        ["Child_Res720pWarning"] = "大多數遊戲無法在 1280 x 720 解析度下執行，請確認後再選擇。",
        ["Child_Res1440p"] = "2560 x 1440（2K）",
        ["Child_ResMatchPrimary"] = "跟隨主顯示器",
        ["Child_SystemUnsupportedShort"] = "系統不支援",
        ["Child_UnsupportedAlertTitle"] = "目前系統不支援子工作階段",
        ["Child_UnsupportedAlertMessage"] = "您目前的系統（{0}）不支援 Windows 子工作階段功能。子工作階段需要 64 位元 Windows 10/11。",
        ["Child_DiagSystemUnsupported"] = "目前系統（{0}）不支援 Windows 子工作階段功能，需要 64 位元 Windows 10/11。",
        ["Child_DiagHomeEdition"] = "{0} 為家用版。家用版不能作為遠端桌面主機供其他電腦連線，但本機子工作階段通常仍可使用；如果連線失敗，請留意顯示的錯誤碼。",
        ["Child_DiagTermServiceDllReplaced"] = "遠端桌面服務沒有使用 Windows 內建的 termsrv.dll，而是「{0}」，通常是 RDP Wrapper 等修補程式留下的。存在該修補程式時子工作階段無法連線：請解除安裝該修補程式，或將 HKLM\\SYSTEM\\CurrentControlSet\\Services\\TermService\\Parameters\\ServiceDll 改回 %SystemRoot%\\System32\\termsrv.dll，然後重新啟動電腦。",
        ["Child_ConnectSocketFailed"] = "子工作階段無法連線到 Windows 遠端桌面服務（錯誤碼 516），這不是密碼問題。請確認「遠端桌面服務」（TermService）正在執行，且沒有被 RDP Wrapper 等工具修改，然後執行一鍵修復並重新啟動電腦。如果仍然失敗，請匯出日誌傳送給我們。",
        ["Child_CredCaptionMicrosoft"] = "OK-Manager — Microsoft 帳戶登入",
        ["Child_CredMessageMicrosoft"] = "請輸入您的 Microsoft 帳戶密碼（非 Windows Hello PIN 碼）以登入本機子工作階段。如果無法登入，請在「Windows 設定 → 帳戶 → 登入選項」中關閉「僅允許對此裝置上的 Microsoft 帳戶使用 Windows Hello 登入」，然後登出並使用 Microsoft 帳戶密碼重新登入一次。",
        ["Child_CredCaptionAzureAd"] = "OK-Manager — 公司或學校帳戶登入",
        ["Child_CredMessageAzureAd"] = "請輸入您的公司或學校帳戶密碼（非 Windows Hello PIN 碼）以登入本機子工作階段。",
        ["Child_CredCaptionLocal"] = "OK-Manager — 本機帳戶登入",
        ["Child_CredMessageLocal"] = "請輸入您的本機 Windows 帳戶密碼（非 Windows Hello PIN 碼）以登入本機子工作階段。",
        ["Child_BlankPasswordBlocked"] = "子工作階段無法登入：Windows 帳戶沒有密碼，且未允許無密碼登入。",
        ["Child_BlankPasswordPromptTitle"] = "帳戶未設定密碼",
        ["Child_BlankPasswordPromptMessage"] = "您的 Windows 帳戶沒有設定密碼，而 Windows 預設禁止無密碼帳戶透過遠端桌面登入，子工作階段正是使用這種方式登入的。\n\n建議：設定密碼（設定 > 帳戶 > 登入選項 > 密碼）後重新連線。\n\n也可以由 OK-Manager 關閉 Windows 原則「帳戶: 限制使用空白密碼的本機帳戶僅能登入到主控台」。警告：這會降低安全性，區域網路中的其他裝置可能無需密碼即可登入本機的無密碼帳戶（例如透過檔案共用）。之後可隨時在「子工作階段」頁面重新開啟該原則。\n\n是否允許無密碼登入並立即連線？",
        ["Child_BlankPasswordAllowBtn"] = "允許並連線",
        ["Child_BlankPasswordAllowedLog"] = "已依使用者要求關閉 Windows 原則「限制使用空白密碼的本機帳戶僅能登入到主控台」（LimitBlankPasswordUse = 0）。",
        ["Child_BlankPasswordRestoredLog"] = "已重新開啟 Windows 原則「限制使用空白密碼的本機帳戶僅能登入到主控台」（LimitBlankPasswordUse = 1）。",
        ["Child_BlankPasswordPolicyFailed"] = "修改空白密碼登入原則失敗：{0}",
        ["Child_BlankPasswordAllowedNotice"] = "本機目前允許無密碼帳戶遠端登入（無密碼使用子工作階段所需）。這會降低安全性；設定密碼或不再使用子工作階段後，請重新禁止。",
        ["Child_BlankPasswordRestoreBtn"] = "重新禁止無密碼遠端登入",

        // Emulator
        ["Emulator_Title"] = "模擬器管理",
        ["Emulator_ScanRefresh"] = "掃描重新整理",
        ["Emulator_InstancesTitle"] = "模擬器執行個體",
        ["Emulator_EmptyHint"] = "未偵測到模擬器執行個體。安裝 MuMu 模擬器或雷電模擬器後點擊右上角「掃描重新整理」。",
        ["Emulator_AutoHideWindow"] = "啟動模擬器後自動隱藏視窗",
        ["Emulator_AutoHideWindowDesc"] = "目前支援 MuMu 模擬器 12。啟用後，由 OK-Manager 啟動的模擬器會自動隱藏視窗到背景，不影響 ADB 截圖與腳本執行。",
        ["Emulator_ResolutionPrefix"] = "解析度: ",
        ["Emulator_StatusOnline"] = "執行中",
        ["Emulator_StatusStarting"] = "啟動中...",
        ["Emulator_StatusStartingShort"] = "啟動中",
        ["Emulator_StatusStopping"] = "停止中...",
        ["Emulator_StatusStoppingShort"] = "停止中",
        ["Emulator_StatusOffline"] = "已停止",
        ["Emulator_StatusError"] = "異常",
        ["Emulator_InitialStatus"] = "點擊「掃描重新整理」自動識別本機模擬器執行個體。",
        ["Emulator_Scanning"] = "正在掃描本機模擬器執行個體...",
        ["Emulator_NoneDetected"] = "未偵測到模擬器執行個體（支援 MuMu、雷電模擬器）。",
        ["Emulator_DetectedCount"] = "共識別 {0} 個執行個體（{1} 個執行中）。",
        ["Emulator_ScanFailed"] = "掃描模擬器執行個體失敗: {0}",
        ["Emulator_StartingInstance"] = "正在啟動 {0} 執行個體 #{1}（{2}）...",
        ["Emulator_StartedInstance"] = "{0} 執行個體 #{1}（{2}）已啟動。",
        ["Emulator_StartFailed"] = "啟動 {0} 執行個體 #{1} 失敗: {2}",
        ["Emulator_StoppingInstance"] = "正在停止 {0} 執行個體 #{1}（{2}）...",
        ["Emulator_StoppedInstance"] = "{0} 執行個體 #{1}（{2}）已停止。",
        ["Emulator_StopFailed"] = "停止 {0} 執行個體 #{1} 失敗: {2}",

        // Settings
        ["Settings_Title"] = "設定",
        ["Settings_Subtitle"] = "全域設定，適用於所有專案",
        ["Settings_LanguageTitle"] = "介面語言",
        ["Settings_LanguageSubtitle"] = "切換應用程式顯示語言（立即生效）",
        ["Settings_LangSystem"] = "跟隨系統",
        ["Settings_UpdateTitle"] = "OK腳本管家 更新",
        ["Settings_CheckUpdate"] = "檢查更新",
        ["Settings_UpdateAndRestart"] = "更新並重啟",
        ["Settings_ViewReleasePage"] = "查看發布頁",
        ["Settings_LogonTasksTitle"] = "子會話中不啟動",
        ["Settings_LogonTasksDesc"] = "連接子會話會再次觸發登入排程工作，可能使 Clash Verge 等程式的視窗彈到前景。勾選的工作會在連接時暫時停用（最多 3 分鐘），隨後自動恢復。",
        ["Settings_LogonTasksEmpty"] = "找不到目前帳戶的登入排程工作。",
        ["Settings_LogonTasksFailed"] = "讀取登入排程工作失敗: {0}",
        ["Settings_AutoStartTitle"] = "登入 Windows 時啟動管家",
        ["Settings_AutoStartDesc"] = "僅在主工作階段自動開啟管家。佇列依上方選擇的方式執行。",
        ["Settings_AutoStartSyncFailed"] = "更新開機自動啟動設定失敗: {0}",
        ["Settings_AutoCheckUpdate"] = "啟動時自動檢查更新",
        ["Settings_RunReportTitle"] = "執行報告",
        ["Settings_RunReportDesc"] = "執行時定時擷取程式視窗（無介面時略過）與遊戲視窗，結束後產生報告，重點標示畫面卡住、日誌停滯與錯誤。在專案卡片上點擊「執行報告」查看。",
        ["Settings_ScreenshotInterval"] = "截圖間隔",
        ["Settings_StuckThreshold"] = "多久無變化算卡住",
        ["Settings_DailyResetTitle"] = "每日重新整理時間",
        ["Settings_DailyResetDesc"] = "依本機時間為執行報告分組，並作為專案的預設重新整理時間。可在專案卡片的「更多」中個別設定。",
        ["Settings_GameGpuTitle"] = "遊戲顯示卡",
        ["Settings_GameGpuDesc"] = "一鍵設定所有已支援遊戲的 Windows 圖形喜好設定（設定 → 系統 → 顯示器 → 顯示卡）。主桌面和子工作階段都生效，無論遊戲由哪個啟動器啟動，下次啟動遊戲時生效。「讓 Windows 決定」會讓每個桌面的遊戲使用驅動該桌面螢幕的顯示卡，避免畫面在顯示卡之間複製。在應用程式啟動和修改此選項時檢查；Windows 已有該遊戲的設定，或當時遊戲正在執行，即可識別。",
        ["Settings_GameGpuUnchanged"] = "不修改",
        ["Settings_GameGpuAuto"] = "讓 Windows 決定",
        ["Settings_GameGpuHigh"] = "高效能",
        ["Settings_GameGpuPower"] = "省電",
        ["Settings_GameGpuGames"] = "已套用於：{0}",
        ["Settings_GameGpuNoGames"] = "尚未找到已支援的遊戲。啟動遊戲後，重新開啟本程式或再次選擇此選項即可。",
        ["Settings_GameGpuApplied"] = "已設定遊戲顯示卡：{0}（{1}），下次啟動遊戲時生效。",
        ["Settings_GameGpuFailed"] = "設定遊戲顯示卡失敗：{0}",
        ["Settings_GameGpuConfirmTitle"] = "修改遊戲顯示卡？",
        ["Settings_GameGpuConfirmMessage"] = "所有已支援的遊戲都將在 Windows 圖形設定中設為「{0}」，在主桌面玩遊戲時同樣生效，下次啟動遊戲時生效。之後改回「不修改」不會復原此設定，可在 設定 → 系統 → 顯示器 → 顯示卡 中個別改回。",
        ["Settings_GameGpuConfirmBtn"] = "修改",
        ["Settings_ThemeTitle"] = "介面主題",
        ["Settings_ThemeSubtitle"] = "切換深色、淺色或跟隨系統",
        ["Settings_ThemeSystem"] = "跟隨系統",
        ["Settings_ThemeDark"] = "深色",
        ["Settings_ThemeLight"] = "淺色",
        ["Settings_Proxy"] = "更新代理",
        ["Settings_ProxyHint"] = "用於管家和專案的更新檢查與下載。輸入 HTTP 或 HTTPS 代理位址，儲存後生效。關閉後沿用系統設定。",
        ["Settings_ProxyInvalid"] = "請輸入有效的代理位址，如 127.0.0.1:7897。",
        ["Settings_ProxySaved"] = "更新代理設定已儲存。",
        ["Settings_CdkTitle"] = "Mirror醬 CDK",
        ["Settings_CdkDesc"] = "透過 Mirror醬 下載與更新專案時使用。同一個 CDK 適用於所有專案，僅儲存在本機。",
        ["Settings_CurrentVersion"] = "目前版本 v{0}",
        ["Settings_CdkSet"] = "已設定 CDK。",
        ["Settings_CdkNotSet"] = "尚未設定 CDK。",
        ["Settings_CdkSaved"] = "CDK 已儲存。",
        ["Settings_CdkCleared"] = "CDK 已清除。",
        ["Settings_CdkValidating"] = "正在驗證 CDK...",
        ["Cdk_InvalidAlertTitle"] = "Mirror醬 CDK 無效",
        ["Settings_NewVersionFmt"] = "新版本 {0}",
        ["Settings_EveryNSeconds"] = "每 {0} 秒",
        ["Settings_NMinutes"] = "{0} 分鐘",
        ["Settings_CheckingUpdate"] = "正在檢查更新...",
        ["Settings_UpToDate"] = "已是最新版本。",
        ["Settings_NoUpdatePackage"] = "該版本沒有更新包，請前往發布頁下載完整安裝包。",
        ["Settings_UpdateFoundFmt"] = "發現新版本 {0}（{1}更新包 {2}）。",
        ["Settings_UpdateFoundUpToFmt"] = "發現新版本 {0}（{1}只下載有變化的檔案，最多 {2}）。",
        ["Settings_UpdateFoundSourceFmt"] = "發現新版本 {0}（{1}）。",
        ["Settings_UpdateFoundNoSizeFmt"] = "發現新版本 {0}。",
        ["Settings_CheckUpdateFailed"] = "檢查更新失敗: {0}",
        ["Settings_ConfirmUpdateTitle"] = "更新 OK腳本管家",
        ["Settings_ConfirmUpdateBusy"] = "更新到 {0} 後 OK腳本管家 會自動重啟，正在執行的專案和佇列將被停止。是否繼續？",
        ["Settings_ConfirmUpdateIdle"] = "更新到 {0} 後 OK腳本管家 會自動重啟。是否繼續？",
        ["Settings_ReplacingFiles"] = "正在取代檔案...",
        ["Settings_UpdateRestarting"] = "更新完成，正在重啟...",
        ["Settings_UpdateFailed"] = "更新失敗: {0}",
        ["Settings_NoReleaseNotes"] = "（此版本沒有更新說明）",

        // Install Dialog & Main Runtime
        ["Install_TitleFmt"] = "安裝 {0}",
        ["Install_FetchingVersion"] = "正在取得版本資訊...",
        ["Install_Failed"] = "安裝失敗",
        ["Install_Cancelling"] = "正在取消...",
        ["Install_GitHubSlow"] = "依目前速度，從 GitHub 下載還需超過 1 小時。要改用其他下載方式嗎？",
        ["Install_GitHubFailed"] = "GitHub 下載失敗。要嘗試其他下載方式嗎？",
        ["Install_SwitchHint"] = "在瀏覽器中開啟其他下載來源後，將停止目前的下載。",
        ["Install_BuyCdk"] = "購買 Mirror醬 CDK",
        ["Install_OpenMirror"] = "開啟 Mirror醬",
        ["Install_KeepDownloading"] = "繼續從 GitHub 下載",
        ["Main_StateReadFailed"] = "無法讀取 state.json，原始檔案未變更。請關閉正在使用檔案的程式，檢查讀取權限和 JSON 格式後重新啟動管家。",
        ["Main_StartedLog"] = "{0} {1} 已啟動（{2}），已新增 {3} 個專案。",
        ["Main_DetectedAppOne"] = "自動偵測到已安裝專案「{0}」。",
        ["Main_DetectedAppMany"] = "自動偵測到 {0} 個已安裝專案。",
        ["Main_UpdatedFromTo"] = "{0} 已從 v{1} 更新到 v{2}。",
        ["Main_ProjectAdded"] = "已新增專案「{0}」。",
        ["Main_AppUpdateFound"] = "發現 {0} 新版本 {1}，可在「關於」中更新。",
        ["Main_CheckingLatest"] = "正在檢查最新版本...",
        ["Main_CheckingProjectUpdate"] = "正在檢查「{0}」更新...",
        ["Main_NewVersionDetail"] = "發現新版本: {0}（{1}）",
        ["Main_UpToDateVersion"] = "已是最新版本（{0}）",
        ["Main_CheckUpdateFailedStatus"] = "{0}: 檢查更新失敗。",
        ["Main_InstallingProject"] = "正在安裝「{0}」...",
        ["Main_UpdatingTo"] = "正在更新到 {0}...",
        ["Main_InstallingDeps"] = "正在安裝相依套件...",
        ["Main_IncrementalUpdatingTo"] = "正在增量更新到 {0}...",
        ["Main_PreparingDownload"] = "準備下載 {0}...",
        ["Main_InstalledVersion"] = "已安裝 {0}",
        ["Main_ProjectReady"] = "「{0}」已就緒（{1}）。",
        ["Main_InstallCancelled"] = "已取消安裝。",
        ["Main_InstallCancelledStatus"] = "{0}: 已取消安裝。",
        ["Git_PreviousCommit"] = "目前的 Git 提交與更新前相同（{0}）。",
        ["Git_InstallStalled"] = "更新程序連續 {0} 分鐘沒有讀寫或運算進度，已停止。",
        ["Git_InstallTimeout"] = "佇列前自動安裝已達此專案的 {0} 分鐘時限，已停止。",
        ["Git_InstallExitUnconfirmed"] = "未能確認更新程序已結束。請先核對程序與本機儲存庫。",
        ["Git_RecoveryUnconfirmed"] = "未能確認 Git 已還原。請核對目前的分支和提交後再執行。",
        ["Git_CheckDependencies"] = "虛擬環境可能已變更，請檢查相依性後再執行。",
        ["Git_RepairPending"] = "上次更新未完成",
        ["Git_RepairButton"] = "修復",
        ["Git_RepairTip"] = "核對目前版本，補齊上次未完成的子模組或相依套件。",
        ["Git_RepairBusy"] = "此 Git 目錄正在使用，請等專案結束後再修復。",
        ["Git_RepairInputs"] = "安裝設定或相依套件檔案已變更，請先核對本機變更。",
        ["Git_RepairModules"] = "有子模組尚未就緒，請檢查其設定、版本與本機變更。",
        ["Git_RepairChecking"] = "正在檢查上次未完成的更新",
        ["Git_RepairNotSaved"] = "無法儲存更新中斷記錄。請檢查設定檔是否可寫。",
        ["Git_CheckoutChanged"] = "Git 分支、提交或檔案狀態與預期不符。",
        ["Main_InstallFailedFmt"] = "安裝失敗: {0}",
        ["Main_InstallFailedStatus"] = "{0}: 安裝失敗。",
        ["Main_RunningInMode"] = "正在{0}中執行...",
        ["Main_StartedInMode"] = "已啟動「{0}」（{1}）。",
        ["Main_ManuallyStopped"] = "執行已取消。",
        ["Main_ErrorFmt"] = "錯誤: {0}",
        ["Handoff_AlreadyForeground"] = "遊戲視窗已在前景。",
        ["Handoff_LeftAlone"] = "保留目前的前景視窗，由助手檢查遊戲是否就緒。",
        ["Handoff_Activated"] = "已將遊戲切換至前景。",
        ["Handoff_NotConfirmed"] = "未確認遊戲已切換至前景，由助手檢查遊戲是否就緒。",
        ["Handoff_ClientChanged"] = "原遊戲視窗已結束或發生變化，助手未啟動。",
        ["Main_ExitedWithCode"] = "已結束（結束碼 {0}）。",
        ["Main_StoppingProcessTree"] = "正在結束處理程序樹...",
        ["Main_QueueAllAlreadyDone"] = "佇列中的所有專案均已完成，無需重複執行。",
        ["Main_QueueRunningCount"] = "正在執行佇列，共 {0} 個專案...",
        ["Main_QueueSkipBusy"] = "佇列略過：專案正忙或已在執行。",
        ["Main_QueueSkipNotInstalled"] = "佇列略過：專案尚未安裝。",
        ["Main_QueueSkipNoTarget"] = "佇列略過：未選擇執行目標（請先選擇桌面工作階段或模擬器執行個體）。",
        ["Main_TargetUnselected"] = "未選擇",
        ["Main_QueueTaskPart"] = "任務 {0}，",
        ["Main_QueueTaskResizePart"] = "任務 {0}，解析度 {1}，",
        ["Main_QueueExecutingItem"] = "佇列執行中（{0}{1}{2}）...",
        ["Main_QueueStatusExecuting"] = "正在執行「{0}」（{1}{2}{3}）...",
        ["Main_QueueStartingEmulator"] = "佇列執行中（{0}正在啟動模擬器 {1}...）",
        ["Main_QueueStatusStartingEmulator"] = "正在啟動模擬器 {0}（用於「{1}」）...",
        ["Main_QueueStoppingEmulator"] = "佇列執行中（{0}正在關閉模擬器 {1}...）",
        ["Main_ExitCodeFmt"] = "結束碼 {0}",
        ["Main_ExecFailedFmt"] = "執行失敗（{0}，結束碼 {1}）。",
        ["Main_Stopped"] = "已停止。",
        ["Main_CompletedAllTargets"] = "已完成全部 {0} 個執行目標。",
        ["Main_CompletedExit0"] = "已完成（結束碼 0）。",
        ["Main_ExecFailed"] = "執行失敗。",
        ["Main_QueueTimeoutMsg"] = "執行超過 {0} 分鐘，已終止並跳過。",
        ["Main_QueueStopped"] = "佇列已停止。",
        ["Main_QueueFilteredTarget"] = "按本次命令列條件略過 {0}。",
        ["Main_ProjectList"] = "本次指定 {0} 個專案",
        ["Main_ProjectListMissing"] = "專案「{0}」未加入或已移除，本次未啟動。",
        ["Main_ProjectCardMissing"] = "「{0}」未啟動，未載入專案卡片。請檢查專案清單。",
        ["Main_ProjectCardDuplicate"] = "「{0}」未啟動，同一 ID 有多張卡片。請檢查重複項目。",
        ["Main_ProjectGameDay"] = "未繼續啟動助手，請核對遊戲日 {0} 和重新整理時間 {1}。",
        ["Main_ProjectListInvalid"] = "「{0}」未執行，請核對主桌面、每日任務、安裝目錄和唯一啟用的帳號。",
        ["Main_QueueFilteredCount"] = "本次按條件略過 {0} 個目標。",
        ["Reports_Incomplete"] = "未結束",
        ["Reports_CheckpointSummary"] = "已儲存 {0} 個目標的記錄，尚無整輪結果。",
        ["Main_QueueAllDone"] = "佇列已全部執行完成。",
        ["Main_QueuePartialFailed"] = "佇列執行完成，部分專案失敗。",
        ["Main_QueueStopping"] = "正在停止目前佇列任務...",
        ["Main_ChildRepairing"] = "正在修復子工作階段環境...",
        ["Main_ChildRepairDone"] = "子工作階段環境修復完成。",
        ["Main_ChildConnecting"] = "正在連線本機迴路 RDP 子工作階段並啟動代理...",
        ["Main_ChildConnected"] = "子工作階段已連線，執行代理已就緒。",
        ["HY_Binding"] = "請核對絕區零中國大陸服啟動器與頁面校準。",
        ["HY_Version"] = "米哈遊啟動器已變更，請核對官方版本。",
        ["HY_Window"] = "等待已綁定的米哈遊啟動器視窗",
        ["HY_Size"] = "等待已校準的視窗尺寸和縮放",
        ["HY_Selected"] = "請在米哈遊啟動器中選擇絕區零中國大陸服",
        ["HY_Start"] = "未確認絕區零頁面和唯一的「開始遊戲」按鈕",
        ["HY_Dx12"] = "未能確認 DX12 選項保持未勾選，已保留原設定",
        ["HY_Changed"] = "啟動器或桌面輸入已變化，未點選。",
        ["HY_Idle"] = "等待啟動器就緒和桌面閒置",
        ["HY_Visible"] = "等待米哈遊啟動器在前景完整顯示",
        ["HY_Client"] = "等待米哈遊啟動器開啟絕區零",
        ["HY_Capture"] = "無法讀取啟動器畫面，未點選。",
        ["HY_Stale"] = "啟動器複核逾時，未點選。",
        ["AP_MultipleFmt"] = "藍色星原同一安裝目錄登記了 {0} 和 {1} 兩個版本，未切換啟動器。",
        ["AP_Registration"] = "藍色星原舊啟動器已移除，未找到同一安裝目錄的官方版本登記。",
        ["AP_Conflict"] = "藍色星原啟動器的目錄、版本或執行中程序與安裝登記不一致，請核對綁定。",
        ["AP_Signature"] = "藍色星原啟動器的簽章、檔案版本或路徑未通過驗證。",
        ["AP_ResolvedFmt"] = "藍色星原本次使用已驗證簽章的官方啟動器 {0}，保留原綁定。",
        ["AP_Shell"] = "等待藍色星原啟動器顯示可用控制項",
        ["AP_Retiring"] = "藍色星原舊啟動器未啟動遊戲，嘗試正常退出啟動器。",
        ["AP_Reopened"] = "藍色星原舊啟動器群組已全部退出，已重新開啟官方啟動器一次。",
        ["AP_Retained"] = "無法確認藍色星原啟動器、更新或桌面狀態，已停止本次復原。",
        ["AP_TimeoutFmt"] = "藍色星原啟動逾時。{0}{1}",
        ["AP_Calling"] = "啟動呼叫尚未返回，請先檢查啟動器。",
        ["AP_Returned"] = "啟動呼叫已返回，未觀察到遊戲程序。",
        ["AP_Running"] = "已觀察到遊戲程序，視窗尚未就緒。",
        ["AP_Window"] = "已觀察到遊戲視窗，尚未連續確認。",
        ["AP_Missing"] = "曾觀察到遊戲程序，最後未見，結束待確認。",
        ["AP_Exited"] = "原遊戲程序已結束，未確認穩定視窗。",
        ["AP_Covered"] = "呼叫前啟動控制項中心被其他視窗遮擋。",
        ["HY_NoControls"] = "米哈遊啟動器缺少可用控制項，遊戲頁未確認",
        ["HY_Page"] = "等待米哈遊啟動器確認目標遊戲頁",
        ["HY_PagePending"] = "米哈遊啟動器尚未傳回開啟或選頁結果",
        ["HY_StartPending"] = "開始遊戲請求尚未傳回",
        ["HY_UpdatePending"] = "更新請求尚未傳回",
        ["HY_ProcessOnly"] = "已偵測到遊戲程序，尚未發現相符視窗",
        ["HY_WindowOnly"] = "遊戲視窗尚未穩定",
        ["HY_HostTimeoutFmt"] = "米哈遊啟動逾時，已略過此項（{0}）。",
        ["HY_TimeoutFmt"] = "絕區零啟動逾時，已略過此項（{0}）。",
        ["NTE_Client"] = "已按下「開始遊戲」，但未等到異環遊戲視窗。",
        ["NTE_Changed"] = "未能確認異環啟動器按鈕可安全點選。",
        ["NTE_UpdateSent"] = "已點選「開始更新」，尚未確認異環可以啟動。請核對更新進度。",
        ["NTE_Version"] = "異環啟動器檔案指紋不符，請核對官方版本並更新綁定。",
        ["NTE_TimeoutFmt"] = "{0}本次啟動逾時，已略過此項。",
        ["SP_TimeoutFmt"] = "白銀之城啟動逾時，已略過此項。{0}{1}",
        ["SP_Inspecting"] = "啟動器檢查未回應，尚未點選「開始遊戲」。",
        ["SP_Button"] = "尚未確認可用的「開始遊戲」按鈕，未點選。",
        ["SP_Waiting"] = "啟動器顯示「等待中」，未點選「開始遊戲」。請先核對遊戲與更新狀態，閒置時退出啟動器再重試。",
        ["SP_Closing"] = "上次的白銀之城啟動器仍在結束中，未重新啟動或點選。",
        ["SP_Retiring"] = "白銀之城舊啟動器持續等待，已要求正常結束，正在確認。",
        ["SP_Reopened"] = "已確認白銀之城舊程序結束，已從官方入口重新開啟一次。",
        ["SP_Retained"] = "未確認白銀之城舊啟動器閒置或簽章一致，保留原視窗。",
        ["SP_Changed"] = "白銀之城恢復時視窗、程序或輸入已變更，未繼續操作。",
        ["SP_CloseRequested"] = "已要求結束本次開啟的白銀之城啟動器，尚未確認結束。",
        ["SP_Kept"] = "未要求結束白銀之城啟動器。",
        ["SP_Dialog"] = "未點選「開始遊戲」，正在等待啟動器對話方塊關閉。",
        ["SP_Update"] = "未點選「開始遊戲」，正在等待官方更新完成。",
        ["SP_Existing"] = "本次未點選「開始遊戲」，既有用戶端尚未通過視窗複查。",
        ["SP_Verifying"] = "「開始遊戲」點選前複查未完成，未點選。",
        ["SP_Idle"] = "桌面尚未連續閒置 4.2 秒，未點選「開始遊戲」。",
        ["SP_Pressing"] = "「開始遊戲」點選過程中斷，結果未確認。請先檢查用戶端。",
        ["SP_Client"] = "已點選一次「開始遊戲」，尚未確認遊戲視窗就緒。",
        ["SP_OtherWindow"] = "逾時時前景視窗與觀察到的啟動器視窗不同。",
        ["WG_DailyOnly"] = "NIKKE 國服僅支援整套每日任務。參數不受支援，本次未啟動。",
        ["WG_Binding"] = "請核對國服 WeGame 專頁入口和啟動按鈕設定。",
        ["WG_Version"] = "WeGame 檔案已變更，請核對官方版本。",
        ["WG_Ocr"] = "請核對同版本管理器代理與 Windows 簡體中文光學字元辨識元件。",
        ["WG_Window"] = "等待國服 WeGame 專頁視窗",
        ["WG_Size"] = "等待 WeGame 恢復已驗證的尺寸和縮放",
        ["WG_Selected"] = "等待勝利女神國服首頁和 QQ 渠道標誌",
        ["WG_Controls"] = "WeGame 按鈕層級或位置與已核頁面不符。",
        ["WG_Attention"] = "未確認唯一啟動按鈕，或 WeGame 顯示登入、更新等提示。",
        ["WG_Stale"] = "WeGame 控制項複核逾時，未點擊。",
        ["WG_UpdateCheck"] = "正在核對 WeGame 更新按鈕和下載大小",
        ["WG_Updating"] = "WeGame 正在更新，等待原專頁恢復啟動",
        ["WG_UpdateSent"] = "已請求 WeGame 更新，請核對進度",
        ["WG_ResourceRestart"] = "已核實資源更新和原用戶端退出，等待 WeGame",
        ["WG_ResourceReady"] = "用戶端資源檢查完成，等待助手啟動",
        ["WG_ResourceInput"] = "桌面輸入尚未釋放，請等資源檢查結束後重試。",
        ["WG_ResourceStop"] = "未能核實資源進度或用戶端，未啟動助手",
        ["WG_Start"] = "等待 WeGame 顯示可用的「啟動」按鈕",
        ["WG_Changed"] = "WeGame 視窗、頁面或桌面輸入已變更，未點擊。",
        ["WG_Idle"] = "等待 WeGame 視窗可用和桌面閒置",
        ["WG_Visible"] = "等待 WeGame 在前景顯示且無遮擋",
        ["WG_Client"] = "等待確認 WeGame 啟動的國服用戶端",
        ["WG_Background"] = "遊戲已啟動，但不在前景，尚未交給助手",
        ["WG_Capture"] = "無法讀取 WeGame 視窗，未點擊。",
        ["WG_TimeoutFmt"] = "WeGame 逾時，已略過此項（{0}）。",
        ["EF_Binding"] = "請核對終末地的官方啟動器和頁面設定。",
        ["EF_Version"] = "終末地啟動器已變更，請核對官方版本。",
        ["EF_Window"] = "等待終末地啟動器主視窗",
        ["EF_Size"] = "等待終末地啟動器恢復已驗證的尺寸和縮放",
        ["EF_Selected"] = "等待選取終末地並顯示遊戲標題",
        ["EF_Start"] = "等待終末地唯一可用的開始遊戲按鈕",
        ["EF_Changed"] = "終末地視窗或桌面輸入已變更，未點擊。",
        ["EF_Idle"] = "等待終末地啟動器可用和桌面閒置",
        ["EF_Hung"] = "終末地啟動器暫時無回應",
        ["EF_Reopened"] = "原啟動器已結束，已重新開啟終末地官方啟動器。",
        ["EF_Recovered"] = "已確認終末地遊戲視窗就緒。",
        ["EF_Visible"] = "等待終末地啟動器在前景顯示且無遮擋",
        ["EF_Client"] = "等待官方啟動器開啟終末地",
        ["EF_Capture"] = "無法讀取終末地啟動器畫面，未點擊。",
        ["EF_TimeoutFmt"] = "終末地逾時，已略過此項（{0}）。",
        ["Main_ChildDisconnectError"] = "子工作階段中斷連線異常，工作結果不變。",
        ["Main_ChildDisconnectWithFailures"] = "有工作失敗，子工作階段中斷連線異常。",
        ["Main_ChildDisconnectAfterStop"] = "工作已停止，子工作階段中斷連線異常。",
        ["Main_ChildDisconnected"] = "子工作階段已中斷連線。",

        // Notifications
        ["Nav_Notifications"] = "訊息通知",
        ["Notify_Title"] = "訊息通知",
        ["Notify_Subtitle"] = "執行結束後把結果推送到手機、信箱或群組。",
        ["Notify_WhenTitle"] = "何時通知",
        ["Notify_QueueRuns"] = "佇列執行結束後",
        ["Notify_SingleRuns"] = "單個專案執行結束後",
        ["Notify_ProjectStart"] = "每個專案開始執行時",
        ["Notify_ProjectStartTip"] = "佇列或專案卡片的「執行」按鈕開始執行專案時也推送一則通知（「開啟」不推送），不受傳送條件限制",
        ["Notify_StartTitle"] = "{0}：{1} · 開始執行",
        ["Notify_StartLine"] = "「{0}」開始執行",
        ["Notify_TriggerLabel"] = "發送條件",
        ["Notify_TriggerAlways"] = "每次都發送",
        ["Notify_TriggerProblems"] = "失敗或發現問題時",
        ["Notify_TriggerFailures"] = "僅失敗時",
        ["Notify_DetailedReport"] = "發送詳細報告",
        ["Notify_DetailedReportDesc"] = "郵件和 Discord 會附帶每個專案帶截圖的 HTML 執行報告；PushPlus 發送 HTML 匯總。",
        ["Notify_ChannelsTitle"] = "通知管道",
        ["Notify_ChannelsDesc"] = "可新增多個管道。金鑰和密碼僅儲存在本機。",
        ["Notify_AddChannel"] = "新增",
        ["Notify_NoChannels"] = "還沒有通知管道。選擇類型後點擊「新增」。",
        ["Notify_Test"] = "發送測試",
        ["Notify_Delete"] = "刪除",
        ["Notify_Testing"] = "正在發送…",
        ["Notify_TestOk"] = "測試訊息已發送。",
        ["Notify_TestFailed"] = "發送失敗：{0}",
        ["Notify_TestTitle"] = "{0} 測試通知",
        ["Notify_TestBody"] = "收到這則訊息說明通知管道設定正確。（{0}）",
        ["Notify_SentLog"] = "已推送通知：{0}",
        ["Notify_SendFailedLog"] = "推送通知失敗（{0}）：{1}",
        ["Notify_ShowSecrets"] = "顯示金鑰",
        ["Notify_FieldName"] = "名稱",
        ["Notify_FieldUrl"] = "Webhook 位址",
        ["Notify_FieldSendKey"] = "SendKey",
        ["Notify_FieldToken"] = "Token",
        ["Notify_FieldTopic"] = "群組編碼（選填）",
        ["Notify_FieldSecret"] = "加簽金鑰（選填）",
        ["Notify_FieldDeviceKey"] = "裝置 Key",
        ["Notify_FieldBarkServer"] = "伺服器（選填）",
        ["Notify_FieldSmtpPreset"] = "信箱類型",
        ["Notify_FieldSmtpHost"] = "SMTP 伺服器",
        ["Notify_FieldSmtpPort"] = "連接埠",
        ["Notify_FieldSmtpUser"] = "寄件信箱",
        ["Notify_FieldSmtpPassword"] = "授權碼 / 密碼",
        ["Notify_FieldSmtpTo"] = "收件信箱（留空則寄給自己）",
        ["Notify_FieldMethod"] = "請求方法",
        ["Notify_FieldHeaders"] = "請求標頭（JSON）",
        ["Notify_FieldTemplate"] = "訊息範本",
        ["Notify_SmtpPresetQQ"] = "QQ 信箱",
        ["Notify_SmtpPreset163"] = "163 信箱",
        ["Notify_SmtpPresetCustom"] = "其他",
        ["Notify_Type_System"] = "系統通知",
        ["Notify_Type_Smtp"] = "郵件（SMTP）",
        ["Notify_Type_ServerChan"] = "Server醬",
        ["Notify_Type_PushPlus"] = "PushPlus",
        ["Notify_Type_WeCom"] = "企業微信機器人",
        ["Notify_Type_DingTalk"] = "釘釘機器人",
        ["Notify_Type_Feishu"] = "飛書機器人",
        ["Notify_Type_Bark"] = "Bark",
        ["Notify_Type_Discord"] = "Discord",
        ["Notify_Type_CustomWebhook"] = "自訂 Webhook",
        ["Notify_Hint_System"] = "在本機彈出 Windows 通知。",
        ["Notify_Hint_Smtp"] = "QQ/163 信箱需在信箱設定中開啟 SMTP 服務，並填寫產生的授權碼（不是登入密碼）。",
        ["Notify_Hint_ServerChan"] = "在 sct.ftqq.com 取得 SendKey，也支援 Server醬³（sctp 開頭）。",
        ["Notify_Hint_PushPlus"] = "在 pushplus.plus 取得 token。",
        ["Notify_Hint_WeCom"] = "群組機器人 Webhook 位址：https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=…",
        ["Notify_Hint_DingTalk"] = "機器人 Webhook 位址。若安全設定選擇了「加簽」，請填寫 SEC 開頭的金鑰。",
        ["Notify_Hint_Feishu"] = "自訂機器人 Webhook 位址。若開啟了簽名校驗，請填寫金鑰。",
        ["Notify_Hint_Bark"] = "Bark App 中的裝置 Key。伺服器留空則使用 https://api.day.app。",
        ["Notify_Hint_Discord"] = "頻道設定 → 整合 → Webhook → 複製 Webhook 位址。",
        ["Notify_Hint_CustomWebhook"] = "可用佔位符：{title} {content} {markdown} {html} {short} {outcome} {datetime} {date} {time}",
        ["Notify_FieldOneBotUrl"] = "HTTP API 位址",
        ["Notify_FieldAccessToken"] = "Access Token（選填）",
        ["Notify_FieldQqUsers"] = "私聊 QQ 號",
        ["Notify_FieldQqGroups"] = "QQ 群號",
        ["Notify_Type_OneBot"] = "QQ 機器人（OneBot）",
        ["Notify_Hint_OneBot"] = "請在 NapCat、LLOneBot 或 Lagrange 中開啟 OneBot v11 HTTP 服務，填寫完整位址和數字 QQ 號或群號，多個號碼用逗號分隔。此管道不支援直接使用 QQ 開放平台的應用程式憑證。",
        ["Notify_OneBotInvalidUrl"] = "請填寫 OneBot v11 服務的完整 HTTP 或 HTTPS 位址，例如 http://127.0.0.1:3000。",
        ["Notify_OneBotInvalidRecipient"] = "請填寫數字 QQ 號或群號。OneBot v11 管道不支援 QQ 開放平台的 OpenID。",
        ["Notify_OneBotInvalidResponse"] = "回應內容異常，請確認位址指向 OneBot v11 HTTP 服務。",
        ["Notify_OneBotRequestFailed"] = "請檢查 OneBot HTTP 服務和存取權杖（{0}）。",

        // Scheduling
        ["Nav_Scheduling"] = "任務計畫",
        ["Queue_EditSchedule"] = "任務計畫…",
        ["Sched_Groups"] = "我的計畫",
        ["Sched_GroupsHint"] = "新增計畫，選擇依時間點或依步驟執行。計畫與手動佇列分別儲存。",
        ["Sched_AddGroup"] = "＋ 新增計畫",
        ["Sched_GroupName"] = "計畫 {0}",
        ["Sched_DefaultGroup"] = "原定時佇列",
        ["Sched_GroupPlaceholder"] = "計畫名稱",
        ["Sched_Members"] = "＋ 選擇任務",
        ["Sched_EmptyGroup"] = "尚未選擇任務",
        ["Sched_RemoveGroup"] = "刪除計畫",
        ["Sched_ConfirmRemove"] = "刪除計畫「{0}」及所有步驟和時間點？專案與檔案都會保留。",
        ["Sched_Once"] = "每天成功一次",
        ["Sched_Every"] = "每次都執行",
        ["Sched_AddTime"] = "＋ 新增時間點",
        ["Sched_EnableTime"] = "啟用此時間點",
        ["Sched_RemoveTime"] = "刪除時間點",
        ["Sched_LastPower"] = "當天只有最後一個有效時間點的任務全部結束後才執行電源操作。",
        ["Sched_GroupHelp"] = "選擇任務並啟用時間點。{0}",
        ["Sched_ManualHint"] = "可在同一天重複執行已勾選的專案。任務計畫不受影響。",
        ["Sched_RemoveSuccessful"] = "執行結束後自動移出佇列中全部目標均成功的專案",
        ["Plan_Follow"] = "跟隨專案卡片",
        ["Plan_FollowTarget"] = "位置跟隨專案卡片",
        ["Plan_TargetMissingLabel"] = "{0} 無法使用，請重新選擇",
        ["Plan_TargetMissing"] = "計畫中選擇的執行位置無法使用，請在「任務計畫」中重新選擇。",
        ["Plan_Step"] = "第 {0} 步",
        ["Plan_Timeline"] = "依時間點",
        ["Plan_Sequence"] = "依步驟",
        ["Plan_On"] = "已啟用",
        ["Plan_Paused"] = "已暫停",
        ["Plan_Run"] = "▶ 立即執行",
        ["Plan_Parallel"] = "並行執行",
        ["Plan_AddStep"] = "＋ 新增步驟",
        ["Plan_Up"] = "上移一步",
        ["Plan_Down"] = "下移一步",
        ["Plan_DeleteRow"] = "刪除此列",
        ["Plan_TimelineHint"] = "同一時間點選擇的任務同時啟動，不等待上一列。相同專案或同一模擬器實例會依序執行。",
        ["Plan_SequenceHint"] = "同一步的任務並行，全部結束後進入下一步。同一模擬器實例依序執行。用 ↑ ↓ 調整順序。",
        ["Plan_Off"] = "自動觸發已關閉。將啟動方式改為「依任務計畫執行」後才會按時執行。",
        ["Plan_NoActive"] = "暫無有效時間點。請啟用計畫、選擇任務並開啟對應時間。",
        ["Plan_TargetsChanged"] = "所選模擬器已變更或無法使用，請檢查專案的執行位置後重試。",
        ["Plan_Busy"] = "目前有任務執行，請結束後再手動啟動計畫。",
        ["Plan_Shared"] = "共用模擬器 · 依序執行",
        ["Plan_EmptyPicker"] = "請先在專案管理中新增專案",
        ["Queue_RunPlan"] = "執行計畫",
        ["Queue_AllSlots"] = "按時間順序執行全部已啟用任務",
        ["Queue_NoPlans"] = "暫無計畫",
        ["Queue_NoTasks"] = "未設定任務",
        ["Queue_ManagePlans"] = "管理任務計畫…",
        ["Sched_Title"] = "任務計畫",
        ["Sched_Subtitle"] = "為每個時間點指定任務，或編排依序執行的步驟。",
        ["Sched_Advanced"] = "進階模式",
        ["Sched_AdvancedDesc"] = "關閉時，每天在一個時間執行「專案管理」中的目前佇列。開啟後可編排多個計畫、時間點和步驟，到點改為執行這些計畫。",
        ["Sched_KeptPlans"] = "已保留 {0} 個進階計畫，關閉進階模式期間不會執行。",
        ["Sched_SimpleSubtitle"] = "每天到點執行「專案管理」中的佇列。",
        ["Sched_SimpleTime"] = "每天執行時間",
        ["Sched_SimpleTimeDesc"] = "到點時依「專案管理」目前加入佇列的專案、順序和任務執行。",
        ["Sched_SimpleEnable"] = "啟用 {0}",
        ["Sched_SimplePaused"] = "原計畫的時間已保留，但尚未啟用：它原本未啟用，或者目前佇列與原計畫不同。請先檢查「專案管理」中的佇列，再點擊下方的啟用按鈕。",
        ["Sched_SimpleAmbiguous"] = "無法從已保留的進階計畫中確定唯一的執行時間，目前不會自動執行。請在下方選擇時間，或開啟進階模式繼續使用原計畫。",
        ["Sched_SimpleChoose"] = "請在下方選擇每天執行時間。",
        ["Sched_SimpleCatchUpDesc"] = "管家未開啟，或電腦關機、睡眠時錯過執行時間，會在開啟管家或電腦恢復後依當時的佇列補跑一次，超過時限則略過。",
        ["Sched_NextRunLabel"] = "下次啟動",
        ["Sched_NoTimesHint"] = "按下執行按鈕啟動佇列。開啟管家時不會自動執行。",
        ["Sched_Today"] = "今天",
        ["Sched_Tomorrow"] = "明天",
        ["Sched_DayLong_Monday"] = "週一",
        ["Sched_DayLong_Tuesday"] = "週二",
        ["Sched_DayLong_Wednesday"] = "週三",
        ["Sched_DayLong_Thursday"] = "週四",
        ["Sched_DayLong_Friday"] = "週五",
        ["Sched_DayLong_Saturday"] = "週六",
        ["Sched_DayLong_Sunday"] = "週日",
        ["Sched_InUnderMinute"] = "不到 1 分鐘後",
        ["Sched_InMinutes"] = "{0} 分鐘後",
        ["Sched_InHoursMinutes"] = "{0} 小時 {1} 分鐘後",
        ["Sched_InDaysHours"] = "{0} 天 {1} 小時後",
        ["Sched_DetailWakeAt"] = "{0} 喚醒電腦",
        ["Sched_DetailThen"] = "完成後：{0}",
        ["Sched_DetailThenNothing"] = "完成後電腦保持開啟",
        ["Sched_QueueSummaryNext"] = "下次執行：{0}",
        ["Sched_QueueSummaryManual"] = "未設定自動執行",
        ["Sched_QueueSummaryAuto"] = "自動執行：{0}",
        ["Sched_WarnQueueEmpty"] = "佇列為空。請在專案卡片上選擇要執行的任務，否則自動執行時無事可做。",
        ["Sched_WarnWakeTimersOff"] = "Windows 喚醒計時器已關閉，電腦不會為定時執行而喚醒。請在下方「喚醒電腦」中開啟。",
        ["Sched_WarnShutdownWake"] = "關機後的電腦無法被定時喚醒。如需為下次定時執行喚醒，請選擇「睡眠」或「休眠」。",
        ["Sched_DailyTimeLabel"] = "啟動時間",
        ["Sched_TimesTitle"] = "依任務計畫執行",
        ["Sched_TimesDesc"] = "可在 {0} 喚醒電腦，{1} 啟動任務。{2}",
        ["Sched_MissedCaughtUp"] = "錯過的時間點會在 {0} 小時內補跑。",
        ["Sched_MissedSkipped"] = "錯過的時間點不補跑。",
        ["Sched_CatchUpTitle"] = "補跑錯過的時間點",
        ["Sched_CatchUpDesc"] = "適用於所有計畫。管家未開啟，或電腦關機、睡眠時錯過的時間點，會在開啟管家或電腦恢復後補跑。每個計畫只補跑最近一次，超過時限則跳過。",
        ["Sched_CatchUpHour"] = "錯過 1 小時以內",
        ["Sched_CatchUpHours"] = "錯過 {0} 小時以內",
        ["Sched_CatchUpLog"] = "{0} 已請求補跑錯過的定時任務。",
        ["Sched_AutoRunTitle"] = "佇列啟動方式",
        ["Sched_AutoRunDesc"] = "每天最多自動執行一次，以設定中的「每日重新整理時間」為準。",
        ["Sched_WakeTitle"] = "喚醒電腦",
        ["Sched_WakeDesc"] = "在每次定時執行前，把電腦從睡眠或休眠中喚醒。",
        ["Sched_WakeLeadLabel"] = "喚醒時間",
        ["Sched_MinutesBefore"] = "執行前 {0} 分鐘",
        ["Sched_WakeTimersOn"] = "✓ 目前電源計劃已允許 Windows 喚醒計時器。",
        ["Sched_WakeTimersOff"] = "目前電源計劃已關閉 Windows 喚醒計時器，電腦不會被喚醒。",
        ["Sched_WakeTimersImportant"] = "目前電源計劃只允許「重要的喚醒計時器」，電腦可能不會被喚醒。",
        ["Sched_WakeTimersUnknown"] = "無法讀取 Windows 喚醒計時器設定。",
        ["Sched_WakeTimersEnableBtn"] = "允許喚醒計時器",
        ["Sched_WakeTimersEnableFailed"] = "無法開啟喚醒計時器: {0}",
        ["Sched_WakeSyncFailed"] = "無法設定喚醒任務: {0}",
        ["Sched_WakeNote"] = "在已登入 Windows 時，可從睡眠和休眠中喚醒；已關機的電腦無法喚醒。部分電腦還需在 BIOS 中允許定時喚醒。",
        ["Sched_Parallel"] = "佇列並行設定",
        ["Sched_ParallelDesc"] = "適用於專案管理中的佇列，包括每天定時執行。進階計畫依每列的專案並行執行。",
        ["Sched_ParallelHint"] = "只要專案包含未勾選的執行位置，整個專案就會在並行工作結束後依序執行。設定從下次佇列開始生效。",
        ["Main_ParallelRunning"] = "並行執行中 · {0}",
        ["Sched_AfterTitle"] = "佇列完成後",
        ["Sched_AfterDesc"] = "佇列中的所有專案執行完畢後，電腦要做什麼。",
        ["Sched_Power_None"] = "不操作",
        ["Sched_Power_Sleep"] = "睡眠",
        ["Sched_Power_Hibernate"] = "休眠",
        ["Sched_Power_Shutdown"] = "關機",
        ["Sched_HintSleep"] = "低耗電，幾秒即可恢復。搭配「喚醒電腦」可在下次定時自動喚醒執行。",
        ["Sched_HintSleepUnavailable"] = "這台電腦未回報支援睡眠，可能無法進入睡眠。",
        ["Sched_HintModernStandby"] = "這台電腦使用新式待命：將關閉螢幕並進入待命。",
        ["Sched_HintHibernate"] = "把目前狀態儲存到硬碟後斷電；仍可為下次定時執行喚醒。",
        ["Sched_HintHibernateUnavailable"] = "這台電腦未開啟休眠（以系統管理員身分執行「powercfg /hibernate on」開啟），操作可能失敗。",
        ["Sched_HintShutdown"] = "關閉所有程式並關閉電腦。",
        ["Sched_CountdownLabel"] = "執行前等待",
        ["Sched_Seconds"] = "{0} 秒",
        ["Sched_Minutes"] = "{0} 分鐘",
        ["Sched_OnlyAfterAuto"] = "僅在自動執行後進行",
        ["Sched_OnlyAfterAutoDesc"] = "手動啟動佇列時不進行此操作，避免關掉你正在使用的電腦。",
        ["Sched_ExitOnSuccess"] = "佇列成功完成後結束 OK腳本管家",
        ["Sched_ExitOnSuccessDesc"] = "佇列中所有專案都成功完成後自動結束軟體；有專案失敗、手動停止或已觸發上方電源操作時不結束。",
        ["Sched_ExitOnSuccessLog"] = "佇列已全部成功完成，正在結束 OK腳本管家。",
        ["Sched_KeepAwake"] = "佇列執行時阻止電腦睡眠",
        ["Sched_KeepAwakeDesc"] = "防止執行途中電腦睡眠或關閉螢幕。不會修改電源設定。",
        ["Sched_CountdownTitle"] = "佇列已完成 · {0}",
        ["Sched_CountdownText"] = "電腦將在 {1} 秒後{0}。",
        ["Sched_CountdownRunNow"] = "立即{0}",
        ["Sched_PowerCancelledLog"] = "已取消佇列完成後的{0}。",
        ["Sched_PowerCountdownLog"] = "佇列已完成，{1} 秒後{0}（可取消）。",
        ["Sched_PowerCountdownToast"] = "{1} 秒後{0}。開啟 OK腳本管家 可取消。",
        ["Sched_PowerSkippedBusy"] = "已略過電源操作：倒數期間有任務開始執行。",
        ["Sched_PowerExecutingLog"] = "正在進行電源操作：{0}。",
        ["Sched_PowerFailed"] = "{0}失敗: {1}",
        ["Sched_SkippedBusyLog"] = "{0} 檢查時佇列忙，本次已略過。",
        ["Sched_SkippedPriorLog"] = "{0} 計畫日或目前遊戲日已有佇列成功記錄，本次已略過。",
        ["Sched_SkippedEmptyLog"] = "已略過 {0} 的定時執行：佇列為空。",
        ["Sched_SkippedDoneLog"] = "{0} 當天已有佇列成功記錄，本次已略過。",
        ["Sched_TriggeredLog"] = "{0} 已請求啟動定時佇列。",
    };
}
