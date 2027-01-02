# Lantern user guide

[Back to the overview](../README.md)

Every feature of Lantern, how to use it and where its limits are. **Controller** is the PC you work from. **Workstation** is any PC it controls.

## Contents

- [Install and first connection](#install-and-first-connection)
- [The main window](#the-main-window)
- [Health and alerts](#health-and-alerts)
- [Lock Lantern](#lock-lantern)
- [Back up and restore the Controller](#back-up-and-restore-the-controller)
- [Pairings renew by themselves](#pairings-renew-by-themselves)
- [Keyboard in remote sessions](#keyboard-in-remote-sessions)
- [Nicknames and pictures](#nicknames-and-pictures)
- [Remove a PC](#remove-a-pc)
- [Restart a PC or Lantern](#restart-a-pc-or-lantern)
- [Uninstall Lantern](#uninstall-lantern)
- [Stage for Remote Deploy](#stage-for-remote-deploy)
- [Start programs and control services](#start-programs-and-control-services)
- [Uninstall programs](#uninstall-programs)
- [Update the other PCs](#update-the-other-pcs)
- [Activity log](#activity-log)
- [Several monitors](#several-monitors)
- [Stop remote control from the other PC](#stop-remote-control-from-the-other-pc)
- [Close password](#close-password)
- [Chat](#chat)
- [File transfer](#file-transfer)
- [Sign in to a Linux system](#sign-in-to-a-linux-system)
- [Game servers](#game-servers)
- [See which systems are online](#see-which-systems-are-online)
- [Diagnostics and files](#diagnostics-and-files)
- [Desktop tools](#desktop-tools)

## Install and first connection

The setup files come from [building Lantern](../README.md#build-from-source). Each role is one file for Windows 11 and for Windows 10 version 1903 or newer, on a 64-bit Intel or AMD PC. Everything it needs is inside. Nothing is downloaded.

1. **On the PC you control from,** run **Lantern-Controller-1.1.0-Setup.exe**. Lantern opens and asks for an owner password. Write down the recovery code.
2. **On the PC you want to reach,** run **Lantern-Workstation-1.1.0-Setup.exe** and approve the Windows prompt. This is the only approval on that PC. **Remote access setup** opens by itself.
3. On Controller, choose **Add or remove a system → Windows PC…**. On the other PC, choose **Pair with my Controller…**.
4. Compare the PC names and the six digits, then choose **Numbers match** on both PCs, in either order. The digits stay valid for ten minutes.
5. If that PC was paired before, for example before a clean uninstall, the button says **Match and replace** and the old entry goes.
6. Wait until the other PC says **Ready**. Until then it names the one thing that is still missing. It can make a public network private for you.
7. On Controller, right-click the PC and choose **Remote control**. Lantern sets up streaming by itself.

Setup keeps an earlier pairing when it updates Lantern. **Set up Lantern remote access** in the Start menu opens the check again. The MSI files do the same job and are what Lantern itself uses for updates.

A PC that sleeps cannot be reached. A PC without a monitor may need a dummy plug for fast control.

| Menu item | What it does |
| --- | --- |
| Remote control | Fast control through the bundled Sunshine and Moonlight |
| Basic remote control | Lantern's own slower picture, for when streaming cannot run |
| View screen | Watch only, no keyboard or mouse |
| Update Lantern… | Install the newest Lantern Workstation on that PC. [How](#update-the-other-pcs) |
| Chat… | Write with whoever is at that PC. [How](#chat) |
| Stage for Remote Deploy… | Copy an installer to the PC, ready to run during remote control. [How](#stage-for-remote-deploy) |
| File transfer… | [This PC and the other PC side by side](#file-transfer), with every drive on both |
| Health… | [Free space, drives and temperatures](#health-and-alerts) |
| Find files… | [Search by name](#find-files) on that PC |
| Diagnostics… | Hardware, programs, processes and services: [uninstall](#uninstall-programs) or [start](#start-programs-and-control-services) a program, end a process, start, stop or restart a service |
| Restart Lantern… and Restart PC… | [Restart either one](#restart-a-pc-or-lantern) from here |
| Remove from Lantern… | [Take the PC off the list](#remove-a-pc), also when it is off or gone |
| Name and picture… | [A nickname and a picture](#nicknames-and-pictures) for the card |

Windows shows a notice on the PC when each session begins. Anyone using that PC can [end remote control](#stop-remote-control-from-the-other-pc) and read the history from the Lantern tray icon. **Lock Lantern** on Controller ends every session.

The network must be set to Private in Windows on both PCs for fast control. An existing Sunshine or Moonlight install is left alone.

## The main window

The options sit in a side pane on the left. The three lines at its top make it narrow, and Lantern remembers that. Point at an icon to see its name.

This PC has its own strip at the top, and it stays there while you search. Below are your workstations, Linux systems and storage. Right-click any of them, or use its three dots. Point at one to see its real name, address, version and when it was last seen.

The circle at the top right of a picture shows how a PC is doing:

| Circle | Meaning |
| --- | --- |
| Green | Available |
| Yellow | Answers, but an update would bring it something new |
| Red | Cannot be reached, or the PC answers and Lantern on it does not |
| Grey | Still checking, a Linux server that ignores ping, restarting, installing an update, or access is paused there |
| Blue, beside the first one | A chat message you have not read |

**Settings → Small pictures** fits more systems on the screen.

**Minimize and close.** Minimize keeps Lantern on the Windows taskbar. The **X** hides it to its icon by the clock, where it goes on checking your systems and receiving messages. Double-click that icon to open it again. To end Lantern, right-click the icon and choose **Exit**.

**When you sign in to Windows,** Lantern opens by itself as that icon, locked, and starts checking your systems. Opening Lantern from the Start menu then shows the window that is already running. To stop this, turn Lantern off in Windows under **Settings → Apps → Startup**. Until you have chosen an owner password, it does not open by itself.

## Health and alerts

**Health** in the side pane lists what needs attention, and below that every system with its least free space, drives and temperature. The number beside it counts the problems. The name of a system shows its problem too.

| Lantern warns when | Limit |
| --- | --- |
| A drive or NAS volume runs low on space, and once more when it is almost full | 10 % free, then a third of that |
| A drive says it may fail, or has reached its planned wear | The drive decides |
| A drive is too hot in two readings in a row | The drive's own limit, or 60 °C if it has none |
| Windows or the NAS reports too much heat inside | 90 °C |
| A NAS volume runs without all its drives | |
| A system stops answering | 5 minutes |

**Limits…** changes them, turns the Windows notifications off and chooses which systems to watch for going offline. **Ignore** keeps one problem in the list without a notification.

- **Few messages.** Lantern tells you once per problem, and again only if it gets worse or comes back after 12 hours (one hour for a system that stops answering). Several at once are one notification. A restart or update that Lantern started is no alert, nor is a PC that was off when Lantern started.
- **While Lantern is locked** the notification only says that something needs attention. Lantern has to be open, also beside the clock. The NAS is not read while Lantern is locked, except for whether it answers.
- **How often.** A PC reports every 5 minutes, the NAS every 15.
- **Not available.** Many PCs give Windows no processor temperature. Reading it would need an extra driver, and such drivers are a known security risk, so Lantern has none. Some USB and RAID drives do not report their health. The single drives of a NAS need an administrator there, so look in ADM.

## Lock Lantern

While Lantern is locked, its window shows only the password field. Nothing in it can be read or used until you enter the owner password or the recovery code. That includes chat, the activity log, the list of programs, settings and backups.

- **To lock it,** choose **Lock Lantern**, or right-click the Lantern icon near the clock. The icon also works while another Lantern window is open, such as **Update PCs**.
- **It locks by itself** when Lantern opens, and after 30 minutes without use.
- **What ends:** remote control, file transfers, Diagnostics, Linux windows, and copying an installer or update to a PC.
- **What finishes:** an installation or update that already runs on another PC, because stopping it halfway could damage it.
- **Chat** messages still arrive and are saved. A notice says that there is a new message, without its sender or text.

The lock covers Lantern, not Windows. Someone at your unlocked desktop can still open files, including Lantern's own activity records. Lock Windows as well when you leave the PC.

## Back up and restore the Controller

With one file, a new or reinstalled PC takes over as your Controller, and no PC has to be paired again.

**Back up:** choose **Settings → Back up…**, enter the owner password and save the file somewhere else than this PC. Lantern reads it back before it says that it is saved. Make a new one after you pair a PC, add a Linux system or change the owner password.

**Restore:** install Lantern Controller. When it asks for a new owner password, choose **Restore a backup…** instead. On a Controller that is already in use, choose **Settings → Restore…**. Its earlier data moves to `%LocalAppData%\Lantern\Before restore`. The backup opens with the owner password from the time it was made, or with the recovery code. Stop using the old Controller, because both would answer to the same name.

| In the backup | Not in it |
| --- | --- |
| Paired PCs and this Controller's identity | Chat messages |
| Owner password, recovery code and close password | Activity log |
| Linux systems with their passwords and SSH keys | Lantern itself. Keep the installer |
| Nicknames, pictures and settings | |

The file is encrypted, but whoever has it and your password can reach your PCs. Keep it as safe as a house key.

## Pairings renew by themselves

Both PCs renew their pairing every three months, and nobody has to do anything.

- **When it happens.** The first time both PCs are on and Lantern on Controller is unlocked, once three months have passed. The activity log says **Pairing renewed**.
- **A PC that was off** renews when it is back. It has two years for that. Without any contact for two years, the pairing ends and the two PCs have to be paired again.
- **Backups.** An older Controller backup keeps working after a renewal, as long as the backup's last renewal is less than two years old. A backup also brings back a PC that you removed after making it. Remove it again.
- **What stays the same.** Renewing extends the pairing and does not make new keys. To replace the keys, uninstall Lantern with its data and pair again.

## Keyboard in remote sessions

Your keyboard types on the remote PC as soon as its picture appears, and again whenever you come back to the window.

The bar has a button that always shows where your typing goes: green **Keyboard:** with the name of the remote PC, or amber **Keyboard: this PC**.

- **To use your own keyboard,** click that button, press **Ctrl+Alt+Shift+Z**, or click another window.
- **To type there again,** click the remote screen or the button.
- The other buttons on the bar hand the keyboard back by themselves. If another program is in front when a session opens, Lantern leaves your keyboard there until you come to the session.

Basic remote control works the same way.

## Nicknames and pictures

Right-click a PC and choose **Name and picture…**. A NAS shows its storage instead of a picture.

- **Nickname:** up to 40 characters, such as Media PC. Controller uses it everywhere, and search finds both names. Point at the PC to see its real name. Clear the field to go back. Linux systems keep using **Edit…** for their name.
- **Picture:** a card shows the wallpaper of its PC. It arrives by itself while someone is signed in there, and follows changes within a minute. **Choose a picture…** uses one of yours instead, also for Linux systems, and **No picture** brings back the icon. Lantern keeps its own small copy.

A PC with an older Lantern Workstation shows the icon until it is updated. The picture is darker while a PC does not answer.

## Remove a PC

Right-click the PC and choose **Remove from Lantern…**. This also works when the PC is off, reinstalled or gone for good.

- **What goes:** the pairing, and the PC's nickname, picture and alerts. The activity log stays. A chat also stays on this Controller, and shows again if you pair the same installation later.
- **What stays on that PC:** Lantern itself. Nothing is sent there, so [uninstall it there](#uninstall-lantern) if you no longer want it. To use the PC from here again, pair it again.
- **While Lantern is busy with that PC,** for example during a session or an update, the entry is grey. End that first.

A [backup](#back-up-and-restore-the-controller) from before brings the PC back. Linux systems and NAS have **Remove from Lantern** in the same place.

## Restart a PC or Lantern

Right-click a card and choose one. Lantern asks you first, and nobody has to approve anything there.

- **Restart PC…** closes all programs there after ten seconds. **Work that was not saved is lost.** The card says **Restarting…** until the PC answers again, also when nobody signs in.
- **Restart Lantern…** restarts only Lantern's background service, and takes about ten seconds. It also opens the Lantern icon there again. Use it when Lantern on that PC does not respond as it should.

End an open session first. Lantern refuses while a program is being uninstalled or Lantern is being updated on that PC.

## Uninstall Lantern

Open **Uninstall Lantern Workstation** or **Uninstall Lantern Controller** from the Start menu. The same program also comes as its own file.

The window lists what it found before anything goes. By default everything goes: the program, the service, firewall rules, pairings, passwords, session history, activity log, chat and staged installers. Tick **Keep pairing and settings** if you will install Lantern again. Removing Lantern in Windows Settings always keeps them.

- **SSH keys come first.** Importing a key stores a copy of it inside Lantern, and that may be your only one. The uninstaller removes nothing until the same key is in a file outside Lantern. Enter the owner password or recovery code, then choose **Save the key as…**, or **I still have the file…** to compare it. It reads the file back, shows the key's passphrase if it has one, and waits for a second click on **Uninstall**. Try the saved file before you go on. It also stops if any folder it would delete holds an SSH key file.
- **Controller:** this also deletes saved SSH sign-ins and the owner password. Every PC has to be paired again. A copy of Lantern that runs from its own folder goes too, unless you clear the tick. Lantern leaves a folder alone if it holds anything else.
- **Never touched:** a Sunshine or Moonlight that you installed yourself, SSH key files, and files that you sent or received.
- **Firewall rules:** its own, and those that Windows made for Lantern copies that no longer exist.
- **Through Lantern:** you can start it on another PC during remote control. The connection ends halfway, and the uninstall finishes by itself.
- **Several Windows accounts:** it clears the account that runs it and says if another one still has Lantern settings.

## Stage for Remote Deploy

For installers that need someone to click through them.

1. On Controller, choose **Stage for Remote Deploy**. Pick an EXE, MSI or MSIX file and tick the PCs. **Stage** copies it to each one in turn. Nothing runs yet. **Hide** the window to keep working, as with [updates](#update-the-other-pcs). If a PC fails, it stays ticked so you can try again.
2. Open **Remote control** on a PC and choose **Run installer** at the top, then the installer. It opens on that PC's screen and you click through it.
3. When you are done, use **Run installer → Remove from this PC** to delete the staged copy.

The installer opens as the user who is signed in there, so sign in first. Windows still asks for administrator approval, and may warn about a downloaded file. Lantern never installs anything by itself.

Staged files are in `C:\ProgramData\Lantern.Staged`. Only administrators can change them, and Lantern checks the file again before it opens.

## Start programs and control services

Both are in **Diagnostics…**, so you do not need to open remote control.

**Start a program.** Open **Programs** or **Processes** and choose **Start program…**. Pick something from that PC's Start menu, or type a path, a file or a web address. It opens on the screen of whoever is signed in there, with that person's rights. When nobody is signed in, nothing can start. If Windows asks for permission, someone has to answer on that screen.

**Services.** Open **Services**, choose one, then **Start**, **Stop…** or **Restart…**.

- **Before stopping or restarting,** Lantern asks and names every other service that has to stop too. A restart brings all of them back. If one does not stop, Lantern starts the others again and says what happened.
- **A warning** appears for services that Windows needs for its network or to run properly. Without them Lantern can lose that PC until someone restarts it by hand.
- **Lantern itself** cannot be stopped here. Right-click the PC and choose **Restart Lantern…** instead.
- **The startup type** (automatic, manual or disabled) is shown but cannot be changed.
- Everything is in the [activity log](#activity-log) and in that PC's session history. Arguments of a program are left out, because they can hold passwords.
- While Lantern is locked, none of this works, because Diagnostics is closed.

## Uninstall programs



1. On Controller, right-click a PC, choose **Diagnostics…** and open **Programs**.
2. Right-click a program and choose **Uninstall…**. Check the program and the PC, then choose **Yes**. Nobody has to approve anything there.
3. Lantern reads the list on that PC again and says whether the program is gone. **Session history** on both sides keeps a line.

**Programs that ask questions.** Some have no quiet way to go. Lantern says so before you confirm. A small window then waits on that PC for up to an hour. End the Diagnostics session, open **Remote control** and choose **Open** in it. The program's own uninstaller starts, and Windows asks for administrator approval as usual. Someone has to be signed in there. **Uninstall with its own window…** does the same for a program that would otherwise go quietly.

**What is listed.** Desktop programs for the whole PC and for everyone who is signed in there. Microsoft Store apps, portable programs and programs of people who are not signed in are missing. A program that belongs to one user can only be removed while that user is signed in.

**Good to know.** Close the program there first, because unsaved work can be lost. Lantern never restarts the PC and says when a restart is needed. Settings and files that an uninstaller leaves behind stay. Ending the session does not stop an uninstall that has begun. Lantern Workstation cannot remove itself this way.

## Update the other PCs

Each Controller carries the Workstation version that belongs to it. A Controller that you [built yourself](../README.md#build-from-source) carries none, so run the new setup file on each PC instead.

1. Start the new Controller and choose **Update PCs**. Every PC that gains something from it is ticked. A PC whose version has nothing new stays green and can wait.
2. Choose **Update**. Lantern works on two PCs at a time, so a slow one does not hold up the rest. Nobody has to approve anything there. Pairing, settings and history stay.
3. Keep Lantern open until each PC says **Updated**. A PC is out of reach for a minute or two while it installs.

**Keep working meanwhile.** Minimize the window or choose **Hide**. The updates go on, each PC shows its progress under its name, and all other PCs can be used as usual. **Update PCs** brings the window back. **Stop** ends the updates that have not started to install. When everything is done, or something failed, Lantern tells you near the clock, and the PC says **Update failed** until you have looked.

**Locking or closing Lantern meanwhile.** Locking ends a copy that is still on its way. An installation that already started finishes on that PC, and Lantern looks at the result after you unlock. Closing Lantern asks first.

**If something goes wrong.** The PC keeps its current version ready. It goes back to it when the new one does not start, has lost its pairing or cannot find this Controller for 10 minutes, and it carries on after a power cut. **Update PCs** then says why, and does not start the update on the remaining PCs. **Remote session history** on that PC has a line too. An update never restarts Windows.

**What a PC accepts.** Only a newer version, only from its paired Controller, and only when it is signed with Lantern's release key.

## Activity log

Choose **Activity log** in the side pane, or right-click a system and choose **Activity log…** to see one system.

Each line has the time, the system, what was done and how it ended. Search, pick a type or a system, or tick **Problems only**. Select a line for the details, such as full paths. **Save as CSV…** saves the lines that are shown.

**How long records stay.** Lantern removes a record 30 days after it ended. To delete records sooner, narrow the list to the ones you want gone, choose **Delete…** and enter the owner password. Lantern asks for it every time, even when it is unlocked. What still runs stays, and one new line says when records were deleted and how many.

| Type | What it records |
| --- | --- |
| Sessions | Remote control, View screen, File transfer, Diagnostics and Linux sessions, with their length, and connections that failed |
| File changes | Uploads, downloads, new folders, renames and deletes, on both sides of the File transfer window and in Diagnostics. A copied folder is one line with the number of files and what failed |
| Programs and updates | Uninstalls, Lantern updates, restarts, staged installers and ended processes |
| Access and settings | Unlocking and locking Lantern, wrong owner passwords, pairings, Linux systems and sign-ins, the close password, firewall access, and Lantern opening and closing |

- **Never recorded:** passwords, keys, chat, what is typed or shown in the command line, and what happens on the remote screen.
- **What it cannot know:** it records what this Controller did. What an installer or a person changes during remote control is not in it. Each PC still keeps its own **Remote session history**, which the 30 days and **Delete…** do not change.
- **Storage:** one text file a month in `%LocalAppData%\Lantern\Activity`. The files are not encrypted and contain file names and paths, and anyone who can open your Windows account can read, edit or delete them without Lantern. The password protects the button, not the files.
- **No end recorded** means that Lantern or this PC stopped during that session.

## Several monitors

During **Remote control** of a PC with two or more monitors, the bar has a button for each one. They have the numbers from Windows Settings and stand in the order of the desk, for example **1 3 2**. The lit one is shown. Lantern reads all of this by itself, also when a monitor is added, removed, moved or resized during the session.

- **The picture follows the mouse.** Move the mouse out of the picture on the side where the next monitor stands, and the picture changes to that one. This takes a bit less than a second. It works while you drag a file or a window, so keep the button down until the new monitor shows.
- **Out of the window.** With **Follow mouse** on, the mouse leaves Lantern's window at the sides only from the outermost monitor. The way up to the bar is always free. For a monitor that stands above, use its button, or drag something there.
- **Full screen.** Where the picture touches the edge of your own screen, hold the mouse against it for a moment.
- **Turn it off** with **Follow mouse: on** in the bar. Lantern remembers that, and the buttons still work.

**Basic remote control** has a list of the monitors instead.

## Stop remote control from the other PC

While someone controls or views a PC, the person there can take it back:

1. Move the mouse to the top edge of the screen, in the middle. With several monitors, use the one that is being controlled.
2. Click the round **X** that appears. The Lantern tray icon's **End this session** does the same.

This ends only that session. Controller can connect again at once, and chat, file transfer, Diagnostics and updates carry on. The X also appears when the Controller's own mouse gets there, and it does not show on the sign-in screen or in a Windows permission prompt.

**Nobody else at the other PC can shut the Controller out.** An administrator there can choose **Turn off and remove remote access**. On Controller, **Lock Lantern** still ends every session until the owner password is entered.

## Close password

On Controller, open **Settings → Close password…** and set a password. The Lantern icon on your other PCs then closes only with that password. PCs that are off get it at their next session. Without a password, anyone can close the icon.

- **What Controller keeps and sends:** only a salted check value, never the password. It has to differ from the owner password. **Remove password** turns this off.
- **What closing does:** it removes the icon, chat and messages for that person until they sign in again. Remote access is a separate Windows service and stays on.
- **What it cannot stop:** anyone can end the icon's program in Task Manager, which also leaves remote access on. Someone with administrator rights on that PC can stop the service or uninstall Lantern.

## Chat



- **On Controller,** right-click a PC and choose **Chat…**. A blue circle on the PC shows new messages.
- **On the other PC,** right-click the Lantern tray icon and choose **Chat with** your Controller, or use the button in the Lantern window.

Either side can write first. Enter sends, Shift+Enter starts a new line. A new message shows a Windows notification, and a click on it opens the chat. The chat never opens by itself or takes the keyboard.

**When the other side is away,** the message says **not delivered yet** and goes out by itself later. For messages to the Controller, Lantern has to be open there. Minimized is fine.

**Next to a session.** Chat works beside a remote session. While Lantern is locked, messages are saved and shown after you unlock it. Chat carries text and gives no access to a PC.

**Who can read it.** Everyone who signs in to Windows on the other PC sees the same conversation there. Each side keeps the last 500 messages.

## File transfer

On Controller, right-click a PC and choose **File transfer…**. This PC is on the left, the other PC on the right and the queue below.

- **Access.** The other side starts at all of its drives, with the rights of the Lantern service. Nobody approves a folder. The left side has the rights of your own Windows account, so Windows can still refuse places such as Program Files.
- **Copy.** Double-click a file, drag it to the other side, or select several and choose **Upload** or **Download**. Folders copy with everything in them. You can also drag files in from Explorer. Linked folders inside a copied folder are left out and noted.
- **Name already used.** Lantern shows both sizes and dates and asks whether to overwrite or skip.
- **Queue.** Files copy one after another, and you can keep browsing. Each copy is compared with the original before it gets its real name, and it keeps its date. A canceled copy leaves nothing behind. An interrupted one [goes on later](#interrupted-copies).
- **Right-click** for New folder, Rename, Delete and Copy path. Deleting on the other PC is permanent. Deleting on this PC uses the Recycle Bin when the drive has one.
- **Keys.** Enter opens, Backspace goes up, F2 renames, F5 refreshes, Ctrl+A selects all. Type a path above either list to go there.

Every file sent, received, renamed or deleted on the other PC is in its session history. Drives that only a signed-in user has mapped are not visible to the service. Text previews and log following are under **Diagnostics… → Files & logs**.

### Interrupted copies

When the connection drops, a PC restarts or you close the window, Lantern keeps what was copied so far. The next time you open **File transfer** for the same two systems, it says how many copies were not finished.

- **Continue** goes on where they stopped. **Discard** deletes the unfinished parts. The originals and finished files stay.
- **Is it really complete?** Between two PCs, Lantern first compares everything that is already there with the original, without sending it again, and goes on from the last place where both are the same. The rest is compared at the end, as always.
- **If the original changed** in the meantime, the copy starts from the beginning.
- **With a Linux system or NAS,** comparing everything would mean sending it all. Lantern compares size, date and the last 4 MB, and sends the final 4 MB again.
- Files under 8 MB start again. While a copy waits, its folder holds a file that ends in `.partial`.
- **Cancel** in the queue still means that you do not want the copy.

### Find files

Right-click a PC, Linux system or NAS and choose **Find files…**, or use **Find…** above either list. The search runs on that system, so only the results travel.

- Type part of the name. Several words can be in any order. `*.iso` and `report-202?.pdf` work too. It looks at names, not inside files.
- Look in the open folder or on all drives. All drives leaves out network drives, and on Linux the folders of the running system such as `/proc`.
- **Show in folder** or a double-click opens the place. **Download** or **Upload** copies what you selected. The first 5,000 results are shown.

### Copy between two other systems

Files go from one system to another in one step, for example from one VM to a second one.

1. Right-click the first system on Controller and choose **File transfer…**. It opens on the right.
2. On the left, choose **This PC ▾** and pick the second system. Every paired PC, Linux system and NAS is in the list.
3. Copy as usual, in either direction. The left button goes back to this PC or on to another system.

- **Only Controller can do this.** The other PCs get no such option, and the two systems never connect to each other. Files pass through this PC's memory and are not saved on it, so it has to stay on until the copy is done.
- **It copies.** The original always stays. There is no move.
- **Checking.** Between two PCs, the second one compares the content with the first before the file gets its name. If a side is Linux, the [Linux rules](#files-on-a-linux-system) apply.
- **Lost connection.** If the left system goes away, its unfinished copies stop and the right one stays connected. Choose the left system again to [continue](#interrupted-copies). Nothing half-copied keeps its real name.
- The activity log has a line for both systems.

## Sign in to a Linux system

Right-click a Linux card and choose **Sign in…**. Adding a Linux system opens the same window.

1. Enter the user name, for example `root`.
2. Choose **SSH key** and import the private key file, with its passphrase if it has one. Or choose **Password**.
3. The first time, Lantern shows the server's key. Compare it with what your other SSH program shows, then trust it. Nothing is sent before that.

Lantern saves the sign-in only if it worked. After that, the command line and file transfer open without typing it again.

- **Keys.** OpenSSH, PEM and PuTTY private keys work. If a server refuses a key, Lantern shows its fingerprint, so you can compare it with the keys listed there. A NAS may turn this PC away for about two minutes after a refused key, so wait before you try again. Lantern keeps its own encrypted copy and leaves your file alone.
- **Storage.** Windows encrypts the password or key for your account on this PC. With an owner password set, it also needs that password.
- **Changed server.** If the server's key changes, Lantern refuses to sign in. After reinstalling the server, use **Change sign-in…** to accept the new key.
- **Forget sign-in** deletes Lantern's copy. The automatic checks never sign in, except to read the storage of a [NAS](#nas-storage).

### Command line

Double-click a Linux card, or right-click it and choose **Command line**. On a system marked as [Game servers](#game-servers), the double-click opens the list instead. You get the server's own shell, as the user you signed in with. Full-screen programs such as `nano`, `vim` and `top` work.

- **Copy.** Select with the mouse, then press Ctrl+C or right-click. Without a selection, Ctrl+C stops the running command, as usual. Ctrl+Shift+C also copies.
- **Paste.** Ctrl+Shift+V, Shift+Insert or right-click. Lantern asks first when several pasted lines could run right away.
- **Scroll** with the wheel or Shift+Page Up. Lantern keeps the last 10,000 lines until you close the window.
- Closing the window, locking Lantern or losing the connection ends the shell. Programs started in it usually end too. Use `tmux` or `screen` on the server for long jobs.

### Files on a Linux system

Right-click a Linux card and choose **File transfer…**. It is the same window as for a [PC](#file-transfer), with columns for permissions and owner. It starts in your home folder, and **Home** returns there.

- **Rights.** You can do what the signed-in user can do. Signed in as `root`, that is everything, and deleting is permanent.
- **Overwriting** keeps the owner and permissions of the file that was there. If the user may not keep the owner, Lantern stops and leaves the old file alone. New files belong to the signed-in user.
- **Links.** Renaming or deleting a link never touches what it points to. Lantern does not overwrite through a link.
- **Checking.** After an upload, Lantern compares the size on the server. It does not compare the contents, unlike between two PCs. SSH itself protects data on the way.
- **Names.** Linux allows names that Windows does not, such as `a:b`. Those files are not downloaded, and the queue says why.

### NAS storage

A NAS has its own row under **Storage**, with a ring, its capacity, used and free space. Everything else works as on any Linux system, including the command line on a double-click.

1. On the NAS, switch on SSH. On an ASUSTOR NAS that is **Services → Terminal → SSH**. SFTP has its own switch there, and only file transfer needs it. Lantern never switches anything on by itself.
2. In Lantern, choose **Add or remove a system → NAS over SSH…** and enter its name and address. For a system that is already there, right-click it, choose **Edit…** and pick **Storage (NAS)**.
3. Sign in with an account that may use SSH. ASUSTOR allows administrators.

- **Storage…** in its menu shows the exact numbers and every volume.
- **When it reads.** After unlocking, every 15 minutes and with **Refresh**. Lantern signs in, runs one command that only reads free space, the state of the drives and the temperature, and leaves. While Lantern is locked it does not read.
- **If the NAS is off,** the row keeps the last numbers in grey, with their time. They are gone once Lantern closes.
- **If the NAS refuses the sign-in,** Lantern does not try again by itself. It waits until you open **Storage…** or change the sign-in.
- **If the NAS blocks this PC,** which it can do after a few refused sign-ins, Lantern says so and stops its automatic sign-ins for 10 minutes. Wait two minutes, then try once. The **Activity log** has the details. On ASUSTOR, ADM Defender shows blocked addresses and has a trusted list for this PC.
- **Colors.** The ring turns amber at 90 percent and red at 97 percent. As in Windows, 1 TB is 1024 GB.
- The system's own small volume and USB drives are left out. File transfer needs SFTP on the same port as SSH.

## Game servers

For a Linux system that runs game servers in `screen`. It starts and stops them, backs up worlds, edits the settings of Minecraft and checks `ufw`. It also makes new Minecraft, FTB, Satisfactory, Palworld and Valheim servers.

1. Right-click the Linux card, choose **Edit…** and pick **Game servers**. [Sign in](#sign-in-to-a-linux-system) if you have not yet.
2. Double-click the card. The first time, Lantern looks for servers and offers what it found. Untick what you do not want in the list.
3. **Find servers…** looks again later. **Add by hand…** is for a server that it does not find. Neither changes anything on the system.

**What it finds:** start scripts that open a `screen`, games that run without such a script, and folders of Minecraft and Steam servers. Scripts are read from the home folder of the account you signed in with, which is `/root` for root.

**Game** names the modpack or Minecraft with its version, such as `Minecraft 1.21.11`. For a modpack that did not come from FTB, it can only say the version of Minecraft.

| State | Meaning |
| --- | --- |
| On | The game runs and its port is open |
| Starting | The game runs, and its port is not open yet |
| Runs, port closed | The same, but for more than 15 minutes. Look at the console |
| Screen open, no game | The `screen` is open, but no game runs in it |
| Off | Neither runs |
| Off, same folder | It is off, and another entry has the same folder. See below |
| Folder is gone | Its folder no longer exists |
| Cannot tell | It belongs to an account that yours cannot look into |

The list also shows the port, the memory in use and, for Minecraft, the players. An amber port needs a look, for example because the firewall blocks it or another server has it now. The details say why, and also when two servers are set to the same port. Lantern reads again every 10 seconds while the window is open.

**New server…** makes a new server on the Linux system. Choose **Minecraft…**, **FTB modpack…** or **Steam game…**. For Minecraft and FTB, you choose a version, a name, the port and the most memory it may use. Lantern suggests a free port.

- **Minecraft** is the original server from Mojang, from 1.7.2 on. For versions before 1.18.1, Lantern also applies the security fix that Mojang describes on minecraft.net.
- **FTB modpack** lists the 30 most installed packs, and **Search** finds the others. Only finished versions are offered. FTB's own installer does the work and brings the right Java. It gets most mods from CurseForge's servers, because FTB's list names those.
- Minecraft needs you to accept its [EULA](https://www.minecraft.net/eula) for each server. Lantern never ticks that box for you.
- Before anything happens, Lantern shows the folder, the start script and the packages it would install. On Ubuntu and Debian, root can let it install Java, `screen` and `curl`. With another account, these must be there already.
- Signed in as root, the server goes to `/home/minecraft` and its start script to `/root`. The game itself then runs as the limited account `minecraft`, so a flaw in a mod does not reach the whole system. With another account, servers go to `~/servers`, scripts to the home folder, and the game runs as that account.
- It never touches a folder or script that exists. If something fails, it removes what it made and says why. Packages and the account stay.
- You can close the window. The installation goes on by itself, and **Find servers…** shows the server afterwards.
- The new server is off and its port in the firewall is closed. Press **Start**, then **Open port…** if others cannot join. The first start of a modpack can take several minutes.
- A warning about memory does not stop you, because a virtual machine can get more when it needs it. On a real PC, take it seriously.
- **Steam game** offers Satisfactory, Palworld and Valheim. They come from Steam through Valve's own SteamCMD, without a Steam account. Signed in as root, they go to `/home/steam` and run as the limited account `steam`.
  - **Satisfactory** has to be claimed in the game first, in its Server Manager. Keep the admin password. All Satisfactory servers of one account share their saves, so Lantern makes only one per account.
  - **Palworld** gets a random admin password in `PalWorldSettings.ini`, and its web interface is switched on, because only that saves before a stop. Keep that TCP port closed in the firewall. Lantern shows its number before it installs.
  - **Valheim** needs a password for joining. It is not in the public list of servers, so players join by its address. Its saves are in the folder `saves` of the server.

**Two entries with one folder.** This happens when a start script was copied and its folder was not changed. Both then open the same world and share one port and one settings file, so a change to one changes both. The details say so, and Lantern asks before it starts such an entry or opens its settings. While one of them runs, the other cannot be started, backed up or restored.

- If they should be two servers, correct the folder in the start script. Then choose **Find servers…**, tick the entry marked as changed and add it.
- The list also says when a link makes two settings files the same file.

**Console** opens the `screen` of a running server.

- What you type goes to the server. Closing the window leaves the server running.
- It also works while the same `screen` is open somewhere else. Both then show the same.
- Lantern asks before it sends Ctrl+C, Ctrl+D, Ctrl+S, Ctrl+Z or Ctrl+\\, because these can stop or freeze the server. With text selected, Ctrl+C copies.

**Start** runs the server's own start script, as you would by hand. It needs a script that opens a `screen`. If another server has the port, Lantern does not start it and says so.

**Stop** types `stop` in the console of a Minecraft server, which saves the world first. Lantern asks before it does that and shows how many players are on. It then waits and never ends a server by force. **Restart…** is in the right-click menu. Keep the window open until the server is on again.

- If nothing happens within 30 seconds, **Stop** can be pressed again.
- **Satisfactory** does not save when it is ended. **Stop** asks for the admin password of the server, lets the game save as `LanternStop`, and ends it only after that. Lantern does not keep the password. **Without saving** loses everything since the last save, and Lantern shows how old that is.
- **Palworld** does not save on Ctrl+C either. Lantern stops it through its web interface, which saves. If that is off, Lantern says so before it sends Ctrl+C. Up to 30 seconds can then be lost. To switch it on, set `RESTAPIEnabled=True` and an `AdminPassword` in `PalWorldSettings.ini`.
- **Valheim** saves on Ctrl+C, so Lantern sends that.
- Other games have no Stop. Use their console.

**Settings** shows every entry of a Minecraft server's `server.properties`, with a search. Entries of mods are at the end, under their own names.

- Lantern writes only the entries you changed. A copy of the old file stays beside it as `server.properties.before-` with the date and time. Owner and permissions stay the same.
- Minecraft reads the file only when it starts, so Lantern offers a restart. Until then, commands such as `whitelist on` can undo what you saved.
- It warns about a port that another server uses. For a new port, it also checks the firewall.
- Passwords stay hidden. Type a new one to replace the old one.
- Satisfactory has no such file. Its ports are in the start script. **How to change the port…** in the right-click menu shows how.

**Backups…** below the list, or in the right-click menu, keeps copies of the world on the game server itself.

- They are in `game-backups` in the home folder of the account you signed in with, so `/root/game-backups` for root. That is outside the folder of the game, so removing or updating a server leaves them alone. Copy them elsewhere if you want to survive a broken disk.
- A Minecraft backup holds the world, all its dimensions and its players. Mods, settings, the whitelist and the operator list are not in it. For Satisfactory it holds all saves of the account that runs the server, with the server settings and blueprints.
- Palworld and Valheim can be backed up while they are off. For Valheim, that works for servers that Lantern made.
- **Back up now** also works while the server is on. For Minecraft, Lantern pauses the saving, copies the saved world and switches the saving on again. Every backup is read back before it counts.
- The newest five are kept. **How many to keep** changes that for this server. An old one is removed only after a new one is good.
- Lantern checks first that the disk has room for the whole world and half a gigabyte more.
- You can close the window. The backup goes on by itself on the server.
- **Restore…** needs the server to be off. The world of now is moved aside, not deleted, to a folder whose name contains `before-restore`. Delete it when you no longer need it.
- **All backups…** in the right-click menu, or below the list while no server is chosen, shows the backups of every server, also of deleted ones. Those that no server in the list uses can be deleted there.
- There is no schedule yet. A backup starts only when you press the button.

**Update…** in the right-click menu brings a server to a newer version. It works for the original Minecraft server from Mojang, for FTB modpacks, and for Satisfactory, Palworld and Valheim, also when Lantern did not install them.

- It shows the installed version and every newer one. You can look while the server is on. To update, stop it first.
- Lantern backs up the world before it updates. If the backup fails, nothing is updated.
- **Minecraft and FTB** are updated in a copy. It takes the place of the old files only when it is complete, so a failed update changes nothing. This needs room on the disk for a second copy of the files, without the world.
- **Undo last update…** in the same window brings back the old files and the world of before the update. The newer world is moved aside, not deleted. Whoever you allowed or banned since then stays so. This works for the last update only, and as long as its backup exists.
- **Minecraft** converts the world at its first start, and an older version can damage a newer world. So Lantern offers only newer versions. If the new one needs another Java, Lantern installs it on Ubuntu and Debian when signed in as root, and changes `run.sh`.
- **FTB** packs are updated by FTB's own installer. Your memory limit, `server.properties` and mods that you added stay. Settings of the pack that you changed can be replaced. Your old ones are then in `.lantern-before` in the folder of the server.
- **Things that are gone.** After an update, a world can have blocks or items that no mod has any more. Old packs then wait for an answer at the start. Lantern asks you: continue without them, or stop and undo the update.
- **Steam games** always get the newest version, so this cannot be undone. Saves and settings stay. Players need the new version of the game too.
- **Files of another account.** If your start script runs the game as root although its folder belongs to another account, Lantern updates it as root too, and every file keeps its owner. If Lantern cannot do that, it says so before the backup.
- Paper, Fabric and packs from CurseForge are not updated, because Lantern cannot tell which versions fit together.
- The old files stay in `.lantern-before` until the next update. Files that an undo replaced are in `.lantern-undone`. You can delete both when you no longer need them.
- You can close the window. The server finishes the step that it is at, but an update does not begin after the backup then.
- Lantern does not look for updates by itself.

**Delete server…** in the right-click menu deletes a server for good. **Take off this list only** beside it deletes nothing on the system.

- Lantern shows in red what goes: the server, the full path of its folder, the size and the start script. Then it asks for the owner password, also while Lantern is unlocked.
- **Back up first…** makes a last backup of a Minecraft world. Backups stay, unless you tick them too. So do your rules in `ufw`.
- Entries with the same folder are one server, so they go together. The red text names them.
- Lantern refuses while the server runs, while any program uses the folder, or when the folder is not the folder of just one game server. That covers folders of the system, home folders, folders that hold another server, and folders with another disk inside. Links are followed first.
- If a command line or a program is still in the folder, Lantern says since when and where it was opened, such as an SSH window or a `screen`. Type `cd` there and press Enter, or close it.
- Satisfactory keeps its saves outside its folder, and they stay. Palworld and a Valheim server that Lantern made keep theirs inside, where they go with it, so back them up first. Lantern cannot back up other Steam games. Copy their saves yourself.
- Afterwards Lantern checks that everything is gone, and the activity log says what was deleted.

**Firewall.** Beside each port you see what `ufw` does with it: **open**, **partly** for only some addresses, **closed**, or **blocked** by a rule. The details name the protocol, which is TCP for Minecraft. Satisfactory needs TCP and UDP on its game port and TCP on a second one.

- **Open port…** shows the exact rule and asks before it adds it. Lantern never switches `ufw` on or off and never changes or removes another rule. It tells you when the rule of an old port is left over.
- Only root may read `ufw`. For another account, Lantern says that it cannot check.
- It checks only `ufw`, not your router or another firewall.

**Root or a normal account.** The line under the title shows which account you use, and whether it may use `sudo`. A normal account sees only its own screens and programs. For servers that root runs, sign in as root. Lantern never asks for the `sudo` password.

## See which systems are online

The status updates by itself.

| It says | Meaning | What to do |
| --- | --- | --- |
| Online | The PC checked in during the last 30 seconds | Double-click to control it |
| Online • older Lantern | The PC is calling, but its version cannot check in | Update Lantern there |
| Lantern is not answering | Something answers at the PC's address, but Lantern does not. The PC may be asleep. | Check the PC |
| No answer • may be off | Nothing answers at its last address | Check the PC in person |
| Online | A Linux system or NAS answers on the network. Lantern does not test SSH until it signs in | Nothing |
| On, but SSH is not answering | The system is up, but SSH did not let Lantern in just now | Check the SSH service there |
| Does not answer ping | A Linux system that Lantern cannot check without signing in | Sign in to see whether it works |
| Status unavailable | Controller cannot listen for check-ins | Choose **Settings → Allow…**, or close a second Lantern window |

Each workstation checks in every five seconds. When the main window opens, Controller also pings every PC and checks every Linux system. Allow about 15 seconds before a missing PC is reported. **Refresh** checks everything again. The line beside the search box counts what is online and names what needs checking.

**Add a Linux system.** Choose **Add or remove a system → Linux system over SSH…** and enter its name, address and SSH port. Lantern checks with a ping every five minutes whether it is on. It leaves SSH alone until you sign in, because some servers block a PC that connects without signing in. A server that ignores ping gets a grey circle and says **Does not answer ping**, and turns green when you sign in. To edit or remove the system, right-click it.

To take a PC off the list, see [Remove a PC](#remove-a-pc).

## Diagnostics and files

On Controller, right-click a PC and choose **Diagnostics…**. Nobody has to approve anything there, and the session lasts until you end it.

| Tab | What to try |
| --- | --- |
| Hardware | Check OS, CPU, logical processors, available RAM, uptime, registered display drivers and local disk space. |
| Programs | Filter by program, publisher, version or scope. Machine and current-user desktop registrations may omit portable apps, other users and Store packages. |
| Processes | Click column headers to sort. CPU needs two samples. A dash means unavailable. Select one and choose **End process…**. Unsaved work in it is lost. Windows' own critical processes are protected. |
| Files & logs | Double-click folders and files. Use **All drives** or **Up** to navigate. **Follow** reads the last 64 KiB of a supported log every five seconds. **Pause** stops polling. |

Hardware and processes refresh every five seconds on the active tab. Programs refresh every minute. Toggle **Auto** or use **Refresh**. Filters apply to the current listing. No inventory is automatically added to saved reports.

**Transfers.** Select a file and choose **Download**, or use **Upload…** to send one to the open folder. Lantern compares each copy with the original. For several files or folders, use [File transfer](#file-transfer).

**Previews.** Text previews read up to 64 KiB. PNG, JPEG and BMP previews are scaled to fit 640 × 360 with limits of 12 MiB and 24 megapixels. Follow supports log, txt, json, jsonl, csv, out and trace extensions.

## Desktop tools

Right-click this PC in Controller for **Installed programs** and **Running processes**. **‹ All systems** goes back. Both lists are read-only and can be searched and sorted. Missing permissions, portable apps and Store installations can leave gaps.
