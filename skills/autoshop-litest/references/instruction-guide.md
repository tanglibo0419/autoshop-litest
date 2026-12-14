# H5U & Easy Instruction Guide (English)

Source: *H5U & Easy Series Programmable Logic Controller Instruction Guide*, V4.12.0.0, 1241 PDF pages. The original is bundled at [H5U-Easy-Instruction-Guide-EN-V4.12.pdf](manuals/H5U-Easy-Instruction-Guide-EN-V4.12.pdf). [instruction-guide-index.json](instruction-guide-index.json) contains all 552 PDF bookmarks with one-based PDF page numbers and section paths.

The manual covers both LD and LiteST. A listed instruction is not necessarily usable in LiteST: check its **Language Support** field and the instruction's own expression/operand table before generating code. The handbook documents instruction semantics and types; the clipboard writer's supported variable types are narrower.

Useful starting points (PDF pages): LiteST instruction format 28; instruction catalog 66; instruction descriptions 88; data operations 167; data processing 248; timers 902; communications 925. Use `node scripts/find-instruction.js <name>` to locate a named section in the bookmark index.

## Timers used in the tested star–delta FB

- `TONR`: on-delay; page 905. `TOFR`: off-delay; page 907. Both are marked LD/LiteST in the catalog on page 902.
- `PT` is `DINT` milliseconds; `R` is `BOOL`; `Q` is `BOOL`; `ET` is `DINT` milliseconds. For this AutoShop clipboard format, native `DINT` variables have type code `16`; writing only the text `DINT` with type code `4` leaves the variable as `INT` in AutoShop.
- `TONR.Q` becomes true after `IN` remains true for `PT`; `TOFR.Q` becomes true when `IN` turns on and remains true for `PT` after `IN` turns off. Both update outputs when the instruction executes, so a transition can lag by up to one PLC scan.
- The tested FB is in `development/generated/FB_StarDeltaTimer3.json` in the handoff package. It was pasted and compiled by the user in a test project. This does not validate wiring or operation on a motor.
