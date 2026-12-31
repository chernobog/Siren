# Migrating from ACT.UltraScouter

Siren preserves the core enemy-cast callout and pronunciation dictionary workflow from `ACT.UltraScouter` + `ACT.TTSYukkuri` while dropping legacy Windows-only TTS dependencies.

## Callout Template Tokens

Configure your announcement template in the **Callouts & Dictionary** tab using any combination of:

| Token | Value |
| --- | --- |
| `{interrupt}` | Interruptible prefix (when enabled and the cast is interruptible) |
| `{type}` | Damage type prefix (Physical / Magic / Unaspected, when enabled) |
| `{action}` | Action name (after dictionary override rules) |
| `{caster}` | Casting entity name |
| `{target}` | Cast target name (if available) |

Control characters and Unicode BiDi override characters are stripped from all untrusted strings before display or speech.

## Dictionary Rule Priority

Rules are evaluated in strict priority order:

1. **Action ID** (exact numeric match)
2. **Exact Name** (case-insensitive exact action name)
3. **Regex** (compiled with an explicit **50 ms** ReDoS timeout)

The first matching enabled rule either replaces the spoken phrase or mutes the cast.

## Importing `TTSDictionary.*.txt`

In the **Callouts & Dictionary** tab, point the importer at your existing ACT.UltraScouter dictionary file. On Windows, the default path is typically:

```text
%APPDATA%\anoyetta\ACT\resources\TTSDictionary.en-US.txt
```

On Linux or macOS, copy the file to a local path accessible to Dalamud and supply that path instead (UNC/network paths are rejected).

Supported syntax:
- Lines starting with `#` are treated as comments and skipped.
- Tab- or space-delimited pairs (quoted fields supported): `key<TAB>value` imports as an **Exact Name** pronunciation override.
- Key-only lines import as **Mute** rules.

## Quick Tuning with Recent Casts

In **Tracking → Recent Casts**, Siren keeps a ring buffer of recent enemy casts with 1-click buttons to:

- **Mute** — adds an Action ID mute rule immediately.
- **Override** — creates a pronunciation override rule pre-filled with the Action ID.
- **Speak** — tests your TTS voice and pronunciation immediately without waiting for another pull.
