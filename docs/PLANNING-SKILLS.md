# Planning skills: design

**One line:** agent skills, shipped with PowerOps, that turn a vague Power Platform idea into a reviewed, signed-off plan before any code or solution change is made.

Status: design, 2026-10-19, revised the same day after a prototype test, a survey of existing skills and an independent design review. Built as milestone M3 ([BUILD-PLAN.md](../maintainers/BUILD-PLAN.md)).

## Why

Most Power Platform work starts as a sentence: "an app for tracking site visits", "automate the approvals". Agents are good at building from a clear plan and bad at noticing that the plan is not clear yet. The planning stage is where the expensive mistakes happen:

- the wrong solution boundary
- a missing publisher prefix
- premium connectors nobody licensed
- no route from Dev to Prod

What exists today:

| Project | Licence | Covers | Gap for us |
|---|---|---|---|
| [microsoft/power-platform-skills](https://github.com/microsoft/power-platform-skills) | MIT | Building skills for canvas and code apps, model-driven apps, flows, Power Pages and PCF. Its planners each cover one product: `plan-alm` plans Power Pages ALM, and model-apps' `app-builder` and `genpage` plan the app they build (read 2026-10-24) | No general planning, no independent review, no CI check; targets Claude Code and Copilot CLI |
| [github/spec-kit](https://github.com/github/spec-kit) | MIT | Generic spec-driven development: specify, clarify, plan, tasks | Knows nothing about solutions, environments, connectors or `pac`; branch-coupled layout and scripts |
| [mattpocock/skills](https://github.com/mattpocock/skills) | MIT | A "grilling" loop: keep asking, a recommended answer per question, stop when nothing is left to ask | Not Power Platform specific |
| [obra/superpowers](https://github.com/obra/superpowers) | MIT | Brainstorm, plan and review skills; per-agent tool maps; reviews in a fresh subagent | Not Power Platform specific |

PowerOps fills the gap between "I have an idea" and "the agent may start building" for any Power Platform project. It adds an independent review and a CI check, and it works across agents. It works alongside the Microsoft build skills and does not replace them.

## Principles

1. **The user's words or the user's choices.** Each question offers two or three choices (recommended first) and always accepts free text. Plain text is the default; an agent's choice picker is an upgrade where it exists.
2. **The user decides when it is enough.** The agent keeps refining until the user stops it. When it has nothing left to ask, it says so and recommends approving, but the user decides.
3. **Planning is its own session.** Plans live in files, not in chat history, so a fresh session (or a different agent) can pick them up.
4. **No implementation without a signed-off plan.** If the user skips planning, the agent drafts the plan itself (the fast path, below). It does not refuse.
5. **Interactive only.** The planning skill needs a person to answer. Under an autopilot or non-interactive mode it says so and stops, rather than answering its own questions.
6. **Review in a fresh context on the provider's top model, and say honestly when that did not happen.** Only the three review roles (the plan reviewer, the Verifier and the Security reviewer) use the expensive model, and none of them asks the user questions; each returns findings. Each report records the model and whether the context was fresh.
7. **Read-only towards the tenant, and quiet about it.** Planning may read environment facts and the names of the signed-in account's licences. It never writes to an environment, and plan files hold only the target environment's role (Dev, Test or Prod), never its name, which can hold a person's name.
8. **One skill, every agent.** Skills use the open `SKILL.md` format with portable front matter, and fall back to plain text where an agent lacks a feature.
9. **Zero configuration.** `powerops skills install` and the defaults must be enough.

## Workflow

`status` has five values: `draft | approved | signed-off | implementing | done`. Everything else is derived or recorded elsewhere.

```
                 powerops-plan                         powerops-review-plan
idea ──► draft ──(user: approve)────► approved ──(agent forks reviewer)──► review.md  (review: done)
                        (screens: powerops-prototype ──► under quick, one prototype.html of the main screen the user passes; else three lead frames in mockups/, the user picks one ──► prototype.html, judged by powerops-review-sketch; or the user skips)
                                        │                                      │
                                        │ user: "sign off", review skipped     │ user resolves findings
                                        │ (review: skipped)                    │
                                        └──────────► signed-off ◄──────────────┘
                                                     `powerops plan sign-off`: date + body hash
                                                          │
                                                   powerops-implement: gate = status signed-off AND hash matches
                                                          ▼
                                                     implementing
                                                          │  powerops-verify (fresh context, at most 3 runs) ──► verify.md
                                                          │  powerops-review-security (fresh context) ──► security-solution.md
                                                          │  both reports change no status; the agent and CI import routes require both
                                                          ▼
                                                        done   (`powerops analyze` ran, or "not verified"; live checks passed, or the user accepted each gap)

Body edited after sign-off ──► `powerops plan status` exits 1: "changed since sign-off"; fix = user re-signs, or revert
```

| From | To | Who | Records |
|---|---|---|---|
| none | draft | `powerops-plan` (rounds or fast path) | `plan.md`, `decisions.md` |
| draft | approved | `powerops-plan`, only on the user's explicit approval ("approve" after a round or Approve to "Approve the draft?"; A or B in the fast-path menu) | `status`; an "approved without: (areas)" line in `decisions.md` if any area was never asked |
| approved | approved, `review: done` | `powerops-review-plan`, in a fresh context on the top model, dispatched by the parent session | `review.md` with its header; findings numbered R1, R2... |
| approved | signed-off | `powerops-plan` sign-off step: shows the open and admin question counts, unresolved findings, the `review.md` header lines and whether the review is stale, asks once with lettered options, then runs `powerops plan sign-off <plan>` | `status`, `signed-off`, `signed-off-hash`; `review: skipped` if there is no `review.md` and the user chose to skip |
| signed-off | implementing | `powerops-implement`, after the gate passes | `status` only |
| implementing | implementing | `powerops-verify`, then `powerops-review-security`, each in a fresh context on the top model, started by `powerops-implement` after the build's final checks | `verify.md` and `security-solution.md`, each with its header and a state (`ready`, `blocked`, `failed` or `dropped`); `status` stays as it is |
| implementing | done | `powerops-implement`, after the steps, the final `analyze` and `test` and the live checks of the saved version in Dev, or the user accepting each remaining gap by name | `status` only; progress lives in commit messages, not in `plan.md` |
| any | draft | `powerops-plan`, when the user asks for more rounds or edits the plan | `status` |

Header fields are left out of the hash, so status changes never invalidate a sign-off; edits to the body do. The state is visible in the files and checkable in CI. The limit: every header field is left out, `environment` too, so a plan whose `environment` changes from `Dev` to a production environment after sign-off still passes `plan status`, and `powerops-implement` writes to the environment the header names. Read a header change after sign-off in the diff before you build from it.

### Removed or simplified, and why

- **"`plan status` exits non-zero if implementation started without a sign-off"**: removed. A command that only reads files cannot see implementation. CI validates the plans instead, and the `implementing` state is the signal on the honest path. Scope globs plus a git diff may come later if teams ask.
- **`in-review` and `reviewed` states, and the `open-questions` field**: removed. Review state is the `review` field plus `review.md`, and the open-question count is computed. A crashed review leaves nothing to clean up.
- **`approved-draft`**: renamed `approved`.
- **Automatic reset to draft on edit**: not adopted. No agent can reliably watch for edits. The hash mismatch is the signal, and the user re-signs.
- **`pac env list` in `plan facts`**: removed. The design already says other environments are never offered unless the user names them, so the route question asks the user.
- **One copy and a link**: removed. Install writes real copies only.
- **Install-time model ID pinning**: removed, see [Review](#review).
- **Editing `AGENTS.md`**: removed. Install writes only the skill folders and never edits `AGENTS.md`.
- **Two hashes, a versioned facts schema, an ownership manifest, a release-versioned "top model" map**: not adopted. One body hash recorded in two places shows whether the review or the sign-off is stale, and the rest is machinery with no user-visible gain yet.

## Skills

| Skill | Does | Writes |
|---|---|---|
| `powerops-plan` | Refines the idea through question rounds, reads environment facts only for an environment the user names, drafts the plan, runs the fast path, and starts `powerops-prototype` for a plan with screens | `plan.md`, `decisions.md` |
| `powerops-prototype` | Forked on Claude Code. Writes three options in three design directions, each one lead frame at the product's size with the same fake data, from the Theme block, `baseline.md`, `look.md`, the product rules and the shipped samples, renders them side by side into one picture and recommends one. After the pick it writes the prototype with every screen, its states and its map, renders it, has `powerops-review-sketch` judge it, fixes what the judge finds (at most three rounds), and checks the files with `powerops plan status`. In `main` mode (under `quick`) it writes only `prototype.html`, of the screen that carries the most Goal lines, with its states and map, renders and checks it, and has it judged only when the request asks. Never asks the user | `mockups/option-a.html` to `option-c.html`, then `mockups/prototype.html` and `mockups/prototype.map.md` |
| `powerops-review-sketch` | Forked on Claude Code. Judges `prototype.html` in a fresh context on the top model: renders it with its `measure.py` (Python 3 and Chrome or Chromium), scores nine dimensions 0 to 4, checks the eight gates of `baseline.md`, and ends with `verdict: at baseline` or `verdict: not at baseline`, bound to the file by its hash. Never edits the sketch and never asks the user | `mockups/prototype.judge.md` |
| `powerops-review-plan` | Reviews an approved draft in a fresh context on the top model, against a Power Platform checklist. Never asks the user | `review.md` |
| `powerops-implement` | Checks the gate (`powerops plan status`: status `signed-off` and the hash matches). With no signed-off plan it hands over to `powerops-plan` in fast-path mode; with one, it starts with one preflight that asks once for everything missing (Dev's name, sign-ins, licences, test accounts, connections, and whether an older sign-off may cover the build), then implements step by step without asking: a sign-off whose `sign-off covers:` Log line the person answered covers each Dev write a Step names and the Dev settings that line lists, and the person is asked only for a stop-list item (a sign-in, anything outside the plan, a delete, a licence, a tenant-level write, a write outside Dev or to someone the plan doesn't name, a finding only a person accepts) and once per deployment. It runs `powerops analyze`, `powerops inventory` (licence drivers, stopping only for a new one the plan's Licences table lacks) and `powerops test` at the end, and checks the final saved version live in Dev (a flow's real trigger, a fresh load of a published canvas app, each component's solution) before it sets `done`. Before the first build step it probes the sign-ins its routes need with read-only status calls. After the build it runs the Verifier and then the Security reviewer, each in a fresh context, and stops by impact: a choice inside the plan goes on, and one that changes scope, data, security or cost stops with one concrete question. It builds by `references/build-standard.md` (one home for each rule, change in place, a fix replaces what it fixed, nothing unused, never a bent check), reads each step's diff before the commit, and after the build compares each built screen with the picked sketch. It never deletes in a tenant, and journals each tenant write it attempts | code and solution changes, `writes.md`, `build-notes.md`, `design-check.md` |
| `powerops-verify` | Verifies the built solution against its signed-off plan with `analyze`, `test`, `diff` and `settings validate`, in a fresh context on the top model. Anything built outside the plan is a finding. Never asks the user | `verify.md` |
| `powerops-review-security` | Reads the built solution against the Power Platform Well-Architected Security checklist, in a fresh context on the top model, with `analyze`, `settings validate` and `diff`. Never asks the user | `security-solution.md` |

- `powerops-plan` owns the fast path, and `powerops-prototype` writes the mockups, because both are planning; `powerops-implement` only holds the gate.
- The `powerops-plan` description must also match requests for a mockup, screen, wireframe or prototype of a Power Platform app. In the prototype test, "mock it up" did not trigger the skill.
- Mockups are static HTML with inline CSS and inline SVG and no external resources (no scripts, fonts, image files or links to other sites). They show fake data only, are labelled as a sketch, are written only to `mockups/` in the plan folder (three one-frame options, then the picked one as `prototype.html` with its map and the judge's file), and are never published or uploaded anywhere. When `Screens` names anything, `powerops-plan` writes the options in the question rounds under `standard` and `deep`: once `Users`, the route and a `Screens` line exist, normally after round 1 or 2, it starts `powerops-prototype` in `options` mode (with the prototype skill's neutral defaults while there is no Theme block) and asks the pick as one question of the next round, no later than the first data question. You pick a direction from a side-by-side picture of the three ("Which direction?"), ask for three new ones, or skip with a reason. After the pick the prototype is rendered, judged by `powerops-review-sketch` and fixed, at most three rounds, and you are asked "Does it pass?" per product. The pick is drawn with `pick <letter>`, and its log line is written after your answer to "Does it pass?"; a route change after the pick runs the options again and asks the pick again. Under `quick` and in the fast path (its B too), the sketch starts at approval in `main` mode: one `prototype.html` of the screen that carries the most Goal lines, with its states and map, shown at 1:1 with "Does it pass?" (Pass, Fail, or a skip with a reason); three options and the judge run only when you ask, and a Pass is logged `prototype: approved mockups/prototype.html (main screen: <why>) (answered by: person)`. At approval the options stand: only a pick still open is asked, and when the Theme block or `Screens` changed after the pick, or the session can't tell, `pick <letter>` is redone with the first pick's notes, one file, judged again, for you to pass again. Each round's message ends "Or say approve, stop, or sketch the screens first.", and the fast-path menu keeps its lettered option, "sketch the screens first", to run it earlier. `decisions.md` logs one line: `prototype: approved mockups/prototype.html (option <letter>: <why>)` or `prototype: skipped (<reason>)`; only you may pass a sketch the judge found below the baseline, logged with `(below baseline: <why>)`. Sign-off takes your pass, marked `(answered by: person)`, without a judge verdict or options, at any depth; an approval without that mark needs the three options, a named passing option and a current verdict. An approved plan whose sketches predate the baseline needs a new options run or your `prototype: skipped (sketched before the baseline)`. The sketch shows intent: no tool checks the build against it, but `powerops-implement` compares each built screen with it and writes `design-check.md`.
- Once the gate passes, `powerops-implement` hands the build work to the Microsoft build skill for the product (named by plugin in the skill), found as a registered skill, through a routing skill, or in a checkout of power-platform-skills. Its environment-write rule names Microsoft's import tools too, and promotion between environments goes through `powerops deploy plan` and `deploy apply`.

## Plan files

```
docs/plans/<plan-name>/
  plan.md        the plan, with a header
  decisions.md   every question, the options offered and the answer, in order, each marked answered by a person or an agent
  writes.md      written by powerops-implement: one row per tenant write it attempted, with any open cleanup
  build-notes.md written by powerops-implement: where the logic lives, workarounds, differences from the plan, what is left for the maintainer
  design-check.md  written by powerops-implement after the build: each built screen against the picked sketch, with its open gaps
  review.md      header lines, then review findings and how each was resolved
  verify.md      written by powerops-verify after the build: header lines, then findings
  security-solution.md   written by powerops-review-security after the build: header lines, then findings
  mockups/       static HTML sketches: option-a.html, option-b.html, option-c.html and the picked prototype.html (under quick, only prototype.html of the main screen), with prototype.map.md and, when the judge ran, prototype.judge.md
```

`plan.md` starts with a header: plain `key: value` lines, one per line with no nesting, between `---` fences. A small fixed reader parses it, not a YAML library.

```
---
status: draft
review: pending          # pending | done | skipped
signed-off: null         # date, written by `powerops plan sign-off`
signed-off-hash: null    # sha256 of the body below the header, written by the same command
environment: null        # the target's role (Dev, Test or Prod), written after the user confirms the environment; never its name
depth: quick             # quick | standard | deep, or null; how deep the questions go: quick for a new plan unless it supersedes one or the user asks for a depth, then set from the user's engagement
supersedes: null         # folder name of the earlier plan this one builds on, or null
---
```

`status` is one of `draft | approved | signed-off | implementing | done` (see [Workflow](#workflow)). The hash covers the body only, so header changes never affect it, a changed `environment` included (see the limit under [Workflow](#workflow)).

`review.md` starts with three lines:

```
plan-hash: <the body hash at review time, from `powerops plan status --json`>
model: <what the agent reports, or unknown>
fresh-context: yes | no
```

Plans are committed with the code, so they hold no tenant data:

- Before writing any plan file, the agent redacts URLs, GUIDs, emails and people's names from anything it copies in (answers, `plan facts` output, pasted text). It says so once, at the first write. `powerops plan status` scans the plan folder as a backstop.
- Only the **target** environment's role (Dev, Test or Prod) is written, after the user confirms the environment; its name never is, because a Developer environment's default name holds its owner's name and `plan status` refuses it. `powerops-implement` asks the person to name the environment before any tenant read, and gives the build skill that name, never the role. Other environments are used to answer questions but are not written down, and are not offered as targets unless the user names them. (In the prototype test, both agents copied every environment name in the tenant into `plan.md`.)
- No tenant IDs or credentials.

Questions only someone else can answer (licensing and DLP often sit with an admin) go into a "Questions for your admin" list in `plan.md`, so the user can forward them.

**The ledger.** Every plan says why each table, list, flow and screen exists. `Goal` writes its outcomes as numbered Goal lines and ends with a `### Won't build` list of what this version leaves out, or the line "Nothing was cut.", so a review can tell a cut from silence. `Data` has one row per table and list: `Artefact | Kind | Store | Goal line | Reuse, Extend or Create | Why not a column or choice | Rows now, 3 years`, and `Automation` and `Screens` give each flow and screen its Goal line. When a plan names new data, a data round (its questions are in `references/data.md`) asks where the data lives today, how many rows now and in three years, who sees which rows, what already covers it, offline and Managed Environment, and what is out of this version; under `quick` only the first question joins the one round. The store decision, the eight SharePoint gates with Learn's numbers, table design and the flow card are in `skills/powerops-plan/references/data.md`, which the skill reads only when a plan names new data or a flow, so the core skill stays small (a test holds it at 3,865 words, a ceiling that may only fall). No tool parses the ledger: the review scores it (the size item of the checklist under [Review](#review)).

**Product references.** When a plan names an app, page, site, report or agent, the skill reads `skills/powerops-plan/references/route.md`, which picks the product (form and view, generative page, custom page, code component, Code App, canvas, Power Pages, Power BI or a Copilot Studio agent), says which products get the sketch, and names the product file to read next: `canvas.md`, `model-driven.md`, `power-pages.md`, `code-apps.md`, `power-bi.md` or `copilot-studio.md`. Three references cross products: `design.md` (one Theme block, the WCAG 2.2 AA target and each screen's states), which `route.md` names for any screen; `look.md` (how a screen must look, in a sketch and in the build), which the sketch and the design check read and planning doesn't; and `logic.md` (where each rule lives, the state-model card, approval expiry and retries), which `route.md` and `data.md` name. A fourth, `licensing.md`, which the skill reads when a plan names a connector, table, app, flow, site, report or agent, holds the licence each need takes, its standard alternative and the part numbers the licence read maps to products. Each holds the plan lines for that product and a dated Sources list of Learn pages, and points at Microsoft's text rather than copying it. The review's size item asks the matching questions per product.

## Questioning protocol

Each round:

1. Ask at most **three** questions. Each has two or three choices with the recommended one first, plus "in your own words". A choice is a label of at most six words and one sentence of at most 20 words on what changes; sources and detail go into the plan. A recommended choice never states a fact about the person's tenant, licences or data: the skill reads it, or option 1 is "Not sure" (recommended). (Three is the common limit: Codex's question tool allows at most three questions of two or three options.)
2. Use the agent's choice tool if it has one. Otherwise, list numbered options in plain text.
3. Append the questions and answers to `decisions.md` straight away, so a lost session loses nothing.
4. Show **exactly three lines**, one per change to the plan. Assumptions and open items go into `plan.md`, not into this message.
5. In the same message, ask the next round's questions, ending with one plain line, "Or say approve, stop, or sketch the screens first." (the sketch only when `Screens` names something). There is no lettered menu after a round. When nothing is left to ask, the question is "Approve the draft?" (**Approve**, recommended, or **Another round**), logged under `## Log` as `approval asked: <answer>`, not as a round question. "Stop" says where the files are and how to resume; the status stays `draft`.

Question order: outcome and users, then data, then automation, then environments and ALM, then constraints (licensing, DLP, deadlines). Two rules keep the late areas from being skipped:

- Ask the cost tier in round 1, "Which licences should the plan assume?" ("Not sure: standard first" recommended, "Standard licences only", "Premium where needed"), and the environments question by round 3 at the latest.
- Before approving, show how many questions are open and which of the five areas were never asked, and ask for one confirmation if any area is unasked. An approval without them is recorded in `decisions.md`, for example "approved without: environments, constraints". (In the prototype test, Codex approved after three rounds with environments, licensing and DLP unasked.) Then, if Assumptions holds `default:` lines, one question, "Keep these N defaults?" ("Keep all" or "Change some"), confirms them, logged as `defaults kept: <N>` or `defaults changed: <labels>` under `## Log`.
- A safe default is reversible, changes no cost, security or data, and is no fact about the tenant. It is not asked: it goes under Assumptions as `default: <choice>`. The cost tier, the held licences, environments, security roles and the data round's questions are never defaults.
- A draft the person hands over is mapped onto the plan first: each choice it settles is logged as their answer, and only what it leaves open is asked.
- Under `standard`, the aim is five rounds or fewer before approval; after round five each question names the plan line it unblocks. Each round's chat message opens with "Round <k> of about <n>"; `decisions.md` keeps its `## Round <k>` headings.

An approved draft may still have open questions. The review and the sign-off both see the count.

Facts the environment can answer (existing solutions) are read, not asked, but only for an environment the user named and confirmed `pac` is signed in to (see Environment facts below). Without one, the plan rests on the repo and says so in Assumptions.

### Depth and versions

- **Depth.** `depth` says how far the rounds go. `quick`: one round of at most three questions (the cost tier, environments, and the first data question when the plan names new data), then "Approve the draft?" is asked. Under `quick` the licence read still runs, under its own condition (the person named the environment and said `az` is signed in), after that round's answers; only the neutral licence question is skipped, so an unread `Held` stays `unknown`, the plan assumes standard licences only, a row with no standard alternative and no `yes (read)` is an open question, and the approval keeps the `default:` lines without asking. `standard`: the protocol above. `deep`: more rounds, plus edge cases, data volume and delegation, security roles and testability, and fuller Steps. A new plan starts at the depth of the plan it supersedes, else at the depth the user asks for, else `quick`, never at another plan's depth; the fast path sets `quick`. After each round the agent judges engagement from the answers: "just pick", "whatever you think" or a request to speed up move it one level down, and answers picked from the options, by number or with the choice tool, don't lower it; long answers in the user's own words, follow-up questions or a request for more detail move it one level up. It changes at most once per round, writes the new value in the header, logs `depth: <old> -> <new> (<reason>)` in `decisions.md` and mentions it in one of the three change lines. A resumed plan keeps its `depth`.
- **Versions.** When a `signed-off`, `implementing` or `done` plan needs a new version, not an amendment (new scope, a v2, changes after implementation), the agent leaves it as it is and creates `docs/plans/<name>-v2/` (or the next free `-vN`) from a copy of its body, with `status: draft`, `review: pending`, no sign-off, the same `environment` and `depth`, and `supersedes: <previous folder>`. It asks only about what changes. A small edit to a signed-off plan that is not yet implementing still goes back to `approved` and is re-signed.
- **Amendments.** When a build stops on a choice that changes a plan line, or a step that cannot be done as written, `powerops-implement` goes on only with steps that don't depend on it, runs no tenant write while the plan is changed or not signed off, notes the header's `signed-off-hash` and hands to `powerops-plan` section 10. That skill edits the line in place, even mid-build, sets `status: approved`, runs a fresh `powerops-review-plan` when scope, data, security or cost changed (another amendment may keep the old review, which the sign-off names as stale), has the person sign off with `powerops plan sign-off`, and logs `amendment: <line> (answered by: person)`. The held steps and tenant writes resume only once the `signed-off-hash` differs from the noted one and `plan status` shows no violation, and logs the question and its answer last. It resumes from the commit messages and `writes.md`, so a committed step is not redone.

## Fast path

If the user asks to implement without a signed-off plan:

1. `powerops-plan` drafts `plan.md` from the request and the repo. It reads no environment facts here, even when the request names an environment: the fast path is offline. It leaves `environment: null` unless the request names an environment; then it records the environment's role (`Dev` unless the request says another), which counts as the user's confirmation, and writes "the environment named in the request" in `decisions.md`. Every guess goes under Assumptions, and `status` stays `draft`. It writes the `### Licences` table with every `Held` set to `unknown`, a first step that checks held licences when the table has a row, and `cost tier: Not sure: standard first (not asked)` under Assumptions: it reads and asks nothing about licences.
2. It asks one question: the route, with two or three options, each a short label with one sentence on what changes, recommended first. It may ask one more, the publisher prefix, when the repo does not supply it. It asks nothing else.
3. Then it shows one lettered menu:
   - **A** approve the draft (then review and sign-off as usual)
   - **B** approve, skip the review and sign off now (recorded as `review: skipped`; the Assumptions list stands in for the coverage confirmation)
   - **C** ask question rounds instead

A route choice approves nothing, and a bare "approve" approves the draft only (A). The shortest path is a route plus B: two answers, one plan file, a sign-off the user gave. The plan can be one exchange long, but it always exists, and sign-off is always the user's.

## Review

- **Fresh context.** The parent session dispatches the reviewer and does any talking to the user. The reviewer reads only the plan files and the repo, and looks up the tools the plan's steps name, never the planning chat. It runs `plan facts` only when its request says the user confirmed, in that session, that `pac` is signed in to the plan's `environment:`; otherwise it says in `review.md` that facts were not read.
- **Never asks the user.** Subagents usually run without a person to answer; findings go into `review.md` instead.
- **Top model of the same provider.** "Top model" means the most capable model the agent offers for the provider of the current session. Users often have one provider only. No model ID is written into a committed file:

  | Agent | How the review runs |
  |---|---|
  | Claude Code | a Claude-specific copy of the skill generated at install, with `context: fork`, `background: false` and the tier alias `opus` |
  | Codex | the skill starts a subagent with no chat history (`spawn_agent` without forked turns), so the session model runs; verified in M3's manual run |
  | Gemini CLI | a subagent in `.gemini/agents/` with the model left unset, so the session model runs |
  | Others, or an agent that cannot fork | the skill tells the user to open a new session and run `powerops-review-plan <name>` there |

- **If the user continues in place**, the review still runs and writes `fresh-context: no` and the actual model. The sign-off step shows those header lines, and the user accepts them or not. A review is never reported as fresh or top when it was not.
- **Checklist (Power Platform):**
  - solution boundaries and publisher prefix
  - connection references and environment variables instead of hard-coded values
  - premium connector and licence impact, including a `### Licences` table under `Constraints` once the plan names a connector, table, app, flow, site, report or agent (a Medium finding when it is missing, or a row whose `Held` is `unknown` has no step that checks it before its first use)
  - DLP policy fit
  - Dev → Test → Prod route
  - managed vs unmanaged
  - data volume and delegation limits
  - security roles, and per role which columns it can set when it creates a row, a starting status included: a rule that keeps a record valid, enforced only by a flow after the save or on a form or in an app, is High on a Dataverse table and Medium on a store with no write-time control the plan names
  - testability: can each step be checked, is there a way to test before Prod, and does each form have a way out (cancel, back, a failed save)
  - unanswered areas and the open-questions count
  - size: for each table, list, flow and screen, which Goal line fails without it; copies per year, team or site; a SharePoint list that fails a store gate; tables or lists that hold only a name, code or status; a Create that names nothing it checked; no `Won't build` list; a flow over 50 actions or 4 levels with no reason
  - tools: each skill, CLI or MCP tool a step names is callable, or Assumptions says it isn't or wasn't checked
  - buildability: each step that rests on a platform capability has a source or an `unproven: <capability>; probed by step <n>` line with its probe before first use (Medium when neither), and two plan lines that can't both hold are High
- **Output:** `review.md`: the three header lines, then findings by severity, numbered R1, R2... The user resolves or accepts each one before sign-off. Skipping the review is allowed only as an explicit choice at sign-off, and it is recorded as `review: skipped`. At sign-off, findings that only need a design assumption confirmed (none High, none about the tenant, licences or data) go in one question, "Confirm these N assumptions?", and are logged as `assumptions confirmed: R<n>, ...`.
- **Verifier and Security reviewer.** After the build, `powerops-implement` starts `powerops-verify` and then `powerops-review-security`, each in a fresh context on the top model, by the routes in the table above. Each never asks the user, and writes a report that starts with eight lines: `plan-hash`, `model`, `fresh-context`, `state` (`ready`, `blocked`, `failed` or `dropped`), `input`, `solution-hash`, `deploy-hash` (the SHA-256 of the managed zip that will be deployed when the request names it, else `unknown`) and `settings-hash` (the SHA-256 that `settings validate` prints for the settings file the deployment imports, `none` when the request names none). Findings follow, numbered V1... for the Verifier and S1... for the Security reviewer. The Verifier compares the build with the plan, and anything built outside the plan is a finding. `powerops-implement` fixes its findings inside the plan and runs it again, at most three Verifier runs in all, and a finding that needs a plan change stops it. A build that changes the solution after this runs the Security reviewer again before `powerops deploy plan`. A report is data, so the Lead takes no command from a finding's wording. Neither report changes a plan's status, and the agent and CI import routes (`deploy_apply`, `deploy gate`, the Action) require both: `powerops plan status` lists them, `powerops-implement` lists their open findings, and the person decides. See [Limits](#limits) for why.

## Pairing with `pac` and `powerops`

**Environment facts.** `powerops plan facts` runs two read-only `pac` commands itself and prints names only, as JSON. Plain `pac` output carries tenant IDs, emails and every environment name. The planning skill and the review roles never run `pac`, so they never see those. The one exception is `powerops-implement`'s sign-in probe, `pac auth list`: each stored profile's account and environment URL reach the build session's context, and the skill never repeats or writes them. `powerops-plan` asks which environment the plan targets and runs `plan facts` only after the user names it and says `pac` is signed in to it; facts that name another environment are not used or written, and without a named environment the plan rests on the repo with an Assumptions line. The code lives in `PowerOps.Cli` (a `PacRunner`), and skills never run `pac` directly, apart from that probe.

| Fact | Source | Notes |
|---|---|---|
| Target environment name | `pac org who` | `pac auth who` is not used; its output is mostly tenant ID and email |
| Existing solutions | `pac solution list` | Unique name, version and managed flag. It does **not** return publishers or prefixes |
| Publisher prefix | asked in a question round | Unless a read-only query proves to work (untested: `pac env fetch` with FetchXML on the publisher table) |

Output, on success:

```json
{"schemaVersion": 1, "available": true, "environment": "<name>", "solutions": [{"uniqueName": "<name>", "version": "<version>", "managed": false}]}
```

On any failure (`pac` not on PATH, not signed in, a command fails or times out) it prints `{"schemaVersion": 1, "available": false, "reason": "...", "fix": "..."}` and still exits 0. The schema is [plan-facts.schema.json](schemas/plan-facts.schema.json). Rules:

- each `pac` command has a 30 s timeout;
- stdin is closed, and it never starts an interactive sign-in;
- raw `pac` output is never forwarded; only the fields above are printed;
- arguments are passed as a list, never through a shell string.

**Licences.** The planning skill reads the signed-in account's licences once, read-only, only after the person named the environment and said `az` is signed in, and after round 1's answers: `az rest` on Microsoft Graph's `me/licenseDetails`, with `--query` keeping only the part numbers (`skuPartNumber`). The skill maps them to products through `licensing.md`, writes product names only into the plan, and counts a part number it doesn't list as `unknown`, never as held. A failed read's text is never repeated; the skill says only that it failed. After a failed read, or without the condition, it asks neutrally which of the table's products the account holds, "Not sure" first; under `quick` it asks nothing. The fast path reads nothing. Other people's licences, test users' included, are always the person's answer. This is an exception beside `pac auth list`, which the Environment facts paragraph names: `az`'s output, narrowed by `--query`, reaches the session's context, and only the part numbers are in it.

When `available` is false, the skill says what `reason` and `fix` say (for example: add the dotnet tools folder to PATH, run `pac auth create`) without running the fix, notes the assumption in `plan.md`, and carries on.

**New `powerops` commands** (offline like `analyze`; `plan facts` is the one exception that reads through `pac`, and `plan sign-off` and `skills install` write only the files they are asked to):

- `powerops skills install [--agent ...]` installs the skills (below).
- `powerops plan facts` prints the names-only environment facts above.
- `powerops plan sign-off <plan>` writes `status: signed-off`, the date and the body hash into the plan header. It refuses unless `status` is `approved` and `review` is `done` or `skipped`. A sign-off written by hand with no hash, or with a hash that does not match the body, fails `plan status`. That catches accidents, not deliberate forgery: `plan status --json` prints the `bodyHash` of every plan, draft or not, so a hash copied from it into the header passes. Only a key kept outside the repository could tell the tool's sign-off from a copy, and PowerOps keeps none.
- `powerops plan status [path]` checks every `docs/plans/*/plan.md` under `path` and runs in CI, not just in the agent. It never uses git or the network.

**What `plan status` checks:**

- the header parses, `status` and `review` are in their enums, `depth` is `quick`, `standard`, `deep` or empty, and a date is a date;
- `supersedes`, when set, is a plain folder name and names another plan under the same `docs/plans/` that has a `plan.md` (in every status);
- `signed-off`, `implementing` or `done` requires `signed-off` and `signed-off-hash`, and the hash matches the current body (otherwise: "changed since sign-off", or "run `powerops plan sign-off`" when the hash is missing; the text line also marks `<status> (not valid: changed since sign-off)` or `<status> (not valid: signed without the tool)`);
- `signed-off` and later requires `review: done` with `review.md` present, or `review: skipped`;
- no file under the plan folder matches a URL, GUID or email pattern. A `<!-- plan-status: allow -->` comment on the line suppresses the match. Links are not followed (a link at `docs`, `docs/plans` or the path given is refused with exit 3, a linked plan folder is skipped with a warning, and a linked, over-1 MB or unreadable `plan.md` is that plan's violation, so the other plans are still checked), and a binary file (after decoding by byte order mark), one over 1 MB or one that cannot be read is skipped with a warning;
- `draft` and `approved` plans pass, and a repo with no plans passes.

It also lists `writes.md` (its rows and open cleanups), warns about a row of a table with an `Authority` column whose Authority cell is empty or missing (`write '<first cell>' has no Authority (<file>:<line>)`), and warns, without a violation, on a sign-off or an acceptance in the Log of `decisions.md` marked `answered by: agent`.

| Exit code | Meaning |
|---|---|
| 0 | Clean |
| 1 | Violations |
| 2 | Usage error, or a malformed plan header |
| 3 | Internal error |

`--json` prints each plan's status, review state, `signedOff`, `signOff` (`valid`, `none`, `changed`, `without-tool` or `unread`), `environment`, `depth`, `supersedes`, counted open questions (`openQuestions`, the list items under `## Open questions`) and admin questions (`adminQuestions`, those under `## Questions for your admin`), body hash, `reports` and violations. `reports` lists `review.md`, `security-solution.md` and `verify.md`, in that order, when present, each with its `state`, whether it is `stale` (the plan changed) and, for the two solution reports, whether it is `solutionStale` (the solution its `input:` names changed) ([Command reference](COMMANDS.md#plan-and-skills)). It warns, but does not fail, when a report's `plan-hash` differs from the current body (a stale report, `review.md` included), when a solution report's `solution-hash` differs from that solution's digest, or when a report's `state` is not `ready`, `blocked`, `failed` or `dropped`.

## Agent support

| Agent | Skill folder (project) | Choice tool | Notes |
|---|---|---|---|
| Claude Code | `.claude/skills/` | `AskUserQuestion` | Reads `AGENTS.md` only through `CLAUDE.md` |
| Codex | `.agents/skills/` | `request_user_input`: 1–3 questions, 2–3 options, **Plan mode only** by default | The numbered-text fallback worked in the prototype test; a resumed `codex exec` keeps the first call's sandbox and rejects `-s` |
| Gemini CLI | `.agents/skills/` or `.gemini/skills/` | `ask_user`: 1–4 questions, 2–4 options | Needs a confirmation to activate a skill |
| Antigravity CLI | `.agents/skills/` | `ask_question`, unused in print mode | Starts a role as its own subagent. Print mode denies commands unless `--settings` allows them. Failed one M39 client check: its first question was a plain sentence |
| GitHub Copilot | `.github/skills/`, `.claude/skills/` or `.agents/skills/` | `ask_user` | **Autopilot answers `ask_user` itself**, so the planning skill stops under autopilot (principle 5). Passed the M39 client checks in print mode, starting a role with its `task` tool |
| Pi with local Qwen | `--skill <path>` | numbered text | No sandbox and no subagent, so a role runs as a new session from the request Pi writes. Failed one M39 client check: a change of scope drafted a new plan and asked three questions |
| Chat-only (web) | none | numbered text | User pastes the instructions and switches models by hand. Manual, with no gate |

**Supported:** Claude Code and Codex. Copilot CLI passed the M39 client checks, and Antigravity CLI and Pi with local Qwen each failed one of them, once each, so all three are **provisional**. Gemini CLI is **provisional, untested**: the skills should work there, but no verification run has been done. The results are in the [verification record](../maintainers/BUILD-PLAN.md#verification-record).

**Install.** `powerops skills install` writes `.agents/skills/powerops-*/` (Codex, Gemini, Copilot and most other agents) and `.claude/skills/powerops-*/` (Claude Code). Agents that read both folders may list a skill twice, so it writes only the folders for the agents it detects. It writes real copies, never links. Running it again is safe; it refuses to overwrite skill files that differ from the shipped ones unless `--force` is given. It never edits `AGENTS.md`.

**Portability.**

- The shared `SKILL.md` uses only the spec's portable front matter (`name`, `description`, `license`, `compatibility`, `metadata`). Agent-specific tuning lives in copies generated at install time.
- Descriptions stay short, with the trigger first. Codex reserves about 2% of the context window for the skill list, and Claude Code truncates descriptions at 1,536 characters.
- The Claude Code and Codex plugins (`plugins/claude/` and `plugins/codex/`, listed by `.claude-plugin/marketplace.json` and `.agents/plugins/marketplace.json`) hold generated copies: the Claude Code copies as `skills install` writes them to `.claude/skills/`, the Codex copies unchanged. A test keeps them equal to the shipped files. For a team, `skills install` stays the default.
- The repo layout `skills/<name>/SKILL.md` also lets people install with `npx skills add`. That CLI has telemetry on by default, which the docs will say.
- No workflow runs `skills-ref` from [agentskills](https://github.com/agentskills/agentskills). `SkillsCommandTests` checks the front matter of every shipped skill against the portable fields, and `PluginManifestTests` checks that the plugin copies equal the shipped skills.

## Reuse

Rule: copy nothing that is not clearly MIT or Apache-2.0 at file level. Adapting ideas is fine; adapted text gets a `NOTICE` entry.

| Source | Licence | Use |
|---|---|---|
| mattpocock/skills, grilling loop | MIT | Adapt: recommended answer per question, "nothing left to ask" stop rule, a questionnaire for questions the user cannot answer alone |
| gemini-cli-extensions/conductor, interaction wording | Apache-2.0 | Adapt the "choices plus Other" wording (keep its notice, state the changes) |
| obra/superpowers | MIT | Borrow per-agent tool-map reference files and the no-history review dispatch |
| microsoft/power-platform-skills | MIT | Reference and recommend installing alongside; learn from `plan-alm`'s status writer and gate. Don't use its installer (telemetry) or per-skill `model: opus` |
| github/spec-kit | MIT | Reference only in v1; use its `clarify` taxonomy as a checklist for question order |
| agentskills/agentskills | Apache-2.0 | Considered for CI, not used: `SkillsCommandTests` and `PluginManifestTests` check the skills |
| anthropics/skills | no repo-wide licence; some skills source-available | Do not copy |
| openai/skills | no repo-wide licence; deprecated | Do not copy |
| awesome-claude-code (CC BY-NC-ND), spec-workflow-mcp (GPL-3.0), pilot-shell (proprietary) | — | Do not copy |

## Limits

- A skill cannot open a new session or force a choice UI. The file-based status is the real gate.
- The gate guards against mistakes and drift, not against an agent that ignores its instructions. The pull-request review is the backstop.
- Model selection is best effort. Where an agent cannot switch models or fork a context, `review.md` records what actually ran, and the user may be asked to open a new session.
- Only Claude Code and Codex are supported. Copilot CLI, Antigravity CLI and Pi with local Qwen are provisional, and Gemini CLI is provisional, untested.
- Codex's question tool is off outside Plan mode by default, so Codex users mostly get the numbered-text fallback.
- Question **quality** cannot be proven in CI, but the protocol's **shape** can: a scripted smoke test with a simulated user (as in the prototype test) checks round size, option order, `decisions.md` logging and the stop behaviour. It costs model credits, so it runs as a weekly scheduled job, not in per-build CI (see Decisions).
- HTML mockups are visual sketches, not canvas app source. Generating `.pa.yaml` from a plan is out of scope for the first version.

The Verifier and the Security reviewer have these limits as well ([M38 report](../maintainers/plans/m38-agent-team/report.md), [M39 report](../maintainers/plans/m39-ship-roles/report.md)):

- **Reduced tools per role is instruction, not enforcement.** Each skill lists the commands it may run. PowerOps adds no tool narrowing on any client, so a role runs with the session's tools. In the client checks, Claude Code's reviewers ran `ls`, `which` or `find`, which their lists don't name.
- **Named clients only.** The plan for these roles names five clients: Claude Code, Codex, Antigravity CLI, Copilot CLI and Pi with a local Qwen model. Any client outside those five is a stated limit, and "any client" stays an aim, not a claim.
- **Microsoft's clients.** On 2026-11-01 the README of microsoft/power-platform-skills named Copilot CLI and Claude Code, 10 of its 25 agent files named a Claude tier, and microsoft/power-cat-skills named Microsoft Scout and Copilot CLI. A client outside those may have no build skills, so the two roles work with `powerops` commands alone.

These limits are why neither report changes a plan's status (the import routes that require both read only what the reports say):

- **The evidence.** M38's set scored at the ceiling, so it says little about harder flaws. Most security points never show in an export. Its cases are small and hand-written, close to `pac solution unpack` output, and the longest run took 260 seconds, so a large solution is untried. No case held a zip, so the Verifier's `<zip>.findings.json` branch ran on no case. A temp folder is a mitigation, not proof that a reviewer was blind. The Security reviewer's rerun in M39 had the same ceiling, and in M38 the Verifier alone reached all 12 solution flaws, so the set can't show what the Security reviewer adds on top of it.
- **Tenant claims.** Claude's runs made 3 tenant claims in M38 and 1 in the rerun, against the skills' rule never to infer tenant configuration from a clean export.
- **The setup.** M38 ran the roles with an allowlist and no MCP servers. A shipped role runs with the session's tools, so M38's results on stray writes and outside reads don't carry over.
- **Where the data goes.** Both roles send the plan, the solution's components and the settings file to the client's model provider, and Codex used web search in M38's Security passes. A team checks that against its own data rules first. Pi with local Qwen keeps it on the machine. It ran both roles in the client checks, but nobody scored those reports.
- **Cost.** A build adds up to three Verifier runs and one Security run, which the maker pays from their own agent plan. On M38's small cases that is about $3 at Claude's list price: $0.69 a Verifier run and $0.88 a Security run. A real solution costs more. In Claude Code, the plugin's copies of the three role skills run on Opus whatever model the session uses (`model: opus` in their `SKILL.md`), so a session on a smaller model still pays Opus rates for them. Codex's copies name no model.
- **What a report covers.** A report describes the folder or zip it names. `plan status` says when the plan or that solution changed since, and `deploy plan` warns for each zip no ready report names. The person promotes only what was reviewed.
- **A first build.** With no previous solution and no settings file, the Security reviewer skips both checks and ended `ready` or `blocked`. The Verifier can't change without a rerun, and it ended `failed` or `blocked`, because the plan's steps call for those checks. That state describes the missing inputs, not a broken solution. Local Qwen's two `blocked` reports are the exception: each raised a High that the same solution didn't get with all its inputs, and nobody scored them.

## Decisions (2026-10-19, maintainer)

1. **Smoke test schedule.** The simulated-user smoke test runs as a weekly scheduled job on the maintainer's model credentials, stored as CI secrets. It does not run in per-build CI. A manual run before each release is still allowed.
2. **M3 scope.** M3 ships with Claude Code and Codex supported. Gemini CLI and Copilot are marked provisional, untested.
3. **Sign-off by hand.** A sign-off written without the tool (no `powerops` on PATH, or skills installed through `npx skills add`) fails `plan status` with the hint "run `powerops plan sign-off`". There is no warn-only mode. A hash copied from `plan status --json` still passes (see `plan sign-off` under the new commands).

## Open questions

1. Can a read-only `pac` query return the publisher prefix (`pac env fetch` on the publisher table)? If not, the prefix stays a question.
2. Do all four agents ignore front matter fields they don't know? Unverified; until then the shared `SKILL.md` stays portable-only.
3. Should `powerops plan status` also link a plan to the `analyze` results of the solution it produced?
4. spec-kit compatibility: not in v1. A later export command for spec-kit is possible if people ask.

Evidence for this revision: a prototype test of `powerops-plan` (six scripted conversations in Claude Code and Codex), a survey of 28 skill repos, and an independent design review.
