# Translations

The mods follow the language you picked in the game. Every mod has one file per language in its own folder, `<Mod>/lang/<language>.po`, and that file is built into the DLL. English is the fallback.

| File name | Language | File name | Language |
|---|---|---|---|
| de-DE | German | pl-PL | Polish |
| fr-FR | French | ru-RU | Russian |
| es-ES | Spanish | tr-TR | Turkish |
| it-IT | Italian | jp-JP | Japanese |
| pt-BR | Portuguese (Brazil) | ko-KO | Korean |
| pt-PT | Portuguese (Portugal) | zh-CN | Chinese (simplified) |

The translations were written by an AI with the game's own words for its buildings, resources and windows. If you read one that sounds wrong, you can fix it.

## Correct a text in your own game

1. Make the folder `BepInEx\config\translations` in the game's folder.
2. Start the game in your language. Each mod writes `<Mod>.<language>.original.po` there. That file is only for reading: it is written again at every start.
3. Make a text file `<Mod>.<language>.po` next to it, for example `ColonyInfo.de-DE.po`. Copy in the entries you want to change, each with its `msgid` line, and change the text after `msgstr`.
4. Save it as UTF-8 and start the game again.

Your entries win over the built-in ones. Entries you leave out stay as they are. Updates of the mod don't touch your file.

```
msgid "{0} of {1}"
msgstr "{0} von {1}"
```

- `msgid` is the English text. Don't change it: the mod looks the translation up by it.
- `{0}`, `{1}` and so on are filled in by the mod. Keep all of them; their order may change.
- `\n` is a new line.
- An entry with `msgctxt` is a name or description in the game's own list. Copy that line too.

## Share it

Open an issue or a pull request with the corrected entries, or leave a comment on the mod's Workshop page.

## For developers

- `shared/Lang.cs` is the loader. `build.ps1` compiles it into every mod that has a `lang` folder.
- `Lang.T("text")`, `Lang.F("{0} of {1}", a, b)`, `Lang.N("text")` for texts in a table.
- `node lang-tool.js check` lists missing, unused and broken entries. `list` and `write` help to add texts.
- Log lines and the descriptions in the config files stay English.
