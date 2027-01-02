# Cactbot & IINACT Integration

Siren can act as the TTS backend for **Cactbot Raidboss** running inside **IINACT** (via `Options.TransformTts`), allowing Cactbot and Siren to share your configured voice, volume, output audio device, SHA-256 disk cache, speech queue, and monthly usage estimate.

## Automatic 1-Click Setup (`raidboss.js`)

Open `/siren` and switch to the **Cactbot / IINACT** tab:

1. Click **Enable Cactbot Setup (1-Click)** — this enables the local bridge, generates a token if missing, starts the listener on `127.0.0.1:<port>`, installs/updates `raidboss.js`, and runs read-only health checks.
2. Check the **Sibling Plugin Health Checks (Read-Only)** readout:
   - **`IINACT`:** warns if `ForceGoogleTts` is enabled in `IINACT.json` (uncheck **Force Google TTS** in IINACT so returning `''` silences IINACT's built-in TTS).
   - **`Browsingway`:** detects legacy Browsingway `1.x` configs and checks whether `raidboss.html` overlay URLs include `SIREN_URL=http://127.0.0.1:<port>`. If missing, click **Copy Fixed URL** and paste it into Browsingway (never edit `Browsingway.json` while loaded because Dalamud overwrites it from memory on save).
3. In Cactbot Raidboss settings, set **Default alert output** to **Text and TTS** or **TTS Only**, then reload your Cactbot overlay.
4. **If using Browsingway:** make sure you are on **Browsingway 2.x** (if only `1.7.2` is installed, opt into testing builds in `/xlplugins` → **Installed Plugins → All** → right-click **Browsingway** → **Receive plugin testing versions**) and append `&SIREN_URL=http://127.0.0.1:47621` (matching your Siren bridge port) to your Raidboss Alerts overlay URL:
   ```text
   http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?alerts=1&timeline=0&OVERLAY_WS=ws://127.0.0.1:10501/ws&SIREN_URL=http://127.0.0.1:47621
   ```
   *(Cactbot ignores unknown query parameters; Browsingway 2 reads URLs from the query string into Chromium's `--ip-address-space-overrides` allowlist so `http://proxy.iinact.com` can reach `127.0.0.1:47621`.)*

### How Auto-Detection Works

- Siren locates the sibling `IINACT` (or `IINACTEx`) directory relative to Dalamud's own plugin config directory on **Windows**, **Linux** (XIVLauncher.Core / Wine / Proton), and **macOS** (XIV on Mac).
- If you configured a custom `CactbotUserDirectory` in `RainbowMage.OverlayPlugin.config.json` (plain path or `file://` URI, with or without UTF-8 BOM), Siren detects and uses it automatically.
- Under Wine/Proton/XIV on Mac, Siren detects `Z:\` POSIX host markers (Linux `/etc/os-release` or `/home` + `/usr`; macOS `SystemVersion.plist` or `/Users` + `/Applications`) and displays a readable **Host path:** alongside the **Wine path:**. On native Windows, it shows only the normal `Target file:` path (even if you install games on a real `Z:` drive).
- The generated script is wrapped in managed `START`/`END` markers, so **Install / Update `raidboss.js`** preserves any existing user JavaScript and `CRLF`/`LF` line endings, and **Remove from `raidboss.js`** removes only Siren's block (deleting the file if it becomes empty).
- An optional **Custom `cactbot_user` folder** override (accepting Windows, Wine, or Unix `/...` paths) and a collapsible **Manual Copy & Script Preview** section are also available.

> **Upgrading from a manual snippet:** If you previously pasted Siren's snippet without managed markers, Siren detects it and refuses to double-install—remove the old block once, then click **Install / Update `raidboss.js`**.

---

## TTS-Service-Only Mode (No Enemy Cast-Bar Callouts)

If you only want Siren to act as the TTS backend for **Cactbot** (and optional IPC / **Test Speak**) without announcing enemy cast bars:

- In the **Cactbot / IINACT** tab, check **TTS service only (disable enemy cast-bar callouts)**.
- The same setting is synced with **Enable enemy cast-bar callouts** at the top of the **Tracking** tab and toggled via `/siren casts`.
- Enemy cast tracking stops completely (zero cast-tracking overhead unless you also enable the optional cast-bar overlay).
- Cactbot callouts, **Callout separation gap**, disk caching, output device routing, and monthly Google Cloud usage tracking all stay active.
- The master **Enable Siren** checkbox (or `/siren toggle`) pauses all automatic speech including enemy casts, the Cactbot bridge, and IPC (manual **Test Speak** and `/siren speak` remain available).

---

## Priority, Separation & Timing

- **Cactbot-first priority & preemption:** When the bridge is enabled, speech is serialized automatically even if **Queue speech sequentially** is off. Cactbot callouts (plus IPC, manual Test Speak, and `/siren speak`) run at `High` priority; enemy cast-bar callouts run at `Normal` priority. An incoming Cactbot callout preempts a playing cast-bar callout immediately (and skips the gap wait), while back-to-back Cactbot callouts never preempt each other and retain their spacing.
- **Cast-bar yield delay (default `150 ms`):** When the bridge is active, enemy cast-bar callouts wait briefly before synthesizing or queuing so a simultaneous Cactbot trigger gets first dibs.
- **Callout separation gap (default `350 ms`):** Configurable (`0–1500 ms`) in both the **TTS Engine** and **Cactbot / IINACT** tabs so sequential announcements don't blend together. Time already elapsed during a yield delay counts toward the gap.
- **Stale-cast dropping (`Min remaining cast time to speak`, default `0.75s`):** Cast-bar callouts carry both an expiration timestamp and a live cast-active check. If a cast finishes, gets interrupted, or falls below the minimum remaining cast time while waiting behind Cactbot, it is dropped **before TTS synthesis** so stale casts are never announced and no cloud API quota is wasted.
- **Hard suppression (optional):** Off by default now that preemption and queuing handle overlaps, but you can still opt into skipping Siren cast callouts during a configurable window after Cactbot speaks.

---

## Duty & Zone Filters

In the **Tracking** tab (or via the quick preset in **Cactbot / IINACT**):

- **Ignore untargetable enemies / objects / NPCs (on by default):** Skips casts from untargetable actors (invisible helper NPCs, props, phase objects). Uncheck if a specific raid casts real mechanics from an untargetable helper actor you want announced.
- Mute enemy-cast tracking by duty category: **Open World**, **Dungeons**, **Trials**, **Raids**, **Ultimates**, **Deep / Variant Dungeons**, **Field Operations**, and **PvP**.
- Toggle **High-End Duties only** (Extreme / Savage / Ultimate) or **Interruptible casts only**.
- Mute individual zones by territory ID (add/remove the current zone directly from the UI).
- Click **Apply Cactbot Duty Preset (Mute Trials / Raids / Ultimates)** to set `MuteInTrials`, `MuteInRaids`, and `MuteInUltimates` on **Siren's enemy cast-bar callouts only**—Open World, Dungeons, and Cactbot's own callouts remain untouched. (If **TTS service only** is already checked, enemy cast-bar callouts are already off everywhere.)

---

## Pronunciation & Abbreviation Normalization

Open the **Pronunciation** tab to normalize callout text before caching and synthesis (shared by both Cactbot and Siren cast-bar callouts, so `AOE`, `AoE`, and `aoe` collapse to a single cached audio file):

- **Acronyms preset:** `AoE`/`AOE`/`aoe` → `AOE`, `AoEs` → `AOEs`, `KB` → `knockback`, `CW`/`CCW`, `TB`, `MT`/`OT`, `LB`, `DoT`, `LoS`, `HP`, `MP`, `DPS`, and more (seeded from `OverlayPlugin/cactbot`). Use **Custom rules** if you prefer `A O E` or `A-O-E`.
- **16-point compass directions preset:** expands `NNE`..`NNW`, `NW`/`NE`/`SW`/`SE`, slashed pairs (`N/S`, `E/W`, `S/SW`, `Front/Back`, etc.), and strict uppercase single-letter cardinals (`N`, `S`, `E`, `W`) without corrupting prose or hyphenated tokens like `A-O-E`.
- **Arrows & symbols preset:** converts `=>` to `, then `, strips leading `<=` / trailing `=>`, converts ` + ` to ` and `, and respects the **Use conjunctions for slashed pairs** toggle (`N/S` → `north or south` vs `north south`).
- **Custom rules:** override any built-in rule (literal or regex, case-sensitive, whole-word) and preview exact spoken output live.
- **Staying up to date:** click **Check for Pack Updates** to manually fetch the latest reviewed `data/cactbot-normalization.json` from GitHub, and watch **Recently Seen Unhandled Terms (Cactbot)** (in-memory only, never uploaded) for day-1 patch abbreviations.

---

## Inflection Variants & Punctuation Takes

In the **TTS Engine** tab (under disk cache):

- Raise **Inflection variants cached per phrase** (`1–6`, default `1`) to store multiple takes per normalized phrase and rotate them without repeating back-to-back.
- **Warm extra variants in the background** (default **on**): plays an already-cached take immediately and quietly fetches the next missing take in the background (uncheck for strictly on-demand synthesis).
- **Vary inflection with trailing punctuation:** replaces trailing `.`/`!`/`?`/`…` per variant using an editable suffix list (default `.`, `!`, `...`, `!!!`, `..`, `!!`) so even deterministic voices produce distinct inflections.
- Use **Test Next Variant** to audition each slot, and **Re-roll Last Take** to replace a single awkward cached inflection without clearing the whole cache.

---

## Troubleshooting

### Cactbot is silent and Siren shows `received 0 callouts`

1. **Blocked overlay origin (`403 origin_forbidden`):** Siren allows `proxy.iinact.com`, `overlayplugin.github.io`, and `quisquous.github.io` (both `http://` and `https://`), plus `localhost`, `127.0.0.1`, and `file://` (`Origin: null`) by default. If you load Cactbot from another host, Siren displays the rejected request and origin right beneath the `Listening on 127.0.0.1:...` line—paste that origin into **Extra allowed origin (optional)** and click **Apply / Restart**.
2. **Token mismatch (`401 unauthorized`):** If you regenerated your token or updated Siren, click **Install / Update `raidboss.js`** and reload your Cactbot overlay.
3. **Browser/webview console warnings:** Siren's generated `raidboss.js` logs `[Siren TTS]` warnings to the overlay's DevTools console whenever a request returns a non-OK HTTP status or fails at the network layer (for example, if a strict overlay runner blocks `http://127.0.0.1` loopback requests from an `https://` page).
4. **Browsingway `Preflight` stuck `(pending)` indefinitely:** Browsingway `1.7.2` ships Chromium 143 without a Local Network Access permission handler or `--ip-address-space-overrides`, so `fetch()` from `http://proxy.iinact.com` to `127.0.0.1:47621` hangs forever. Update to **Browsingway 2.x** and append `&SIREN_URL=http://127.0.0.1:<port>` to your Raidboss Alerts overlay URL (see step 5 above).
