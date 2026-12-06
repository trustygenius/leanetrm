"""Qualify migration 0503 over populated saved risk definitions and risk jobs on stock PostgreSQL."""

import hashlib
import json
from collections.abc import Callable, Mapping
from pathlib import Path
from uuid import uuid4

from check_reference_editing import main

MIGRATION = (
    Path(__file__).resolve().parents[1]
    / "db/migrations/0503_risk_definition_volatility_dynamics.sql"
)
TABLES = (
    "run_definition_versions",
    "run_definition_books",
    "run_definition_sizes",
    "run_definition_requests",
)


def run_checks(query: Callable[[str], str], manifest: Mapping[str, str]) -> None:
    """Records definitions as the earlier release saved them, then upgrades beside unfinished and finished jobs."""
    catalog, reference, revision, tenant, workspace = (
        manifest[key]
        for key in (
            "catalogId",
            "referenceCatalogId",
            "referenceRevisionId",
            "tenantId",
            "workspaceId",
        )
    )

    def call(sql: str) -> str:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'https://preview.invalid','risk','human_interactive','{tenant}','{workspace}',NULL,"
            "'preview_runtime',60);"
        )
        return query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{token}');{sql};COMMIT;"
        )

    def refused(action: Callable[[], object], text: str) -> None:
        try:
            action()
        except RuntimeError as error:
            assert text in str(error), str(error)
        else:
            raise AssertionError(f"Expected a refusal naming {text}")

    def snapshot(table: str, remove: str | None = None) -> str:
        row = "to_jsonb(r)" + (f"-'{remove}'" if remove else "")
        return query(
            f"SELECT coalesce(jsonb_agg(v ORDER BY v::text),'[]')::text FROM(SELECT {row} v FROM risk.{table} r)s;"
        )

    # Two synthetic books for the definition to name. Foreign keys are not enforced in replica mode, so the books need
    # no portfolio or publication.
    books = sorted(str(uuid4()) for _ in range(2))
    query(
        "SET session_replication_role=replica;"
        + "".join(
            f"INSERT INTO trading.books VALUES('{catalog}','{book}',gen_random_uuid(),"
            f"'Synthetic definition book {n}',1,'2020-01-01T00:00:00Z');"
            for n, book in enumerate(books, 1)
        )
        + "RESET session_replication_role;"
    )
    currency = query(
        "SELECT min(code) FROM ref_data.currencies "
        f"WHERE(catalog_id,revision_id)=('{reference}','{revision}');"
    )
    quantities = query(
        "SELECT string_agg(code,',' ORDER BY code) FROM(SELECT code FROM ref_data.quantity_specifications "
        f"WHERE(catalog_id,revision_id)=('{reference}','{revision}') ORDER BY code LIMIT 2)q;"
    ).split(",")
    assert currency and len(quantities) == 2

    # A save as the earlier release recorded it: its statements, the digest of its request and its first outcome,
    # which the upgrade keeps byte for byte.
    definition, request = str(uuid4()), str(uuid4())
    statements = [
        (
            "INSERT INTO risk.run_definitions(catalog_id,id,tenant_id,workspace_id,owner_id) "
            f"SELECT '{catalog}','{definition}',tenant_id,workspace_id,principal_id "
            "FROM risk.definition_identity()"
        )
    ]
    for version, preset, held, units in (
        (1, "held_contracts", books[:1], quantities[:1]),
        (2, "held_curves", books[:2], quantities),
    ):
        statements += [
            (
                f"INSERT INTO risk.run_definition_versions VALUES('{catalog}','{definition}',{version},"
                f"'Synthetic held shift {version}','{preset}',clock_timestamp())"
            ),
            (
                f"INSERT INTO risk.run_definition_books SELECT '{catalog}','{definition}',{version},"
                f"unnest('{{{','.join(held)}}}'::uuid[])"
            ),
            *(
                f"INSERT INTO risk.run_definition_sizes VALUES('{catalog}','{definition}',{version},"
                f"'{reference}','{revision}','{currency}','{quantity}','1'::numeric,'0.25'::numeric)"
                for quantity in units
            ),
        ]
    digest = hashlib.sha256(f"synthetic save {request}".encode()).hexdigest()
    outcome = json.dumps({"definitionId": definition, "version": 1})
    statements.append(
        "INSERT INTO risk.run_definition_requests(tenant_id,workspace_id,principal_id,request_id,body_hash,response) "
        f"SELECT tenant_id,workspace_id,principal_id,'{request}','\\x{digest}','{outcome}'::jsonb "
        "FROM risk.definition_identity()"
    )
    call(";".join(statements))

    # An unfinished and a finished portfolio risk job, as the earlier release left them. Foreign keys are not enforced
    # in replica mode, so these rows need no recorded context or actor; their context still states the read
    # coordinates it is derived from.
    def job(convention: str, state: str) -> None:
        finished, result = (
            ("clock_timestamp()", "'{}'") if state == "completed" else ("NULL", "NULL")
        )
        body = json.dumps({"convention": convention})
        query(
            "SET session_replication_role=replica;"
            "INSERT INTO risk.jobs(id,catalog_id,request_id,actor_id,tenant_id,workspace_id,context_id,"
            "input_business_on,input_known_at,input_system_id,input_timeline,revision_id,valuation_at,request,frame,"
            "security_generation,created_at,state,attempt,finished_at,result) "
            f"VALUES(gen_random_uuid(),'{catalog}',gen_random_uuid(),gen_random_uuid(),'{tenant}','{workspace}',"
            f"security.workspace_context_id('{catalog}','2020-12-18','2020-12-18T22:00:00Z'),'2020-12-18',"
            f"'2020-12-18T22:00:00Z','synthetic',1,'{manifest['revisionId']}','2020-12-18T22:00:00Z','{body}','{{}}',"
            f"1,clock_timestamp(),'{state}',0,{finished},{result});"
            "RESET session_replication_role;"
        )

    job("portfolio_instrument_repricing_v1", "queued")
    job("portfolio_instrument_repricing_v1", "completed")

    before = {table: snapshot(table) for table in TABLES}
    jobs = snapshot("jobs")
    column = (
        "SELECT coalesce(string_agg(coalesce(column_default,'none')||'|'||is_nullable,','),'absent') "
        "FROM information_schema.columns WHERE(table_schema,table_name,column_name)="
        "('risk','run_definition_versions','volatility_dynamics');"
    )
    assert query(column) == "absent"
    # A queued job stays queued for a worker with the engine that admitted it.
    query(MIGRATION.read_text())
    assert query(column) == "none|NO"
    assert (
        query(
            "SELECT string_agg(volatility_dynamics,',' ORDER BY version) FROM risk.run_definition_versions "
            f"WHERE definition_id='{definition}';"
        )
        == "sticky_strike_v1,sticky_strike_v1"
    )
    assert (
        snapshot("run_definition_versions", "volatility_dynamics")
        == before["run_definition_versions"]
    )
    assert all(snapshot(table) == before[table] for table in TABLES[1:])
    assert snapshot("jobs") == jobs
    print(
        "PASS migration 0503 gives every saved version sticky strike, keeps its other values, books, sizes "
        "and save outcomes, and leaves risk jobs as they were, an unfinished one included",
        flush=True,
    )

    # After the upgrade a version states its choice: the earlier release's statement is refused, and only the
    # two models are stored.
    def save(version: int, dynamics: str) -> None:
        call(
            "INSERT INTO risk.run_definition_versions"
            "(catalog_id,definition_id,version,name,preset,saved_at,volatility_dynamics) "
            f"VALUES('{catalog}','{definition}',{version},'Synthetic held shift {version}','held_curves',"
            f"clock_timestamp(),'{dynamics}')"
        )

    refused(
        lambda: call(
            f"INSERT INTO risk.run_definition_versions VALUES('{catalog}','{definition}',3,"
            "'Synthetic held shift 3','held_curves',clock_timestamp())"
        ),
        'null value in column "volatility_dynamics"',
    )
    refused(lambda: save(3, "sticky_delta_v1"), "violates check constraint")
    save(3, "sticky_moneyness_model_v1")
    refused(
        lambda: query(
            "UPDATE risk.run_definition_versions SET volatility_dynamics='sticky_strike_v1' "
            f"WHERE definition_id='{definition}' AND version=3;"
        ),
        "immutable",
    )
    print(
        "PASS after migration 0503 a saved version names sticky strike or sticky moneyness, "
        "and saved versions stay immutable",
        flush=True,
    )


if __name__ == "__main__":
    main(checks=run_checks, through_migration="0502")
