# Download and Install

## Requirements

OK-Manager needs 64-bit Windows 10 or Windows 11. We recommend **Windows 11 Pro** with the latest updates.

| Windows (64-bit) | Main desktop, emulators | Child session |
|---|---|---|
| Windows 10 / 11 Pro, Enterprise or Education | Supported | Supported |
| Windows 10 / 11 Home | Supported | Usually works; if connecting fails, upgrade to Pro |

## Install

These installers and mirrors come from upstream. To keep this fork’s features, back up your settings and follow the [source build instructions](https://github.com/vb2250158/ok-manager/blob/main/AGENTS.md) (Chinese) before replacing an existing build.

See the [Code signing policy](index.md#code-signing-policy) for signing and approval details.

1. Open the [upstream download page](https://github.com/ok-oldking/ok-manager/releases/latest) and, under Assets, download the file ending in **`-setup.exe`**.
2. Run the installer and follow the steps.
3. Start the app. Windows asks for administrator permission each time; choose "Yes".

If GitHub is slow, download from [MirrorChyan](https://mirrorchyan.com/en/projects?rid=ok-manager&source=ok-manager_docs) instead.

## Quick start

1. **Add a project**: on the "Projects" page, click "+ Add Built-in Project" and choose your game.
2. **Choose a source**: pick GitHub or MirrorChyan (some projects only offer GitHub) to download and install it. If it is already installed, choose "Use Existing Local Install".
3. Click **Open UI** to set up the app. Hover over the button to check [where it will open](queue.md#run-targets).
4. Choose a task or instance if available, select a target, then click **Run task** to test it. You can do this with **In queue** turned off.
5. Turn on **In queue** for the projects you want to automate together, then click **Start Queue**. To run it every day, set up [task plans](queue.md#task-plans).

## Add a custom script

Besides the built-in projects, you can add your own scripts to the list. They run on their own or in the queue, in a child session, and get run reports, just like built-in projects.

1. On the "Projects" page, click "+ Add Custom Script" and pick a `.exe`, `.bat`, `.cmd`, `.ps1` or `.py` file, or a shortcut to one.
2. The name, arguments and working directory are filled in for you (the working directory is the script's folder, or a shortcut's "Start in" folder). Usually you can just click "Add".
3. Optional: under "Game to track", choose an open game window or browse to the game's program. As with built-in projects, run reports then screenshot the game window, and the run does not wait for the game to close.

- A `.py` script runs with the `.venv` or `venv` in its folder (or a folder above it) when there is one, otherwise with the installed Python.
- Click the down arrow beside **Run task** and choose **Edit** to change the settings. **Remove** takes the script off the list and keeps the file.

Next, read about the [queue and run targets](queue.md) and the [child session](child-session.md).

## Update proxy

In Settings, enable Update proxy, enter an HTTP or HTTPS address and save. The default is `http://127.0.0.1:7897`, disabled until enabled. App and project update checks, downloads, Git and pip use this setting. External launchers must support proxy environment variables. Turn the switch off and save to restore normal networking.
