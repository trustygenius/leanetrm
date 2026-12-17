"""DeepSeek and local-model routing, the local endpoint setting and exact billing through HTTP Test on the owned synthetic preview only."""

import json
from collections.abc import Callable
from decimal import Decimal
from typing import Any
from uuid import uuid4

from check_model_qualification import command, terms
from check_model_versions import capabilities
from fake_model_provider import FakeProvider, Trap, stream
from preview_client import PreviewClient

LOCAL = "http://10.20.30.40:8095/v1"


def chunk(
    model: str,
    delta: dict[str, Any] | None = None,
    finish: str | None = None,
    usage: dict[str, Any] | None = None,
    *,
    choices: bool = True,
) -> str:
    """One server-sent chat completion chunk with a single choice, or none."""
    body = {
        "id": "chatcmpl-synthetic",
        "object": "chat.completion.chunk",
        "created": 1,
        "model": model,
        "choices": [{"index": 0, "delta": delta or {}, "finish_reason": finish}]
        if choices
        else [],
    }
    if usage is not None:
        body["usage"] = usage
    return "data: " + json.dumps(body, separators=(",", ":")) + "\n\n"


def recording(vendor: str, model: str, served: str | None = None) -> str:
    """A synthetic text completion whose usage arrives in a chunk of its own, then the end marker."""
    served = served or model
    usage = {
        "prompt_tokens": 100,
        "completion_tokens": 10,
        "total_tokens": 110,
        "prompt_tokens_details": {"cached_tokens": 20},
    }
    if vendor == "deepseek":
        usage |= {
            "prompt_cache_hit_tokens": 20,
            "prompt_cache_miss_tokens": 80,
            "completion_tokens_details": {"reasoning_tokens": 3},
        }
    return (
        chunk(served, {"role": "assistant", "content": None})
        + chunk(served, {"content": "ready"})
        + chunk(served, finish="stop")
        + chunk(served, usage=usage, choices=False)
        + "data: [DONE]\n\n"
    )


def provider(admin: PreviewClient, vendor: str) -> dict[str, Any]:
    """The vendor's entry in the Providers directory."""
    return next(
        p
        for p in admin.call("settings/ai/providers")["providers"]
        if p["vendor"] == vendor
    )


def endpoint(
    admin: PreviewClient,
    expected: int,
    url: str,
    operation: str | None = None,
    status: int = 200,
) -> dict[str, Any]:
    """Set the local endpoint, expecting the given status."""
    return admin.call(
        "settings/ai/providers/local-endpoint",
        {
            "operationId": operation or str(uuid4()),
            "expectedVersion": expected,
            "url": url,
        },
        expected=status,
    )


def run_checks(
    query: Callable[[str], str],
    manifest: dict[str, str],
    fake: FakeProvider,
    trap: Trap,
    admin: PreviewClient,
) -> None:
    """Qualify DeepSeek and a local server through HTTP Test, after the local endpoint command and its refusals."""
    # The local endpoint is refused before it is stored unless it is an http or https base URL whose plain-http
    # addresses are private, and never a link-local or metadata address.
    before = provider(admin, "local")
    assert (
        before["endpoint"] is None
        and before["localEndpoint"] is None
        and before["mapping"]["mapping"] == "local_chat_v1"
    )
    for refused in (
        "http://203.0.113.9/v1",
        "http://169.254.169.254/latest",
        "https://169.254.169.254/v1",
        "http://user:pw@10.0.0.5/v1",
        "http://10.0.0.5/v1?x=1",
        "ftp://10.0.0.5/v1",
        "http://[fe80::1]/v1",
    ):
        assert (
            endpoint(admin, before["version"], refused, status=422)["code"]
            == "local_endpoint_refused"
        ), refused
    assert (
        endpoint(admin, before["version"], "", status=422)["code"]
        == "local_endpoint_refused"
    )
    assert query("SELECT count(*) FROM assistant.local_endpoints;") == "0"
    operation = str(uuid4())
    first = endpoint(admin, before["version"], LOCAL, operation)
    assert (
        first["vendor"] == "local"
        and first["version"] == 1
        and first["localEndpoint"]["url"] == LOCAL
        and first["localEndpoint"]["version"] == 1
    )
    assert endpoint(admin, before["version"], LOCAL, operation) == first, (
        "an identical retry replays its outcome"
    )
    assert (
        endpoint(admin, before["version"], LOCAL + "/", operation, 409)["code"]
        == "model_admin_conflict"
    )
    assert endpoint(admin, 0, LOCAL, status=409)["code"] == "model_admin_conflict", (
        "a stale version conflicts"
    )
    listed = provider(admin, "local")
    assert (
        listed["endpoint"] == {"url": LOCAL, "check": True}
        and listed["localEndpoint"]["url"] == LOCAL
        and not listed["qualified"]
    )
    print(
        "PASS local endpoint: refused addresses, versioned audited command, replay and conflict",
        flush=True,
    )

    for vendor, mapping in [
        ("deepseek", "deepseek_chat_v1"),
        ("local", "local_chat_v1"),
    ]:
        current = provider(admin, vendor)
        keyed = admin.call(
            "settings/ai/providers/key",
            {
                "operationId": str(uuid4()),
                "vendor": vendor,
                "expectedVersion": current["version"],
                "key": "sk-synthetic-adapter-" + vendor + "-key",
            },
        )
        recorded = admin.call(
            "settings/ai/providers/terms", terms(vendor, keyed["version"])
        )
        attested = admin.call(
            "settings/ai/providers/attest", command(vendor, recorded["version"])
        )
        assert attested["qualified"], attested
        identifier = "model-synthetic-adapter-" + vendor
        added = admin.call(
            "settings/ai/models/add",
            {
                "operationId": str(uuid4()),
                "vendor": vendor,
                "identifier": identifier,
                "displayName": "Synthetic adapter " + vendor,
            },
        )
        efforts = ["none", "high"] if vendor == "deepseek" else ["none"]
        saved = admin.call(
            "settings/ai/models/edit",
            capabilities(
                added["id"],
                1,
                outputLimit=1024,
                reasoningEfforts=efforts,
                acceptedServed=[],
            ),
        )
        assert saved["qualified"] and saved["capability"]["mapping"] == mapping
        # A self-hosted model may be priced at zero; DeepSeek's deliberately synthetic rates give an independent amount.
        rate = "0" if vendor == "local" else None
        admin.call(
            "settings/ai/models/price",
            {
                "operationId": str(uuid4()),
                "modelId": added["id"],
                "expectedSequence": 0,
                "currency": {
                    "catalogId": manifest["referenceCatalogId"],
                    "revisionId": manifest["referenceRevisionId"],
                    "code": "usd",
                },
                "rates": {
                    "uncachedInput": rate or "1",
                    "cacheRead": rate or "2",
                    "cacheWrite": None,
                    "output": rate or "4",
                },
                "tier": None,
                "effectiveFrom": "2020-01-01T00:00:00Z",
                "effectiveTo": None,
            },
        )
        body = {
            "operationId": str(uuid4()),
            "modelId": added["id"],
            "reasoning": efforts[-1],
        }
        sent = len(fake.received)
        fake.respond(stream(recording(vendor, identifier)))
        result = admin.call("settings/ai/providers/test", body)
        assert (
            result["outcome"] == "succeeded"
            and result["mapping"] == mapping
            and result["usage"]["status"] == "recognized"
        ), result
        assert result["cost"]["status"] == "priced" and Decimal(
            result["cost"]["amount"]
        ) == (Decimal("0.00016") if vendor == "deepseek" else 0), result
        request = fake.received[-1]
        assert (
            request["path"]
            == ("/chat/completions" if vendor == "deepseek" else "/v1/chat/completions")
            and len(fake.received) == sent + 1
        )
        assert (
            dict(request["headers"])["authorization"]
            == "Bearer sk-synthetic-adapter-" + vendor + "-key"
        )
        sent_body = json.loads(request["body"])
        assert (
            sent_body["model"] == identifier
            and sent_body["stream"]
            and sent_body["stream_options"] == {"include_usage": True}
        )
        assert (
            (
                sent_body["thinking"] == {"type": "enabled"}
                and sent_body["reasoning_effort"] == "high"
            )
            if vendor == "deepseek"
            else sent_body["reasoning_effort"] == "none"
        )
        assert (
            admin.call("settings/ai/providers/test", body) == result
            and len(fake.received) == sent + 1
        )
        fake.respond(
            stream(recording(vendor, identifier, "model-synthetic-wrong-served"))
        )
        wrong = admin.call(
            "settings/ai/providers/test", body | {"operationId": str(uuid4())}
        )
        assert (
            wrong["outcome"] == "model_mismatch"
            and wrong["served"] == "model-synthetic-wrong-served"
        ), wrong
        assert (
            wrong["usage"]["status"] == "unrecognized"
            and wrong["cost"]["status"] != "priced"
        )
        if vendor == "local":
            pinned = query(
                f"SELECT string_agg(e.endpoint_version::text,',' ORDER BY c.started_at) FROM assistant.call_endpoints e "
                f"JOIN assistant.model_calls c ON c.id=e.call_id WHERE c.model_id='{added['id']}';"
            )
            assert pinned == "1,1", pinned
            enabled = admin.call(
                "settings/ai/providers/enable",
                command(vendor, provider(admin, vendor)["version"]),
            )
            assert enabled["enabled"]
            # A new endpoint disables the provider and unqualifies it: the sealed key is never sent to an
            # address set after it. Test is refused and sends nothing until the key is entered again and attested.
            moved = endpoint(admin, enabled["version"], "http://10.20.30.41:8095/v1")
            assert (
                not moved["enabled"]
                and not moved["qualified"]
                and moved["localEndpoint"]["version"] == 2
            ), moved
            sent = len(fake.received)
            refused = admin.call(
                "settings/ai/providers/test",
                body | {"operationId": str(uuid4())},
                expected=409,
            )
            assert refused["code"] == "model_provider_unqualified", refused
            assert len(fake.received) == sent
            rekeyed = admin.call(
                "settings/ai/providers/key",
                {
                    "operationId": str(uuid4()),
                    "vendor": vendor,
                    "expectedVersion": moved["version"],
                    "key": "sk-synthetic-adapter-" + vendor + "-key",
                },
            )
            assert not rekeyed["qualified"]
            reattested = admin.call(
                "settings/ai/providers/attest", command(vendor, rekeyed["version"])
            )
            assert reattested["qualified"] and not reattested["enabled"], reattested
            fake.respond(stream(recording(vendor, identifier)))
            again = admin.call(
                "settings/ai/providers/test", body | {"operationId": str(uuid4())}
            )
            assert (
                again["outcome"] == "succeeded"
                and fake.received[-1]["path"] == "/v1/chat/completions"
            )
            assert (
                query(
                    f"SELECT max(e.endpoint_version) FROM assistant.call_endpoints e JOIN assistant.model_calls c ON c.id=e.call_id "
                    f"WHERE c.model_id='{added['id']}';"
                )
                == "2"
            )
            audit = [
                a["action"]
                for a in admin.call("settings/ai/providers")["audit"]
                if a["vendor"] == "local"
            ]
            assert audit.count("set_local_endpoint") == 2, audit
        assert (
            query(
                f"SELECT count(*) FROM assistant.model_calls c LEFT JOIN assistant.model_call_outcomes o ON o.call_id=c.id "
                f"WHERE c.model_id='{added['id']}' AND o.call_id IS NULL;"
            )
            == "0"
        )
        print(
            "PASS "
            + vendor
            + " HTTP Test: admitted mapping, endpoint, credential header, exact cost, replay and durable mismatch close",
            flush=True,
        )
    assert trap.connections == 0
