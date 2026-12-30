# FAQ

## Download and updates

### What if Windows 10 reports a CET error before the window opens?

If startup stops with “Your Windows doesn’t fully support CET”, install available Windows updates first. Setup selects the compatibility launcher for shortcuts when Windows lacks `QueueUserAPC2`. For a portable copy, run `ScriptManager.App.Compat.exe` in the extracted folder. It selects the matching child session agent.

The compatibility hosts opt out of CET hardware shadow stacks. After Windows updates, rerun setup to refresh the shortcuts or open the standard `ScriptManager.App.exe` directly. Leave system exploit protection settings unchanged.

### GitHub downloads are slow. What can I do?

Use [MirrorChyan](https://mirrorchyan.com/en/projects?rid=ok-manager&source=ok-manager_docs). It needs a CDK, and one CDK works for every project that supports MirrorChyan. Enter it in "Settings"; it is stored only on your PC. You do not need a CDK otherwise.

### How do I update?

| What | How |
|---|---|
| Projects | Click "Check All Updates" on the "Projects" page |
| OK-Manager itself | Click "Check for Updates" in "About", then "Update & Restart" |

The app restarts after updating, and your installed projects and settings are kept. Updating stops running projects and the queue.

### Why does it need administrator permission?

Many games and scripts run as administrator, and starting and controlling them needs the same permission.

## Queue and runs

### A queued project only opens its window and does nothing

- Start the project once on its own and finish its first-time setup in its own window, so you know it works.
- **MXU-based projects such as MaaEnd and MaaFgo**: the queue runs the instance set to run automatically at start, or the first instance if none is set. Make sure that instance has tasks ticked; you can also pick the instance for the project in the queue.
- **MAA_Punish and Maa_bbb**: turn on their "exit when tasks finish" setting, or the queue keeps waiting for them to close.

### A project is stuck and the queue does not move on

Set a run timeout in the drop-down at the bottom of the project card (1 hour by default). When it runs out, the project is stopped and marked failed, and the queue moves on. The run report shows screenshots of where it got stuck.

### What if MaaEnd starts without a window in a Child Session?

Before starting a MaaEnd task, OK-Manager waits up to 30 seconds for the child desktop's taskbar to respond. After three minutes without a main window, it stops the task and reports failure if new entries for that process in `debug/mxu-tauri.log` show an unfinished WebView startup. Otherwise the project timeout still applies. Try again after the desktop has loaded. If it recurs, keep both the manager export and the matching MaaEnd log. Check for private information before sharing.

### Why is the queue still waiting after BetterGI finishes One-Dragon?

Set the active One-Dragon profile's completion action to **Close game and software**. If OK-Manager confirms the profile leaves BetterGI open, it waits 30 seconds after the end message before stopping the remaining process tree. This can also close the game. If the profile is unclear, the queue waits for normal exit or the project timeout. Reported subtask failures and unclaimed daily rewards still count as failures.

When BetterGI explicitly retries the same task, the previous exception stays in the log but no longer determines the run result. An exception on the final attempt still counts as a failure.

### A project failed. Where do I find out why?

Open the run report from the project card, or the "Reports" page for the last 7 days. "Live Logs" shows the output of running projects.

### Why can't a game take focus on the main desktop after a scheduled wake?

OK-Manager can wake the PC. It cannot unlock Windows. If Windows is waiting for a PIN, games that need foreground input may stall. Try unlocking the desktop before the same scheduled queue starts and compare the two reports for that project. A focus error alone cannot confirm that the desktop was locked.

When Endfield or OK-AP explicitly reports that its daily task stopped with an exception, the queue records a failure even if the launcher exits with code 0. The task remains eligible for the next queue. Intermediate retries alone do not trigger this rule.

### Why did ZZZ OneDragon fail with exit code 0?

Exit code 0 means the launcher exited normally. When OneDragon reports that the overall job failed, OK-Manager waits for it to close the game and then marks the run as failed. Intermediate recognition retries alone do not trigger this rule. If the monthly reward screen blocks the run, try claiming it manually and running the project again.

### When does "completed today" reset?

At 05:00 local time by default. Change "Daily Reset Hour" in "Settings".

## Child session

For setup and signing in, see [Child Session](child-session.md).

### The child session fails to connect, or goes black and disconnects

1. On the "Child Session" page, click "Check Environment". If it is not ready, click "One-Click Repair" and restart the PC when asked.
2. If your password is rejected, see [Signing in to the child session](child-session.md#signing-in-to-the-child-session).
3. If you installed RDP Wrapper or another tool that modifies Remote Desktop (the usual sign is error 516), uninstall it, then run One-Click Repair again.
4. Home editions cannot host Remote Desktop. If connecting fails there, upgrading to Pro is recommended.
5. Open Windows' own "Remote Desktop Connection" (mstsc), connect to `127.0.0.2`, and sign in with the same account. If that also goes black or disconnects, the problem is in Windows Remote Desktop itself, and it has to be fixed before the child session can work.

### How do I keep MuMu running with UU Remote?

Sign in to the Child Session before starting MuMu. If both MuMu and the UU Remote client are running, a new Windows sign-in may close MuMu even when UU Remote startup is disabled. OK-Manager asks before a manual sign-in. Automatic queues skip that sign-in and continue other targets. An existing session can still be reused. OK-Manager leaves UU Remote running.

### I don't want to use the child session, or it conflicts with other software

Set the project's run target to "Main Desktop" on its card. It then runs on your current desktop, just as if you started it yourself. The virtual display of some remote-control apps can conflict with the child session; Main Desktop avoids that too.

### The preview freezes, but the run report shows the game running

After about five seconds without a new frame, the preview switches to the Remote Desktop picture. Direct view resumes when fresh frames arrive. If the preview keeps freezing, turn off "Direct view" in the Child Session settings. Switching the preview mode doesn't affect running scripts.

### Moving the mouse in the preview does not turn the game camera

Click "Game mouse" in the preview's title bar so mouse movement goes into the child session; hold Alt to release the mouse. To play yourself, click "Full Screen".

### Games in the child session are slow, or use the integrated GPU

In "Settings → Game GPU", pick the dedicated GPU for every supported game at once; it applies on the main desktop and in the child session. You can also lower the frame rate on the "Child Session" page to use less GPU and CPU.

## Other

### Why am I missing QQ notifications?

1. Enable the OneBot v11 HTTP server in NapCat, LLOneBot or Lagrange. Enter its full URL, for example `http://127.0.0.1:3000`, using the configured port. OK-Manager adds `/send_msg` automatically.
2. Enter the server's access token if configured. Use numeric QQ or group IDs, separated by commas. This channel does not accept QQ Open Platform app credentials or OpenIDs.
3. Select **Send Test**. If the response is unexpected, check that the port serves the HTTP API. An error for `group_id #2` refers to the second entry in the group list.

### What does uninstalling a project delete?

It permanently deletes the project's install folder, including its configuration. A local Git clone is only removed from the list; its files are kept.

### Can I change the language and theme?

Yes. "Settings" offers Simplified Chinese, Traditional Chinese, and English, plus dark and light themes.

### What should I attach when reporting a problem?

1. On the "Live Logs" page, click "Export Logs" and unzip the file locally. It may contain run history, reports and original screenshots.
2. Copy the relevant log lines and remove account details, tokens, local paths and other sensitive information. For display issues or hangs in a child session, you can also crop and redact a copy of the relevant screenshot.
3. Attach only the reviewed copies to your [issue](https://github.com/ok-oldking/ok-manager/issues). Keep the original archive, screenshots, videos and clip indexes on your computer.
