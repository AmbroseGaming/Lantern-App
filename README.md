<div align="center">

<img src="docs/images/lantern.png" width="96" alt="Lantern logo: a violet lantern with an amber L">

# Lantern

**Look after all the computers in your home from one Windows PC.**

Remote control, file transfer, diagnostics, game servers, updates and chat, over your own network. No cloud, no account.

[Build it](#build-from-source) · [Features](#features) · [How it works](#how-it-works) · [Get started](#get-started) · [Security](#security) · [User guide](docs/guide.md)

</div>

![Lantern Controller with the side pane, this PC at the top and three workstations below](docs/images/controller.png)

Lantern is for the person who looks after every computer in the house. Install **Controller** on your own PC and **Workstation** on the others, then pair each one by comparing six digits. After that you can reach them whenever they are on, and nobody has to approve anything at the other end.

It also signs in to Linux servers and NAS systems over SSH, with nothing to install on them. On a Linux server it can [run your game servers](#game-servers), from the first installation to updates.

> [!NOTE]
> Lantern is free for noncommercial use. It is in use on a home network, and some situations are [not confirmed yet](#status-and-limits).

## Features

| | |
| --- | --- |
| **Remote control** | Fast streaming with sound through the bundled [Sunshine](https://github.com/LizardByte/Sunshine) and [Moonlight](https://github.com/moonlight-stream/moonlight-qt), which Lantern sets up by itself. With several monitors, the picture follows your mouse from one to the next. [More](docs/guide.md#several-monitors) |
| **File transfer** | Two panes, every drive, a queue and search. Copies between PCs are compared with the original, and interrupted ones continue. You can also copy between two other systems. [More](docs/guide.md#file-transfer) |
| **Diagnostics** | Hardware, programs, processes, services, files and logs, live. Start or uninstall a program, end a process, restart a service. [More](docs/guide.md#diagnostics-and-files) |
| **Health alerts** | Tells you when a drive fills up, runs hot or reports that it may fail, and when a system stops answering. [More](docs/guide.md#health-and-alerts) |
| **Linux and NAS** | A command line, file transfer over SFTP, and storage at a glance. [More](docs/guide.md#sign-in-to-a-linux-system) |
| **Game servers** | Make, start, stop, back up and update Minecraft, FTB modpack, Satisfactory, Palworld and Valheim servers on a Linux system. [More](#game-servers) |
| **Software** | Copy an installer to several PCs, then click through it during remote control. [More](docs/guide.md#stage-for-remote-deploy) |
| **Updates** | Send a new Lantern version to your PCs from Controller. A PC goes back to its old version if the new one does not work. [More](docs/guide.md#update-the-other-pcs) |
| **Chat** | Write with whoever is at the other PC. Messages wait until it is back on. [More](docs/guide.md#chat) |
| **Activity log** | What was done, on which system and how it ended, for 30 days. [More](docs/guide.md#activity-log) |
| **Backup** | One encrypted file moves Controller to a new PC, with no need to pair again. [More](docs/guide.md#back-up-and-restore-the-controller) |

<details>
<summary><b>More pictures</b></summary>

**Health** lists what needs attention, then every system.

![The Health window with a failing drive and a drive that is almost full](docs/images/health.png)

**Diagnostics** shows a PC without opening its desktop.

![The Services page in Diagnostics](docs/images/services.png)

**Setup and chat** on the other PC.

<img src="docs/images/setup.png" width="48%" alt="Remote access setup with all five checks done"> <img src="docs/images/chat.png" width="48%" alt="A chat between Controller and a workstation">

</details>

The pictures show the real windows with sample data.

## Game servers

![The Game servers window with four servers, their games and versions, ports, players and memory](docs/images/games.png)

For a Linux system that runs its game servers in `screen`. Lantern finds the ones that are there already, and your own start scripts keep working without it.

- **New servers.** The original Minecraft server from Mojang, FTB modpacks with FTB's own installer, and Satisfactory, Palworld and Valheim from Steam. Signed in as root, they run under a limited account.
- **Everyday use.** Start, stop and restart, the console, the settings of Minecraft, and whether `ufw` lets players in. The world is saved before a server stops. For Satisfactory that takes its admin password, and for Palworld its web interface.
- **Backups.** Copies of the world stay on the server. Lantern reads each one back before it counts, and can restore it.
- **Updates.** Lantern backs up the world first, then updates. A Minecraft or FTB update can be undone together with its world.
- **Deleting.** Shows exactly what goes, and asks for the owner password.

Mods from elsewhere, such as CurseForge, Paper and Fabric, can be started, stopped and backed up, but not updated. Other Steam games appear in the list with their console. Installing missing packages works on Ubuntu and Debian. The [guide](docs/guide.md#game-servers) has the details.

## How it works

```mermaid
flowchart LR
    W["<b>Lantern Workstation</b><br/>each Windows PC"]
    C["<b>Lantern Controller</b><br/>your PC"]
    L["<b>Linux server or NAS</b><br/>nothing to install"]
    W -- "check-ins, sessions, chat" --> C
    C -. "remote control stream" .-> W
    C -- "SSH and SFTP" --> L
```

**Controller** is a desktop app. It shows every system and starts everything. Chat, alerts and live status work while it is open, also when it is hidden beside the clock.

**Workstation** is a Windows service with a tray icon. The service starts with Windows, so it does not depend on anyone being signed in. Each workstation has exactly one Controller.

1. **Pairing.** The two PCs find each other on the local network and show the same six digits. Once you confirm them on both, each PC saves the other's certificate and accepts only that one from then on.
2. **Checking in.** Every five seconds, each workstation sends a signed message that it is there. Controller uses these for the live status.
3. **Sessions.** When you open remote control, files or diagnostics, the workstation connects to Controller. Both sides prove who they are with their saved certificates, and the connection is encrypted.
4. **Remote control.** Lantern opens its own copy of Sunshine on the workstation to your Controller for that session only, and shows Moonlight's picture inside its own window. Where streaming cannot run, there is a slower built-in picture.

<details>
<summary><b>Network ports</b></summary>

Lantern adds the firewall rules for these itself. They cover only the local subnet on Private networks.

| Port | Listens on | For |
| --- | --- | --- |
| UDP 42867 | Controller | Finding PCs while pairing, and signed check-ins |
| TCP 42867 | Controller | Pairing, only while its window is open |
| TCP 42868 | Controller | Chat, and a connection check while pairing |
| TCP 42869 | Controller | Sessions: remote control, files, diagnostics and updates |
| TCP and UDP 48095 to 48121 | Workstation | The remote control stream, only during a session |

</details>

## Get started

### What you need

- Windows 11, or Windows 10 version 1903 or newer, on 64-bit Intel or AMD PCs
- All Windows PCs on the same local network, set to **Private** in Windows
- An administrator account on each PC, for the installation

### Install and pair

First [build the two setup files](#build-from-source). Windows may warn about them, because they have no code-signing certificate.

1. On your own PC, run `Lantern-Controller-1.1.0-Setup.exe`. Choose an owner password and write down the recovery code.
2. On the other PC, run `Lantern-Workstation-1.1.0-Setup.exe` and approve the Windows prompt. **Remote access setup** opens by itself.
3. On Controller, choose **Add or remove a system → Windows PC…**. On the other PC, choose **Pair with my Controller…**.
4. Compare the six digits and choose **Numbers match** on both PCs.
5. Wait until the other PC says **Ready**. Then double-click it on Controller to take control, or right-click it for everything else.

The setup files contain everything they need and download nothing. To add a server or NAS, choose **Linux system over SSH…** or **NAS over SSH…** in step 3 instead.

The [user guide](docs/guide.md) covers every feature, and also [how to uninstall Lantern](docs/guide.md#uninstall-lantern).

## Security

A paired Controller has full access to its workstations: the screen, every drive, programs and services. Install Workstation only on PCs that you own or look after, and tell the people who use them.

**What protects the access**

- **Certificates.** Workstations accept only the Controller they were paired with.
- **Owner password.** Controller's identity is encrypted with it. Lantern locks when it opens, after 30 minutes without use, and when you choose **Lock Lantern**, which also ends every session.
- **Local network only.** Lantern's firewall rules cover the local subnet on Private networks. There is no relay and no port forwarding. Connections to Linux systems are ordinary outgoing SSH, so those can be elsewhere.
- **Signed updates.** A workstation installs only a newer version, from its own Controller, signed with Lantern's release key. Only your own Controller can send it one. [A copy you build yourself](#build-from-source) has no such update to send.
- **SSH sign-ins.** Passwords and keys are encrypted for your Windows account and with the owner password. Lantern shows a server's key for you to check before it sends anything.

**What people at the other PC see**

- Windows shows a notice when a session begins, and the PC keeps its own session history.
- They can end remote control at any time with the round **X** at the top of the screen. Controller can connect again.
- An administrator there can turn remote access off or uninstall Lantern.

**What it does not protect against**

- Someone who controls your Windows account while Lantern is unlocked controls your PCs too.
- The activity log is a plain text file that anyone with access to your Windows account can read or change. It never contains passwords, keys or chat.

## Status and limits

Remote control, file transfer, diagnostics, chat, updates and the Linux features have been used between real systems. Not everything has been confirmed there yet. The main gaps are:

- remote control at the lock screen, before anyone signs in, and at Windows permission prompts
- PCs without a monitor, which may need a dummy display plug
- Windows Home editions
- starting programs and controlling services on another PC
- restoring a Controller backup on a different PC
- making or updating game servers on anything but Ubuntu 22.04, or signed in without root

Good to know before you start:

- A PC that is off or asleep cannot be reached. Lantern does not wake PCs.
- Windows PCs outside your local network are not supported.
- The installers have no code-signing certificate, so Windows may warn about them.
- Lantern does not show processor temperature on many PCs, because reading it would need an extra driver.

## Build from source

There are no ready-made downloads, so you build the setup files yourself. You may do that for any noncommercial use. You need a Windows PC with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), version 10.0.4xx.

1. Download this repository with **Code → Download ZIP** and unpack it, or clone it.
2. Open PowerShell in its folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\Build.ps1
   ```

The script downloads what else it needs into the `obj` folder: [WiX](https://wixtoolset.org/) 5.0.2, which makes the setup files, and the two programs that Lantern includes, [Sunshine 2026.914.233613](https://github.com/LizardByte/Sunshine/releases/tag/v2026.914.233613) and [Moonlight 6.2.0](https://github.com/moonlight-stream/moonlight-qt/releases/tag/v6.2.0). It checks that Sunshine and Moonlight are exactly these versions. It installs nothing.

The two setup files, both uninstallers and their checksums are then in `out\Lantern-1.1.0`. Go on with [Install and pair](#install-and-pair).

**Updating.** A copy that you build yourself lacks the package that Controller sends to the other PCs, because signing it needs Lantern's private release key. **Update PCs** therefore has nothing to send. To move to a newer version, build it and run its setup file on each PC. Pairings and settings stay. Everything else works the same.

## Built with AI

Lantern was built with the help of OpenAI's Codex and Anthropic's Claude Code.

## License

Copyright (c) 2026 AmbroseGaming. Lantern's own code is under the [PolyForm Strict License 1.0.0](LICENSE.md). You may use it for any noncommercial purpose. You may not change it, build on it or pass it on. The source can be read, but this is not an open-source license.

The installers include copies of Sunshine and Moonlight, which run as separate programs. They stay under the GNU General Public License version 3, with every right it gives you. Controller also uses SSH.NET, BouncyCastle and two Microsoft libraries under the MIT License, and both programs include the Microsoft .NET runtime. See the [notices](licenses/NOTICE.txt) for versions, licenses and source links.
