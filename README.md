<p align="center">
  <img src="build/shirmail-logo-icon.png" alt="Shirmail logo" width="112">
</p>

<h1 align="center">Shirmail</h1>

<p align="center">
  <strong>A calm, fast and private e-mail client for Windows, macOS, Linux and Android.</strong><br>
  Your accounts, your devices, your mail. No account with us, no cloud, no subscription.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: AGPL-3.0-or-later" src="https://img.shields.io/badge/license-AGPL--3.0--or--later-0f766e"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512bd4">
  <img alt="Avalonia 12" src="https://img.shields.io/badge/UI-Avalonia%2012-8b44ac">
  <img alt="Platforms" src="https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux%20%7C%20Android-3f3f46">
  <img alt="Status" src="https://img.shields.io/badge/status-preview-f59e0b">
</p>

<p align="center">
  <img src=".github/assets/mailbox-light.png" alt="Shirmail in the light theme: folders, message list and reading pane" width="900">
</p>

---

## Why Shirmail

Most mail apps now want something from you: an account on their servers, your data in their cloud, a monthly fee, or your attention.
Shirmail is a native client for your computer and your Android phone that talks **directly** to the mail servers you already use (Gmail, Outlook, your provider, your own server) and keeps everything else on your device.

- **Private by design.** No telemetry, no tracking, no server of ours in the middle. Remote images and tracking pixels are blocked until you decide.
- **Instant.** Every action (archive, delete, move, flag) happens immediately on screen; the server follows in the background, even offline.
- **Calm.** A sober interface, light and dark themes, your own accent colour, and a list that stays readable with tens of thousands of messages.
- **Free, for good.** Open source under the AGPL: anyone can read, audit and improve the code, and no fork can lock it away.

## Features

<table>
<tr>
<td width="50%" valign="top">

**Mail**
- IMAP and SMTP with strict TLS, any provider
- Sign in with Google or Microsoft (OAuth 2.0 + PKCE), or a password / app password
- Automatic discovery of server settings from the address alone
- Several accounts, unified inbox and unified views
- Conversations, folders and sub-folders, drag and drop, multi-select
- Works offline: local cache, queued actions, safe retries without duplicates

**Reading**
- HTML messages in a locked-down web view: no scripts, no remote content by default
- Tracking pixels detected and blocked, real link targets shown
- Message details: full headers, SPF, DKIM, DMARC and delivery route
- Attachments saved, or opened with an explained confirmation for risky files

</td>
<td width="50%" valign="top">

**Writing**
- Rich text editor with formatted signatures, images included
- Recipient chips and suggestions, local contact cards
- Undo send, scheduled send, templates and follow-up reminders

**Organizing**
- Instant local search with a rich syntax (`from:`, `has:attachment`, `-word`, wildcards) and server search
- Rules with combined conditions, multiple actions and optional scripts
- Clean-up tools for big mailboxes: by sender, subscriptions, one-click unsubscribe
- Blocked and allowed senders

**Calendar**
- One calendar per account: CalDAV, Google and Microsoft, or local
- Day, week and month views, recurring events, reminders
- Meeting invitations by e-mail (iTIP / iMIP) with any provider

</td>
</tr>
</table>

**On Android:** the same application, laid out for the phone: a list and a message one at a time, the folders in a side menu, a week shown as a list of days, notifications for new mail and reminders, and the mail checked in the background.

**Everywhere:** light and dark themes, accent colour of your choice, adjustable text size, full keyboard use, screen-reader labels, encrypted local cache, passwords kept in the system vault, notification-area icon, single instance, fast start-up.

## Screenshots

| | |
|---|---|
| ![Dark theme](.github/assets/mailbox-dark.png) | ![Calendar, week view](.github/assets/calendar-light.png) |
| **Dark theme** with the anthracite palette | **Calendar** with CalDAV, Google and Microsoft |
| ![Tracking pixels blocked](.github/assets/trackers-light.png) | ![Message details](.github/assets/details-light.png) |
| **Tracking pixels** detected and blocked | **Message details**: SPF, DKIM, DMARC and route |
| ![Clean-up by sender](.github/assets/cleanup-dark.png) | ![Search syntax](.github/assets/search-dark.png) |
| **Clean-up** of a big mailbox, by sender | **Search** with fields, exclusions and wildcards |
| ![Meeting invitation](.github/assets/invitation-light.png) | ![Unified inbox](.github/assets/unified-dark.png) |
| **Meeting invitations** answered from the message | **Unified inbox** across all accounts |

<p align="center">
  <img src=".github/assets/phone-inbox-light.png" alt="Shirmail on a phone: the inbox" width="260">
  <img src=".github/assets/phone-message-dark.png" alt="Shirmail on a phone: a message, dark theme" width="260">
  <img src=".github/assets/phone-calendar-light.png" alt="Shirmail on a phone: the week as a list of days" width="260">
</p>
<p align="center"><strong>On Android</strong>: the inbox, a message in the dark theme, the week as a list of days</p>

<sub>Screenshots of the real application, taken by its automated interface tests with fictional data.</sub>

## Install

Ready-made packages are published on the [Releases](../../releases) page:

| System | Package |
|---|---|
| Windows 10 / 11 (x64) | `Shirmail-Setup-<version>-win-x64.exe` (no admin rights needed) or a portable `.zip` |
| macOS 12+ | `Shirmail-<version>-osx-arm64.zip` (Apple Silicon) or `osx-x64.zip` (Intel) |
| Linux (x64) | `Shirmail-<version>-linux-x64.tar.gz`, then `./shirmail/install.sh` |
| Android 8+ (arm64) | `Shirmail-<version>-android.apk`, opened on the phone |

> **Preview builds are not code-signed yet.** Windows SmartScreen and macOS Gatekeeper will warn you on first launch.
> On Android, the phone asks once to allow installing apps from the browser or file manager used, and Play Protect may ask you to confirm: the APK is not published on Google Play. Every version is signed with the same key, so a new APK installs over the previous one and keeps your accounts.
> Each release lists the SHA-256 checksum of every package in `SHA256SUMS.txt`.

<details>
<summary><strong>Linux requirements</strong></summary>

- A Secret Service keyring (GNOME Keyring, KWallet…) and `secret-tool`: Shirmail refuses to store a password in clear text.
  Debian / Ubuntu: `sudo apt install libsecret-tools` · Fedora: `sudo dnf install libsecret`
- Optional, for the rich text editor: WebKitGTK 4.1.
  Debian / Ubuntu: `sudo apt install libwebkit2gtk-4.1-0` · Fedora: `sudo dnf install webkit2gtk4.1`

</details>

<details>
<summary><strong>Signing in with Gmail</strong></summary>

When you sign in with Google, Google shows a screen saying that the app is not verified yet: Shirmail is an independent open-source project, and Google's full verification of mail access requires a paid yearly audit.
You can continue safely (the connection goes from your computer straight to Google), or choose **"Use a Google app password"** in the add-account window: turn on 2-Step Verification in your Google account, create an app password, and paste it.

</details>

## Your data stays yours

| What | Where | |
|---|---|---|
| Messages cache, drafts, outbox | local SQLite database | **encrypted**, never contains a password |
| Passwords and tokens | system vault (Credential Manager, Keychain, Secret Service, Android Keystore) | never on disk in clear |
| Logs | local, kept 7 days | technical events only: no address, no content, no secret |

Shirmail sends **no telemetry** and only connects to the mail, calendar and sign-in servers of the accounts you add.

## Build from source

Requirements: [.NET SDK 10](https://dotnet.microsoft.com/download) (see `global.json`).

```bash
git clone https://github.com/Lejiww/Shirmail.git
cd Shirmail
dotnet build Shirmail.slnx
dotnet run --project src/Shirmail.App
```

Run the tests (unit, integration with local test servers, and headless interface tests):

```bash
dotnet test Shirmail.slnx
```

Build a self-contained executable:

```bash
dotnet publish src/Shirmail.App -c Release -r <win-x64|linux-x64|osx-arm64|osx-x64> --self-contained -o publish
```

Build the Android app (needs the Android workload, `dotnet workload install android`, and a phone with USB debugging):

```bash
dotnet build src/Shirmail.Android -c Debug -r android-arm64 -t:Install
```

Packages (installer, archives, APK, checksums) are made with `python build/make-packages.py` (Python 3.10+, Pillow; Inno Setup 6 for the Windows installer; for the APK, the Android workload and a release key, see the script).

> **Google and Microsoft sign-in** need OAuth client registrations in `config/oauth/` (`google-client.json` as downloaded from the Google Cloud console, `microsoft-client.json` as `{ "client_id": "…" }`).
> Without them, the application builds and runs, and those accounts can still be added with a password or an app password.

## Architecture

A modular monolith with strict boundaries, checked by tests on the compiled assemblies:

```
Shirmail.App            composition root, platform start-up
Shirmail.Desktop        Avalonia views and view models (MVVM)
Shirmail.Mobile         the phone layout of the same view models
Shirmail.Android        Android start-up: web view, notifications, Keystore vault, background checks
Shirmail.Application    use cases and ports
Shirmail.Domain         pure model, no infrastructure
Shirmail.Infrastructure.*
  ├─ Mail               IMAP, SMTP, MIME (MailKit / MimeKit)
  ├─ Storage            SQLite cache, migrations, full-text search (FTS5)
  ├─ Calendar           CalDAV, Google, Microsoft Graph, iCalendar
  ├─ Platform           OAuth, system vaults, notifications, web view
  └─ Scripting          sandboxed rule scripts
```

## Translations

The interface is in English and every visible text comes from a JSON language file.
Adding a language means dropping a `<code>.json` file next to `en.json` in [`src/Shirmail.Desktop/languages`](src/Shirmail.Desktop/languages) (or in the user's `languages` folder): no rebuild needed.
French is included. New translations are very welcome.

## Support the project

Shirmail is free and will stay free, with no ads and no paid features.
If it makes your days a little calmer and you want to help it grow, you can support its development:

<p>
  <a href="https://github.com/sponsors/Lejiww"><img alt="Sponsor on GitHub" src="https://img.shields.io/badge/sponsor-GitHub%20Sponsors-db61a2?logo=githubsponsors&logoColor=white"></a>
  <a href="https://liberapay.com/lejiww/donate"><img alt="Donate using Liberapay" src="https://liberapay.com/assets/widgets/donate.svg"></a>
</p>

Starring the repository, reporting bugs and sharing Shirmail help a lot too.

## Contributing

Bug reports, ideas and pull requests are welcome. Please read [`CONTRIBUTING.md`](CONTRIBUTING.md) first: commits are signed off under the Developer Certificate of Origin (`git commit -s`).
Security issues: see [`SECURITY.md`](SECURITY.md), please do not open a public issue.

## License

Copyright © 2026 Lejiww.

Shirmail is free software, released under the [GNU Affero General Public License v3.0 or later](LICENSE), with an author attribution term (section 7(b)) described in [`NOTICE`](NOTICE): forks must keep *"Based on Shirmail, created by Lejiww"*.
The name and logo are not covered by the license, see [`TRADEMARKS.md`](TRADEMARKS.md). Third-party components and their licenses are listed in [`THIRD-PARTY.md`](THIRD-PARTY.md).
