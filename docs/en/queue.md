# Queue and Run Targets

## Run queue

Click "Start Queue" to run the queued projects in card order. Selections persist by default. You can rerun the queue the same day. The Task plans page can optionally remove projects after all targets succeed. Failed, cancelled and unreached projects remain selected.

- **Open UI** opens the app for setup. Custom scripts show **Launch**. Both use the child session when selected and the main desktop otherwise. Hover over the button to check where the app will open.
- **Run task** runs the selected task on the chosen desktop, child session or emulator. Multiple targets run in the order shown. Manual runs leave today's queue progress unchanged.
- **In queue** decides what Start Queue and the daily run include. Advanced plans keep their own project selections. With the switch off, you can still choose tasks and targets. Changes save automatically.
- Queued projects always stay at the top of the list; drag cards to reorder them within their group.

### Rerun or filter the manual queue

Choose one PowerShell command in the installation directory. Filters apply only to that request.

```powershell
.\ScriptManager.App.exe --run-queue
.\ScriptManager.App.exe --run-queue --skip-if-ran 2
.\ScriptManager.App.exe --run-queue --skip-if-done
```

- Reruns are allowed by default. Counts are separate for each project, task, target, account and logical day. The local `ResetHour` in `custom/claim-profiles/<project-id>.json` can override the global reset hour. Both use PC local time.
- `--skip-if-ran N` skips at N attempts, where N is a positive integer. Run task and queue runs count once per attempt and target, including failures and cancellations after dispatch. Opening the UI, preflight failures and skipped targets do not count. Cleaning reports preserves today's counts.
- `--skip-if-done` rechecks account identity, daily task, post-claim game screenshot and replay from the same run. Missing evidence, crossing a reset, an exit code of zero, cached success or cleaned reports cannot prove a claim. Combining both filters skips on either condition. Use only `--skip-if-done` when verified claims are required.
- A binding selects the intended account. Neither filter uses unknown identities, unseparated account rotations or legacy history without a verifiable scope to skip. The plan page's project-success filter remains independent.

Check `AttemptId`, `TargetKey`, `AccountKey`, `GameDay` and `RunCount` in `Items` under `logs/reports/history.json`. Process status is separate from the verification snapshot in `Completed`, `ScreenshotMatched` and `ClaimReason`. Next to the HTML file in `ReportPath`, review `evidence.json`, `replay.html` and `frames/<PostClaimFile>`. A skip appears in the queue log without creating a run report.

`StartedAt` includes launcher checks and updates. `AssistantStartedAt` is the helper's actual start time. For a 05:00 reset, an update beginning at 04:59 and a helper starting at 05:01 count on the new day. If the helper runs across a reset, the attempt stays on its start day and cannot certify a claim. New runs without a valid start receipt do not increase the count.

The manager saves progress in the background after each target. If the app exits mid-run, reopen Run Reports to see the last saved targets. `IsIncomplete=true` means the final outcome is unknown. Later writes update the same entry `Id`, so attempts are counted only once.

Invalid filters return `2`. When a manager is already open, `0` acknowledges delivery only. A busy or empty queue cannot start another run. Queue commands leave the existing manager window in the background. On `1`, check the running version and logs for a missing or incompatible acknowledgement. A fresh launch stays open. Exit codes never confirm a reward. Always invoke a version that supports these options, as older executables may ignore unknown arguments.

### Run selected projects once

Verify that both the installed program and any running instance support the command, especially after an update. List only the projects to run this time. Quote the comma-separated IDs. Never combine this with `--run-queue` because older versions can interpret that argument as a full queue request.

```powershell
.\ScriptManager.App.exe --run-projects "okww,ok-nte" --skip-if-done
```

Projects run one at a time in the order given, including cards outside the queue. Each needs a saved task, an official launcher, the main desktop as its sole target and a matching local daily task with one enabled account. An empty task string selects the configured default workflow. March 7th requires the current account. An empty list, an unknown or repeated ID, or a project that was never added or has been removed invalidates the entire request. A busy manager or unavailable history required by a filter also prevents dispatch.

For an added project with no loaded card or multiple cards for its ID, the manager records the failure at that step without counting an attempt, then continues. Correct the manifest or duplicate and retry that ID alone. A binding or project failure also affects only its own step. Stop Queue cancels the remaining steps.

Manual reports and attempt counts are retained. Membership, card order, plans and queue progress stay unchanged. No post-queue power action or automatic exit applies. Independent schedules remain in effect. The filters above work the same way. Omit projects already claimed manually if their evidence is outside the manager. Check the original logs and reports when delivery is uncertain. An acknowledgement alone cannot establish execution or a reward.

### MaaNikki (Infinity Nikki)

Open MaaNikki and save your PC game window and task settings first. The main desktop is the default. You can also select a child session. The queue starts the selected MXU instance and exits after its tasks finish. To open the UI for configuration only, disable automatic execution on launch in MaaNikki. Existing custom projects still work. Avoid queuing both entries. OK-Manager reads MaaNikki.exe output as UTF-8 when the encoding field is blank.

Enable **Update before run** on the built-in MaaNikki card for update checks before tasks. You can link an existing installation to the built-in project. Custom scripts do not receive automatic updates. If Windows prompts for elevation when launching the script, run OK-Manager as administrator to capture script output on the main desktop.

### March 7th Assistant

This fork's [official launcher mode (Chinese)](../official-launcher.md) supports only the single account currently signed in on the local PC client. Choose the currently logged-in account. Explicit account selection, rotation and other options that pass `--account` are unsupported in this mode. The following describes the upstream task and account settings.

Use **Open UI** to complete first-run setup. Open the task dropdown on the project card to load the tasks supported by your installed version and connection mode through the [March 7th Assistant CLI](https://github.com/moesnow/March7thAssistant/blob/main/assets/docs/Agent.md). Choose the default full run or an individual task such as Daily Training. Manual and queued runs share your selection.

Choose **Full run** and set **Account** to **Rotate all accounts** for the equivalent of `main --account all`. Manual and queued runs share the account selection.

- **Automatic (M7A settings)** keeps the existing behavior. OK-Manager adds `--account all` when it detects rotation in the configuration for a supported task.
- **Current login** uses the account logged into the game and omits `--account`, even when rotation is configured.
- **Rotate all accounts** runs only accounts marked for rotation in March 7th Assistant. You can also choose a specific account, including one outside the rotation.

To rotate or select accounts, choose the local client, add accounts and enable rotation in March 7th Assistant. Opening the account list refreshes it using `m7a.exe --status`. OK-Manager checks explicit account selections again before launch. If the account is missing, the task is incompatible or account status is unavailable, it reports the problem and skips that project.

If a selected task becomes unavailable, OK-Manager keeps your selection and asks you to choose again. If the list fails to load, check for `m7a.exe` in the installation folder, update March 7th Assistant if needed and reopen the dropdown.

### Run targets

| Run target | What it means |
|---|---|
| Main Desktop | Runs on your current desktop, as if you started it yourself; it uses the mouse and screen |
| Child Session | Runs on a separate desktop on the same PC, so you can keep using yours; see [Child Session](child-session.md) |
| Emulator | Runs on a MuMu Player or LDPlayer instance; MAA can run on several ticked instances in turn; see [Android emulators](#android-emulators) |

### Run timeout

When automatic updates before a queue run are enabled, the version check and the wait for download response headers each get two minutes. The manager requests cancellation if either times out or a download stalls for two minutes. Large downloads can continue while data keeps arriving. If the check fails, the manager ignores earlier update offers. Once cleanup finishes, installed projects can run their current version. Stopping the queue still cancels the run.

Click the down arrow beside **Run task** and choose a timeout on the left (1 hour by default, from 15 minutes up to 12 hours or no timeout). On timeout the project's process tree is terminated, the project is marked failed and skipped, and the queue moves on, so one stuck project cannot block the rest.

## Task plans

Select **Run task plans** and choose a **Daily start time**. At that time OK-Manager runs the project queue as it is then: its projects, order, tasks and parallel settings. After changing the queue there is nothing to update here.

**Catch up missed times** is on by default. If OK-Manager was closed or the PC was off or asleep at the start time, the queue runs once, as it is then, when OK-Manager opens or the PC resumes. The limit is 12 hours by default and can be set from 1 to 24 hours. A time that arrives while a queue or standalone run is busy is skipped and not caught up later.

### Advanced mode

Turn on **Advanced mode** for several plans, several times or steps. It is off by default for everyone, including users who already had several plans before the update. It stays on only after you turn it on yourself.

- The switch decides what runs: only the current queue when off, only the advanced plans when on. The inactive side never runs or wakes the PC.
- Both sets of settings are kept when you switch or restart. Times that already passed do not start or catch up because of a switch.
- On the first start after the update, a single earlier start time is kept. It is paused if the queue is empty or holds projects or tasks the plan did not have. Check the queue, then click **Enable**. If there were several different times, choose one yourself or turn on advanced mode to keep using the plans.
- v0.1.66 and older do not know the switch. They run the saved plans as before and discard the switch and the daily start time.

The rest of this section applies to advanced mode.

Use **Run plan** in the queue bar even when the manual queue is empty. Select a sequence to start it now. For a timeline, choose a single time or run all enabled times in order, starting each row as soon as the previous one finishes. Manual runs ignore automatic scheduling switches and daily limits and leave the schedule unchanged.

Select **Run task plans**, then **New plan**. Name and enable each plan separately. Use **Choose tasks** on a row to select projects. For each project, choose a specific task or follow the project card. The target below it follows the card by default. You can instead pick Main Desktop, Child Session or one emulator instance for this entry only, without changing the card or other plans. The same project can use different targets in different steps or times. To run several emulator instances in order, follow the card. If the chosen target is unavailable, the project fails instead of running elsewhere. Plans are saved separately from the manual queue.

- **Timeline** starts each row at the specified minute without waiting for earlier rows. For example, run OK-WW at 09:00, OK-AP and OK-NTE together at 11:00, and MAA and ALAS together at both 12:00 and 18:00.
- **Sequence** starts the entire flow at each enabled time or with **Run now**. Reorder steps with the arrows. All tasks in a step run together. The next step waits for all of them to finish. Stopping the queue cancels subsequent steps.

Switch on each new time after configuring it. A busy manual queue or standalone run skips the slot permanently. While the manager is only checking for updates, it polls every 15 seconds during the minute it detects a due slot. If the final check is still busy, the slot is skipped. A failed project does not prevent later steps from running.

**Catch up missed times**, right below the times, is on by default and applies to all plans. If OK-Manager was closed or the PC was off or asleep at a planned time, the run starts when OK-Manager opens or the PC resumes. The limit is 12 hours by default and can be set from 1 to 24 hours. It can reach past midnight, and older misses are skipped. Each plan catches up only its latest missed time, and only once. A time that was just created, enabled or moved into the past does not start at once. Changing the catch-up settings does not start older missed times either.

The schedule log retains the original time for each plan. A caught-up run counts for the game day when the assistant actually starts. Plans that run once per day skip projects that already succeeded today or on the day the run was planned for. The power action still follows a caught-up run if no later time is active that day. It does not follow a run caught up from the previous day.

Plans can overlap. Tasks sharing a project or emulator instance run one at a time. Official launcher tasks in the same Windows session also run one at a time. Put other scripts that need exclusive desktop input in separate steps. Automatic runs record Child Session logon or environment errors. Connect manually to review repair prompts.

Choose to run every time or skip projects that already succeeded on all targets in a queue since the daily reset. The local project profile's `ResetHour` takes precedence over the global reset hour. It only determines which day a run belongs to. For a game that resets at 05:00, enable a slot at or after 05:00 to run after the reset. Queue success and reward verification are tracked separately. Manual starts ignore the daily limit. Existing groups migrate to sequences.

All targets must succeed in the same attempt. For example, if one of two emulators fails at 08:00 and both succeed on retry at 12:00, the 18:00 slot skips the project. Partial successes from different attempts do not add up. The attempt start time determines the day. Restarting the manager or clearing reports preserves daily completion.

Windows startup, wake timers and power actions are on the same page and apply to both modes. Windows wake timers can wake a sleeping or hibernating computer. Scheduled startup requires an enabled, unfired slot within the configured lead time, current minute or catch-up window. Exiting after a run on the previous game day leaves the next morning's schedule active. Scheduled power actions wait for the last active time of the day and all running tasks to finish.

### Parallel execution

In **Task plans**, turn on **Queue parallelism**. Select two or three environments. This applies to the project queue, including its daily run, and not to advanced plans. Each environment runs one project at a time in card order. All emulator instances share one queue.

For example, set ALAS to an emulator and OK-WW and OK-AP to the child session. Select **Emulators** and **Child Session**. OK-Manager connects the child session first, then runs OK-WW followed by OK-AP while ALAS runs. If ALAS starts the emulator itself and its target is Main Desktop, select **Main Desktop** instead of **Emulators**.

A project with multiple targets reserves all its environments and runs its targets in the configured order. Projects with any unchecked environment run sequentially after the parallel projects finish. Queue result notifications and power actions wait for all projects to finish.

## Tray and startup

- **Tray icon**: closing the window minimizes the app to the tray, where you can show the window, start or stop the queue, or exit.
- **Start with Windows**: on by default; turn it off in "Settings".

## Android emulators

The "Emulators" page detects MuMu Player and LDPlayer instances. Click "Scan & Refresh" after adding one. MAA can run on several instances in turn.

**BAAH** — Open the GUI and save an Android configuration. Put BAAH immediately after MAA and select the same emulator instance on both cards. OK-Manager keeps it running, waits for ADB, then runs the most recently saved configuration. It restores BAAH’s connection and emulator settings afterward and only closes instances it started. Choose **Main Desktop** for Steam or to use BAAH’s own connection settings.

**M9A (MFAAvalonia)** — Open the GUI and save one profile per emulator with its ADB serial and tasks. When OK-Manager starts the emulator, set M9A’s pre-launch action to **None**. For multiple emulators, leave the queue profile at its default. Each target needs one matching profile. If several profiles share one address, select a specific profile by name. A missing or ambiguous match stops that target. Select **Main Desktop** instead to let M9A choose its own device.

## Run reports

Each run can produce a report with screenshots that marks frozen screens, stalled logs, and errors. Reports keeps 7 days of history by default. Settings can extend this to 90 days. Each project keeps up to 20 reports with screenshots.

After running tasks finish, use “Clean up reports” to remove all reports or those older than 3 days, 7 days or one calendar month. Confirmation permanently removes matching history and screenshots. Completed scheduled tasks still count for the day.
