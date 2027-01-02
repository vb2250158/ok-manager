namespace ScriptManager.Core.Localization;

internal static partial class Translations
{
    public static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // App & Navigation
        ["App_Name"] = "OK-Manager",
        ["App_Subtitle"] = "Script Manager & Child Session Isolation",
        ["App_WindowTitle"] = "OK-Manager v{0}",
        ["Nav_Scripts"] = "Projects",
        ["Nav_Reports"] = "Reports",
        ["Nav_Logs"] = "Live Logs",
        ["Nav_ChildSession"] = "Child Session",
        ["Nav_Emulator"] = "Emulators",
        ["Nav_Settings"] = "Settings",
        ["Nav_NewVersionBadge"] = "Update",

        ["Nav_About"] = "About",

        ["About_Title"] = "About",

        ["About_Subtitle"] = "Version, updates, website and community",

        ["About_Version"] = "Version",

        ["About_LinksTitle"] = "Links",
        ["About_LinkFailed"] = "Could not open this link. Copy it into your browser.\n{0}",

        ["About_Website"] = "Website & docs",

        ["About_Community"] = "Community",

        ["About_GitHub"] = "GitHub source code",

        ["About_Sponsor"] = "Sponsor on Afdian",

        // Common
        ["Common_Ready"] = "Ready",
        ["Common_Ok"] = "OK",
        ["Common_Cancel"] = "Cancel",
        ["Common_Close"] = "Close",
        ["Common_Save"] = "Save",
        ["Common_Clear"] = "Clear",
        ["Common_Refresh"] = "Refresh",
        ["Common_Back"] = "Back",
        ["Common_Select"] = "Select",
        ["Common_Enable"] = "Enable",
        ["Common_Start"] = "Start",
        ["Common_Stop"] = "Stop",
        ["Common_Unknown"] = "Unknown",
        ["Common_None"] = "None",
        ["Common_Yes64Bit"] = "Yes (64-bit)",
        ["Common_No"] = "No",
        ["Common_Enabled"] = "Enabled",
        ["Common_Disabled"] = "Disabled",
        ["Common_Connected"] = "Connected",
        ["Common_Disconnected"] = "Disconnected",
        ["Common_Connecting"] = "Connecting...",
        ["Common_ConnectionError"] = "Connection error",
        ["Common_MainDesktop"] = "Main Desktop",
        ["Common_ChildSession"] = "Child Session",
        ["Common_System"] = "System",

        // Projects / Scripts
        ["Scripts_Title"] = "Projects",
        ["Scripts_AddProjectBtn"] = "+ Add Built-in Project",
        ["Scripts_AddBtn"] = "Add Project",
        ["Scripts_AddBuiltInItem"] = "Built-in project…",
        ["Scripts_AddCustomItem"] = "Custom script…",
        ["Scripts_GroupQueued"] = "In queue · {0}",
        ["Scripts_GroupNotQueued"] = "Not in queue · {0}",
        ["Scripts_GroupDragHint"] = "Drag cards to reorder or drop them between the queue and not-in-queue sections",
        ["Scripts_DropToQueueHint"] = "Drop a project card here to add it to the queue",
        ["Scripts_DropToUnqueuedHint"] = "Drop a project card here to remove it from the queue",
        ["Scripts_QueueToggleName"] = "In queue",
        ["Scripts_CheckAllUpdates"] = "Check All Updates",
        ["Scripts_UpdateAllFmt"] = "Update All ({0})",
        ["Scripts_Loading"] = "Loading projects...",
        ["Scripts_EmptyTitle"] = "No projects added yet",
        ["Scripts_EmptyHint"] = "Add a built-in project to download, install and run it, or add your own script.",
        ["Scripts_BannerEmpty"] = "No projects added yet",
        ["Scripts_BannerCount"] = "{0} project(s) added",
        ["Scripts_BannerCountWithWarnings"] = "{0} project(s) added ({1} manifest warning(s)).",
        ["Scripts_QueueToggleTooltip"] = "Include in manual and scheduled queues. Turning this off keeps your settings.",
        ["Scripts_QueueTaskTooltip"] = "Task for manual and queued runs",
        ["Scripts_QueueInstanceTooltip"] = "Instance to run: one saved in the app. Default runs the instance the app is set to auto-run",
        ["Scripts_QueueBetterGiProfileTooltip"] = "BetterGI One-Dragon profile to run (from User/OneDragon). Default runs BetterGI's active profile",
        ["Scripts_ResolutionTooltip"] = "Resize game window before running the task",
        ["Scripts_SessionModeTooltip"] = "Choose where to open the UI and run tasks.",
        ["Scripts_DesktopSessionSingle"] = "PC Client (not emulator, single choice)",
        ["Scripts_PcClientMainDesktop"] = "PC Client · Main Desktop",
        ["Scripts_PcClientChildSession"] = "PC Client · Child Session",
        ["Scripts_EmulatorInstancesMulti"] = "Emulator Instances (multi-select, run in order)",
        ["Scripts_NoEmulatorOptionsHint"] = "No emulator instances detected. Open Emulators or click Refresh to scan.",
        ["Scripts_RunReport"] = "Run Report",
        ["Scripts_RunReportTooltip"] = "Open the latest run report with screenshots, stuck detection, and errors",
        ["Scripts_NoReportYet"] = "No run report yet: it is created when the project runs",
        ["Scripts_Uninstall"] = "Uninstall",
        ["Scripts_UninstallTooltip"] = "Remove the project with the option to delete installed files",
        ["Scripts_KeepFiles"] = "Keep files",
        ["Scripts_DeleteFiles"] = "Delete files",
        ["Scripts_RemoveKeepFiles"] = "Keeping files removes {0} and its queue settings from OK-Manager. Cached downloads and all files in this folder will be kept.\n\n{1}",
        ["Scripts_AddDialogTitle"] = "Add Built-in Project",
        ["Scripts_AddDialogSubtitle"] = "Projects OK-Manager can download, install and update for you",
        ["Scripts_SearchProjectsPlaceholder"] = "Search projects by name or description...",
        ["Scripts_NoMatchingProjects"] = "No matching projects found.",
        ["Scripts_AllProjectsAdded"] = "All available projects have been added.",
        ["Scripts_ChooseSourceTitle"] = "Choose Source",
        ["Scripts_ChooseSourceSubtitle"] = "Where should {0} be installed from? Selecting a download source starts installation immediately.",
        ["Scripts_CdkDialogTitle"] = "Enter MirrorChyan CDK",
        ["Scripts_CdkDialogSubtitle"] = "{0} downloads and updates via MirrorChyan and requires a valid CDK. One CDK works for all MirrorChyan projects and is stored locally only.",
        ["Scripts_CdkPlaceholder"] = "Enter CDK",
        ["Scripts_ShowCdk"] = "Show CDK",
        ["Scripts_GetCdkLink"] = "No CDK yet? Get one at MirrorChyan",
        ["Scripts_QueueDefaultInstance"] = "Default instance",
        ["Scripts_NoResize"] = "Don't resize",
        ["Scripts_SelectEmulator"] = "Select emulator",
        ["Scripts_SelectEmulatorFor"] = "Select an emulator instance for {0} on the project card.",
        ["Scripts_TargetSelect"] = "Select targets",
        ["Baah_Emulator"] = "Emulator instance (choose one)",
        ["Baah_SavedConnection"] = "Use BAAH settings (including Steam)",
        ["Baah_NoConfig"] = "Save a configuration in the BAAH interface before running tasks.",
        ["Baah_PcConfig"] = "The latest BAAH configuration is for PC. Select Main Desktop or save an Android configuration in BAAH.",
        ["Baah_AdbUnavailable"] = "Could not connect to {0} via ADB. Check the emulator and refresh the instance list.",
        ["Emulator_StatusUnavailable"] = "Cannot confirm the status of {0}. Refresh the emulator list.",
        ["March7th_NoDevice"] = "Cannot verify the live ADB address for {0}. Start MuMu, enable ADB and refresh the emulator list.",
        ["March7th_Config"] = "Cannot verify that March 7th Assistant will connect to {0}. Select ADB in the assistant and check {1} for control_backend: adb and adb_serial: {2}. Set each key once. A blank address or auto is unsafe.",
        ["March7th_Override"] = "Cannot verify the March 7th configuration. Use the built-in task arguments and clear data directory, session layout or desktop twin overrides.",
        ["March7th_OneDevice"] = "March 7th Assistant uses one MuMu instance at a time. Select a single instance again on the project card.",
        ["M9a_NoDevice"] = "Refresh the emulator list to get the ADB address for {0}.",
        ["M9a_NoProfile"] = "No matching M9A profile for {0} ({1}). Save this ADB address in M9A and check your queue profile.",
        ["M9a_MultipleProfiles"] = "Several M9A profiles match {0} ({1}). Select a specific profile with a unique name.",
        ["Scripts_TargetNone"] = "No targets selected",
        ["Scripts_TargetEmulatorsCount"] = "{0} emulator(s)",
        ["Scripts_TargetDesktopAndEmulators"] = "{0} + {1} emulator(s)",
        ["Scripts_TargetOrder"] = "Order: {0}",
        ["Scripts_InstallBtn"] = "Install",
        ["Scripts_UpdateBtn"] = "Update",
        ["Scripts_ReinstallBtn"] = "Reinstall",
        ["Scripts_BadgeRunning"] = "Running",
        ["Scripts_BadgeInstalling"] = "Installing...",
        ["Scripts_BadgeChecking"] = "Checking...",
        ["Scripts_BadgeStopping"] = "Stopping...",
        ["Scripts_BadgeUninstalling"] = "Uninstalling...",
        ["Scripts_BadgeError"] = "Error",
        ["Scripts_BadgeInstalled"] = "Installed",
        ["Scripts_BadgeNotInstalled"] = "Not Installed",
        ["Scripts_QueueBadgeRunning"] = "Running",
        ["Scripts_QueueBadgeSucceeded"] = "Queue run completed",
        ["Scripts_QueueBadgeFailed"] = "Failed",
        ["Scripts_QueueBadgeCancelled"] = "Cancelled",
        ["Scripts_QueueBadgeQueued"] = "Queued",
        ["Scripts_LocalLabel"] = "Local",
        ["Scripts_InstalledLocal"] = "Installed (Local)",
        ["Scripts_LatestVersionFmt"] = "{0}  ->  Latest: {1}",
        ["Scripts_CatalogBadgeGameHasApp"] = "Already added for this game",
        ["Scripts_CatalogBadgeGameDetected"] = "Game detected",
        ["Scripts_CatalogSourcesPrefix"] = "Sources: {0}",
        ["Scripts_CatalogLocalInstall"] = "Local Install",
        ["Source_Title_MirrorChyan"] = "Download from MirrorChyan",
        ["Source_Title_Netdisk"] = "Download from Netdisk",
        ["Source_ShareBaidu"] = "Open Baidu Netdisk",
        ["Source_ShareQuark"] = "Open Quark Netdisk",
        ["Source_Title_GitHub"] = "Download from GitHub",
        ["Source_Title_DirectUrl"] = "Download from Direct URL",
        ["Source_Title_GitCheckout"] = "Use Local Git Clone",
        ["Source_Title_Local"] = "Use Existing Local Install",
        ["Source_Desc_MirrorChyan"] = "Fast CDN downloads and online updates. Requires a MirrorChyan CDK.",
        ["Source_Desc_Netdisk"] = "After downloading and installing manually from Netdisk, click \"Use Existing Local Install\".",
        ["Source_Desc_GitHub_OkScript"] = "Free full package from GitHub Releases ({0}), with incremental git updates afterwards.",
        ["Source_Desc_GitHub_Other"] = "Free full package from GitHub Releases ({0}), re-downloaded on updates.",
        ["Source_Desc_GitCheckout"] = "Select a git-cloned source repository. Updates via git pull and installs dependencies with pip (requires Git and Python).",
        ["Source_Desc_Local"] = "Select an existing folder on your PC (e.g., manually installed or extracted package). No initial download; supports online updates.",
        ["Source_Action_Netdisk"] = "Download from Netdisk",
        ["Source_Action_Local"] = "Select Folder",
        ["Source_Action_GitCheckout"] = "Select Repo",
        ["Source_Action_Download"] = "Add & Download",
        ["Source_Short_MirrorChyan"] = "MirrorChyan",
        ["Source_Short_GitHub"] = "GitHub",
        ["Source_Short_DirectUrl"] = "Direct URL",
        ["Source_Short_GitCheckout"] = "Git Clone",
        ["Source_Short_Local"] = "Local",
        ["Source_Describe_MirrorChyan"] = "MirrorChyan: {0}",
        ["Source_Describe_Local"] = "Existing local install",
        ["Source_Describe_GitCheckout"] = "Local Git Clone",
        ["Source_Describe_GitHub"] = "GitHub Repo: {0}",
        ["Source_Describe_DirectUrl"] = "Direct URL: {0}",
        ["Scripts_PickGitFolder"] = "Select git repository folder for {0}",
        ["Scripts_PickInstallFolder"] = "Select installation folder for {0}",
        ["Scripts_LocalExeNotFound"] = "Could not find {1} in \"{0}\". Please select the installation folder for {2}.",
        ["Scripts_DownloadCancelledRetry"] = "Download cancelled. You can choose another source.",
        ["Scripts_DownloadFailedFmt"] = "Download/install failed: {0}",
        ["Scripts_UninstallUnsafeFmt"] = "Cannot uninstall: {0}",
        ["Scripts_UninstallConfirmFiles"] = "This will permanently delete the installation folder of \"{0}\" and all files inside it (including configs). This cannot be undone:\n\n{1}",
        ["Scripts_UninstallConfirmGit"] = "\"{0}\" will be removed from the list. Files in the git repository will not be deleted:\n\n{1}",
        ["Custom_AddScriptBtn"] = "+ Add Custom Script",
        ["Custom_AddScriptTooltip"] = "Run your own .exe, .bat, .cmd, .ps1 or .py file, or a shortcut to one",
        ["Scripts_AddProjectTooltip"] = "Choose from the projects OK-Manager can download, install and update",
        ["Custom_AddTitle"] = "Add Custom Script",
        ["Custom_EditTitle"] = "Edit Custom Script",
        ["Custom_AddButton"] = "Add",
        ["Custom_FormSubtitle"] = "Filled in from the file. Usually you can just click Add.",
        ["Custom_NameLabel"] = "Name",
        ["Custom_NotesLabel"] = "Notes (optional)",
        ["Custom_NotesPlaceholder"] = "e.g. Account A daily / One-Dragon profile B (shown on card)",
        ["Custom_ScriptLabel"] = "Script",
        ["Custom_Change"] = "Change…",
        ["Custom_ArgumentsLabel"] = "Arguments",
        ["Custom_ArgumentsPlaceholder"] = "Optional",
        ["Custom_WorkingDirLabel"] = "Working directory",
        ["Custom_Browse"] = "Browse…",
        ["Custom_GameLabel"] = "Game to track (optional)",
        ["Custom_GameHint"] = "Like built-in projects: run reports screenshot the game window, and the run does not wait for the game to close.",
        ["Custom_GamePlaceholder"] = "Game process, e.g. StarRail.exe",
        ["Custom_GameChoose"] = "Choose…",
        ["Custom_GameNoSuggestions"] = "No open game windows found. Start the game, or use Browse to pick its program.",
        ["Custom_GameBrowseTooltip"] = "Pick the game's .exe",
        ["Custom_GameClear"] = "Clear",
        ["Custom_GameRunningFmt"] = "{0} — open: {1}",
        ["Custom_GameInstalledFmt"] = "{0} — installed, used by {1}",
        ["Custom_GameKnownFmt"] = "{0} — used by {1}",
        ["Custom_Advanced"] = "Advanced",
        ["Custom_GameTitleLabel"] = "Game window title",
        ["Custom_GameTitlePlaceholder"] = "Optional, parts separated by |",
        ["Custom_CompletionLabel"] = "Finished when output matches",
        ["Custom_CompletionHint"] = "For scripts that never exit: when a line of output matches this regular expression, the queue stops the script and counts the run as successful.",
        ["Custom_FailureLabel"] = "Failed when output matches",
        ["Custom_FailureHint"] = "When a line of output matches this regular expression during a run, the queue stops the script and marks it failed.",
        ["Custom_FailurePlaceholder"] = "Optional regular expression, e.g. ERROR|FAILED",
        ["Custom_EncodingLabel"] = "Output encoding (optional)",
        ["Custom_EncodingHint"] = "Leave blank for default (utf-8 for .py, system encoding for others). Enter utf-8 if Chinese log output is garbled.",
        ["Custom_EncodingPlaceholder"] = "e.g. utf-8 or gbk",
        ["Custom_BadEncoding"] = "Unknown output encoding: {0}",
        ["Custom_CompletionPlaceholder"] = "Optional regular expression",
        ["Custom_PickScript"] = "Choose a script to run",
        ["Custom_PickWorkingDir"] = "Choose the working directory",
        ["Custom_PickGame"] = "Choose the game's program",
        ["Custom_Edit"] = "Edit",
        ["Custom_EditTooltip"] = "Change this custom script's settings",
        ["Custom_EditWhileRunning"] = "Stop the run or the queue before editing.",
        ["Custom_Remove"] = "Remove",
        ["Custom_RemoveTooltip"] = "Remove from the list; the script file is kept",
        ["Custom_RemoveDialogTitle"] = "Remove {0}",
        ["Custom_RemoveConfirm"] = "\"{0}\" will be removed from the list. The script file will not be deleted:\n\n{1}",
        ["Custom_SourceSummary"] = "Custom script: {0}",
        ["Custom_FileNotFound"] = "File not found: {0}",
        ["Custom_ShortcutUnreadable"] = "Could not find the program this shortcut opens: {0}",
        ["Custom_UnsupportedType"] = "{0} cannot be run as a script. Supported: {1}",
        ["Custom_NameRequired"] = "Enter a name.",
        ["Custom_WorkingDirNotFound"] = "Working directory not found: {0}",
        ["Custom_BadPattern"] = "Invalid regular expression: {0}",
        ["Custom_PythonNotFound"] = "No Python found to run {0}. Install Python, or create a .venv next to the script.",
        ["Scripts_UninstallConfirmNoFiles"] = "\"{0}\" has no installed files and will be removed from the list.",
        ["Scripts_UninstallDialogTitle"] = "Uninstall {0}",
        ["Scripts_DeletingFiles"] = "Deleting installed files...",
        ["Scripts_UninstallFailedFmt"] = "Uninstall failed: {0} (make sure the program is closed)",
        ["Scripts_DailyCompletedIssues"] = "Today {0} Completed ({1} issue(s))",
        ["Scripts_DailyCompleted"] = "Today {0} Completed",
        ["Scripts_DailyFailedCode"] = "Today {0} Failed (exit code {1})",
        ["Scripts_DailyFailedMsg"] = "Today {0} Failed: {1}",
        ["Scripts_DailyStopped"] = "Today {0} Stopped",
        ["Scripts_OpenReportFailed"] = "Failed to open run report: {0}",

        // Queue
        ["Queue_Title"] = "Run Queue",
        ["Scripts_Launch"] = "Launch",
        ["Scripts_LaunchTip"] = "Launch {0} ({1})",
        ["Scripts_DefaultWorkflow"] = "Default workflow",
        ["Scripts_March7thFullRun"] = "Full run",
        ["Scripts_Account"] = "Account",
        ["Scripts_AccountAuto"] = "Automatic (M7A settings)",
        ["Scripts_AccountCurrent"] = "Current login",
        ["Scripts_AccountAll"] = "Rotate all accounts",
        ["Scripts_AccountTip"] = "Automatic uses existing rotation settings. Rotate all runs only accounts marked for rotation in March 7th Assistant.",
        ["Scripts_AccountTaskUnsupported"] = "This task does not support the selected account mode. Choose Current login or another task.",
        ["Scripts_AccountLoadFailed"] = "Could not read accounts. Check m7a.exe and reopen the account list.",
        ["Scripts_AccountSetup"] = "In March 7th Assistant, use the local client, add accounts and enable rotation. Then reopen the account list.",
        ["Scripts_AccountNoRotation"] = "Select at least one account for rotation in March 7th Assistant, then reopen this list.",
        ["Scripts_AccountMissing"] = "The selected account is unavailable. Select another account.",
        ["Scripts_LoadingTasks"] = "Loading tasks…",
        ["Scripts_March7thListFailed"] = "Could not load tasks. Check or update March 7th Assistant.",
        ["Scripts_MissingTask"] = "Unavailable · {0}. Select another task or instance.",
        ["Scripts_TaskTarget"] = "Task target",
        ["Scripts_TaskLabel"] = "Task / instance",
        ["Scripts_RunAlone"] = "Open UI",
        ["Scripts_RunAloneTip"] = "Open {0} ({1}) without starting a task",
        ["Scripts_RunTasks"] = "Run task",
        ["Scripts_RunTasksTip"] = "Run task · {0} · {1} · {2}",
        ["Scripts_InstallTip"] = "Download and install {0}",
        ["Scripts_UpdateTip"] = "Update {0} to the latest version",
        ["Scripts_ReinstallTip"] = "Download and reinstall {0}",
        ["Scripts_StopTip"] = "Stop {0} and end all of its processes",
        ["Scripts_MoreTip"] = "Show or hide project options",
        ["Queue_StartBlockedTip"] = "A project is running on its own. Start Queue is available again when it finishes",
        ["Queue_StopTip"] = "Stop the running project and cancel the rest of the queue",
        ["Scripts_QueueTimeoutTooltip"] = "Stop the task if it exceeds this time limit",
        ["Scripts_ResetInherit"] = "Reset: global",
        ["Scripts_ResetProfile"] = "Profile: {0}",
        ["Scripts_ResetHour"] = "Reset: {0}",
        ["Scripts_ResetTooltip"] = "Local reset time for daily progress, claim checks and once-a-day successes. An explicit time overrides the claim profile and global setting.",
        ["Scripts_QueueTimeoutNoLimit"] = "No timeout",
        ["Scripts_QueueTimeoutMinutes"] = "Timeout: {0} min",
        ["Scripts_QueueTimeoutHours"] = "Timeout: {0} hr",
        ["Scripts_AutoUpdateBeforeQueue"] = "Update before run",
        ["Scripts_AutoUpdateBeforeQueueTooltip"] = "Check for updates before running tasks manually or in the queue",
        ["Main_QueueCheckingUpdate"] = "Checking update for \"{0}\"...",
        ["Main_QueueUpdating"] = "Updating \"{0}\" before queue...",
        ["Scripts_More"] = "More",
        ["Scripts_OpenHomepage"] = "Open the project page on GitHub",
        ["Scripts_OfficialWebsite"] = "Official website",
        ["Queue_StopBtn"] = "Stop Queue",
        ["Queue_StoppingBtn"] = "Stopping…",
        ["Queue_StartTip"] = "Run the projects in the queue in list order",
        ["Queue_ViewChildSession"] = "View Child Session",
        ["Queue_ViewChildSessionTip"] = "Show the Child Session preview window, where the projects run",
        ["Queue_StartBtn"] = "Start Queue",
        ["Queue_Idle"] = "Queue idle",
        ["Queue_EmptyHint"] = "Turn on “In queue” for a project",
        ["Queue_AllCompleted"] = "{0} project(s) · all done today",
        ["Queue_PendingAndSkipped"] = "{0} project(s) · {1} pending · {2} done today",
        ["Queue_QueuedOrder"] = "{0} project(s) · run in list order",
        ["Queue_AutoRun_Never"] = "Manual only",
        ["Queue_AutoRun_Immediate"] = "When {0} starts",
        ["Queue_AutoRun_After15Min"] = "15 minutes after {0} starts",
        ["Queue_AutoRun_After1Hour"] = "1 hour after {0} starts",
        ["Queue_AutoRun_After15MinIdle"] = "After 15 minutes of inactivity",
        ["Queue_AutoRunTriggeredLog"] = "Auto-running configured queue ({0}).",

        // Tray
        ["Tray_ShowWindow"] = "Show Window",
        ["Tray_StartQueue"] = "Start Queue",
        ["Tray_StopQueue"] = "Stop Queue",
        ["Tray_Exit"] = "Exit",
        ["Close_DialogTitle"] = "Close OK-Manager",
        ["Close_DialogMessage"] = "Minimize to the system tray instead? The default action is to exit.",
        ["Close_MinimizeToTray"] = "Minimize to Tray",
        ["Close_ExitApp"] = "Exit",
        ["Close_DontAskAgain"] = "Don't ask again",
        ["Close_RunningTasksTitle"] = "Tasks Still Running",
        ["Close_RunningTasksMessage"] = "Tasks are still running. Exiting will stop all running tasks. Are you sure you want to stop them and exit?",
        ["Close_StopAndExit"] = "Stop & Exit",

        // Reports
        ["Reports_AccountProgress"] = "Account progress",
        ["Reports_ProgressUnavailable"] = "Account progress is unavailable. Try again shortly.",
        ["Reports_CleanMenu"] = "Clean up ▾",
        ["Reports_Clean"] = "Delete reports",
        ["Reports_All"] = "Delete all reports",
        ["Reports_ThreeDays"] = "Older than 3 days",
        ["Reports_SevenDays"] = "Older than 7 days",
        ["Reports_OneMonth"] = "Older than 1 month",
        ["Reports_Confirm"] = "{0} — Permanently remove matching history, reports and screenshots? Completed scheduled tasks for today stay completed.",
        ["Reports_Busy"] = "Wait for running tasks to finish before clearing reports.",
        ["Reports_CleanResult"] = "Removed {0} history entries and {1} report folders. Failed folders: {2}.",
        ["Reports_CleanError"] = "Report cleanup failed: {0}",
        ["Reports_Title"] = "Run Reports",
        ["Reports_OpenFolder"] = "Open folder",
        ["Settings_ExtendReports"] = "Keep history for 90 days instead of 7 (up to 20 reports per project)",
        ["Reports_EmptyTitle"] = "No runs yet",
        ["Reports_EmptyHint"] = "After running a project or queue from Projects, daily summaries and individual project reports will appear here.",
        ["Reports_ViewReport"] = "View Report",
        ["Reports_SubtitleEmpty"] = "Day resets at {0} daily. Keeps the last {1} days of run history and reports.",
        ["Reports_SubtitleCount"] = "{0} run(s) in the last {2} days (day resets at {1}). Click a run to expand project reports.",
        ["Reports_Expand"] = "Expand",
        ["Reports_Collapse"] = "Collapse",
        ["Reports_QueueRun"] = "Queue Run",
        ["Reports_MultiProjectRun"] = "Multi-Project Run",
        ["Reports_SingleRun"] = "Single Run",
        ["Reports_QueueRunTitle"] = "Queue Run · {0} project(s)",
        ["Reports_OutcomeSucceeded"] = "Run complete",
        ["Reports_OutcomePartialFailed"] = "Partial Failure",
        ["Reports_OutcomeFailed"] = "Failed",
        ["Reports_OutcomeCancelled"] = "Stopped",
        ["Reports_ItemSucceeded"] = "Script succeeded",
        ["Reports_ItemFailed"] = "Run failed",
        ["Reports_ItemCancelled"] = "Run cancelled",
        ["Reports_HelperNotStarted"] = "Helper not started · Not counted",
        ["Reports_StartUnconfirmed"] = "Start unconfirmed",
        ["Reports_GameDayAttempt"] = "Game day {0} · Attempt {1}",
        ["Reports_ClaimVerified"] = "Daily claim verified for this run",
        ["Reports_ClaimUnverified"] = "Daily claim unverified",
        ["Reports_ClaimAccountUnknown"] = "Account unknown · Claim unverified",
        ["Reports_ClaimOutsideDailyTask"] = "Daily checks not set for this task",
        ["Reports_ClaimUnchecked"] = "Claim not checked",
        ["Reports_Unavailable"] = "No report",
        ["Reports_IssueFound"] = "{0} issue(s)",
        ["Reports_NoIssues"] = "No issues",
        ["Reports_DayRuns"] = "{0} run(s)",
        ["Reports_DayOk"] = "{0} successful run(s)",
        ["Reports_DayFail"] = "{0} failed",
        ["Reports_DayStop"] = "{0} stopped",
        ["Reports_DurationHms"] = "{0}h {1}m {2}s",
        ["Reports_DurationMs"] = "{0}m {1}s",
        ["Reports_DurationS"] = "{0}s",
        ["Reports_FileNotFound"] = "Report file not found (it may have been cleaned up or reporting was disabled).",
        ["Reports_OpenFailed"] = "Failed to open report: {0}",
        ["Reports_OpenFolderFailed"] = "Failed to open reports folder: {0}",
        ["Date_Today"] = "Today",
        ["Date_Yesterday"] = "Yesterday",
        ["Date_Mon"] = "Mon",
        ["Date_Tue"] = "Tue",
        ["Date_Wed"] = "Wed",
        ["Date_Thu"] = "Thu",
        ["Date_Fri"] = "Fri",
        ["Date_Sat"] = "Sat",
        ["Date_Sun"] = "Sun",

        // Logs
        ["Logs_Title"] = "Live Logs",
        ["Logs_Subtitle"] = "Streams stdout and stderr in real time and saves daily log files locally.",
        ["Logs_ClearView"] = "Clear View",
        ["Logs_ExportLogs"] = "Export Logs",
        ["Logs_Exporting"] = "Packaging latest day's logs and reports...",
        ["Logs_ExportDone"] = "Exported logs: {0} ({1:F2} MB)",
        ["Logs_ExportDoneTrimmed"] = "Exported logs: {0} ({1:F2} MB, removed {2} older report(s) to stay within 20 MB)",
        ["Logs_ExportNoFiles"] = "No log or report files found to export.",
        ["Logs_ExportFailed"] = "Failed to export logs: {0}",
        ["Logs_OpenFolder"] = "Open Logs Folder",
        ["Logs_ScriptLabel"] = "Script:",
        ["Logs_LevelLabel"] = "Level:",
        ["Logs_SearchPlaceholder"] = "Search logs...",
        ["Logs_AutoScroll"] = "Auto-scroll",
        ["Logs_FilterAll"] = "All",
        ["Logs_LevelInfo"] = "Info",
        ["Logs_LevelStdOut"] = "StdOut",
        ["Logs_LevelStdErr"] = "StdErr",
        ["Logs_LevelWarning"] = "Warning",
        ["Logs_LevelError"] = "Error",

        // Child Session
        ["Child_Title"] = "Windows Child Session",
        ["Child_CheckEnv"] = "Check Environment",
        ["Child_RepairEnv"] = "One-Click Repair",
        ["Child_EnvCardTitle"] = "Environment Check",
        ["Child_Label64Bit"] = "Windows 64-bit:",
        ["Child_LabelSystemVersion"] = "Windows Version:",
        ["Child_LabelWts"] = "Child Sessions (WTS):",
        ["Child_LabelRdpHardwareGpu"] = "RDP Hardware GPU:",
        ["Child_LabelTermService"] = "Remote Desktop (TermService):",
        ["Child_LabelScheduleService"] = "Task Scheduler (Schedule):",
        ["Child_LabelActiveSession"] = "Active Session ID:",
        ["Child_LabelAgentPipe"] = "Session Agent (Named Pipe):",
        ["Child_RdpCardTitle"] = "RDP Session Control",
        ["Child_ShowFpsOption"] = "Show the frame rate in the preview title bar",
        ["Child_DirectViewOption"] = "Direct view: show the preview from a capture inside the session, at its full frame rate",
        ["Child_LabelConnectionState"] = "Connection Status:",
        ["Child_LabelResolution"] = "Desktop Resolution:",        ["Child_LabelFrameRate"] = "Frame Rate:",        ["Child_FrameRateHint"] = "Applies the next time the Child Session signs in. Higher rates use more GPU and CPU.",        ["Child_FrameRateSet"] = "Child Session frame rate set to {0} FPS. It applies the next time the Child Session signs in.",        ["Child_FrameRateSetSignOut"] = "Child Session frame rate set to {0} FPS. Sign out of the Child Session and start it again to apply it.",        ["Child_FrameRateSetLog"] = "Child Session frame rate set to {0} FPS.",        ["Child_FrameRateFailed"] = "Could not change the Child Session frame rate: {0}",        ["Child_VideoEncodingSetLog"] = "Turned on GPU video encoding at high image quality for the Child Session ({0}). It applies the next time the Child Session signs in.",        ["Child_VideoEncodingFailed"] = "Could not turn on GPU video encoding for the Child Session: {0}",
        ["Child_ConnectBtn"] = "Connect",
        ["Child_DisconnectBtn"] = "Disconnect",
        ["Child_LogoffOtherSessionsBtn"] = "Log Off Other Sessions",
        ["Child_NoOtherSessions"] = "No other user sessions found to log off.",
        ["Child_LogoffOtherConfirmTitle"] = "Confirm Log Off Other Sessions",
        ["Child_LogoffOtherConfirmMsg"] = "Found {0} other session(s) belonging to the current user (excluding main desktop and services):\n\n{1}\n\nLog off these sessions? Any scripts or apps running in them will be closed.",
        ["Child_LogoffOtherConfirmBtn"] = "Log Off",
        ["Child_UuLogonMessage"] = "UU Remote and MuMu are running. Signing in to a new Child Session may close MuMu even with UU Remote startup disabled. To keep MuMu running, cancel and sign in before starting the emulator. OK-Manager will leave UU Remote running.\n\nSign in anyway?",
        ["Child_UuLogonSkipped"] = "Skipped Child Session sign-in to keep MuMu running while UU Remote is active.",
        ["Child_MuMuWarnTitle"] = "MuMu emulator is running",
        ["Child_MuMuWarnMessage"] = "A MuMu emulator is running. MuMu closes its running emulators a few seconds after a Windows Child Session starts, so anything running in them (such as MAA or ALAS) will stop.\n\nTo keep it running, start the Child Session first and open MuMu afterwards, or switch these projects to Main Desktop.\n\nStart the Child Session anyway?",
        ["Child_MuMuWarnContinueBtn"] = "Start anyway",
        ["Child_MuMuWarnToast"] = "A MuMu emulator is running. Starting the Child Session for the automatic run may close it.",
        ["Child_MuMuWarnAutoLog"] = "A MuMu emulator is running; MuMu may close it when the automatic run starts the Child Session.",
        ["Child_LogoffOtherSuccess"] = "Requested logoff for {0} session(s): {1}.",
        ["Child_LogoffOtherPartial"] = "Requested logoff for {0} session(s); {1} failed. Check logs for details.",
        ["Child_ShowPreviewBtn"] = "Show Preview",
        ["Child_PreviewWindowTitle"] = "OK-Manager — Windows Child Session Preview",
        ["Child_PreviewTitleShort"] = "Child Session",
        ["Child_PreviewDisplayGpu"] = "Desktop {0}",
        ["Child_PreviewGameGpu"] = "Game {0}",
        ["Child_PreviewFullScreen"] = "Full Screen",
        ["Child_PreviewSwitchWindow"] = "Switch window",
        ["Child_PreviewSwitchWindowTip"] = "Open the window switcher in the Child Session (Alt+Tab stays on your own desktop). Click a window to switch to it",
        ["Child_PreviewStart"] = "Start",
        ["Child_PreviewStartTip"] = "Press the Windows key in the Child Session to open its Start menu",
        ["Child_PreviewGameMouse"] = "Game mouse",
        ["Child_PreviewGameMouseOn"] = "Game mouse · Hold Alt to release mouse",
        ["Child_PreviewGameMouseOnTip"] = "Game mouse is on: while the session view has focus, mouse movement is sent to the session as a real mouse would, so game cameras can turn, and the cursor stays still in this window while the game hides it; in menus it works as usual. Hold Alt to free the cursor. Click to turn off.",
        ["Child_PreviewGameMouseOffTip"] = "Turn on game mouse: lets mouse movement turn a game's camera in the Child Session. While a game hides its cursor the mouse stays in this window; hold Alt to free it.",
        ["Child_PreviewReadOnly"] = "Read only",
        ["Child_PreviewReadOnlyOnTip"] = "Read-only mode is on: mouse movement, clicks, and keyboard input are not sent to the Child Session. Click to turn off.",
        ["Child_PreviewReadOnlyOffTip"] = "Turn on read-only mode: watch the Child Session without sending mouse movement, clicks, or keyboard input to it.",
        ["Child_PreviewDirectViewTip"] = "Direct view: draw the preview from a capture taken inside the Child Session, at the session's full frame rate, instead of the Remote Desktop picture. Input still goes through Remote Desktop.",
        ["Child_RdpServiceRestartWaiting"] = "The Remote Desktop service stopped unexpectedly. Reconnecting to the Child Session once Windows restarts it (about a minute)…",
        ["Child_RdpServiceRestartTimeout"] = "Windows did not restart the Remote Desktop service within 3 minutes.",
        ["Child_RdpServiceReconnected"] = "Reconnected to the Child Session after the Remote Desktop service restarted.",
        ["Child_RdpServiceReconnectFailed"] = "Could not reconnect to the Child Session after the Remote Desktop service stopped: {0}",
        ["Child_PreviewMuteTip"] = "Child Session sound is on. Click to mute (it is always muted while this window is hidden or not in front)",
        ["Child_PreviewUnmuteTip"] = "Child Session sound is muted. Click to turn it on (it stays muted while this window is hidden or not in front)",
        ["Child_PreviewPinTip"] = "Keep preview window always on top",
        ["Child_PreviewUnpinTip"] = "Unpin preview window from top",
        ["Child_PreviewMiniTip"] = "Switch to always-on-top mini window (PiP)",
        ["Child_PreviewExitMiniTip"] = "Restore normal preview window",
        ["Child_QuickStart"] = "Start",
        ["Child_QuickStartTip"] = "Start the Child Session and open its view",
        ["Child_QuickView"] = "View",
        ["Child_QuickHide"] = "Hide",
        ["Child_QuickViewTip"] = "Show or hide the Child Session view",
        ["Child_QuickClose"] = "Close",
        ["Child_QuickCloseTip"] = "Close the Child Session",
        ["Child_PreviewExitFullScreen"] = "Exit Full Screen",
        ["Child_HidePreviewBtn"] = "Hide Preview",
        ["Child_NotChecked"] = "Not checked",
        ["Child_InitialStatus"] = "Click \"Check Environment\" to check child session readiness.",
        ["Child_EnvReady"] = "Environment is ready. You can connect to a Windows Child Session.",
        ["Child_EnvNotReady"] = "Environment not ready. Go to \"Child Session -> One-Click Repair\" to fix it.",
        ["Child_EnvNotReadyToRun"] = "Windows Child Session environment is not ready. Please go to \"Child Session -> One-Click Repair\" first.",
        ["Child_RepairPromptTitle"] = "Child Session Repair Required",
        ["Child_RepairPromptMessage"] = "Child Session failed to run because the environment is not ready. Please run \"Child Session -> One-Click Repair\":\n\n{0}\n\nRun One-Click Repair now?",
        ["Child_RepairNowBtn"] = "Repair Now",
        ["Child_RestartPromptTitle"] = "Restart Recommended",
        ["Child_RestartPromptMessage"] = "Child Session One-Click Repair completed:\n{0}\n\nSome Windows policies and Remote Desktop service changes require a restart to take full effect. Restart your PC now?",
        ["Child_RestartNowBtn"] = "Restart Now",
        ["Child_RestartFailed"] = "Failed to restart computer: {0}",
        ["Child_SessionIdFmt"] = "Session #{0}",
        ["Child_Res1080p"] = "1920 x 1080 (Recommended)",
        ["Child_Res720p"] = "1280 x 720 (HD)",
        ["Child_Res720pWarning"] = "Most games don't work at 1280 x 720. Choose it only if you are sure.",
        ["Child_Res1440p"] = "2560 x 1440 (2K)",
        ["Child_ResMatchPrimary"] = "Match Primary Monitor",
        ["Child_SystemUnsupportedShort"] = "Unsupported",
        ["Child_UnsupportedAlertTitle"] = "System Upgrade Required",
        ["Child_UnsupportedAlertMessage"] = "Your current system ({0}) does not support Windows Child Sessions. The Child Session needs 64-bit Windows 10 or 11.",
        ["Child_DiagSystemUnsupported"] = "Current system ({0}) does not support Windows Child Sessions. It needs 64-bit Windows 10 or 11.",
        ["Child_DiagHomeEdition"] = "{0} is a Home edition. Windows Home cannot host Remote Desktop for other PCs, but the local Child Session usually still works. If connecting fails, note the error code shown.",
        ["Child_DiagTermServiceDllReplaced"] = "The Remote Desktop service does not run Windows' own termsrv.dll but \"{0}\", usually left by RDP Wrapper or a similar patch. The Child Session fails while it is in place: uninstall the patch, or set HKLM\\SYSTEM\\CurrentControlSet\\Services\\TermService\\Parameters\\ServiceDll back to %SystemRoot%\\System32\\termsrv.dll, then restart the PC.",
        ["Child_ConnectSocketFailed"] = "The Child Session could not reach the Windows Remote Desktop service (error 516). This is not a password problem. Check that the Remote Desktop Services (TermService) service is running and not modified by RDP Wrapper or similar tools, then run One-Click Repair and restart the PC. If it keeps failing, export the logs and send them to us.",
        ["Child_CredCaptionMicrosoft"] = "OK-Manager — Microsoft Account Sign-In",
        ["Child_CredMessageMicrosoft"] = "Enter your Microsoft account password (not Windows Hello PIN) to sign in to the local Child Session. If it does not work, turn off \"Only allow Windows Hello sign-in for Microsoft accounts\" in Windows Settings -> Accounts -> Sign-in options, then sign out and sign back in once with your Microsoft account password.",
        ["Child_CredCaptionAzureAd"] = "OK-Manager — Work or School Account Sign-In",
        ["Child_CredMessageAzureAd"] = "Enter your work or school account password (not Windows Hello PIN) to sign in to the local Child Session.",
        ["Child_CredCaptionLocal"] = "OK-Manager — Local Account Sign-In",
        ["Child_CredMessageLocal"] = "Enter your local Windows account password (not Windows Hello PIN) to sign in to the local Child Session.",
        ["Child_BlankPasswordBlocked"] = "Child Session sign-in was refused: the Windows account has no password and passwordless sign-in was not allowed.",
        ["Child_BlankPasswordPromptTitle"] = "Account Has No Password",
        ["Child_BlankPasswordPromptMessage"] = "Your Windows account has no password, and Windows blocks passwordless accounts from Remote Desktop sign-in, which the Child Session uses.\n\nRecommended: set a password (Settings > Accounts > Sign-in options > Password) and connect again.\n\nOr OK-Manager can turn off the Windows policy \"Accounts: Limit local account use of blank passwords to console logon only\". Warning: this lowers security. Other devices on your network could then sign in to passwordless accounts on this PC (for example through file sharing) without a password. You can turn the policy back on from the Child Session page at any time.\n\nAllow passwordless sign-in and connect now?",
        ["Child_BlankPasswordAllowBtn"] = "Allow and Connect",
        ["Child_BlankPasswordAllowedLog"] = "Turned off the Windows policy that limits blank-password accounts to console logon (LimitBlankPasswordUse = 0) at the user's request.",
        ["Child_BlankPasswordRestoredLog"] = "Turned the Windows policy that limits blank-password accounts to console logon back on (LimitBlankPasswordUse = 1).",
        ["Child_BlankPasswordPolicyFailed"] = "Failed to change the blank-password sign-in policy: {0}",
        ["Child_BlankPasswordAllowedNotice"] = "Passwordless accounts are allowed to sign in remotely on this PC (needed for the Child Session without a password). This lowers security; turn it back off if you set a password or stop using the Child Session.",
        ["Child_BlankPasswordRestoreBtn"] = "Block Passwordless Remote Sign-In Again",

        // Emulator
        ["Emulator_Title"] = "Emulator Manager",
        ["Emulator_ScanRefresh"] = "Scan & Refresh",
        ["Emulator_InstancesTitle"] = "Emulator Instances",
        ["Emulator_EmptyHint"] = "No emulator instances detected. Install MuMu Player or LDPlayer and click \"Scan & Refresh\".",
        ["Emulator_AutoHideWindow"] = "Hide emulator window after launch",
        ["Emulator_AutoHideWindowDesc"] = "Currently supported for MuMu Player 12. Hides the emulator window in the background after OK-Manager starts it without affecting ADB automation.",
        ["Emulator_ResolutionPrefix"] = "Resolution: ",
        ["Emulator_StatusOnline"] = "Running",
        ["Emulator_StatusStarting"] = "Starting...",
        ["Emulator_StatusStartingShort"] = "Starting",
        ["Emulator_StatusStopping"] = "Stopping...",
        ["Emulator_StatusStoppingShort"] = "Stopping",
        ["Emulator_StatusOffline"] = "Stopped",
        ["Emulator_StatusError"] = "Error",
        ["Emulator_InitialStatus"] = "Click \"Scan & Refresh\" to detect local emulator instances.",
        ["Emulator_Scanning"] = "Scanning for local emulator instances...",
        ["Emulator_NoneDetected"] = "No emulator instances detected (supports MuMu, LDPlayer).",
        ["Emulator_DetectedCount"] = "Detected {0} instance(s) ({1} running).",
        ["Emulator_ScanFailed"] = "Failed to scan emulators: {0}",
        ["Emulator_StartingInstance"] = "Starting {0} #{1} ({2})...",
        ["Emulator_StartedInstance"] = "{0} #{1} ({2}) started.",
        ["Emulator_StartFailed"] = "Failed to start {0} #{1}: {2}",
        ["Emulator_StoppingInstance"] = "Stopping {0} #{1} ({2})...",
        ["Emulator_StoppedInstance"] = "{0} #{1} ({2}) stopped.",
        ["Emulator_StopFailed"] = "Failed to stop {0} #{1}: {2}",

        // Settings
        ["Settings_Title"] = "Settings",
        ["Settings_Subtitle"] = "Global settings for all projects",
        ["Settings_LanguageTitle"] = "Language",
        ["Settings_LanguageSubtitle"] = "Choose the display language (applies immediately)",
        ["Settings_LangSystem"] = "Follow System",
        ["Settings_UpdateTitle"] = "OK-Manager Updates",
        ["Settings_CheckUpdate"] = "Check for Updates",
        ["Settings_UpdateAndRestart"] = "Update & Restart",
        ["Settings_ViewReleasePage"] = "View Release",
        ["Settings_LogonTasksTitle"] = "Don't start in child session",
        ["Settings_LogonTasksDesc"] = "Connecting a child session starts your logon tasks again, which can bring apps like Clash Verge to the front. Checked tasks are disabled for up to 3 minutes while connecting, then re-enabled.",
        ["Settings_LogonTasksEmpty"] = "No logon tasks found for your account.",
        ["Settings_LogonTasksFailed"] = "Failed to read logon tasks: {0}",
        ["Settings_AutoStartTitle"] = "Open OK-Manager at sign-in",
        ["Settings_AutoStartDesc"] = "Opens the app in your main Windows session. The queue follows the start rule above.",
        ["Settings_AutoStartSyncFailed"] = "Failed to update Windows startup setting: {0}",
        ["Settings_AutoCheckUpdate"] = "Check for updates on startup",
        ["Settings_RunReportTitle"] = "Run Reports",
        ["Settings_RunReportDesc"] = "Periodically captures app and game windows during runs and generates a report highlighting freezes, log stalls, and errors.",
        ["Settings_ScreenshotInterval"] = "Screenshot Interval",
        ["Settings_StuckThreshold"] = "Stuck Threshold",
        ["Settings_DailyResetTitle"] = "Daily Reset Hour",
        ["Settings_DailyResetDesc"] = "Groups reports by local time and sets the default daily reset for projects. Override it under More on a project card.",
        ["Settings_GameGpuTitle"] = "Game GPU",
        ["Settings_GameGpuDesc"] = "Sets the Windows graphics preference of every supported game at once (Settings → System → Display → Graphics). It applies on the main desktop and in the Child Session, whichever launcher starts the game, from the game's next start. “Let Windows decide” renders each desktop's game on the GPU that drives that desktop's screen, so no frames are copied between GPUs. Checked when the app starts and when you change this option; a game is found once Windows has a preference for it or is running at that moment.",
        ["Settings_GameGpuUnchanged"] = "Don't change",
        ["Settings_GameGpuAuto"] = "Let Windows decide",
        ["Settings_GameGpuHigh"] = "High performance",
        ["Settings_GameGpuPower"] = "Power saving",
        ["Settings_GameGpuGames"] = "Applied to: {0}",
        ["Settings_GameGpuNoGames"] = "No supported game found yet. Start the game, then reopen ok-manager or pick the option again.",
        ["Settings_GameGpuApplied"] = "Game GPU set for {0} ({1}); it applies from the game's next start.",
        ["Settings_GameGpuFailed"] = "Could not set the game GPU: {0}",
        ["Settings_GameGpuConfirmTitle"] = "Change the game GPU?",
        ["Settings_GameGpuConfirmMessage"] = "Every supported game will be set to “{0}” in Windows' graphics settings. This also applies when you play on the main desktop, from each game's next start. Choosing “Don't change” later does not undo it; change a game back in Settings → System → Display → Graphics.",
        ["Settings_GameGpuConfirmBtn"] = "Change",
        ["Settings_ThemeTitle"] = "Theme",
        ["Settings_ThemeSubtitle"] = "Switch between Dark, Light, or System theme",
        ["Settings_ThemeSystem"] = "Follow System",
        ["Settings_ThemeDark"] = "Dark",
        ["Settings_ThemeLight"] = "Light",
        ["Settings_Proxy"] = "Update proxy",
        ["Settings_ProxyHint"] = "Use an HTTP or HTTPS proxy for app and project updates. Save to apply. Turn off to use system settings.",
        ["Settings_ProxyInvalid"] = "Enter a valid proxy address, such as 127.0.0.1:7897.",
        ["Settings_ProxySaved"] = "Update proxy settings saved.",
        ["Settings_CdkTitle"] = "MirrorChyan CDK",
        ["Settings_CdkDesc"] = "Used to download and update projects via MirrorChyan. One CDK works for all projects and is stored locally only.",
        ["Settings_CurrentVersion"] = "Current version v{0}",
        ["Settings_CdkSet"] = "CDK is set.",
        ["Settings_CdkNotSet"] = "CDK is not set.",
        ["Settings_CdkSaved"] = "CDK saved.",
        ["Settings_CdkCleared"] = "CDK cleared.",
        ["Settings_CdkValidating"] = "Validating CDK...",
        ["Cdk_InvalidAlertTitle"] = "Invalid MirrorChyan CDK",
        ["Settings_NewVersionFmt"] = "New Version {0}",
        ["Settings_EveryNSeconds"] = "Every {0}s",
        ["Settings_NMinutes"] = "{0} min",
        ["Settings_CheckingUpdate"] = "Checking for updates...",
        ["Settings_UpToDate"] = "You are up to date.",
        ["Settings_NoUpdatePackage"] = "No update package available for this release. Please download the full installer from the release page.",
        ["Settings_UpdateFoundFmt"] = "New version {0} available ({1}package {2}).",
        ["Settings_UpdateFoundUpToFmt"] = "New version {0} available ({1}downloads only what changed, at most {2}).",
        ["Settings_UpdateFoundSourceFmt"] = "New version {0} available ({1}).",
        ["Settings_UpdateFoundNoSizeFmt"] = "New version {0} available.",
        ["Settings_CheckUpdateFailed"] = "Update check failed: {0}",
        ["Settings_ConfirmUpdateTitle"] = "Update OK-Manager",
        ["Settings_ConfirmUpdateBusy"] = "OK-Manager will restart after updating to {0}. Running projects and queues will be stopped. Continue?",
        ["Settings_ConfirmUpdateIdle"] = "OK-Manager will restart after updating to {0}. Continue?",
        ["Settings_ReplacingFiles"] = "Replacing files...",
        ["Settings_UpdateRestarting"] = "Update complete, restarting...",
        ["Settings_UpdateFailed"] = "Update failed: {0}",
        ["Settings_NoReleaseNotes"] = "(No release notes for this version)",

        // Install Dialog & Main Runtime
        ["Install_TitleFmt"] = "Install {0}",
        ["Install_FetchingVersion"] = "Fetching version info...",
        ["Install_Failed"] = "Installation failed",
        ["Install_Cancelling"] = "Cancelling...",
        ["Install_GitHubSlow"] = "This GitHub download has over an hour left. Switch sources?",
        ["Install_GitHubFailed"] = "GitHub download failed. Try another source?",
        ["Install_SwitchHint"] = "Opening another source in your browser stops this download.",
        ["Install_BuyCdk"] = "Buy a MirrorChyan CDK",
        ["Install_OpenMirror"] = "Open MirrorChyan",
        ["Install_KeepDownloading"] = "Keep downloading from GitHub",
        ["Main_StateReadFailed"] = "Could not read state.json. Your file was left unchanged. Close any program using it, check its permissions and JSON format, then restart OK-Manager.",
        ["Main_StartedLog"] = "{0} {1} started ({2}) with {3} project(s).",
        ["Main_DetectedAppOne"] = "Auto-detected installed project \"{0}\".",
        ["Main_DetectedAppMany"] = "Auto-detected {0} installed projects.",
        ["Main_UpdatedFromTo"] = "{0} updated from v{1} to v{2}.",
        ["Main_ProjectAdded"] = "Added project \"{0}\".",
        ["Main_AppUpdateFound"] = "New {0} version {1} available in About.",
        ["Main_CheckingLatest"] = "Checking latest version...",
        ["Main_CheckingProjectUpdate"] = "Checking updates for \"{0}\"...",
        ["Main_NewVersionDetail"] = "New version: {0} ({1})",
        ["Main_UpToDateVersion"] = "Up to date ({0})",
        ["Main_CheckUpdateFailedStatus"] = "{0}: Update check failed.",
        ["Main_InstallingProject"] = "Installing \"{0}\"...",
        ["Main_UpdatingTo"] = "Updating to {0}...",
        ["Main_InstallingDeps"] = "Installing dependencies...",
        ["Main_IncrementalUpdatingTo"] = "Incrementally updating to {0}...",
        ["Main_PreparingDownload"] = "Preparing to download {0}...",
        ["Main_InstalledVersion"] = "Installed {0}",
        ["Main_ProjectReady"] = "\"{0}\" is ready ({1}).",
        ["Main_InstallCancelled"] = "Installation cancelled.",
        ["Main_InstallCancelledStatus"] = "{0}: Installation cancelled.",
        ["Git_PreviousCommit"] = "Git is at the previous commit {0}.",
        ["Git_InstallStalled"] = "The update stopped after {0} minutes without I/O or computation.",
        ["Git_InstallTimeout"] = "The automatic install stopped at the project limit of {0} minutes.",
        ["Git_InstallExitUnconfirmed"] = "Could not confirm that the update processes exited. Check the processes and local checkout first.",
        ["Git_RecoveryUnconfirmed"] = "Could not confirm Git recovery. Check the current branch and commit before running.",
        ["Git_CheckDependencies"] = "The virtual environment may have changed. Check dependencies before running.",
        ["Git_RepairPending"] = "Update incomplete",
        ["Git_RepairButton"] = "Repair",
        ["Git_RepairTip"] = "Check the current revision and finish pending submodule or dependency setup.",
        ["Git_RepairBusy"] = "This Git checkout is in use. Wait for the project to finish before repairing it.",
        ["Git_RepairInputs"] = "Setup files have changed. Review local changes before retrying.",
        ["Git_RepairModules"] = "A submodule is not ready. Check its configuration, revision and local changes.",
        ["Git_RepairChecking"] = "Checking the interrupted update",
        ["Git_RepairNotSaved"] = "Could not save the interrupted update. Check write access to the settings file.",
        ["Git_CheckoutChanged"] = "The Git branch, commit or working tree does not match the expected state.",
        ["Main_InstallFailedFmt"] = "Installation failed: {0}",
        ["Main_InstallFailedStatus"] = "{0}: Installation failed.",
        ["Main_RunningInMode"] = "Running in {0}...",
        ["Main_StartedInMode"] = "Started \"{0}\" ({1}).",
        ["Main_ManuallyStopped"] = "Run cancelled.",
        ["Main_ErrorFmt"] = "Error: {0}",
        ["Handoff_AlreadyForeground"] = "The game is already in the foreground.",
        ["Handoff_LeftAlone"] = "Foreground left unchanged. The helper will check whether the game is ready.",
        ["Handoff_Activated"] = "The game is now in the foreground.",
        ["Handoff_NotConfirmed"] = "Could not confirm foreground activation. The helper will check whether the game is ready.",
        ["Handoff_ClientChanged"] = "The original game window closed or changed. The helper did not start.",
        ["Main_ExitedWithCode"] = "Exited (exit code {0}).",
        ["Main_StoppingProcessTree"] = "Stopping process tree...",
        ["Main_QueueAllAlreadyDone"] = "All queued projects have already completed.",
        ["Main_QueueRunningCount"] = "Running queue ({0} project(s))...",
        ["Main_QueueSkipBusy"] = "Skipped: project is busy or already running.",
        ["Main_QueueSkipNotInstalled"] = "Skipped: project is not installed.",
        ["Main_QueueSkipNoTarget"] = "Skipped: no execution target selected.",
        ["Main_TargetUnselected"] = "None",
        ["Main_QueueTaskPart"] = "Task {0}, ",
        ["Main_QueueTaskResizePart"] = "Task {0}, {1}, ",
        ["Main_QueueExecutingItem"] = "Running in queue ({0}{1}{2})...",
        ["Main_QueueStatusExecuting"] = "Running \"{0}\" ({1}{2}{3})...",
        ["Main_QueueStartingEmulator"] = "Queue ({0}starting emulator {1}...)",
        ["Main_QueueStatusStartingEmulator"] = "Starting emulator {0} (for \"{1}\")...",
        ["Main_QueueStoppingEmulator"] = "Queue ({0}stopping emulator {1}...)",
        ["Main_ExitCodeFmt"] = "Exit code {0}",
        ["Main_ExecFailedFmt"] = "Failed ({0}, exit code {1}).",
        ["Main_Stopped"] = "Stopped.",
        ["Main_CompletedAllTargets"] = "Completed all {0} targets.",
        ["Main_CompletedExit0"] = "Completed (exit code 0).",
        ["Main_ExecFailed"] = "Execution failed.",
        ["Main_QueueTimeoutMsg"] = "Ran over {0} minutes; terminated and skipped.",
        ["Main_QueueStopped"] = "Queue stopped.",
        ["Main_QueueFilteredTarget"] = "Skipped {0} by command-line filter.",
        ["Main_ProjectList"] = "Selected projects ({0})",
        ["Main_ProjectListMissing"] = "Project “{0}” was never added or has been removed. Nothing started.",
        ["Main_ProjectCardMissing"] = "“{0}” did not start. Its card did not load. Check the project manifest.",
        ["Main_ProjectCardDuplicate"] = "“{0}” did not start. Check for multiple cards with this ID.",
        ["Main_ProjectGameDay"] = "Helper start withheld. Check the requested game day {0} and reset time {1}.",
        ["Main_ProjectListInvalid"] = "“{0}” did not run. Check the main desktop, daily task, install directory and single enabled account.",
        ["Main_QueueFilteredCount"] = "Targets skipped by command-line filter: {0}.",
        ["Reports_Incomplete"] = "Incomplete",
        ["Reports_CheckpointSummary"] = "Saved records for {0} targets. No final result yet.",
        ["Main_QueueAllDone"] = "Queue completed.",
        ["Main_QueuePartialFailed"] = "Queue finished with some failures.",
        ["Main_QueueStopping"] = "Stopping current queue task...",
        ["Main_ChildRepairing"] = "Repairing child session environment...",
        ["Main_ChildRepairDone"] = "Child session environment repaired.",
        ["Main_ChildConnecting"] = "Connecting loopback RDP child session and starting agent...",
        ["Main_ChildConnected"] = "Child session connected; agent is ready.",
        ["HY_Binding"] = "Check the CN Zenless Zone Zero launcher and page calibration.",
        ["HY_Version"] = "The HoYoPlay launcher changed. Check the official version.",
        ["HY_Window"] = "Waiting for the configured HoYoPlay window",
        ["HY_Size"] = "Waiting for the calibrated window size and scale",
        ["HY_Selected"] = "Select the CN Zenless Zone Zero page in HoYoPlay",
        ["HY_Start"] = "Could not verify the Zenless Zone Zero page and a single Start Game button",
        ["HY_Dx12"] = "Could not verify that DX12 is unchecked. The setting was left unchanged",
        ["HY_Changed"] = "Launcher or keyboard and mouse activity changed. No click sent.",
        ["HY_Idle"] = "Waiting for an available launcher and an idle desktop",
        ["HY_Visible"] = "Waiting for HoYoPlay to be fully visible in front",
        ["HY_Client"] = "Waiting for HoYoPlay to open Zenless Zone Zero",
        ["HY_Capture"] = "Could not read the launcher window. No click sent.",
        ["HY_Stale"] = "The launcher check timed out. No click sent.",
        ["AP_MultipleFmt"] = "Azur Promilia has two registered versions in the same installation ({0} and {1}). The launcher was not changed.",
        ["AP_Registration"] = "The bound Azur Promilia launcher is missing. No official version is registered in the same installation.",
        ["AP_Conflict"] = "The Azur Promilia launcher directory, version or running process conflicts with its registration. Check the binding.",
        ["AP_Signature"] = "Could not verify the signature, version or path of the Azur Promilia launcher.",
        ["AP_ResolvedFmt"] = "Using the verified Azur Promilia launcher {0} for this run. The binding is unchanged.",
        ["AP_Shell"] = "Waiting for controls in the Azur Promilia launcher",
        ["AP_Retiring"] = "The existing Azur Promilia launcher did not start the game. Requesting a normal launcher exit.",
        ["AP_Reopened"] = "The previous launcher group exited. Reopened the official launcher once.",
        ["AP_Retained"] = "Could not verify the launcher, update state or desktop. Stopped recovery.",
        ["AP_TimeoutFmt"] = "Azur Promilia launch timed out. {0}{1}",
        ["AP_Calling"] = "The start request has not returned. Check the launcher first.",
        ["AP_Returned"] = "The start request returned. No game process was observed.",
        ["AP_Running"] = "A game process was observed. Its window is not ready.",
        ["AP_Window"] = "The game window was observed once and still needs confirmation.",
        ["AP_Missing"] = "The game process disappeared from view. Its exit is unconfirmed.",
        ["AP_Exited"] = "The game process exited before its window was confirmed.",
        ["AP_Covered"] = " Another window covered the start control’s center before the request.",
        ["HY_NoControls"] = "HoYoPlay exposed no usable controls to verify the game page",
        ["HY_Page"] = "Waiting for HoYoPlay to confirm the requested game page",
        ["HY_PagePending"] = "The HoYoPlay open or page selection request has not returned",
        ["HY_StartPending"] = "The launch request has not returned",
        ["HY_UpdatePending"] = "The update request has not returned",
        ["HY_ProcessOnly"] = "The game process is running but no matching window has appeared",
        ["HY_WindowOnly"] = "The game window has not stabilized",
        ["HY_HostTimeoutFmt"] = "HoYoPlay launch timed out. Skipped this task. {0}.",
        ["HY_TimeoutFmt"] = "Zenless Zone Zero launch timed out. Skipped this task. {0}.",
        ["NTE_Client"] = "Clicked Start Game, but the NTE game window did not appear.",
        ["NTE_Changed"] = "Could not verify that the NTE launcher button was safe to click.",
        ["NTE_UpdateSent"] = "Clicked Update. Check the update progress before starting NTE.",
        ["NTE_Version"] = "The NTE launcher fingerprint does not match. Verify the official version and update the binding.",
        ["NTE_TimeoutFmt"] = "{0} Launch timed out. Skipped this task.",
        ["SP_TimeoutFmt"] = "Silver Palace timed out. Skipped this task. {0}{1}",
        ["SP_Inspecting"] = "The launcher check was still pending. Start Game was not clicked.",
        ["SP_Button"] = "No usable Start Game button was confirmed. No click was sent.",
        ["SP_Waiting"] = "The launcher showed Waiting. Start Game was not clicked. Check for a running game or update before quitting the idle launcher and retrying.",
        ["SP_Closing"] = "The previous Silver Palace launcher has not exited. No new launch or click was sent.",
        ["SP_Retiring"] = "The old Silver Palace launcher stayed on Waiting. Quit requested, checking for exit.",
        ["SP_Reopened"] = "Confirmed the old Silver Palace process exited. Reopened the official launcher once.",
        ["SP_Retained"] = "Could not confirm an idle Silver Palace launcher or matching signatures. Kept the original window.",
        ["SP_Changed"] = "The Silver Palace window, process or input changed during recovery. Stopped recovery.",
        ["SP_CloseRequested"] = " The Silver Palace launcher opened for this run was asked to quit. Exit is unconfirmed.",
        ["SP_Kept"] = " No request was sent to quit the Silver Palace launcher.",
        ["SP_Dialog"] = "Waiting for a launcher dialog to close. Start Game was not clicked.",
        ["SP_Update"] = "Waiting for the official update to finish. Start Game was not clicked.",
        ["SP_Existing"] = "An existing client window was not yet verified. Start Game was not clicked.",
        ["SP_Verifying"] = "Start Game checks were still in progress. No click was sent.",
        ["SP_Idle"] = "The desktop had not been idle for 4.2 seconds. Start Game was not clicked.",
        ["SP_Pressing"] = "The Start Game click was interrupted. Check the client before retrying.",
        ["SP_Client"] = "Clicked Start Game once. The game window was not yet verified.",
        ["SP_OtherWindow"] = " A different window was in the foreground at timeout.",
        ["WG_DailyOnly"] = "NIKKE CN only supports the full daily routine. Unsupported arguments. Nothing was started.",
        ["WG_Binding"] = "Check the WeGame shortcut and start button settings.",
        ["WG_Version"] = "WeGame files changed. Verify the official version.",
        ["WG_Ocr"] = "Check the matching OK-Manager Agent and the Windows Simplified Chinese OCR language pack.",
        ["WG_Window"] = "Waiting for the official WeGame page",
        ["WG_Size"] = "Waiting for the verified WeGame size and scale",
        ["WG_Selected"] = "Waiting for the NIKKE home page and QQ channel",
        ["WG_Controls"] = "The WeGame button structure or position changed.",
        ["WG_Attention"] = "Could not verify a single Start button, or WeGame shows a login or update prompt.",
        ["WG_Stale"] = "WeGame took too long to verify. No click sent.",
        ["WG_UpdateCheck"] = "Checking the WeGame update button and download size",
        ["WG_Updating"] = "Waiting for the WeGame page to finish updating",
        ["WG_UpdateSent"] = "Update requested. Check its progress in WeGame",
        ["WG_ResourceRestart"] = "Update verified. The original client exited. Waiting for WeGame",
        ["WG_ResourceReady"] = "Resources checked. Waiting for the helper to start",
        ["WG_ResourceInput"] = "Desktop input is still in use. Wait for the resource check to release it and try again.",
        ["WG_ResourceStop"] = "Could not verify resource progress or client. Helper not started",
        ["WG_Start"] = "Waiting for an enabled WeGame start button",
        ["WG_Changed"] = "WeGame or desktop input changed. No click sent.",
        ["WG_Idle"] = "Waiting for WeGame and an idle desktop",
        ["WG_Visible"] = "Waiting for WeGame to be visible in front",
        ["WG_Client"] = "Waiting to verify the client opened by WeGame",
        ["WG_Background"] = "The game started but is not in the foreground. The assistant has not taken over",
        ["WG_Capture"] = "Could not read the WeGame window. No click sent.",
        ["WG_TimeoutFmt"] = "WeGame timed out ({0}). Skipping this task.",
        ["EF_Binding"] = "Check the official Endfield launcher and page settings.",
        ["EF_Version"] = "The Endfield launcher changed. Verify the official version.",
        ["EF_Window"] = "Waiting for the Endfield launcher window",
        ["EF_Size"] = "Waiting for the verified Endfield window size and scale",
        ["EF_Selected"] = "Waiting for the selected Endfield page and title",
        ["EF_Start"] = "Waiting for a single enabled Endfield start button",
        ["EF_Changed"] = "Endfield window or desktop input changed. No click sent.",
        ["EF_Idle"] = "Waiting for an available Endfield launcher and an idle desktop",
        ["EF_Hung"] = "The Endfield launcher is not responding",
        ["EF_Reopened"] = "The previous Endfield launcher exited. Reopened the official launcher.",
        ["EF_Recovered"] = "The Endfield game window is ready.",
        ["EF_Visible"] = "Waiting for the Endfield launcher to be visible in front",
        ["EF_Client"] = "Waiting for the official launcher to open Endfield",
        ["EF_Capture"] = "Could not read the Endfield launcher. No click sent.",
        ["EF_TimeoutFmt"] = "Endfield timed out ({0}). Skipping this task.",
        ["Main_ChildDisconnectError"] = "Child session disconnect error. Task results unchanged.",
        ["Main_ChildDisconnectWithFailures"] = "Some tasks failed. Child session disconnect error.",
        ["Main_ChildDisconnectAfterStop"] = "Stopped. Child session disconnect error.",
        ["Main_ChildDisconnected"] = "Child session disconnected.",

        // Notifications
        ["Nav_Notifications"] = "Notifications",
        ["Notify_Title"] = "Notifications",
        ["Notify_Subtitle"] = "Push a summary to your phone or mailbox when runs finish.",
        ["Notify_WhenTitle"] = "When to notify",
        ["Notify_QueueRuns"] = "After queue runs",
        ["Notify_SingleRuns"] = "After single project runs",
        ["Notify_ProjectStart"] = "When each project starts",
        ["Notify_ProjectStartTip"] = "Also push when the queue or the Run button on a card starts a project (not Open). Sent regardless of the send condition",
        ["Notify_StartTitle"] = "{0}: {1} · started",
        ["Notify_StartLine"] = "{0} started running",
        ["Notify_TriggerLabel"] = "Send",
        ["Notify_TriggerAlways"] = "Every run",
        ["Notify_TriggerProblems"] = "Failures or problems found",
        ["Notify_TriggerFailures"] = "Failures only",
        ["Notify_DetailedReport"] = "Send detailed reports",
        ["Notify_DetailedReportDesc"] = "Mail and Discord also get each run's report as an HTML file with screenshots; PushPlus gets an HTML summary.",
        ["Notify_ChannelsTitle"] = "Channels",
        ["Notify_ChannelsDesc"] = "Add one or more channels. Keys and passwords are saved only on this PC.",
        ["Notify_AddChannel"] = "Add",
        ["Notify_NoChannels"] = "No channels yet. Pick a type and click Add.",
        ["Notify_Test"] = "Send Test",
        ["Notify_Delete"] = "Delete",
        ["Notify_Testing"] = "Sending…",
        ["Notify_TestOk"] = "Test message sent.",
        ["Notify_TestFailed"] = "Failed: {0}",
        ["Notify_TestTitle"] = "{0} test notification",
        ["Notify_TestBody"] = "If you can read this, the channel works. ({0})",
        ["Notify_SentLog"] = "Notification sent: {0}",
        ["Notify_SendFailedLog"] = "Notification failed ({0}): {1}",
        ["Notify_ShowSecrets"] = "Show keys",
        ["Notify_FieldName"] = "Name",
        ["Notify_FieldUrl"] = "Webhook URL",
        ["Notify_FieldSendKey"] = "SendKey",
        ["Notify_FieldToken"] = "Token",
        ["Notify_FieldTopic"] = "Group topic (optional)",
        ["Notify_FieldSecret"] = "Signing secret (optional)",
        ["Notify_FieldDeviceKey"] = "Device key",
        ["Notify_FieldBarkServer"] = "Server (optional)",
        ["Notify_FieldSmtpPreset"] = "Mailbox",
        ["Notify_FieldSmtpHost"] = "SMTP server",
        ["Notify_FieldSmtpPort"] = "Port",
        ["Notify_FieldSmtpUser"] = "Sender address",
        ["Notify_FieldSmtpPassword"] = "Authorization code / password",
        ["Notify_FieldSmtpTo"] = "Recipients (empty = sender)",
        ["Notify_FieldMethod"] = "Method",
        ["Notify_FieldHeaders"] = "Headers (JSON)",
        ["Notify_FieldTemplate"] = "Body template",
        ["Notify_SmtpPresetQQ"] = "QQ Mail",
        ["Notify_SmtpPreset163"] = "163 Mail",
        ["Notify_SmtpPresetCustom"] = "Other",
        ["Notify_Type_System"] = "Windows notification",
        ["Notify_Type_Smtp"] = "Email (SMTP)",
        ["Notify_Type_ServerChan"] = "Server酱",
        ["Notify_Type_PushPlus"] = "PushPlus",
        ["Notify_Type_WeCom"] = "WeCom robot",
        ["Notify_Type_DingTalk"] = "DingTalk robot",
        ["Notify_Type_Feishu"] = "Feishu / Lark bot",
        ["Notify_Type_Bark"] = "Bark",
        ["Notify_Type_Discord"] = "Discord",
        ["Notify_Type_CustomWebhook"] = "Custom webhook",
        ["Notify_Hint_System"] = "Shows a Windows notification on this PC.",
        ["Notify_Hint_Smtp"] = "For QQ/163 mail, turn on SMTP in the mailbox settings and use the authorization code it gives you, not your login password.",
        ["Notify_Hint_ServerChan"] = "Get a SendKey at sct.ftqq.com. Server酱³ keys (sctp…) work too.",
        ["Notify_Hint_PushPlus"] = "Get a token at pushplus.plus.",
        ["Notify_Hint_WeCom"] = "Group robot webhook URL: https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=…",
        ["Notify_Hint_DingTalk"] = "Robot webhook URL. If the robot uses signing (加签), also fill in its SEC… secret.",
        ["Notify_Hint_Feishu"] = "Custom bot webhook URL. If signature verification is on, also fill in the secret.",
        ["Notify_Hint_Bark"] = "Device key from the Bark app. Leave the server empty to use https://api.day.app.",
        ["Notify_Hint_Discord"] = "Channel settings → Integrations → Webhooks → copy the webhook URL.",
        ["Notify_Hint_CustomWebhook"] = "Placeholders: {title} {content} {markdown} {html} {short} {outcome} {datetime} {date} {time}",
        ["Notify_FieldOneBotUrl"] = "HTTP API address",
        ["Notify_FieldAccessToken"] = "Access token (optional)",
        ["Notify_FieldQqUsers"] = "QQ numbers (private)",
        ["Notify_FieldQqGroups"] = "QQ group numbers",
        ["Notify_Type_OneBot"] = "QQ bot (OneBot)",
        ["Notify_Hint_OneBot"] = "Enable the OneBot v11 HTTP server in NapCat, LLOneBot or Lagrange. Enter its full URL and numeric QQ or group IDs separated by commas. QQ Open Platform app credentials cannot be used here.",
        ["Notify_OneBotInvalidUrl"] = "Enter the OneBot v11 HTTP or HTTPS server address, for example http://127.0.0.1:3000.",
        ["Notify_OneBotInvalidRecipient"] = "Enter a positive numeric QQ or group ID. This channel uses OneBot v11. QQ Open Platform OpenIDs are unsupported.",
        ["Notify_OneBotInvalidResponse"] = "Unexpected response. Check that the address points to a OneBot v11 HTTP server.",
        ["Notify_OneBotRequestFailed"] = "Check the OneBot HTTP server and access token ({0}).",

        // Scheduling
        ["Nav_Scheduling"] = "Task plans",
        ["Queue_EditSchedule"] = "Task plans…",
        ["Sched_Groups"] = "My plans",
        ["Sched_GroupsHint"] = "Create a timeline or a sequence. Plans are saved separately from the manual queue.",
        ["Sched_AddGroup"] = "＋ New plan",
        ["Sched_GroupName"] = "Plan {0}",
        ["Sched_DefaultGroup"] = "Previous schedule",
        ["Sched_GroupPlaceholder"] = "Plan name",
        ["Sched_Members"] = "＋ Choose tasks",
        ["Sched_EmptyGroup"] = "No tasks selected",
        ["Sched_RemoveGroup"] = "Delete plan",
        ["Sched_ConfirmRemove"] = "Delete plan “{0}” with all steps and times? Projects and files will be kept.",
        ["Sched_Once"] = "Once per day on success",
        ["Sched_Every"] = "Run every time",
        ["Sched_AddTime"] = "＋ Add time",
        ["Sched_EnableTime"] = "Enable time",
        ["Sched_RemoveTime"] = "Remove time",
        ["Sched_LastPower"] = "Power actions wait for the last active time of the day and all running tasks.",
        ["Sched_GroupHelp"] = "Choose tasks and enable times. {0}",
        ["Sched_ManualHint"] = "Run the selected projects again, even on the same day. Task plans are unaffected.",
        ["Sched_RemoveSuccessful"] = "Remove projects from the queue after all their targets succeed",
        ["Plan_Follow"] = "Use project setting",
        ["Plan_FollowTarget"] = "Use project target",
        ["Plan_TargetMissingLabel"] = "Unavailable · {0}. Select another target.",
        ["Plan_TargetMissing"] = "The target chosen in the plan is unavailable. Select another one in Task plans.",
        ["Plan_Step"] = "Step {0}",
        ["Plan_Timeline"] = "Timeline",
        ["Plan_Sequence"] = "Sequence",
        ["Plan_On"] = "Enabled",
        ["Plan_Paused"] = "Paused",
        ["Plan_Run"] = "▶ Run now",
        ["Plan_Parallel"] = "Parallel",
        ["Plan_AddStep"] = "＋ Add step",
        ["Plan_Up"] = "Move up",
        ["Plan_Down"] = "Move down",
        ["Plan_DeleteRow"] = "Remove row",
        ["Plan_TimelineHint"] = "Each time starts independently. Tasks run together unless they share a project or emulator instance.",
        ["Plan_SequenceHint"] = "Tasks in a step run together. The next step waits for all to finish. Shared emulators run in order. Use ↑ ↓ to reorder.",
        ["Plan_Off"] = "Select “Run task plans” above to enable scheduled starts.",
        ["Plan_NoActive"] = "Enable a plan, choose tasks and switch on a start time.",
        ["Plan_TargetsChanged"] = "Selected emulators have changed or are unavailable. Check the project targets and retry.",
        ["Plan_Busy"] = "Wait for running tasks to finish before starting a plan manually.",
        ["Plan_Shared"] = "Shared emulator · serial",
        ["Plan_EmptyPicker"] = "Add a project first",
        ["Queue_RunPlan"] = "Run plan",
        ["Queue_AllSlots"] = "Run all enabled times in order",
        ["Queue_NoPlans"] = "No plans yet",
        ["Queue_NoTasks"] = "No tasks configured",
        ["Queue_ManagePlans"] = "Manage task plans…",
        ["Sched_Title"] = "Task plans",
        ["Sched_Subtitle"] = "Assign tasks to times or arrange them in a sequence.",
        ["Sched_Advanced"] = "Advanced mode",
        ["Sched_AdvancedDesc"] = "When off, the current project queue runs at one time each day. When on, you can arrange several plans, times and steps, and those run instead.",
        ["Sched_KeptPlans"] = "Saved advanced plans: {0}. They do not run while advanced mode is off.",
        ["Sched_SimpleSubtitle"] = "Run the project queue at a set time each day.",
        ["Sched_SimpleTime"] = "Daily start time",
        ["Sched_SimpleTimeDesc"] = "Runs the projects in the queue at that moment, in their current order and with their current tasks.",
        ["Sched_SimpleEnable"] = "Enable {0}",
        ["Sched_SimplePaused"] = "The time of your earlier plan was kept but is not enabled, because the plan was off or the queue now differs from it. Check the project queue, then use the enable button below.",
        ["Sched_SimpleAmbiguous"] = "Your saved advanced plans have no single start time to take over, so nothing starts by itself. Choose a time below, or turn on advanced mode to keep using the plans.",
        ["Sched_SimpleChoose"] = "Choose a daily start time below.",
        ["Sched_SimpleCatchUpDesc"] = "If OK-Manager was closed or the PC was off or asleep at the start time, the queue runs once, as it is then, when OK-Manager opens or the PC resumes. Older misses are skipped.",
        ["Sched_NextRunLabel"] = "Next start",
        ["Sched_NoTimesHint"] = "Use the Run button to start the queue. Opening OK-Manager leaves the queue idle.",
        ["Sched_Today"] = "Today",
        ["Sched_Tomorrow"] = "Tomorrow",
        ["Sched_DayLong_Monday"] = "Monday",
        ["Sched_DayLong_Tuesday"] = "Tuesday",
        ["Sched_DayLong_Wednesday"] = "Wednesday",
        ["Sched_DayLong_Thursday"] = "Thursday",
        ["Sched_DayLong_Friday"] = "Friday",
        ["Sched_DayLong_Saturday"] = "Saturday",
        ["Sched_DayLong_Sunday"] = "Sunday",
        ["Sched_InUnderMinute"] = "in under a minute",
        ["Sched_InMinutes"] = "in {0} min",
        ["Sched_InHoursMinutes"] = "in {0} h {1} min",
        ["Sched_InDaysHours"] = "in {0} d {1} h",
        ["Sched_DetailWakeAt"] = "Wakes the PC at {0}",
        ["Sched_DetailThen"] = "then: {0}",
        ["Sched_DetailThenNothing"] = "the PC stays on afterwards",
        ["Sched_QueueSummaryNext"] = "Next run: {0}",
        ["Sched_QueueSummaryManual"] = "No automatic runs",
        ["Sched_QueueSummaryAuto"] = "Runs automatically: {0}",
        ["Sched_WarnQueueEmpty"] = "The queue is empty. Choose a task on the project cards, or automatic runs will have nothing to do.",
        ["Sched_WarnWakeTimersOff"] = "Windows wake timers are off, so this PC will not wake for scheduled runs. Turn them on in \"Wake this PC\" below.",
        ["Sched_WarnShutdownWake"] = "A PC that is shut down cannot be woken by a timer. To wake for the next scheduled run, choose Sleep or Hibernate.",
        ["Sched_DailyTimeLabel"] = "Start times",
        ["Sched_TimesTitle"] = "Run task plans",
        ["Sched_TimesDesc"] = "Wake at {0} if enabled. Start at {1}. {2}",
        ["Sched_MissedCaughtUp"] = "Missed times are caught up within {0} h.",
        ["Sched_MissedSkipped"] = "Missed times are skipped.",
        ["Sched_CatchUpTitle"] = "Catch up missed times",
        ["Sched_CatchUpDesc"] = "For all plans. If OK-Manager was closed or the PC was off or asleep, each plan runs its latest missed time once when OK-Manager opens or the PC resumes. Older misses are skipped.",
        ["Sched_CatchUpHour"] = "Up to 1 hour late",
        ["Sched_CatchUpHours"] = "Up to {0} hours late",
        ["Sched_CatchUpLog"] = "{0} Requested a missed scheduled run.",
        ["Sched_AutoRunTitle"] = "Start the queue",
        ["Sched_AutoRunDesc"] = "Runs at most once per day. The daily reset hour in Settings marks the start of a new day.",
        ["Sched_WakeTitle"] = "Wake this PC",
        ["Sched_WakeDesc"] = "Wake the PC from sleep or hibernation shortly before each scheduled run.",
        ["Sched_WakeLeadLabel"] = "Wake up",
        ["Sched_MinutesBefore"] = "{0} min before the run",
        ["Sched_WakeTimersOn"] = "✓ Windows wake timers are allowed in the current power plan.",
        ["Sched_WakeTimersOff"] = "Windows wake timers are off in the current power plan, so the PC will not wake.",
        ["Sched_WakeTimersImportant"] = "Windows only allows important wake timers in the current power plan, so the PC may not wake.",
        ["Sched_WakeTimersUnknown"] = "Could not read the Windows wake timer setting.",
        ["Sched_WakeTimersEnableBtn"] = "Allow wake timers",
        ["Sched_WakeTimersEnableFailed"] = "Could not allow wake timers: {0}",
        ["Sched_WakeSyncFailed"] = "Could not set up the wake task: {0}",
        ["Sched_WakeNote"] = "Works from sleep and hibernation while you are signed in to Windows; a PC that is shut down cannot be woken. Some PCs also need wake timers allowed in the BIOS.",
        ["Sched_Parallel"] = "Queue parallelism",
        ["Sched_ParallelDesc"] = "Applies to the project queue, including its daily run. Advanced plans run the projects of each row in parallel.",
        ["Sched_ParallelHint"] = "Projects that use any unchecked environment run one at a time afterwards. Changes apply to the next queue.",
        ["Main_ParallelRunning"] = "Running in parallel · {0}",
        ["Sched_AfterTitle"] = "After the queue finishes",
        ["Sched_AfterDesc"] = "What to do with this PC once every queued project has run.",
        ["Sched_Power_None"] = "Do nothing",
        ["Sched_Power_Sleep"] = "Sleep",
        ["Sched_Power_Hibernate"] = "Hibernate",
        ["Sched_Power_Shutdown"] = "Shut down",
        ["Sched_HintSleep"] = "Low power, resumes in seconds. Pairs well with \"Wake this PC\" for the next scheduled run.",
        ["Sched_HintSleepUnavailable"] = "This PC does not report sleep support; it may not go to sleep.",
        ["Sched_HintModernStandby"] = "This PC uses Modern Standby: the display turns off and the PC enters standby.",
        ["Sched_HintHibernate"] = "Saves your session to disk and powers off; can still be woken for the next scheduled run.",
        ["Sched_HintHibernateUnavailable"] = "Hibernation is not turned on for this PC (run \"powercfg /hibernate on\" as administrator), so this may fail.",
        ["Sched_HintShutdown"] = "Closes all apps and turns the PC off.",
        ["Sched_CountdownLabel"] = "Wait before acting",
        ["Sched_Seconds"] = "{0} seconds",
        ["Sched_Minutes"] = "{0} minutes",
        ["Sched_OnlyAfterAuto"] = "Only after automatic runs",
        ["Sched_OnlyAfterAutoDesc"] = "Skip the action when you start the queue yourself, so a manual run never turns off the PC you are using.",
        ["Sched_ExitOnSuccess"] = "Exit OK-Manager after the queue succeeds",
        ["Sched_ExitOnSuccessDesc"] = "Automatically exit the app when every queued project succeeds; skipped if any project fails, the queue is stopped, or a power action above runs.",
        ["Sched_ExitOnSuccessLog"] = "Queue finished successfully; exiting OK-Manager.",
        ["Sched_KeepAwake"] = "Keep the PC awake while the queue runs",
        ["Sched_KeepAwakeDesc"] = "Stops Windows from sleeping or turning the display off in the middle of a run. Power settings are not changed.",
        ["Sched_CountdownTitle"] = "Queue finished · {0}",
        ["Sched_CountdownText"] = "This PC will {0} in {1} s.",
        ["Sched_CountdownRunNow"] = "{0} now",
        ["Sched_PowerCancelledLog"] = "Cancelled: {0} after the queue.",
        ["Sched_PowerCountdownLog"] = "Queue finished. {0} in {1} seconds unless cancelled.",
        ["Sched_PowerCountdownToast"] = "{0} in {1} seconds. Open OK-Manager to cancel.",
        ["Sched_PowerSkippedBusy"] = "Power action skipped: a task started during the countdown.",
        ["Sched_PowerExecutingLog"] = "Running power action: {0}.",
        ["Sched_PowerFailed"] = "{0} failed: {1}",
        ["Sched_SkippedBusyLog"] = "{0} Skipped because the queue was busy at the time of the check.",
        ["Sched_SkippedPriorLog"] = "{0} Skipped. The queue recorded success on the planned or current game day.",
        ["Sched_SkippedEmptyLog"] = "Scheduled run at {0} skipped: the queue is empty.",
        ["Sched_SkippedDoneLog"] = "{0} Skipped. The queue recorded success today.",
        ["Sched_TriggeredLog"] = "{0} Requested a scheduled queue start.",
    };
}
