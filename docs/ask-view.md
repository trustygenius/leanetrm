# Ask view

Status: decided on 2026-12-24 (D641–D644). The view, its setting and the remembered
choice (D641) are implemented on this branch, pending review and merge. Ask is not
enabled until an editor enables it. Cards, the usage cap and saved cards are **not
built**. The assistant panel, its reads, proposals and approval flow that this contract extends
exist today and are described in [ai-assistant.md](ai-assistant.md) and
[assistant-workspace.md](assistant-workspace.md). Each part below names its
state, and the change that builds a part updates it here.

| Part | Decision | State |
| --- | --- | --- |
| Installation record, suggested questions and remembered choice | D641 | Built (migration 0560) |
| Settings form, full-screen panel and the Traditional and Ask controls | D641 | Built |
| Cards and their receipts | D642 | Not built |
| Usage cap per account | D643 | Not built |
| Saved cards | D644 | Not built |

## The view (D641)

Ask is the existing assistant panel opened over the whole workspace. It is not
a second screen: agent choice, consent, History, streaming, Stop, Retry and
usage stay where they are. **Traditional** in the top bar returns to the
workspace, with the assistant at the side as before. **Ask** in the same place
opens it again. No existing page is removed or changed.

| Situation | What opens |
| --- | --- |
| Sign-in or reload, Ask enabled, no choice made yet | Ask |
| Sign-in or reload with a remembered choice | That choice |
| The address names a page: a page link, a reference address or a risk address, also one that a reload finds there | That page in Traditional, whatever the remembered choice, which is unchanged |
| Ask not enabled, no `UseAgents` or `CreateDelegations`, or no usable agent | Traditional, with no Ask control |
| The setting cannot be read | Traditional, with no Ask control and a notice that says so |
| A page where the assistant is unavailable | Traditional; the Ask control states why |
| 760 px and below | The full-width sheet the panel already is, with Traditional in its header |

- The top bar stays in view, because it holds the market close, the As of date
  and the knowledge cutoff a question pins. The navigation and the page behind
  Ask are hidden and inert.
- The page behind Ask is loaded, and **Looking at** names it, so the switch is
  immediate and a question's context stays visible.
- Escape closes History in Ask and nothing else.
- A target or walkthrough that would move the hidden page is a button, **Open in
  Traditional**, that returns to the workspace with the assistant at the side and
  then moves. It does not change the remembered choice.
- A page that something else opens, such as the Blotter's own window or a followed
  address, shows in Traditional, so nothing moves unseen. So does a page that asks
  whether to discard unsaved work. Neither changes the remembered choice.
- A message for the page stays above Ask, on a phone too. The page's own floating controls and the
  assistant's launcher are hidden with it.
- Entering Ask stops a walkthrough that is presenting. Leaving returns the assistant
  to the side if it was open there.
- An opening waits for the setting and the agents only where they decide what
  opens: not for an address that names a page, nor for a choice of Traditional.
- The setting is read at sign-in and on reload, so a change reaches a person who is
  already signed in at their next one.

**Installation record.** One versioned record per workspace holds whether Ask is
enabled and an ordered list of suggested questions: at most 8, each one line of
at most 200 characters, none repeated. Holders of `ManageAssistantPrompts` edit
it. Each version keeps who recorded it and when. No record means Ask is not
enabled, and none is seeded. A person who may ask an agent reads whether it is
enabled and, only while it is, its questions.

| Request | Permission | Result |
| --- | --- | --- |
| `GET /api/settings/ai/ask-view` | `ManageAssistantPrompts` | The current version, its content, who recorded it and when, or `current` null |
| `POST /api/settings/ai/ask-view/save` | `ManageAssistantPrompts` | The recorded version. The body states `operationId`, `expectedVersion`, `enabled` and `suggestedQuestions`. A retry returns its first outcome; an unchanged record keeps its version |
| `GET /api/assistant/ask-view` | `UseAgents` and `CreateDelegations`, as for a question | `enabled`, and `suggestedQuestions` while it is enabled |

A save that is incomplete or outside the bounds is `ask_view_input`, a stale version
`ask_view_version_conflict`, and a reused request with other content
`ask_view_conflict`. The assistant can read this setting and cannot propose changing
it.

**Settings form.** Administration › AI › Prompts holds **Ask view**: whether it is
enabled, and the questions, one on each line. Blank lines and the spaces around a
question are left out before it is sent; the server applies the bounds. A save whose
outcome is unknown is kept for an exact retry or discarded by the person. When another
editor saved first, the save is refused, the form names the version that is now saved and
keeps the edit, and only a further Save replaces that version.

**Suggested questions.** Ask offers them as text while the conversation is empty.
Choosing one puts it in the question box, after
anything the person has typed. It is not sent. No question ships with the application.

**Remembered choice.** The choice belongs to the account, in its saved
preferences (`assistantView`, `ask` or `traditional`), so it follows the person to
another browser. Preferences saved before anyone chose have no such member, which
reads as no choice made yet.

## Cards (D642)

A card shows values that a read in the same turn returned. The application draws
it. The model chooses what to show and supplies no value, title, label, unit,
colour, size or markup.

| Kind | First sources |
| --- | --- |
| Records table | Blotter rows, booked positions, a curve's prices at one close |
| Time series | One curve's or contract's history |
| Position or P&L summary | Blotter totals, one saved P&L report's summary |
| Trade ticket | One proposal step of the turn |
| Receipt | Attached by the server to every other card |

**Request.** The model names a kind, a successful step of its own turn, a
registered view of that step's operation, and optionally which of the view's
fields to show and in what order. A server registry lists, for each operation a
card may use, the rows, each field's label, type, unit or currency, display rule
and navigation target. An operation without an entry cannot be drawn. Any other
member is refused.

**Binding.** The server takes the step's result from its own turn, never from the
model, projects the chosen rows and fields to exact and displayed values,
composes the title from the read's names and context, and stores the card, its
rows and its source accesses in one transaction under the publication recheck.
A null stays unavailable, with the read's reason where it gives one. It is never
shown as zero or as an empty cell. The browser formats and calculates nothing.

**Refusals.** A refused request draws nothing, and there is no partial card.

| Case | Code |
| --- | --- |
| Unknown kind, view, field or member, or any value supplied | `card_invalid` |
| A step that is missing, was refused or belongs to another turn, or a field its result does not hold | `card_unbound` |
| An operation with no registry entry | `card_source_unsupported` |
| More rows, bytes or cards than a turn may keep | `card_too_large` |

**No card fits.** The model says so with the kind `none`. The panel shows fixed
text, "No card shows this.", and offers a page in Traditional. No other layout is
improvised.

**Trade ticket.** A ticket's quantity and price come from the person's question,
not from a read. This is the one exception to the rule that a card holds no
number the model supplied, and it is bounded:

- the ticket shows one stored proposal's exact request, under **Proposed terms**;
- a market price or valuation beside them is bound to a read, as on any card;
- a term the person did not give is shown as missing;
- the ticket opens the existing review. It cannot authorize, and neither can chat
  text.

The server cannot prove that a term is what the person meant, so the review shows
every term.

**Paging.** A records table pages over the rows stored with it. When the read
reported more, the card states both counts and offers the page. It does not read
later pages, which would be new reads outside the turn.

**Replay and retention.** Only the drawn rows are stored, not whole tool results.
Reopening a conversation runs the existing replay recheck, and a card whose source
can no longer be read is hidden as its answer is. Retention follows the
conversation (O11).

**Receipt.** Each card's **Audit & technical details** names the reads behind it
with their operation versions and read instants, the pinned As of date and
knowledge cutoff or that the read was current-only, the display rule version and,
for a ticket, the proposal and its outcome. The card's own footer names the read
and its context in plain words.

## Usage cap (D643)

One versioned record per workspace, edited with `ManageAgents`, states an amount,
an exact currency, a calendar day or month, a named time zone, and how many calls
without a recorded cost an account may make in the period. Every member is
required. No record means no cap, as today.

- The amount used is the sum of the recorded costs of the account's calls that
  started in the period, from the records the Usage tab reads.
- It is checked when a question is admitted and again before each further model
  call in the turn.
- Costs are never added across currencies. While a cap is in force, an agent
  priced in another currency is refused, naming both.
- A call without a recorded cost is never counted as zero. Past the allowed
  number, further questions are refused with that reason.
- A call's cost is known only once it ends, and an account has one turn at a time,
  so an account can pass the cap by at most one call.

## Saved cards (D644)

Saving a card keeps its kind, view, fields, read operation and inputs under a name
the person enters. It never keeps values. Opening it runs the same read as the
signed-in person at the current close and cutoff, through the same registry, with
no model call.

- Only a read that takes its dates from the selected context can be saved. A read
  naming its own fixed date is refused, because it would show old data as if it
  were current.
- When the operation's version has changed, a saved card refuses and asks to be
  saved again.
- It is a card of the person who saved it.

## Verification

`tools/check_ask_view.py` runs in the owned preview after the workspace assistant
checks (`tools/run_preview.py --check --assistant-workspace-check`). It covers who can
edit and read the record, every bound, retries, contention, expiry of the editor's
permission while waiting, delegated authority, another workspace and the immutable
history. `tools/check_operating_settings.py` covers the saved choice and migration
0560's refusal of changed helpers, and `web/tests/assistant-workspace.test.mjs` the
browser's reading of it.

`web/tests/ask-view-browser.test.mjs` runs the page's own shell with a synthetic
account. It covers what opens at sign-in, the layout and what a keyboard can reach
behind it, both controls, Escape, suggested questions, targets, a question about unsaved
work, what an opening waits for, a page the assistant cannot read, a phone's width, the settings form, and text and focus contrast in all
three themes, light and dark. `tests/browser/ask-view-flow.mjs` runs the same workflow
against the application and its database, in the assistant browser suite
(`--check --assistant-browser-check`) and in the `ask-view` recording. The suite also
narrows the window over an open contract panel and follows an address while Ask is open.

## Outside this contract

- **Voice.** No path in the application may carry business audio today. A
  transcription server that the installation runs is the intended next step and
  needs its own decision.
- **Model-written code, page layouts beyond these kinds, and agent notes.**
- **Answer text.** Cards are the exact channel. Text around a card is model output
  and can misquote a value.
- **Fit.** Binding proves where a value came from, not that the model chose the
  right book or curve. The title and footer name the scope and context for that
  reason.
