# AGENTS.md — Working Guide for Coding Agents

This file helps any future agent or developer continue work on **Aegis** safely and quickly.

## Architecture Overview

Aegis is an offline-first, cross-platform personal secretary for **Windows** (WinForms on .NET Framework 4.x) and **Android** (native Kotlin framework views, minSdk 26 / targetSdk 35).

Both apps share the **exact same v1 JSON schema** (`PascalCase` field names) and **identical end-to-end encryption format** so `state.json`, backups (`.aegisbackup`), and LAN sync envelopes are byte-for-byte compatible across platforms.

- `windows/src/`:
  - Core (platform-independent, compiled into both `Aegis.exe` and `Aegis.Tests.exe`): `Models.cs`, `TimeUtil.cs`, `LegacyModels.cs`, `LocalStore.cs`, `Sync.cs`, `Engine.cs`, `Behavior.cs`, `Briefing.cs`, `CommandModels.cs`, `DateParser.cs`, `Commands*.cs`, `Council.cs`, `Llm.cs`, `Import.cs`, `Activity.cs`.
  - Platform/UI: `Program.cs`, `MainForm.cs`, `MainFormActions.cs`, `SettingsForm.cs`, `Dialogs.cs`, `Speech.cs`, `AudioOutput.cs`, `ActivityMonitor.cs`, `GoogleCalendar.cs`.
- `windows/tests/`: `CoreTests.cs`, `EngineSyncTests.cs` (no external test runner needed).
- `android/app/src/main/java/com/aegis/voice/`:
  - Pure-JVM core: `Models.kt`, `StateJson.kt`, `TimeUtil.kt`, `LocalStore.kt`, `Sync.kt`, `Engine.kt`, `Behavior.kt`, `Briefing.kt`, `CommandModels.kt`, `DateParser.kt`, `Commands.kt`, `Council.kt`, `Llm.kt`, `Import.kt`, `Activity.kt`, `GoogleCalendar.kt`.
  - Android layer: `AegisApp.kt`, `Secrets.kt`, `ActivityAndroid.kt`, `SpeechHelper.kt`, `Notifications.kt`, `QuickVoiceTileService.kt`, `UiHelpers.kt`, `EntityDialogs.kt`, `MainActivity.kt`.
- `android/app/src/test/java/com/aegis/voice/`: JUnit 4 unit tests using `org.json:json`.

## Hard Rules

1. **No hardcoded timetable, courses, projects, or responsibilities** in application logic. Everything must come from user data and settings.
2. **Offline-first & no mandatory paid APIs.** Core scheduling, briefings, voice, commands, memory, council, and behavioural analysis must work with zero network access and no LLM.
3. **Explicit voice sessions only.** Default to on-device recognition. Transmit audio only to the selected transcription endpoint after the user enables remote transcription, and keep follow-up listening opt-in, bounded, and visible. Never fall back to a network recognizer automatically.
4. **Preserve cross-language compatibility.** Any change to `AegisState` fields, `SyncCodec` crypto parameters (`PBKDF2-HMAC-SHA1 120000 / AES-256-CBC / HMAC-SHA256`), or `StateMerger` LWW semantics must be mirrored on both Windows and Android and pass the deterministic cross-language crypto vector test.
5. **Privacy.** Never store window titles, notification texts, or message contents in activity records; only store app/process label and `focus` / `neutral` / `distraction` category. Keep secrets encrypted (DPAPI on Windows, Android Keystore AES-256/GCM on Android).
6. **Keep `PROGRESS.md` updated** incrementally after each meaningful milestone.

## Commands

- Windows tests: `powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1 -Test`
- Windows build: `powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1`
- Android tests + debug APK: `cmd /c "android\gradlew.bat -p android testDebugUnitTest assembleDebug --console=plain"`
