# Aegis Progress

Last updated: 2026-12-31 (session 4 — Reliability, Intelligence & Autonomy Upgrade)

## Completed in Session 4

- [x] **Phase A (Baseline):** Verified initial clean git state (`32a209d`) and baseline Windows tests (459 checks passing).
- [x] **Phase B (Background reliability & startup):**
  - Windows `Program.cs`: single-instance `Mutex`, `--background` / `--tray` startup flag, global UI + domain crash logging to `%AppData%\Aegis\logs\aegis.log`.
  - Windows `MainForm.cs` / `MainFormActions.cs`: `startInBackground`, `SystemEvents.PowerModeChanged` (wake recovery) and `TimeChanged` (timezone/clock recovery), periodic recurrence materialization and activity retention pruning.
  - Windows `install.ps1`: user-level Start Menu shortcut + optional login auto-start (`HKCU\...\Run`) + clean uninstall (no admin required, preserves user data unless `-PurgeData`).
  - Android `Notifications.kt`: separated proactive risk reminders (`proactiveReminders`) from opt-in activity tracking (`activityEnabled`), added recurrence materialization and retention pruning inside the periodic receiver.
- [x] **Phase C (Google Calendar OAuth + PKCE):**
  - Added PKCE (`S256` code challenge + verifier) to both Windows `GoogleCalendar.cs` and Android `GoogleCalendar.kt` and wired it into both `Connect Google` flows.
  - Added `FetchCalendars` (calendar discovery) and `GoogleSyncBatch` models on Windows, plus periodic auto-Google-sync scheduling in `MainFormActions.cs`.
  - Documented Google Cloud testing-mode **7-day refresh-token expiration** and production publishing in `docs/SETUP_GUIDE.md`.
- [x] **Phase D (Automatic LAN sync & conflict handling):**
  - Added automatic periodic LAN sync with exponential backoff and `LastSyncError` tracking on Windows.
  - Extended `StateMerger` on both Windows and Android to merge `RecurringSeries`, `Contexts`, `RecommendationOutcomes`, and `SyncConflicts`, and to record a `SyncConflict` entry on concurrent delete/edit within 10 minutes.
  - Added concurrency cap (`MaxConcurrentRequests = 4`) to Windows `SyncServer`.
- [x] **Phase E (Recurrence independent of completion, remaining effort, dependencies, protected commitments):**
  - Added `Recurrence.cs` / `Recurrence.kt`: independent `RecurringSeries` materialization with deterministic SHA-256 occurrence IDs (`SeriesId|OccurrenceKey`), `interval`, `startDate`, `endDate`, `paused`/`pausedUntil`, `exceptions`, configurable `missedPolicy` (`skip` | `carry` | `accumulate` | `review`), and automatic legacy `TaskItem.Recurrence` migration.
  - Extended `Models.cs` / `Models.kt` / `StateJson.kt` (backwards-compatible defaults) with `ActualMinutes`, `ConfirmedProgressMinutes`, `RemainingMinutes`, `EarliestStartAt`, `LockedStartAt`, `DependsOn`, `MinSessionMinutes`, `MaxSessionMinutes`, `PrepBufferMinutes`, `Fixed`, `LifeArea`, `ContextId`, `MinWeeklyMinutes`, `PreferredWeeklyMinutes`, `MaxWeeklyMinutes`, `NeglectToleranceDays`, `TemporaryUrgency`, `CommitmentContext`, `RecommendationOutcome`, `SyncConflict`, and memory metadata (`Confidence`, `ObservedAt`, `ValidFrom`, `ValidUntil`, `ReviewDate`, `Archived`, `RelatedEntityId`).
  - Upgraded `Engine.cs` / `Engine.kt`: `RemainingEstimate`, `IsBlocked`, `PruneOldActivities`, `MinSessionMinutes` / `MaxSessionMinutes`, `EarliestStartAt`, and protected weekly allocation boost + explicit `ProtectedViolations` reporting.
- [x] **Phase F (Adaptive capacity & behavioural learning):**
  - Added `Adaptive.cs` / `Adaptive.kt`: conservative, bounded, confidence-gated statistical estimation multiplier (`0.85..1.6`), day-of-week productivity, buffer bump from reschedule rate, and manual override respect (never increases capacity above manual setting).
  - Extended `Behavior.cs` with `Kind`, `Confidence`, `ObservationDays`, and `systematic-underestimation` insight.
- [x] **Phase G (Autonomous secretary, what-if simulation & 6-role Council):**
  - Added `Simulation.cs` / `Simulation.kt`: offline what-if evaluator (`add_project`, `prioritize_urgent`, `add_recurring`, `reduce_hours`, `move_deadline`, `pause_project`) reporting displaced work, deadline risks, protected violations, and opportunity cost without mutating live state.
  - Upgraded `Council.cs` / `Council.kt` to the 6-role structure: **Contrarian, First Principles Thinker, Expansionist, Outsider, Executor, Chairman**.
  - Added `Secretary.cs` / `Secretary.kt`: proactive signal scanner (overlapping calendar conflicts, freed blocks after cancellations, pre-meeting briefings, newly urgent deadlines, approaching neglect, recovery planning for >=3 overdue tasks).
- [x] **Phase H & I (Docs, checklist, builds & tests):**
  - Updated `docs/SETUP_GUIDE.md` with `windows\install.ps1` instructions, Google testing-mode 7-day refresh note, and a **7-day phone + laptop acceptance-testing checklist**.
  - Added `android/app/src/test/java/com/aegis/voice/UpgradeTest.kt` (9 new tests).
  - Updated Council voice assertions in `windows/tests/CoreTests.cs` and `android/app/src/test/java/com/aegis/voice/CoreCommandTest.kt`.

## Final Verification Additions

- [x] **Windows regression tests (`windows/tests/UpgradeTests.cs`):** Added 30 checks covering `RecurrenceEngine` (7 daily occurrences, idempotent re-run, 7-day plan inclusion, missed `skip` policy, legacy migration), remaining effort & blocked dependencies, protected weekly allocation shortfalls, `AdaptiveEngine`, `SimulationEngine`, `SecretaryEngine`, `SyncConflict` detection, and activity retention pruning.
- [x] **Android Google OAuth custom-scheme redirect (`com.aegis.voice:/oauth2redirect` + PKCE `S256`):** Added `<intent-filter>` in `AndroidManifest.xml` and `handleOAuthRedirectIntent` in `MainActivity.kt` so native Android OAuth clients (no client secret) work cleanly alongside Desktop loopback OAuth clients (with client secret).
- [x] **UI exposure for core upgrades:**
  - Windows `Dialogs.cs`: task editor exposes Confirmed Progress and Remaining Override; project editor exposes Protected Minimum Weekly Minutes and Life Area.
  - Windows `SettingsForm.cs`: exposes background Auto-sync toggle, interval (minutes), and Auto Google Calendar sync toggle.
  - Android `EntityDialogs.kt`: task editor exposes Confirmed Progress and Remaining Override; project editor exposes Protected Weekly Minutes and Life Area; Settings dialog exposes Auto-sync toggle and interval.
  - Android `MainActivity.kt`: added "What-if simulate" dialog in the Insights/Council tab.
- [x] **Automatic sync on Android:** `AegisApp.runAutoSyncIfDue()` wired into `ActivityCheckReceiver` with exponential backoff and `lastSyncError` persistence.
- [x] **Manufacturer independence:** All Android background scheduling, usage stats, notifications, and OAuth flows rely solely on standard Android framework APIs; ColorOS guidance in `docs/SETUP_GUIDE.md` is purely optional user-settings advice.

## Targeted Final Correction (Session 4b)

- [x] **Official Android Google OAuth (`AuthorizationClient`):** Removed unsupported custom URI scheme (`com.aegis.voice:/oauth2redirect`). Added `com.google.android.gms:play-services-auth:22.0.0` and `GoogleAuthAndroid.kt` wrapping `Identity.getAuthorizationClient` (`authorizeInteractive` + `tryGetAccessTokenSilent` + `extractAccessTokenFromIntent`), requesting only `calendar.readonly`.
- [x] **Automatic Google Calendar sync on Android:** Added `AegisApp.runAutoGoogleSyncIfDue()` with silent Play Services token lookup, exponential backoff, `lastGoogleSyncError` tracking, and reconnect notification on revocation/expiration. Wired Auto-sync Google Calendar toggle + interval into Android Settings (`EntityDialogs.kt`).
- [x] **Decoupled background sync scheduler:** Added `BackgroundSyncScheduler` / `BackgroundSyncReceiver` (`Notifications.kt`, registered in `AndroidManifest.xml`), completely independent of `activityEnabled` and `proactiveReminders`. Regression test added in `UpgradeTest.kt`.
- [x] **Production `SecretaryEngine` wiring:**
  - Windows `MainFormActions.cs`: called in `Timer_Tick` (15-min throttle, deduplicated per signal/day) and immediately after Google Calendar sync (`OnGoogleFinished`) with previous-event snapshot diffing.
  - Android `Notifications.kt` / `AegisApp.kt` / `MainActivity.kt`: called in `ActivityCheckReceiver`, immediately after Google Calendar sync (`applyGoogleEventsAndScan`), and displayed on the **Now** tab alongside unresolved `SyncConflict` count.
- [x] **UI exposure on both platforms:**
  - Windows `MainForm.cs` / `MainFormActions.cs`: added **What-if simulate** and **Adaptive profile** buttons on the Insights & Decisions tab.
  - Android `MainActivity.kt` / `EntityDialogs.kt`: added **+ Series** recurring series dialog on Tasks tab, **Adaptive** profile dialog on Insights tab, and **Auto-sync Google Calendar** settings.
- [x] **Docs updated:** `docs/SETUP_GUIDE.md` updated with official Android `AuthorizationClient` setup (package `com.aegis.voice` + SHA-1 fingerprint) and decoupled background sync behavior.

## Voice Recognition Fix (Session 4c)

- [x] **Provider-independent Windows voice recognition (`windows/src/SpeechRecognition.cs`):**
  - `ISpeechRecognitionProvider`, `SpeechRecognitionResult`, `SpeechCandidate`, `MicrophoneInfo`.
  - `SpeechHardware` (built-in `winmm.dll`): microphone enumeration, 1.5 s level testing (peak/RMS), and 16 kHz mono WAV recording.
  - `SapiRecognitionProvider`: prefers `en-IN` → `en-GB` → `en-US` → first installed English recognizer (or explicit user selection), loads both `AegisCommands` grammar and `DictationGrammar`, tunes silence/end-of-speech timeouts (`InitialSilenceTimeout = 8s`, `EndSilenceTimeout = 1.2s`, `EndSilenceTimeoutAmbiguous = 1.8s`), collects up to 5 alternates, never silently drops `SpeechRecognitionRejected` results, classifies errors (`microphone`, `language`, `recognition`, `timeout`, `cancelled`).
  - `WhisperCliRecognitionProvider`: optional local `whisper.cpp` CLI backend (`whisper-cli.exe` / `main.exe`) with no bundled model; always requests confirmation because Whisper CLI has no calibrated confidence score.
- [x] **Never discard or blindly execute uncertain speech:** Added `VoiceConfirmDialog` in `windows/src/Dialogs.cs` showing engine, language, microphone, confidence, editable transcript, and clickable alternative candidates. Updated `MainFormActions.cs` to save `LastRecognitionSummary`, show live mic level, and require confirmation whenever confidence is unknown or below `SpeechAutoExecuteConfidence` for state-changing commands (or when parsing returns `Unknown`).
- [x] **Voice settings & diagnostics (`windows/src/SettingsForm.cs`, `Models.cs`):** Configurable recognition engine (`sapi`/`whisper`), language, microphone, **Test mic (1.5s)** with live level bar, auto-execute confidence threshold, Whisper paths/language, and diagnostics showing installed SAPI languages and last recognition result.
- [x] **Android voice audit (`MainActivity.kt`):** Requests device English locale (or `en-IN` fallback), reads `CONFIDENCE_SCORES` and up to 5 alternatives, translates Android `SpeechRecognizer` error codes into plain troubleshooting messages, and opens a confirmation/edit/candidate dialog for low-confidence state-changing or unrecognized commands.
- [x] **Docs updated:** `docs/SETUP_GUIDE.md` covers English (India) speech pack installation, mic level test, optional local Whisper CLI setup, and Android troubleshooting.
- [x] **Local machine diagnostic:** Only `en-US` (`MS-1033-80-DESK`) is currently installed as a Windows SAPI recognizer on this PC; install `en-IN` in Windows Settings → Time & language → Speech or configure optional local Whisper CLI for stronger Indian English accuracy.

## Measured Deliverables

- **Windows executable (verified build):** `D:\AEGIS\windows\bin\Aegis.new.exe` — **491,520 bytes** (~480 KB). Note: `D:\AEGIS\windows\bin\Aegis.exe` was locked by running PID 23908 during this build; close Aegis and replace/rebuild to overwrite `Aegis.exe`.
- **Android debug APK:** `D:\AEGIS\android\app\build\outputs\apk\debug\app-debug.apk` — **3,848,688 bytes** (~3.67 MB, includes `play-services-auth:22.0.0`)

## Verification Results

- **Android unit tests (`testDebugUnitTest`):** **36/36 passed, 0 failures, 0 errors, 0 skipped**
  - `CoreCommandTest`: 7/7
  - `EngineBehaviorTest`: 8/8
  - `GoogleCalendarTest`: 4/4
  - `SyncStoreTest`: 7/7
  - `UpgradeTest`: 10/10
- **Windows core tests (`windows\build.ps1 -Test`):** **489 checks passed, 0 failures**.


## Conversational interaction upgrade

- Added offline conversation sessions on Windows and Android for schedule, availability, next work, workload, productivity, neglect and rescheduling. Typed input and push-to-talk transcripts share the same routing and follow-up context.
- Added optional AI fallback, editable provider presets, model discovery and connection tests. Device settings control daily request limits and which app data goes to the endpoint. Both chat and the Council advisor use those controls.
- Routed the supported AI proposals through the same task and progress engines, with review and confirmation before writing any change.
- Kept recognition push-to-talk and offline, ignored callbacks from cancelled recognition sessions, and added Read reply for typed and spoken conversations.
- Verified model discovery, connection testing, quota backoff and timeouts against local mock endpoints. The Android debug APK built and all 40 unit tests passed.
- Verified the presets against the compatibility docs. [Groq](https://console.groq.com/docs/openai), [Gemini](https://ai.google.dev/gemini-api/docs/openai), [OpenRouter](https://openrouter.ai/docs/api_reference/models), [Ollama](https://docs.ollama.com/api/openai-models), [LM Studio](https://lmstudio.ai/docs/developer/openai-compat).
- Passed all 523 Windows core checks, including the existing cross-platform compatibility checks. Built the upgraded Windows app as windows/bin/Aegis.Conversation.exe because Aegis.exe was in use.


## LLM-native voice and local tools

- Added configurable, consent-gated microphone transcription on both platforms with Groq Whisper Large V3 Turbo and custom HTTPS endpoints. Remote captures are in memory. Local Windows and Android recognition and Windows Whisper CLI remain available.
- Added a bounded conversational tool loop with native function calling and structured JSON, category permissions, opt-in history, and confirmation previews backed by the existing local engines. Added transcript correction, voice diagnostics, and optional one-shot follow-up capture.
- Verified 537 Windows core checks and 42 Android unit tests. Local mock providers covered native tool calls, calendar sharing gates, streamed replies, quota backoff, and timeouts. Transcript fixtures covered incomplete and corrected speech, technical vocabulary, and Hinglish payloads. Physical microphones and live hosted credentials were outside this verification.
- Built the canonical windows/bin/Aegis.exe and the Android debug APK. Installed the Windows file without stopping the existing tray process. Exit Aegis from the tray and relaunch to load this build.

## Voice, intelligence and focus upgrade

- Added Groq setup on Windows and Android with explicit consent for microphone audio and voice transcripts, local Ollama discovery, and native speech fallback. Added validated focus and break proposals to the conversational tool loop.
- Reworked the home screen around the current recommendation, next commitment, pressing issues, and expandable schedules. Focus sessions preserve time through pauses and breaks and log completed time toward the weekly goal. Overrun warnings identify the nearest upcoming responsibility.
- Added progressive, opt-in distraction coaching using local Windows activity classification and Android Usage Access. Audio intervention starts at the spoken-warning stage. Android schedules focus alarms independently of activity monitoring. The system may defer inexact alarms and suppress background home-screen launches.
- Added focus timing regressions on both platforms and a mock Android provider test for quota backoff, local fallback and keeping cloud credentials out of local requests. Physical microphone, live provider and Google OAuth validation require configured accounts and devices.
- Verification passed all 544 Windows core checks and 43 Android unit tests. Built windows/bin/Aegis.exe and android/app/build/outputs/apk/debug/app-debug.apk. ADB reported no attached Android device.

## Groq connectivity and command dashboard correction

- Reproduced a secure-channel failure against Groq with legacy TLS. The existing encrypted key authenticated over TLS 1.2, listed GPT-OSS, Whisper and Orpheus, and returned a live GPT-OSS response. Windows now selects TLS 1.2 and both clients expose sanitized connection, TLS and HTTP failure detail. Groq reasoning uses its completion-token field.
- Validated the installed local Ollama model and a deliberately missing model against the local service. Fallback is opt-in and skips unavailable selections. A real Whisper request transcribed a synthesized spoken fixture. The Orpheus request was rejected because the account requires model terms acceptance, which Settings now reports directly. Physical microphone speech and Google OAuth authorization were outside the live verification.
- Replaced the desktop tab chrome and crowded button strips with a responsive workspace and persistent composer. Android uses the same navy and cyan hierarchy with a compact action menu and system-bar and keyboard insets. Moved Windows Google Calendar credentials into a dedicated settings section and connected it to the Calendar flow.
- Verified Windows focus start, pause, resume, finish and persisted completion in an isolated profile. The WinForms transcript received a live Groq reply. Passed all 544 Windows core checks and 43 Android unit tests. Rebuilt the canonical executable and debug APK.
- Inspected the rendered Windows dashboard at 1120×760 and 560×440. Inspected Android at 1080×2400 and at 720×1600 with 120% font scale, and corrected navigation-bar overlap and a wrapped focus-menu label. The emulator exercised typed offline input, focus controls and the microphone permission prompt.

## Continuous voice capture and dashboard polish

- Windows now queues four WinMM buffers before starting the microphone and reuses them in order. The capture loop uses completion events, detects stalled devices separately from quiet audio, and releases prepared buffers before freeing memory. The microphone meter runs without making a transcription request.
- Voice turns no longer use confidence thresholds to block transcripts. Existing confirmation remains in place for local voice mutations and validated AI proposals. Windows and Android stop speech before listening and avoid an audible capture cue getting into the recording.
- Replies speak automatically. Voice mute preserves the configured output level, and speed and volume apply to cloud or native playback. Added explicit session states, an upcoming-commitment countdown, a revised dashboard layout, and Windows tray actions.
- Windows returned capture buffers from the default device and both enumerated inputs in separate 1.5-second local checks. The Android emulator returned about 1.47 seconds through the new Settings microphone test. Both local checks measured silence, so human speech at a physical microphone remains unverified.
- Native Windows SAPI playback reported completion. Live Groq authenticated, discovered the configured models, answered an app conversation and transcribed synthesized speech. Orpheus continued to return the model terms acceptance requirement. The local Ollama service reported the selected chat model and correctly rejected a deliberately missing model.
- Inspected Windows at 1120×760 and 560×440, and Android at 1080×2400 and 720×1600 with 120% font scaling. All 544 Windows checks and 43 Android tests passed. Rebuilt the canonical executable and APK.
- A combined Windows smoke test transcribed a synthesized question with live Whisper, routed it through the app to live Groq reasoning, and completed automatic reply playback through native fallback after Orpheus declined access. The fallback runs on the audio caller context so its completion clears the Speaking state.

## Calendar and cross-device configuration verification

- Confirmed that the existing architecture needs Google Calendar API and two OAuth clients in the same project. Firebase runtime services and billing are unnecessary. Extracted the signing fingerprints from the built APK and documented exact project, OAuth, consent, and automatic sync steps in the setup guide.
- Google Cloud configuration could not be changed from this session. The signed-in Firefox console was unavailable to browser automation, and this machine had no configured Google Cloud CLI authorization or Aegis Calendar OAuth client.
- Patched Windows Calendar to fetch and apply the configured event window, preserve the fetched calendar identity, and retain sync errors. Both clients now reject an incomplete paginated result before the importer can mistake omitted events for deleted events.
- Independently imported Google events with the same calendar and external ID now merge as one event on LAN sync. The newest timestamp still wins and each existing local event keeps its ID. Android keeps the background receiver open until both LAN and Calendar operations finish.
- Passed an encrypted loopback exchange between the Android client and a Windows server using disposable profiles. Both seed tasks reached the Windows store, and the newer independently imported Calendar event replaced its older state as a single logical event.
- Windows passed 547 core checks and Android passed 44 unit tests. The final APK installed and ran on the emulator, where Android registered the Aegis activity wakeup alarm. This does not verify physical-device reminder delivery or authenticated background Calendar sync.
- Live Groq reasoning and Whisper on synthesized speech passed. Orpheus still requires account-level model terms acceptance. The existing qwen3:4b selection was discovered, but timed out in both an OpenAI-compatible probe and a short native request, even with thinking disabled and a 2K context. No model download or provider setting change was made.
- The rebuilt Windows app passed an isolated focus start, pause, resume and finish workflow and received a live Groq reply. Engine suites covered rescheduling, capacity, overcommitment and distraction analysis.

## OAuth and voice follow-up

- Reviewed the pending Calendar and LAN changes. Windows now validates the initial Calendar fetch and requires a new offline refresh token before replacing saved credentials. This prevents a failed reconnect from pairing a newly authorized account with the previous account's refresh token.
- Windows passed a real loopback OAuth callback with a synthetic code, a read-only PKCE request check, and a Calendar event refresh in an isolated profile. Live OAuth still requires access to the Google project and account consent. The supported browser timed out on Google Auth Platform and the Windows profile had no configured Calendar client.
- Retested Groq with the saved key. Live reasoning and Whisper passed; Orpheus returned HTTP 400 for unaccepted model terms. No terms, credentials, or billing settings were changed.
- Isolated Ollama 0.40.26 logs showed a 109-second GPU bootstrap before selecting CUDA on the RTX 3050. A cold request expired in the scheduler before generation. The setup guide documents the startup delay, and the selected local model and provider settings were preserved.
- The rebuilt Windows app completed the short synthesized-speech turn through live Whisper and Groq, then played the reply through native speech. The Android build and 44-test suite were current. No live Calendar grant or Orpheus waveform was obtained.
- The long Ollama probe also timed out at 120 seconds during model load or warm-up. CUDA had accepted all model layers, so the measured blocker is runner startup, rather than model discovery or absence of the installed model. The isolated diagnostic server was stopped.

## Settings tab rendering correction

- Attached the missing `TableLayoutPanel` to the Focus, Briefings, Voice, AI, Calendar, Transcription and Sync pages in Windows `SettingsForm.cs`, and corrected the Sync validation tab index from Calendar (6) to Sync (7).
- Verified all eight settings tabs render with visible, scrollable content and completed a 28-field save/reload round trip covering shared settings, device settings and encrypted secrets. Audited the Android settings dialog: its single `ScrollView` already contains every field.
- Rebuilt `windows/bin/Aegis.exe` and passed 547 Windows core checks plus the Android unit test suite.

## Grounded calendar conversations and Android package

- Added inclusive date-range Calendar tools that combine actual local events, dated tasks, and project deadlines under the existing per-category sharing controls. Calendar answers distinguish failed sync, lack of a successful sync, and dates outside the import window from an empty local result.
- Added offline week and month range parsing and follow-ups. A live Groq smoke test used the schedule tool across two consecutive weeks, returned the supplied event/task/project records for the correct week, and surfaced a synthetic sync failure.
- Reviewed Microsoft Emily, Piper Cori, and Groq Orpheus. Set Autumn as the default for new Orpheus setups and preserved persisted voice choices, native fallback, and explicit voice preview.

- Fixed Orpheus WAV streams with open-ended RIFF and data lengths. Live Groq Autumn audio reached the Windows cloud player and completed playback. Both platforms include a regression test for the streamed header.
- Visited all eight settings sections on Windows and on the Android emulator. Verified Android focus start, pause, resume, and finish. A minimized Windows instance delivered and recorded a synthetic reminder, and the emulator registered the Android background alarm.
- Live Google Calendar sync remains pending OAuth consent. Physical Android installation, live Android Groq voice, reminder delivery under Android background restrictions, and real-use distraction interventions remain unverified. Earlier LAN sync verification used Windows and the Android emulator on this host.
- Rebuilt both applications. The signed Android 8+ package installed as an in-place update and launched on the emulator. The transferable file is `android/app/build/outputs/apk/debug/Aegis.apk`.

## LLM-first secretary

- Routed typed requests and permitted voice transcripts through the same provider and tool loop. The configured primary is tried before a healthy installed Ollama model, with the existing deterministic engine available offline. Microphone, transcription and context sharing settings still control what leaves the device.
- Added availability, activity and pending reminder queries using the existing engines. The tool loop supports several read operations and one pending change, sends validated results back to the provider, and leaves writes to the existing local confirmation dialog. Follow-up history records the actual confirmation outcome when history sharing is enabled.
- Added a same-provider JSON retry when the first native tool request returns HTTP 400 or 422. The regression test exercises a real local HTTP exchange, mixed reads and a write proposal, and confirms the preview leaves state unchanged. Background monitoring and notification triggers remain local.
- Windows passed 552 core checks and Android passed 47 tests. A live Groq smoke test read reminders and availability and staged a synthetic task without saving it. A separate attempt hit HTTP 429. The Windows executable and signed Android APK were rebuilt. A live Android microphone-to-Groq turn and a healthy Ollama conversation were not verified in this pass.
