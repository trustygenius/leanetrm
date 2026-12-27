#!/usr/bin/env python3
"""Populated D541 upgrade check for migration 0574, FX fixing corrections.

Before the migration a person who may import observations records the first release of a synthetic USD/CAD fixing,
and a correction of it is refused as an ambiguous column reference. The migration must keep the release, its
observation and its command receipt exactly as recorded and leave the function's ownership, grants and settings as
they were. Afterwards the retried first request returns its first outcome, and the correction is recorded as a new
revision of the same release.
"""

import json
from collections.abc import Callable
from pathlib import Path
from typing import Any
from uuid import uuid4

from check_fx_cash_fixing_upgrade import CODE, load_synthetic_pair, refused
from check_reference_editing import main

MIGRATION = "0574_fx_fixing_corrections.sql"
FUNCTION = "security.record_fx_fixing(uuid,jsonb)"
EVENT = "synthetic-usd-cad-2020-12-18"

Query = Callable[[str], str]


def _record(
    query: Query, manifest: dict[str, Any], body: dict[str, Any], person: str = "editor"
) -> dict[str, Any]:
    """Record a fixing release as a demo person, by default the editor, as the FX markets page does."""
    catalog = manifest["catalogId"]
    issue = (
        f"security.issue_context('{manifest.get('identityIssuer', 'https://preview.invalid')}','{person}',"
        f"'human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',120)"
    )
    lines = query(
        f"BEGIN;SET LOCAL SESSION AUTHORIZATION preview_authenticator;SELECT {issue} AS token \\gset\n"
        "SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context(:'token');\n"
        f"SELECT 'outcome='||security.record_fx_fixing('{catalog}','{json.dumps(body)}'::jsonb)::text;\n"
        "COMMIT;"
    ).splitlines()
    return json.loads(
        next(line for line in lines if line.startswith("outcome=")).removeprefix(
            "outcome="
        )
    )


def _release(
    manifest: dict[str, Any],
    request: str,
    revision: str,
    value: str,
    corrects: str | None,
) -> dict[str, Any]:
    """One release of the synthetic fixing anchored at 16:00 UTC on 18 December 2020."""
    return {
        "requestId": request,
        "definitionRevisionId": manifest["revisionId"],
        "curveCode": CODE,
        "anchorAt": "2020-12-18T16:00:00Z",
        "publishedAt": "2020-12-18T16:05:00Z",
        "value": value,
        "sourceEventId": EVENT,
        "sourceRevisionId": revision,
        "correctsObservationId": corrects,
    }


def _listed(
    query: Query, manifest: dict[str, Any], cutoff: str | None = None
) -> list[tuple[str, str, str]]:
    """The synthetic pair's fixings an authorized reader is told, latest first, as (observation, value, known at).

    Args:
        query: Runs SQL as the database owner.
        manifest: The preview manifest.
        cutoff: The knowledge cutoff of the read; current knowledge when omitted.
    """
    catalog, day = manifest["catalogId"], manifest["frames"][-1]["at"][:10]
    at = "NULL" if cutoff is None else f"'{cutoff}'::timestamptz"
    issue = (
        f"security.issue_context('{manifest.get('identityIssuer', 'https://preview.invalid')}','viewer',"
        f"'human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',120)"
    )
    lines = query(
        f"BEGIN;SET LOCAL SESSION AUTHORIZATION preview_authenticator;SELECT {issue} AS token \\gset\n"
        "SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context(:'token');\n"
        f"SELECT 'curves='||security.read_fx_curves('{catalog}',security.resolve_operation_context('{catalog}','{day}',{at}))::text;\n"
        "SELECT security.finish_operation_read();COMMIT;"
    ).splitlines()
    curves = json.loads(
        next(line for line in lines if line.startswith("curves=")).removeprefix(
            "curves="
        )
    )
    (curve,) = [
        c
        for c in curves
        if c["code"] == CODE and c["definitionRevisionId"] == manifest["revisionId"]
    ]
    return [(f["observationId"], f["value"], f["knownAt"]) for f in curve["fixings"]]


def _stored(query: Query, catalog: str) -> dict[str, Any]:
    """Every stored observation, release and command receipt of the synthetic fixing, as stored."""
    return json.loads(
        query(
            "SELECT jsonb_build_object("
            "'observations',(SELECT jsonb_agg(to_jsonb(o) ORDER BY o.source_revision_id) FROM market_data.observations o "
            f"WHERE(o.catalog_id,o.source_event_id)=('{catalog}','{EVENT}')),"
            "'releases',(SELECT jsonb_agg(to_jsonb(r) ORDER BY r.observation_id) FROM market_data.fx_fixing_releases r "
            f"WHERE r.catalog_id='{catalog}' AND r.curve_code='{CODE}'),"
            "'commands',(SELECT jsonb_agg(to_jsonb(c) ORDER BY c.request_id) FROM market_data.fx_fixing_commands c "
            f"WHERE c.catalog_id='{catalog}'))::text;"
        )
    )


def _function(query: Query) -> dict[str, Any]:
    """Everything about the function except its body: owner, grants, language, security and settings."""
    return json.loads(
        query(
            "SELECT jsonb_build_object('owner',f.proowner::regrole::text,'acl',f.proacl::text[],"
            "'language',l.lanname,'definer',f.prosecdef,'config',f.proconfig,'volatility',f.provolatile,"
            "'arguments',f.proargnames,'returns',f.prorettype::regtype::text)::text "
            "FROM pg_proc f JOIN pg_language l ON l.oid=f.prolang "
            f"WHERE f.oid=to_regprocedure('{FUNCTION}');"
        )
    )


def qualification() -> None:
    """Record a fixing release before 0574 and reconcile it, and correct it, after."""
    retained: dict[str, Any] = {}

    def before(query: Query, migration: Path) -> None:
        if migration.name != MIGRATION:
            return
        manifest = load_synthetic_pair(query, migration.parents[2])
        catalog = manifest["catalogId"]
        first = _release(manifest, str(uuid4()), "1", "1.3", None)
        outcome = _record(query, manifest, first)
        assert (
            outcome["changed"] is True and outcome["correctsObservationId"] is None
        ), outcome
        # Before the migration a correction of the release is refused.
        correction = _release(
            manifest, str(uuid4()), "2", "1.31", outcome["observationId"]
        )
        refused(lambda: _record(query, manifest, correction), "is ambiguous")
        # A function changed locally is refused, not replaced.
        body = migration.read_text().split("BEGIN;", 1)[1].rsplit("COMMIT;", 1)[0]
        refused(
            lambda: query(
                f"BEGIN;ALTER FUNCTION {FUNCTION} SECURITY INVOKER;{body}ROLLBACK;"
            ),
            f"fx_fixing_upgrade: unexpected helper {FUNCTION}",
        )
        retained.update(
            manifest=manifest,
            first=first,
            outcome=outcome,
            correction=correction,
            stored=_stored(query, catalog),
            function=_function(query),
        )

    def after(query: Query, _: dict[str, Any]) -> None:
        manifest, outcome = retained["manifest"], retained["outcome"]
        catalog = manifest["catalogId"]
        assert _stored(query, catalog) == retained["stored"], (
            "The migration changed a recorded fixing."
        )
        assert _function(query) == retained["function"], (
            "The migration changed the function's ownership or settings."
        )
        # The retried first request returns its first outcome.
        assert _record(query, manifest, retained["first"]) == outcome
        corrected = _record(query, manifest, retained["correction"])
        assert corrected["changed"] is True and corrected["value"] == "1.31", corrected
        assert corrected["correctsObservationId"] == outcome["observationId"], corrected
        assert corrected["firstObservationId"] == outcome["observationId"], corrected
        assert (corrected["anchorAt"], corrected["publishedAt"]) == (
            outcome["anchorAt"],
            outcome["publishedAt"],
        )
        # The same correction under another request is the same fact, not a second revision.
        again = _record(
            query, manifest, {**retained["correction"], "requestId": str(uuid4())}
        )
        assert again == {
            **corrected,
            "changed": False,
            "requestId": again["requestId"],
        }, again
        # A second correction restores the original value as a third revision of the same release.
        restored = _record(
            query,
            manifest,
            _release(manifest, str(uuid4()), "3", "1.3", corrected["observationId"]),
        )
        assert restored["changed"] is True and restored["value"] == "1.3", restored
        assert restored["correctsObservationId"] == corrected["observationId"]
        assert restored["firstObservationId"] == outcome["observationId"], restored
        ids = [
            restored["observationId"],
            corrected["observationId"],
            outcome["observationId"],
        ]
        current = _listed(query, manifest)
        assert [(i, v) for i, v, _ in current] == list(zip(ids, ["1.3", "1.31", "1.3"]))
        # Each revision's knowledge cutoff sees it and the earlier ones, and the original release throughout.
        known = {i: k for i, _, k in current}
        for count, observation in ((1, ids[2]), (2, ids[1]), (3, ids[0])):
            seen = _listed(query, manifest, known[observation])
            assert seen == current[-count:], (observation, seen)
        # A person who may not import observations is refused, and records nothing.
        refused(
            lambda: _record(
                query,
                manifest,
                _release(
                    manifest, str(uuid4()), "4", "1.32", restored["observationId"]
                ),
                person="viewer",
            ),
            "fx_denied",
        )
        stored = _stored(query, catalog)
        assert len(stored["observations"]) == 3 and len(stored["releases"]) == 3, stored
        print(
            "PASS 0574 D541 populated upgrade: a fixing release recorded before the migration, whose correction the "
            "migration's predecessor refused, keeps its observation, release and command receipt; the function keeps "
            "its owner, grants and settings, and a locally changed one is refused; the retried first request returns "
            "its first outcome, the correction is a new revision of the same release, and recording it again under "
            "another request returns it unchanged; a second correction back to the original value is a third revision, "
            "each revision's knowledge cutoff sees exactly it and the earlier ones with the original release unchanged, "
            "and a person who may not import observations is refused",
            flush=True,
        )

    main(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _root: ("", "", "", {}),
        through_migration="0574",
    )


if __name__ == "__main__":
    qualification()
