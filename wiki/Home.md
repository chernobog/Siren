# Siren Wiki

Welcome to the documentation for **Siren**, a modern, cross-platform **Dalamud API 15 (.NET 10)** plugin that announces enemy casting actions via modern HTTP TTS engines on **Windows**, **Linux** (XIVLauncher.Core / Wine / Proton), and **macOS** (XIV on Mac).

## Quick Start

1. In-game, run `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, add:
   ```text
   https://raw.githubusercontent.com/chernobog/Siren/main/repo.json
   ```
3. Click **+** (if shown) and **Save and Close**.
4. Open `/xlplugins`, search for **Siren**, and click **Install**.
5. Run `/siren` to open settings, configure one of the TTS backends, and click **Test Speak**.

## Documentation Guides

- **[TTS Backends](https://github.com/chernobog/Siren/wiki/TTS-Backends)** — Backend comparison table, step-by-step setup for all 6 HTTP TTS providers (Google Cloud, Azure, Polly, ElevenLabs, VOICEVOX / AivisSpeech / SHAREVOX, and OpenAI-Compatible servers such as Kokoro-FastAPI & Speaches / Piper), and raid latency/audio tips.
- **[Cactbot & IINACT](https://github.com/chernobog/Siren/wiki/Cactbot-and-IINACT)** — Cross-platform 1-click `raidboss.js` installer, Cactbot-first priority & preemption, separation gap, stale-cast dropping, and duty/zone filters.
- **[Migrating from ACT.UltraScouter](https://github.com/chernobog/Siren/wiki/Migrating-from-ACT-UltraScouter)** — Callout template tokens, dictionary rule priority, importing `TTSDictionary.*.txt`, and quick tuning from Recent Casts.
- **[Development & Security](https://github.com/chernobog/Siren/wiki/Development-and-Security)** — Building & testing from source, local Dev Plugin setup, automated release & wiki sync workflows, and full security architecture notes.

## Slash Commands

| Command | Action |
| --- | --- |
| `/siren` or `/sirentts` | Open the Siren settings window |
| `/siren toggle` | Pause or resume all automatic TTS (casts, Cactbot bridge, IPC) |
| `/siren casts` | Toggle enemy cast-bar callouts (switch TTS-service-only mode) |
| `/siren stop` | Stop all active TTS playback |
| `/siren speak <phrase>` | Speak a test phrase immediately |
