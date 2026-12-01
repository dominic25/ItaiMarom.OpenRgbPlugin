# Store slides

Ready-to-render artwork for the Creator Portal listing. The slides are plain HTML at 1920x1080; `build.ps1`
renders each one with headless Edge into `01-hero.png` and friends, then compresses any slide over the
Store's 1 MB upload limit.

```powershell
pwsh ./build.ps1
```

`src/img/` holds crops of a real Macro Deck window: `deck.png` is the whole page, `grid.png` the 5x3 tile
grid, and `row-top` / `row-colour` / `row-effects` are the three rows cut out of it. Re-cut them after a
change to the deck page, because the slides place them by their own aspect ratio.

The accent colour lives in `src/slides.css` (`--accent`, `--accent-alt`); the deck itself is dark, so the
slides stay dark and let the violet and cyan gradients carry the background.

What each slide says:

| Slide | Subject |
| --- | --- |
| `01-hero` | The whole page at a glance: 13 actions, 7 variables, live swatches, several PCs. |
| `02-colours` | Colours, profiles and modes, plus the icon row for both. |
| `03-effects` | Why a running effect eats a colour, and the effects-off profile that stops every page. |
| `04-sliders` | Writable brightness and speed variables for Slider widgets, and album art sync. |
