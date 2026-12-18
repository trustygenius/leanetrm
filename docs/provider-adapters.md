# Model provider adapters

The page assistant and Administration › AI › Test route by the admitted provider and
its exact installed usage mapping. Model names never select a provider. The
existing key custody, account terms, administrator attestation, model capability
versions, effective prices and enablement gates remain required.

Capability versions explicitly choose `fixed` (a sourced non-repointing claim) or
`alias` (administrator approval to follow the provider's name), under D213 and
migration 0105. Identifier source/date fields describe that policy. New settings
forms require a choice. Migration 0135 retires the older fixed-only command
format: capability edits require an explicit `fixed` or `alias` policy, and
requests omitting it refuse. Existing capability versions and recorded audit
outcomes remain immutable and readable. An alias still accepts only its requested
name and exact listed served identifiers; it never accepts arbitrary snapshots or
a new provider.
The existing call record pins requested model, capability/price versions and
reported served identifier. A returned alias cannot prove an underlying snapshot;
administrators must review capabilities and prices when the provider changes it.

| Provider | API | Usage mapping | Reasoning settings the mapping sends |
| --- | --- | --- | --- |
| Anthropic | Messages | `messages_v1` | low, medium, high, xhigh, max |
| OpenAI | Responses | `openai_responses_v1` | low, medium, high, xhigh, max |
| xAI | Responses | `xai_responses_v1` | low, medium, high, xhigh |
| Meta | Responses | `meta_responses_v1` | minimal, low, medium, high, xhigh, max |
| Google | streamGenerateContent | `generate_content_v1` | minimal, low, medium, high |
| DeepSeek | Chat completions | `deepseek_chat_v1` | none, low, high, max |
| Local models | Chat completions | `local_chat_v1` | none, low, medium, high |

A model's sourced capability version must choose its supported subset. These
mappings target adjustable reasoning models accepting the parameters below;
older models that reject them need a separately qualified mapping. A protocol
name alone does not prove a particular model is supported.

Responses requests use fixed global HTTPS endpoints, explicit standard service
(`default`), `store: false`, `background: false`, `truncation: disabled`, the
selected output limit and reasoning effort. Only client function tools are
offered, with automatic choice and parallel calls. Encrypted reasoning items
are requested for stateless replay; reasoning summaries are never requested or
published. OpenAI fixes implicit cache retention to `30m`; xAI and Meta use
automatic caching without separately billed writes. The caching switch's explicit
breakpoints remain specific to Messages. No adapter changes provider or retries
a possibly billed failed call. Sampling parameters are omitted: this mapping
provides no configurable sampling contract, and Test must reject incompatible
models rather than choosing another behavior.

Google uses one escaped model path segment, the `x-goog-api-key` header, one text
candidate, an explicit thinking level without thought summaries, `serviceTier:
standard` and `store: false`. It creates no explicit cache resource. Function
responses resolve in order against the immediately preceding model reply; opaque
thought signatures stay with their original parts. Unsupported part types and
mixed protobuf-union payloads fail before exposing tool requests.

All adapters retain the existing bounded streaming transport: strict UTF-8 and
JSON without duplicate properties, no proxy or redirect, byte and idle limits,
cancellation and exactly one terminal result. A served identifier is checked
before its text is emitted. Replies belong to one vendor and requested model;
continuation data stays in worker memory and prints no content. HTTP error text
is never returned or logged. A bounded HTTP 400 body can identify the documented
`context_length_exceeded` code.

Usage is taken from the final Responses object or Google's last chunk. OpenAI
subtracts cache reads and writes from input; xAI and Meta subtract cache reads.
When OpenAI supplies `cache_write_tokens_details`, its 30-minute count must equal
all reported writes and its 12-hour count must be zero, matching the requested
retention. Missing breakdown members, inconsistent totals, malformed counts and
nonzero unsupported lifetimes remain unrecognized. The breakdown is validated,
not added to writes a second time. Legacy responses without the breakdown retain
the existing aggregate-write contract.
Their output already includes reasoning. Google subtracts cached content from
prompt tokens and adds candidate and thought tokens for output. Reasoning remains
an informational subset. Google text-modality breakdowns must agree with their
reported totals. Missing priced counts, inconsistent totals, malformed or falling
counters, unrecognized nonzero usage fields and unsupported service tiers prevent
pricing. A failed or interrupted stream without final counts has unknown usage;
a protocol failure after complete final counts retains those counts. A connection
that sent nothing has sourced zero usage. No HTTP error status is assumed unbilled.

Migration 0104 installs source/date confirmations and each adapter's applied
mapping and reasoning settings. It includes no real token prices, credentials,
account attestations, capability versions or enabled models. Installation requires
a qualified schema/application release; an application-image update alone cannot
install this migration. Existing immutable versions retain their mapping identity.

The managed checks use synthetic recordings, including tool continuations, disjoint
usage, malformed parts, billing modifiers, limits and mismatched served models.
Owned HTTP checks exercise routing, exact synthetic costs, idempotent Test replay
and durable mismatch closure on disposable stock PostgreSQL. They call no real
provider. Account/model availability and real-provider task qualification remain
open under O09.

D213 local qualification uses `--provider-adapters-check` and `--assistant-check`
with disposable stock PostgreSQL and a loopback fake provider. It covers a
pre-0105 capability/audit upgrade, unchanged legacy replay outcomes, helper drift
rejection, explicit alias approval and request-identity conflicts, invalid policy
values, normal provider/model enablement gates, exact allowed snapshot reporting,
unchanged synthetic token costs and durable rejection of unlisted served models.
The managed provider conformance checks and all 324 web checks pass. These checks
send no real provider request and do not install migration 0105 on a hosted system.

Protocol sources checked on 2026-10-23:

- OpenAI: [streaming events](https://developers.openai.com/api/reference/resources/responses/streaming-events),
  [function calling](https://developers.openai.com/api/docs/guides/function-calling),
  [prompt caching](https://developers.openai.com/api/docs/guides/prompt-caching).
- xAI: [stateless tool loops](https://docs.x.ai/developers/model-capabilities/text/best-practices),
  [usage](https://docs.x.ai/developers/advanced-api-usage/prompt-caching/usage-and-pricing).
- Meta: [Responses](https://dev.meta.ai/docs/protocols/responses),
  [usage](https://dev.meta.ai/docs/token-counting), [reasoning](https://dev.meta.ai/docs/reasoning).
- Google: [REST contract](https://ai.google.dev/api/generate-content),
  [thought signatures](https://ai.google.dev/gemini-api/docs/generate-content/thought-signatures).

## Chat completions: DeepSeek and local models

One adapter speaks the streamed chat completions protocol for two vendors.
DeepSeek has the fixed endpoint `https://api.deepseek.com/chat/completions`.
`local` is a self-hosted server such as llama.cpp (`llama-server --jinja`) or
vLLM, at the endpoint the workspace sets. Every request sends `stream`,
`stream_options.include_usage`, `max_tokens`, function tools with tool choice
`auto`, and the reasoning effort. For DeepSeek, `none` sends
`thinking: {"type":"disabled"}` and any other effort sends thinking `enabled`
with that `reasoning_effort`; DeepSeek documents no parallel tool switch, so none
is sent. A local server receives `reasoning_effort` as chosen, `none` turning
thinking off in its chat template, and `parallel_tool_calls: true`.

The parser accepts one choice per chunk, with a `role`, text `content`,
`reasoning_content` and indexed `tool_calls` fragments, and refuses any other
delta field. Text is published as it streams; reasoning text never is. A
completion is final only at `data: [DONE]` after a finish reason: `stop` ends
the turn, `length` is the output limit and never releases tool work,
`content_filter` is a refusal, `tool_calls` stops for tools, and
`insufficient_system_resource` is an overload. Tool calls are assembled by
index; each needs an id, an offered name and arguments that parse as one JSON
object. The reply replayed to the model holds its text, its tool calls and its
`reasoning_content`, which DeepSeek requires back while tools are offered.
Every chunk must name the requested or an accepted served model.

Usage comes from the one usage object, sent with or after the finish reason. For
DeepSeek, `prompt_cache_hit_tokens` is cache read and `prompt_cache_miss_tokens`
uncached input, and their sum must equal `prompt_tokens`;
`prompt_tokens_details.cached_tokens`, when present, must equal the hits. For a
local server, `prompt_tokens_details.cached_tokens` is cache read and the rest of
`prompt_tokens` uncached input. Neither bills cache writes.
`completion_tokens_details.reasoning_tokens` is informational and at most the
output. Total must equal prompt plus completion, and any other usage field with
a nonzero value, such as DeepSeek's `server_tool_use`, leaves usage
unrecognized. A stream without usage completes with unknown usage, never zero.
A self-hosted model's price is what an administrator enters; a zero rate set is
accepted.

### Local endpoint

The endpoint is a workspace setting in Administration › AI › Providers › Local
models, read and changed only by `ManageModelProviders` holders. It is never
part of model context or of any other view. Setting it is a versioned, audited
command (operation id, expected provider version, identical replay, conflict
otherwise) listed with the provider changes. The first setting creates the
provider; a later one advances its version and disables it. A local provider
is qualified only when its current key was entered after its current endpoint,
so the sealed key is never sent to an address set after it: after an endpoint
change an administrator enters the key again and attests it before any Test or
call.

The base URL is absolute `http` or `https`, with no user information, query,
fragment, backslash or space, and chat completions are posted to
`<base>/chat/completions`. The API checks it on save, resolving a host name,
and again before every call. Each call pins the endpoint version it was
prepared with (`assistant.call_endpoints`). Local calls use their own handler:
it follows no redirect and, for every connection, resolves the host, checks
every address and connects only to a checked one, so a DNS change cannot point
a call elsewhere. Plain `http` reaches only loopback, RFC 1918, `100.64.0.0/10`
and IPv6 unique local addresses. No scheme reaches unspecified, link-local
(`169.254.0.0/16`, `fe80::/10`), multicast, metadata (`100.100.100.200`,
`fd00:ec2::254`, `fd20:ce::254`) or IPv4-embedding (`::/96`, `::ffff:0:0/96`,
`64:ff9b::/96`, `64:ff9b:1::/48`, `2001::/32`, `2002::/16`) addresses.

A server that reports no `prompt_tokens_details.cached_tokens` has every prompt
token counted as uncached input. A server must return reasoning in
`reasoning_content` (llama.cpp with `--jinja`, vLLM with a reasoning parser):
reasoning left inside `content` would be shown as answer text, and an
unrecognized delta field fails the call as unreadable.

Several local models share the one endpoint through the model catalog: each
model's identifier is the name its server serves (for llama.cpp, `--alias`).
More than one endpoint would need the endpoint keyed by a name chosen with each
model, and the endpoint version pinned per model rather than per provider.

Checks: `ChatCompletionsChecks` (synthetic recordings for both vendors: text,
tool continuation with reasoning replay, cache-hit usage, malformed chunks,
mismatched served model, missing usage, bounds, HTTP failures, endpoint form,
address classes and refused connections) and
`tools/check_local_model_providers.py` (HTTP Test, the endpoint command and its
refusals, pinning, zero price) in the provider adapter preview check.

