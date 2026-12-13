# Contributing to Shirmail

Thank you for your interest. Shirmail is licensed under the **AGPL-3.0-or-later** (see `LICENSE` and the additional terms in `NOTICE`). By contributing, you agree that your contribution is released under this license.

## Developer Certificate of Origin (DCO)

Every commit must be signed off with a `Signed-off-by` line, added by `git commit -s`:

```
Signed-off-by: Your Name <you@example.org>
```

With this line you certify the [Developer Certificate of Origin 1.1](https://developercertificate.org/): you have the right to submit this code under the project's license. Pull requests with commits that are not signed off are not merged.

## Build and test

Requirements: [.NET SDK 10](https://dotnet.microsoft.com/download) (see `global.json`).

```bash
dotnet build Shirmail.slnx
dotnet test Shirmail.slnx
```

Build with no warnings and run the whole test suite before opening a pull request.

## Rules

### Architecture
- The layers keep strict boundaries: `Desktop` → `Application` → `Domain`; `Infrastructure` → `Application`; `Domain` stays pure. These boundaries are enforced by `tests/Shirmail.Architecture.Tests`.
- Views and view models contain no SQL, no IMAP/SMTP code and no business logic.
- Use cases and ports that do I/O accept a `CancellationToken`.

### Interface
- Every component supports the **light and dark** themes.
- Colours, sizes and spacing come **only from theme resources** (`DynamicResource`); no hard-coded colour in a view.
- Icons come **only from `IconFactory`** (Font Awesome Free). No other icon pack, SVG or emoji.
- **No hard-coded UI text.** Every visible text (labels, tooltips, accessible names, messages, dialogs) goes through a key in the JSON language files. `src/Shirmail.Desktop/languages/en.json` is the source of truth and holds every key.
- The interface stays usable with the keyboard alone, with a visible focus and accessible labels.

### Privacy and security
- No real password, token or e-mail address in the code, the tests or the issues. Use fictional data (`example.org`, `example.com`).
- Never weaken TLS or certificate checks.
- Logs contain technical events only: no address, no message content, no secret.

### Dependencies
- Any new dependency must have a license compatible with the AGPL-3.0, checked in the pull request.
- Add it to [`THIRD-PARTY.md`](THIRD-PARTY.md) in the same pull request.

### Source file header
Source files start with this header:

```csharp
// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww
```

## Translations

Every visible text comes from a JSON language file in [`src/Shirmail.Desktop/languages`](src/Shirmail.Desktop/languages).

- To add a language, drop a `<code>.json` file (for example `de.json`) next to `en.json`. It is discovered automatically: no code change and no rebuild needed.
- Keep the keys identical to `en.json`; only translate the values. A missing key falls back to English.
- When a change adds or renames a key in `en.json`, update the other language files in the same pull request when you can.
- Check a file with `python tools/check-translation.py <code>` (or `--all`): missing and unused keys, `{placeholders}`, plural forms. The full guide for translators is [TRANSLATING.md](TRANSLATING.md).

## Pull requests

- Keep each pull request focused on one change, and explain what it does and why.
- For interface changes, attach screenshots in the light and dark themes.
- Security issues are not reported through issues or pull requests: see [`SECURITY.md`](SECURITY.md).
