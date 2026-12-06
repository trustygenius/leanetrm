"""Preserved permissions and reproducible dumps across synthetic role identities."""

from __future__ import annotations

import argparse
import json
import os
import subprocess
from collections.abc import Callable
from pathlib import Path

from check_reference_editing import main as owned_database
from check_trade_ledger import LEDGER
from deploy_release import schema_fingerprint

Query = Callable[[str], str]
ROOT = Path(__file__).resolve().parents[1]
MIGRATION = "0493_deterministic_relation_grants.sql"
RELATIONS = ["market_data.fx_curves", *("trading." + name for name in LEDGER)]

# Include every application relation, so an unrelated privilege or column grant
# change fails as well. ACL entry order is intentionally absent from semantics.
SEMANTICS = """
SELECT jsonb_agg(jsonb_build_object(
 'schema', n.nspname, 'name', c.relname, 'owner', pg_get_userbyid(c.relowner),
 'kind', c.relkind, 'rls', c.relrowsecurity, 'forceRls', c.relforcerowsecurity,
 'options', c.reloptions,
 'acl', (SELECT jsonb_agg(jsonb_build_array(a.grantor,a.grantee,a.privilege_type,a.is_grantable)
  ORDER BY a.grantor,a.grantee,a.privilege_type,a.is_grantable) FROM aclexplode(c.relacl) a),
 'columns', (SELECT jsonb_agg(jsonb_build_array(a.attnum,a.attacl) ORDER BY a.attnum)
  FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped))
 ORDER BY n.nspname,c.relname)::text
FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
WHERE n.nspname NOT IN('pg_catalog','information_schema') AND n.nspname !~ '^pg_';
"""


def last_risk_grant(query: Query, relation: str) -> None:
    """Plant an equivalent ACL order that sorts after runtime's grant."""
    query(
        f"REVOKE SELECT ON {relation} FROM openetrm_risk_worker;"
        f"GRANT SELECT ON {relation} TO openetrm_risk_worker;"
    )


def grantees(query: Query, relation: str) -> list[str]:
    """Read backend ACL entry order without depending on privilege bit order."""
    return json.loads(
        query(f"""
SELECT coalesce(jsonb_agg(pg_get_userbyid(a.grantee) ORDER BY e.ordinal),'[]')::text
FROM pg_class c CROSS JOIN LATERAL unnest(c.relacl) WITH ORDINALITY e(acl,ordinal)
CROSS JOIN LATERAL (SELECT DISTINCT grantee FROM aclexplode(ARRAY[e.acl])) a
WHERE c.oid='{relation}'::regclass AND a.grantee<>c.relowner;
""")
    )


def dump(query: Query, pg_bin: Path) -> bytes:
    """Dump only the fresh cluster owned by the shared native-check harness."""
    directory = Path(query("SHOW data_directory;")).parent
    assert (
        directory.name.startswith("oetrm-ref-")
        and directory.parent == Path("/tmp").resolve()
    )
    environment = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
    return subprocess.run(
        [
            str(pg_bin / "pg_dump"),
            "-h",
            query("SHOW unix_socket_directories;"),
            "-p",
            query("SHOW port;"),
            "-U",
            query("SELECT session_user;"),
            "-d",
            query("SELECT current_database();"),
            "--schema-only",
        ],
        cwd=ROOT,
        env=environment,
        check=True,
        capture_output=True,
        timeout=60,
    ).stdout


def qualification(pg_bin: Path, seed: int) -> str:
    """Check a complete upgrade and refusal using one owned database."""
    retained: dict[str, str] = {}

    def before(query: Query, migration: Path) -> None:
        if migration.name.startswith("0001_"):
            query(
                "\n".join(
                    f"CREATE ROLE synthetic_oid_{i}; DROP ROLE synthetic_oid_{i};"
                    for i in range(seed)
                )
            )
        if migration.name.startswith("0492_"):
            for relation in RELATIONS:
                last_risk_grant(query, relation)
        if migration.name == MIGRATION:
            retained["permissions"] = query(SEMANTICS)

    def after(query: Query, _manifest: dict) -> None:
        for relation in RELATIONS:
            actual = grantees(query, relation)
            assert actual == sorted(actual), (relation, actual)
        assert query(SEMANTICS) == retained["permissions"], (
            "Relation or column permissions changed"
        )
        first = schema_fingerprint(dump(query, pg_bin))
        migration = (ROOT / "db/migrations" / MIGRATION).read_text()
        query(migration)
        assert query(SEMANTICS) == retained["permissions"]
        assert schema_fingerprint(dump(query, pg_bin)) == first, (
            "A repeated normalization changed the schema"
        )
        retained["fingerprint"] = first
        print(
            f"PASS relation grants: seed {seed}, preserved owners/permissions/columns and idempotent dump",
            flush=True,
        )

        # A refusal must roll back even a preceding relation's ordering repair.
        # Unsupported shapes are planted only in this disposable database.
        for setup, cleanup in (
            (
                "GRANT SELECT ON trading.trades TO openetrm_risk_worker WITH GRANT OPTION;",
                "REVOKE GRANT OPTION FOR SELECT ON trading.trades FROM openetrm_risk_worker;",
            ),
            (
                "GRANT SELECT ON trading.trades TO PUBLIC;",
                "REVOKE ALL ON trading.trades FROM PUBLIC;",
            ),
            (
                "GRANT SELECT(id) ON trading.trades TO openetrm_risk_worker;",
                "SELECT 1;",
            ),
        ):
            last_risk_grant(query, "market_data.fx_curves")
            query(setup)
            prior = query(SEMANTICS)
            prior_dump = schema_fingerprint(dump(query, pg_bin))
            try:
                query(migration)
            except RuntimeError as error:
                assert "relation_grant_order_unsupported" in str(error), str(error)
            else:
                raise AssertionError("Unsupported grant shape was accepted")
            assert query(SEMANTICS) == prior
            assert schema_fingerprint(dump(query, pg_bin)) == prior_dump
            query(cleanup)
        print(
            "PASS relation grants: non-owner grant options, PUBLIC and column ACLs refuse atomically",
            flush=True,
        )

    owned_database(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _: ("", "", "", {}),
        arguments=["--pg-bin", str(pg_bin)],
    )
    return retained["fingerprint"]


def main() -> None:
    """Require exact complete-schema parity across different role identities."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    args = parser.parse_args()
    pg_bin = args.pg_bin.resolve()
    fingerprints = [qualification(pg_bin, seed) for seed in (0, 97)]
    assert fingerprints[0] == fingerprints[1], (
        "Catalog role identities changed the schema dump"
    )
    print(
        "PASS relation grants: identical complete schema fingerprints across role identities",
        flush=True,
    )


if __name__ == "__main__":
    main()
