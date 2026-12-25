# Child Session

A child session is a separate desktop on the same PC. Scripts and games run there while you keep using your own desktop, without fighting over the mouse or windows.

It is a second Remote Desktop session on this PC, signed in with your current Windows account. So Windows must support Remote Desktop, and the first connection asks for your account password.

## Requirements

| Windows (64-bit) | Child session |
|---|---|
| Windows 10 / 11 Pro, Enterprise or Education | Supported. Windows 11 Pro with the latest updates is recommended |
| Windows 10 / 11 Home | Cannot host Remote Desktop, but the local child session usually still works. If connecting fails, upgrade to Pro |

## Which projects can run in a child session

Every project except M9A, MaaFgo, MRA, NKAS, ALAS and BAAH.

- For MAA, MAA_Punish and Maa_bbb, the child session runs their PC clients.
- When MAA runs the Arknights PC client, OK-Manager finds Arknights.exe installed by the Hypergryph Launcher and fills it into MAA's startup settings, so MAA opens the game. If it is not found, select it in MAA.
- Projects that cannot use the child session run on the main desktop or an emulator; see [run targets](queue.md#run-targets).

## First connection

1. Open the "Child Session" page and click "Check Environment".
2. If the environment is not ready, click "One-Click Repair" and restart the PC when asked.
3. Once it passes, click "Connect" and enter your password in the Windows credentials window (see the next section).
4. Set the project's run target to "Child Session" on its card. It then runs in the child session, on its own or in the queue.

## Signing in to the child session

The first time you connect, Windows shows a credentials window with your user name already filled in: enter your password. Tick "Remember my credentials" to save the password in Windows Credential Manager, so later connections sign in on their own.

> **Note**: enter your **account password**, not your Windows Hello PIN, fingerprint, or face.

| Account type | What to enter |
|---|---|
| Local account | The password you use to sign in to Windows |
| Microsoft account (you sign in to Windows with an email address) | Your Microsoft account password, the one you use on outlook.com and other Microsoft sites |
| Work or school account | That account's password |

### Local account without a password

Windows does not let an account without a password sign in over Remote Desktop, and OK-Manager asks what to do:

- **Recommended**: set a password in "Windows Settings → Accounts → Sign-in options → Password", then connect again.
- **Or**: click "Allow and Connect" to have OK-Manager turn off the Windows policy "Accounts: Limit local account use of blank passwords to console logon only". This lowers security: other devices on your network may be able to sign in to the account without a password. You can turn it back on with "Block Passwordless Remote Sign-In Again" on the "Child Session" page.

### Microsoft account that only signs in with a PIN

If the password keeps being rejected:

1. Open "Windows Settings → Accounts → Sign-in options" and turn off "For improved security, only allow Windows Hello sign-in for Microsoft accounts on this device".
2. Sign out. On the lock screen, click "Sign-in options", choose the password, and sign in once with your Microsoft account password.
3. Go back to OK-Manager and connect the child session again.

If you made your Microsoft account passwordless (removed its password on the Microsoft account website), add a password back first, or use a local account instead.

### Changed your password

OK-Manager clears a saved password that stops working and asks again on the next connection. If it still keeps failing with the old password, open "Control Panel → Credential Manager → Windows Credentials", remove `ok-script/child-session/localhost` and `TERMSRV/localhost` (if present), and connect again.

## Automatic cleanup

At startup and before a new connection, OK-Manager signs out disconnected child sessions. For an incomplete sign-in, it requires both a record from the current Windows boot and confirmation from Windows that this is the current child session. It leaves the main desktop, live sessions and unrelated Remote Desktop connections alone.

Signing out closes apps in that session. OK-Manager waits up to eight seconds for Windows to confirm removal. If a stuck child session still blocks a new connection, save your work and restart Windows.

## Viewing and controlling the child session

| Control | What it does |
|---|---|
| Show Preview | Shows the child session's picture on the "Child Session" page |
| Game mouse | Click it in the preview's title bar so mouse movement goes into the child session and turns the game camera; hold Alt to release the mouse |
| Full Screen | To play yourself, click "Full Screen" |
| Direct view | If the preview freezes, turn it off in the "Child Session" page's settings to use the Remote Desktop picture |

The preview only changes what you see; it does not affect the scripts.

## Performance and GPU

- In "Settings → Game GPU", pick the dedicated GPU for every supported game at once; it applies on the main desktop and in the child session.
- Lower the frame rate on the "Child Session" page to use less GPU and CPU.

## Troubleshooting

See the [Child session](faq.md#child-session) part of the FAQ: failing to connect or going black, not wanting the child session or conflicts with other software, a frozen preview, the game mouse, and slow games or the integrated GPU.
