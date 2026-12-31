# TTS Backends

Open Siren with `/siren`, go to the **TTS Engine** tab, select your **TTS Provider**, and configure it as shown below.

## Which backend should I pick?

| Goal | Backend | Notes |
| --- | --- | --- |
| **Easiest setup with a generous free tier** *(no local server)* | [Google Cloud Text-to-Speech](#3-google-cloud-text-to-speech) or [Azure AI Speech](#5-azure-ai-speech) | Google Cloud has a built-in voice browser, free-tier filter, and monthly usage tracker (1M–4M free chars/mo depending on tier). Azure's Free F0 tier includes 500k neural chars/mo. |
| **Easiest API-key setup** *(pay-as-you-go)* | [OpenAI Cloud TTS](#option-a-openai-cloud-tts-hosted-api-key), [ElevenLabs](#6-elevenlabs), or [Amazon Polly](#4-amazon-polly-aws-sigv4) | Quickest if you already have an account or API key. |
| **Free & offline desktop app** *(no Docker)* | [VOICEVOX / AivisSpeech / COEIROINK](#2-voicevox--aivisspeech--coeiroink-local) | Standard desktop apps; great for Japanese and stylized callouts. |
| **Free & offline self-hosted** *(Docker / technical users)* | [Kokoro-FastAPI](#option-b-kokoro-fastapi-self-hosted-via-docker--free-offline-technical) or [Speaches / Piper](#option-c-speaches--piper-self-hosted--free-lightweight-technical) | Fast local neural voices with zero cloud cost; requires running a local container. |

> **Transport security note:** Remote TTS endpoints require **HTTPS**. Plaintext **HTTP** is allowed for loopback (`127.0.0.1`, `localhost`, `::1`) when **Allow HTTP for localhost / loopback** is enabled, and blocked for non-loopback hosts unless you explicitly opt into **Allow HTTP for non-loopback LAN hosts (insecure)**.

---

## 1. OpenAI-Compatible (`/v1/audio/speech`)

Works with OpenAI's official API as well as self-hosted OpenAI-compatible servers (Kokoro-FastAPI, Speaches/Piper, LocalAI). Siren appends `/audio/speech` automatically unless your Base URL already ends with `/audio/speech`.

### Option A: OpenAI Cloud TTS (Hosted API Key)

1. Create an API key at `https://platform.openai.com/api-keys`.
2. In Siren, click the **OpenAI** preset:
   - **Base URL:** `https://api.openai.com/v1`
   - **API Key:** your `sk-...` key (masked in UI, sent via `Authorization: Bearer`)
   - **Model:** `gpt-4o-mini-tts` (or `tts-1` for lowest latency)
   - **Voice:** `alloy` (other options include `nova`, `shimmer`, `echo`, `onyx`, `fable`)
   - **Format:** `wav`
3. Click **Test Speak**.

### Option B: Kokoro-FastAPI (Self-Hosted via Docker — Free, Offline, Technical)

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

### Option C: Speaches / Piper (Self-Hosted — Free, Lightweight, Technical)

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

## 2. VOICEVOX / AivisSpeech / COEIROINK (Local)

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

## 3. Google Cloud Text-to-Speech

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
   - **Engine:** `neural` (default), `standard`, `generative`, or `long-form`
   - **Language Code (optional):** leave blank for voice default, or e.g. `en-US`
   - **Output Format:** `pcm` (auto-wrapped to WAV, recommended) or `mp3`
   - **Sample Rate:** `16000` (default) or `8000` for PCM; `8000`, `16000`, `22050`, or `24000` for MP3
4. Click **Test Speak**.

---

## 5. Azure AI Speech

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

## 6. ElevenLabs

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

## Raid Latency & Audio Tips

- **Keep the Disk Cache enabled:** Callouts are cached under your plugin config directory by SHA-256 key (`provider + voice settings + text`). Repeated boss mechanics play back with near-zero latency and incur zero repeat cloud API cost.
- **Prefer WAV / PCM formats:** WAV (`wav`, `LINEAR16`, `pcm`, `riff-24khz-16bit-mono-pcm`) skips decode overhead and plays cleanly across Windows, Linux (Wine/Proton), and macOS (CrossOver). MP3 is also fully supported via pure-managed `NLayer` decoding.
- **Choose your Output Device:** Pick `System Default` or route Siren to a separate headset/mixer channel in the **TTS Engine** tab (click **Refresh** after plugging in a device).
- **Test in-game fast:** Run `/siren speak Tank buster incoming` before pulling, or use the **Speak** button on any row under **Tracking → Recent Casts**.
- **Control overlapping callouts:** Enable **Queue speech sequentially** and tune **Callout separation gap** if you prefer callouts played one after another instead of overlapping during hectic mechanics.
