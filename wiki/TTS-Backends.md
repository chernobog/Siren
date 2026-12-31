# TTS Backends

Open Siren with `/siren`, go to the **TTS Engine** tab, select your **TTS Provider**, and configure it as shown below.

## Which backend should I pick?

| Goal | Backend | Notes |
| --- | --- | --- |
| **Easiest setup with a generous free tier** *(no local server)* | [Google Cloud Text-to-Speech](#3-google-cloud-text-to-speech) or [Azure AI Speech](#5-azure-ai-speech) | Google Cloud has a built-in voice browser, free-tier filter, and monthly usage tracker (1M–4M free chars/mo depending on tier). Azure's Free F0 tier includes 500k neural chars/mo. |
| **Easiest API-key setup** *(pay-as-you-go)* | [ElevenLabs](#6-elevenlabs) or [Amazon Polly](#4-amazon-polly-aws-sigv4) | Quickest if you already have an account or API key. *(OpenAI Cloud TTS is deprecated and shuts down Jan 6, 2027; see Section 1.)* |
| **Free & offline desktop app** *(no Docker)* | [VOICEVOX / AivisSpeech / SHAREVOX](#2-voicevox--aivisspeech--sharevox-local) | Standard desktop apps; great for Japanese and stylized callouts. |
| **Free & offline self-hosted** *(Docker / technical users)* | [Kokoro-FastAPI](#option-a-kokoro-fastapi-self-hosted-via-docker--free-offline-technical) or [Speaches / Piper](#option-b-speaches--piper-self-hosted--free-lightweight-technical) | Fast local neural voices with zero cloud cost; requires running a local container. |

> **Transport security note:** Remote TTS endpoints require **HTTPS**. Plaintext **HTTP** is allowed for loopback (`127.0.0.1`, `localhost`, `::1`) when **Allow HTTP for localhost / loopback** is enabled, and blocked for non-loopback hosts unless you explicitly opt into **Allow HTTP for non-loopback LAN hosts (insecure)**.

---

## 1. OpenAI-Compatible (`/v1/audio/speech`)

Works with self-hosted OpenAI-compatible servers (Kokoro-FastAPI, Speaches/Piper, LocalAI) as well as legacy OpenAI Cloud TTS endpoints. Siren appends `/audio/speech` automatically unless your Base URL already ends with `/audio/speech`.

### Option A: Kokoro-FastAPI (Self-Hosted via Docker — Free, Offline, Technical)

1. Start Kokoro-FastAPI locally with Docker (CPU image shown; swap for GPU tag if desired):
   ```bash
   docker run -d --name kokoro-tts -p 127.0.0.1:8880:8880 ghcr.io/remsky/kokoro-fastapi-cpu:latest
   ```
2. In Siren, click the **Kokoro-FastAPI** preset:
   - **Base URL:** `http://127.0.0.1:8880/v1`
   - **API Key (optional for local):** *(leave blank)*
   - **Model:** `kokoro`
   - **Voice:** `af_heart` (or any voice exposed by your container, e.g. `af_bella`, `am_adam`, `jf_alpha`)
   - **Format:** `wav`
   - **Allow HTTP for localhost / loopback:** Checked
3. Click **Test Speak**.

### Option B: Speaches / Piper (Self-Hosted — Free, Lightweight, Technical)

1. Run Speaches on `127.0.0.1:8000` (see the Speaches / Piper docs for container setup). The base Speaches image does not bundle voice weights, so pull the model first (for example via `speaches-cli model download speaches-ai/Kokoro-82M-v1.0-ONNX` or `PRELOAD_MODELS`).
2. In Siren, click the **Speaches / Piper** preset:
   - **Base URL:** `http://127.0.0.1:8000/v1`
   - **API Key (optional for local):** *(leave blank unless your server enforces auth)*
   - **Model:** `speaches-ai/Kokoro-82M-v1.0-ONNX` (or your installed Piper model ID)
   - **Voice:** `af_heart` (or the model's voice name)
   - **Format:** `wav`
   - **Allow HTTP for localhost / loopback:** Checked
3. Click **Test Speak**.

### Option C: OpenAI Cloud TTS (Legacy — Shuts Down Jan 6, 2027)

> **Deprecation warning:** OpenAI deprecated `gpt-4o-mini-tts`, `tts-1`, and `tts-1-hd` and shuts them down on **January 6, 2027** (see OpenAI's [Text-to-speech guide](https://developers.openai.com/api/docs/guides/text-to-speech)). Their replacement (`gpt-realtime-2.1-mini`) uses the Realtime API rather than `/v1/audio/speech`. For new setups, prefer a self-hosted OpenAI-compatible server above or another cloud provider below.

1. Create an API key at `https://platform.openai.com/api-keys`.
2. In Siren, click the **OpenAI (legacy)** preset:
   - **Base URL:** `https://api.openai.com/v1`
   - **API Key (optional for local):** your `sk-...` key (masked in UI, sent via `Authorization: Bearer`)
   - **Model:** `gpt-4o-mini-tts` (or `tts-1` for lowest latency)
   - **Voice:** `alloy` (other options include `nova`, `shimmer`, `echo`, `onyx`, `fable`)
   - **Format:** `wav`
3. Click **Test Speak**.

---

## 2. VOICEVOX / AivisSpeech / SHAREVOX (Local)

Ideal for crisp Japanese (and stylized) callouts with zero cloud cost. Works with any engine exposing the VOICEVOX-compatible `/speakers`, `/audio_query`, and `/synthesis` HTTP API.

1. Download and launch one of the desktop apps or Docker engine images on your machine:
   - **VOICEVOX:** default port `50021`
   - **AivisSpeech:** default port `10101`
   - **SHAREVOX:** default port `50025`
   > **COEIROINK note:** **COEIROINK v2** (port `50032`) uses a different API (`/v1/speakers`, `speakerUuid`, `/v1/synthesis`) and is **not** directly compatible with Siren. Use legacy **COEIROINK v1** (`50031`), or run COEIROINK v2 behind a compatibility bridge such as `coeiroink-v2-bridge`.
2. In Siren, select **VOICEVOX / AivisSpeech / SHAREVOX** and click the matching preset button:
   - **Base URL:** `http://127.0.0.1:50021` / `:10101` / `:50025`
   - **Allow HTTP for localhost / loopback:** Checked
3. Click **Fetch Speakers** to load available characters and styles from `/speakers`, then pick a voice from **Speaker List** (or enter a **Speaker ID** directly). This step is especially important for **AivisSpeech**, whose speaker IDs are large generated integers rather than `1`.
4. Adjust **Speed scale** (`0.5–2.0`, default `1.10`), **Pitch scale** (`-0.15–0.15`), **Intonation scale** (`0.0–2.0`), and **Volume scale** (`0.0–2.0`).
5. Click **Test Speak**. Siren performs `POST /audio_query`, applies your scales, and runs `POST /synthesis` to produce WAV audio.

---

## 3. Google Cloud Text-to-Speech

1. In Google Cloud Console, enable the **Cloud Text-to-Speech API** (`texttospeech.googleapis.com`) on a billing-enabled project.
2. Under **APIs & Services → Credentials**, create an **API key** and restrict it strictly to **Cloud Text-to-Speech API** (alternatively, supply a short-lived **OAuth Bearer Token**).
3. In Siren, select **Google Cloud Text-to-Speech**:
   - **API Key (`X-Goog-Api-Key`):** your restricted key *(sent strictly in the `X-Goog-Api-Key` header, never in the URL query string)* — or use **OAuth Bearer Token** instead.
   - **Language Code & Voice Name:** once an API key or OAuth token is entered, Siren automatically polls `GET /v1/voices` to populate searchable **Language Code** and **Voice Name** dropdowns (with a **Free-tier only** filter, **Refresh Voices** button, and **Manual entry** fallback toggle).
   - **Pricing & Gemini-TTS:** dropdown entries show reference voice-tier pricing labels; selecting a paid-only Gemini-TTS voice reveals optional **Gemini Model** (default `gemini-2.5-flash-tts`) and **Style Prompt** fields plus a 1-click button to switch to the matching Chirp 3 HD free-tier voice. Gemini-TTS uses token billing with **no free tier** and may require an **OAuth Bearer Token** + `roles/aiplatform.user` if an API key is rejected.
   - **Audio Encoding:** `LINEAR16` (WAV, recommended) or `MP3`
   - **Speaking Rate:** `0.25–4.0` (default `1.00`)
   - **Pitch (semitones):** `-20.0–20.0` (default `0.0`)
   - *(Siren omits neutral `Speaking Rate` = `1.0` and `Pitch` = `0.0` from requests automatically for all voices. Keep **Pitch** at `0.0` for Chirp 3 HD, Journey, Studio, and Gemini-TTS voices—Google rejects non-zero pitch on those families.)*
   - **Monthly usage estimate:** Siren tracks local monthly usage aggregates in `siren.usage.json` (plus disk-cache savings and a UTC monthly reset) with a color-coded free-tier progress bar and collapsible tier breakdown.
4. Click **Test Speak**.

---

## 4. Amazon Polly (AWS SigV4)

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
   - **Engine:** `neural` (default), `standard`, `generative`, or `long-form` *(not every voice supports every engine or region—for example `Kazuha` is `neural`-only and `generative` is limited to select regions; unsupported combinations return `EngineNotSupportedException`)*
   - **Language Code (optional):** leave blank for voice default, or e.g. `en-US`
   - **Output Format:** `pcm` (auto-wrapped to WAV, recommended) or `mp3`
   - **Sample Rate (PCM: 8000/16000):** Siren clamps PCM to `8000` or `16000` (default `16000`) and MP3 to `8000`, `16000`, `22050`, or `24000` (default `24000`)
4. Click **Test Speak**.

---

## 5. Azure AI Speech

Generates properly XML-escaped SSML (`<voice>` + `<prosody>`) sent to `https://{region}.tts.speech.microsoft.com/cognitiveservices/v1`.

1. In the Azure Portal, create a **Speech** resource (listed as **Azure Speech in Foundry Tools**, formerly Azure AI Speech; Free F0 or Standard S0) and open **Keys and Endpoint**.
2. Copy the **Location/Region** (e.g. `eastus`, `westus2`, `japaneast`) and one of the **Keys**.
3. In Siren, select **Azure AI Speech**:
   - **Azure Region:** your resource region slug
   - **Subscription Key:** your key (sent via `Ocp-Apim-Subscription-Key` header)
   - **Language:** e.g. `en-US` or `ja-JP`
   - **Voice Name:** e.g. `en-US-AriaNeural` or `ja-JP-NanamiNeural`
   - **Output Format:** `riff-24khz-16bit-mono-pcm` (WAV, default). Siren only decodes WAV (`riff-*`) and MP3 (`*mp3*`) formats—avoid `ogg-*`, `raw-*`, or `webm-*`.
   - **Prosody Rate / Pitch:** e.g. `0%` or `+10%`
4. Click **Test Speak**.

---

## 6. ElevenLabs

1. Sign in to ElevenLabs and create an API key from your profile / API Keys page.
2. Copy a **Voice ID** from **My Voices** or the **Voice Library** in your ElevenLabs dashboard. Siren leaves **Voice ID** blank by default because ElevenLabs retired its 19 legacy Default voices on December 31, 2026 (note: Voice Library API access requires a paid plan).
3. In Siren, select **ElevenLabs**:
   - **API Key (`xi-api-key`):** your key (sent via `xi-api-key` header)
   - **Voice ID:** your copied voice ID
   - **Model ID:** `eleven_flash_v2_5` (default, ultra-low latency ~100 ms and 50% lower per-character cost; replaces deprecated `eleven_turbo_v2_5`), or `eleven_multilingual_v2` / `eleven_v4` for higher expressiveness
   - **Output Format:** `mp3_44100_128` (default, works on all tiers), `mp3_44100_192` (**Creator tier or above**), or `pcm_24000` / `pcm_22050` / `pcm_16000` (auto-wrapped to WAV; only 44.1 kHz `pcm_44100`, not shown in Siren's dropdown, requires Pro tier or above)
   - **Stability / Similarity Boost / Speed:** tune as needed (defaults `0.50` / `0.75` / `1.00`; `Speed` range `0.70–1.20`)
4. Click **Test Speak**.

---

## Raid Latency & Audio Tips

- **Keep the Disk Cache enabled:** Callouts are cached under your plugin config directory by SHA-256 key (`provider + voice settings + text`). Repeated boss mechanics play back with near-zero latency and incur zero repeat cloud API cost.
- **Prefer WAV / PCM formats:** WAV (`wav`, `LINEAR16`, `pcm`, `riff-24khz-16bit-mono-pcm`) skips decode overhead and plays cleanly across Windows, Linux (Wine/Proton), and macOS (CrossOver). MP3 is also fully supported via pure-managed `NLayer` decoding.
- **Choose your Output Device:** Pick `System Default` or route Siren to a separate headset/mixer channel in the **TTS Engine** tab (click **Refresh** after plugging in a device).
- **Test in-game fast:** Run `/siren speak Tank buster incoming` before pulling, or use the **Speak** button on any row under **Tracking → Recent Casts**.
- **Control overlapping callouts:** Enable **Queue speech sequentially** and tune **Callout separation gap** if you prefer callouts played one after another instead of overlapping during hectic mechanics.
