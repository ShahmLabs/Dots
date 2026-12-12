# Dots 0.5.14

Dots streams replies, reviews changes as a plan, searches Discord across channels and supports QR pairing.

## Start

On the desktop, extract the full ZIP to a writable private folder and run **Start Dots.cmd** as your regular Windows user. The launcher uses the adjacent Data folder for the desktop profile. In the development checkout use D:\Dots\Start Dots.cmd to keep using D:\Dots\Data. The desktop host runs in the signed-in session. Running the host EXE directly without --data uses %LOCALAPPDATA%\Dots instead. Only one host runs per session.

Use ordinary messages like “How is my PC running?”, “Keep an eye on my homelab and tell me if something goes down” or “Remind me in 15 minutes to check the oven.” Click the avatar for Activity and the calendar for Scheduled. Review pending actions before approval. Requests expire after five minutes. Pause suspends the agent. Stop cancels pending work and persists until resumed locally. Close hides the Windows client in the tray. Exit client leaves the windowless host running. Click the tray icon to reopen. Right-click a message or hold it on Android to reply, copy or react. Sent means the client wrote the request. Received means the host saved it. Read means processing began. Responded means the job completed. The avatar moves while working and rests when paused. Try “Is Codex running?” or “Open Notepad”. Direct requests to open known apps run immediately.

For a standalone chat request about running processes, homelab services or Wikipedia research, the local AWAC model can summarize the result above the original evidence. If the model is unavailable, the evidence still appears. The PC health summary uses the same limits as the background pause rule.

## Windows startup

Run `.\Install-Startup.ps1` in the extracted release, or `.\Install-Startup.ps1 -AppDirectory .\dist\Dots-0.5.14` from the checkout. Run it again after moving or upgrading. Task Scheduler starts the two executables directly at sign-in under your account. Dots Backend restarts an exited host on the next one-minute check. Dots Client opens in the tray and respects Exit client. Disable either task in Task Scheduler to stop its automatic startup. Pausing or stopping work in Dots still takes priority.

## Plans and observation

Try “Check my PC, save the results to a note called pc-report, then remind me in 30 minutes to review it.” Dots can propose two to five steps, with a single approval for the entire plan in Approvals. The request expires after five minutes. Read-only plans run directly. Denial, a failed step or a changed target stops the plan. Previously verified steps stay in effect. A note based on a check uses that step’s actual result. Plans can include local checks, public research, starting a known app, notes, memories and reminders. You can also send `/plan /health` followed by `/note pc-report {result}` on the next line in the same message.

Routine monitoring and chat continue in the background. Dots can suggest next steps when disk space runs low, a homelab finding changes or an app routine emerges. Reads run directly. Recurring schedules need approval once. Approved reminders and read-only watches continue on their schedule. Approving a reminder confirms the schedule, not future delivery.

On the desktop, **Settings → Notice routines** samples the active foreground process name at most once a minute. It keeps one encrypted sample per app and hour each day and suggests a routine after three days in the same hour. No window titles, screen contents or keystrokes are collected. Turning it off removes samples. Existing chats, approvals and saved memories are separate. The desktop setting persists across restarts.

With Notice routines and proactive suggestions enabled, Dots also counts successful standalone PC health, running app and homelab checks by day. Routine samples keep only the check type and time. Three days in the past week can trigger a daily schedule suggestion. Approving it enables daily checks. Disabling Notice routines clears both kinds of samples.

A homelab alert can suggest a recheck and a diagnostic note. After plan approval Dots only writes the note if the original issue is still present. A redirect or missing service does not prove recovery.

Rate two different new chat answers with 👍 to suggest a shared style, such as lists, tables, short replies or detailed explanations. Two 👎 ratings on short or long answers can suggest changing length. Dots compares the last 20 matching ratings within 30 days and waits a week between automatic suggestions on the same topic. It never copies a rated answer into instructions.

You can also type “I prefer shorter answers”, “Always use bullet points” or “Always reply in Arabic”. Review the proposed wording in Approvals within five minutes. Only approved preferences guide future Dots chat, and your current request takes priority. Edit them in Windows Memory or forget them on either client.

React with 👎 to a disk, homelab, app routine or daily check suggestion to suppress further suggestions in that category for seven days. Problem alerts, existing plans and schedules stay active. React with 👍 on a suggestion in that category to restore suggestions sooner. Feedback stays local and never authorizes an action.

In Dots chat, try `read D:\Notes\today.txt`, `create empty folder D:\Notes\Work` or `delete file example.txt in D:\Notes`. These exact single-path requests run immediately, including from paired devices. Deletion requests use the Windows Recycle Bin option. No folder deletion, wildcard operations or model-generated file removals. Use a short local text file for previews.

## Connected apps

In #agent, try “check #system-alerts and summarise”, “recap #news and #alerts”, “search #alerts for timeout” or paste a Discord message link. Channel mentions and plain names both work. Public reports include counts, common topics and original message URLs. Use `/dots` for private excerpts or ask in Dots with `/discord summary #channel`. Try `help` for pins, files, polls, reactions, roles, events, permissions and thread listings. Recent checks cover up to 50 messages per readable channel and active thread. For older history use `search #alerts outage after:2025-01-01 page:2`, `messages from @someone yesterday`, `summary #news on:2025-05-01` or `replies to` followed by a message link. Indexed search supports `from:me`, `from:bots`, `from:webhooks`, `mentions:me`, `replies:me` and `pinned:true`. Dates use the desktop’s local time. Each search page covers five results, or up to 25 for summaries and content filters. Repeat the query with a new page number to continue. Archived threads can be listed by parent channel and read by link. Incident matching is approximate. Public posts requested from the app and proactive incident replies still require review.

On Android, open Settings → Connected apps → Notification access. Android grants one broad notification permission. Dots checks the source package first, then forwards previews only from WhatsApp, WhatsApp Business or Outlook if their individual switches are on. Both switches default off. Turn off access in Android Settings to revoke it. Dots retries failed deliveries while the notifications are still active when the phone reconnects or polls in the background. Use **Sync active notifications** to import eligible previews still visible on the phone. Android or the source app can hide content. Code and sensitive-text filtering is best effort. Previews appear as plain text in paired chats and stay out of automatic model history. Explicit replies can include the quoted text. Sharing text to Dots opens an editable draft. Neither feature sends messages through these apps.

Ask about email or WhatsApp on either device to see synced Android previews. The Windows **Recent Outlook mail** action and `/outlook` show up to five phone previews. Only `/outlook desktop` starts classic Outlook to read recent senders and subjects. Dots cannot retrieve dismissed notifications that were never synced.

In **Settings → Discord**, Watch for server problems needs Message Content Intent enabled on your Discord application. It checks new messages and embed text in accessible channels of the configured server using local English and Arabic incident patterns. It skips likely secrets and recoveries, limits alerts to one every two minutes and does not backfill history. It stores the message link, a hash and a proposed reply. Review the linked message before approving. Choose Edit on Android or Edit reply on Windows to revise a Discord draft. Saving keeps the original expiration and requires fresh approval before posting. On approval, Dots checks the original again and posts in #agent with a message link and mentions disabled. Turning monitoring off cancels its pending replies. Ordinary messages cannot issue commands.

## Configuration and devices

The host reads Data\settings.json on startup. Copy settings.example.json there if needed. An empty Listen disables network access. The development PC uses 127.0.0.1 for the emulator. With that emulator running, reconnect the bridge after reboot with `adb -s emulator-5584 reverse tcp:47821 tcp:47821`.

For a physical phone or laptop set Listen to the desktop's Tailscale IPv4 address and restart the host. No firewall rules are created. Install only Windows\Dots.exe on a laptop or Dots.apk on Android 9 or newer. This APK is debug-signed for local testing. On the desktop open Settings → Connected devices → Get code. On the phone, connect to the same tailnet and tap Scan QR code in Dots, or enter the entire line on the other device within two minutes. The desktop still accepts the local emulator over loopback. Do not share this line. The TLS certificate fingerprint and one-use code are both required. Revoke a device from the desktop. Forget the host on Android to clear the encrypted offline cache. Remote devices can control the desktop within the same approval limits. On Android, open Menu → Notifications and allow notifications. Enable Background messages to keep checking while Dots is closed. This shows an ongoing Android notification. The phone checks the paired desktop every 15 seconds in the background and once per minute if disconnected. No cloud push service is used. Android battery restrictions, force stop or network loss can delay delivery. Reopen Dots after restarting the phone.

## Notifications

On Windows, use the bell in the header. Launching Dots again opens the existing tray window. Use `Windows\Dots.exe --tray` to start just the client in the tray. Each device remembers its own switches for replies, reminders, approvals and monitoring alerts. Desktop quiet hours and pause states silence automatic alerts on both devices.

Android also has optional previews, local quiet hours, snooze, a test alert and links to each Android channel for sound and vibration. Matching start and end times mute all day. Quiet time suppresses alerts without replaying them later. Tap an approval notification to open the review screen. Tapping alone never authorizes anything.

The host calls the local AWAC HTTPS gateway at ollama.lab.home.arpa and uses the largest supported loaded model in order of 27B, 9B, 4B. It checks residency before each completion, never requests a load or unload and has no cloud AI fallback. The gateway is authoritative for admission. Set Inference to false for offline checks. Set Games to executable names without .exe. Games, Steam activity and fullscreen apps alone do not pause work. Dots pauses work and local inference at 95% CPU, RAM, committed memory or GPU use, or below MinFreeMB available RAM. During a game this shows as Gaming. Work resumes after five seconds of recovery, even with the game still open. GPU sampling requires Windows GPU engine counters. ObserveApps sets the initial default until changed in Windows Settings. Quiet hours are in desktop local time. Proactive enables background homelab checks every ten minutes. Low disk space is checked separately. Docker Desktop, Kuma and WUD checks are read only. Adjust HealthUrls to your local bindings.

## Limits

This is an independent local preview inspired by [ChatGPT Dots](https://help.openai.com/en/articles/20001530-getting-started-with-your-dot). It supports local chat, bounded recurring checks and reminders, notes, editable memory, local Windows dictation and speech playback, process inspection, switching to an existing window and an approval queue. A window switch can be blocked by Windows focus restrictions. Desktop control does not include arbitrary scripts or general GUI automation. Skills are aliases for predefined reads. There is no hosted browser, unrestricted self-modification or continuous recording. Public search sends the requested topic to English Wikipedia and returns excerpts with source links. Never enter credentials in chat. Sensitive text filtering is heuristic. Chat, task and memory bodies use Windows data protection. Notes, exports and metadata are not encrypted by Dots. Use a private folder.

For Discord, install your own bot with bot and applications.commands scopes in your server. Grant View Channel and Read Message History for channels to monitor. Grant Send Messages and any needed reaction and poll permissions only in #agent. Use the gateway without an interactions endpoint. On the desktop, open **Settings → Discord**. Enter the #agent channel ID or link. Leave the user ID blank for the personal bot owner, or enter your own numeric ID for a team bot. Paste the bot token only in the masked field. Connect registers the server command and starts listening. Disconnect removes the local binding and stops listening. The Discord installation and server command remain on Discord. Paired devices cannot change this connection.

For command-line setup, run `./Connect-Discord.ps1 -Channel CHANNEL_ID -Server SERVER_ID -Owner USER_ID -DataDirectory D:\Dots\Data` in PowerShell, enter the token only at the masked prompt and restart the host. Only the configured owner can ask questions. Use #agent (123456789012345678), reply to Dots, or mention it in an accessible server channel. Enable Message Content Intent even when incident monitoring is off. Public responses go only to #agent, linking the original message when it came from another channel. `/dots` answers one private question without creating a task or adding it to Dots chat. Recent messages, posts, reactions and polls are available through the app with review for changes.

Run Windhawk.ps1 only to generate a review copy of your local Dynamic Island fork. It can show state in Homelab and open Dots with Shift + double-click. It never installs the copy.

## Recovery and build

Use Settings → Connected devices → Back up local data for a same-user database snapshot. Copy Notes and Skills separately. Stop the host before changing versions or restoring files. Pause work, exit the client and stop Dots.Host in Task Manager. Keep the old Data folder intact. Create a new Data folder and copy a backup into it as dots.db, plus the desired settings, Notes and Skills. Backups cancel queued work and invalidate device pairings and pending approvals. Pair again. To roll back, stop the new version and use the earlier binaries with the preserved profile. Never merge database sidecar files across versions.

Windows messages and reactions use [Twemoji 17.0.3](https://github.com/jdecked/twemoji/releases/tag/v17.0.3) graphics by Twitter and other contributors under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

## Windows updates

The Windows client checks hourly while in the tray with no draft. Settings also offers a manual check. The app verifies each executable against the public key embedded in the client. Build.ps1 signs updates with the current Windows account’s local Dots.Update.RSA3072 signing key. Keep that key on the publishing PC. The previous executable remains beside the installed app for recovery.

## Android updates

Install Dots.apk once and pair it. In Dots Settings → App updates → Install permission, allow updates from Dots. With Automatic updates enabled, Dots checks the paired PC when it connects and hourly while connected. Enable Background messages to keep checking when the app is closed. Android may still require confirmation. Check for updates runs a manual check even with automatic updates off.

For a new APK, increment versionCode and versionName in Android/app/build.gradle and run Build.ps1 with the same signing key. The build publishes the APK to Data/updates under its numeric version code. The running host serves the highest code to paired devices without a restart. Dots verifies the download hash, package name, version and signing certificate before installing.

To rebuild from a clean Git checkout use PowerShell 7, .NET 8 SDK, JDK 21, Gradle 8.11.1 and ANDROID_HOME with SDK 35 and build tools 35.0.0. Close running builds first. Run `./Build.ps1` with Gradle on PATH or supply -Gradle with the full path to gradle.bat. The release contains self-contained Windows x64 binaries, the APK, checks, hashes and a source archive from HEAD.
