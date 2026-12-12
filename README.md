<p align="center">
  <img src="build/shirmail-logo-icon.png" alt="Shirmail logo" width="96">
</p>

<h1 align="center">Shirmail</h1>

<p align="center">
  <strong>See what fills your mailbox, then clear it without losing the mail you care about.</strong>
</p>

<p align="center">
  Shirmail is an open-source mail and calendar client for Windows, macOS, Linux and Android.<br>
  It connects directly to the providers you already use: no account with us, no server of ours in between.
</p>

<p align="center">
  <a href="https://github.com/Lejiww/Shirmail/releases/latest"><strong>⬇ Download the latest release</strong></a>
  &nbsp;·&nbsp; <a href="#install">Install notes</a>
  &nbsp;·&nbsp; <a href="#everyday-mail">What it does</a>
</p>

<p align="center">
  <a href="https://github.com/Lejiww/Shirmail/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/Lejiww/Shirmail?label=release&color=0f766e"></a>
  <img alt="Platforms: Windows, macOS, Linux, Android" src="https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux%20%7C%20Android-3f3f46">
  <a href="LICENSE"><img alt="License: AGPL-3.0-or-later" src="https://img.shields.io/badge/license-AGPL--3.0--or--later-0f766e"></a>
  <img alt="Status: preview" src="https://img.shields.io/badge/status-preview-f59e0b">
</p>

<p align="center">
  <img src=".github/assets/cleanup-dark.png" alt="The Clean-up window: space used on the server, then one row per sender with its message count, size and unread count, and the buttons Unsubscribe, Archive all and Delete all" width="900">
</p>
<p align="center">
  <sub><strong>Clean-up, by sender.</strong> How full the mailbox is at your provider, then who fills it: for each sender, unsubscribe, archive everything or move everything to the Trash. Starred messages stay where they are.</sub>
</p>

## Clean up a full mailbox

Your provider says the mailbox is almost full, and you do not know where to start. Open **Clean-up**, pick an account, and Shirmail reads a short summary of every received message on the server (sender, date, size) without downloading the messages.

- **Senders.** Who sends the most, how much room it takes, how much of it is unread. Clear a whole sender at once, or leave the mailing list: with the standard one-click request when the list supports it, otherwise by e-mail or on its web page. Shirmail tells you which, and asks first.
- **Old mail.** Count the messages older than an age, in one folder or in all received mail, then archive them, mark them read or move them to the Trash.
- **Large mail.** The largest messages, one by one, or everything above a size moved to the Trash.
- **Automatic.** Keep a folder tidy from now on: once a day, its messages older than the age you choose are archived, marked read or moved to the Trash, with a journal of what was done.

What it does, precisely:

- **Starred messages are kept.** Sender actions and automatic clean-ups always skip them. Old mail and Large mail have a *Keep starred messages* box, ticked by default. The only way to remove a starred message from here is to pick that one message yourself in the list of the largest.
- **Deleting means moving to the Trash**, on the server. Nothing is erased for good by a clean-up, and you can take messages back until the Trash is emptied.
- **Space comes back when the Trash is emptied**, by you or by your provider's own schedule. Archiving moves messages to another folder and frees nothing. Unsubscribing stops future mail and frees nothing either.
- **The bar shows the space used at your provider**, as the server reports it (some servers do not, and Shirmail says so). It is not the copy on your device: what Shirmail downloads ahead is a separate setting, under *Downloads and offline*.

## Everyday mail

Clean-up is one window of a complete mail client. Once the mailbox is back under control, the rest is there for every day, on the computer and on the phone.

<p align="center">
  <img src=".github/assets/mailbox-light.png" alt="The inbox in the light theme: folders, message list and a message with two attachments" width="900">
</p>

<p align="center">
  <img src=".github/assets/phone-inbox-light.png" alt="Shirmail on a phone: the inbox" width="240">
  <img src=".github/assets/phone-message-dark.png" alt="Shirmail on a phone: a message, dark theme" width="240">
  <img src=".github/assets/phone-calendar-light.png" alt="Shirmail on a phone: the week as a list of days" width="240">
</p>
<p align="center"><sub><strong>On Android</strong>, the same application laid out for a phone: the inbox, a message, the week as a list of days.</sub></p>

### Sort several mailboxes in one place

Add your accounts (Gmail, Outlook, your provider, your own server) and read them together: *All inboxes*, plus unified Unread, Flagged, Sent, Drafts and Spam, with a dot telling which account a message belongs to. Each account keeps its own folders, signature and settings. Archive with `E`, star with `S`, delete with `Delete`, snooze for later, or let rules file mail as it arrives.

<p align="center">
  <img src=".github/assets/unified-dark.png" alt="All inboxes: messages of two accounts in one list, dark theme" width="900">
</p>

### Read a message without telling the sender

Remote images are not loaded until you ask, so opening a newsletter does not report back to whoever sent it. Tracking pixels are counted apart and are not loaded with the other images. Scripts never run, a link shows its real address before it opens, and *Message details* explains SPF, DKIM, DMARC and the route the message took.

<p align="center">
  <img src=".github/assets/trackers-light.png" alt="A newsletter with two remote images and one tracking pixel blocked, and the buttons to load them" width="900">
</p>

### Keep working offline

Messages are kept in an encrypted local database, so they open without a connection. Archive, move, flag, delete or write while offline: each action shows at once and is queued, then sent to the server when the connection is back, without duplicates. You choose how much is downloaded ahead.

### Answer an invitation, check your week

A meeting invitation shows its date and place above the message, with Accept, Maybe and Decline, and the organizer is told if you want. The calendar holds one calendar per account (CalDAV, Google, Microsoft, or local to the device), in day, work-week, week and month views, with recurring events and reminders.

<p align="center">
  <img src=".github/assets/invitation-light.png" alt="An invitation in a message, with Accept, Maybe and Decline" width="900">
</p>
<p align="center">
  <img src=".github/assets/calendar-light.png" alt="The calendar, week view, with the events of two calendars" width="900">
</p>

## Install

Download the package for your system from the [latest release](https://github.com/Lejiww/Shirmail/releases/latest), add an account (address and password, or Google / Microsoft sign-in) and your mail appears. There is no Shirmail account to create.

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

Shirmail sends **no telemetry** and connects to the mail, calendar and sign-in servers of the accounts you add. One exception, which you can switch off in Settings → General → Updates: when it starts, then once a day, it asks GitHub which version of Shirmail is the latest. That request carries no identifier and nothing about you or your mail. On Windows, a copy set up by the installer can then download the new installer, check its SHA-256 against the release, and install it when you click; other copies show a link to the download page.

## All features

<details>
<summary><strong>Mail, reading, writing, organizing, calendar</strong></summary>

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

**Writing**
- Rich text editor with formatted signatures, images included
- Recipient chips and suggestions, local contact cards
- Undo send, scheduled send, templates and follow-up reminders

**Organizing**
- Local search with a rich syntax (`from:`, `has:attachment`, `-word`, wildcards) and server search
- Rules with combined conditions, multiple actions and optional scripts
- Clean-up tools for big mailboxes: by sender, by age, by size, subscriptions, automatic clean-ups
- Blocked and allowed senders

**Calendar**
- One calendar per account: CalDAV, Google and Microsoft, or local
- Day, week and month views, recurring events, reminders
- Meeting invitations by e-mail (iTIP / iMIP) with any provider

**On Android:** a list and a message one at a time, the folders in a side menu, a week shown as a list of days, notifications for new mail and reminders, and the mail checked in the background.

**Everywhere:** light and dark themes, accent colour of your choice, adjustable text size, full keyboard use, screen-reader labels, encrypted local cache, passwords kept in the system vault, notification-area icon, single instance.

</details>

<details>
<summary><strong>More screenshots</strong></summary>

| | |
|---|---|
| ![Dark theme](.github/assets/mailbox-dark.png) | ![Writing a message](.github/assets/compose-dark.png) |
| **Dark theme** with the anthracite palette | **Writing**: recipient chips, attachments, scheduled send |
| ![Search syntax](.github/assets/search-dark.png) | ![Message details](.github/assets/details-light.png) |
| **Search** with fields, exclusions and wildcards | **Message details**: SPF, DKIM, DMARC and route |

</details>

<sub>Screenshots of the real application, taken by its automated interface tests with fictional data.</sub>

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
