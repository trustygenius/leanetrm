"""Qualify the workspace ceiling upgrade without altering booking authority or other behavior."""
import json
from collections.abc import Callable

from check_reference_editing import main
from check_fact_anchor_upgrade import run_checks as check_upgrade_guard
from assistant_context import migration_body

OLD = '(SELECT count(*) FROM trading.trades WHERE catalog_id=catalog)>=256'
NEW = '(SELECT count(*) FROM trading.trades WHERE catalog_id=catalog)>=100000'
# 0562 later refuses a PPA on an asset whose location a generation position already holds.
# State that text here in full, so any other change to a booking path still fails.
PPA = 'security.save_ppa_booking(uuid,uuid,jsonb)'
PPA_RETAINED = 'instrument=security.retain_ppa_terms(catalog,terms,publication,executed,operation);'
PPA_GENERATION_GUARD = '''
  IF EXISTS(SELECT 1 FROM trading.ppa_instrument_assets x
   JOIN market_data.generation_assets a ON(a.catalog_id,a.revision_id,a.code)=(x.catalog_id,x.definition_revision_id,x.asset_code)
   JOIN trading.iso_generation_instruments g ON(g.catalog_id,g.reference_catalog_id,g.resource)=(a.catalog_id,a.reference_catalog_id,a.location_code)
   WHERE(x.catalog_id,x.instrument_id)=(catalog,instrument))
  THEN RAISE EXCEPTION 'iso_generation_ppa';END IF;'''
# 0577 later has the booking paths lock their own workspace instead of the whole database.
DATABASE_LOCK = 'pg_advisory_xact_lock(730849102)'
WORKSPACE_LOCK = 'security.lock_workspace(730849102,catalog)'
baseline = {}
audit_tested = False


def inventory(query, predicate):
    return json.loads(query("""SELECT coalesce(jsonb_object_agg(p.oid::regprocedure::text,
      jsonb_build_object('definition',pg_get_functiondef(p.oid),'owner',p.proowner::regrole::text,
        'acl',p.proacl::text,'security',p.prosecdef,'config',p.proconfig,
        'digest',encode(sha256(convert_to(pg_get_functiondef(p.oid)||p.proowner::regrole::text||coalesce(p.proacl::text,''),'UTF8')),'hex'))),'{}')
      FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
      WHERE n.nspname='security' AND p.prokind='f' AND """ + predicate))


def extra_helper(marker):
    return "CREATE FUNCTION security.synthetic_unreviewed_ceiling() RETURNS integer LANGUAGE plpgsql AS $$ BEGIN /* " + marker + " */ RETURN 0; END $$;"


def refused(query, sql, expected):
    try:
        query(sql)
    except RuntimeError as error:
        assert expected in str(error), error
    else:
        raise AssertionError('Ceiling audit accepted unreviewed helper drift')


def before(query, migration):
    global audit_tested
    if migration.name == '0486_workspace_trade_ceiling.sql':
        baseline.update(inventory(query, "strpos(p.prosrc,'" + OLD + "')>0"))
        assert len(baseline) == 7, 'The reviewed predecessor has seven booking paths'
        audit = migration.parent / '0488_workspace_trade_ceiling_audit.sql'
        if audit.exists():
            # The published 0486 also patches an unexpected matching function. The
            # later audit must refuse that outcome instead of certifying it.
            refused(query, 'BEGIN;' + extra_helper(OLD) + migration_body(migration.read_text())
                    + migration_body(audit.read_text()) + 'ROLLBACK;',
                    'workspace_trade_ceiling_audit: unexpected booking path')
    elif migration.name == '0488_workspace_trade_ceiling_audit.sql':
        signatures = tuple(sorted(baseline))
        check_upgrade_guard(query, migration, number='0488', guard='workspace_trade_ceiling_audit',
                            signatures=signatures, preserve_identity=True)
        body = migration_body(migration.read_text())
        for marker in (OLD, NEW):
            refused(query, 'BEGIN;' + extra_helper(marker) + body + 'ROLLBACK;',
                    'workspace_trade_ceiling_audit: unexpected booking path')
        signature = signatures[0]
        refused(query, 'BEGIN; ALTER FUNCTION ' + signature + ' RENAME TO synthetic_missing_ceiling;'
                + body + 'ROLLBACK;', 'workspace_trade_ceiling_audit: unexpected helper')
        audit_tested = True


def checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
    """Compare every installed booking function with its reviewed definition."""
    assert audit_tested, "The post-upgrade ceiling audit must run"
    actual = inventory(query, "strpos(p.prosrc,'" + NEW + "')>0")
    assert set(actual) == set(baseline), (
        "Ceiling upgrade changed the target function inventory"
    )
    for signature, prior in baseline.items():
        assert prior["definition"].count(OLD) == 1
        definition = prior["definition"].replace(OLD, NEW)
        definition = definition.replace(DATABASE_LOCK, WORKSPACE_LOCK)
        if signature == PPA:
            assert definition.count(PPA_RETAINED) == 1
            definition = definition.replace(
                PPA_RETAINED, PPA_RETAINED + PPA_GENERATION_GUARD
            )
        expected = {**prior, "definition": definition}
        expected.pop("digest")
        observed = {k: v for k, v in actual[signature].items() if k != "digest"}
        assert observed == expected, signature
    assert inventory(query, "strpos(p.prosrc,'" + OLD + "')>0") == {}
    print(
        "PASS workspace ceiling changes only the stated bound in every installed booking function, preserving authority and metadata; "
        "they differ further only by the workspace lock (0577) and, on the PPA path, its generation guard (0562)",
        flush=True,
    )


if __name__ == '__main__':
    main(checks=checks, before_migration=before)
