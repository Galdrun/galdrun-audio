---
title: Mobile app languages
type: decision
permalink: galdrun/decisions/mobile-app-languages
tags:
- mobile-gui
- localization
---

# Mobile app languages

Mobile app (Avalonia) is localized with flat JSON files, not resx: `mobile-gui/src/Multiroom.App/Lang/<code>.json` (embedded resources), read by `Loc.cs`. A new language = one more file with all keys of `en.json`; `_name` is its name in the picker. English and German exist (uncommitted work on main after ec19880).

## Observations
- [decision] JSON per language over resx: one file to copy and translate, no satellite assemblies, no designer class #localization
- [decision] XAML uses `{vm:Tr Key}` (observable binding, follows a language switch live); `Fmt` converter replaces StringFormat; `LocKey` translates ids (`Page.`, `Kind.`) #localization
- [decision] Page/section/kind ids stay English because logic compares them (SelectedPage == "Home", ConverterParameter=App); only display goes through Loc #localization
- [fact] Language setting is the first in Settings → App; saved as `Preferences.Language`, read synchronously in `ShellViewModel`'s constructor; none saved → phone language (`Loc.SystemLanguage`), else English #localization
- [fact] `Loc.Watch` holds callbacks weakly; shell `Relocalize()` raises PropertyChanged("") on every page model; stored server/status texts refresh on next update, static option lists on next start #localization
- [fact] Tests pin UI culture to en-US (`tests/Multiroom.App.Tests/EnglishTexts.cs`); `LanguageTests` checks every language has English's keys and `{n}` placeholders #testing

## Relations
- part_of [[Mobile App]]
