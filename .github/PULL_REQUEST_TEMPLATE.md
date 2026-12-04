## What

<!-- What does this pull request change? -->

## Why

<!-- The problem it solves. Link the issue if there is one (e.g. "Fixes #123"). -->

## Tests

<!-- What did you run, and what was the result? -->

- [ ] `dotnet build Shirmail.slnx` succeeds with no warnings
- [ ] `dotnet test Shirmail.slnx` passes
- [ ] New or changed behavior is covered by tests

## Screenshots

<!-- For interface changes: one screenshot in the light theme and one in the dark theme. Use fictional data only. -->

## Checklist

- [ ] My commits are signed off (`git commit -s`) under the [Developer Certificate of Origin](https://developercertificate.org/)
- [ ] No hard-coded UI text: every visible text has a key in `en.json`, and the other language files are updated when possible
- [ ] Colours and sizes come from theme resources, icons from `IconFactory`
- [ ] Any new dependency has an AGPL-compatible license and is listed in `THIRD-PARTY.md`
- [ ] No real password, token or e-mail address anywhere in the change
