# Ask view

Status: decided on 2026-12-24 (D641, D643). The installation record and the saved
choice are stored and served on this branch, pending review and merge. No page
uses them yet, so nothing changes for a person. The rest is **not built**. The
assistant panel, its reads, proposals and approval flow that this contract extends
exist today and are described in [ai-assistant.md](ai-assistant.md) and
[assistant-workspace.md](assistant-workspace.md). Each part below names its
state, and the change that builds a part updates it here.

| Part | Decision | State |
| --- | --- | --- |
| Installation record, suggested questions and remembered choice | D641 | Storage and API built (migration 0560); no page uses them |
| Settings form, full-screen panel and the Traditional and Ask controls | D641 | Not built |
| Usage cap per account | D643 | Not built |

## The view (D641)

Ask is the existing assistant panel opened over the whole workspace. It is not
a second screen: agent choice, consent, History, streaming, Stop, Retry and
usage stay where they are. **Traditional** in the top bar returns to the
workspace, with the assistant at the side as before. **Ask** in the same place
opens it again. No existing page is removed or changed.

| Situation | What opens |
| --- | --- |
| Sign-in, Ask enabled, no choice made yet | Ask |
| Sign-in with a remembered choice | That choice |
| A link to a page, a reference address or a risk address | Traditional for that visit; the remembered choice is unchanged |
| Ask not enabled, no `UseAgents` or `CreateDelegations`, or no usable agent | Traditional, with no Ask control |
| A page where the assistant is unavailable | Traditional; the Ask control states why |
| 760 px and below | The full-width sheet the panel already is, with Traditional in its header |

- The top bar stays in view, because it holds the market close, the As of date
  and the knowledge cutoff a question pins. The navigation and the page behind
  Ask are hidden and inert.
- The page behind Ask is loaded, and **Looking at** names it, so the switch is
  immediate and a question's context stays visible.
- Escape closes History in Ask and nothing else.
- A target or walkthrough that would move the hidden page is a button, **Open in
  Traditional**, that returns to the workspace and then moves.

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

**Suggested questions.** Choosing one puts it in the question box. It is not
sent. No question ships with the application.

**Remembered choice.** The choice belongs to the account, in its saved
preferences (`assistantView`, `ask` or `traditional`), so it follows the person to
another browser. Preferences saved before anyone chose have no such member, which
reads as no choice made yet.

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

## Outside this contract

- **Voice.** No path in the application may carry business audio today. A
  transcription server that the installation runs is the intended next step and
  needs its own decision.
- **Model-written code and agent notes.**
- **Answer text.** It is model output and can misquote a value. A page opened from
  the answer shows the exact one.
