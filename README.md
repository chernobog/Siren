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
- **Duty & Zone Filters**
  - Mute enemy-cast tracking by duty category (Open World, Dungeons, Trials, Raids, Ultimates, Deep/Variant Dungeons, Field Operations, PvP), High-End Duties only, per-zone territory mute, **Interruptible casts only**, and a 1-click **Apply Cactbot Duty Preset**.
- **6 Modern HTTP TTS Engines**
  1. **OpenAI-Compatible** (`/v1/audio/speech` — presets for **Kokoro-FastAPI**, **Speaches/Piper**, **OpenAI**, plus LocalAI)
  2. **VOICEVOX / AivisSpeech / COEIROINK** (`/speakers`, `/audio_query`, `/synthesis`)
  3. **Google Cloud Text-to-Speech** (`X-Goog-Api-Key` header or OAuth Bearer token; auto-populated searchable language/voice dropdowns via `/v1/voices`, voice-tier pricing hints & **Free-tier only** filter, Gemini-TTS `modelName` + style prompt support, and a persistent monthly usage & free-tier progress bar)
  4. **Amazon Polly** (pure C# AWS SigV4 signing; PCM wrapped to WAV or MP3)
  5. **Azure AI Speech** (XML-escaped SSML with prosody controls)
  6. **ElevenLabs** (MP3 or PCM wrapped to WAV)
- **Cactbot / IINACT Integration**
  - Opt-in loopback-only (`127.0.0.1`) HTTP TTS bridge with cross-platform auto-detection and a 1-click **Install / Update `raidboss.js`** installer (Windows, Linux, macOS).
  - Cactbot-first priority & preemption over cast-bar callouts, configurable cast-bar yield delay (`150 ms`) & separation gap (`350 ms`), and automatic stale-cast dropping before synthesis.
- **Pure Managed Audio Playback & Caching**
  - Uses `NAudio.WinMM 3.4.0` + `NLayer.NAudioSupport 3.1.1` for 100% pure managed WAV and MP3 decoding (no Windows Media Foundation / ACM codec dependency under Wine/Proton/CrossOver).
  - Selectable output audio device (`System Default` or any enumerated WaveOut device), volume control, **Overlap** vs **Sequential Queue** playback with configurable **Callout separation gap**, **Cactbot-first priority scheduling**, and **Stop All**.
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

Works on **Windows**, **Linux** (XIVLauncher.Core / Wine / Proton), and **macOS** (XIV on Mac).

1. In-game, run `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, add:
   ```text
   https://raw.githubusercontent.com/chernobog/Siren/main/repo.json
   ```
3. Click **+** (if shown) and **Save and Close**.
4. Open `/xlplugins`, search for **Siren**, and click **Install**.
5. Run `/siren` to open settings, configure one of the TTS backends below, and click **Test Speak**.

### Updating

Dalamud automatically checks the custom repository for new versions (or click **Check for Updates** in `/xlplugins`).

## Setting Up the 6 Modern HTTP TTS Backends

Open Siren with `/siren`, go to the **TTS Engine** tab, select your **TTS Provider**, and configure it as shown below.

### Which backend should I pick?

| Goal | Backend | Notes |
| --- | --- | --- |
| **Easiest setup with a generous free tier** *(no local server)* | **Google Cloud Text-to-Speech** or **Azure AI Speech** | Google Cloud has a built-in voice browser, free-tier filter, and monthly usage tracker (1M–4M free chars/mo depending on tier). Azure's Free F0 tier includes 500k neural chars/mo. |
| **Easiest API-key setup** *(pay-as-you-go)* | **OpenAI Cloud TTS**, **ElevenLabs**, or **Amazon Polly** | Quickest if you already have an account or API key. |
| **Free & offline desktop app** *(no Docker)* | **VOICEVOX / AivisSpeech / COEIROINK** | Standard desktop apps; great for Japanese and stylized callouts. |
| **Free & offline self-hosted** *(Docker / technical users)* | **Kokoro-FastAPI** or **Speaches / Piper** *(via OpenAI-Compatible)* | Fast local neural voices with zero cloud cost; requires running a local container. |

> **Transport security note:** Remote TTS endpoints require **HTTPS**. Plaintext **HTTP** is allowed for loopback (`127.0.0.1`, `localhost`, `::1`) when **Allow HTTP for localhost / loopback** is enabled, and blocked for non-loopback hosts unless you explicitly opt into **Allow HTTP for non-loopback LAN hosts (insecure)**.

---

### 1. OpenAI-Compatible (`/v1/audio/speech`)

Works with OpenAI's official API as well as self-hosted OpenAI-compatible servers (Kokoro-FastAPI, Speaches/Piper, LocalAI). Siren appends `/audio/speech` automatically unless your Base URL already ends with `/audio/speech`.

#### Option A: OpenAI Cloud TTS (Hosted API Key)
1. Create an API key at `https://platform.openai.com/api-keys`.
2. In Siren, click the **OpenAI** preset:
   - **Base URL:** `https://api.openai.com/v1`
   - **API Key:** your `sk-...` key (masked in UI, sent via `Authorization: Bearer`)
   - **Model:** `gpt-4o-mini-tts` (or `tts-1` for lowest latency)
   - **Voice:** `alloy` (other options include `nova`, `shimmer`, `echo`, `onyx`, `fable`)
   - **Format:** `wav`
3. Click **Test Speak**.

#### Option B: Kokoro-FastAPI (Self-Hosted via Docker — Free, Offline, Technical)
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

#### Option C: Speaches / Piper (Self-Hosted — Free, Lightweight, Technical)
1. Run Speaches on `127.0.0.1:8000` (see the Speaches / Piper docs for container setup and pulling voice models).
2. In Siren, click the **Speaches / Piper** preset:
   - **Base URL:** `http://127.0.0.1:8000/v1`
   - **API Key:** *(leave blank unless your server enforces auth)*
   - **Model:** `speaches-ai/Kokoro-82M-v1.0-ONNX` (or your installed Piper model ID)
   - **Voice:** `af_heart` (or the model's voice name)
   - **Format:** `wav`
   - **Allow HTTP for localhost / loopback:** Checked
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
   - **API Key (`X-Goog-Api-Key`):** your restricted key *(sent strictly in the `X-Goog-Api-Key` header, never in the URL query string)* — or use **OAuth Bearer Token** instead.
   - **Language Code & Voice Name:** once an API key or OAuth token is entered, Siren automatically polls `GET /v1/voices` to populate searchable **Language Code** and **Voice Name** dropdowns (with a **Free-tier only** filter, **Refresh Voices** button, and **Manual entry** fallback toggle).
   - **Pricing & Gemini-TTS:** dropdown entries show reference voice-tier pricing labels; selecting a paid-only Gemini-TTS voice reveals optional **Gemini Model** (default `gemini-2.5-flash-tts`) and **Style Prompt** fields plus a 1-click button to switch to the matching Chirp 3 HD free-tier voice.
   - **Audio Encoding:** `LINEAR16` (WAV, recommended) or `MP3`
   - **Speaking Rate:** `0.25–4.0` (default `1.00`)
   - **Pitch (semitones):** `-20.0–20.0` (default `0.0`) *(omitted automatically at neutral defaults for Chirp 3 HD / Journey / Studio voices)*
   - **Monthly usage estimate:** Siren tracks local monthly usage aggregates in `siren.usage.json` (plus disk-cache savings and a UTC monthly reset) with a color-coded free-tier progress bar and collapsible tier breakdown.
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
- **Control overlapping callouts:** Enable **Queue speech sequentially** (and tune **Callout separation gap**) if you prefer callouts played one after another instead of overlapping during hectic mechanic overlaps.

## Using Siren with Cactbot / IINACT

Open `/siren` and switch to the **Cactbot / IINACT** tab:

1. Check **Enable local Cactbot TTS bridge (127.0.0.1 only)**.
2. Click **Install / Update `raidboss.js`**. Siren auto-detects IINACT's `cactbot_user` folder (including custom `CactbotUserDirectory` settings in `RainbowMage.OverlayPlugin.config.json`) on Windows, Linux (XIVLauncher.Core / Wine / Proton), and macOS (XIV on Mac), preserves existing user scripts using managed markers, and supports 1-click **Remove from `raidboss.js`**. *(An optional custom folder override and a collapsible manual snippet preview are also available.)*
3. In IINACT's **Text to Speech** tab, keep **Force Google TTS** unchecked so returning `''` silences IINACT's built-in TTS.
4. In Cactbot Raidboss settings, set **Default alert output** to **Text and TTS** or **TTS Only**, then reload your Cactbot overlay.

### Priority, Separation & Timing

- When the bridge is enabled, speech is automatically serialized and **Cactbot callouts always take priority** over enemy cast-bar callouts (`High` vs `Normal`), preempting a playing cast-bar callout when Cactbot speaks.
- Enemy cast-bar callouts wait a brief **cast-bar yield delay** (default `150 ms`), observe the **callout separation gap** (default `350 ms`) so announcements don't blend together, and are automatically dropped **before TTS synthesis** if the cast finishes, gets interrupted, or falls below **Min remaining cast time to speak** (default `0.75s`).
- Prefer not to hear enemy cast-bar callouts in Savage/Ultimate fights at all? Click **Apply Cactbot Duty Preset** to mute Trials, Raids, and Ultimates while keeping Open World and Dungeons active.

### Migrating from ACT.UltraScouter

In the **Callouts & Dictionary** tab, point the importer at your existing:

```text
%APPDATA%\anoyetta\ACT\resources\TTSDictionary.en-US.txt
```

Key+value lines import as **Exact Name** pronunciation overrides; key-only lines import as **Mute** rules.

## Building, Testing & Developing

Prerequisites: **.NET 10 SDK** and Dalamud API 15 assemblies (`latest.zip` extracted to `$DALAMUD_HOME`).

```bash
# Run unit & adversarial tests (pure .NET 10, no Dalamud required)
dotnet test Siren.Tests/Siren.Tests.csproj --configuration Release

# Build and package the Dalamud API 15 plugin
export DALAMUD_HOME=/path/to/dalamud-api15
dotnet build Siren/Siren.csproj --configuration Release -p:DalamudLibPath="$DALAMUD_HOME/"
```

### Testing a Local Build (Dev Plugin)

Add the built `Siren.dll` directory (`Siren/bin/Release`) under `/xlsettings` → **Experimental** → **Dev Plugin Locations**.

### Publishing Releases (Maintainers / Forks)

Push a `v*` tag (for example `v0.1.0.3`) on `main`. The included [`.github/workflows/release.yml`](.github/workflows/release.yml) workflow runs tests, builds and verifies `Siren.zip`, attaches it to the GitHub Release, and updates `repo.json` automatically.

## Security Notes

- **Encrypted credential storage:** API keys and tokens are stored encrypted separately in `siren.secrets.json` using Windows/Wine CurrentUser DPAPI (`ProtectedData`) with domain entropy and buffer zeroization—never in plaintext inside `Siren.json`. Any legacy plaintext credentials found in `Siren.json` are migrated and scrubbed automatically on load.
- **Strict transport security:** Remote TTS endpoints require **HTTPS** (TLS 1.2+ only) unless you explicitly opt into insecure LAN HTTP. Automatic HTTP redirects, cookies, and automatic decompression are disabled to prevent SSRF/credential forwarding and decompression bombs.
- **Header & error hygiene:** API keys are masked in the UI, validated against control/CRLF characters, passed strictly in HTTP headers (never query strings), and redacted (raw, trimmed, and URL-encoded) from error messages. AWS SigV4 inputs are validated against delimiter injection.
- **Filesystem & cache hardening:** Cache files use SHA-256 hex filenames only (zero raw cast text in paths), private atomic temp-file writes (`0700`/`0600` on POSIX), active and dangling symlink rejection, UNC/network path rejection on dictionary imports, bounded reads (16 MiB audio / 2 MiB dictionary / 5,000 rule cap), and WAV integrity verification with automatic corrupt-entry eviction. Monthly Google Cloud usage tracking (`siren.usage.json`) stores only numeric aggregates (never spoken text) with atomic `0600` writes and symlink rejection.
- **Cactbot loopback bridge & script installer hardening:** The optional bridge binds strictly to `127.0.0.1` (never `0.0.0.0`), requires a 192-bit CSPRNG token sent via `X-Siren-Token` or `Authorization: Bearer` (verified via constant-time SHA-256 comparison), enforces a strict CORS origin allowlist with Private Network Access preflight handling, and caps headers (`8 KiB`), body (`4 KiB`), concurrent connections (`8`), and request rate. The `raidboss.js` installer rejects symlinks, dangling symlinks, UNC/relative/control-char paths, remote HTTP URLs, corrupt markers, and files over `512 KiB`, writing atomically (`0600` on POSIX) while keeping tokens out of status/error messages and previews.
- **Abuse & DoS limits:** Third-party `Siren.Speak` IPC can be disabled in **Tracking**, enforces a token-bucket rate limit (10 burst / 5 per second), and truncates text to 500 characters. Regex dictionary rules enforce a 50 ms timeout, and both HTTP synthesis and audio playback are capped at 8 concurrent operations.
- **UI & log safety:** Control and Unicode BiDi override/isolate characters are stripped from untrusted game/user/error text before display or speech.

## License

MIT License. See [LICENSE](LICENSE). Inspired by [`anoyetta/ACT.Hojoring`](https://github.com/anoyetta/ACT.Hojoring) (BSD 3-Clause).
