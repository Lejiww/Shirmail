# Translating Shirmail

Every text of Shirmail comes from one JSON file per language. English (`en.json`) is the reference; any other language is a file next to it. Shirmail ships with English, French, German, Spanish, Italian, Brazilian Portuguese, Dutch and Polish. You need no build tools and no programming: a text editor is enough, and Shirmail shows your file as soon as it is in the right folder.

## Try a translation in Shirmail

1. In Shirmail, open **Settings → General → Language** and click **Open the languages folder**. This is your own folder (`%APPDATA%\Shirmail\languages` on Windows, `~/.config/Shirmail/languages` on Linux, `~/Library/Application Support/Shirmail/languages` on macOS).
2. Put your file there, named after the language code: `de.json`, `pt-BR.json`, `zh-Hans.json`…
3. Click **Reload languages**, then choose your language in the list. The list shows how much of each language is translated.

A file in this folder takes precedence over the one shipped with Shirmail, text by text: to fix a few texts of an existing language, a file with only those texts (and the `$meta` block) is enough.

## Start a new language

With the source code (`git clone`), one command writes a file with every text to translate, still in English:

```
python tools/check-translation.py --new sv "Swedish" "Svenska"
```

Without it, copy [`src/Shirmail.Desktop/languages/en.json`](src/Shirmail.Desktop/languages/en.json), rename it, and change its `$meta` block:

```json
"$meta": {
  "code": "sv",
  "name": "Swedish",
  "nativeName": "Svenska",
  "formatVersion": 1,
  "status": "draft"
}
```

- `code` must be the name of the file, and a language code .NET knows (`de`, `pt-BR`, `sr-Latn`…). Shirmail ignores a file whose code does not match.
- `name` is the name in English; `nativeName` is the name of the language in itself, as the list shows it.
- `status`: `draft` while the work goes on, `complete` when every text is translated and checked.

## Rules for each text

- **Translate the values, never the keys.** `"action.cancel": "Abbrechen"`.
- **Keep every `{placeholder}`** exactly as written: `{count}`, `{sender}`, `{account}`… They are replaced by numbers, names and addresses. You may move them in the sentence.
- `\n` is a line break; keep it where English has one.
- Keyboard shortcuts written in a text (`Ctrl+Z`) stay as they are.
- A text missing from your file, or left empty, is shown in English: nothing breaks while the translation is incomplete.
- Some texts are shown on a phone instead of a computer: their key ends with `.phone`.
- Keep the tone of the English: short, plain, no exclamation marks, the user addressed directly.

### Plural forms

Texts that depend on a number are objects with one entry per plural form, as defined by the [Unicode CLDR](https://www.unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html):

```json
"list.unread": {
  "one": "{count} ungelesen",
  "other": "{count} ungelesen"
}
```

- The forms are `zero`, `one`, `two`, `few`, `many` and `other`. **`other` is always required**: without it the text is shown in English.
- Give the forms your language uses (`one`, `few`, `many` and `other` for Russian or Polish, only `other` for Japanese). The checker below tells you which ones.
- The rules for each language are in [`PluralRules.cs`](src/Shirmail.Desktop/Localization/PluralRules.cs). A language not listed there uses `one` (exactly 1) and `other`; if yours needs more, say so in your pull request.

## Check your file

```
python tools/check-translation.py de
python tools/check-translation.py --all
python tools/check-translation.py --missing de   # the English texts still to translate, ready to paste
```

The checker (Python 3, nothing to install) reports:

- what would make Shirmail ignore the file (invalid JSON, `$meta` missing or not matching the file name, more than 1 MB);
- the share of texts translated, the texts missing and those no longer used;
- every `{placeholder}` that differs from English;
- plural texts without `other`, or without a form your language uses.

## Send it

Open a pull request that adds `src/Shirmail.Desktop/languages/<code>.json` (see [CONTRIBUTING.md](CONTRIBUTING.md): commits are signed off with `git commit -s`). If you do not use Git, open an issue and attach the file. When English texts change in a later version, the checker shows what is new for your language.

Translations are released under the project's license, AGPL-3.0-or-later.
