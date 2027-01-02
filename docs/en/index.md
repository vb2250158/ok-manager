# OK-Manager

Keep your daily game scripts in one place: install with one click, update automatically, and run them in a queue.

See the [prompt index](../prompts/ok-manager-operator.md) for this fork’s workflow and [build instructions](https://github.com/vb2250158/ok-manager/blob/main/AGENTS.md) for its local features. Both are in Chinese.

[**Download the upstream release**](https://github.com/ok-oldking/ok-manager/releases/latest) · [Upstream changelog](https://github.com/ok-oldking/ok-manager/blob/main/CHANGELOG.md) · [Community](https://ok-script.com/community/?project=ok-manager)

## What it does

- **One place for every script**: choose a game in the app to install, update, and start its script.
- **Dailies in one click**: put several games in the queue and click "Start Queue". Selections persist by default for same-day reruns. Task plans can run once per day on success or at every enabled time.
- **Keeps your desktop free**: supported projects can run in a Windows child session, a separate desktop on the same PC, while you keep working.
- **Android emulators**: MuMu Player and LDPlayer are detected automatically, and MAA can run on several emulator instances in turn, or on the Arknights PC client.
- **Run reports**: each run can produce a report with screenshots that marks frozen screens, stalled logs, and errors.

## Supported games

| Game | Project | Game | Project |
|---|---|---|---|
| Wuthering Waves | [OK-WW](https://github.com/ok-oldking/ok-wuthering-waves) | Genshin Impact | [BetterGI](https://github.com/babalae/better-genshin-impact) |
| Honkai: Star Rail | [March7thAssistant](https://github.com/moesnow/March7thAssistant) | Zenless Zone Zero | [ZenlessZoneZero-OneDragon](https://github.com/OneDragon-Anything/ZenlessZoneZero-OneDragon) |
| Arknights | [MAA](https://github.com/MaaAssistantArknights/MaaAssistantArknights) | Reverse: 1999 | [M9A](https://github.com/MAA1999/M9A) |
| GODDESS OF VICTORY: NIKKE | [NKAS](https://github.com/megumiss/NIKKEAutoScript) | Limbus Company | [AALC](https://github.com/KIYI671/AhabAssistantLimbusCompany) |
| Blue Archive | [BAAH](https://github.com/sanmusen214/BAAH) | Azur Lane | [ALAS](https://github.com/LmeSzinc/AzurLaneAutoScript) |
| Arknights: Endfield | [OK-EndField](https://github.com/AliceJump/ok-end-field) | Arknights: Endfield | [MaaEnd](https://maaend.com/) |
| Neverness to Everness | [OK-NTE](https://github.com/BnanZ0/ok-nte) | Duet Night Abyss | [OK-DNA](https://github.com/BnanZ0/ok-duet-night-abyss) |
| Girls' Frontline 2: Exilium | [OK-GF2](https://github.com/ok-oldking/ok-gf2) | Azur Promilia | [OK-AP](https://github.com/longer-sausage/ok-ap) |
| Azur Lane | [AzurPilot](https://github.com/wess09/AzurPilot) | Infinity Nikki | [MaaNikki](https://maanikki.cn/) |
| BrownDust II | [OK-BD2](https://github.com/GodRaymond233/ok-bd2) | Chaos Zero Nightmare | [OK-KES](https://github.com/baoxin1100/ok-kes) |
| Star Resonance | [OK-Star-Resonance](https://github.com/Sanheiii/ok-star-resonance) | Onmyoji | [OK-Onmyoji](https://github.com/YunLiuZ/ok-Onmyoji) |
| Infinity Nikki | [Whimbox](https://nikkigallery.vip/whimbox/) | Punishing: Gray Raven | [MAA_Punish](https://github.com/overflow65537/MAA_Punish) |
| Petit Planet | [MaaPetit](https://github.com/architect9331/MaaPetit) | Fate/Grand Order | [MaaFgo](https://github.com/xlxyvergil/MaaFgo) |
| Honkai Impact 3rd | [Maa_bbb](https://github.com/miaojiuqing/Maa_bbb) | Warship Girls R | [MRA](https://github.com/Saratoga-Official/MRA) |
| Naruto Mobile | [MaaAutoNaruto](https://github.com/duorua/narutomobile) | Silver Palace | [ok-sp (Els00Qan)](https://github.com/Els00Qan/ok-sp) |
| Silver Palace | [ok-sp (Xicheng-Z)](https://github.com/Xicheng-Z/ok-sp) | Silver Palace | [ok-spa (yiboTvT)](https://github.com/yiboTvT/ok-spa) |
| Silver Palace | [MaaSP](https://maasp.arsvine.com/) | Heaven Burns Red | [OK-HBR](https://github.com/HSLix/ok-hbr) |
| Any game | [Custom script](getting-started.md#add-a-custom-script) | | |

Every project except M9A, MaaFgo, MRA, MaaAutoNaruto, NKAS, ALAS, AzurPilot and BAAH can run in a [child session](child-session.md); for MAA, MAA_Punish and Maa_bbb, that means their PC clients.

Your script is not listed? [Add it as a custom script](getting-started.md#add-a-custom-script).

## Next steps

| Page | What it covers |
|---|---|
| [Download and install](getting-started.md) | Requirements, install, quick start, custom scripts |
| [Queue and run targets](queue.md) | The queue, run targets, run timeout, scheduling, emulators, run reports |
| [Child session](child-session.md) | First connection, signing in, preview and game mouse, GPU |
| [FAQ](faq.md) | Downloads and updates, a queue that does nothing or gets stuck, child session problems, reporting a problem |

## Feedback and contributing

Join the [community](https://ok-script.com/community/?project=ok-manager) or [open an issue](https://github.com/ok-oldking/ok-manager/issues) with a run report or log screenshot, after hiding personal information such as account names. Report problems with a script itself to its project under "Supported games".

To build the app or add a project, see the [developer documentation (Chinese)](https://github.com/vb2250158/ok-manager/blob/main/docs/DEVELOPMENT.md).

## Code signing policy

The following policy applies to [upstream releases](https://github.com/ok-oldking/ok-manager#code-signing-policy). Verify local builds separately.

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- Committers and reviewers: [Members](https://github.com/ok-oldking/ok-manager/graphs/contributors)
- Approvers: [ok-oldking](https://github.com/ok-oldking)

Only the OK-Manager app, child session agent, first-party libraries and installer built from this repository by GitHub Actions are eligible for signing. Release signing requires manual approval. Builds signed with the self-signed test certificate stay in Actions.

**Privacy policy:** This program does not collect or upload any personal data or usage statistics. It only connects to the network to check for and download updates of OK-Manager and the projects you choose (GitHub, MirrorChyan), and to send notifications you set up yourself, through the mail server or push service you choose (such as WeCom, DingTalk, Feishu, Discord, Bark, ServerChan or PushPlus).

## License

OK-Manager is open source under the [GNU AGPL v3.0](https://github.com/ok-oldking/ok-manager/blob/main/LICENSE).
