# Pejvak Messenger: office chat for Windows, Mac and Linux

A modern replacement for LAN Messenger. No server, no accounts and no internet needed, not even
for updates. Everyone running Pejvak Messenger on the office network finds each other automatically, whether they're on Windows, a Mac or Linux.

**What it does**
- People on the network show up within about a second, with status (Available / Away / Busy) and a status message
- **Chats:** one-to-one, **groups**, and **Everyone** (an open room for everyone online)
- **Channels** (New → New channel): only the creator posts and everyone else reads, like a notice board. Send to
  *everyone on the network* or to *selected people*. Followers can leave a channel; the creator can close it
- **Saved messages:** right-click any message → *Save to Saved messages*, or write notes and keep files there for yourself
- **Search:** the sidebar box searches people *and* every message in every chat. 🔍 in a chat (or Ctrl+F) searches that chat,
  with up/down to step through matches. Persian/Arabic letter forms (ي/ی, ك/ک), ZWNJ and Persian digits all match
- **Media browser** (🖼 in a chat, or at the bottom of the sidebar for all chats): photos, videos, documents, audio
  and links, with filters and a name/sender filter. Click to open; right-click to show in folder or jump to the message
- **Chat history** saved on each PC. Long chats open quickly and load older messages on request ("Show earlier
  messages"), with day separators. You can also export a chat to a text file
- **Right-to-left text:** Persian/Arabic messages, names and the message box switch direction automatically
- **Fonts:** Settings → Font lets you pick any font installed on the PC (Vazirmatn by default when installed) and a text size
- **Tray icon:** right-click it to see who's online right now and click a name to start chatting
- **Profile photos:** click your name (top left) → *Add a profile photo*, or in Settings. Any picture is cropped to
  a square and sent to colleagues once
- **Copy button:** hover over a message and click the copy icon next to the time (or right-click → Copy)
- **Buzz** (⚡ in a one-to-one chat): shakes the other person's Pejvak Messenger window with a buzz sound and pops it up if
  it was minimised. Anti-spam: once every 30 seconds per person (enforced on both PCs), at most 6 buzzes in 2 minutes,
  and it arrives silently when they're set to Busy
- **Reply:** right-click a message → *Reply*. The reply shows a quote; click the quote to jump to the original
- **Forward:** right-click → *Forward…*, then tick one or more chats. Shows "Forwarded from …"
- **Seen receipts:** "Seen" in one-to-one chats, "Seen by 3" in groups and channels (hover for names).
  Anyone can stop sending them in Settings
- **@mentions:** type @ in a group, channel or Everyone to pick a person. Mentions are outlined in amber and
  put "@" on the unread badge
- **Pin:** right-click → *Pin*. Pinned messages show in a bar at the top of the chat for everyone in it; click to
  jump (and again to cycle through several pins). In channels only admins pin
- **Folders:** drag a folder in, or 📎 → *Send a folder…*. It's zipped automatically and unpacked on arrival
- **Auto-accept files** (Settings): incoming files are saved without clicking Accept, up to a size you choose
  (any size, 100 MB or 1 GB). Bigger files, and programs or scripts (.exe, .bat, .ps1…), still ask first
- **New files stand out:** the file you received last has a coloured outline and a "New" label for 5 minutes, or until
  the next file arrives
- **Taskbar on new messages:** if the window is closed to the tray, a new message puts it back on the taskbar
  (minimised, without stealing focus) with the unread badge and a flashing button. Can be turned off in Settings
- **Select several messages:** Ctrl+click (or right-click → *Select*), then Copy, Forward, Save or Delete them together
- **Paste pictures:** Ctrl+V (⌘V on a Mac) in the message box sends a screenshot or copied picture as a photo (a copy is
  kept in `Pasted images` in the received-files folder). Copied files are sent too. Anything containing text, such as
  cells copied from Excel, still pastes as text
- **Emoji:** the 🙂 button next to Send opens a picker with categories and your recently used ones. Typed text is never
  turned into emoji, so `:)`, `;-)` and code arrive exactly as written. Emoji show in colour everywhere, also while
  you type: on Windows the app draws them from Windows' own emoji font (nothing extra is bundled)
- **Chat list:** grouped into Pinned, Online, Away, Busy (DND), Groups and channels, and Offline. In each group the
  chat with the most recent message is at the top; chats with no messages yet come after.
  Each chat shows the start of its last message ("You: …" for yours)
- **Pin chats:** right-click a chat in the list (or ⋯ in the chat) → *Pin chat to the top*
- **Block someone:** right-click their chat → *Block*. They can't message you one-to-one, send files, buzz you or ask
  for your screen (they aren't told). Their posts in groups and Everyone still show. *Unblock* the same way
- **Delete for everyone:** right-click your own message → *Delete for everyone…*. Everyone in the chat sees
  "This message was deleted" instead (people offline get it when they're back; in Everyone only those online)
- **Reactions** (1.9): right-click a message and pick 👍 ❤️ 😂 😮 😢 🙏 from the row at the top. Reactions show under the
  message with a count (hover for names); click one to add or remove yours
- **Edit** your own messages: right-click → *Edit* (or press ↑ in an empty message box for your last one). Everyone
  sees the new text marked "edited"
- **Files in groups, channels and Everyone:** each person online gets the file offer and downloads it from you;
  your message shows how many have. (Like one-to-one files, you need to be online while they download)
- **GIFs:** the **GIF** button next to the emoji button opens your own library: add GIFs from your PC, click one to send
  it. They play in the chat, only while in view and while Pejvak is the active window. Right-click one someone sent →
  *Save to my GIFs*. GIFs up to 10 MB arrive without asking; bigger ones are ordinary files. Both that and automatic
  playing can be turned off in Settings. Everything stays on the office network; there's no online GIF search
- **Links** in messages open in the browser with a click, and get a card with the page's title, description and picture.
  Only the sender's computer contacts the site; the card travels with the message. Turn it off under **Settings → Links and Jira**
- **Jira cards:** a link to a job (`…/browse/ABC-123`) shows its title, number, project, status and assignee, as they were
  when it was sent, with an **Open in Jira** button. Each sender pastes their own personal access token (Jira Server/Data Center
  8.14 or later) in Settings once; without one the card shows only the number. Everyone in the chat sees the card, even
  people who can't open that job in Jira. The token goes only to the Jira address you set. It's stored encrypted: by Windows
  for your account, or on Mac and Linux with a key file only your user can read
- **Must-read announcements:** in a group, channel or Everyone, click the megaphone next to the emoji button before
  sending. Everyone gets a pop-up with **Got it**; you see "Read by 3 of 8" under the message (hover for who has
  and who hasn't)
- **Versions:** the chat header shows which version each colleague runs (e.g. v1.7.0 · Mac), handy when rolling out updates
- **Screen sharing** (🖥 at the top of a chat): *Share my screen* with a person, a group or Everyone. They get a
  *Watch* button that opens your screen in a window (fit or actual size, full screen with F11). You can also
  *Ask to see* someone's screen; they decide each time, and requests are declined automatically while they're Busy.
  A bar at the top of the shared screen shows who's watching and has a **Stop sharing** button; viewers don't see
  that bar. Only the people in that chat can watch. Settings → *Screen sharing* chooses the monitor (or ask each time,
  with live previews), smoothness (4, 8 or 15 frames a second), picture quality, whether to show the mouse pointer,
  and whether colleagues may ask. Nothing is captured while nobody is watching, and unchanged screens aren't re-sent
- **Remote control** (version 1.8): while watching a screen, click **Request control**. The person sharing is asked
  every time and decides. Once allowed, your mouse (left, right, middle, wheel), keyboard and copied text work on
  their computer, and text copied there arrives in your clipboard. Their sharing bar says who's in control and has
  **Take back control**; stopping sharing ends it too, and any keys you were holding are released. Requests are
  declined automatically while they're Busy. Windows PCs can be controlled (from Windows, Mac or Linux); Macs and
  Linux PCs can control others but can't be controlled yet. On a Mac, ⌘ works as Ctrl on the Windows PC.
  Windows doesn't allow any program to press Ctrl+Alt+Del or type into programs running as administrator.
  While you control, their screen fills yours and the buttons hide: rest the pointer at the top middle to get them back
- **One-step remote control** (version 1.10): the mouse button at the top of a one-to-one chat asks to see *and* control
  their computer in one go. They get one question; if they allow it, their screen opens on yours already under control.
  That yes covers that one time: after they take back control or stop sharing, they're asked again. The two-step way
  above still works, and is what happens if the other person has an older version
- **Persian or Western dates** (Settings → *Dates*): the solar calendar with Persian day and month names and digits, or
  Western dates. PCs set to the Iran region start with Persian
- Messages to someone who's offline are queued and delivered when they come back (kept for 7 days)
- "Delivered" receipts, typing indicators, desktop notifications, unread badges, auto-away after 10 minutes idle
- File transfer by drag-and-drop, paste or the 📎 button, with image previews. The receiver accepts or declines
- Pejvak colours, light and dark theme, starts with Windows

**Updating:** from version 1.10 the app updates itself over the office network, without the internet. The person who
publishes a new version opens Settings → *Push to everyone…*, chooses the release and types the update password. Every
computer that's on copies it within a couple of minutes and passes it on, so PCs that are switched on later get it from
whoever has it. Only releases signed with the publisher's key are accepted, whoever they come from.
- **Install right away** (ticked by default when pushing): Windows PCs show a one-minute countdown, then restart into the
  new version. They wait for file transfers and screen sharing to finish, and unsent text is kept. This also happens on
  PCs where automatic updates are switched off. Unticked, each PC installs it when it suits, as described next.
- **Windows:** a card above the chat list offers *Restart to update*. If the app is closed to the tray (or minimised) and
  nobody has touched the PC for 5 minutes, it installs by itself and comes back in the tray, unless a file transfer
  or screen sharing is in the way. If the app is in a folder only administrators can change (such as
  `C:\Program Files`), it can't install by itself: *Restart to update* asks for an administrator. For hands-free
  updates put it in a folder the user can write to, e.g. `%LOCALAPPDATA%\Pejvak Messenger\`, and run
  `allow-firewall.cmd` there.
- **Mac and Linux:** the new version is copied and checked, then *Install…* shows the file and the last steps.
- *What's new* lists the changes in Persian (from `CHANGELOG.fa.md`). Settings → *Updates* has *Check for updates* and
  turns the automatic part off.
- **Versions before 1.10** don't have this: replace `PejvakMessenger.exe` on those by hand once, with the one
  `release.cmd` made. Different versions can chat with each other, but try to keep them close.

**Moving from Hallway (the earlier name):** quit Hallway, copy `PejvakMessenger.exe` and `allow-firewall.cmd` into
the same folder, delete the old `Hallway.exe`, and run `allow-firewall.cmd` as administrator again (the firewall
rule is tied to the program's name). On first start, chats, contacts, photos and settings move over automatically,
and the startup entry switches to the new name.

## Installing on office PCs

Requirements: Windows 10 (version 1903 or later) or Windows 11. Nothing else needs installing because it
uses .NET Framework 4.8, which is built into Windows.

1. Copy `out\PejvakMessenger.exe` and `out\allow-firewall.cmd` to the PC, e.g. into `C:\Program Files\Pejvak Messenger\`.
2. Right-click `allow-firewall.cmd` → **Run as administrator** (once per PC). This lets Pejvak Messenger receive
   messages through Windows Firewall. Without it, the PC can send messages but nobody can reach it.
3. Run `PejvakMessenger.exe`. On first launch it asks for the person's display name. It then starts automatically,
   minimised to the tray, every time they sign in to Windows. This is re-checked at every launch, so it keeps
   working if the .exe is moved. It can be turned off in Settings.

Everyone in the office needs to switch at the same time: Pejvak Messenger can't talk to the old LAN Messenger.

**For IT / Group Policy:** instead of the script, you can push an inbound firewall rule that allows
`PejvakMessenger.exe` (TCP and UDP) on Domain and Private profiles.

## Installing on Macs

Requirements: macOS 12 Monterey or later. Pick the file that matches the Mac (Apple menu → About This Mac):

- `out\mac\Pejvak Messenger (Apple Silicon).tar.gz`: chip says M1, M2, M3, M4… (Macs from late 2020 on)
- `out\mac\Pejvak Messenger (Intel).tar.gz`: processor says Intel

1. Copy the file to the Mac (network share, USB stick, AirDrop) and double-click it. It unpacks to
   **Pejvak Messenger**, **Install Pejvak Messenger.command** and a short "How to install" note.
   Easiest: right-click the `.command` file → **Open** → **Open**. It copies the app into Applications, signs it on
   that Mac (needed for macOS to grant and remember the Local Network permission), and opens it. Otherwise drag
   Pejvak Messenger into **Applications** yourself.
2. Open it. Because it isn't from the App Store, the first launch is blocked once:
   - macOS 15 or later: System Settings → Privacy & Security → scroll down → **Open Anyway**.
   - macOS 14 or earlier: right-click (Control-click) the app → **Open** → **Open**.
   - Or in Terminal: `xattr -dr com.apple.quarantine "/Applications/Pejvak Messenger.app"`
3. Click **Allow** when macOS asks about finding devices on the local network and about incoming connections.
   Without both, the Mac can't see colleagues or receive messages.

   **Everyone shows as offline (or flickers) on a Mac?** That's macOS's Local Network privacy blocking the app: it
   can hear colleagues but not connect to them (people on another IP range may still work). The app shows a banner
   with a button to the right settings page. Fix: System Settings → Privacy & Security → **Local Network** → switch on
   Pejvak Messenger, then quit (⌘Q) and reopen it. If it isn't listed, quit it and run this once in Terminal, then
   open it from Applications and click Allow:
   ```
   codesign --force --deep --sign - "/Applications/Pejvak Messenger.app"
   ```
4. Screen sharing: the first time someone shares from a Mac, macOS asks to allow **Screen Recording**
   (System Settings → Privacy & Security → Screen & System Audio Recording). Turn it on, then quit and reopen
   Pejvak Messenger. Watching other people's screens needs no permission.

It's the same messenger with the same features, and Macs and PCs chat, send files and share screens with each other.
Mac differences: it lives in the menu bar (top right) instead of the tray and shows unread counts on the Dock icon;
closing the window keeps it running (quit with ⌘Q or from the menu-bar icon); it opens at login (Settings);
screen sharing from a Mac runs at about 2–5 frames a second. Data is kept in
`~/Library/Application Support/Pejvak Messenger/`.

The Mac build is made on Windows by `mac\package-mac.cmd` (needs the .NET 10 SDK). It is ad-hoc signed, not
notarised by Apple, which is why step 2 is needed. It was built and tested on Windows; the first real-Mac run is
worth doing on one machine before rolling it out to everyone.

## Installing on Linux

Files in `out\linux\` (most PCs are **amd64 / x64**; arm64 is for ARM machines):

- **Ubuntu, Debian, Linux Mint, Pop!_OS, Zorin…:** `pejvak-messenger_1.6.0_amd64.deb`. Double-click it, or run
  `sudo apt install ./pejvak-messenger_1.6.0_amd64.deb`. It installs to `/opt/pejvak-messenger` with a menu entry
  and pulls in the few libraries it needs. Remove it with `sudo apt remove pejvak-messenger`.
- **Any other distro (Fedora, openSUSE, Arch…), or without admin rights:** `pejvak-messenger-1.6.0-x64.tar.gz`.
  Unpack it and run `./install.sh` (installs for that user only; `./uninstall.sh` removes it).

Then open **Pejvak Messenger** from the apps menu. It starts at login (Settings can turn that off), and starting it
again just brings the running copy to the front.

**Firewall:** Ubuntu's firewall is off by default. If it's on, or on Fedora (where it's on), open the ports:
```
sudo ufw allow 47800/udp && sudo ufw allow 47801:47840/tcp
sudo firewall-cmd --permanent --add-port=47800/udp --add-port=47801-47840/tcp && sudo firewall-cmd --reload
```

Linux notes:
- **Tray icon:** works on KDE, Ubuntu, Mint, Zorin and most desktops. Plain GNOME (e.g. Fedora) needs the
  "AppIndicator" extension for it. Without a tray, closing the window still keeps the app running so messages arrive;
  reopen it from the apps menu and quit with **Ctrl+Q** or *Quit* in the menu under your name.
- **Unread badge** on the dock/taskbar icon works with the Ubuntu dock, KDE and Plank. Notifications use the desktop's
  normal notification system.
- **Screen sharing:** watching works everywhere. *Sharing your own* screen needs an Xorg (X11) session; Wayland doesn't
  let apps capture the screen this way. On Ubuntu, pick "Ubuntu on Xorg" with the gear icon on the login screen.
- Data is kept in `~/.config/Pejvak Messenger/`; received files go to `~/Downloads/Pejvak Messenger/`.

The Linux packages are made on Windows by `mac\package-linux.cmd` (the Mac and Linux versions are one app). They were
built and checked on Windows but not yet run on a real Linux PC, so try one machine before rolling them out.

## Network details

| Purpose | Protocol | Port |
|---|---|---|
| Finding people (broadcast presence) | UDP | 47800 |
| Messages and file transfers | TCP | 47801 (next free port if taken) |

Discovery works automatically within one IP range (subnet). **Several IP ranges in one office** (e.g. floors
or departments on different VLANs) also work:

- **Office-wide (recommended):** put a `networks.txt` file next to `PejvakMessenger.exe` listing the other ranges, one
  per line. Every PC that runs that copy picks it up:
  ```
  # Pejvak Messenger: other IP ranges in this office
  192.168.2.0/24
  192.168.3.0/24
  10.0.5.20-10.0.5.80
  ```
- **Per PC:** Settings → *Other network segments* takes the same kind of entries (single IPs too).
- **One PC per range is enough.** When two PCs meet, they tell each other about everyone else they can see,
  so the whole office joins up. Pejvak Messenger also remembers where people were, so colleagues on other ranges
  reconnect by themselves after a restart, and PCs on other ranges get heartbeats directly.
- Requirement: the routers/firewalls **between** the ranges must allow UDP 47800 and TCP 47801–47840.
  If only TCP is allowed, list individual PC addresses rather than ranges.
- **Routers that rewrite addresses (NAT)** between ranges are handled: each PC announces its own addresses, so when
  a colleague's messages arrive looking like they came from the router (e.g. 192.168.4.1), Pejvak Messenger
  connects to their real address instead and remembers which one works. Both PCs need version 1.6 or later for this.
  A PC with two network cards (two ranges) works the same way.

Settings shows this PC's own address and port.

## Messaging someone who's offline

- **One-to-one and group messages** wait on *your* PC and are delivered automatically the moment the other
  PC comes online. Your message shows "Waiting · delivers when they're online", then changes to "Delivered".
  Queued messages survive restarts and are kept for 7 days.
- Both PCs have to be on at the same time for delivery. If you send something and switch off before they
  come online, it goes out the next time you're both running Pejvak Messenger.
- **Channels** queue for offline followers the same way. **Everyone** only reaches people online at that
  moment; use a channel for announcements that everyone should get.
- **Files and folders** can only be sent to someone who's online, because they have to accept them.
- **Buzz** only works when they're online.
- **Screen sharing** only reaches people who are online when you start; the share ends when you stop it or quit.

## Where things are stored

- Settings, contacts, groups and chat history: `%APPDATA%\Pejvak Messenger\` (Mac: `~/Library/Application Support/Pejvak Messenger/`,
  Linux: `~/.config/Pejvak Messenger/`)
- Log file (useful when troubleshooting): `%APPDATA%\Pejvak Messenger\messenger.log`
- Received files: `Downloads\Pejvak Messenger\` (changeable in Settings)

## Troubleshooting

**Can't see a colleague**
- Has `allow-firewall.cmd` been run on *their* PC?
- If Windows marks the network as *Public*, change it to *Private* (Settings → Network → the connection).
  The firewall rule only covers Domain/Private networks.
- Are you on different IP ranges? Compare the first three numbers of both PCs' addresses (shown in Settings)
  and see "Network details" above.

**Closed the window but it's still running.** That's on purpose, so messages still arrive. Quit from the
tray icon next to the clock (right-click → Quit Pejvak Messenger).

## Security notes

Pejvak Messenger is meant for a trusted office network. Messages are not encrypted, and anyone on the network
running Pejvak Messenger can pick any display name. Received files are never opened automatically, and Pejvak Messenger warns
before opening programs or scripts.

Screen sharing never starts by itself: only the person sharing can start it, and they can always see that it's on
(the bar at the top of the screen) and who's watching. The sharing PC only streams to people in that chat, checks
their network address, and stops capturing as soon as nobody is watching. Like messages, the stream isn't
encrypted, so don't share screens showing passwords.

## Building from source

Double-click `build.cmd` (or run it from a terminal). It uses the C# compiler that ships with Windows and
produces `out\PejvakMessenger.exe` plus `out\EngineTest.exe`, an automated test of the messaging engine that runs
several copies against each other.

`release.cmd` prepares a release in `out\release`: the programs and `update.json` (version, checksums and the Persian
changelog). To give it to the office, open Settings → *Push to everyone…* in Pejvak Messenger, choose that
`update.json` and type the update password.

The first run makes your signing key and asks you to choose that password. The key is kept in `update-key.enc`, which
only opens with the password; its public half goes into `src\UpdateKey.cs`. The password is only used on your PC and
never sent over the network. **Whoever has both the file and the password can put a program on every PC,** so use a long
one (at least 16 characters, e.g. five random words) and keep it in a password manager: it can't be recovered, and
without it every PC would need replacing by hand once. Git ignores the key file,
so back it up yourself. A program built with plain `build.cmd` before that first run has
no key, so it takes no updates: install the one from `out\release`.

```
src\     C# code: networking (Net.cs), app logic (ChatService.cs, ScreenShare.cs), window (MainWindow.cs), etc.
ui\      Window layouts (XAML), embedded into the .exe
mac\     The Mac and Linux app (Avalonia): same engine files from src\, its own windows and dialogs;
         package-mac.cmd and package-linux.cmd build the installers into out\mac and out\linux
assets\  Icons (Windows .ico, Mac .icns, Linux PNGs: regenerate all with make-icon.ps1) and Windows manifest
tests\   Engine test
tools\   MakeUpdate.cs: makes the signing key and writes update.json
```

The engine files in `src\` (those listed in `mac\PejvakMessenger.csproj`) are shared by both apps, so keep
them compatible with C# 5, the language version of the compiler built into Windows.
