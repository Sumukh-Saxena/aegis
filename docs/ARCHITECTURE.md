# Aegis Architecture

## Design Goals

- **Lightweight & zero-bloat:** Windows compiles directly with the built-in .NET Framework 4.x `csc.exe` (`windows/bin/Aegis.exe` ~390 KB). Android uses native Android framework views with zero runtime dependencies outside the Android SDK (debug APK ~1 MB).
- **Offline-first:** Both devices maintain their own independent local store (`state.json`, `local.json`, encrypted `secrets.dat`) with atomic temp-file writes, `.bak` rotation, and corrupt-file quarantine/recovery.
- **Generic & adaptive:** No hardcoded courses, timetables, or project names. Capacity, workdays, buffers, thresholds, activity classification rules, and behavioural insights adapt dynamically to the user's own data.
- **Cross-device parity:** Both clients share the same v1 PascalCase JSON schema, last-write-wins (LWW) merger with tombstones (`Deleted = true`), and encrypted envelope format.

## Shared Data Model (v1)

| Entity | Key fields | Synced? |
|---|---|---|
| `TaskItem` | `Title`, `Status`, `ProjectId`, `GoalId`, `Importance` (1–5), `EstimateMinutes`, `DueAt`, `ReminderSentAt`, `Recurrence`, `RescheduleCount`, `LastWorkedAt`, `CompletedAt` | Yes (LWW + tombstone) |
| `ProjectItem` | `Title`, `GoalId`, `Importance`, `Deadline`, `Status`, `BudgetMinutesPerWeek` | Yes |
| `GoalItem` | `Title`, `Importance`, `Horizon`, `TargetDate`, `Status` | Yes |
| `CalendarEvent` | `Title`, `StartAt`, `EndAt`, `AllDay`, `Busy`, `Source` (`manual` / `google`), `CalendarId`, `ExternalId` | Yes |
| `MemoryItem` | `Title`, `Content`, `Category`, `Importance`, `Pinned`, `Source` | Yes |
| `ActivityRecord` | `DeviceId`, `DeviceName`, `AppName`, `Category` (`focus`/`neutral`/`distraction`), `StartedAt` (hour bucket), `Minutes` | Yes |
| `WorkLog` | `EntityType`, `EntityId`, `Title`, `Minutes`, `Note`, `At` | Yes |
| `DecisionRecord` | `Question`, `Context`, `Verdict`, `Confidence`, `Perspectives[]`, `Mode` | Yes |
| `SharedSettings` | Capacity, working days, workday window, buffer, thresholds, briefing schedule, activity rules | Yes (LWW by `UpdatedAt`) |
| `DeviceSettings` | Device name/ID, voice/rate/volume/style, quiet hours, activity toggle, LLM endpoint/model, Google Client ID, sync port/peer URL, briefing delivery dates | Local only (`local.json`) |
| `LocalSecrets` | LLM API key, Google client secret & OAuth tokens, sync passphrase | Encrypted locally (`secrets.dat`: DPAPI on Windows, Android Keystore AES-256/GCM on Android) |

## Core Engines (Mirrored in C# and Kotlin)

1. **`PriorityEngine`**: Scores open tasks deterministically from importance, deadline proximity/overdue days, linked project/goal importance, near project deadline, quick-win estimate bonus, untouched idle days, and `urgent` tag, returning human-readable reasons.
2. **`CapacityEngine`**: Computes day availability from working days, weekday/weekend capacity, busy non-all-day calendar events, and buffer. `BuildPlan` schedules tasks by deadline (clamping overdue tasks to today), priority score, and due time caps, splitting tasks across days and reporting unscheduled/at-risk work. `DetectOvercommitment` compares cumulative due minutes against cumulative free capacity.
3. **`RiskEngine`**: Detects overdue tasks, neglected projects/goals (using work logs, `LastWorkedAt`, `CompletedAt`), and stale tasks without deadlines.
4. **`BehaviorEngine`**: Generic statistical insights: overcommitment, neglect, backlog growth, single-project concentration, repeated rescheduling, important-work avoidance, distraction share, late-night work, and strong-focus reinforcement.
5. **`BriefingEngine`**: Generates Morning, Evening, and Weekly briefings in both structured display text and concise spoken form.
6. **`CommandProcessor` + `DateParser` + `RecurrenceRules`**: Parses natural language commands (`add task`, `complete`, `move`, `delete`, `worked on`, `make ... high priority`, `will take ...`, `add project/goal/event`, `remember that`, `recall`, `forget`, `briefing`, `agenda`, `focus`, `council`, `help`, `stop talking`), handling ambiguity with candidate selection and requiring confirmation before destructive or target-changing mutations.
7. **`CouncilEngine`**: Four deterministic perspectives (Long-term alignment, Capacity and realism, Risk and reversibility, Wellbeing and sustainability), grounded in live state. Optionally appends one OpenAI-compatible LLM advisor voice when enabled.
8. **`ImportParser`**: Imports Markdown checklists, bullet/numbered lists, headings (as project/sections), durations, priorities, and due dates, skipping duplicates inside the project.
9. **`ActivityClassifier` & `ActivityAnalytics`**: First-match case-insensitive substring rules. Windows reads process name + transient window title (never stored) and skips 5+ min idle time. Android uses `UsageStatsManager.queryEvents` per hour bucket (handles screen-off/keyguard, stores only app label + category).
10. **`SyncCodec`, `StateMerger`, `SyncProtocol`, `SyncServer`, `SyncClient`**:
    - Envelope v1: `PBKDF2-HMAC-SHA1` (120,000 iterations, 64 bytes -> 32-byte AES key + 32-byte HMAC key) + `AES-256-CBC/PKCS7` + `HMAC-SHA256` over `"AEGIS1" || salt || iv || ciphertext` (encrypt-then-MAC).
    - Endpoints: `GET /status` (metadata only), `POST /sync` (encrypted bidirectional merge).
    - Both platforms verify against the same deterministic crypto vector in unit tests.
11. **`GoogleCalendarClient` & `GoogleCalendarSync`**: Read-only OAuth 2.0 (`https://www.googleapis.com/auth/calendar.readonly`) using loopback `127.0.0.1` redirect listener with CSRF state check, token refresh, paged Calendar API v3 event sync, and idempotent upsert/tombstone (manual events are never touched).

## Voice Pipeline

- **Input:** Explicit push-to-talk only.
  - Windows: `System.Speech.Recognition.SpeechRecognitionEngine` (single-shot `RecognizeMode.Single`), triggered by toolbar, tray menu, or global `Ctrl+Shift+V`.
  - Android: `SpeechRecognizer.createOnDeviceSpeechRecognizer` (Android 12+, no network fallback), triggered by header button, Now tab button, optional ongoing quick-voice notification, or Quick Settings tile (`QuickVoiceTileService`).
- **Output:** Local/offline voices only (`System.Speech.Synthesis` on Windows; Android `TextToSpeech` excluding `KEY_FEATURE_NETWORK_SYNTHESIS`). Respects quiet hours, device mute/silent/vibrate mode, voice selection, rate, volume, and communication style (`Minimal`, `Professional`, `Direct`, `Strict`, `Calm`).
- **Extensibility:** Android defines `SpeechRecognizerPort`, `WakeWordPort` (`DisabledWakeWord`), and `SpeechSynthesizerPort` so future offline engines or opt-in wake-word detection can be added without modifying commands or persistence.
