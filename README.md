# Siren

A modern, cross-platform **Dalamud API 15 (.NET 10)** plugin that announces enemy casting actions via modern HTTP TTS engines. Inspired by the enemy-cast callout workflow of `ACT.UltraScouter` + `ACT.TTSYukkuri` from [`anoyetta/ACT.Hojoring`](https://github.com/anoyetta/ACT.Hojoring), without legacy Windows-only TTS dependencies (SAPI5/AquesTalk/VOICEROID) and designed to run smoothly alongside **IINACT** on Windows, Linux (Wine/Proton), and macOS.

## Features

- **Enemy Cast Tracking & Deduplication**
  - Watches **Target**, **Focus Target**, **Target-of-Target**, and **auto-detected Bosses** (configurable HP multiplier + minimum absolute HP floor).
  - Deduplicates entities appearing in multiple sources (merging source flags), detects back-to-back identical casts via cast-time resets, handles mid-cast switches immediately, and enforces a configurable debounce window.
  - Resets tracked state cleanly on territory changes.
  - Maintains a **Recent Casts** ring buffer with one-click **Mute**, **Override**, and **Speak** test buttons.
- **Callout Formatting & Dictionary Rules**
  - Customizable template tokens: `{interrupt}`, `{type}`, `{action}`, `{caster}`, `{target}`.
  - Tiered rule priority: **Action ID** → **Exact Name** → **Regex** (with explicit 50 ms ReDoS timeout protection).
  - Supports **ACT.UltraScouter `TTSDictionary.*.txt`** import (comments `#`, tab/space delimited, quoted fields, key-only = mute).
  - Strips control and Unicode BiDi override characters from untrusted strings before display or speech.
- **6 Modern HTTP TTS Engines**
  1. **OpenAI-Compatible** (`/v1/audio/speech` — presets for **Kokoro-FastAPI**, **Speaches/Piper**, **OpenAI**, plus LocalAI)
  2. **VOICEVOX / AivisSpeech / COEIROINK** (`/speakers`, `/audio_query`, `/synthesis`)
  3. **Google Cloud Text-to-Speech** (`X-Goog-Api-Key` header or OAuth Bearer token; never puts keys in URL query strings)
  4. **Amazon Polly** (pure C# AWS SigV4 signing; PCM wrapped to WAV or MP3)
  5. **Azure AI Speech** (XML-escaped SSML with prosody controls)
  6. **ElevenLabs** (MP3 or PCM wrapped to WAV)
- **Pure Managed Audio Playback & Caching**
  - Uses `NAudio.WinMM 3.4.0` + `NLayer.NAudioSupport 3.1.1` for 100% pure managed WAV and MP3 decoding (no Windows Media Foundation / ACM codec dependency under Wine/Proton/CrossOver).
  - Selectable output audio device (`System Default` or any enumerated WaveOut device), volume control, **Overlap** vs **Sequential Queue** playback, and **Stop All**.
  - **SHA-256 keyed disk cache** with atomic writes, symlink rejection, bounded reads, configurable LRU eviction, and concurrent **in-flight request deduplication** so simultaneous identical casts don't double-bill cloud APIs.
  - Clean `IAudioPlayer` abstraction ready for Dalamud's upcoming native `IAudioProvider` service once it ships in a future API release.
- **Optional Lightweight ImGui Cast-Bar Overlay**
  - **OFF by default** so it stays out of the way if you already use IINACT overlays.
- **Commands & IPC**
  - `/siren` or `/sirentts` — open settings window
  - `/siren toggle` — pause/resume tracking
  - `/siren stop` — stop all active playback
  - `/siren speak <phrase>` — test TTS immediately
  - Dalamud IPC: `Siren.Speak` (`Action<string>`) and `Siren.Version` (`Func<int>`)

## Installation

### Option 1: Custom Dalamud Plugin Repository

1. Push a `v0.1.0.0` tag (the included `release.yml` workflow builds `Siren.zip`, creates a GitHub Release, and updates `repo.json`).
2. In-game, run `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
3. Add the raw `repo.json` URL:
   ```text
   https://raw.githubusercontent.com/chernobog/Siren/main/repo.json
   ```
4. Save and install **Siren** from `/xlplugins`.

### Option 2: Local Dev Plugin

Add the built `Siren.dll` directory under `/xlsettings` → **Experimental** → **Dev Plugin Locations**.

## Setting Up the 6 Modern HTTP TTS Backends

Open Siren with `/siren`, go to the **TTS Engine** tab, select your **TTS Provider**, and configure it as shown below.

> **Transport security note:** Remote TTS endpoints require **HTTPS**. Plaintext **HTTP** is allowed for loopback (`127.0.0.1`, `localhost`, `::1`) when **Allow HTTP for localhost / loopback** is enabled, and blocked for non-loopback hosts unless you explicitly opt into **Allow HTTP for non-loopback LAN hosts (insecure)**.

---

### 1. OpenAI-Compatible (`/v1/audio/speech`)

Works with OpenAI's official API as well as self-hosted OpenAI-compatible servers (Kokoro-FastAPI, Speaches/Piper, LocalAI). Siren appends `/audio/speech` automatically unless your Base URL already ends with `/audio/speech`.

#### Option A: Kokoro-FastAPI (Local, Fast, Free — Recommended)
1. Start Kokoro-FastAPI locally with Docker (CPU image shown; swap for GPU tag if desired):
   ```bash
   docker run -d --name kokoro-tts -p 127.0.0.1:8880:8880 ghcr.io/remsky/kokoro-fastapi-cpu:latest
   ```
2. In Siren, click the **Kokoro-FastAPI** preset:
   - **Base URL:** `http://127.0.0.1:8880/v1`
   - **API Key:** *(leave blank)*
   - **Model:** `kokoro`
   - **Voice:** `af_heart` (or any voice exposed by your container, e.g. `af_bella`, `am_adam`, `jf_alpha`)
   - **Format:** `wav`
   - **Allow HTTP for localhost / loopback:** Checked
3. Click **Test Speak**.

#### Option B: Speaches / Piper (Local, Lightweight)
1. Run Speaches on `127.0.0.1:8000` (see the Speaches / Piper docs for container setup and pulling voice models).
2. In Siren, click the **Speaches / Piper** preset:
   - **Base URL:** `http://127.0.0.1:8000/v1`
   - **API Key:** *(leave blank unless your server enforces auth)*
   - **Model:** `speaches-ai/Kokoro-82M-v1.0-ONNX` (or your installed Piper model ID)
   - **Voice:** `af_heart` (or the model's voice name)
   - **Format:** `wav`
   - **Allow HTTP for localhost / loopback:** Checked
3. Click **Test Speak**.

#### Option C: OpenAI Cloud TTS
1. Create an API key at `https://platform.openai.com/api-keys`.
2. In Siren, click the **OpenAI** preset:
   - **Base URL:** `https://api.openai.com/v1`
   - **API Key:** your `sk-...` key (masked in UI, sent via `Authorization: Bearer`)
   - **Model:** `gpt-4o-mini-tts` (or `tts-1` for lowest latency)
   - **Voice:** `alloy` (other options include `nova`, `shimmer`, `echo`, `onyx`, `fable`)
   - **Format:** `wav`
3. Click **Test Speak**.

---

### 2. VOICEVOX / AivisSpeech / COEIROINK (Local)

Ideal for crisp Japanese (and stylized) callouts with zero cloud cost.

1. Download and launch one of the desktop apps or Docker engine images on your machine:
   - **VOICEVOX:** default port `50021`
   - **AivisSpeech:** default port `10101`
   - **COEIROINK:** default port `50032`
2. In Siren, select **VOICEVOX / AivisSpeech / COEIROINK** and click the matching preset button:
   - **Base URL:** `http://127.0.0.1:50021` / `:10101` / `:50032`
   - **Allow HTTP for localhost / loopback:** Checked
3. Click **Fetch Speakers** to load available characters and styles from `/speakers`, then pick a voice from **Speaker List** (or enter a **Speaker ID** directly).
4. Adjust **Speed scale** (`0.5–2.0`, default `1.10`), **Pitch scale** (`-0.15–0.15`), **Intonation scale** (`0.0–2.0`), and **Volume scale** (`0.0–2.0`).
5. Click **Test Speak**. Siren performs `POST /audio_query`, applies your scales, and runs `POST /synthesis` to produce WAV audio.

---

### 3. Google Cloud Text-to-Speech

1. In Google Cloud Console, enable the **Cloud Text-to-Speech API** (`texttospeech.googleapis.com`) on a billing-enabled project.
2. Under **APIs & Services → Credentials**, create an **API key** and restrict it strictly to **Cloud Text-to-Speech API** (alternatively, supply a short-lived **OAuth Bearer Token**).
3. In Siren, select **Google Cloud Text-to-Speech**:
   - **API Key (`X-Goog-Api-Key`):** your restricted key *(sent strictly in the `X-Goog-Api-Key` header, never in the URL query string)* — or use **OAuth Bearer Token** instead
   - **Language Code:** e.g. `en-US` or `ja-JP`
   - **Voice Name:** e.g. `en-US-Neural2-F` or `ja-JP-Neural2-B`
   - **Audio Encoding:** `LINEAR16` (WAV, recommended) or `MP3`
   - **Speaking Rate:** `0.25–4.0` (default `1.00`)
   - **Pitch (semitones):** `-20.0–20.0` (default `0.0`)
4. Click **Test Speak**.

---

### 4. Amazon Polly (AWS SigV4)

Uses pure-C# AWS SigV4 signing (`polly.{region}.amazonaws.com/v1/speech`)—no heavy AWS SDK required.

1. In AWS IAM, create a dedicated user or role with a **least-privilege** inline policy granting only `polly:SynthesizeSpeech`:
   ```json
   {
     "Version": "2012-10-17",
     "Statement": [
       {
         "Effect": "Allow",
         "Action": "polly:SynthesizeSpeech",
         "Resource": "*"
       }
     ]
   }
   ```
2. Generate an Access Key ID and Secret Access Key (or obtain temporary STS credentials with a Session Token).
3. In Siren, select **Amazon Polly (AWS SigV4)**:
   - **AWS Region:** e.g. `us-east-1`, `us-west-2`, or `ap-northeast-1`
   - **Access Key ID / Secret Access Key / Session Token (optional):** paste your credentials
   - **Voice ID:** e.g. `Joanna`, `Matthew`, or `Kazuha`
   - **Engine:** `neural` (default), `standard`, `generative`, or `long-form`
   - **Language Code (optional):** leave blank for voice default, or e.g. `en-US`
   - **Output Format:** `pcm` (auto-wrapped to WAV, recommended) or `mp3`
   - **Sample Rate:** `16000` (default) or `8000` for PCM; `8000`, `16000`, `22050`, or `24000` for MP3
4. Click **Test Speak**.

---

### 5. Azure AI Speech

Generates properly XML-escaped SSML (`<voice>` + `<prosody>`) sent to `https://{region}.tts.speech.microsoft.com/cognitiveservices/v1`.

1. In the Azure Portal, create a **Speech** resource (Free F0 or Standard S0) and open **Keys and Endpoint**.
2. Copy the **Location/Region** (e.g. `eastus`, `westus2`, `japaneast`) and one of the **Keys**.
3. In Siren, select **Azure AI Speech**:
   - **Azure Region:** your resource region slug
   - **Subscription Key:** your key (sent via `Ocp-Apim-Subscription-Key` header)
   - **Language:** e.g. `en-US` or `ja-JP`
   - **Voice Name:** e.g. `en-US-AriaNeural` or `ja-JP-NanamiNeural`
   - **Output Format:** `riff-24khz-16bit-mono-pcm` (WAV, default)
   - **Prosody Rate / Pitch:** e.g. `0%` or `+10%`
4. Click **Test Speak**.

---

### 6. ElevenLabs

1. Sign in to ElevenLabs and create an API key from your profile / API Keys page.
2. Copy a **Voice ID** from your Voice Library (the default `21m00Tcm4TlvDq8ikWAM` is a standard preset voice).
3. In Siren, select **ElevenLabs**:
   - **API Key (`xi-api-key`):** your key (sent via `xi-api-key` header)
   - **Voice ID:** target voice ID
   - **Model ID:** `eleven_turbo_v2_5` (default) or `eleven_flash_v2_5` for lowest latency
   - **Output Format:** `mp3_44100_128` (default, works on all tiers) or `pcm_24000` / `pcm_22050` / `pcm_16000` (paid tiers, auto-wrapped to WAV)
   - **Stability / Similarity Boost / Speed:** tune as needed (default `0.50` / `0.75` / `1.00`)
4. Click **Test Speak**.

---

### Raid Latency & Audio Tips

- **Keep the Disk Cache enabled:** Callouts are cached under your plugin config directory by SHA-256 key (`provider + voice settings + text`). Repeated boss mechanics play back with near-zero latency and incur zero repeat cloud API cost.
- **Prefer WAV / PCM formats:** WAV (`wav`, `LINEAR16`, `pcm`, `riff-24khz-16bit-mono-pcm`) skips decode overhead and plays cleanly across Windows, Linux (Wine/Proton), and macOS (CrossOver). MP3 is also fully supported via pure-managed `NLayer` decoding.
- **Choose your Output Device:** Pick `System Default` or route Siren to a separate headset/mixer channel in the **TTS Engine** tab (click **Refresh** after plugging in a device).
- **Test in-game fast:** Run `/siren speak Tank buster incoming` before pulling, or use the **Speak** button on any row under **Tracking → Recent Casts**.
- **Control overlapping callouts:** Enable **Queue speech sequentially** if you prefer callouts played one after another instead of overlapping during hectic mechanic overlaps.

### Migrating from ACT.UltraScouter

In the **Callouts & Dictionary** tab, point the importer at your existing:

```text
%APPDATA%\anoyetta\ACT\resources\TTSDictionary.en-US.txt
```

Key+value lines import as **Exact Name** pronunciation overrides; key-only lines import as **Mute** rules.

## Building & Testing

Prerequisites: **.NET 10 SDK** and Dalamud API 15 assemblies (`latest.zip` extracted to `$DALAMUD_HOME`).

```bash
# Run unit & adversarial tests (pure .NET 10, no Dalamud required)
dotnet test Siren.Tests/Siren.Tests.csproj --configuration Release

# Build and package the Dalamud API 15 plugin
export DALAMUD_HOME=/path/to/dalamud-api15
dotnet build Siren/Siren.csproj --configuration Release -p:DalamudLibPath="$DALAMUD_HOME/"
```

## Security Notes

- **Encrypted credential storage:** API keys and tokens are stored encrypted separately in `siren.secrets.json` using Windows/Wine CurrentUser DPAPI (`ProtectedData`) with domain entropy and buffer zeroization—never in plaintext inside `Siren.json`. Any legacy plaintext credentials found in `Siren.json` are migrated and scrubbed automatically on load.
- **Strict transport security:** Remote TTS endpoints require **HTTPS** (TLS 1.2+ only) unless you explicitly opt into insecure LAN HTTP. Automatic HTTP redirects, cookies, and automatic decompression are disabled to prevent SSRF/credential forwarding and decompression bombs.
- **Header & error hygiene:** API keys are masked in the UI, validated against control/CRLF characters, passed strictly in HTTP headers (never query strings), and redacted (raw, trimmed, and URL-encoded) from error messages. AWS SigV4 inputs are validated against delimiter injection.
- **Filesystem & cache hardening:** Cache files use SHA-256 hex filenames only (zero raw cast text in paths), private atomic temp-file writes (`0700`/`0600` on POSIX), active and dangling symlink rejection, UNC/network path rejection on dictionary imports, bounded reads (16 MiB audio / 2 MiB dictionary / 5,000 rule cap), and WAV integrity verification with automatic corrupt-entry eviction.
- **Abuse & DoS limits:** Third-party `Siren.Speak` IPC can be disabled in **Tracking**, enforces a token-bucket rate limit (10 burst / 5 per second), and truncates text to 500 characters. Regex dictionary rules enforce a 50 ms timeout, and both HTTP synthesis and audio playback are capped at 8 concurrent operations.
- **UI & log safety:** Control and Unicode BiDi override/isolate characters are stripped from untrusted game/user/error text before display or speech.

## License

MIT License. See [LICENSE](LICENSE). Inspired by [`anoyetta/ACT.Hojoring`](https://github.com/anoyetta/ACT.Hojoring) (BSD 3-Clause).
