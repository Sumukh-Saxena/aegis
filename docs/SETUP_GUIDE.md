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

### Transfer and verify Aegis.apk

Use the named, debug-signed APK at `android/app/build/outputs/apk/debug/Aegis.apk`. After `assembleDebug`, copy `app-debug.apk` to that name. Renaming the file preserves its signing certificate. Transfer the APK itself to the phone, open it from Files, and allow that source to install apps if prompted. The minimum supported Android version is 8.0 (API 26).

For a USB or emulator test, run `adb install -r Aegis.apk`. If Android reports a signature mismatch, get an APK signed with the same key as the installed Aegis build. If the original key is unavailable, export an encrypted backup before replacing that installation. A copy that arrives damaged or incomplete should be transferred again and checked with `Get-FileHash -Algorithm SHA256 Aegis.apk` and `apksigner verify --verbose --print-certs Aegis.apk`. [Android adb installation](https://developer.android.com/tools/adb#move)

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

## 4. Google Calendar (read-only)

Use the **existing Aegis Firebase/Google Cloud project**. Calendar uses the Google Calendar API and Google OAuth. LAN sync connects the devices directly. These paths require no Firebase app SDK, database, hosting, service account, or billing account.

### Google Cloud project setup

1. Open [Google Cloud Console](https://console.cloud.google.com/) and select the existing Aegis project in the project picker. In the [Google Calendar API library](https://console.cloud.google.com/apis/library/calendar-json.googleapis.com), click **Enable** if necessary.
2. Open [Google Auth Platform](https://console.cloud.google.com/auth/overview). In **Branding**, set the app name to **Aegis** and use your own email for user support and developer contact.
3. In **Audience**, select **External** and leave the app in **Testing** for a personal Google account. Under **Test users**, add the Google account you will authorize on the laptop and phone. For a Workspace-only project, use **Internal** if the account is in that organization and its policy allows Calendar access.
4. In **Data Access**, add `https://www.googleapis.com/auth/calendar.readonly`. Aegis imports events and never modifies events in Google Calendar. [Google consent and scopes guide](https://developers.google.com/workspace/guides/configure-oauth-consent)
5. In [Clients](https://console.cloud.google.com/auth/clients), create or reuse the two client types below. [Google OAuth client guide](https://developers.google.com/workspace/guides/create-credentials)

### Windows client and consent

1. Select **Desktop app** and name it **Aegis Windows**. Use this client type for the app's loopback PKCE redirect.
2. Copy the Desktop client ID and secret directly into Aegis **Settings → Calendar**. Keep the Calendar ID as `primary` for your main calendar. Aegis stores the secret and tokens locally with DPAPI. Keep downloaded OAuth JSON out of the repository.
3. Open **Workspace → Calendar → Connect Google**, select the test account in the browser, and grant read-only access. The callback returns to Aegis on `127.0.0.1`. Verify the event list and last successful sync time.
4. To enable unattended refresh, turn on **Automatically sync Google Calendar periodically** in Settings. Keep Aegis running in the tray. Windows can refresh while the machine and app are running.

### Android client and consent

1. In the same project, create an **Android** client named **Aegis Android Debug** with package name `com.aegis.voice` and this debug APK's SHA-1 fingerprint:

   - SHA-1: `85:29:3D:E1:2F:B4:52:AA:2E:6E:85:E7:3B:6B:5D:FC:44:7D:8B:B9`
   - SHA-256: `93:C3:09:CE:83:E9:FE:8E:BE:46:72:31:39:C6:86:2B:F2:E7:BB:48:3B:B2:8D:AB:78:03:B8:5E:AC:65:D5:75`

   The SHA-1 is the Google Auth Platform Android client input. The SHA-256 identifies the same signing certificate if another Google project screen requests it. Do not register a certificate from a different build. To confirm a replacement APK, run `apksigner verify --print-certs android/app/build/outputs/apk/debug/app-debug.apk` using Android SDK Build Tools.
2. Install the matching APK, ensure Google Play services and the test account are present, then open **Calendar → Connect Google** and approve the request. Android obtains tokens through Google Play services AuthorizationClient. No Desktop secret, redirect URI, or `google-services.json` belongs in the APK.
3. Enable **Auto-sync Google Calendar in background** in Android Settings. Verify the last successful sync after leaving Aegis, allowing for Android alarm batching. Keep notifications allowed if you want reminders and reconnect alerts. For ColorOS background settings, see the checklist above.

For an external app in Testing, Google generally expires offline grants after seven days when Calendar scope is used. Reconnect when Aegis asks. The app's cancellation and retry behavior can be checked by moving an event in Google Calendar, refreshing both devices, and confirming the old slot is freed, the updated slot blocks capacity, and LAN sync shows the event once. [Google token expiration](https://developers.google.com/identity/protocols/oauth2#expiration)

## 5. Cross-Device LAN Sync & Encrypted Backups

Both Windows and Android can run an encrypted peer-to-peer LAN sync server (no cloud server required).

1. Connect both your Windows laptop and Oppo phone to the same Wi-Fi network.
2. Pick a strong shared **Sync passphrase** and enter the **exact same passphrase** in Settings on both devices.
3. On one device (usually Windows): enable **LAN sync server** (default port `8765`). If Windows Firewall prompts, allow Aegis on **Private networks**.
4. Note that device's LAN IP (shown in Android Settings or via `ipconfig` on Windows), e.g., `http://192.168.1.10:8765`.
5. On the other device, enter that URL in **Peer URL** and tap **Sync now**. Enable automatic LAN sync on the device that should initiate periodically. Aegis syncs Aegis data over your private network, and each device authorizes Google Calendar separately if you want direct refresh on both.
6. **Note on speed:** Key derivation uses PBKDF2-HMAC-SHA1 with 120,000 iterations for security, so each sync round-trip takes ~5–15 seconds depending on hardware. Sync always runs in the background without freezing the UI.
7. **Encrypted backups:** Export/Import `.aegisbackup` files from Settings (or Backup/Restore on Windows). Backups contain all shared state and device preferences (excluding API keys, OAuth tokens, and sync passphrase), protected with your chosen passphrase and HMAC-SHA256 tamper verification. Backups exported on Windows restore cleanly on Android and vice versa.

## 6. Conversational AI and voice

Start a voice session from **Mic**, the Windows tray action or hotkey, or the Android tile. The app gives a capture cue and shows when the microphone is active. Press the voice button again to cancel. Under **Actions**, **Read reply** repeats the last response, **Edit transcript** lets you correct what Aegis heard, and **Voice diagnostics** shows the provider, microphone, recognition time, AI time, intent, tools, and errors for the current session.

### First launch

1. In the setup wizard, choose **Apply Groq defaults** and paste your existing key into the masked field. Save it separately on each device. Aegis stores it with DPAPI on Windows and Android Keystore protection on Android. The same key can authorize Groq reasoning, transcription and speech.
2. Run the reasoning test, explicitly allow remote microphone audio, then record a short phrase. Enable cloud voice if you want to test an Orpheus voice. The defaults are `openai/gpt-oss-120b`, `whisper-large-v3-turbo` and `canopylabs/orpheus-v1-english`. Select `openai/gpt-oss-20b` for lighter reasoning. Replies over the Orpheus input limit use the native voice. [Groq transcription](https://console.groq.com/docs/speech-to-text), [Orpheus voices and limits](https://console.groq.com/docs/text-to-speech/orpheus).
3. Optionally start Ollama on your laptop and install `qwen3:4b` in Ollama. In Aegis, enable local fallback and detect installed models at `http://localhost:11434/v1`. Aegis only connects to a fallback on the same device. It stays usable on your phone through Groq or the offline engines when the laptop is off. [Ollama qwen3:4b](https://ollama.com/library/qwen3:4b).
4. For calendar authorization and device sync, follow the Google Calendar and LAN sync sections above. Enable notification permission on Android for reminders, and grant Usage Access separately if you want distraction coaching.

### Focus and distraction coaching

Use **Do this now** to see one recommended action and start a focus session. Pause, take a break, resume or complete the session from the home screen. Completing a session records elapsed focus time and refreshes the recommendation. **Next commitment** and **Pressing issues** surface upcoming work, and the **Today** and **This week** sections expand for more detail.

In **Focus & Distraction Coaching**, set a weekly focus goal and opt into progressive intervention. Start with app rules for sites or apps that reliably distract you. Windows can classify browser activity from the foreground window title locally and discards titles from activity records. Android Usage Access reports app-level activity. Use focus rules or a timed break for legitimate use when the platform cannot distinguish the content.

Interventions escalate from a notification to a direct warning and then speech if **Speak reminders** is enabled. Final-stage restriction is optional. Windows can minimize the foreground app. Android may suppress a home-screen launch from the background. Android also batches alarms based on battery state and system policy, so background intervention and overrun reminders can arrive after their requested time.

### Check the microphone and voice separately

- Windows **Voice > Test mic (1.5s)** and Android **Speech transcription > Test microphone locally** report whether the microphone delivers audio. These checks do not upload any recording. Check the input device and level if the meter stays at zero.
- After the local test, enable remote transcription and use **Record and transcribe a test phrase** to check the microphone and Whisper together. Enable voice transcript sharing with the reasoning provider if you want Groq to interpret what you say.
- **Preview voice** tests playback. Configure speed and volume in Voice settings or use **Actions > Mute voice** to silence replies without changing the configured level. **Stop speech** interrupts playback. Pressing Mic stops playback before capture begins.
- Aegis speaks conversational replies automatically. Reminder and focus speech follow the reminder setting and quiet hours. Cloud voice is optional and falls back to the native device voice.

### Voice selection

New Groq voice setups use **Autumn**, a feminine English Orpheus voice available on Groq's free plan. Existing voice choices are retained. Select `autumn` in **AI & Voice** and use **Preview voice** to evaluate it. Groq does not specify an Irish accent for this voice, and account-level model terms must be accepted before synthesis. Aegis uses native speech when cloud synthesis is unavailable. [Groq Orpheus](https://console.groq.com/docs/text-to-speech/orpheus) · [Groq free-plan limits](https://console.groq.com/docs/rate-limits)

Microsoft Azure Speech **Emily** was the closest documented Irish-English feminine voice reviewed. Azure lists a free F0 tier, which uses a separate Azure Speech resource. Piper Cori is an offline British-English option that requires a local runtime and voice model. Aegis uses the existing Groq and native paths to keep setup and device load low. [Microsoft voice announcement](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/azure-ai-speech-text-to-speech-feb-2025-updates-new-hd-voices-and-more/4387263) · [Azure Speech pricing](https://azure.microsoft.com/pricing/details/speech/) · [Piper Cori publisher files](https://huggingface.co/rhasspy/piper-voices/tree/main/en/en_GB/cori)

### Choose speech transcription

- Windows defaults to Windows SAPI. The Voice tab also supports a local Whisper CLI executable and model. Use a multilingual model with language **auto** for mixed-language speech.
- Android defaults to on-device speech recognition on supported Android versions. Install the device's offline language pack to use it. Output uses the installed offline voice selected in Settings.
- To use remote transcription, explicitly enable audio sharing in **Transcription** on Windows or **Speech transcription** on Android. Choose **Groq Whisper Large V3 Turbo** or supply a compatible HTTPS transcription endpoint and model. Leave the language blank for automatic detection. Vocabulary hints go to the selected endpoint with the recording. [Groq transcription documentation](https://console.groq.com/docs/speech-to-text)
- Set a dedicated transcription key, or explicitly allow key reuse when both URLs point to Groq. **Record and transcribe a test phrase** on Windows or **Record and transcribe a test phrase** on Android uses the microphone and selected endpoint. Remote audio stays in memory in Aegis. Local Whisper uses a temporary WAV and removes it after processing.
- Set a recording timeout and a daily transcription limit. An optional 4–15 second follow-up capture starts once after a successful spoken reply while Aegis has focus. The default is off. Review uncertain transcripts and use the microphone again to retry after an error.

### Diagnose Groq and Ollama

- Use `https://api.groq.com/openai/v1` as the Groq reasoning base URL. **Test connection** checks the key, lists models available to the account, and sends a short request to the selected model. Windows uses TLS 1.2.
- **HTTP 401** means the key is missing or rejected. **HTTP 403** indicates an access or permission problem. **HTTP 404** indicates a missing endpoint or model. DNS, TLS, certificate and connection errors are reported separately from HTTP responses.
- Test Whisper in **Transcription** on Windows or **Speech transcription** in Android Settings. Test Orpheus separately with **Test cloud voice**. If Groq reports that Orpheus terms are required, open [Groq Console models](https://console.groq.com/docs/models) and review the model’s terms before retrying. Native synthesis is available without cloud voice.
- Use **Check installed Ollama models** to find compatible chat models on the device. Aegis checks that the selected model is installed before falling back. If the local server is stopped or the model is absent, Aegis skips it and continues with offline commands when they can handle the request.

If Ollama discovers `qwen3:4b` but generation times out, start Ollama before relying on fallback and run a short prompt in the Ollama app. Model listing can succeed while GPU discovery and model loading are still in progress. In a diagnostic run on this RTX 3050, GPU discovery took about 109 seconds and Ollama selected CUDA, well beyond Aegis's 15-second request deadline. If a warm request still stalls, check the Ollama runner logs and keep the offline engine available. Reinstalling the model is unnecessary when the same model is already installed and the runner is still probing hardware.

### Choose conversational reasoning

- In **AI & Voice**, enable optional AI and choose a preset or enter a custom OpenAI-compatible base URL and model. **Discover models** lists models where supported. **Test connection** sends a fixed test message using the selected model.
- The reasoning provider is independent of transcription. Turn on **Allow the reasoning provider to receive voice transcripts** to use it for speech. The Android app can contact hosted providers directly.
- **Minimal context** is enabled by default. Turn it off and choose the data to share with individual tools. **Include recent conversation turns** separately enables a bounded in-memory history. Changing Settings clears that history.
- Enable **Use native function calling** for compatible models. Structured JSON mode supports models without native function calling and can stream replies. The app limits the number of tool rounds and previews task creation, progress, rescheduling, work blocks, recurring pauses, and memory changes before saving them.
- The conversational daily limit counts each model request, including tool round trips. Rate-limited providers wait before accepting more requests. Aegis keeps offline features available and leaves the selected provider and model in your control.

### Calendar questions and follow-ups

Ask about this week, next week, a specific date range, or upcoming months. Aegis reads actual events and dated task and project deadlines that are shared with Groq. In AI settings, turn off **Minimal context** and enable the data categories you want Groq to use. Enable **recent conversation history** for follow-ups that refer to the previous answer. The local conversation path also understands week and month ranges and explicit ISO date ranges.

An empty local result may accompany a failed sync, a missing Google authorization, or a range beyond the imported window. Check the Calendar status before treating an empty result as availability. Large matching lists show the number of records and allow you to narrow the range.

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
- **Day 6 (Voice & Sync Recovery):** Test `Ctrl+Shift+V` on Windows and the Quick Settings tile on Android; confirm on-device speech in local mode, the capture indicator and cancel action, and quiet-hours suppression. Turn Wi-Fi off, edit a task on both devices, reconnect, and verify encrypted LAN sync converges and records concurrent delete/edit conflicts.
- **Day 7 (Backup & Weekly Review):** Run the Weekly Review on both devices, export an encrypted `.aegisbackup` on Windows, and restore it on Android (and verify secrets/tokens are excluded).
