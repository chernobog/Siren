# Development & Security

## Building & Testing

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

### Publishing Releases & Updating the Wiki

- **Plugin releases:** Push a `v*` tag (for example `v0.1.0.3`) on `main`. The [`.github/workflows/release.yml`](https://github.com/chernobog/Siren/blob/main/.github/workflows/release.yml) workflow runs tests, builds and verifies `Siren.zip`, attaches it to the GitHub Release, and updates `repo.json` automatically.
- **Wiki sync:** Editing and merging Markdown files under [`wiki/`](https://github.com/chernobog/Siren/tree/main/wiki) on `main` triggers [`.github/workflows/wiki-sync.yml`](https://github.com/chernobog/Siren/blob/main/.github/workflows/wiki-sync.yml), which automatically publishes the updated pages to the GitHub Wiki.

---

## Security Notes

- **Encrypted credential storage:** API keys and tokens are stored encrypted separately in `siren.secrets.json` using Windows/Wine CurrentUser DPAPI (`ProtectedData`) with domain entropy and buffer zeroization—never in plaintext inside `Siren.json`. Any legacy plaintext credentials found in `Siren.json` are migrated and scrubbed automatically on load.
- **Strict transport security:** Remote TTS endpoints require **HTTPS** (TLS 1.2+ only) unless you explicitly opt into insecure LAN HTTP. Automatic HTTP redirects, cookies, and automatic decompression are disabled to prevent SSRF/credential forwarding and decompression bombs.
- **Header & error hygiene:** API keys are masked in the UI, validated against control/CRLF characters, passed strictly in HTTP headers (never query strings), and redacted (raw, trimmed, and URL-encoded) from error messages. AWS SigV4 inputs are validated against delimiter injection.
- **Filesystem & cache hardening:** Cache files use SHA-256 hex filenames only (zero raw cast text in paths), private atomic temp-file writes (`0700`/`0600` on POSIX), active and dangling symlink rejection, UNC/network path rejection on dictionary imports, bounded reads (16 MiB audio / 2 MiB dictionary / 5,000 rule cap), and WAV integrity verification with automatic corrupt-entry eviction. Monthly Google Cloud usage tracking (`siren.usage.json`) stores only numeric aggregates (never spoken text) with atomic `0600` writes and symlink rejection.
- **Cactbot loopback bridge & script installer hardening:** The optional bridge binds strictly to `127.0.0.1` (never `0.0.0.0`), requires a 192-bit CSPRNG token sent via `X-Siren-Token` or `Authorization: Bearer` (verified via constant-time SHA-256 comparison), enforces a strict CORS origin allowlist with Private Network Access preflight handling, and caps headers (`8 KiB`), body (`4 KiB`), concurrent connections (`8`), and request rate. The `raidboss.js` installer rejects symlinks, dangling symlinks, UNC/relative/control-char paths, remote HTTP URLs, corrupt markers, and files over `512 KiB`, writing atomically (`0600` on POSIX) while keeping tokens out of status/error messages and previews.
- **Abuse & DoS limits:** Third-party `Siren.Speak` IPC can be disabled in **Tracking**, enforces a token-bucket rate limit (10 burst / 5 per second), and truncates text to 500 characters. Regex dictionary rules enforce a 50 ms timeout, and both HTTP synthesis and audio playback are capped at 8 concurrent operations.
- **UI & log safety:** Control and Unicode BiDi override/isolate characters are stripped from untrusted game/user/error text before display or speech.
