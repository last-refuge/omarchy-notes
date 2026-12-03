# Mechanical design check

The single `impeccable detect --json` pass covered page.py, page.css, page.js and generated HTML. It reported low-contrast hover, undersized UI text, tiny text and repeated cramped-padding findings.

- Fixed: all rem text sizes below .75rem raised to .75rem (12px at the mobile root), including chart scales, subtitle and sample notes. Nested table small print now has a .75rem minimum.
- Contrast requires rendered judgment: the reported #174731 on #205238 pair crosses the anchor hover and print palette. Screen light and dark states use their respective semantic tokens, with selected controls using on-accent text. The final browser screenshots and computed contrast checks cover actual rendered combinations.
- Cramped-padding findings flag wrappers using padding-block (specification rows, evidence list and ruled sections). Their visible children have vertical inset in the rendered page; screenshots show the actual spacing.

No second detector pass was run. These are triage notes, not a claim that all warnings were automatically cleared.
