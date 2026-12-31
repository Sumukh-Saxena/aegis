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

## Measured Deliverables

- **Windows executable:** `D:\AEGIS\windows\bin\Aegis.exe` — **452,608 bytes** (~442 KB)
- **Android debug APK:** `D:\AEGIS\android\app\build\outputs\apk\debug\app-debug.apk` — **1,245,564 bytes** (~1.19 MB)

## Verification Results

- **Android unit tests (`testDebugUnitTest`):** **35/35 passed, 0 failures, 0 errors, 0 skipped**
  - `CoreCommandTest`: 7/7
  - `EngineBehaviorTest`: 8/8
  - `GoogleCalendarTest`: 4/4
  - `SyncStoreTest`: 7/7
  - `UpgradeTest`: 9/9
- **Windows core tests (`windows\build.ps1 -Test`):** **489 checks passed, 0 failures**.
