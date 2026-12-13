# Third-party components and licenses

All the licenses below are compatible with the AGPL-3.0-or-later. Any new dependency must be added here **before** it is merged.

| Component | Version | License | Use | Shipped |
|---|---|---|---|---|
| Avalonia (+ Desktop, Themes.Fluent, Controls.ColorPicker, Skia, Headless.XUnit) | 12.1.4 | MIT | Cross-platform interface, headless UI tests | yes (Headless: tests only) |
| Avalonia.Android | 12.1.4 | MIT | The interface on Android | yes (Android app) |
| .NET for Android (runtime and Mono.Android bindings) | 10.0 | MIT | Android runtime of the app | yes (Android app) |
| AndroidX libraries, Kotlin standard library and coroutines, Guava ListenableFuture, JSpecify, JetBrains annotations (Xamarin.* bindings) | as resolved by Avalonia.Android | Apache-2.0 (bindings: MIT) | Android support libraries pulled in by Avalonia.Android | yes (Android app) |
| Avalonia.Fonts.Inter (Inter font) | 12.1.4 | MIT (package) / SIL OFL 1.1 (font) | Typography | yes |
| Font Awesome Free (Solid/Regular fonts) | 7.3.1 | SIL OFL 1.1 (fonts), CC BY 4.0 (icons), MIT (code) | Icons through `IconFactory` | yes: `src/Shirmail.Desktop/Assets/Fonts/` + `FontAwesome-LICENSE.txt` |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM (observables, commands) | yes |
| MailKit / MimeKit | 4.18.2 | MIT | IMAP, SMTP, MIME | yes |
| DnsClient | 1.8.0 | Apache-2.0 | SRV and MX records for discovering an account's settings | yes |
| Ical.Net | 5.2.4 | MIT | Reading and writing iCalendar, calendar recurrences | yes |
| NodaTime (transitive, from Ical.Net) | 3.2.2 | Apache-2.0 | Calendar time zones | yes |
| Jint | 4.18.2 | BSD-2-Clause | JavaScript interpreter for rule scripts, in a sandbox. 4.18.2 at least: earlier versions let a script reach .NET types (GHSA-w2w8-h26g-7qx3, GHSA-7m9w-cr38-h9m8) or crash the application (GHSA-7rgm-vqmm-jh8x) | yes: license text in `build/licenses/Jint-LICENSE.txt` (not included in the package) |
| Acornima (transitive, from Jint) | 1.9.1 | BSD-3-Clause | JavaScript parsing | yes: `build/licenses/Acornima-LICENSE.txt` |
| HtmlSanitizer | 9.2.1039 | MIT | Cleaning the HTML of received messages | yes |
| AngleSharp / AngleSharp.Css (transitive, from HtmlSanitizer) | 1.7.2 / 1.0.2 | MIT | HTML and CSS parsing | yes |
| Avalonia.HtmlRenderer (AvaloniaUI, port of HTML Renderer) | 12.0.0 | MIT (HTML Renderer: BSD-3-Clause) | Displaying HTML without JavaScript or network access | yes |
| NativeWebView (+ Core, Interop, Platform.Windows/Linux/macOS) | 12.0.4.9 | MIT | Hosts the rich text editor in the system web view | yes |
| Microsoft.Web.WebView2 (SDK, transitive) | 1.0.3800.47 (version resolved by NativeWebView) | Microsoft BSD-3-Clause-style license (`LICENSE.txt` in the package) | Access to the WebView2 runtime on Windows | yes (loader) |
| Tmds.DBus.Protocol (transitive) | 0.94.1 | MIT | D-Bus communication on Linux | yes |
| TipTap 3.31.4 and ProseMirror (39 npm packages) | see `src/Shirmail.Desktop/editor/THIRD-PARTY-LICENSES.txt` | MIT | WYSIWYG editor, bundled in `editor/editor.js` | yes: licenses shipped in `editor/THIRD-PARTY-LICENSES.txt` |
| esbuild | 0.28.2 | MIT | Builds `editor.js` | no (build tool) |
| Microsoft.Extensions.DependencyInjection / Logging | 10.0.14 | MIT | Composition, logging | yes |
| Microsoft.Data.Sqlite.Core | 11.0.0 | MIT | Local cache | yes |
| SQLite3 Multiple Ciphers (SQLite3MC.PCLRaw.bundle, .lib, .provider) | 2.7.1 | MIT | Native SQLite engine with encryption of the local cache | yes |
| SQLitePCLRaw.core (transitive) | 3.0.5 | Apache-2.0 | .NET binding for the SQLite engine | yes |
| SQLite | 3.x | Public domain | Local database | yes |
| GreenMail (Docker image `greenmail/standalone:2.1.14`) | 2.1.14 | Apache-2.0 | IMAP/SMTP server for integration tests | no (tests only) |
| Inno Setup | 6.x | Inno Setup License (free, permissive) | Builds the Windows installer (locally) | no (build tool) |
| appimagetool | 1.9.1 (SHA-256 checked in `build/linux/Dockerfile`) | MIT | Builds the AppImage (locally, in a container) | no (build tool) |
| AppImage type 2 runtime | 20251108 (SHA-256 checked in `build/linux/Dockerfile`) | MIT | Starts the AppImage and mounts its contents | yes (head of the AppImage file) |
| dpkg-deb, rpmbuild, bsdtar, zstd (Debian image `debian:trixie-slim`) | Debian 13 | GPL-2.0+ / LGPL / BSD-2-Clause / BSD-3-Clause | Build the DEB, RPM and Arch packages (locally, in a container) | no (build tools) |
| Pillow | n/a | MIT-CMU (HPND) | Generates the icons from the logo (`build/make-icon.py`) | no (build tool) |
| xunit.v3, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk | 3.2.2 / 3.1.5 / 18.11.0 | Apache-2.0 / MIT | Tests | no |

Attribution shown in the application: **Settings → About** screen.
Font Awesome Free: "Font Awesome Free by Fonticons, Inc. — https://fontawesome.com".
