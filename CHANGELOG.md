# Changelog

Each release has a `## vX.Y.Z (YYYY-MM-DD)` section. The release workflow copies the section of the
tagged version into the GitHub release notes, and OK-Manager shows it as the update notes.

## Unreleased · 0.1.68 fork

- Export diagnostic logs as a ZIP even when Windows lacks tar.exe. Keep local videos and temporary files out of exports. Projects using a checkout whose recovery could not be verified stay blocked for that queue, while unrelated projects continue.
- Run a selected list of official-launcher daily tasks once with `--run-projects`, in the requested order, without editing the saved queue or its schedule.
- Keep the startup safeguard for unreadable settings. A persistent lock or corrupt file stops loading before defaults can overwrite it.
- For newly launched Azur Promilia clients with foreground handoff enabled, wait for two consecutive checks when the foreground window briefly disappears. These checks leave focus alone.
- Add optional HoYoPlay calibration for Zenless Zone Zero CN. Verify the selected game, a single start button and an unchecked DX12 box. Calibration is off by default.
- Distinguish WeGame updates from game launches for NIKKE CN. Helpers without resource checks keep their existing flow. Upgrade helpers using the first resource check protocol to the matching second version. The separate NKAS interface opens through its batch launcher. Its queue command stays the same.
- Keep the previous report index when writers compete. Reopening reports retries a blocked update.
- Check submodule revisions after a failed update, even when Git hides submodule changes in the parent repository.
- Reports distinguish queue success, cancellation and verified reward claims. When a launch time is recorded, the run must finish after launch and within the same game day for the claim to count.
- Reports tell you when a main-desktop run stopped before the helper could start. It does not count as an attempt. Missing replies still show an unconfirmed start.
- The shared HoYoPlay launcher rechecks Start and Update and avoids reopening during updates. Main desktop history records launcher actions separately from helper startup.
- When run history is unreadable, commands with skip options report the issue and stop. Plans that skip successful projects keep their scheduled time for normal catch-up. Independent plans continue.
- Compatible NTE helpers can identify a new game client started by the official launcher for a daily run on the main desktop. Optional cleanup requests a normal game exit only after verifying the character’s claim, the end of capture and the same idle window. The launcher stays open.
- Main-desktop reports for games using an official launcher show available Windows commit headroom at startup, the lowest sample and the final sample. A low reading is advisory and does not stop the run.
- When a project already added to the manager has a missing or duplicate card, `--run-projects` reports that step as a failure and continues in order. The failed step does not count as a launch. Unknown or removed projects still invalidate the request.
- Reports and completion notifications now identify a manual run with multiple distinct projects. Multiple accounts or targets for the same project keep the single-project label.
- Silver Palace can now reopen an older official launcher stuck on “Waiting” after confirming that the original process has exited. This option is off by default.
- A compatible Silver Palace helper can resume the same daily run once after an in-game update requires a restart. This main-desktop option is off by default.
- Azur Promilia reports the last confirmed startup step. On the main desktop, optional recovery can retire an unresponsive existing launcher through its own menu and reopen it once. Recovery stops if the game appears or an update is in progress.
- With both NTE cleanup options enabled, the manager can dismiss the verified CrashCapture startup error once during a managed daily run. The failed run stays unverified.
- WeGame can now recognize the calibrated QQ launch page for NIKKE when it exposes only native browser panels. A verification prompt still blocks the launch.
- When a NIKKE CN resource check stops, the run log shows the last stage, elapsed time and exit code if available.

## v0.1.68 (2026-12-31)

- Added OK-HBR for the Chinese PC version of Heaven Burns Red. Install or update it from GitHub or MirrorChyan. The queue defaults to one-click dailies.
- Before the first run, open the game through the Bilibili launcher, reach the home screen and let OK-HBR connect once. Keep the game visible in the foreground at 16:9 in its session.
- Fixed a startup issue that could overwrite saved settings with defaults when OK-Manager could not read `state.json` (#160).
- Fixed opening the NKAS interface by using its `start_nkas.bat` launcher (#164).

## v0.1.67 (2026-12-30)
- The Task plans page has a new **Advanced mode** switch. It is off by default for everyone, including existing users who already had several plans. With it off you only choose one daily start time. At that time, or when catching up, OK-Manager runs the project queue as it is then: its projects, order, tasks and parallel settings.
- Your earlier plans, times and steps are all kept, but they do not run or wake the PC while advanced mode is off. To keep using them, turn on **Advanced mode** on the Task plans page. It then stays on after a restart, and switching back and forth loses neither set of settings.
- Please check your start time on the Task plans page after updating. A single active time is kept as is when the queue holds nothing the plan did not. It is paused if the queue is empty or holds other projects or tasks: check the queue, then click **Enable**. If you had several different times, choose one yourself or turn on advanced mode. Times that passed before the update or a switch do not start at once.
- Wake, startup, queue parallelism and power settings are now shown directly instead of inside a collapsed section.
- Fixed queue runs dropping MAA's "exit PC client" setting when newer MAA versions save the post-run actions as text. Thanks to @wxhwuxiaohang (#158).
- Starting with v0.1.67, OK-Manager keeps settings written by a newer version unchanged, so going back between these versions no longer loses them. v0.1.66 and older lack this protection: after going back to them, they run the saved plans as before and discard the advanced mode switch and the daily start time.
- Fixed unreadable labels on disabled buttons in the Child Session preview while it is read-only.

## v0.1.66 (2026-12-28)
- The NIKKE CN helper now rejects unsupported arguments before opening WeGame. Asking for a single task no longer starts the full daily routine.
- Fork integration keeps each original time on catch-up receipts. Once-per-day plans use the project reset hour and the actual assistant start. A stop or a busy manual session consumes the slot.
- Task plans catch up missed runs again. If OK-Manager was closed or the PC was off or asleep at a planned time, each plan runs its latest missed time once when OK-Manager opens or the PC resumes. The limit is 12 hours by default and can be set to up to 24 hours. You can change it or switch it off right below the times on the Task plans page. Times missed before this update are not run (#126).

## v0.1.65 (2026-12-28)
- Added MaaNikki for Infinity Nikki, with installation, automatic updates before a run and instance selection. Existing custom MaaNikki projects now use UTF-8 unless you chose another encoding. Thanks to @white1434 (#148).
- Fixed a child session issue where a game could stay at 1936×1089 after its frame was removed. If the client area retains the old outer dimensions, OK-Manager retries fitting that window to the screen and stops after five consecutive failures (#141).
- Fixed garbled Chinese text in logs and reports from scripts using `ansi`, including ZZZ OneDragon, when Windows uses the UTF-8 system code page (#147).
- Restoring run history from HTML reports no longer mistakes log messages for a failed or manually stopped run (#142).
- Running the same project twice within one second now saves separate reports (#143).
- Exporting logs preserves existing archives if a filename conflicts or the export fails (#144).
- Corrected the tooltip in Simplified Chinese, Traditional Chinese and English to clarify that the selected location applies both to opening the UI and to running tasks (#145).

## v0.1.64 (2026-12-27)
- A scheduled run whose time arrives while the previous queue is still closing no longer gets skipped. OK-Manager checks again as soon as the old queue has finished cleaning up (#133).
- The queue no longer waits indefinitely for an update. Update checks, download responses and stalled downloads each time out after two minutes, and the queue continues with the installed version (#136).
- After a script exits, leftover `TapTap.exe` and orphaned `conhost.exe` processes no longer count as part of the running task (#137).

## v0.1.63 (2026-12-25)
- Refresh MirrorChyan download URLs when starting an update to avoid expired 404 links, and fall back to GitHub automatically if MirrorChyan downloads fail.
- Queue runs of MAA now check `debug/gui.log` entries from the current run and mark the run as failed when MAA reports task errors even if it exits with code 0 (#130).
- Preserve MAA’s exit PC client setting during and after desktop queue runs.
- Clean up abandoned Windows Child Sessions before connecting, verify logoff, and stop waiting when RDP disconnects; observe one-shot agent launch tasks while awaiting the pipe, report missing desktop processes immediately, and fall back to the one-shot LocalSystem service if Task Scheduler fails to launch the helper (e.g. `0x80070005` under Huorong) (#125, #127).
- Fix x64 `POINT` marshaling in Direct View monitor fallback and scope MaaEnd WebView progress checks to the latest launch (#97).
- Treat BetterGI commission map lookup errors as recovered when the same configuration group completes all 4/4 commissions (#124).
- Respect the installed Global update route for OK-NTE instead of falling back to the China update source (#129).
- Avoid duplicate Windows Job termination/disposal and mistargeted stops when stopping or restarting main-desktop runs concurrently (#132).

## v0.1.62 (2026-12-23)
- Schedule tasks by time or group them into steps that run several projects in parallel. Use **Run plan** in the queue bar to start a plan immediately. Existing groups migrate to step-based plans (#117).
- The manual queue keeps your selections by default. A project counts as complete for the day only when all targets succeed in the same run. You can retry partial failures, and overlapping plans recheck completion before running the same project (#117).
- Child Session waits for the desktop to be ready, limits repeated game window resizing and releases the previous run before an immediate retry (#121).
- Added the portable AzurPilot launcher for Azur Lane. Open it once to set up the runtime and the `ap` profile, then stop its built-in scheduler before running the queue (#120).
- If Windows 10 reports a CET error at startup, install Windows updates first. Setup selects compatibility shortcuts when `QueueUserAPC2` is missing. Portable users can launch `ScriptManager.App.Compat.exe`. Only the compatibility launcher and its matching agent opt out of CET hardware shadow stacks (#123).

## v0.1.61 (2026-12-22)
- In Reports, remove all reports or those older than 3 days, 7 days or one calendar month. Cleanup preserves today’s completed queue tasks. Settings can extend history from 7 to 90 days, with up to 20 reports per project (#115).
- When Endfield or OK-AP reports that its daily task stopped with an exception, the queue now records a failure even if the launcher exits with code 0. This keeps the task eligible for another run that day. Windows wake and window focus behavior are unchanged (#109).

## v0.1.60 (2026-12-21)
- Child Session previews open read-only. Turn off Read-only to use the keyboard or game mouse. Hiding the preview restores read-only mode (#116).
- Enable **Update proxy** in Settings to use an HTTP or HTTPS proxy for app and project updates. The setting is off by default and leaves normal script launches unchanged (#114).
- ALAS and other emulator-only projects now flag missing instances on the card and before queue updates. Use **Select emulator** to choose one or more instances. Other projects can still run (#113).
- The queue waits for its sleep prevention request to clear. If Windows rejects sleep or hibernation, the log now includes the numeric error code even when Windows returns an incomplete message (#110).

## v0.1.59 (2026-12-20)
- When a Child Session shrinks MaaEnd’s fullscreen window to 1920×1032, OK-Manager now fits a 1824×1026 client area inside it. This keeps the 16:9 ratio across task changes without repeatedly resizing to fullscreen (#96).
- To share an emulator, put BAAH immediately after MAA and select the same instance on both project cards. OK-Manager keeps it running between tasks and waits for ADB before starting BAAH. Main Desktop still uses BAAH’s own settings, including Steam (#98).

## v0.1.58 (2026-12-19)
- Once v0.1.58 is installed, OK-Manager uses a single download request for each MirrorChyan self-update package to save CDK quota. Older versions may still use multiple requests when updating to v0.1.58.
- Choose one way to start the queue under **Scheduling**. Daily runs wait for the scheduled time even if Windows wakes the computer or opens OK-Manager early. If you previously enabled several start options, your daily schedule takes priority.

## v0.1.57 (2026-12-18)
- Added Xicheng-Z’s ok-sp and yiboTvT’s ok-spa for Silver Palace. All three projects show their authors. Automatic discovery checks the repository owner to distinguish the two ok-sp installations.
- If a GitHub download fails or has more than an hour left after 20 seconds, OK-Manager offers the project’s available MirrorChyan, Baidu and Quark options. You can keep downloading from GitHub or open an alternative in your browser.
- New icons distinguish download providers, direct downloads, local installations and Git checkouts.

## v0.1.56 (2026-12-18)
- You can now select emulators on the M9A project card. The queue matches each emulator to a saved M9A profile by ADB address. If it cannot find a unique match, it stops that target and explains why. Select **Main Desktop** to keep using M9A’s own device settings (#102).
- After M9A exits, the queue no longer waits for its MuMuManager helper and console host to close (#102).
- When MuMu and the UU Remote client are both running, OK-Manager asks before signing in to a new Child Session because sign-in may close MuMu. Automatic queues skip that sign-in and continue other projects. You can still reuse an existing session. OK-Manager leaves UU Remote running (#65).

## v0.1.55 (2026-12-18)
- The March 7th Assistant card now lets you choose the current login, a specific account or all accounts marked for rotation. For `main --account all`, select **Full run** and **Rotate all accounts**. Manual and queued runs share this choice. **Automatic** keeps your existing rotation settings.
- OK-Manager checks account availability before launch and tracks queue completion separately for each account selection.

## v0.1.54 (2026-12-18)
- In a Child Session, OK-Manager can restore a borderless game window even after five successful adjustments. This helps when Endfield repeatedly shrinks from 1920×1080 to 1920×1032 during MaaEnd tasks. The manager checks the resulting size and stops after five consecutive failures (#96).

## v0.1.53 (2026-12-17)
- When BetterGI retries a task, an earlier exception from that task no longer causes the whole run to fail. Final failures and unclaimed daily rewards still count (#95).
- In a Child Session, OK-Manager waits up to 30 seconds for the desktop to respond before starting a MaaEnd task. If the main window is still missing after three minutes and the current process log shows WebView creation stalled, the queue stops the task and reports the failure. Without that evidence, a silent start triggers a warning and the project timeout still applies (#97).
- The queue now recognizes two more MaaEnd pre-task errors with nonzero exit codes and moves on without waiting for the project timeout (#87).
- OK-Manager checks the downloaded package format and recognizes more ok-script release filenames, so switching between an installer and an archive no longer requires a catalog update in these cases.

## v0.1.52 (2026-12-17)
- OK-AP and OK-SP install and update from their full zip package (MirrorChyan and GitHub), like OK-WW. Before, OK-AP installs from MirrorChyan, and updates of OK-AP v0.10.x installed from MirrorChyan, failed because the zip was run as a setup program. Updating an older OK-AP install keeps its settings.

## v0.1.51 (2026-12-17)
- In a Child Session, OK-Manager restores a game window that shrinks vertically after being fitted to the screen. The queue stops MaaEnd when it aborts over an invalid resolution. Run reports distinguish timeouts from manual stops (#90).
- OK-WW login timeouts and Daily Task exceptions now count as failures even when the launcher exits with code 0 (#91).
- If the active BetterGI profile leaves the app open, OK-Manager warns you and waits 30 seconds after One-Dragon ends before stopping the remaining process tree. This can also close the game. Explicit subtask failures and unclaimed daily rewards still count as failures (#86).
- MAA combat progress in `debug/gui.log` now counts as activity when checking for stalls (#89).
- Choose an individual March 7th Assistant task for manual and queued runs. The catalog now includes OK-SP for Silver Palace and links to project websites.
- Chinese characters now use Chinese fonts before falling back to system fonts.

## v0.1.50 (2026-12-16)
- If Direct view stops updating, the Child Session preview switches to Remote Desktop after about five seconds. OK-Manager retries capture even when the mouse is still and restores Direct view when fresh frames arrive (#54).
- In Scheduling, turn on Parallel execution to run projects on the main desktop, in emulators and in a Child Session at the same time. Each selected environment runs one project at a time in queue order (#57, #84).
- When MuMu times out during shutdown, OK-Manager checks whether the emulator has stopped and retries if it is still running.

## v0.1.49 (2026-12-15)
- Turn on Read only in the Child Session preview to watch without sending mouse or keyboard input. Enabling it turns off Game mouse. Preview titles and tooltips now use fonts for the selected language (#77).
- QQ notifications now check the OneBot v11 HTTP address, numeric recipients and server response. Failure logs and exported notification logs hide recipient IDs (#80).
- ZZZ OneDragon runs now show as failed when the overall task reports failure, even if the launcher exits with code 0. OneDragon can finish closing the game first (#81).
- ALAS and custom scripts can target a specific emulator instance. Custom scripts can also detect failure from an output pattern (#76, #78).
- You can remove a project while keeping its installed files. Fixed crashes when opening links on the About page and failures opening HTML run reports (#74, #75).
- Fixed PyAppify installer selection and updates. Portable apps use their configured ZIP sources, and setup installations use the 2.x launcher.

## v0.1.48 (2026-12-14)
- Child Session preview: fixed viewport clipping on portrait secondary monitors, multi-monitor setups, and resized windows in both Direct View and RDP modes. Added Always-on-Top (Pin) and compact Mini Window (PiP) buttons to the preview title bar (#61, #67).
- BetterGI: added One-Dragon profile selection in the project card run settings (reads saved profiles from `User/OneDragon/*.json` and passes `startOneDragon "<Name>"`) (#67).
- Custom scripts: added an optional Notes field shown directly on the project card to distinguish multiple custom scripts (#67).
- UI: simplified project cards with a compact expandable run-settings footer and aligned Open UI with the selected session mode.

## v0.1.47 (2026-12-14)
- The compact project list puts the task, run target and queue switch on the same row. Open UI always opens the app on the main desktop. Run task uses the selected desktop, Child Session or emulator.
- Projects outside the queue can now select and save a task or instance and a run target. Running a task manually leaves the daily queue's completion status unchanged.
- Added MaaAutoNaruto for Naruto Mobile, with Baidu and Quark download links (#69). MAA_Punish now recognizes both FOS.exe and MFW.exe.
- March 7th Assistant respects account rotation and post-run scripts. Custom scripts can specify their output encoding, including UTF-8 (#62).
- Fixed runs that could hang after the project exited when a background process kept its output open or the WeChat input method was running (#60, #72). Child Session now detects more MuMu installations and blocks MuMu startup tasks at sign-in (#65).

## v0.1.46 (2026-12-13)
- Queue: a project that runs on an emulator (for example MAA on MuMu) is no longer skipped with "no run target selected" when the queue starts right after OK-Manager launches. The queue now waits for the first emulator scan before it checks the targets, and a skipped project now writes the reason to its own log.
- Updates: projects added from an existing folder show their installed version, so the installed release is no longer offered as an update: MaaFramework projects (MaaEnd, M9A, Maa_bbb, MPA, MaaFgo, MaaPetit, MRA) read it from interface.json, March7thAssistant and AALC from assets/config/version.txt.
- Updates: an ok-script app installed from Mirror酱 that updated itself shows its current version instead of the one it was installed with. BetterGI and ZenlessZoneZero-OneDragon, which update themselves, read their version from their own files.

## v0.1.45 (2026-12-13)
- New projects: Maa_bbb (Honkai Impact 3rd) and MRA (Warship Girls R). Maa_bbb runs on the main desktop by default and can run its PC client in a Child Session; the queue runs its current configuration (turn on exit-after-run in Maa_bbb's settings). MRA uses its MXU build and runs on the main desktop. Both install from Mirror酱 or GitHub and have Baidu and Quark download links (#57, #58).
- Queue: MaaEnd, MaaFgo, M9A, MaaPetit and MRA stop and count the run as failed when MXU reports 「任务启动失败」 (for example, no tasks enabled in the instance), so the queue moves on instead of waiting forever (#56).
- Logs: Export Logs now saves a .zip, which can be attached to GitHub issues directly (#56).
- Child Session: the preview no longer uses Remote Desktop's persistent bitmap cache. A stale cache could draw text and icons from the wrong tiles, turning the preview into blocky garbage over an intact wallpaper.

## v0.1.44 (2026-12-12)
- Child Session: MuMu Player no longer closes its running emulators when a Child Session logs on. OK-Manager pauses MuMu's remote service (MuMuRemoteService) for the logon and starts it again right after, so MAA or ALAS keep running on the main desktop; the warning before connecting now only shows when that service cannot be found (#14, #44).
- Schedule: the daily queue runs once every day, also after a missed time: a run missed while the PC was off or asleep, or OK-Manager was closed, starts as soon as OK-Manager runs again (only the latest missed run, once). A project already running on its own makes the run wait instead of dropping it.

## v0.1.43 (2026-12-12)
- Updates: OK-Manager now downloads only the files that changed since the installed version, whichever version that is, read straight out of the release's full package. Skipping releases no longer means downloading the whole app (about 87 MB); a typical update is a few MB. This works from GitHub and from Mirror酱, and falls back to the whole package when a server cannot serve parts of a file.

## v0.1.42 (2026-12-11)
- Projects: an update installed from a package is no longer undone by the version the app reports on disk, so OK-NTE stops offering (and downloading) the same update again after every install (#45).
- Queue: when MXU (MaaEnd, MaaFgo, MaaPunish…) has no auto-run instance set, the queue runs its first saved instance instead of opening it and waiting forever; the log says so (#50).
- Queue: NKAS runs its own updater before each queue run, unless auto-update is off in its settings, so its fixes arrive without starting it by hand (#50).
- Child Session: the taskbar is hidden inside the Child Session and its screen strip is given to the game, so full-screen games keep 1920×1080 and are no longer covered (MaaEnd stopped on its 16:9 check). The main desktop's taskbar is not changed (#47).
- Child Session: started right after Windows logon (auto-start with a Child Session project first), it now waits until the desktop's own startup apps have started, instead of keeping them from starting (#48).

## v0.1.41 (2026-12-11)
- Child Session: Direct view, on by default, shows the preview from a capture taken inside the session at its full frame rate (up to the new 120 FPS option), with the session's mouse cursor. It restarts by itself when the session's display changes, and can be switched off under Child Session → RDP Session Control, next to a new option to show the frame rate in the preview's title bar.
- Child Session preview: the title bar names the GPU that draws the session's desktop and the GPU the game runs on, fits narrow windows (Start and Switch window are icons, the text shortens with "…"), and no longer covers its buttons.
- Child Session: game mouse no longer turns the camera too far in games such as Wuthering Waves; while a game shows its cursor (menus), the mouse works normally.
- Settings: new Game GPU option that sets the Windows graphics preference of every supported game at once (let Windows decide, high performance, power saving or a specific GPU). It asks first, and applies on the main desktop and in the Child Session from each game's next start.
- Child Session: reconnects after the Remote Desktop service crashes, always signs the session out when closing, and no longer forces full-colour encoding.

## v0.1.40 (2026-12-11)
- Child Session: a panel at the bottom of the sidebar shows the Child Session's state on every page, with Start, View / Hide and Close buttons.
- Child Session preview: new title-bar buttons: Switch window (opens the window switcher inside the session), Start (presses the Windows key there), Game mouse (lets games that lock the cursor turn the camera with the mouse; hold Alt to free the cursor) and a mute button (starts muted; an existing Child Session must reconnect once for sound to work).
- Child Session: a Frame Rate option (30 or 60 FPS, applies at the next sign-in), and GPU video encoding with high quality and full color detail, so game text and menus in the preview are sharp.
- Child Session: asks before starting a Child Session while MuMu is running, because MuMu closes its emulators when another session of the same user logs on; automatic runs show a notification and go ahead (#14, #44).
- Queue: MaaFramework projects started with autostart (M9A, MaaEnd, MaaFgo, MaaPetit) can pick which saved instance to run.

## v0.1.39 (2026-12-10)
- Projects: each card has a ▶ Run button that runs that project's tasks on its own, like the queue does, with a Stop button while it runs; Start Queue is disabled meanwhile. Run Report moved into the ⋯ menu, and the card and queue buttons now show tooltips.
- Notifications: added a QQ bot channel (OneBot v11, e.g. NapCat or LLOneBot) that sends to QQ users and groups (#38).
- Notifications: added an optional "When each project starts" notification, off by default (#38).
- ok-script projects: the task picker shows each task's own name in the app's language (for example 📅 每日任务) instead of its class name.

## v0.1.38 (2026-12-10)
- Child Session: waits up to 60 seconds (was 15) for the agent to connect after it is launched, so slower machines no longer log the Child Session off before the project starts (#41).
- Projects: added MaaFgo (Fate/Grand Order, emulator) with Mirror酱, GitHub and netdisk downloads (#39).
- Queue: MaaEnd now runs its tasks automatically and exits when done, instead of only opening its window (#42).

## v0.1.37 (2026-12-10)
- Child Session: extended automatic borderless fitting to run session-wide, so oversized windowed games opened manually inside the Child Session (both known catalog/custom games and unknown full-resolution windowed games) are also converted to borderless without affecting normal maximized desktop apps.

## v0.1.36 (2026-12-10)
- Child Session: automatically switches oversized windowed games (such as 1080p windowed Genshin Impact in a 1080p Child Session, where the title bar and borders overflow the screen) to borderless windowed at `(0, 0)` so screen capture and automation work reliably.

## v0.1.35 (2026-12-10)
- Child Session preview: redesigned with a unified dark custom title bar, smooth aspect-ratio-preserving scaling (including high-DPI upscaling without grey borders), a Full Screen button, and a YouTube-style top-center hover pill to exit full screen (#17).
- Child Session: suppressed `ClickToDo.exe` during logon and auto-dismissed Windows 11 `SystemApps` access-denied error popups inside the Child Session so they cannot obstruct games or scripts.
- Child Session credentials: added an encrypted local DPAPI fallback when Windows Credential Manager fails to save (e.g. error 1312 under Task Scheduler auto-start), preventing repeated password prompts.
- Scheduling: added an "Exit OK-Manager after the queue succeeds" toggle (off by default) under "After the queue finishes".
- Queue timeout: added a 12-hour (720 min) preset for long overnight runs (#36).

## v0.1.34 (2026-12-09)
- Added a per-project "Auto-update" option on queued updatable projects to automatically check and update them before the queue runs.
- Changed per-project queue timeout to a preset dropdown (15 min to 6 hr or no timeout), defaulting to 1 hour.
- Highlighted per-card Update buttons in the primary accent color when an update is available.
- OK-NTE / ok-script projects: hid `LauncherTask` from the queue task picker (preserving original `-t` indices), selected the manifest's default task (e.g. `DailyRoutineTask`), and auto-migrated saved `LauncherTask` entries (#33).
- MAA target picker: moved Emulator Instances to the top, clearly labeled desktop options as "PC Client · Main Desktop / Child Session" to prevent accidentally switching emulator setups to PC mode, and added `HKCU` registry scanning for per-user emulator installs (#35).
- Added a direct download link for the `-setup.exe` installer in GitHub Release notes.

## v0.1.33 (2026-12-09)
- OK-WW installs and updates from its new full zip package (MirrorChyan and GitHub) instead of the 7z.
- Mirror酱 incremental updates now apply to the right folder for packages with a top-level folder; before, the changed files landed in a subfolder and the project stayed on the old version.
- Downloaded packages are opened by their content instead of their file name, so a zip saved under another extension installs correctly.

## v0.1.32 (2026-12-09)
- Added MaaPetit (星布谷地).
- Added a per-project queue timeout in minutes: a project that runs longer is stopped, marked as failed, and the queue continues with the next project (#32).
- Child Session: no longer silently falls back to an unelevated agent when the elevated launch fails, and shows a clear hint when a project needs administrator rights (#32).
- Faster startup: the main window now opens with the project list already shown (about 15-20% faster to a fully displayed UI), and no longer briefly shows the wrong language.
- Moved app updates into the version card on the About page.
- Updated Baidu and Quark download share links.

## v0.1.31 (2026-12-08)
- Fixed a race where launching OK-Manager again could fail to bring the running window forward: the running instance now confirms it received the request.

## v0.1.30 (2026-12-08)
- Added an About page with the app version and links to the website, community, GitHub source and sponsor page.
- Child Session resolution: 1920 x 1080 is now marked as recommended, and selecting 1280 x 720 shows a warning that most games don't work at that resolution.

## v0.1.29 (2026-12-08)
- Enforced a single running instance per user across sessions: launching again activates the existing window, while `--wake` and `--autostart` exit cleanly instead of opening duplicate instances and firing scheduled slots twice (#26).
- If today's queue has already completed and OK-Manager was exited, Windows auto-start on the same logical day now exits immediately.
- Moved the "Do not start in Child Session" logon-task suppression setting from Settings to the Child Session page.
- Disabled PyAppify self-update checks and launcher interactions (`OK_DISABLE_PYAPPIFY=1`, `PYAPPIFY_VERSION=0`) when launching `ok-script` projects directly.
- Logged app version and Windows edition/build on startup, and added Windows edition, `fEnableWinStation`, active RDP port listener, and `localhost` resolution diagnostics on Child Session connection failures.

## v0.1.28 (2026-12-08)
- Added MAA_Punish (Punishing: Gray Raven) and enabled Windows Child Session support for MaaEnd and Whimbox (#15, #18, #23).
- Automatically clean up orphaned Child Sessions and added a "Log Off Other Sessions" button on the Child Session page (#25).
- Redesigned the project page (queued projects grouped first under "In queue" / "Not in queue" headers, unified "Add Project" menu, aligned card actions and queue bar) and polished UI across sidebar, status bar, scheduling, notifications, reports, and settings pages.
- Disabled the "Stop Queue" button while the queue is stopping (displaying "Stopping…") to prevent repeated clicks.
- Updated Baidu and Quark download share links.

## v0.1.27 (2026-12-08)
- Fixed queues hanging on game launchers (such as OK-NTE's `NTEGame.exe` and its web helpers) when the parent-child process chain breaks or the game runs outside the JobObject (#16).
- Omitted `--headless` for `ok-script` queue runs inside the Child Session so `ok-nte` / `ok-ww` do not freeze before `LauncherTask` starts when no game window exists yet (#21).
- Added a CLI `schtasks` retry and a temporary one-shot LocalSystem Windows Service fallback when launching `ChildAgent` fails with Task Scheduler XML errors (#19).
- Enabled Child Session support for AALC with automatic Steam handoff: checks for active Steam games, gracefully shuts down main-desktop Steam (`steam.exe -shutdown`) without force-killing, closes child-session Steam after the run, and silently restores main-desktop Steam (`steam.exe -silent`) if it was previously running (#13).

## v0.1.26 (2026-12-07)
- Added custom scripts: add your own `.exe`, `.bat`, `.cmd`, `.ps1`, or `.py` script as a project and run it in the queue.
- Fixed PyAppify incremental updates failing when an incomplete `repo` directory or stray file already exists.
- Ignored IME background helper processes (such as `SogouCloud.exe`) when waiting for script processes to exit, preventing runs from hanging after the script closes.
- When you cancel the Windows Child Session login prompt during a queue run, remaining Child Session items are now skipped without re-prompting.
- Kept the Child Session desktop awake while scripts run inside `ChildAgent` to avoid idle screen-lock `Access Denied` errors on window activation and input simulation.

## v0.1.25 (2026-12-07)
- MAA can now run on the Arknights PC client, in a Child Session or on the main desktop (tick it under the project's run targets). OK-Manager finds Arknights.exe installed by the Hypergryph Launcher and fills it into MAA's startup settings so MAA opens the game; emulator runs are unchanged.
- When a run cannot sign in to the Child Session because the Windows account has no password, OK-Manager now asks right away to allow passwordless sign-in and continues the run, instead of failing with a warning.
- Added a "View Child Session" button to the run queue bar while the Child Session is connected.
- Run Report and Uninstall are now shown directly on the project card instead of in a "⋯" menu.

## v0.1.24 (2026-12-07)
- Added MaaEnd (Arknights: Endfield, with MirrorChyan and GitHub sources) and Whimbox (Infinity Nikki). GitHub update checks now look back through recent releases when the latest release does not contain a matching package.
- Added an option on the Emulators tab to automatically hide MuMu Player 12 windows in the background after OK-Manager launches them.
- Toggling unexecuted tasks off or adding new tasks while the queue is running now takes effect immediately.
- Fixed update checks falsely offering a downgrade when the installed version is newer than the latest release, and enabled MirrorChyan incremental updates for locally imported projects.
- Renamed the project card's "Run now" button to "Open" with a clearer tooltip ("Open {app} only, without running tasks"), and capped the game resolution selector so it does not exceed the Child Session's resolution.

## v0.1.23 (2026-12-07)
- Added AALC (AhabAssistantLimbusCompany, Limbus Company). The queue starts the tasks selected in AALC, then closes the game and AALC when done.
- Added BAAH (Blue Archive Auto Helper). The queue runs every task of the most recently saved BAAH config and ends the run when it finishes.
- Added the `environmentVariables` manifest field: environment variables set for the project's program.
- Redesigned the project page: Start Queue is on the right of the queue panel; each card shows Run now, a new GitHub button and "⋯" next to its queue switch, and its queue options only while the project is in the queue.
- The window and the project page open faster: release builds are now precompiled (ReadyToRun), and the project list fades in once loaded.
- Updating a project from MirrorChyan now downloads an incremental package when one is available, instead of the full package every time.
- Fixed updates failing with "Access to the path is denied" on hidden, system or read-only files (such as ALAS's `toolkit\Git\dev\fd`).
- The install progress window no longer blocks the main window, so it can be moved or minimized during a long download.
- The Child Session is no longer blocked on Windows Home editions.
- When the Windows account has no password and Windows blocks blank-password sign-ins, Connect offers to allow them (with a warning) and shows a button to turn this back off.
- Fixed the queue waiting forever after a script closed its game but left the game launcher running (OK-NTE), or left an adb server running (ALAS).
- Run reports capture only the game window. Scripts in the Child Session start once its desktop is ready.
- Fixed garbled logs for ALAS and ZenlessZoneZero-OneDragon.
- Child Session error 516 now explains that the Remote Desktop service could not be reached, and names a replaced Remote Desktop service DLL (such as RDP Wrapper).
- OK-WW installed with pyappify no longer fails every update check when git is not installed.

## v0.1.22 (2026-12-06)
- Added a Scheduling tab: run the queue every day at a set time, and wake the PC from sleep or hibernation shortly before it (the page checks Windows' "Allow wake timers" setting and can turn it on).
- After the queue finishes, the PC can sleep, hibernate or shut down after a countdown you can cancel; this can be limited to automatic runs. The old "Shutdown PC after all tasks done" setting carries over as Shut down.
- The PC is kept awake while the queue runs.
- Start with Windows and the queue's auto-run options moved to the Scheduling tab.
- The project page now puts the queue first: a large Start Queue button at the top. Starting a single project is now a smaller "Run now" button, and Run report and Uninstall moved to the "⋯" menu.

## v0.1.21 (2026-12-06)
- Added a Notifications tab: after a queue run (and optionally a single-project run), OK-Manager sends a summary to Windows notifications, email (SMTP, with QQ and 163 presets), Server酱, PushPlus, WeCom, DingTalk, Feishu, Bark, Discord or a custom webhook. You can limit it to runs with problems or failures, and test each channel.
- Email and Discord also attach each project's run report as an HTML file with its screenshots.

## v0.1.20 (2026-12-06)
- Added ALAS (AzurLaneAutoScript, Azur Lane). The queue runs every due task and ends the run once the scheduler goes idle.
- Fixed MAA still showing an update after it updated itself in its own app: the installed version is now read from MAA's files.
- Child Session sign-in now stops with a clear message when the Windows account has no password and Windows blocks blank-password logons; when allowed, a blank password is passed through.

## v0.1.19 (2026-12-06)
- Added M9A (Reverse: 1999). The queue runs the current instance's tasks with `--autostart --quit-after-run` and exits when done.
- Added NIKKEAutoScript (NKAS, GODDESS OF VICTORY: NIKKE). The queue runs every due task and ends the run once the scheduler goes idle.
- Added the `queueCompletionPattern` manifest field: on a queue run, an output line matching it stops the program and counts the run as successful.
- Updated the Baidu Netdisk and Quark Netdisk links for the projects and for the OK-Manager installer.

## v0.1.18 (2026-12-05)
- Added a restart confirmation dialog after Child Session One-Click Repair succeeds, allowing users to restart Windows immediately.
- Prompt to run One-Click Repair automatically on the first Child Session failure when environment repair is needed, and clarified repair hints to explicitly point to "Child Session -> One-Click Repair".
- Added an "Export Logs" button on the Logs tab that packages the latest day's logs and run reports into a `.7z` archive (kept within 20 MB by trimming older reports first), exports it to the user's Downloads folder (or system temp folder if unavailable), and opens it in File Explorer.

## v0.1.17 (2026-12-05)
- Added China download links (MirrorChyan, Baidu Netdisk, Quark Netdisk) to the README and to the Chinese part of the GitHub release notes.

## v0.1.16 (2026-12-05)
- Fixed Child Session RDP `COMException` ("Unexpected HRESULT has been returned from a call to a COM component") when reconnecting over an already-connected or mid-handshake ActiveX control.
- Replaced RDP username pre-fill with a native Windows Security credential prompt (`CredUIPromptForWindowsCredentialsW`) that locks the username to the current account, clearly specifies Microsoft account vs. local/work password (including Windows Hello guidance), never times out while waiting for login, and saves credentials to Windows Credential Manager after a successful connection.

## v0.1.15 (2026-12-04)
- Pre-fill the current Windows user name (including Microsoft Account `MicrosoftAccount\<email>`, Entra ID `AzureAD\<UPN>`, and local/domain accounts) when connecting to a Child Session without saved credentials, so the Windows Security dialog only asks for the password.

## v0.1.14 (2026-12-03)
- The Child Session page now shows whether the Remote Desktop hardware GPU policy (`bEnumerateHWBeforeSW`) is enabled, and the one-click repair turns it on. A restart is recommended afterwards.

## v0.1.13 (2026-12-03)
- Auto-detect ok-script projects installed via the pyappify installer (supporting both `.exe` setup versions such as `ok-ww.exe` and `.cmd` portable versions, nested pyappify shortcuts, and Windows Uninstall registry entries).
- Launch pyappify-installed ok-script projects directly with their bundled Python and main script instead of going through the wrapper `.exe`/`.cmd` launcher (with automatic fallback if bundled Python is not present).
- Updated `ok-nte` queue arguments to `-t DailyRoutineTask -e --auto-start true`.

## v0.1.12 (2026-12-03)
- Startup apps are now kept from starting in the child session for up to 3 minutes while it logs on, including Startup folder items that could raise UAC prompts there. Original settings are restored afterwards, also after a crash.
- Added a "Don't start in child session" list in Settings: selected logon tasks of your account (such as Clash Verge) are disabled temporarily while connecting, so they no longer pop up on the main desktop.
- Fixed the child session agent sometimes running as SYSTEM instead of the current user. The log now shows the agent's account and warns when it is not your account or lacks administrator rights.
- Child Session now checks whether the Windows version supports it and prompts to upgrade when it does not.
- "Check All Updates" changes to a highlighted "Update All (N)" button when updates are found.
- Redesigned the queue toggle as a switch, restyled the confirmation dialogs, and added a "Don't ask again" option to the close prompt.

## v0.1.11 (2026-12-03)
- Added a "Download from Netdisk" option (Baidu & Quark Netdisk links) in the Choose Source dialog, and sized the dialog to fit all options without a scrollbar.
- Implemented online updates for "Use Existing Local Install" projects (incremental git updates for ok-script pyappify apps, and MirrorChyan/GitHub updates for other projects).
- Added missing MirrorChyan download sources for OK-GF2, OK-KES, and OK-Onmyoji.
- Clicking the window close button now prompts whether to minimize to the system tray or exit (default: exit), and asks for confirmation to stop running tasks before exiting.

## v0.1.10 (2026-12-03)
- Added ZenlessZoneZero-OneDragon (`zzz-od`) support with dual-launcher fallback.
- Added Start with Windows setting (enabled by default; never auto-starts inside a Windows Child Session).
- Added a system tray icon with quick Show Window, Start/Stop Queue, and Exit actions (closing the window minimizes to the tray).
- Added a queue auto-run schedule dropdown (Never, Immediately after app starts, 15 minutes after app starts, 1 hour after app starts, or after 15 minutes computer is idle), running at most once per day respecting the Daily Reset Hour.
- Added a "Shutdown PC after all tasks done" checkbox to the run queue (default off).

## v0.1.8 (2026-12-02)
- Added English, Simplified Chinese and Traditional Chinese interface languages, switchable in Settings. The Chinese app name is now OK脚本管家.
- New OK tiger icon for the app, its windows and the installer.
- Added search to the Add Project dialog.
- MirrorChyan CDKs are now validated before they are saved, with a clear error message when a CDK is invalid.
- Auto-discovery now also recognizes desktop/Start Menu shortcuts that point to a git source checkout.
- Rewrote the README as a user guide; developer documentation moved to docs/DEVELOPMENT.md.

## v0.1.7 (2026-12-02)
- Added support for all game automation projects from ok-script.com (OK-NTE, OK-EndField, OK-GF2, OK-AP, OK-BD2, OK-KES, OK-Star-Resonance, OK-Onmyoji, OK-DNA) with project icons, MirrorChyan/GitHub sources, and ok-script task integration.
- Added Emulator tab and MAA / MaaFramework run adapters for sequential multi-target execution across desktop sessions and Android emulator instances.
- Added async startup loading, desktop/Start Menu shortcut discovery, and game-aware project prioritization in the Add Project picker.
- Added day-grouped Reports tab with 7-day run history and automatic daily status refresh on project cards.
- Improved queue execution: prioritizes child-session reuse, skips projects already completed today when starting the queue, and refines status indicators.
- Improved UI polish: elevated modal dialog border/shadow contrast and added right padding so scrollbars no longer overlap project card borders.

## v0.1.6 (2026-12-01)
- OK-Manager self-update now checks and downloads from MirrorChyan first when a CDK is configured, falling back to GitHub Releases on error or when a full package is needed.

## v0.1.5 (2026-12-01)
- Added March7thAssistant and BetterGI support (MirrorChyan and GitHub sources, including Windows child-session execution and wrapped Kachina installer packages).
- Added run reports (retained for up to 7 days), per-card queue task selection (including console-mode ok-script tasks), and drag-to-reorder project cards.
- Simplified project cards with MirrorChyan icons, removed the separate git sync-dependencies button, and stopped waiting on the game when a script leaves it running.
- Added MirrorChyan release distribution and release-note sync to CI.

## v0.1.4 (2026-11-28)
- The window title shows the running version.
- After an update, the first start says "OK-Manager updated from vX to vY" in the status bar and the log.

## v0.1.3 (2026-11-28)
- In-app updates download only the files changed since the previous release: about 0.3 MB instead of about 60 MB. Unchanged files such as the .NET runtime are no longer downloaded again; when versions were skipped and local files differ, the full package is used instead.
- Release packages are 7z: `-update.7z` (update) and `-full.7z` (the whole app, also usable as a portable copy). v0.1.2 and earlier cannot read the new format; upgrade once with the installer.

## v0.1.2 (2026-11-28)
- The sidebar shows the running version under the title.

## v0.1.1 (2026-11-28)
- First release: install, update and run automation projects (OK-WW, MAA) on the main desktop or in a Windows child session.
- Full installer (`OK-Manager-vX.Y.Z-setup.exe`) and an update-only package (`OK-Manager-vX.Y.Z-update.zip`).
- In-app update: Settings → "Check for updates" downloads the update package, applies it and restarts OK-Manager.
