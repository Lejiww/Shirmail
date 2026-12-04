# Security policy

## Supported versions

Shirmail is in preview. Only the **latest release** published on the [Releases](https://github.com/Lejiww/Shirmail/releases) page receives security fixes. Please check that the problem still happens with that release before reporting it.

| Version | Supported |
|---|---|
| Latest release (preview) | yes |
| Older releases | no |

## Reporting a vulnerability

**Please do not open a public issue, discussion or pull request for a security problem.**

Report it privately through GitHub private vulnerability reporting:
https://github.com/Lejiww/Shirmail/security/advisories/new

Please include:
- the Shirmail version and your operating system;
- a description of the problem and its possible impact;
- the steps to reproduce it, or a proof of concept (for example a crafted message, with no real personal data);
- any idea you have for a fix.

Never send real passwords, tokens or the content of real mailboxes. Use fictional data.

## What to expect

Shirmail is maintained by a single person, on a best-effort basis.

- You should receive an acknowledgement **within a week**.
- The report is then assessed, and you are kept informed of the progress.
- Once a fix is released, the advisory is published. You are credited if you wish.

Please give a reasonable delay for a fix before disclosing the problem publicly.

## Scope

Reports are especially welcome on:

- **Credential handling**: passwords and tokens in the system vault (Credential Manager, Keychain, Secret Service), and any leak to disk, logs or crash reports.
- **HTML and MIME rendering**: script execution, remote content loaded without consent, tracking that bypasses the blocking, misleading links, malformed MIME structures.
- **OAuth sign-in**: the Google and Microsoft flows (PKCE, redirect handling, token storage and refresh).
- **Local cache encryption**: the encrypted SQLite database of messages, drafts and outbox.
- **Attachments**: saving and opening files, risky file types, path handling.
- **TLS**: any way to bypass certificate checks on IMAP, SMTP, CalDAV or sign-in connections.
- **Rule scripts**: escaping the script sandbox.

Out of scope: problems that require an already compromised computer or account, and vulnerabilities of third-party mail providers themselves.
