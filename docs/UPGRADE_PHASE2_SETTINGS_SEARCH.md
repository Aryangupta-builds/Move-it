# Upgrade Phase 2: settings search (Windows and Android)

Status: written, NOT compiled, NOT run on a device (no .NET SDK, Kotlin compiler or Gradle in this environment). Checked with `tools/test_settings_search.py` only.

## Rule
The search may only find settings that really exist on the screen. The index is still read from the real Settings page, so nothing can be listed that is not there.
The new catalog only adds the words people type for a real setting. A test fails when a catalog title is not a real setting.

## Windows
- `src/Search/SettingsCatalog.cs` (new): 25 real settings with extra search words and 6 suggestion words ("rename", "download", "tray", "utilities", "dark", "notification").
- `src/App/SettingsNav.cs`: `BuildSettingsIndex` adds the catalog words of a setting to its caption words (`SettingsCatalog.WordsFor`). When nothing is found, the empty state shows tappable suggestion chips (`SuggestionChips`, uses the existing `WrapRow`) that fill the search box.
- Unchanged: the inline controls on each result (switch, drop-down, theme choice, button), "Set to Dark", Enter on the first result, the Help results, Ctrl+K Smart Search.

## Android
- `SettingsSearch.kt` (new, no views): word-level ranking instead of a plain "contains": synonyms ("dark" = theme, "download" = folder), plural endings, one typo for words of 5+ letters, title matches before caption matches, weak matches dropped next to a strong one, at most 8 results.
- `MainActivity.showSettingsCategories`: the index is a list of `SettingsSearch.Entry` built from the real rows, the results show a count and the category of each row, and "No setting matches" offers suggestion buttons.

## Not changed
Transfer engine, protocol, pairing, security, Phase 1 Sender / Receiver screens.
