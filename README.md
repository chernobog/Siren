# Siren

A modern, cross-platform **Dalamud API 15 (.NET 10)** plugin that announces enemy casting actions via modern HTTP TTS engines. Inspired by the enemy-cast callout workflow of `ACT.UltraScouter` + `ACT.TTSYukkuri` from [`anoyetta/ACT.Hojoring`](https://github.com/anoyetta/ACT.Hojoring), without legacy Windows-only TTS dependencies (SAPI5/AquesTalk/VOICEROID), and designed to run smoothly alongside **IINACT** on **Windows**, **Linux** (XIVLauncher.Core / Wine / Proton), and **macOS** (XIV on Mac).

## Installation

1. In-game, run `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, add:
   ```text
   https://raw.githubusercontent.com/chernobog/Siren/main/repo.json
   ```
3. Click **+** (if shown) and **Save and Close**.
4. Open `/xlplugins`, search for **Siren**, and click **Install**.
5. Run `/siren` to open settings, configure a TTS backend, and click **Test Speak**.

### Updating

Dalamud automatically checks the custom repository for new versions (or click **Check for Updates** in `/xlplugins`).

## Highlights

- **Enemy cast tracking & deduplication:** Watches Target, Focus Target, Target-of-Target, and auto-detected Bosses with debounce, mid-cast switching, territory resets, and a **Recent Casts** ring buffer with 1-click **Mute**, **Override**, and **Speak** buttons.
- **Callout formatting & dictionary rules:** Template tokens (`{interrupt}`, `{type}`, `{action}`, `{caster}`, `{target}`), tiered priority (`Action ID` → `Exact Name` → `Regex` with 50 ms timeout), and `ACT.UltraScouter` `TTSDictionary.*.txt` import.
- **Duty & zone filters:** Mute tracking by duty category, High-End Duties only, per-zone territory mute, **Interruptible casts only**, and a 1-click **Apply Cactbot Duty Preset**.
- **6 modern HTTP TTS engines:** OpenAI-Compatible (Kokoro-FastAPI, Speaches/Piper, LocalAI), VOICEVOX / AivisSpeech / SHAREVOX, Google Cloud TTS (with `/v1/voices` dropdowns, pricing hints, Gemini-TTS support, and monthly free-tier usage tracking), Amazon Polly (pure C# SigV4), Azure AI Speech, and ElevenLabs.
- **Cactbot / IINACT integration:** Opt-in loopback-only (`127.0.0.1`) bridge with cross-platform 1-click `raidboss.js` installation, optional **TTS-service-only mode** (disable enemy cast-bar callouts), Cactbot-first priority & preemption, separation gap, and stale-cast dropping before synthesis.
- **Pure managed audio & caching:** `NAudio.WinMM` + `NLayer` WAV/MP3 playback (no Windows Media Foundation / ACM dependency), selectable output device, SHA-256 disk cache, and concurrent in-flight request deduplication. Optional lightweight cast-bar overlay is **OFF** by default.

## Documentation (Wiki)

Full setup guides, tuning options, and security details live in the **[Siren Wiki](https://github.com/chernobog/Siren/wiki)**:

| Guide | Contents |
| --- | --- |
| **[Wiki Home](https://github.com/chernobog/Siren/wiki)** | Quick start and guide index |
| **[TTS Backends](https://github.com/chernobog/Siren/wiki/TTS-Backends)** | Backend chooser table, setup guides for all 6 providers, and raid latency/audio tips |
| **[Cactbot & IINACT](https://github.com/chernobog/Siren/wiki/Cactbot-and-IINACT)** | 1-click `raidboss.js` installer, priority/preemption/timing controls, and duty filters |
| **[Migrating from ACT.UltraScouter](https://github.com/chernobog/Siren/wiki/Migrating-from-ACT-UltraScouter)** | Template tokens, dictionary rule priority, and `TTSDictionary.*.txt` import |
| **[Development & Security](https://github.com/chernobog/Siren/wiki/Development-and-Security)** | Building & testing, Dev Plugin setup, releases/wiki sync, and security notes |

## Slash Commands & IPC

- `/siren` or `/sirentts` — open settings window
- `/siren toggle` — pause/resume all automatic TTS (casts, Cactbot bridge, IPC)
- `/siren casts` — toggle enemy cast-bar callouts (TTS-service-only mode)
- `/siren stop` — stop all active playback
- `/siren speak <phrase>` — test TTS immediately
- Dalamud IPC: `Siren.Speak` (`Action<string>`) and `Siren.Version` (`Func<int>`)

## License

MIT License. See [LICENSE](LICENSE). Inspired by [`anoyetta/ACT.Hojoring`](https://github.com/anoyetta/ACT.Hojoring) (BSD 3-Clause).
