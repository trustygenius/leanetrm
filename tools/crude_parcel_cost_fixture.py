"""Synthetic F2 financial authority and independent native participation assertions."""

from collections.abc import Callable


def grant_financial_fixture(query: Callable[[str], str]) -> None:
    """Grant only this disposable fixture's two human roles financial capabilities."""
    import json

    base = ["ReadMarketData", "ReadParcelCosts", "ReadTrades"]
    human = [*base, "ReadPhysical", "ReadRecInventory", "ReadGasOwnedHoldings"]
    expected = {
        "parcel_cost_operator": ["EnrollParcelCosts", *human],
        "accounting_policy_editor": ["ProposeAccountingPolicy", *human],
        "accounting_policy_approver": ["ApproveAccountingPolicy", *human],
        "parcel_cost_agent": [
            "ApproveAccountingPolicy",
            "EnrollParcelCosts",
            "ProposeAccountingPolicy",
            *base,
        ],
    }
    for code, permissions in expected.items():
        assert json.loads(
            query(
                "SELECT jsonb_agg(p.permission ORDER BY p.permission)::text FROM security.role_permissions p "
                f"JOIN security.roles r ON r.id=p.role_id WHERE r.code='{code}';"
            )
        ) == sorted(permissions)
        assert (
            query(
                f"SELECT count(*) FROM security.role_grants g JOIN security.roles r ON r.id=g.role_id WHERE r.code='{code}';"
            )
            == "0"
        )
    query("""
        INSERT INTO security.role_permissions
        SELECT r.id,p FROM security.roles r CROSS JOIN
        (VALUES('ReadParcelCosts'),('ProposeAccountingPolicy'),('ApproveAccountingPolicy'),('EnrollParcelCosts')) v(p)
        WHERE r.code IN('trader','risk_analyst');
        INSERT INTO security.role_permissions
        SELECT r.id,p FROM security.roles r CROSS JOIN (VALUES('ReadTrades'),('AmendTrade')) v(p)
        WHERE r.code='market_data_editor' ON CONFLICT DO NOTHING;
        """)


def check_participation(query: Callable[[str], str]) -> None:
    """Require one enrollment, two native partial dispatches and no implicit costing."""
    assert query("SELECT count(*) FROM trading.crude_parcel_cost_enrollments;") == "1"
    assert (
        query(
            "SELECT string_agg(ordinal::text,',' ORDER BY ordinal) FROM trading.crude_parcel_cost_dispatches;"
        )
        == "1,2"
    )
    assert (
        query(
            "SELECT string_agg(generation::text,',' ORDER BY generation) FROM accounting.book_source_participation;"
        )
        == "1,2,3,4"
    )
    assert (
        query(
            "SELECT count(*) FROM accounting.book_source_participation WHERE invoice_id IS NOT NULL;"
        )
        == "1"
    )
    assert query("SELECT count(*) FROM accounting.book_coverage_withdrawals;") == "1"
    for table in (
        "accounting.books",
        "accounting.book_coverage_revisions",
        "accounting.book_coverage_acceptances",
        "accounting.book_coverage_withdrawals",
        "accounting.book_source_participation",
        "accounting.parcel_scope_commands",
        "trading.crude_parcel_cost_enrollments",
        "trading.crude_parcel_cost_dispatches",
    ):
        assert (
            query(
                f"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='{table}'::regclass;"
            )
            == "t"
        )
        for privilege in ("SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE"):
            assert (
                query(
                    f"SELECT has_table_privilege('openetrm_runtime','{table}','{privilege}');"
                )
                == "f"
            )


def check_financial_recovery(
    query: Callable[[str], str], manifest: dict[str, object]
) -> None:
    """Recover the original enrollment across sessions; refuse lost current authority."""
    import json
    from uuid import uuid4

    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    original = json.loads(
        query(
            "SELECT jsonb_build_object('operation',operation_id,'request',request,'outcome',outcome)::text "
            f"FROM accounting.parcel_scope_commands WHERE catalog_id='{catalog}' "
            "AND request->'command'->>'kind'='enroll' ORDER BY operation_id LIMIT 1;"
        )
    )
    body = json.dumps(original["request"]["command"]).replace("'", "''")
    instant = str(original["request"]["effectiveAt"])
    day = instant[:10]

    def call(sql: str, zone: str = "UTC") -> str:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        return query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SET LOCAL TIME ZONE '{zone}';SELECT security.use_context('{token}');"
            + sql
            + ";COMMIT;"
        )

    command = (
        f"SELECT security.record_crude_cost_scope('{catalog}','{original['operation']}',"
        f"'{body}'::jsonb,'{instant}',security.resolve_operation_context('{catalog}','{day}',NULL))::text"
    )
    assert json.loads(call(command)) == original["outcome"]
    assert json.loads(call(command, "America/Chicago")) == original["outcome"]
    # A deferred admission's captured deadline cannot be forged by merely retaining current grants.
    try:
        call(
            f"SELECT security.require_crude_cost_commit('{catalog}','EnrollParcelCosts',clock_timestamp()-interval '1 second')"
        )
    except RuntimeError as error:
        assert "crude_cost_denied" in str(error)
    else:
        raise AssertionError("Expired financial admission was accepted")
    query("""
        DELETE FROM security.role_permissions WHERE permission='ReadParcelCosts'
        AND role_id=(SELECT id FROM security.roles WHERE code='trader');
        """)
    try:
        try:
            call(command)
        except RuntimeError as error:
            assert "crude_cost_denied" in str(error)
        else:
            raise AssertionError("Recovery ignored revoked finance authority")
    finally:
        query("""
            INSERT INTO security.role_permissions SELECT id,'ReadParcelCosts'
            FROM security.roles WHERE code='trader';
            """)
    # A new request after policy withdrawal must not create another scope or reopen the policy.
    changed = original["request"]["command"] | {"evidence": "Synthetic new admission"}
    changed_body = json.dumps(changed).replace("'", "''")
    try:
        call(
            f"SELECT security.record_crude_cost_scope('{catalog}','{uuid4()}','{changed_body}'::jsonb,"
            f"'{instant}',security.resolve_operation_context('{catalog}','{day}',NULL))"
        )
    except RuntimeError as error:
        assert "crude_cost_policy" in str(error)
    else:
        raise AssertionError("Withdrawn policy accepted new admission")
    assert query("SELECT count(*) FROM trading.crude_parcel_cost_enrollments;") == "1"
    print(
        "PASS financial recovery: exact original plan, UTC session independence, expiry and revoked authority",
        flush=True,
    )


def check_policy_independence(
    query: Callable[[str], str], manifest: dict[str, object]
) -> None:
    """Exercise direct humans and authenticated one-hop agents, including self-approval."""
    import json
    from uuid import uuid4

    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    humans = {
        name: query(
            "SELECT principal_id FROM security.identity_bindings "
            f"WHERE issuer='https://preview.invalid' AND subject='{name}';"
        )
        for name in ("trader", "risk")
    }
    template = json.loads(
        query(
            "SELECT (request->'command')::text FROM accounting.parcel_scope_commands "
            "WHERE request->'command'->>'kind'='propose_book' LIMIT 1;"
        )
    )
    role = query("SELECT id FROM security.roles WHERE code='trader';")
    actors = {
        name: str(uuid4()) for name in ("cost_agent_a", "cost_agent_b", "cost_service")
    }
    delegations: dict[tuple[str, str], str] = {}
    for name, actor in actors.items():
        kind = "service" if name == "cost_service" else "agent"
        selected_role = (
            role if kind == "service" else "a0000000-0000-0000-0000-000000000014"
        )
        query(f"""
            INSERT INTO security.principals VALUES('{actor}','{kind}',true);
            INSERT INTO security.identity_bindings VALUES('https://preview.invalid','{name}','{actor}','{kind}_credential');
            INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{actor}','{name}','Synthetic cost operator',true,1);
            INSERT INTO security.role_grants VALUES('{uuid4()}','{actor}','{selected_role}','{tenant}','{workspace}','2020-01-01','9999-12-31',false);
            """)
        if kind == "agent":
            for human, principal in humans.items():
                delegation = str(uuid4())
                delegations[name, human] = delegation
                query(f"""
                    INSERT INTO security.agent_delegations VALUES('{delegation}','{actor}','{principal}','{tenant}','{workspace}','2020-01-01','9999-12-31',false);
                    INSERT INTO security.delegation_permissions
                    SELECT '{delegation}',permission FROM security.role_permissions WHERE role_id='{role}';
                    """)

    def call(
        name: str, command: dict, human: str | None = None, *, preview: bool = False
    ) -> dict:
        kind = (
            "human_interactive"
            if name in humans
            else (
                "service_credential" if name == "cost_service" else "agent_credential"
            )
        )
        delegation = "NULL" if human is None else "'" + delegations[name, human] + "'"
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid','{name}','{kind}','{tenant}','{workspace}',{delegation},'preview_runtime',60);"
        )
        encoded = json.dumps(command).replace("'", "''")
        finish = "ROLLBACK" if preview else "COMMIT"
        return json.loads(
            query(
                "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
                f"SELECT security.use_context('{token}');SELECT security.record_crude_cost_scope('{catalog}','{uuid4()}',"
                f"'{encoded}'::jsonb,'2021-01-16T00:00:00Z',security.resolve_operation_context('{catalog}','2021-01-16',NULL))::text;{finish};"
            )
        )

    def proposal(name: str, human: str | None = None) -> dict:
        return call(name, template | {"bookId": str(uuid4())}, human)

    def refusal(
        name: str, command: dict, human: str | None = None, *, preview: bool = False
    ) -> None:
        try:
            call(name, command, human, preview=preview)
        except RuntimeError as error:
            assert "crude_cost_approval" in str(error), str(error)
        else:
            raise AssertionError("Unsupported approval identity was accepted")

    for principal, code in [
        (humans["trader"], "parcel_cost_agent"),
        (actors["cost_service"], "parcel_cost_agent"),
        *[
            (actors["cost_agent_a"], code)
            for code in (
                "parcel_cost_operator",
                "accounting_policy_editor",
                "accounting_policy_approver",
            )
        ],
    ]:
        try:
            query(
                f"INSERT INTO security.role_grants SELECT '{uuid4()}','{principal}',id,'{tenant}','{workspace}','2020-01-01','9999-12-31',false FROM security.roles WHERE code='{code}';"
            )
        except RuntimeError as error:
            assert "agent_managed" in str(error)
        else:
            raise AssertionError("Agent/human finance role boundary was bypassed")

    proposed = proposal("trader")
    approval = {
        "kind": "accept_book",
        "coverageId": proposed["coverageId"],
        "evidence": "Synthetic separation check",
    }
    refusal("cost_agent_a", approval, "trader")
    proposed = proposal("cost_agent_a", "trader")
    approval["coverageId"] = proposed["coverageId"]
    refusal("trader", approval)
    refusal("cost_agent_b", approval, "trader")
    refusal("cost_agent_a", approval, "risk")
    accepted = call("cost_agent_b", approval, "risk")
    assert accepted["coverageId"] == proposed["coverageId"]
    # Replaying an accepted fact reauthorizes the caller without reapproving it.
    query(
        f"UPDATE security.agent_delegations SET revoked=true WHERE id='{delegations['cost_agent_a', 'trader']}';"
    )
    assert call("cost_agent_b", approval, "risk", preview=True) == accepted
    assert call("cost_agent_b", approval, "risk") == accepted
    refusal("cost_service", template | {"bookId": str(uuid4())})
    refusal("cost_service", template, preview=True)
    expected = query("SELECT count(*) FROM accounting.book_coverage_acceptances;")
    query(
        f"UPDATE security.agent_delegations SET revoked=true WHERE id='{delegations['cost_agent_b', 'risk']}';"
    )
    try:
        call("cost_agent_b", approval, "risk")
    except RuntimeError:
        pass
    else:
        raise AssertionError("Revoked delegation was accepted")
    assert (
        query("SELECT count(*) FROM accounting.book_coverage_acceptances;") == expected
    )
    print(
        "PASS policy independence: human/agent self-approval, shared human, reused actor, independent humans, service and revoked delegation",
        flush=True,
    )


def prepare_crude_parcel_costs_fixture(
    query: Callable[[str], str],
    manifest: dict[str, object],
    *,
    grant_record: bool = True,
    include_python: bool = False,
) -> dict[str, object]:
    """Populate crude catalog, synthetic trading fixture and financial parcel-cost grants."""
    import sys
    from uuid import uuid4

    from crude_fixture import REVISION
    from preview_fixture import catalogue_fixture, trade_booking, trading_fixture
    from synthetic_side_calendars import side_calendar_policy

    catalog = str(manifest["catalogId"])
    previous = query(
        "SELECT id FROM market_data.catalogue_publications "
        f"WHERE catalog_id='{catalog}' ORDER BY publication_order DESC LIMIT 1;"
    )
    query(
        catalogue_fixture(
            manifest,
            "https://preview.invalid",
            role_revisions={"crude": REVISION},
            expected_head=previous or None,
            request_id=str(uuid4()),
        )
    )
    query(trading_fixture(catalog))
    grant_financial_fixture(query)
    if grant_record:
        query(
            "INSERT INTO security.role_permissions SELECT id,'RecordParcelCosts' "
            "FROM security.roles WHERE code='trader';"
        )
    calendar = {
        "revision": {
            "catalogId": manifest["referenceCatalogId"],
            "revisionId": manifest["referenceRevisionId"],
        },
        "code": "test_utc_every_day",
    }
    packet: dict[str, object] = {
        "day": "2021-01-15",
        "parties": trade_booking(),
        "bookId": query(
            f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;"
        ),
        "physicalCalendar": side_calendar_policy(
            calendar, delivery=True, observation=False, payment=False
        ),
        "cashCalendar": side_calendar_policy(
            calendar, delivery=True, observation=False, payment=True
        ),
    }
    if include_python:
        packet["python"] = sys.executable
    return packet
