# Aegis Setup & Operations Guide

## 1. Windows Installation & Usage

1. Build (optional if using the prebuilt executable):
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1
   ```
2. Optional user-level install (Start Menu shortcut + optional background login auto-start, no admin rights required):
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\install.ps1 -AutoStart -BackgroundStart
   ```
   To uninstall (preserving `%AppData%\Aegis`):
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\install.ps1 -Uninstall
   ```
3. Run `D:\AEGIS\windows\bin\Aegis.exe`.
   - Single-instance protection prevents duplicate tray icons.
   - Data is stored under `%AppData%\Aegis\` (`state.json`, `local.json`, DPAPI-encrypted `secrets.dat`, `logs\aegis.log`).
4. **Background / Tray operation:** Closing the window minimizes Aegis to the system tray so scheduled reminders, briefings, activity sampling, auto-sync, and the optional LAN sync server keep running. Right-click the tray icon and choose **Exit** to stop completely.
5. **Sleep/wake & timezone recovery:** Aegis listens to Windows `PowerModeChanged` (Resume) and `TimeChanged` events to re-check missed reminders, recurrence, and pending syncs after wake.
6. **Global push-to-talk shortcut:** Press `Ctrl+Shift+V` from anywhere to open Aegis and trigger one-shot voice recognition.

## 2. Android Installation (Oppo Reno 13 5G / ColorOS)

1. Build the debug APK:
   ```powershell
   cmd /c "android\gradlew.bat -p android assembleDebug --console=plain"
   ```
2. Transfer `D:\AEGIS\android\app\build\outputs\apk\debug\app-debug.apk` to your phone (or run `adb install -r android\app\build\outputs\apk\debug\app-debug.apk` with USB debugging enabled) and install it.
3. App data is stored privately inside Android internal storage (`filesDir`: `state.json`, `local.json`, Keystore-encrypted `secrets.dat`). No cloud backup (`allowBackup="false"`).

### Oppo / ColorOS Background Operation Checklist

ColorOS aggressively kills background apps and delays alarms unless explicitly permitted. After installing on your Oppo Reno 13 5G:

1. **Notifications:** Grant notification permission when prompted (Settings → Apps → App management → Aegis → Notifications → Allow).
2. **Battery optimization:** Settings → Apps → App management → Aegis → Battery usage → enable **Allow background activity** (and **Allow auto-launch** if shown).
3. **Lock in Recents:** Open Recent Apps, tap the menu next to Aegis, and choose **Lock** so "Close All" does not terminate it.
4. **Usage Access (opt-in activity monitoring):** Inside Aegis → **Activity** tab → tap **Grant usage access** → enable Aegis in Special app access. Only app labels and focus/neutral/distraction categories are stored.
5. **Quick Settings Voice Tile:** Pull down the Quick Settings shade → Edit tiles → drag **Aegis Voice** into active tiles. Tapping it opens Aegis for a single push-to-talk command (never listens in the background).
6. **Alarm timing note:** Aegis deliberately does not request exact-alarm special permission; reminders and briefings use Android's idle-tolerant inexact alarms (`setAndAllowWhileIdle`). Under strict Doze or ColorOS sleep modes, reminders may arrive slightly late.

## 3. Voice Feature Setup

### Windows
- **English (India) speech pack:** Open **Settings → Time & language → Speech** and install **English (India)** (`en-IN`) so Aegis auto-selects it (fallback order: `en-IN` → `en-GB` → `en-US` → first installed English recognizer). Also check **Settings → Privacy & security → Microphone** allows desktop apps.
- **Microphone & recognition settings:** In Aegis → **Settings → Voice**, choose your **Recognition engine** (`sapi` or optional `whisper`), **Speech language**, **Microphone**, and **Auto-execute confidence (%)**. Press **Test mic (1.5s)** to verify your live input level bar.
- **Low-confidence / uncertain handling:** Aegis never silently discards low-confidence speech or blindly executes uncertain state-changing commands. Instead, it displays the recognized transcript, confidence score, and alternative candidates in a confirmation dialog where you can edit or pick an alternate before running.
- **Optional local Whisper CLI backend (for stronger Indian English accuracy):**
  1. Download or build [`whisper.cpp`](https://github.com/ggml-org/whisper.cpp) (`whisper-cli.exe` or `main.exe`).
  2. Download a compact local GGML model (for example `ggml-base.en.bin` or `ggml-small.en.bin`). No model is bundled inside `Aegis.exe`.
  3. In Aegis → **Settings → Voice**, switch **Recognition engine** to `whisper`, set **Whisper CLI exe**, **Whisper model .bin**, and **Whisper language** (`en`).
  4. Because Whisper CLI does not emit calibrated per-word confidence scores, Aegis always asks you to confirm/edit Whisper transcripts before running commands.
- **Speech output:** In Aegis → **Settings → Voice**, pick an installed voice, rate (`-10` to `+10`), volume (`0`–`100`), communication style (`Minimal`, `Professional`, `Direct`, `Strict`, `Calm`), and quiet hours (`HH:mm`). Click **Test voice** to verify.
- **Mute awareness:** Speech is suppressed during quiet hours (for non-user-initiated reminders/briefings) and when Windows master waveform output is muted.

### Android
- **On-device speech recognition:** Requires Android 12+ with an offline language pack downloaded (Settings → System / Additional settings → Keyboard & input → Google Voice Typing / On-device speech recognition → download **English (India)** or your preferred language). Aegis **never** falls back to a network recognizer.
- **Confidence & troubleshooting:** Aegis displays the recognized transcript, confidence percentage, and alternative candidates. Low-confidence state-changing commands and unrecognized phrases open a confirmation/edit dialog instead of being discarded or auto-executed. Error messages translate Android error codes into plain troubleshooting advice.
- **Offline TTS voices:** Settings → System → Text-to-speech output → install local voice data. Aegis skips voices flagged `KEY_FEATURE_NETWORK_SYNTHESIS`.
- **Silent/Vibrate & Quiet Hours:** Spoken reminders and briefings are automatically suppressed when the phone is in silent/vibrate mode or during quiet hours.
- **Wake-word:** Disabled by design; Aegis never records audio in the background.

## 4. Google Calendar Integration (Read-Only OAuth)

Aegis requests only `https://www.googleapis.com/auth/calendar.readonly` — it never modifies or deletes Google Calendar events.

### Windows (Desktop OAuth + PKCE)
1. Open [Google Cloud Console](https://console.cloud.google.com/) and create (or pick) a project.
2. Enable the **Google Calendar API**.
3. Configure the **OAuth consent screen** (External → Testing; add your own Gmail address as a test user).
4. Create Credentials → **OAuth client ID** → Application type: **Desktop app**.
5. Copy the **Client ID** and **Client Secret**.
6. In Aegis (**Settings → AI & Google**), paste the Client ID, Client Secret, and Calendar ID (`primary` by default). Secrets are stored encrypted locally with Windows DPAPI.
7. On the **Calendar** tab, click **Connect Google**. Your browser opens for consent using **OAuth 2.0 + PKCE (S256)**, redirects back to `http://127.0.0.1:<port>/` with CSRF state verification, and imports events from your configured window (default: past 7 days to next 30 days).

### Android (Official Google Identity Services `AuthorizationClient`)
Custom URI schemes (`com.aegis.voice:/oauth2redirect`) and loopback redirects are **not supported** by Google for Android OAuth clients. Aegis uses Google's official `AuthorizationClient` API (`com.google.android.gms:play-services-auth:22.0.0`):

1. In the same Google Cloud project, create Credentials → **OAuth client ID** → Application type: **Android**.
2. Enter the package name: `com.aegis.voice`.
3. Add your APK's **SHA-1 signing certificate fingerprint** (for debug builds, run `keytool -list -v -keystore %USERPROFILE%\.android\debug.keystore -alias androiddebugkey -storepass android -keypass android`).
4. No Client Secret or custom redirect URI is needed on Android.
5. In Aegis on Android → **Calendar** tab → tap **Connect Google**. Google Play services handles consent securely and returns an access token for `calendar.readonly`.
6. Background auto-sync runs independently via `BackgroundSyncReceiver` (even when activity tracking and proactive reminders are disabled). If authorization expires or is revoked, Aegis surfaces a reconnect notification and records the error in `LastGoogleSyncError`.

### Important — Google Testing-Mode 7-Day Expiration
- While your Google Cloud OAuth consent screen is in **Testing** publishing status, refresh tokens / grants expire automatically after **7 days**. For long-term unattended use on your personal account, either move the consent screen to **In production** (Google allows unverified personal use with an explicit warning click-through) or reconnect weekly when Aegis surfaces the reconnect prompt.
- Manual events in Aegis are never overwritten or deleted by Google sync. All-day and transparent ("free") Google events are marked non-busy so they do not eat into scheduling capacity.

## 5. Cross-Device LAN Sync & Encrypted Backups

Both Windows and Android can run an encrypted peer-to-peer LAN sync server (no cloud server required).

1. Connect both your Windows laptop and Oppo phone to the same Wi-Fi network.
2. Pick a strong shared **Sync passphrase** and enter the **exact same passphrase** in Settings on both devices.
3. On one device (usually Windows): enable **LAN sync server** (default port `8765`). If Windows Firewall prompts, allow Aegis on **Private networks**.
4. Note that device's LAN IP (shown in Android Settings or via `ipconfig` on Windows), e.g., `http://192.168.1.10:8765`.
5. On the other device: enter that URL in **Peer URL** and tap **Sync now**.
6. **Note on speed:** Key derivation uses PBKDF2-HMAC-SHA1 with 120,000 iterations for security, so each sync round-trip takes ~5–15 seconds depending on hardware. Sync always runs in the background without freezing the UI.
7. **Encrypted backups:** Export/Import `.aegisbackup` files from Settings (or Backup/Restore on Windows). Backups contain all shared state and device preferences (excluding API keys, OAuth tokens, and sync passphrase), protected with your chosen passphrase and HMAC-SHA256 tamper verification. Backups exported on Windows restore cleanly on Android and vice versa.

## 6. Optional Local AI (Ollama / LM Studio)

Aegis works 100% offline with zero AI APIs. If you want optional conversational answers or an extra AI advisor voice in Council mode:

1. Install [Ollama](https://ollama.com/) (or LM Studio) locally and pull a model (e.g., `ollama pull llama3.1`).
2. In Aegis Settings → AI & Google:
   - Enable **optional OpenAI-compatible AI**.
   - Windows Base URL: `http://localhost:11434/v1` (Android on same Wi-Fi: `http://<windows-ip>:11434/v1`).
   - Model: `llama3.1` (leave API key blank for local Ollama).
   - Optionally enable **Add AI advisor voice to Council mode**.
3. The LLM receives read-only local context (top tasks, warnings, capacity, pinned/important memories, recent insights) and cannot mutate state directly. If it is offline or unreachable, all local features continue normally.

## 7. Document & Roadmap Import

Import any Markdown checklist, syllabus, or learning roadmap (`.md` / `.txt`):

```markdown
# Systems Course due 2027-05-15

## Week 1
- [ ] Read chapter 1 (60 min) (high priority)
- [ ] Complete lab setup - 45 minutes due Friday
- [x] Install toolchain
```

Aegis extracts the project title/deadline, section notes, durations, priorities, due dates, and completion status, skipping duplicate titles inside the same project.

## 8. Seven-Day Acceptance-Testing Checklist (Phone + Laptop)

- **Day 1 (Setup & Background):** Run `.\windows\install.ps1 -AutoStart -BackgroundStart`, reboot Windows, confirm Aegis launches silently into tray and no duplicate instance starts. Install `app-debug.apk` on Oppo Reno 13 5G, enable **Allow background activity**, lock Aegis in Recents, and add the **Aegis Voice** Quick Settings tile.
- **Day 2 (Proactive Independence):** Disable activity tracking on Android; confirm proactive daily heads-up and task reminders still fire. Re-enable Usage Access and verify hourly distraction alerts respect quiet hours.
- **Day 3 (Google Calendar + PKCE):** Connect Google Calendar on Windows (and Android with your own OAuth credentials), verify imported events show in Calendar/Plan, confirm manual events are untouched, and note the 7-day testing-mode refresh note above.
- **Day 4 (Recurrence Independent of Completion):** Create a daily recurring commitment without completing Monday's occurrence; verify Tuesday–Sunday still appear cleanly in the 7-day plan with no duplicates after LAN sync.
- **Day 5 (Protected Commitments & Simulation):** Set `MinWeeklyMinutes` on a long-term project, add a large urgent deadline, verify Aegis explicitly reports any protected shortfall. Ask the 6-voice Council (`council: should I take on another project?`) and confirm Contrarian, First Principles Thinker, Expansionist, Outsider, Executor, and Chairman all appear.
- **Day 6 (Voice & Sync Recovery):** Test `Ctrl+Shift+V` on Windows and the Quick Settings tile on Android; confirm offline-only speech and quiet hours suppression. Turn Wi-Fi off, edit a task on both devices, reconnect, and verify encrypted LAN sync converges and records concurrent delete/edit conflicts.
- **Day 7 (Backup & Weekly Review):** Run the Weekly Review on both devices, export an encrypted `.aegisbackup` on Windows, and restore it on Android (and verify secrets/tokens are excluded).
