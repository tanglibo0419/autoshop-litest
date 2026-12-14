# AutoShop FE archives

Use this workflow for native `.fe` files that contain a single, source-bearing AutoShop LiteST FB. The user-owned `FB-v1.0.fe` sample was independently decoded and matched to its native clipboard copy. Its 124 variable records and 10,263 source bytes matched exactly.

## Commands

Run from the skill directory or supply the absolute path to the script. The script requires Python 3.9 or later and the standard library.

```powershell
python scripts/fe_archive.py inspect "C:\path\original.fe"
python scripts/fe_archive.py extract "C:\path\original.fe" "C:\path\new-extraction"
python scripts/fe_archive.py build "C:\path\original.fe" "C:\path\new.fe" --name SameLengthName --source "C:\path\replacement.st"
```

- `inspect` reports archive identity, export version, source size, and the typed variable records. `extract` writes source as UTF-8 and the variable table as CSV.
- `build` preserves the original interface, export version, and archive metadata. The optional replacement name must be an ASCII identifier of the same length as the original. The optional replacement source must be ASCII with the original byte count and line-break count and style. These limits keep archive offsets and the saved line metadata in place. The destination must be a new `.fe` file.
- For a changed interface, a shorter or longer source, or a new FB with no compatible template, use AutoShop's native **Export FB** with **Source Visible** selected. A clipboard binary is a separate format and cannot be repurposed by changing its extension.
- Import a generated file through the **Function Block (FB)** project tree in an offline AutoShop test project and compile it there when native validation is available. A successful script readback is structural verification. Record AutoShop import, compilation, and any runtime verification separately.

## Format evidence

The outer transform is 32-round XTEA applied to independent eight-byte blocks with two little-endian words. The installed `H530SysResMgr.dll` export/import helpers supplied the format constants. The decoded single-FB sample contains the export version, UTF-16 and ASCII copies of the FB name, the variable records, and a source section with the same byte transform used for the clipboard body. The template writer changes the two name fields and the encoded source at their original offsets.

The untouched sample re-encoded to the exact original 19,216 bytes. A renamed sample with an equal-size comment edit decoded with both expected changes and the same variable table. This evidence covers that one export layout. FC, multiple blocks, ladder, source-hidden archives, and generation from scratch are outside the verified writer scope.

## Named exports

The outer export identifier is a length-prefixed ASCII identifier. It can differ from the inner FB name. Inspect reports both `archive_name` and `name`. Build preserves the outer identifier and export version even when renaming the inner block. Three additional local exports with 124 or 299 variables passed byte-identical reconstruction and source comparison, covering versions 1.0 and 1.1. This does not establish import or compilation of the reconstructed files.
