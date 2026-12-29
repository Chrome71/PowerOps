# Prototype Design and Data Rules

## Design discipline (`baseline.md`, `look.md` and the kit)

- **Colour and Theme:** Take the seed colour, header pair and font from the plan's `### Theme` block. Derive brand hover and neutrals from them, and take status pairs from `look.md`. Compute relative luminance per WCAG 2.2 AA and record each text/background pair in the first comment as `pair: <use> <text hex> on <background hex> = <ratio>:1`. For model-driven apps list the header pair at rest, hover, pressed and selected (4.5:1 each). If a Theme value fails contrast, use the nearest passing value, mark the pair `adjusted`, and note it in the report without editing `plan.md`.
- **Fonts:** List the Theme font, then `"Segoe UI"`, then a named session fallback. Report which font actually rendered.
- **Structure and landmarks:** One small `h1` for the file, one `h2` per screen title, and `h3` for states and in-view groups. For canvas, when `### Theme` gives a header pair, draw the header as a container in that pair (the Header control takes no custom colours). Use `header`, `nav`, `main` and labelled `section` landmarks. Keep DOM order as reading order with no `tabindex`, keep the kit's 3:1 `:focus-visible` outline, and give every control a visible label.
- **State tile copy:** Draw each crop as the user sees it, not described in prose, stating the next action:
  - Empty: why it is empty and the action that fills it.
  - Loading: status line naming what loads, plus cancel only when cancellable.
  - Error: what happened, that user input is kept (when applicable), and retry or whom to contact.
  - Failed save: nothing was saved, user input is kept, and a retry or save-as-draft action.
- **Product faithfulness:** Main frames draw only controls confirmed in the product reference (`powerops-plan/references/`) or preview controls recorded in the plan (with GA fallback in the map, gate 3). Canvas screens needing a control on the "doesn't map" list name its workaround beside it or drop it. Custom pages and Teams apps use modern controls, not Fluent UI v8. Power Pages uses a small hand-written CSS subset with Bootstrap class names, never the full stylesheet. Power BI sketches show one 1920x1080 page with at most 12 data visuals, each titled and showing its fields.
- **Imagery and brand:** Simple placeholder mark in inline SVG is fine; never draw a real brand or external image. `### Theme` records where final art comes from.

## Data and masking (`references/`)

- Use fake values matching the `Data` ledger's display names (identical rows across all three options); draw nothing from answers, environment facts or a live tenant.
- Mask columns under field security or personal data (national IDs, phone numbers, dates of birth, addresses, pay, health) with `*****` and document in `prototype.map.md` under `"Who sees what"`. Omit columns not shown on any planned screen.
- Give fake people plausible, varied first name + last initial (e.g., `"Maria S."`), never emails, full real names or customer names.
- Never copy `<url>`, `<email>` or similar placeholders from the plan; write plain words, and include no `http`, `@` (outside `@media`) or GUIDs anywhere in the sketch folder.
