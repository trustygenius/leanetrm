"""Native PostgreSQL 19 qualification of ``security.read_iso_virtual_evidence``.

The read returns, for up to 64 pricing nodes and a window of at most three
days, the latest provider revision of each real-time component price visible
at the bound knowledge context. The check records synthetic prices for a full
batch of nodes through the market editor's own operations, revises some of
them in a later batch, and establishes the answers at contexts captured before
and after the revision. Every read carries a statement bound below the
browser's wait for a page, so a read whose cost grows with the number of price
rows rather than the number of publications fails here.
"""

from __future__ import annotations

import hashlib
import json
from collections.abc import Callable
from datetime import UTC, datetime, timedelta
from typing import Any
from uuid import uuid4

from check_reference_editing import main

FUNCTION = "security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz)"
# A read of the most nodes the function accepts over one operating day: 73,728
# price rows. Tested per row, visibility makes the read take about twelve seconds;
# tested per publication, about one.
NODES = 64
WINDOW_START = datetime(2020, 12, 14, 5, tzinfo=UTC)
WINDOW = timedelta(days=1)
# The longest window the function accepts.
LONGEST_WINDOW = timedelta(days=3)
INTERVAL = timedelta(minutes=5)
MEASURES = ("total_lmp", "energy_component", "congestion_component", "loss_component")
# Below the 10 s a browser flow waits for a page.
STATEMENT_BOUND = "5s"
REVISED_NODE = 0
REVISED_INTERVALS = 12


def _stamp(at: datetime) -> str:
    return at.strftime("%Y-%m-%dT%H:%M:%SZ")


def run_checks(query: Callable[..., str], manifest: dict[str, Any]) -> None:
    """Record nodes, sources and prices, revise some, and qualify the reads."""
    from check_iso_ftr import prepare_iso_ftr_fixture

    catalog, tenant, workspace = (
        manifest[k] for k in ("catalogId", "tenantId", "workspaceId")
    )
    fixture = prepare_iso_ftr_fixture(query, manifest)
    ref_cat, ref_rev = fixture["referenceCatalogId"], fixture["referenceRevisionId"]
    day = manifest["frames"][0]["at"][:10]

    def check(name: str, condition: bool, actual: object = None) -> None:
        assert condition, f"{name}: {actual}"
        print("PASS " + name, flush=True)

    def as_user(subject: str, sql: str, end: str = "COMMIT") -> str:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid',"
            f"'{subject}','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',120);"
        )
        return query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{token}');{sql}{end};",
            timeout=120,
        )

    def write(function: str, body: dict[str, Any]) -> dict[str, Any]:
        text = json.dumps(body).replace("'", "''")
        return json.loads(
            as_user(
                "editor",
                f"SELECT {function}('{catalog}','{uuid4()}','{text}'::jsonb)::text;",
            )
        )

    def capture() -> str:
        return as_user(
            "trader",
            f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);",
        )

    model = write(
        "market_data.iso_save_network_model",
        {
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "modelCode": "PJM_EVIDENCE_READS",
            "effectiveFrom": "2020-01-01",
            "effectiveTo": None,
            "sourceCode": "iso_feed",
        },
    )
    saved = write(
        "market_data.iso_save_pricing_nodes",
        {
            "networkModelId": model["id"],
            "nodes": [
                {
                    "externalNodeId": str(51000 + n),
                    "nodeCode": f"EVIDENCE_{n:02d}",
                    "displayName": f"Synthetic evidence node {n:02d}",
                    "nodeKind": "hub",
                    "settlementPointType": None,
                    "parentZoneNodeId": None,
                    "activeFrom": "2020-01-01",
                    "activeTo": None,
                }
                for n in range(NODES)
            ],
        },
    )
    nodes = [str(node["id"]) for node in saved["nodes"]]
    assert len(nodes) == NODES, saved

    intervals = [WINDOW_START + INTERVAL * n for n in range(int(WINDOW / INTERVAL))]

    def batch(source: str, rows: list[dict[str, Any]]) -> None:
        document = json.dumps(rows, sort_keys=True)
        write(
            "power_data.iso_record_component_lmp_batch",
            {
                "sourceId": source,
                "provenanceKind": "SyntheticFixture",
                "documentSha256": hashlib.sha256(document.encode()).hexdigest(),
                "rows": rows,
            },
        )

    def row(start: datetime, energy: str, revision: int) -> dict[str, Any]:
        total = f"{float(energy) + 6.25:.2f}"
        return {
            "startsAtUtc": _stamp(start),
            "endsAtUtc": _stamp(start + INTERVAL),
            "totalLmp": total,
            "energyComponent": energy,
            "congestionComponent": "5.00",
            "lossComponent": "1.25",
            "settlementPointPrice": None,
            "providerRevision": revision,
        }

    sources = []
    for node in nodes:
        source = write(
            "power_data.iso_save_component_source",
            {
                "nodeId": node,
                "isoReferenceCatalogId": ref_cat,
                "isoReferenceRevisionId": ref_rev,
                "provider": "SYNTHETIC",
                "dataset": "rt_five_min_lmps",
                "market": "RT",
                "intervalMinutes": 5,
                "seriesRole": "rt_physical_interval_lmp",
            },
        )["id"]
        sources.append(source)
        batch(source, [row(start, "30.00", 1) for start in intervals])

    before_revision = capture()
    revised = intervals[:REVISED_INTERVALS]
    batch(sources[REVISED_NODE], [row(start, "40.00", 2) for start in revised])
    after_revision = capture()

    def read(
        context: str, node_ids: list[str], until: datetime
    ) -> list[dict[str, Any]]:
        pinned = "ARRAY[" + ",".join(f"'{node}'" for node in node_ids) + "]::uuid[]"
        result = as_user(
            "trader",
            f"SELECT security.use_market_context('{catalog}','{context}');"
            f"SELECT security.use_trading_context('{catalog}','{manifest['frames'][0]['at']}');"
            f"SET LOCAL statement_timeout='{STATEMENT_BOUND}';"
            f"SELECT security.read_iso_virtual_evidence('{catalog}','{ref_cat}','{ref_rev}','pjm',"
            f"{pinned},'{_stamp(WINDOW_START)}','{_stamp(until)}')::text;",
            end="ROLLBACK",
        )
        return json.loads(result.splitlines()[-1])["observations"]

    def prices(observations: list[dict[str, Any]], node: str) -> set[tuple[str, int]]:
        return {
            (o["price"], o["providerRevision"])
            for o in observations
            if o["nodeId"] == node
            and o["priceMeasure"] == "energy_component"
            and o["startsAtUtc"] < _stamp(revised[-1] + INTERVAL)
        }

    full = WINDOW_START + WINDOW
    earlier = read(before_revision, nodes, full)
    check(
        "a full read returns every visible interval and measure of every node within the bound",
        len(earlier) == NODES * len(intervals) * len(MEASURES),
        len(earlier),
    )
    check(
        "a context captured before the revision reads the first provider revision",
        prices(earlier, nodes[REVISED_NODE]) == {("30", 1)},
        prices(earlier, nodes[REVISED_NODE]),
    )
    later = read(after_revision, nodes, full)
    check(
        "a context captured after it reads the revised intervals and no duplicates",
        prices(later, nodes[REVISED_NODE]) == {("40", 2)}
        and len(later) == NODES * len(intervals) * len(MEASURES),
        (prices(later, nodes[REVISED_NODE]), len(later)),
    )
    check(
        "the revision changes no other node",
        prices(later, nodes[1]) == {("30", 1)},
        prices(later, nodes[1]),
    )
    narrow = read(after_revision, nodes[:1], WINDOW_START + timedelta(hours=1))
    check(
        "a read covers only the nodes and window asked for",
        len(narrow) == 12 * len(MEASURES)
        and {o["nodeId"] for o in narrow} == {nodes[0]},
        len(narrow),
    )

    def refused(sql: str, message: str, state: str) -> bool:
        as_user(
            "trader",
            f"SELECT security.use_market_context('{catalog}','{after_revision}');"
            f"SELECT security.use_trading_context('{catalog}','{manifest['frames'][0]['at']}');"
            f"DO $$ BEGIN PERFORM {sql};RAISE EXCEPTION 'Expected rejection';"
            f"EXCEPTION WHEN SQLSTATE '{state}' THEN IF SQLERRM<>'{message}' THEN RAISE;END IF;END $$;",
            end="ROLLBACK",
        )
        return True

    many = (
        "ARRAY["
        + ",".join(f"'{node}'" for node in nodes + [str(uuid4())])
        + "]::uuid[]"
    )
    check(
        "a read of more than 64 nodes or a window over three days is refused",
        refused(
            f"security.read_iso_virtual_evidence('{catalog}','{ref_cat}','{ref_rev}','pjm',{many},"
            f"'{_stamp(WINDOW_START)}','{_stamp(full)}')",
            "iso_virtual_input",
            "P0001",
        )
        and refused(
            f"security.read_iso_virtual_evidence('{catalog}','{ref_cat}','{ref_rev}','pjm',"
            f"ARRAY['{nodes[0]}']::uuid[],'{_stamp(WINDOW_START)}',"
            f"'{_stamp(WINDOW_START + LONGEST_WINDOW + INTERVAL)}')",
            "iso_virtual_input",
            "P0001",
        ),
    )
    check(
        "the function stays a security definer owned by the security owner, "
        "readable by the runtime and the risk worker only",
        query(
            "SELECT concat_ws('|',pg_get_userbyid(p.proowner),p.prosecdef,p.proconfig,"
            "(SELECT string_agg(a::text,',' ORDER BY a::text) FROM unnest(p.proacl) a)) "
            f"FROM pg_proc p WHERE p.oid='{FUNCTION}'::regprocedure;"
        )
        == "openetrm_security_owner|t|{search_path=pg_catalog,TimeZone=UTC}|"
        "openetrm_risk_worker=X/openetrm_security_owner,"
        "openetrm_runtime=X/openetrm_security_owner,"
        "openetrm_security_owner=X/openetrm_security_owner",
        query(
            f"SELECT p.proconfig,p.proacl FROM pg_proc p WHERE p.oid='{FUNCTION}'::regprocedure;"
        ),
    )
    print("All ISO virtual evidence read checks passed.", flush=True)


if __name__ == "__main__":
    main(run_checks)
