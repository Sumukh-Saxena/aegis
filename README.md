# Aegis

Aegis is a lightweight, offline-first personal secretary for **Windows** and **Android** (designed for your laptop and Oppo Reno 13 5G / ColorOS), with zero mandatory paid APIs and no hardcoded timetables, courses, or projects.

## Capabilities

- **Dynamic commitments:** Tasks, projects, goals, recurring rules (`daily`, `weekdays`, `weekly`, `monthly`, `weekly:MON,WED`), progress logging, and priority scoring with human-readable explanations.
- **Scheduling & capacity:** Multi-day capacity estimation respecting working days, busy calendar events, buffers, deadline caps, task splitting, overcommitment warnings, and overdue-task planning.
- **Neglect & behavioural analysis:** Detects overdue tasks, neglected projects/goals, stale tasks, backlog growth, single-project concentration, repeated rescheduling, avoidance of important work, distraction share, late-night work patterns, and focus strength.
- **Briefings & proactive reminders:** Morning, evening, and weekly briefings (written + spoken), lead-time task reminders, and daily proactive risk heads-ups.
- **Two-way voice (explicit push-to-talk only):** Local/offline recognition and TTS on both platforms, spoken reminders/briefings, verbal task/progress/schedule/memory/council commands, candidate disambiguation, confirmation before changes, configurable voice/rate/volume/style, quiet hours, mute/ringer awareness, Windows tray + `Ctrl+Shift+V`, Android Quick Settings tile + optional quick-voice notification. Wake-word listening stays disabled.
- **Persistent, editable long-term memory:** Create, search, pin, edit, and forget facts, preferences, routines, and constraints.
- **Opt-in activity monitoring & distraction intervention:** Windows process sampling (skips idle time; never stores window titles) and Android `UsageStatsManager.queryEvents` sampling (stores only app label + category), editable rules, and gentle hourly distraction alerts.
- **Google Calendar (read-only OAuth):** Official OAuth 2.0 installed-app flow with loopback `127.0.0.1` redirect and CSRF check; imports events without touching manual events.
- **Cross-device LAN sync & encrypted backups:** Shared v1 PascalCase JSON schema, LWW merger with tombstones, and PBKDF2-HMAC-SHA1 (120,000 iterations) + AES-256-CBC + HMAC-SHA256 encryption. Both platforms verify against the same cross-language crypto test vector.
- **Optional LLM & Decision Council:** Deterministic 4-voice Council mode works completely offline. Optional OpenAI-compatible local AI (e.g., Ollama / LM Studio) can enrich chat and add an AI advisor voice.
- **Document & roadmap import:** Import Markdown checklists/roadmaps with durations, priorities, due dates, and sections.

## Build & Run

### Windows

Requires .NET Framework 4.x (`csc.exe`, built into Windows).

```powershell
# Build executable -> windows\bin\Aegis.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1

# Run core + sync + crypto tests
powershell -NoProfile -ExecutionPolicy Bypass -File .\windows\build.ps1 -Test
```

### Android

Requires JDK 17 and Android SDK (uses the included Gradle wrapper).

```powershell
# Unit tests + debug APK -> android\app\build\outputs\apk\debug\app-debug.apk
cmd /c "android\gradlew.bat -p android testDebugUnitTest assembleDebug --console=plain"
```

## Documentation

- [Setup & Operations Guide](docs/SETUP_GUIDE.md) — installation, **Oppo/ColorOS background checklist**, voice setup, Google Calendar OAuth, LAN sync & backups, optional local AI, roadmap import.
- [Architecture](docs/ARCHITECTURE.md) — shared v1 data model, core engines, crypto envelope, voice pipeline.
- [Agents Guide](AGENTS.md) — conventions and rules for future coding sessions.
- [Progress Log](PROGRESS.md) — recovery state, verification results, and commands.

## Privacy & Limitations

- Speech recognition runs **only** after explicit push-to-talk. Android uses `SpeechRecognizer.createOnDeviceSpeechRecognizer` and never falls back to a network recognizer.
- Activity tracking is **opt-in** and never stores window titles, notifications, or message contents.
- Secrets (API keys, Google OAuth credentials/tokens, sync passphrase) are encrypted locally with Windows DPAPI / Android Keystore AES-256/GCM and never synced or exported in plain text.
- Google Calendar and optional LLM live integrations require user credentials / a local model server; Android reminders use inexact idle-tolerant alarms (no exact-alarm special permission).
