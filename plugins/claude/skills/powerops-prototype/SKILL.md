---
name: powerops-prototype
description: Use when powerops-plan starts it for a plan whose Screens names anything (in the question rounds or at approval), or when the person picks D (sketch the screens first). Writes three one-frame static HTML options in different design directions to docs/plans/<name>/mockups/, then the picked one as prototype.html, renders it, has it judged by powerops-review-sketch and fixes it, and checks them with powerops plan status; in main mode it writes only prototype.html, of the main screen, judged only on request. Never asks the user questions.
license: Apache-2.0
compatibility: Needs the powerops CLI on PATH, and Python 3 and Chrome or Chromium to render. pac is optional.
context: fork
background: false
model: opus
---

# powerops-prototype

Draw the plan's screens as static HTML sketches the person can choose between before sign-off: three options in three design directions, then the picked one as the plan's prototype, rendered, judged and fixed; or, in `main` mode, one prototype of the main screen. You work alone: do not ask the user anything. Anything unclear becomes an assumption in your report. Write only the files section 2 names for your mode, in `docs/plans/<name>/mockups/`, and your pictures in a folder outside `docs/plans/`. Change no other file, never edit the judge's file, and never publish or upload a sketch.

`powerops plan sign-off` refuses a plan whose `Screens` names something until `mockups/prototype.html` passes the rules below, with its map, and a person passes it, logged `(answered by: person)`, which needs no judge verdict and no options; an approval without that mark needs a current judge verdict and at least three options that pass the rules. A person may instead skip the sketch with a reason. An approved plan whose sketches predate these rules needs a new `options` run, or a person's `prototype: skipped (sketched before the baseline)`. A sketch proves intent, not the build.

## 1. Read

Read only:

- `docs/plans/<name>/plan.md`: `Goal`, `Users`, `Data`, `Constraints` and `Screens` (the route, each screen's task, form factor and four states, and the `### Theme` block).
- From the `references/` folder of the `powerops-plan` skill (in the repo's `skills/` folder, else beside the installed skill): `baseline.md` in full (the statements, the scale and the gates your sketch is judged against), `look.md` in full (how to design from the job), `design.md` (the Theme block, WCAG 2.2 AA, the states) and section 2 of `route.md` (which products get a sketch).
- The product file for each route, with its capability table: the "doesn't map" list and the look's mapping in `canvas.md` (custom pages and Teams apps too), `power-pages.md`, `power-bi.md`, `model-driven.md` and `code-apps.md`.
- The sample for each product you sketch that has one, in `references/samples/`: `canvas-repairs-desk.html`, `pages-tenant-repairs.html` or `powerbi-repairs-performance.html`, with its `.map.md`. Render it (section 6, step 1) and look at it before you draw: it is the level, not a template: copy its discipline, never its layout, content or brand. `samples/NOTICE.md` says what the samples lack, because they predate section 3: follow section 3, not them.
- The `Data` ledger's display names, and the security roles in the plan, for the map's "Who sees what".
- The mode and the notes in your request, and the sketches already in `mockups/`.

Read nothing from `decisions.md` answers, environment facts or the tenant, and run no `pac`. Without a Theme block (an early options run), say so in the report and use neutral greys with one blue that passes contrast; `pick` redraws with the Theme once the plan has one.

## 2. Modes

The request names the plan and one mode. With no mode, it is `options`.

- **`options`**: write `option-a.html`, `option-b.html` and `option-c.html`, replacing earlier ones, then render the three lead frames side by side at one scale into one picture, `measure.py side-by-side <a.html> <b.html> <c.html> <out.png>` (section 6), which is what the person picks from. Write no `prototype.html`.
- **`pick <letter>`**, with the person's notes if any: write `prototype.html` from that option. Start from the option's frame, apply the notes, and add every screen of `Screens`, the states and `prototype.map.md`, in the option's direction. Then run section 6 on it. Leave the three options as they are: they are the record of what was not chosen.
- **`change <file>`**, with notes or a judge file: edit that one file in place. Change what the notes or the judge's findings ask and nothing else; don't regenerate the file. A changed `prototype.html` goes through section 6 again from step 1.
- **`main`**: write only `prototype.html`, with the one screen of `Screens` that carries the most Goal lines (a phone frame of it too is fine), its four states and `prototype.map.md`, in the direction a maker of this product would expect. No options and no side-by-side picture. Run section 6 step 1, then steps 4 to 7; steps 2 and 3, the judge loop, run only when the request asks for the judge. A `change` of a `main` sketch (its banner reads "Sketch: main screen") runs section 6 the same way: render and check, the judge only on request. A later `options` request replaces nothing in `prototype.html` until a `pick`.

**The screens and three directions.** Sketch every screen `Screens` names with free layout (see `references/directions-and-review.md` for product eligibility, model-driven variation rules, 8-screen cap and option-spread guidance; code apps need no sketch). An option holds one frame: the screen that carries the most Goal lines, at the product's size, plus the direction's name and its bet. Each `data-screen` value matches `Screens` whole words. Keep who uses the screen, its job (`look.md`, section 1), the Theme block and fake data identical across all three options; vary at least two structural axes (layout, navigation, density, first look) using only controls buildable in the route. A different colour, font, radius or wording alone isn't a direction. Recommend one option in your report.

## 3. File rules

Every sketch file obeys these. `powerops plan status` checks them as text, after comments are removed. It never renders the file; the judge does.

- **Size.** `prototype.html` at most 163,840 bytes; an option at most 61,440 bytes. Plain ASCII; write other characters as character references.
- **First HTML comment.** A line that starts with `route:` naming each product sketched (canvas, custom page, Bootstrap 3 or 5 site, code site, generative page, model-driven, Power BI). Then a line `direction: <name>: <the bet>`, one line per screen `screen: <name> | who: ... | job: ... | first look: ...`, and the colour pairs (section 4). For canvas, add the theme as the YAML that Paste theme takes; for a code site, name the UI library.
- **Label.** A banner at the top, as visible text and not a comment, that starts with the word "Sketch": "Sketch, option A of 3: <direction>" in an option, "Sketch, from option <letter>: <direction>" in `prototype.html`, "Sketch: main screen" in a `prototype.html` drawn in `main` mode.
- **Frames.** Each screen is an element with `data-screen="<name>"` in a frame at the product's size: the `data-screen` element, or its parent, has the class `frame` and one of `desktop`, `phone`, `browser` or `report` (the kit's frame classes). A screen name may repeat across frames, as a desktop and a phone frame of one screen; a file holds 1 to 8 distinct names. Each frame holds exactly one element marked `data-lead`, its first look, and at most one element with the classes `btn primary`, the filled button. Inside a frame, `position: absolute` and fixed sizes are fine.
- **States.** Each state is a tile in a states gallery, drawn as a crop of the region that changes, marked `data-state="empty"`, `data-state="loading"`, `data-state="error"` or `data-state="failed-save"`, and `data-for="<screen name>"` naming a `data-screen` value in the file. In `prototype.html` each distinct screen has all four. A state the plan says does not exist (a read-only report cannot fail to save) still has its tile, which says "none" with the plan's reason; when the plan gives none, say so there and in your report. Extra states (confirm, success) are fine.
- **Options.** An option holds exactly one `data-screen` and no `data-state`.
- **Map.** Beside `prototype.html`, `mockups/prototype.map.md`, not empty, naming every `data-screen` value. It holds, per element, the control or component, its status and its Learn page by path, as `learn.microsoft.com/power-apps/...`, never with `http`; the GA fallback of each preview or unconfirmed part; the Theme; "Left out because not confirmed"; and "Who sees what" (S16): per screen the roles or personas and why, which rows, and which sensitive data it shows, from the plan. If the plan names no roles, say "all signed-in users; the plan names no roles".
- **Judge file.** `mockups/prototype.judge.md` is written by `powerops-review-sketch` only (section 6): a `judge:` line, `fresh context` or `self-judged`; a `sketch-hash:` line, the SHA-256 of `prototype.html`'s text with CRLF made LF; a `## Round <n>` section per round; and a last line `verdict: at baseline` or `verdict: not at baseline`. A missing or odd file, or a hash that doesn't match, is no current verdict. A person's pass, an approval line ending `(answered by: person)`, needs no verdict and no options; for an approval without that mark `plan sign-off` refuses no current verdict. It refuses `not at baseline` unless the last `prototype:` line holds `(below baseline: <why>)` and ends `(answered by: person)`, under a person's pass even when that verdict is stale, and refuses `self-judged` unless the approval line ends `(answered by: person)`.
- **Navigation.** Only `href="#..."` to an `id` in the file. No other link.
- **SVG.** Inline `<svg>` is fine for the icon sprite, charts and illustration. Inside an `svg`, never `script`, `foreignObject`, `image`, `a`, `style`, `animate`, `set`, `animateMotion` or `animateTransform`. `href` and `xlink:href` go only to `#...`. No attribute anywhere in the file holds `url(`. Write no `xmlns` attribute: inline SVG in HTML needs none, and the scan flags its `http`.
- **Banned.** Tags: `script`, `link`, `meta`, `base`, `iframe`, `frame` (the tag; the class is the frame rule), `object`, `embed`, `img`, `picture`, `form`, `video`, `audio`, `source`. Put `<meta name="viewport" content="width=device-width, initial-scale=1">` in each sketch's `head`, so a phone shows the narrow layout; it is the one `meta` allowed. Attributes: `src`, `srcset`, `action` and any `on...` event. CSS: `url(`, `@import`, `@font-face`, `image-set(`, `expression(`. So no `meta` charset, no `form` tag (draw fields with `label`, `input` and `div`), and no image file: draw a logo, an icon, a chart or a picture as inline SVG.
- **Style.** Inline CSS in one `style` element that opens with the `:root` tokens. No hex colour in a CSS declaration outside `:root`, in the `style` element or in a `style` attribute: use the tokens. An SVG presentation attribute (`fill`, `stroke`, `stop-color`) may hold hex. Sizes are in rem with 1rem = 10 design px, as in the kit, so no media rule is needed. Nothing is animated (section 5): a spinner and skeleton rows are drawn still.

## 4. Design

`baseline.md` is the level and `look.md` the way to it: start each sketch from `references/samples/kit.css` (replacing brand tokens with the plan's `### Theme` block), build from each screen's job line, and draw only controls confirmed in the product file (or preview parts recorded in the plan, with GA fallback in the map). WCAG contrast math, landmarks/headings, state-tile copy rules and per-product CSS/visual constraints are in `references/design-and-data.md`.

## 5. Data

Use consistent fake values matching `Data` display names (masked `*****` where secured or personal; names formatted `"First I."`), never tenant data, `<url>`/`<email>` placeholders, `http`, or GUIDs. Write no `@` in text; the only `@` rule allowed is `@media`, and nothing is animated. Details in `references/design-and-data.md`.

## 6. Render, judge and check

`measure.py` lives beside `powerops-review-sketch` (start with `python3`, `py -3`, or `python` 3). Put pictures outside `docs/plans/`. See `references/directions-and-review.md` for render widths, visual inspection checklist and judge-hash rules.

1. **Render it.** Render local files from disk at 1:1 (`measure.py shoot <sketch> <out-folder> --width <N>`) and visually inspect every frame, state tile and phone layout three times; in `options` mode verify divergence and write the side-by-side image. Without a renderer, stop and report "not rendered: no sketch can be approved from this session".
2. **Have it judged.** Start `powerops-review-sketch <name> prototype.html` in a fresh context. Judge only `prototype.html`, never options or self-judged unless section 7's per-agent fallback applies. If a fresh context cannot start, end with `judge needed: mockups/prototype.html`.
3. **Fix and repeat.** Fix failed gates and scores under 3, re-render and re-judge (at most three rounds); if still `not at baseline`, report it as "not at the baseline" with open findings.
4. Check byte limits with `wc -c` and run `powerops plan status docs/plans/<name>` (report "not checked" if CLI missing). Fix prototype warnings naming your files (at most three runs; never edit the `prototype:` line yourself). Never weaken a screen, state or pair to silence a check. Report any unfixable warning.

## 7. Report

Summarize per file (path, bytes, direction name and bet, screens, judge scores and gate verdicts per round, top 3 weak points, picture paths) plus rendered font, recommendation, `"none"` states, adjusted colour pairs, omitted screens, assumptions and last `plan status` result (full checklist in `references/directions-and-review.md`). State any end state (`not rendered`, `not at the baseline`, `judge needed: <file>`, `self-judged`) and the next step (after `main` with no judge asked, say "not judged").

## Per agent

- **Claude Code:** the installed copy of this skill runs in a forked context on the top model. Where the judge runs (section 6 step 2; in `main` mode and a `change` of a `main` sketch only when the request asks for it), start `powerops-review-sketch`, which runs forked too; where that doesn't start, end with "judge needed" (section 6, step 2).
- **Codex and other agents:** `powerops-plan` starts a subagent that runs this skill with the plan name and the mode, and the judge runs in another subagent with no chat history. Without subagents, it follows these steps in its own session, and the judge's file says `judge: self-judged`: say "self-judged" in the report, because only the person may approve that sketch.
