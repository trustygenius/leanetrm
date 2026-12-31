"""Native PostgreSQL 19 check that two tenants sharing one database stay apart.

Applies every migration to a disposable cluster, then places one synthetic row
per table for each of two tenants and acts as each tenant in turn:

- Structure: every table an application role can touch forces row-level security,
  a policy that checks no more than a permission is paired with a restrictive one,
  and a routine that runs as the security owner reaches a check of the caller,
  unless it is reviewed below.
- Rows: a tenant reads, updates, deletes and inserts its own rows only.
- Routines: each routine the runtime role can call as the security owner treats
  the other tenant's identifiers exactly as it treats identifiers that do not
  exist, alone and beside the caller's own catalog.

The rows are filled without constraints, so they are not valid business records.
A routine that refuses its generic arguments before any lookup is covered by the
structure check only; the floors below stop the covered share from collapsing, but
a new routine of that kind is not reported.
The other service roles are covered by structure only.
"""

from __future__ import annotations

import argparse
import re
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path

from check_curves_load_performance import SOURCE, Cluster, check

UNKNOWN = "cccccccc-cccc-4ccc-8ccc-cccccccccccc"
SCHEMAS = "n.nspname !~ '^pg_' AND n.nspname NOT IN('information_schema','probe')"
RUNTIME = "openetrm_runtime"

# Fixed lists shipped with the application; they hold no tenant's data.
SHARED_TABLES = {"lifecycle.action_kinds"}
# Reads the caller's own bound request context, which its text filters on.
OWNER_VIEWS = {"security.operation_read_inputs"}
# The parts of each result that list installation-wide roles, conflicting permissions or vendor mappings.
SHARED_LISTS = {
    "assistant.agent_directory": ("roles",),
    "assistant.provider_directory": ("mappings",),
    "security.administration_directory": ("roles", "conflicts"),
}
# Security-owner routines an application role can call that check no caller scope.
UNSCOPED_ROUTINES = {
    # Require the unguessable token of the turn or call they act on.
    "assistant.call_endpoint",
    "assistant.close_test",
    "assistant.close_turn_call",
    "assistant.complete_agent_issue_report",
    "assistant.end_turn",
    "assistant.end_turn_session",
    "assistant.start_turn",
    # Requires the installation's single worker lock.
    "assistant.start_worker",
    # Transform or validate their arguments, or read a shared list.
    "automation.lifecycle_definition",
    "lifecycle.action_permission",
    "security.swap_schedule_command",
    "security.validate_gas_operations",
    # The authenticator role alone calls these, before a caller is known. Each
    # needs the digest of a secret, signs in, or attests an open transaction.
    "risk.attest_workspace_clock",
    "security.api_token_info",
    "security.attest_crude_parcel_measurement",
    "security.claim_hosted_invitation",
    "security.finish_hosted_login",
    "security.hosted_access_policy",
    "security.hosted_login_lookup",
    "security.hosted_session_info",
    "security.invitation_access_policy",
    "security.revoke_hosted_session",
}
# Differences between another tenant's identifier and an unknown one that carry
# no record: denied against missing for a catalog, and a shared page name.
REVIEWED_DIFFERENCES = {
    "assistant.save_page_prompt",
    "security.read_current_catalogue",
    "security.read_request_catalogue",
}
# Coverage on the current schema is 179 tables read, 101 tables inserted into and
# 682 routines per tenant.
MINIMUM_TABLES = 170
MINIMUM_INSERTS = 95
MINIMUM_ROUTINES = 650

SCOPE = re.compile(
    r"\b(has_permission|market_access|reference_access|trading_access|"
    r"current_write_context|request_contexts|authority_until|"
    r"principal_has_permission|can_view|worker_read)\b"
)
CALL = re.compile(r"\b([a-z_]+\.[a-z0-9_]+)\s*\(")


@dataclass(frozen=True)
class Tenant:
    """One synthetic tenant; its identifiers and text are recognizable anywhere."""

    name: str
    key: str

    @property
    def mark(self) -> str:
        """Text placed in every column that holds free text."""
        return f"zz{self.name}mark"

    @property
    def pattern(self) -> str:
        """Pattern that matches any value belonging to this tenant."""
        return f"{self.key}|{self.mark}"


A = Tenant("a", "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa")
B = Tenant("b", "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb")

TABLES = f"""SELECT c.oid,c.oid::regclass::text name FROM pg_class c
 JOIN pg_namespace n ON n.oid=c.relnamespace
 WHERE c.relkind IN('r','p') AND NOT c.relispartition AND {SCHEMAS}"""
ROLES = """SELECT oid,rolname FROM pg_roles
 WHERE rolname ~ '^openetrm_' AND NOT rolbypassrls"""
CALLABLE = f"""SELECT DISTINCT n.nspname||'.'||p.proname FROM pg_proc p
 JOIN pg_namespace n ON n.oid=p.pronamespace CROSS JOIN ({ROLES}) r
 WHERE p.prosecdef AND p.prokind='f' AND {SCHEMAS}
  AND has_schema_privilege(r.oid,n.oid,'USAGE') AND has_function_privilege(r.oid,p.oid,'EXECUTE');"""
ROUTINES = f"""SELECT p.oid,n.nspname||'.'||p.proname name FROM pg_proc p
 JOIN pg_namespace n ON n.oid=p.pronamespace
 WHERE p.prosecdef AND p.prokind='f' AND {SCHEMAS}
  AND has_schema_privilege('{RUNTIME}',n.oid,'USAGE')
  AND has_function_privilege('{RUNTIME}',p.oid,'EXECUTE')"""

UNPROTECTED = f"""SELECT DISTINCT c.oid::regclass FROM pg_class c
 JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN ({ROLES}) r
 WHERE c.relkind IN('r','p') AND {SCHEMAS} AND NOT(c.relrowsecurity AND c.relforcerowsecurity)
  AND (has_any_column_privilege(r.oid,c.oid,'SELECT,INSERT,UPDATE')
   OR has_table_privilege(r.oid,c.oid,'DELETE,TRUNCATE'));"""
TRUNCATABLE = f"""SELECT DISTINCT t.name FROM ({TABLES}) t CROSS JOIN ({ROLES}) r
 WHERE has_table_privilege(r.oid,t.oid,'TRUNCATE');"""
# A policy names whose row it admits through a routine or a table; a literal, a
# permission or the row's own columns admit every tenant's.
UNRESTRICTED = rf"""WITH p AS(SELECT *,regexp_replace(
   concat_ws(' ',pg_get_expr(polqual,polrelid),pg_get_expr(polwithcheck,polrelid)),
   '(security\.(current_write_context|has_permission|authority_until)|risk\.worker_read)\([^()]*\)','','g')
  ~ '\m({{schemas}})\.[a-z_]+' scoped FROM pg_policy)
 SELECT p.polrelid::regclass||' '||p.polname FROM p CROSS JOIN ({ROLES}) r
 WHERE p.polpermissive AND NOT p.scoped AND (p.polroles='{{{{0}}}}' OR r.oid=ANY(p.polroles))
  AND coalesce(pg_get_expr(p.polqual,p.polrelid),'')<>'false'
  AND NOT EXISTS(SELECT 1 FROM p q WHERE q.polrelid=p.polrelid AND NOT q.polpermissive
   AND q.scoped AND q.polcmd IN('*',p.polcmd)
   AND (q.polroles='{{{{0}}}}' OR r.oid=ANY(q.polroles)));"""
BYPASSING_VIEWS = f"""SELECT DISTINCT c.oid::regclass FROM pg_class c
 JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN ({ROLES}) r
 WHERE c.relkind IN('v','m') AND {SCHEMAS} AND has_any_column_privilege(r.oid,c.oid,'SELECT')
  AND NOT coalesce(c.reloptions @> '{{security_invoker=true}}',false);"""

PREPARE = """CREATE SCHEMA probe; GRANT USAGE ON SCHEMA probe TO PUBLIC;
CREATE TABLE probe.stored(name text,tenant text,row jsonb);
CREATE TABLE probe.rows(name text,op text,own int,other int,error text);
CREATE TABLE probe.routines(oid oid,name text,ids text,outcome text,raw text);
GRANT SELECT ON probe.stored TO PUBLIC;
GRANT SELECT,INSERT ON probe.rows,probe.routines TO PUBLIC;
DO $$DECLARE r record;BEGIN
 FOR r IN SELECT conrelid::regclass name,conname FROM pg_constraint
  WHERE contype IN('c','x') AND conrelid<>0 AND conparentid=0 LOOP
  EXECUTE format('ALTER TABLE %s DROP CONSTRAINT IF EXISTS %I',r.name,r.conname);END LOOP;
 FOR r IN SELECT contypid::regtype name,conname FROM pg_constraint
  WHERE contype='c' AND contypid<>0 LOOP
  EXECUTE format('ALTER DOMAIN %s DROP CONSTRAINT %I',r.name,r.conname);END LOOP;
END$$;"""
COLUMNS = f"""SELECT t.name,a.attname,format_type(a.atttypid,NULL),
 (WITH RECURSIVE d AS(SELECT oid,typname,typbasetype FROM pg_type WHERE oid=a.atttypid
   UNION ALL SELECT b.oid,b.typname,b.typbasetype FROM pg_type b JOIN d ON b.oid=d.typbasetype)
  SELECT typname FROM d WHERE typbasetype=0)
 FROM ({TABLES}) t JOIN pg_attribute a ON a.attrelid=t.oid
 WHERE a.attnum>0 AND NOT a.attisdropped AND a.attgenerated='' ORDER BY t.oid,a.attnum;"""
CHECKS = """SELECT conrelid::regclass,replace(pg_get_constraintdef(oid),E'\\n',' ')
 FROM pg_constraint WHERE contype='c' AND conrelid<>0;"""
# Control tables that are not tenant records. The readers of trade versions are functions
# the database calls, so an invented one would stop every routine that uses them.
UNFILLED = {
    "security.epoch",
    "security.permissions",
    "security.request_contexts",
    "security.role_permissions",
    "security.trade_version_readers",
}
# The value that makes a record current, where a column admits a fixed list.
CURRENT = (
    "sealed",
    "human",
    "human_interactive",
    "final",
    "published",
    "committed",
    "completed",
    "succeeded",
    "active",
    "current",
    "approved",
    "owner",
    "open",
    "enabled",
    "applied",
)
FIXED = {
    "jsonb": '\'{{"mark":"{mark}"}}\'',
    "json": '\'{{"mark":"{mark}"}}\'',
    "bytea": "convert_to(rpad('{mark}',32,'x'),'UTF8')",
    "uuid": "'{key}'",
    "timestamp": "'2026-01-01'",
    "tstzrange": "tstzrange('2020-01-01','infinity')",
    "daterange": "daterange('2020-01-01','2031-01-01')",
    "tstzmultirange": "tstzmultirange(tstzrange('2020-01-01','infinity'))",
    "datemultirange": "datemultirange(daterange('2020-01-01','2031-01-01'))",
    "interval": "'1 hour'",
    "time": "'00:00'",
    "xid8": "'1'::xid8",
    **dict.fromkeys(
        ("int2", "int4", "int8", "numeric", "float4", "float8", "oid"), "1"
    ),
}
ENDS = re.compile(r"(_to|until|expires|expiry|_end|superseded|before)(_at)?$")
WITHDRAWN = re.compile(
    r"revoked|retired|deleted|disabled|cancelled|withdrawn|archived|suspended"
)


def admitted(column: str, constraints: list[str]) -> str | None:
    """Return the value a fixed-list column admits that marks a record current."""
    listed = re.compile(
        rf"\b{re.escape(column)}\b\"?\)?(?:::text)?\)? = (?:ANY \(\(?ARRAY\[(.*?)\]|('[^']*')::text)"
    )
    for constraint in constraints:
        if match := listed.search(constraint):
            values = re.findall(r"'([^']*)'", match[1] or match[2])
            if values:
                return next((value for value in CURRENT if value in values), values[0])
    return None


def value(
    tenant: Tenant, column: str, kind: str, base: str, constraints: list[str]
) -> str:
    """Return a SQL literal for one column of a tenant's synthetic row."""
    if kind.endswith("[]"):
        return f"ARRAY[{value(tenant, column, kind[:-2], kind[:-2], [])}]::{kind}"
    ended = bool(WITHDRAWN.search(column))
    if base == "bool":
        return "false" if ended else "true"
    if base in ("timestamptz", "date"):
        if ended:
            return "NULL"
        return "'9999-12-31'" if ENDS.search(column) else "'2026-01-01'"
    if base in ("text", "varchar", "bpchar", "name"):
        return f"'{admitted(column, constraints) or tenant.mark}'"
    return FIXED.get(base, "NULL").format(mark=tenant.mark, key=tenant.key)


def fill(cluster: Cluster) -> None:
    """Place one row per table for each tenant, and give each every permission."""
    constraints = defaultdict(list)
    for line in cluster.query(CHECKS).splitlines():
        name, text = line.split("|", 1)
        constraints[name].append(text)
    columns = defaultdict(list)
    for line in cluster.query(COLUMNS).splitlines():
        name, *column = line.split("|")
        if name not in UNFILLED:
            columns[name].append(column)
    cluster.query(PREPARE)
    script = ["SET session_replication_role=replica;"]
    for name, described in columns.items():
        names = ",".join(f'"{column}"' for column, _, _ in described)
        for tenant in (A, B):
            values = ",".join(
                value(tenant, *column, constraints[name]) for column in described
            )
            # Tables that hold a single row or refuse the generic values stay empty.
            script.append(
                f"DO $x$BEGIN INSERT INTO {name}({names}) OVERRIDING SYSTEM VALUE VALUES({values});"
                "EXCEPTION WHEN OTHERS THEN NULL;END$x$;"
            )
    issuer = "https://identity.invalid"
    script.append(
        # An installation operator manages every tenant's jobs, so neither is one.
        "DELETE FROM automation.installation_operators;DELETE FROM security.identity_bindings;"
        "INSERT INTO security.role_permissions SELECT r.id,p.code FROM security.roles r "
        f"CROSS JOIN security.permissions p WHERE r.id IN('{A.key}','{B.key}');"
    )
    for tenant in (A, B):
        script.append(
            "INSERT INTO security.identity_bindings(issuer,subject,principal_id,login_kind) "
            f"VALUES('{issuer}','{tenant.name}','{tenant.key}','human_interactive');"
        )
        script.append(
            f"DO $$DECLARE r record;BEGIN FOR r IN {TABLES} LOOP EXECUTE format("
            f"'INSERT INTO probe.stored SELECT %L,%L,to_jsonb(x) FROM %s x WHERE x::text ~ %L',"
            f"r.name,'{tenant.name}',r.name,'{tenant.pattern}');END LOOP;END$$;"
        )
    cluster.query("\n".join(script))


def structure(cluster: Cluster) -> None:
    """Check the grants, policies, views and routines of the complete schema."""

    def names(sql: str) -> set[str]:
        return set(cluster.query(sql).splitlines())

    check(
        "reachable tables force row-level security",
        names(UNPROTECTED) == SHARED_TABLES,
        names(UNPROTECTED),
    )
    check(
        "no application role can truncate a table",
        not names(TRUNCATABLE),
        names(TRUNCATABLE),
    )
    schemas = names(f"SELECT n.nspname FROM pg_namespace n WHERE {SCHEMAS};")
    unrestricted = names(UNRESTRICTED.format(schemas="|".join(sorted(schemas))))
    check("policies check more than a permission", not unrestricted, unrestricted)
    check(
        "readable views apply the caller's policies",
        names(BYPASSING_VIEWS) == OWNER_VIEWS,
        names(BYPASSING_VIEWS),
    )
    bodies = defaultdict(str)
    for entry in cluster.query(
        "SELECT n.nspname||'.'||p.proname||'|'||coalesce(p.prosrc,'')||coalesce(pg_get_function_sqlbody(p.oid),'')||chr(30) "
        f"FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE {SCHEMAS};"
    ).split("\x1e"):
        name, _, body = entry.strip().partition("|")
        bodies[name] += re.sub(r"--[^\n]*", "", body)
    scoped = {name for name, body in bodies.items() if SCOPE.search(body)}
    calls = {name: set(CALL.findall(body)) for name, body in bodies.items()}
    while found := {name for name in calls.keys() - scoped if calls[name] & scoped}:
        scoped |= found
    unscoped = names(CALLABLE) - scoped
    check(
        "security-owner routines check the caller",
        unscoped == UNSCOPED_ROUTINES,
        unscoped ^ UNSCOPED_ROUTINES,
    )


def as_tenant(cluster: Cluster, database: str, tenant: Tenant, body: str) -> None:
    """Run a block as the runtime role inside the tenant's bound request."""
    token = cluster.query(
        f"\\c {database}\nSET SESSION AUTHORIZATION openetrm_authenticator;"
        f"SELECT security.issue_context('https://identity.invalid','{tenant.name}',"
        f"'human_interactive','{tenant.key}','{tenant.key}',NULL,'{RUNTIME}',300);"
    )
    cluster.query(
        f"\\c {database}\nSET SESSION AUTHORIZATION {RUNTIME};BEGIN;"
        f"SELECT security.use_context('{token}');\n{body}\nCOMMIT;",
        timeout=240,
    )


def call_routines(
    cluster: Cluster, database: str, tenant: Tenant, other: Tenant
) -> None:
    """Call every routine with own, the other tenant's and unknown identifiers.

    The beside calls keep the caller's own catalog or first identifier, so a
    routine that checks only that one still meets the other tenant's identifier.
    """
    unknown = Tenant("c", UNKNOWN)
    probes = ",".join(
        f"('{ids}','{given.key}','{given.mark}','{first.key}')"
        for ids, given, first in (
            ("own", tenant, tenant),
            ("other", other, other),
            ("unknown", unknown, unknown),
            ("other beside own", other, tenant),
            ("unknown beside own", unknown, tenant),
        )
    )
    as_tenant(
        cluster,
        database,
        tenant,
        f"""DO $x$DECLARE r record;given record;arguments text;result text;failure text;before jsonb;wrote text;
BEGIN
 FOR r IN {ROUTINES} AND p.proname<>'use_context' ORDER BY 2,1 LOOP
  FOR given IN SELECT * FROM (VALUES{probes}) v(ids,key,mark,first) LOOP
   SELECT string_agg(format(CASE WHEN t.typcategory='A' THEN 'ARRAY[%s]::%s' ELSE '%s::%s' END,
     CASE WHEN b.kind='uuid' THEN quote_literal(CASE a.position WHEN f.first THEN given.first ELSE given.key END)
      WHEN b.kind='text' AND f.proargnames[a.position] ~ 'permission' THEN '''ReadTrades'''
      WHEN b.kind='text' THEN quote_literal(given.mark)
      WHEN b.kind IN('timestamptz','date') THEN '''2026-06-01''' WHEN b.kind='bool' THEN 'true'
      WHEN b.kind IN('int2','int4','int8','numeric','float8') THEN '1' WHEN b.kind='interval' THEN '''1 hour'''
      WHEN b.kind='jsonb' THEN quote_literal((SELECT jsonb_object_agg(m[1],CASE m[1] WHEN 'catalogId' THEN given.first ELSE given.key END)
       FROM regexp_matches(f.prosrc||'''catalogId'' ''id'' ''requestId''','''([a-z][A-Za-z]*Id|id)''','g') m))
      WHEN b.kind='bytea' THEN format('convert_to(rpad(%L,32,''x''),''UTF8'')',given.mark) ELSE 'NULL' END,
     format_type(a.type,NULL)),',' ORDER BY a.position) INTO arguments
    FROM (SELECT x.*,(SELECT min(o) FROM unnest(x.proargtypes::oid[]) WITH ORDINALITY u(type,o) WHERE type='uuid'::regtype) first
     FROM pg_proc x WHERE x.oid=r.oid) f CROSS JOIN LATERAL unnest(f.proargtypes::oid[]) WITH ORDINALITY a(type,position)
    JOIN pg_type t ON t.oid=a.type JOIN pg_type e ON e.oid=CASE WHEN t.typcategory='A' THEN t.typelem ELSE t.oid END
    CROSS JOIN LATERAL (SELECT coalesce((SELECT typname FROM pg_type WHERE oid=e.typbasetype),e.typname)::text kind) b;
   result=NULL;failure=NULL;
   SELECT jsonb_object_agg(relid::text,n_tup_ins+n_tup_upd+n_tup_del) INTO before FROM pg_stat_xact_user_tables;
   BEGIN
    EXECUTE format('SELECT string_agg(x::text,'';'') FROM %s(%s) x',r.oid::regproc,arguments) INTO result;
    RAISE EXCEPTION USING ERRCODE='ZZ001';
   EXCEPTION WHEN SQLSTATE 'ZZ001' THEN NULL;WHEN OTHERS THEN failure=SQLSTATE||' '||SQLERRM;END;
   SELECT string_agg(relid::regclass::text,',' ORDER BY relid) INTO wrote FROM pg_stat_xact_user_tables
    WHERE schemaname<>'probe' AND n_tup_ins+n_tup_upd+n_tup_del>coalesce((before->>relid::text)::bigint,0);
   INSERT INTO probe.routines VALUES(r.oid,r.name,given.ids,replace(replace(
     concat_ws('|',result,failure,wrote),given.key,'@'),given.mark,'@'),result);
  END LOOP;
 END LOOP;
END$x$;""",
    )


def use_rows(cluster: Cluster, database: str, tenant: Tenant, other: Tenant) -> None:
    """Read, update, delete and insert in every table; policies alone decide.

    Triggers are off, foreign keys included, so a refusal comes from a policy.
    """
    cluster.query(
        f"\\c {database}\nDO $$DECLARE r record;BEGIN FOR r IN {TABLES} LOOP "
        "EXECUTE format('ALTER TABLE %s DISABLE TRIGGER ALL',r.name);END LOOP;END$$;"
    )
    mine, theirs = f"''{tenant.pattern}''", f"''{other.pattern}''"
    counted = f"SELECT count(*) FILTER(WHERE v ~ {mine}),count(*) FILTER(WHERE v ~ {theirs}) FROM"

    def granted(privilege: str) -> str:
        return (
            "(SELECT string_agg(quote_ident(attname),',' ORDER BY attnum) FROM pg_attribute "
            "WHERE attrelid=r.oid AND attnum>0 AND NOT attisdropped AND attgenerated='' "
            f"AND has_column_privilege(r.oid,attnum,'{privilege}'))"
        )

    as_tenant(
        cluster,
        database,
        tenant,
        f"""DO $x$DECLARE r record;s record;own int;other int;listed text;
BEGIN
 FOR r IN {TABLES} AND has_schema_privilege(n.oid,'USAGE') LOOP
  listed={granted("SELECT")};
  IF listed IS NOT NULL THEN
   EXECUTE format('{counted} (SELECT x::text v FROM (SELECT %s FROM %s) x) y',listed,r.name) INTO own,other;
   INSERT INTO probe.rows VALUES(r.name,'read',own,other);
  END IF;
  listed=split_part({granted("UPDATE")},',',1);
  IF listed IS NOT NULL THEN BEGIN
   EXECUTE format('WITH y AS(UPDATE %s x SET %s=%s RETURNING x::text v) {counted} y',r.name,listed,listed) INTO own,other;
   INSERT INTO probe.rows VALUES(r.name,'update',own,other);
  EXCEPTION WHEN OTHERS THEN INSERT INTO probe.rows VALUES(r.name,'update',NULL,NULL,SQLSTATE);END;
  -- Reading no column leaves the update policy alone to decide.
  FOR s IN SELECT * FROM probe.stored WHERE stored.name=r.name AND stored.tenant='{tenant.name}' LOOP BEGIN
   EXECUTE format('WITH y AS(UPDATE %s SET %s=(jsonb_populate_record(NULL::%s,$1)).%s RETURNING 1) SELECT count(*) FROM y',
    r.name,listed,r.name,listed) INTO own USING s.row;
   RAISE EXCEPTION USING ERRCODE='ZZ001',MESSAGE=own;
  EXCEPTION WHEN SQLSTATE 'ZZ001' THEN INSERT INTO probe.rows VALUES(r.name,'blind update',SQLERRM::int);
   WHEN OTHERS THEN INSERT INTO probe.rows VALUES(r.name,'blind update',NULL,NULL,SQLSTATE);END;END LOOP;END IF;
  IF has_table_privilege(r.oid,'DELETE') THEN BEGIN
   EXECUTE format('WITH y AS(DELETE FROM %s x RETURNING x::text v) {counted} y',r.name) INTO own,other;
   RAISE EXCEPTION USING ERRCODE='ZZ001',MESSAGE=own||','||other;
  EXCEPTION WHEN SQLSTATE 'ZZ001' THEN
    INSERT INTO probe.rows VALUES(r.name,'delete',split_part(SQLERRM,',',1)::int,split_part(SQLERRM,',',2)::int);
   WHEN OTHERS THEN INSERT INTO probe.rows VALUES(r.name,'delete',NULL,NULL,SQLSTATE);END;
  BEGIN
   EXECUTE format('WITH y AS(DELETE FROM %s RETURNING 1) SELECT count(*) FROM y',r.name) INTO own;
   RAISE EXCEPTION USING ERRCODE='ZZ001',MESSAGE=own;
  EXCEPTION WHEN SQLSTATE 'ZZ001' THEN INSERT INTO probe.rows VALUES(r.name,'blind delete',SQLERRM::int);
   WHEN OTHERS THEN INSERT INTO probe.rows VALUES(r.name,'blind delete',NULL,NULL,SQLSTATE);END;END IF;
  listed={granted("INSERT")};
  IF listed IS NOT NULL THEN FOR s IN SELECT * FROM probe.stored WHERE stored.name=r.name LOOP BEGIN
   EXECUTE format('INSERT INTO %s(%s) OVERRIDING SYSTEM VALUE SELECT %s FROM jsonb_populate_record(NULL::%s,$1)',
    r.name,listed,listed,r.name) USING s.row;
   RAISE EXCEPTION USING ERRCODE='ZZ001';
  EXCEPTION WHEN OTHERS THEN
   INSERT INTO probe.rows VALUES(r.name,CASE s.tenant WHEN '{tenant.name}' THEN 'insert own' ELSE 'insert other' END,NULL,NULL,SQLSTATE);
  END;END LOOP;END IF;
 END LOOP;
END$x$;""",
    )


def report(cluster: Cluster, database: str, tenant: Tenant, other: Tenant) -> None:
    """Check the recorded outcomes of one tenant."""

    def names(sql: str) -> set[str]:
        return set(cluster.query(f"\\c {database}\n{sql}").splitlines())

    label = f"tenant {tenant.name}: "
    seen = names("SELECT name FROM probe.rows WHERE op='read' AND other>0;")
    check(label + "reads no other tenant's row", seen == SHARED_TABLES, seen)
    changed = names(
        "SELECT op||' '||name||coalesce(' '||error,'') FROM probe.rows "
        "WHERE op IN('update','delete') AND (error IS NOT NULL OR other>0);"
    )
    check(label + "changes no other tenant's row", not changed, changed)
    blind = names(
        "SELECT op||' '||name||coalesce(' '||error,'') FROM probe.rows r WHERE op LIKE 'blind %' AND (error IS NOT NULL OR own>"
        f"(SELECT count(*) FROM probe.stored s WHERE s.name=r.name AND tenant='{tenant.name}'));"
    )
    check(label + "changes no row it cannot read", not blind, blind)
    # A policy refuses the row before any unique key is compared.
    added = names(
        "SELECT name||' '||error FROM probe.rows WHERE op='insert other' AND error<>'42501';"
    )
    check(label + "adds no row for another tenant", not added, added)
    tables = int(
        cluster.query(
            f"\\c {database}\nSELECT count(*) FROM probe.rows WHERE op='read' AND own>0;"
        )
    )
    check(label + f"sees its own row in {tables} tables", tables >= MINIMUM_TABLES)
    inserts = int(
        cluster.query(
            f"\\c {database}\nSELECT count(*) FROM probe.rows WHERE op='insert own' AND error<>'42501';"
        )
    )
    check(
        label + f"may add its own row in {inserts} tables", inserts >= MINIMUM_INSERTS
    )
    shared = " ".join(
        f"WHEN '{name}' THEN (raw::jsonb-ARRAY{list(parts)})::text"
        for name, parts in SHARED_LISTS.items()
    )
    returned = names(
        "SELECT DISTINCT name FROM probe.routines WHERE ids IN('own','unknown') "
        f"AND CASE name {shared} ELSE raw END ~ '{other.pattern}';"
    )
    check(
        label + "receives no other tenant's record from a routine",
        not returned,
        returned,
    )
    volatile = "regexp_replace(outcome,'[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|\\d{4}-\\d\\d-\\d\\dT[0-9:.+]+','','g')"
    pairs = f"""(SELECT name,max({volatile}) FILTER(WHERE ids='own') own,max({volatile}) FILTER(WHERE ids='other') other,
     max({volatile}) FILTER(WHERE ids='unknown') unknown,max({volatile}) FILTER(WHERE ids='other beside own') other_beside,
     max({volatile}) FILTER(WHERE ids='unknown beside own') unknown_beside FROM probe.routines GROUP BY oid,name) p"""
    # Shared lists hold the other tenant's marks whatever they are asked.
    told = (
        names(
            f"SELECT name FROM {pairs} WHERE (other,other_beside) IS DISTINCT FROM (unknown,unknown_beside);"
        )
        - SHARED_LISTS.keys()
    )
    check(
        label + "learns nothing from another tenant's identifiers",
        told == REVIEWED_DIFFERENCES,
        told,
    )
    routines = int(
        cluster.query(
            f"\\c {database}\nSELECT count(*) FROM {pairs} WHERE own IS DISTINCT FROM unknown;"
        )
    )
    check(
        label + f"uses its own identifiers in {routines} routines",
        routines >= MINIMUM_ROUTINES,
    )


def main() -> None:
    """Run the check in a disposable cluster."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    cluster = Cluster(parser.parse_args().pg_bin)
    try:
        cluster.start()
        cluster.query((SOURCE / "db/bootstrap.sql").read_text())
        for migration in sorted((SOURCE / "db/migrations").glob("*.sql")):
            cluster.query(migration.read_text())
        verify(cluster)
    finally:
        cluster.stop()


def verify(cluster: Cluster) -> None:
    """Check a cluster that holds the complete schema and no records."""
    structure(cluster)
    fill(cluster)

    def act(tenant: Tenant, other: Tenant) -> None:
        # Each tenant has a copy, so neither waits for the other's locks.
        database = f"tenant_{tenant.name}"
        call_routines(cluster, database, tenant, other)
        use_rows(cluster, database, tenant, other)

    for tenant in (A, B):
        cluster.query(
            f"\\c template1\nCREATE DATABASE tenant_{tenant.name} TEMPLATE postgres;"
        )
    with ThreadPoolExecutor(2) as pool:
        list(pool.map(act, (A, B), (B, A)))
    report(cluster, "tenant_a", A, B)
    report(cluster, "tenant_b", B, A)
    print("Client separation check passed")


if __name__ == "__main__":
    main()
