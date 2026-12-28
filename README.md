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
  <img src=".github/assets/stacks-dark.png" alt="The Stacks page in the dark theme: the stacks ordered by size and the card of Shopping Deals" width="900">
</p>
<p align="center">
  <sub><strong>Stacks, ordered by size.</strong> One row per sender, with how many messages it sent and how much room they take: who fills the mailbox shows at a glance. Each stack opens on its rhythm, its figures and its messages.</sub>
</p>

<p align="center">
  <img src=".github/assets/cleanup-dark.png" alt="The Clean-up window on the same mailbox: space used on the server, then one row per sender, Shopping Deals first with 3,847 messages and 1.8 GB, and the buttons Unsubscribe, Archive all and Delete all" width="900">
</p>
<p align="center">
  <sub><strong>Clean-up, by sender.</strong> Then act on what you saw: for each sender, unsubscribe, archive everything or move everything to the Trash. Starred messages stay where they are.</sub>
</p>

## New in 0.1.17

- **S/MIME**: sign, encrypt, verify and decrypt messages with the certificates of each account. A message is never sent unprotected after a failure, and decrypted text is never written to disk. [More below](#sign-and-encrypt-with-smime).
- **Keyboard shortcuts you can change** in Settings → Keyboard shortcuts: record one by pressing it, add a second, reset one or all. They work on AZERTY and QWERTY keyboards. [More below](#work-from-the-keyboard).
- **Eight languages**: English, French, German, Spanish, Italian, Brazilian Portuguese, Dutch and Polish, chosen in Settings → General.
- **Colour palettes**: Ocean, Forest, Plum or your own seven colours, in light and dark. Tried live on every window, applied or cancelled, with contrast checked and fixed in one click. [More below](#make-it-yours).
- **Login codes**: in a sign-in or verification message you open, the code gets a Copy button. It is found on this device only, never in spam, trash, drafts or sent mail, and never kept.

<details>
<summary><strong>Earlier versions</strong></summary>

**0.1.14**
- **Move your accounts to another device**: Settings → General → Backup writes them, passwords and sign-ins included, to a file encrypted with a passphrase you choose; restoring adds the accounts that are not there yet.

**0.1.10 to 0.1.15**
- **Stacks**: your mail grouped by sender, organization, kind of mail (people, newsletters, notifications, mailing lists), the address or alias it was sent to, list, account or attachments, with actions on a whole stack. [More below](#stacks-your-mail-by-sender).
- **Four mail layouts**: Classic, Reading pane below, List only and Table, picked from drawings in Settings → Appearance.
- **A richer message list**: the beginning of each message on zero, one or two lines, three densities, sender pictures on or off, and quick actions on hover (archive, delete, read or unread, star).
- **AI assistants through MCP**: let an assistant read, sort and answer your mail, with the access you choose, account by account, and your approval before anything is sent or deleted for good.
- **Built-in updates on every system**, checked against the release's SHA-256, and new **Linux packages**: `.deb`, `.rpm`, Arch `.pkg.tar.zst` and `.AppImage`.
- **Translations without rebuilding**: drop a language file next to the application, and check it with one command.
- **A safer Clean-up**: starred messages are always kept, and it explains what frees space and what does not.

</details>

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
  <img src=".github/assets/mailbox-light.png" alt="The inbox in the light theme: folders, message list with the beginning of each message, and a message with two attachments" width="900">
</p>

Each row shows the sender, the subject and the beginning of the message, on zero, one or two lines. Choose a compact, comfortable or spacious list, and hover a row to archive, delete, mark it read or star it without opening it.

**Pick the layout that fits your screen** (Settings → Appearance → Mail layout): *Classic*, the message next to the list; *Reading pane below*, the list across the whole width and the message under it; *List only*, the message opening in place of the list, as on a phone; or *Table*, one line per message in columns you sort by sender, subject, size or date.

<p align="center">
  <img src=".github/assets/layout-table-dark.png" alt="The Table layout, dark theme: one line per message with sender, subject and preview, size and date columns" width="900">
</p>

### Stacks: your mail by sender

Open **Stacks** and the list of messages becomes a list of senders: one row per sender with how many messages and how many unread, and its latest subject. The stacks with the most messages come first; order them instead by the newest message, by unread messages or by space taken. A stack you pin stays on top. Group by **organization** (everyone from the same domain), by **kind of mail** (people, newsletters, notifications, mailing lists), by **your address** (which address or alias the mail was sent to), by **mailing list**, by **account**, or keep only the senders of **attachments** to find a document again.

Order the stacks by size to see at once who fills the mailbox. Pick a stack to see its rhythm over the last 12 weeks, how often you replied, how much room it takes, and its messages, the newest first and all of them in one click: write to the sender, mark everything read, archive or delete everything at once (to the Trash, after asking, starred messages kept unless you say otherwise). A newsletter's stack opens **Clean-up** on that very sender, to unsubscribe, clear its old mail and create a rule; when several of your accounts receive it, you pick the account to clean up. After a group action, Shirmail says what was done, then whether the server has it. Grouped by address, Shirmail points out an address that new senders started writing to after one of them: it may have been passed on.

Stacks group the messages **already downloaded to your device**, and say so: the page shows how many that is out of what the server holds, downloads older messages in one click, and leads to the setting of how many messages each folder lists at first.

<p align="center">
  <img src=".github/assets/stacks-dark.png" alt="The Stacks page in the dark theme: the stacks ordered by size and the card of Shopping Deals" width="900">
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

**Trust a sender, not a name.** You can let the images of a sender you know load by themselves, but only you can add it, from one of its messages, and only if that message passed **DMARC** for its domain, as checked by your own mail server. After that, its images load only for messages that pass DMARC again: a message that merely *claims* to come from that sender stays blocked. Tracking pixels stay blocked even for trusted senders.

<p align="center">
  <img src=".github/assets/trackers-light.png" alt="A newsletter with two remote images and one tracking pixel blocked, and the buttons to load them" width="900">
</p>

### Sign and encrypt with S/MIME

Import the certificate of an account in its settings, and Shirmail signs and encrypts the messages you choose, with a separate copy for each Bcc recipient. A message that cannot be protected is never sent unprotected. An encrypted message you receive is decrypted on your device, each time you open it: only its encrypted form is kept. Above the message, Shirmail says whether it was encrypted, who signed it, whether the certificate is trusted, whether its revocation was checked, and whether the signer is the sender shown.

<p align="center">
  <img src=".github/assets/smime-light.png" alt="An encrypted and signed message: above the text, the lines Encrypted, Digitally signed, trusted certificate, revocation not checked and signer is the sender shown" width="900">
</p>

### Let an AI assistant manage your mail

Any assistant that speaks MCP (Model Context Protocol), such as a desktop chat app or a code editor, can use Shirmail once you allow it in Settings → Assistants: read and search every mailbox, sort, snooze, block senders, unsubscribe, answer, and write, test and save mail rules and their JavaScript scripts. You choose what it may do (read only, read and organize, or everything), you can give it less with one account or close an account to it entirely (an account you add later starts closed), Shirmail asks you before each message it sends and before anything is deleted for good, and the settings list what it did. To connect one, add this server to its MCP configuration (Settings → Assistants shows it with the exact path and a button to copy it):

```json
{ "mcpServers": { "shirmail": { "command": "shirmail", "args": ["mcp"] } } }
```

### Work from the keyboard

The everyday actions have a shortcut, without Ctrl for the most common ones: J and K move in the list, R replies, A replies to all, F forwards, E archives, S stars, C writes a message, / searches. **Ctrl+K** (or F1, or ?) opens the command bar: type a few letters to find any action, folder or setting, with its shortcut next to it when it has one.

These shortcuts can be changed in Settings → Keyboard shortcuts: record a new one by pressing it, add a second one, remove one, or go back to the defaults for one action or for all. A key already used elsewhere is never taken silently: you choose to cancel or to reassign it. Single-key shortcuts can be turned off, for speech input or keys pressed by accident; menus, tooltips and the command bar always show the shortcuts in force.

<p align="center">
  <img src=".github/assets/commands-light.png" alt="The command bar over the inbox, listing Reply, Reply all and other actions with their shortcuts" width="900">
</p>
<p align="center">
  <img src=".github/assets/shortcuts-light.png" alt="Settings, Keyboard shortcuts: single-key shortcuts switched on, a search field, and each action with its keys, a button to remove each key and an Add button" width="700">
</p>

### Make it yours

Pick a colour palette in Settings → Appearance: Shirmail's own, Ocean, Forest, Plum, or your own seven colours, each in light and dark. A palette is tried on every open window before you apply or cancel it; for your own colours, Shirmail points out a text that reads badly and fixes it in one click. Text size, density and the accent colour are set on the same page.

<p align="center">
  <img src=".github/assets/palette-ocean-dark.png" alt="The inbox in the Ocean palette, dark theme: deep blue surfaces and light blue accents" width="900">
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
| Linux (x64) | `.deb` (Debian, Ubuntu, Mint), `.rpm` (Fedora, openSUSE), `.pkg.tar.zst` (Arch, Manjaro), `.AppImage` (any distribution), or `.tar.gz` then `./shirmail/install.sh` |
| Android 8+ (arm64) | `Shirmail-<version>-android.apk`, opened on the phone |

> **Preview builds are not code-signed yet.** Windows SmartScreen and macOS Gatekeeper will warn you on first launch.
> On Android, the phone asks once to allow installing apps from the browser or file manager used, and Play Protect may ask you to confirm: the APK is not published on Google Play. Every version is signed with the same key, so a new APK installs over the previous one and keeps your accounts.
> Each release lists the SHA-256 checksum of every package in `SHA256SUMS.txt`.
> Afterwards, Shirmail finds, checks and installs its new versions itself when you click (Settings → General → Updates); a Linux system package asks for your password, as the system's own updates do.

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
| Contacts of your phone (optional) | read on the phone if you allow it, to show the names you saved | in memory only, never stored nor sent |
| S/MIME private keys | local files, sealed with a key kept in the system vault | never on disk in clear; decrypted messages are never written to disk |
| Accounts file (Settings → General → Backup), only if you write one | where you save it | **always encrypted** with a passphrase you choose (AES-256-GCM); to move your accounts to another device |
| Logs | local, kept 7 days | technical events only: no address, no content, no secret |

Shirmail sends **no telemetry** and connects to the mail, calendar and sign-in servers of the accounts you add. One exception, which you can switch off in Settings → General → Updates: when it starts, then once a day, it asks GitHub which version of Shirmail is the latest. That request carries no identifier and nothing about you or your mail. Shirmail can then download the package of the new version for your copy (Windows installer or archive, AppImage, DEB, RPM, Arch, macOS, Android), check its SHA-256 against the release, and install it when you click.

AI assistants reach Shirmail only if you turn them on (Settings → Assistants), through a channel on this computer reserved for your user account: no network port is opened. What an assistant reads goes to the provider of that assistant, under its own terms.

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
- S/MIME: encrypted messages decrypted on your device, signatures checked, with the signer, the trust and the revocation shown separately
- Attachments saved, or opened with an explained confirmation for risky files

**Writing**
- Rich text editor with formatted signatures, images included
- Recipient chips and suggestions, local contact cards
- Undo send, scheduled send, templates and follow-up reminders
- S/MIME signing and encryption, chosen per account and per message, with a separate copy for each Bcc recipient; never sent unprotected after a failure

**Organizing**
- Local search with a rich syntax (`from:`, `subject:`, `"exact phrase"`, `-word`, wildcards), filters (unread, starred, with attachments) and server search
- Rules with combined conditions, multiple actions and optional scripts
- Stacks: mail grouped by sender, organization, kind, address or alias, list, account or attachments, with group actions
- Four layouts (classic, reading pane below, list only, table), three densities, previews on 0 to 2 lines
- Clean-up tools for big mailboxes: by sender, by age, by size, subscriptions, automatic clean-ups
- Blocked and allowed senders
- AI assistants through MCP: every mailbox, rules and scripts, with the access you choose and your approval before sending

**Calendar**
- One calendar per account: CalDAV, Google and Microsoft, or local
- Day, week and month views, recurring events, reminders
- Meeting invitations by e-mail (iTIP / iMIP) with any provider

**On Android:** a list and a message one at a time, the folders in a side menu, a week shown as a list of days, notifications for new mail and reminders, and the mail checked in the background. People appear under the names saved in your phone if you allow it, and Settings → Permissions shows every permission with a switch.

**Everywhere:** light and dark themes, colour palettes and an accent colour of your choice, adjustable text size, notifications set for all accounts at once or for each one, full keyboard use, screen-reader labels, encrypted local cache, passwords kept in the system vault, notification-area icon, single instance.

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
Shirmail.Mcp            MCP server for AI assistants, over the use cases
```

## Translations

The interface is in English and every visible text comes from a JSON language file: translating Shirmail takes a text editor, no build tools.
In Settings → General → Language, **Open the languages folder**, drop a `<code>.json` file there and **Reload languages**: the language appears at once, with how much of it is translated, and any text not translated yet stays in English.
`python tools/check-translation.py --new sv "Swedish" "Svenska"` starts a file with every text to translate, and `python tools/check-translation.py sv` checks it (missing texts, placeholders, plural forms).
English, French, German, Spanish, Italian, Brazilian Portuguese, Dutch and Polish are included. New translations are very welcome: see [TRANSLATING.md](TRANSLATING.md).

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
