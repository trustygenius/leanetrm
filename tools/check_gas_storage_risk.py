"""Exercise D602 exclusions through the actual portfolio adapter in the storage fixture."""

import json
import subprocess
from collections.abc import Callable
from pathlib import Path
from uuid import uuid4

from check_booked_side_programs import capture_context, runtime_query
from preview_fixture import (
    catalogue_fixture,
    futures_brokers_sql,
    identity,
    trade_booking,
)
from storage_facility_fixture import literal


def run_managed(
    query: Callable[[str], str], manifest: dict, dotnet: str, inputs: dict
) -> None:
    """Pass exact synthetic inputs to the managed checks for this disposable cluster."""
    directory = Path(query("SHOW unix_socket_directories;")).resolve()
    assert (
        directory.name.startswith("oetrm-ref-")
        and directory.parent == Path("/tmp").resolve()
    )
    checks = Path.cwd() / "tests/OpenEtrm.Api.Checks"
    dll = checks / "bin/Debug/net10.0/OpenEtrm.Api.Checks.dll"
    packet = directory / "storage-integration.json"
    packet.write_text(
        json.dumps({"host": str(directory), "manifest": manifest, **inputs})
    )
    packet.chmod(0o600)
    subprocess.run(
        [dotnet, str(dll), "--gas-storage-integration", str(packet)],
        check=True,
        timeout=180,
    )


def check_storage_title(
    query: Callable[[str], str],
    manifest: dict,
    command: dict,
    context: str,
    dotnet: str,
) -> None:
    """Apply a transfer whose certified operating day precedes its UTC day."""
    run_managed(query, manifest, dotnet, {"contextId": context, "title": command})


def check_storage_risk(
    query: Callable[[str], str], manifest: dict, first: dict, precise: dict, dotnet: str
) -> None:
    """Call after the completed statement exists, inside the storage fixture's owned cluster."""
    catalog = manifest["catalogId"]
    query(catalogue_fixture(manifest, "https://preview.invalid"))

    def call(sql: str, profile: str = "trader") -> str:
        return runtime_query(query, manifest, sql, profile=profile)

    def context() -> str:
        return capture_context(query, manifest, "2021-02-04")

    at = "2021-02-04T16:00:00Z"
    book = "d1000000-0000-0000-0000-000000000001"
    contract = identity("5", 11)  # March future, still trading in February
    mark = str(uuid4())
    query(
        f"INSERT INTO market_data.observations SELECT catalog_id,'{mark}',definition_revision_id,series_id,"
        "reference_catalog_id,reference_revision_id,source_code,'storage_risk_mark','1',role,'final',"
        f"'{at}',clock_timestamp(),3.50,NULL FROM market_data.observations "
        f"WHERE (catalog_id,id)=('{catalog}','{identity('7', 201)}');"
    )
    parties = trade_booking()
    future = json.loads(
        call(
            f"SELECT security.book_futures_with_brokers('{catalog}','{uuid4()}','{book}',"
            f"'{manifest['revisionId']}','future','{contract}','2021-02-04T15:00:00Z',NULL,2,3,"
            f"'contract_lot_execution_pnl_v2',NULL,NULL,NULL,{literal(parties)},'{futures_brokers_sql(parties)}'::jsonb)::text;"
        )
    )
    policy = {
        "id": str(uuid4()),
        "definitionRevisionId": manifest["revisionId"],
        "contractId": contract,
        "settlementCurve": "future",
        "referenceCatalogId": manifest["referenceCatalogId"],
        "referenceRevisionId": manifest["referenceRevisionId"],
        "currency": "usd",
        "fromAt": "2020-01-01T00:00:00Z",
        "untilAt": "2021-03-01T00:00:00Z",
        "opening": "include_opening_instant",
        "increment": "0.01",
        "tie": "to_even",
        "stage": "payment_total",
        "roundingScope": "held_binding_difference_payment_total_v1",
        "implementation": "dated_futures_margin_policy_v1",
        "occurrences": [
            {
                "id": str(uuid4()),
                "at": "2021-02-28T15:30:00Z",
                "dueAt": "2021-03-01T12:00:00Z",
                "phase": "final",
            }
        ],
    }
    save = {
        "operationId": str(uuid4()),
        "expectedRevision": 0,
        "contextId": context(),
        "asOf": at,
        "policy": policy,
    }
    call(
        f"SELECT settlement_data.save_futures_margin_policy('{catalog}',{literal(save)});",
        "editor",
    )
    adoption = {
        "operationId": str(uuid4()),
        "tradeId": future["tradeId"],
        "bindingId": future["bindingId"],
        "expectedRevision": 1,
        "policyId": policy["id"],
        "policyRevision": 1,
        "contextId": context(),
        "asOf": at,
        "adoption": "native_execution_inception_v1",
    }
    call(
        f"SELECT settlement_data.adopt_futures_margin('{catalog}',{literal(adoption)});"
    )
    storage = []
    for receipt, reason in (
        (first, "gas_storage_matured"),
        (precise, "gas_storage_actuals_missing"),
    ):
        trade = receipt["tradeId"]
        ref = int(
            query(
                f"SELECT reference_number FROM trading.trade_references WHERE (catalog_id,trade_id)=('{catalog}','{trade}');"
            )
        )
        storage.append(
            {
                "tradeId": trade,
                "instrumentId": receipt["instrumentId"],
                "tradeReference": f"TR-{ref:06d}",
                "reason": reason,
            }
        )
    run_managed(
        query,
        manifest,
        dotnet,
        {
            "contextId": context(),
            "at": at,
            "contractId": contract,
            "markId": mark,
            "bookId": book,
            "futureTrade": future["tradeId"],
            "futureBinding": future["bindingId"],
            "storage": storage,
        },
    )
