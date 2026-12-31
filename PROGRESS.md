# Aegis Progress

Last updated: 2026-12-31 (session 3, completed)

## Completed

- [x] Recovered repository state from session 2 (Windows app complete except overdue-planning bug; Android pure-JVM core + 26 JUnit tests complete; Android app layer/UI still on old voice slice).
- [x] Fixed Windows `CapacityEngine.BuildPlan` overdue-task planning bug in `windows/src/Engine.cs` (overdue deadlines clamped to `today` before sorting and scheduling) and added 4 regression assertions in `windows/tests/EngineSyncTests.cs`.
- [x] Added hourly distraction intervention alert in Windows `MainFormActions.cs` `Timer_Tick` (matches Android behavior, respects quiet hours and mute state).
- [x] Cleaned obsolete temp binaries (`windows/bin/Aegis.VoiceTests.exe`, `windows/bin/corecheck.dll`) and smoke-tested `windows/bin/Aegis.exe` (window opens cleanly with title `Aegis — personal secretary (offline-first)`).
- [x] Fixed `android/app/src/main/java/com/aegis/voice/ActivityAndroid.kt` to use `UsageStatsManager.queryEvents` in the current hour bucket (removed non-existent `INTERVAL_HOURLY`, handles screen-off/keyguard, skips Aegis and `systemui`), plus hourly distraction alert helpers.
- [x] Built Android app layer & background services:
  - `AegisApp.kt`: singleton `LocalStore` with `AndroidSecretBox` (Android Keystore AES-256/GCM), one-time legacy `SharedPreferences` migration, `inline fun withState`, LAN `SyncServer` lifecycle, local IPv4 discovery, quiet hours helper, alarm rescheduler.
  - `SpeechHelper.kt`: extensible `SpeechRecognizerPort`, `WakeWordPort` (`DisabledWakeWord`), `SpeechSynthesizerPort`, offline-only `AndroidSpeechService` (skips network voices, respects rate/volume/style/quiet hours/silent ringer).
  - `QuickVoiceTileService.kt`: Android Quick Settings tile for explicit one-shot push-to-talk (Oppo/ColorOS friendly).
  - `Notifications.kt`: task reminder receiver (`reminderLeadMinutes`, `reminderSentAt`), Morning/Evening/Weekly briefing receiver (`BriefingEngine`), opt-in 15-min `ActivityCheckReceiver` (hourly distraction alerts + daily proactive risk heads-up), `BootReceiver` (`BOOT_COMPLETED` + `MY_PACKAGE_REPLACED`), quick-voice ongoing notification.
  - `AndroidManifest.xml`: `AegisApp`, `INTERNET`, `ACCESS_NETWORK_STATE`, `PACKAGE_USAGE_STATS`, `usesCleartextTraffic="true"` (for AES-encrypted LAN sync & local Ollama), `<queries>` for TTS/speech/browser, `QuickVoiceTileService`, `ActivityCheckReceiver`.
- [x] Built full Android UI matching all 8 Windows tabs (`UiHelpers.kt`, `EntityDialogs.kt`, `MainActivity.kt`):
  - Now, Tasks, Projects & Goals, Calendar (with Google OAuth loopback flow), Plan (7-day capacity plan), Memory (search/CRUD/pin), Activity (Usage Access shortcut, opt-in tracking, rules editor), Insights & Decisions (behavioural insights + local/optional-LLM council).
  - Full Settings dialog (General/Capacity, Briefings, Voice with test button & quick notification toggle, Optional AI & Google, Sync & Encrypted Backup).
  - SAF roadmap import (`ImportParser`), SAF encrypted backup export/import (`SyncCodec`).
  - Removed obsolete legacy Android voice-slice files (`TaskCommands.kt`, `TaskRepository.kt`, `VoicePreferences.kt`).
- [x] Updated documentation: `README.md`, `AGENTS.md`, `docs/ARCHITECTURE.md`, `docs/SETUP_GUIDE.md` (covering Windows install, Android/ColorOS background checklist, voice setup, Google Calendar OAuth, LAN sync & encrypted backups, optional local AI, roadmap import).

## Verification Results

- **Windows core tests** (`windows\build.ps1 -Test`): **459 checks passed, 0 failures** (includes overdue-task planning regression, cross-language crypto vector, loopback sync server/client round-trip, backup/restore, legacy migration).
- **Windows build** (`windows\build.ps1`): `D:\AEGIS\windows\bin\Aegis.exe` — **389,632 bytes** (built cleanly, smoke-tested launching main window).
- **Android unit tests** (`testDebugUnitTest`): **26 tests passed, 0 failures, 0 errors, 0 skipped**
  - `CoreCommandTest`: 7/7
  - `EngineBehaviorTest`: 8/8
  - `GoogleCalendarTest`: 4/4
  - `SyncStoreTest`: 7/7 (same cross-language crypto vector as Windows)
- **Android debug APK** (`assembleDebug`): `D:\AEGIS\android\app\build\outputs\apk\debug\app-debug.apk` — **1,207,646 bytes** (~1.15 MB).

## Known Limitations / Manual Setup

- Google Calendar OAuth and optional LLM live calls require user credentials / a local model server; code paths are implemented and unit-tested offline.
- Android was compiled and unit-tested on JVM; no Android device/emulator was connected for on-device runtime verification.
- Debug APK is signed with the standard Android debug keystore (no release keystore configured).
- Android reminders and briefings use inexact idle-tolerant alarms (`setAndAllowWhileIdle`) without requesting exact-alarm special permission; Oppo/ColorOS battery policies must be configured per `docs/SETUP_GUIDE.md`.
- PBKDF2 with 120,000 iterations takes ~5 s per derivation on this build host (~10 s per LAN sync round-trip); runs asynchronously off UI threads.

## Commands

- Windows build: `powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1`
- Windows tests: `powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1 -Test`
- Android tests + APK: `cmd /c "android\gradlew.bat -p android testDebugUnitTest assembleDebug --console=plain"`
