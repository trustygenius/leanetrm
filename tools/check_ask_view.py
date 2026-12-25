"""The installation's Ask view record and what a person reads of it; newly owned synthetic preview only."""

import json
from collections.abc import Callable, Mapping, Sequence
from concurrent.futures import ThreadPoolExecutor
from uuid import uuid4

from assistant_context import Contexts, expect, refused
from preview_client import PreviewClient

SETTINGS = "settings/ai/ask-view"
NOT_ENABLED = {"enabled": False, "suggestedQuestions": []}
QUESTIONS = [
    "What changed in the synthetic book today?",
    "Which <b>synthetic</b> trades are missing terms?",
]


def run_checks(
    url: str,
    query: Callable[..., str],
    manifest: Mapping[str, str],
    psql: Sequence[str],
    environment: Mapping[str, str],
) -> None:
    """Check who edits and reads the record, its bounds, retries, contention and history."""

    def check(name: str, condition: bool) -> None:
        assert condition, name
        print("PASS " + name, flush=True)

    def client(profile: str) -> PreviewClient:
        result = PreviewClient(url)
        result.bootstrap()
        result.call("profile", {"profile": profile})
        return result

    def request(expected: int, **changes: object) -> dict[str, object]:
        return {
            "operationId": str(uuid4()),
            "expectedVersion": expected,
            "enabled": True,
            "suggestedQuestions": QUESTIONS,
            **changes,
        }

    admin, trader, viewer = client("admin"), client("trader"), client("viewer")
    contexts = Contexts(query, manifest)

    check(
        "an installation with no Ask view record states that Ask is not enabled",
        admin.call(SETTINGS) == {"current": None}
        and trader.call("assistant/ask-view") == NOT_ENABLED,
    )
    trader.call(SETTINGS, expected=403)
    trader.call(SETTINGS + "/save", request(0), expected=403)
    viewer.call("assistant/ask-view", expected=403)
    check(
        "only an assistant settings editor reads or saves the record, and only a person who may use agents reads Ask",
        True,
    )

    for problem, body in {
        "more than eight questions": request(
            0, suggestedQuestions=[f"Synthetic question {n}?" for n in range(9)]
        ),
        "a question over 200 characters": request(0, suggestedQuestions=["q" * 201]),
        "an empty question": request(0, suggestedQuestions=[""]),
        "a question of spaces": request(0, suggestedQuestions=["   "]),
        "a leading space": request(0, suggestedQuestions=[" Synthetic question?"]),
        "a second line": request(0, suggestedQuestions=["Synthetic\nquestion?"]),
        "a line separator": request(0, suggestedQuestions=["Synthetic\u2028question?"]),
        "a control character": request(0, suggestedQuestions=["Synthetic\u0007?"]),
        "a null character": request(0, suggestedQuestions=["Synthetic\u0000?"]),
        "half a surrogate pair": request(0, suggestedQuestions=["Synthetic\ud800?"]),
        "a repeated question": request(0, suggestedQuestions=["Same?", "Same?"]),
        "a missing question": request(0, suggestedQuestions=[None]),
        "a question that is not text": request(0, suggestedQuestions=[1]),
        "no list": request(0, suggestedQuestions=None),
        "one question outside a list": request(0, suggestedQuestions="Synthetic?"),
        "a negative version": request(-1),
        "an empty request identity": request(
            0, operationId="00000000-0000-0000-0000-000000000000"
        ),
    }.items():
        outcome = admin.call(SETTINGS + "/save", body, expected=422)
        assert outcome["code"] == "ask_view_input", (problem, outcome)
    for problem, body in {
        "an unknown member": request(0, layout="wide"),
        "no enabled choice": {k: v for k, v in request(0).items() if k != "enabled"},
        "an enabled choice that is not a boolean": request(0, enabled="true"),
    }.items():
        outcome = admin.call(SETTINGS + "/save", body, expected=400)
        assert outcome["code"] == "request_format", (problem, outcome)
    check(
        "an incomplete or unbounded record is refused and nothing is recorded",
        admin.call(SETTINGS) == {"current": None},
    )

    first = request(0)
    saved = admin.call(SETTINGS + "/save", first)
    check(
        "a save records version 1 and a retry returns it",
        saved == {"version": 1} and admin.call(SETTINGS + "/save", first) == saved,
    )
    check(
        "the same request with other content is refused",
        admin.call(SETTINGS + "/save", {**first, "enabled": False}, expected=409)[
            "code"
        ]
        == "ask_view_conflict",
    )
    check(
        "a stale version is refused",
        admin.call(SETTINGS + "/save", request(0, enabled=False), expected=409)["code"]
        == "ask_view_version_conflict",
    )
    check(
        "an unchanged record keeps its version",
        admin.call(SETTINGS + "/save", request(1)) == {"version": 1},
    )
    editor = query(
        "SELECT display_name FROM security.workspace_memberships WHERE "
        f"workspace_id='{contexts.workspace}' AND principal_id='{contexts.administrator}';"
    )
    current = admin.call(SETTINGS)["current"]
    check(
        "the editor reads the current record, who recorded it and when",
        {k: v for k, v in current.items() if k != "recordedAt"}
        == {
            "version": 1,
            "enabled": True,
            "suggestedQuestions": QUESTIONS,
            "recordedBy": editor,
        }
        and bool(current["recordedAt"]),
    )
    check(
        "a person who may use agents reads the questions in order, as the text that was saved",
        trader.call("assistant/ask-view")
        == {"enabled": True, "suggestedQuestions": QUESTIONS},
    )

    longest = [f"{n}" + "q" * 199 for n in range(8)]
    admin.call(
        SETTINGS + "/save", request(1, enabled=False, suggestedQuestions=longest)
    )
    check(
        "eight questions of 200 characters are kept, and none reach a person while Ask is not enabled",
        admin.call(SETTINGS)["current"]["suggestedQuestions"] == longest
        and trader.call("assistant/ask-view") == NOT_ENABLED,
    )
    check(
        "an earlier save still replays its first outcome",
        admin.call(SETTINGS + "/save", first) == {"version": 1},
    )

    contenders = [client("admin"), client("admin")]
    bodies = [request(2, suggestedQuestions=[f"Contender {n}?"]) for n in range(2)]

    def contend(pair: tuple[PreviewClient, dict[str, object]]) -> dict[str, object]:
        session, body = pair
        return session.call(SETTINGS + "/save", body, expected=(200, 409))

    with ThreadPoolExecutor(2) as pool:
        outcomes = list(pool.map(contend, zip(contenders, bodies, strict=True)))
    check(
        "two saves of one version record one and refuse the other",
        sorted(str(o.get("code", o.get("version"))) for o in outcomes)
        == ["3", "ask_view_version_conflict"]
        and query(
            "SELECT max(version)||':'||count(*) FROM assistant.ask_view_versions;"
        )
        == "3:3",
    )

    save = "PERFORM assistant.save_ask_view('{}',3,{},'{}'::jsonb);"
    contexts.runtime(
        "admin", refused(save.format(uuid4(), "NULL", "[]"), "ask_view_input")
    )
    contexts.runtime(
        "admin",
        refused(
            f"PERFORM assistant.save_ask_view('{uuid4()}',NULL,true,'[]'::jsonb);",
            "ask_view_input",
        ),
    )
    contexts.runtime(
        "admin",
        refused(
            f"PERFORM assistant.save_ask_view('{uuid4()}',3,true,NULL);",
            "ask_view_input",
        ),
    )
    check("the database refuses a missing choice, version or list itself", True)

    contexts.delegated_agent(
        expect(save.format(uuid4(), "true", "[]"), "42501")
        + expect("PERFORM assistant.ask_view_directory();", "42501"),
        "ManageAssistantPrompts",
    )
    check("an agent's delegated authority cannot read or change the record", True)
    check(
        "another workspace has its own record",
        json.loads(
            contexts.second_workspace("SELECT assistant.ask_view_directory()::text;")
        )
        == {"current": None},
    )

    lock = (
        "SELECT pg_advisory_xact_lock(hashtextextended("
        f"'{contexts.workspace}:assistant_ask_view',0))"
    )
    failure = contexts.expiring(
        psql,
        environment,
        "grant",
        lock,
        f"SELECT assistant.save_ask_view('{uuid4()}',3,true,'[]'::jsonb);",
    )
    check(
        "a save waiting for another rechecks the editor's permission before it records",
        failure is not None
        and "42501" in failure
        and query("SELECT count(*) FROM assistant.ask_view_versions;") == "3",
    )
    for table in ("ask_view_versions", "ask_view_commands"):
        for change in (
            f"UPDATE assistant.{table} SET version=9",
            f"DELETE FROM assistant.{table}",
        ):
            try:
                query(f"BEGIN;{change};ROLLBACK;")
            except RuntimeError as error:
                assert "immutable" in str(error), error
            else:
                raise AssertionError(f"{table} accepted a change to a recorded row")
    check("recorded versions and requests cannot be changed or removed", True)

    operations = {
        operation["id"]: operation["effect"]
        for scope in admin.call("settings/ai/page-settings")["scopes"]
        for operation in scope["operations"]
        if "ask-view" in operation["id"]
    }
    check(
        "the assistant may read this setting and cannot propose a change to it",
        operations == {"settings.ai.ask-view_v1": "read"},
    )

    # The browser checks that follow sign in to the workspace, so Ask is not left enabled for them.
    admin.call(SETTINGS + "/save", request(3, enabled=False, suggestedQuestions=[]))
    check(
        "a workspace whose Ask is turned off again offers it to nobody",
        trader.call("assistant/ask-view") == NOT_ENABLED,
    )
