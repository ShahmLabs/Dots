# Dots 0.3.2

This update enables owner-only Discord chat across one server. The Android client remains at 0.3.0.

## Start

On the desktop, extract the full ZIP to a writable private folder and run **Start Dots.cmd** as your regular Windows user. The launcher uses the adjacent Data folder for the desktop profile. In the development checkout use D:\Dots\Start Dots.cmd to keep using D:\Dots\Data. The desktop host runs in the signed-in session. Running the host EXE directly without --data uses %LOCALAPPDATA%\Dots instead. Only one host runs per session.

Use ordinary messages like “How is my PC running?”, “Keep an eye on my homelab and tell me if something goes down” or “Remind me in 15 minutes to check the oven.” Click the avatar for Activity and the calendar for Scheduled. Review pending actions before approval. Requests expire after five minutes. Pause suspends the agent. Stop cancels pending work and persists until resumed locally. Close hides the Windows client in the tray. Exit client leaves the windowless host running. Click the tray icon to reopen. Right-click a message or hold it on Android to reply, copy or react. Sent means the client wrote the request. Received means the host saved it. Read means processing began. Responded means the job completed. The avatar moves while working and rests when paused. Try “Is Codex running?” or “Open Notepad”. Launches require approval.

## Configuration and devices

The host reads Data\settings.json on startup. Copy settings.example.json there if needed. An empty Listen disables network access. The development PC uses 127.0.0.1 for the emulator. With that emulator running, reconnect the bridge after reboot with `adb -s emulator-5584 reverse tcp:47821 tcp:47821`.

For a physical phone or laptop set Listen to the desktop's Tailscale IPv4 address and restart the host. No firewall rules are created. Install only Windows\Dots.exe on a laptop or Dots.apk on Android 9 or newer. This APK is debug-signed for local testing. On the desktop open Customize and choose Get code. Enter the entire line on the other device within two minutes. Do not share this line. The TLS certificate fingerprint and one-use code are both required. Revoke a device from the desktop. Forget the host on Android to clear the encrypted offline cache. Remote devices can control the desktop within the same approval limits. On Android, open Menu → Notifications and allow notifications. Enable Background messages to keep checking while Dots is closed. This shows an ongoing Android notification. The phone checks the paired desktop every 15 seconds in the background and once per minute if disconnected. No cloud push service is used. Android battery restrictions, force stop or network loss can delay delivery. Reopen Dots after restarting the phone.

## Notifications

On Windows, use the bell in the header. Launching Dots again opens the existing tray window. Use `Windows\Dots.exe --tray` to start just the client in the tray. Each device remembers its own switches for replies, reminders, approvals and monitoring alerts. Desktop quiet hours and pause states silence automatic alerts on both devices.

Android also has optional previews, local quiet hours, snooze, a test alert and links to each Android channel for sound and vibration. Matching start and end times mute all day. Quiet time suppresses alerts without replaying them later. Tap an approval notification to open the review screen. Tapping alone never authorizes anything.

The host calls the local AWAC HTTPS gateway at ollama.lab.home.arpa and uses the largest supported loaded model in order of 27B, 9B, 4B. It checks residency before each completion, never requests a load or unload and has no cloud AI fallback. The gateway is authoritative for admission. Set Inference to false for offline checks. Set Games to executable names without .exe. Steam activity, fullscreen detection and 95% CPU, RAM, committed memory or GPU use also pause work. This includes local inference. GPU sampling requires Windows GPU engine counters. ObserveApps is off by default. Quiet hours are in desktop local time. Proactive enables background homelab checks every ten minutes. Low disk space is checked separately. Docker Desktop, Kuma and WUD checks are read only. Adjust HealthUrls to your local bindings.

## Limits

This is an independent local preview inspired by [ChatGPT Dots](https://help.openai.com/en/articles/20001530-getting-started-with-your-dot). It supports local chat, bounded recurring checks and reminders, notes, editable memory, local Windows dictation and speech playback, process inspection, switching to an existing window and an approval queue. A window switch can be blocked by Windows focus restrictions. Desktop control does not include arbitrary scripts or general GUI automation. Skills are aliases for predefined reads. There is no hosted browser, unrestricted self-modification or continuous recording. Public search sends only the approved topic to English Wikipedia and returns excerpts with source links. Never enter credentials in chat. Sensitive text filtering is heuristic. Chat, task and memory bodies use Windows data protection. Notes, exports and metadata are not encrypted by Dots. Use a private folder.

For Discord, install your own bot with bot and applications.commands scopes in your server. Grant View Channel, Send Messages, Read Message History and any needed reaction and poll permissions. Use the gateway without an interactions endpoint. On the desktop, open **Customize → Discord**. Enter the default channel ID or link. Leave the user ID blank for the personal bot owner, or enter your own numeric ID for a team bot. Paste the bot token only in the masked field. Connect registers the server command and starts listening. Disconnect removes the local binding and stops listening. The Discord installation and server command remain on Discord. Paired devices cannot change this connection.

For command-line setup, run `./Connect-Discord.ps1 -Channel CHANNEL_ID -Server SERVER_ID -Owner USER_ID -DataDirectory D:\Dots\Data` in PowerShell, enter the token only at the masked prompt and restart the host. Only the configured owner can ask questions in any accessible channel or thread on that server. Replies stay where the owner asked. The default channel is the destination for approved actions from the app. @mentions receive public replies without local context. Use `/dots message:status` or a private slash question for local checks. Recent messages, posts, reactions and polls are available through the app with review for changes.

Run Windhawk.ps1 only to generate a review copy of your local Dynamic Island fork. It can show state in Homelab and open Dots with Shift + double-click. It never installs the copy.

## Recovery and build

Use Customize → Backup for a same-user database snapshot. Copy Notes and Skills separately. Stop the host before changing versions or restoring files. Pause work, exit the client and stop Dots.Host in Task Manager. Keep the old Data folder intact. Create a new Data folder and copy a backup into it as dots.db, plus the desired settings, Notes and Skills. Backups cancel queued work and invalidate device pairings and pending approvals. Pair again. To roll back, stop the new version and use the earlier binaries with the preserved profile. Never merge database sidecar files across versions.

To rebuild from a clean Git checkout use PowerShell 7, .NET 8 SDK, JDK 21, Gradle 8.11.1 and ANDROID_HOME with SDK 35 and build tools 35.0.0. Close running builds first. Run `./Build.ps1` with Gradle on PATH or supply -Gradle with the full path to gradle.bat. The release contains self-contained Windows x64 binaries, the APK, checks, hashes and a source archive from HEAD.
