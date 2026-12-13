#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
# Copyright (C) 2026 Lejiww and Shirmail contributors
# Based on Shirmail, created by Lejiww
"""Checks a Shirmail language file against the English reference, or starts a new one.

    python tools/check-translation.py de.json            check one file (path or code)
    python tools/check-translation.py --all              check every file next to en.json
    python tools/check-translation.py --new de "German" "Deutsch"
                                                         write languages/de.json with every key to translate
    python tools/check-translation.py --missing de.json  print the English texts still to translate

Reports, for each file: the keys still missing (shown in English meanwhile), the keys that no longer exist,
the {placeholders} that differ from English, the plural forms the language needs, and problems that make
Shirmail ignore the file. Exit code 1 when a file would be ignored or has a placeholder error.
Only the Python standard library is used.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

LANGUAGES = Path(__file__).resolve().parent.parent / "src" / "Shirmail.Desktop" / "languages"
REFERENCE = "en"
META = "$meta"
MAX_BYTES = 1024 * 1024
CATEGORIES = ("zero", "one", "two", "few", "many", "other")
PLACEHOLDER = re.compile(r"\{([A-Za-z_][A-Za-z0-9_]*)\}")

# The plural forms each language uses, as in src/Shirmail.Desktop/Localization/PluralRules.cs.
PLURALS = {
    "fr": ("one", "many", "other"),
    "pt": ("one", "other"),
    "ja": ("other",), "zh": ("other",), "ko": ("other",), "vi": ("other",), "th": ("other",),
    "id": ("other",), "ms": ("other",), "tr": ("other",),
    "ru": ("one", "few", "many"), "uk": ("one", "few", "many"), "be": ("one", "few", "many"),
    "pl": ("one", "few", "many"),
    "cs": ("one", "few", "other"), "sk": ("one", "few", "other"),
    "ar": ("zero", "one", "two", "few", "many", "other"),
}
DEFAULT_PLURALS = ("one", "other")


def plural_forms(code: str) -> tuple[str, ...]:
    return PLURALS.get(code.split("-", 1)[0].lower(), DEFAULT_PLURALS)


def load(path: Path) -> dict:
    data = path.read_bytes()
    if len(data) > MAX_BYTES:
        raise ValueError(f"larger than {MAX_BYTES // 1024} KB: Shirmail ignores it")
    try:
        # Shirmail accepts // comments and trailing commas; strict JSON is asked here so that every tool can read it.
        content = json.loads(data.decode("utf-8-sig"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise ValueError(f"not valid JSON (UTF-8): {error}") from error
    if not isinstance(content, dict):
        raise ValueError("the file must be one JSON object")
    return content


def placeholders(value) -> set[str]:
    texts = value.values() if isinstance(value, dict) else [value]
    found: set[str] = set()
    for text in texts:
        if isinstance(text, str):
            found.update(PLACEHOLDER.findall(text))
    return found


def resolve(name: str) -> Path:
    path = Path(name)
    if path.exists():
        return path
    candidate = LANGUAGES / (name if name.endswith(".json") else name + ".json")
    if candidate.exists():
        return candidate
    raise SystemExit(f"No language file '{name}' (looked in {LANGUAGES}).")


def check(path: Path, reference: dict, quiet_missing: bool = False) -> bool:
    """Prints the report of one file; False when Shirmail would ignore it or a placeholder is wrong."""
    code = path.stem
    print(f"\n== {path.name}")
    try:
        content = load(path)
    except ValueError as error:
        print(f"  IGNORED: {error}")
        return False

    ok = True
    meta = content.get(META)
    if not isinstance(meta, dict):
        print(f'  IGNORED: no "{META}" object (code, name, nativeName)')
        return False
    if str(meta.get("code", "")).lower() != code.lower():
        print(f'  IGNORED: "{META}.code" is "{meta.get("code")}" but the file is named {path.name}')
        ok = False
    if not meta.get("nativeName"):
        print(f'  IGNORED: "{META}.nativeName" is missing (the name of the language in itself, e.g. "Deutsch")')
        ok = False
    if not meta.get("name"):
        print(f'  note: "{META}.name" is missing (the English name of the language)')

    keys = {k: v for k, v in reference.items() if k != META}
    entries = {k: v for k, v in content.items() if k != META}
    missing = [k for k in keys if k not in entries]
    extra = [k for k in entries if k not in keys]
    forms = plural_forms(code)
    problems: list[str] = []
    empty: list[str] = []
    fallbacks: dict[str, int] = {}

    for key, value in entries.items():
        if key not in keys:
            continue
        english = keys[key]
        if isinstance(value, dict):
            unknown = [c for c in value if c not in CATEGORIES]
            if unknown:
                problems.append(f"{key}: unknown plural form(s) {', '.join(unknown)} (allowed: {', '.join(CATEGORIES)})")
            if "other" not in value:
                problems.append(f'{key}: the "other" form is missing, so Shirmail ignores this text and shows English')
            for form in forms:
                if form not in value and form != "other":
                    fallbacks[form] = fallbacks.get(form, 0) + 1
            if not isinstance(english, dict):
                problems.append(f"{key}: English has one text here, not plural forms")
        elif isinstance(value, str):
            if isinstance(english, dict):
                problems.append(f"{key}: English has plural forms here ({', '.join(english)}); give them too")
            if value.strip() == "" and (english if isinstance(english, str) else "x").strip() != "":
                empty.append(key)
        else:
            problems.append(f"{key}: a text or an object of plural forms is expected")
            continue

        theirs, ours = placeholders(value), placeholders(english)
        if theirs - ours:
            problems.append(f"{key}: unknown placeholder(s) {{{'}, {'.join(sorted(theirs - ours))}}} (English has {{{'}, {'.join(sorted(ours)) or '-'}}})")
            ok = False
        if ours - theirs:
            problems.append(f"{key}: placeholder(s) {{{'}, {'.join(sorted(ours - theirs))}}} not used (the value would not be shown)")

    translated = len(keys) - len(missing) - len(empty)
    share = 100 * translated // len(keys) if keys else 100
    print(f"  {meta.get('nativeName', code)} ({code}): {translated} of {len(keys)} texts translated, {share} %")
    print(f"  plural forms of this language: {', '.join([c for c in CATEGORIES if c in forms or c == 'other'])}")
    if missing:
        print(f"  {len(missing)} missing (English is shown meanwhile){':' if not quiet_missing else ''}")
        if not quiet_missing:
            for key in missing[:40]:
                print(f"    {key}")
            if len(missing) > 40:
                print(f"    ... and {len(missing) - 40} more (--missing lists them all with their English text)")
    if empty:
        print(f"  {len(empty)} empty (English is shown): {', '.join(empty[:10])}{' ...' if len(empty) > 10 else ''}")
    if extra:
        print(f"  {len(extra)} no longer used (can be removed): {', '.join(extra[:10])}{' ...' if len(extra) > 10 else ''}")
    for form, count in fallbacks.items():
        print(f'  note: {count} plural text(s) have no "{form}" form: "other" is shown instead (fine when it reads the same)')
    for problem in problems:
        print(f"  ! {problem}")
    if ok and not problems and not missing and not empty and not extra:
        print("  complete, nothing to fix")
    return ok


def new_language(code: str, name: str, native: str, reference: dict) -> None:
    target = LANGUAGES / f"{code}.json"
    if target.exists():
        raise SystemExit(f"{target} already exists: check it instead.")
    content = {META: {"code": code, "name": name, "nativeName": native, "formatVersion": 1, "status": "draft"}}
    for key, value in reference.items():
        if key == META:
            continue
        if isinstance(value, dict):
            forms = [c for c in CATEGORIES if c in plural_forms(code) or c == "other"]
            content[key] = {c: value.get(c, value.get("other", "")) for c in forms}
        else:
            content[key] = value
    target.write_text(json.dumps(content, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Wrote {target}: {len(content) - 1} texts, in English for now. Translate the values, never the keys,")
    print("keep every {placeholder}, then run: python tools/check-translation.py " + code)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("files", nargs="*", help="language files (path or code) to check")
    parser.add_argument("--all", action="store_true", help="check every language file next to en.json")
    parser.add_argument("--new", nargs=3, metavar=("CODE", "NAME", "NATIVE_NAME"), help="start a new language file")
    parser.add_argument("--missing", metavar="FILE", help="print the keys still to translate with their English text")
    args = parser.parse_args()
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")

    reference = load(LANGUAGES / f"{REFERENCE}.json")
    if args.new:
        new_language(*args.new, reference)
        return 0
    if args.missing:
        content = load(resolve(args.missing))
        for key, value in reference.items():
            if key != META and value != "" and (key not in content or content[key] in ("", None)):
                print(json.dumps({key: value}, ensure_ascii=False)[1:-1] + ",")
        return 0

    paths = [resolve(f) for f in args.files]
    if args.all:
        paths = [p for p in sorted(LANGUAGES.glob("*.json")) if p.stem != REFERENCE]
    if not paths:
        parser.print_help()
        return 2
    results = [check(p, reference, quiet_missing=args.all) for p in paths]
    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
