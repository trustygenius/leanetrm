"""Changes to booked trades that wait for a second person (D654).

Run alone, this checks the rule in an owned PostgreSQL cluster, as each person, through the functions the application calls.
"""

import json
from collections.abc import Callable, Generator
from contextlib import contextmanager
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any
from uuid import uuid4

from assistant_context import check_guard
from check_role_conflicts import changed_text
from preview_fixture import (
    catalogue_fixture,
    futures_brokers,
    trade_booking,
    trading_fixture,
)

ISSUER = "https://preview.invalid"
FRONT, NEXT = (
    "50000000-0000-0000-0000-000000000001",
    "50000000-0000-0000-0000-000000000006",
)
BOOKS = (
    "d1000000-0000-0000-0000-000000000001",
    "d1000000-0000-0000-0000-000000000002",
)
AT = "2020-12-18T16:00:00Z"
LOGINS = {"human": "human_interactive", "service": "service_credential"}
NEEDED = "trade_change_needs_approval"


def literal(value: object) -> str:
    """Return a value as a SQL literal, a document as jsonb."""
    if value is None:
        return "NULL"
    if isinstance(value, (dict, list)):
        return literal(json.dumps(value)) + "::jsonb"
    return "'" + str(value).replace("'", "''") + "'"


@dataclass(frozen=True)
class Change:
    """One request to change a futures trade."""

    trade: str
    operation: str = field(default_factory=lambda: str(uuid4()))
    version: int = 1
    book: str = BOOKS[0]
    contract: str = FRONT
    lots: str = "1"
    price: str = "3"
    at: str = AT
    reason: str = "Synthetic correction"
    memo: str | None = None
    parties: dict[str, Any] = field(default_factory=trade_booking)
    brokers: dict[str, Any] = field(
        default_factory=lambda: futures_brokers(trade_booking())
    )


class Desk:
    """The people of one synthetic workspace and what each asks the database to do."""

    def __init__(self, query: Callable[..., str], manifest: dict[str, Any]) -> None:
        """Keep the owner's connection and the workspace."""
        self.query = query
        self.catalog = manifest["catalogId"]
        self.definition = manifest["revisionId"]
        self.scope = (manifest["tenantId"], manifest["workspaceId"])

    def person(self, name: str, *roles: str, kind: str = "human") -> str:
        """Add an account that holds exactly these roles, and return its identity."""
        key = str(uuid4())
        tenant, workspace = self.scope
        login = LOGINS[kind]
        self.query(
            f"BEGIN;INSERT INTO security.principals VALUES('{key}','{kind}',true);"
            f"INSERT INTO security.identity_bindings VALUES('{ISSUER}','{name}','{key}','{login}');"
            f"INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{key}','{name}','{name.replace('_', ' ').title()}',true,1);"
            "INSERT INTO security.role_grants SELECT gen_random_uuid(),"
            f"'{key}',id,'{tenant}','{workspace}',clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',false "
            f"FROM security.roles WHERE code=ANY(ARRAY[{','.join(map(literal, roles))}]::text[]);COMMIT;"
        )
        return key

    def act(
        self, name: str, sql: str, *, end: str = "COMMIT", use: str = "use_context($1)"
    ) -> str:
        """Run one transaction as this person."""
        kind = LOGINS["service" if name.startswith("service") else "human"]
        tenant, workspace = self.scope
        token = self.query(
            "SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'{ISSUER}','{name}','{kind}','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        return self.query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security."
            f"{use.replace('$1', literal(token))};{sql}{end};"
        )

    def refused(self, name: str, sql: str, code: str, **options: str) -> None:
        """Expect this person's transaction to be refused for this reason."""
        try:
            self.act(name, sql, **options)
        except RuntimeError as error:
            assert code in str(error), (code, str(error))
        else:
            raise AssertionError(f"Expected {code}: {sql[:200]}")

    def policy(self, second_person: int, free_hours: int = 0) -> None:
        """Save the workspace's rule as its access administrator."""
        head = self.policy_version()
        values = {"secondPerson": second_person, "freeHours": free_hours}
        self.act(
            "administrator",
            f"SELECT security.save_operating_policy('trade_changes','{uuid4()}',{head},{literal(values)});",
            use="use_operating_policy_context($1,'ManageAccess')",
        )

    def policy_version(self) -> int:
        """Return the version of the workspace's rule in force."""
        return int(
            self.query(
                "SELECT max(version) FROM security.operating_policy_versions WHERE kind='trade_changes'"
                f" AND workspace_id='{self.scope[1]}';"
            )
        )

    def book(self, name: str = "first_trader", operation: str | None = None) -> str:
        """Book one futures lot at 3 and return its trade."""
        saved = self.act(
            name,
            f"SELECT security.book_futures_with_brokers('{self.catalog}','{operation or uuid4()}','{BOOKS[0]}','{self.definition}','future','{FRONT}','{AT}',"
            f"NULL,1,3,'contract_lot_execution_pnl_v2',NULL,NULL,NULL,{literal(trade_booking())},{literal(futures_brokers(trade_booking()))});",
        )
        return json.loads(saved)["tradeId"]

    def amend(self, change: Change) -> str:
        """Return the statement that saves a change."""
        return (
            f"SELECT security.amend_futures_with_brokers('{self.catalog}','{change.operation}','{change.trade}',{change.version},'{change.book}',"
            f"'{self.definition}','future','{change.contract}','{change.at}','{change.at}',NULL,{change.lots},{change.price},{literal(change.reason)},"
            f"'contract_lot_execution_pnl_v2','unprocessed_futures_booking_amendment_v1',NULL,NULL,{literal(change.memo)},"
            f"{literal(change.parties)},{literal(change.brokers)});"
        )

    def versions(self, trade: str) -> int:
        """Return how many versions a trade has."""
        return int(
            self.query(
                f"SELECT count(*) FROM trading.trade_revisions WHERE trade_id='{trade}';"
            )
        )

    def drafted(self, name: str, change: Change) -> dict[str, Any]:
        """Return what the change would need approved, leaving the trade as it was."""
        answer = self.act(
            name,
            self.amend(change)
            + f"SELECT coalesce(security.draft_trade_change('{self.catalog}','{change.operation}')::text,'null');",
            end="ROLLBACK",
        )
        return json.loads(answer.splitlines()[-1])

    def propose(
        self, name: str, change: Change, drafted: dict[str, Any] | None = None
    ) -> str:
        """Return the statement that sends a change for approval."""
        drafted = drafted or self.drafted(name, change)
        command = {"path": "futures/amend", "body": {"operationId": change.operation}}
        return (
            f"SELECT security.propose_trade_change('{self.catalog}','{change.operation}',"
            f"{literal(drafted)},{literal(command)});"
        )

    def decide(self, change: Change, outcome: str = "approved", note: str = "") -> str:
        """Return the statement that decides a proposal."""
        return f"SELECT security.decide_trade_change('{self.catalog}','{change.operation}','{outcome}',{literal(note)});"

    def approved(self, change: Change) -> Change:
        """Send a change for approval as the first trader and approve it as the approver."""
        self.act("first_trader", self.propose("first_trader", change))
        self.act("first_approver", self.decide(change))
        return change

    def listed(self, name: str, change: Change) -> dict[str, Any]:
        """Return a proposal as this person's list shows it."""
        directory = json.loads(
            self.act(name, f"SELECT security.trade_change_directory('{self.catalog}');")
        )
        return next(
            p for p in directory["proposals"] if p["operationId"] == change.operation
        )


def check_off(desk: Desk) -> None:
    """A workspace starts with the rule off, and a trader changes a trade alone as before."""
    assert (
        desk.query(
            "SELECT settings FROM security.operating_policy_versions WHERE kind='trade_changes'"
            f" AND workspace_id='{desk.scope[1]}';"
        )
        == '{"freeHours": 0, "secondPerson": 0}'
    )
    trade = desk.book()
    desk.act("first_trader", desk.amend(Change(trade, price="4")))
    assert desk.versions(trade) == 2


def check_setting(desk: Desk) -> None:
    """Only an access administrator turns the rule on or off, within its limits."""
    head = desk.policy_version()

    def save(values: dict[str, Any]) -> str:
        return f"SELECT security.save_operating_policy('trade_changes','{uuid4()}',{head},{literal(values)});"

    on = {"secondPerson": 1, "freeHours": 0}
    use = "use_operating_policy_context($1,'ManageAccess')"
    for name in ("first_trader", "first_approver"):
        desk.refused(name, save(on), "No operating policy permission", use=use)
    for wrong in (
        {"secondPerson": 1},
        {**on, "secondPerson": 2},
        {**on, "secondPerson": True},
        {**on, "freeHours": 721},
        {**on, "freeHours": -1},
        {**on, "other": 1},
    ):
        desk.refused("administrator", save(wrong), "operating_policy_input", use=use)
    assert desk.policy_version() == head


def check_what_needs_approval(desk: Desk) -> None:
    """Every term of the trade needs a second person; a booking, the memo and an unchanged request do not."""
    trade = desk.book()
    other_party = {
        **trade_booking(),
        "counterpartyId": "d5000000-0000-0000-0000-000000000002",
    }
    broker = futures_brokers(trade_booking())
    changes = {
        "lots": Change(trade, lots="2"),
        "executionPrice": Change(trade, price="3.05"),
        "contractId": Change(trade, contract=NEXT),
        "bookId": Change(trade, book=BOOKS[1]),
        "counterpartyId": Change(trade, parties=other_party),
        "positionEffect": Change(trade, brokers={**broker, "positionEffect": "close"}),
        "executingBrokerId": Change(
            trade,
            brokers={
                **broker,
                "executingBrokerId": other_party["counterpartyId"],
                "executingBrokerRevision": 1,
            },
        ),
    }
    for name, change in changes.items():
        desk.refused("first_trader", desk.amend(change), NEEDED)
        drafted = desk.drafted("first_trader", change)["changes"]
        assert name in {value["path"][0] for value in drafted["values"]}, drafted
        assert drafted["others"] == 0
    # A list that is empty in one version and absent from the next changes nothing, nor does a number written another way.
    other, request = str(uuid4()), str(uuid4())
    with another_product(
        desk,
        (other, 1, str(uuid4()), None, {"price": 1, "fees": [], "notes": {}}),
        (other, 2, request, None, {"price": 1.0}),
    ):
        needed = desk.query(
            f"SELECT security.trade_change('{desk.catalog}','{other}','{request}') IS NOT NULL;"
        )
    assert needed == "f", needed

    # A long schedule is cut in the list, which then says how many more values change.
    with another_product(
        desk,
        (other, 1, str(uuid4()), None, {"volumes": [1] * 203}),
        (other, 2, request, None, {"volumes": [2] * 203}),
    ):
        long = json.loads(
            desk.query(
                f"SELECT security.trade_change('{desk.catalog}','{other}','{request}')->'changes';"
            )
        )
    assert (len(long["values"]), long["others"]) == (200, 3), long["others"]
    price = desk.drafted("first_trader", changes["executionPrice"])
    assert price["changes"]["values"] == [
        {"path": ["executionPrice"], "from": "3", "to": "3.05"}
    ]
    assert desk.versions(trade) == 1
    desk.act("first_trader", desk.amend(Change(trade, memo="Synthetic memo")))
    assert desk.versions(trade) == 2


def check_early_gate(desk: Desk) -> None:
    """Running the check before the version is complete refuses a change of brokers, it does not miss it."""
    broker = {**futures_brokers(trade_booking()), "positionEffect": "close"}
    change = Change(desk.book(), brokers=broker)
    early = "SET CONSTRAINTS ALL IMMEDIATE;" + desk.amend(change)
    desk.refused("first_trader", early, "trade_change_terms")
    assert desk.versions(change.trade) == 1


def check_second_person(desk: Desk) -> None:
    """Another person who may approve does, and the change is then saved once."""
    change = Change(desk.book(), price="5")
    drafted = desk.drafted("first_trader", change)
    for name in ("first_approver", "viewer"):
        asked = f"SELECT security.draft_trade_change('{desk.catalog}','{change.operation}');"
        for sql in (asked, desk.propose(name, change, drafted)):
            desk.refused(name, sql, "No trade write access")
    send = desk.propose("first_trader", change)
    sent = json.loads(desk.act("first_trader", send))
    assert json.loads(desk.act("first_trader", send)) == sent
    assert desk.listed("first_approver", change)["state"] == "waiting"
    desk.refused("first_trader", desk.amend(change), NEEDED)
    # The proposer also holds the approver role; the rule is about the person, not the role.
    desk.refused("first_trader", desk.decide(change), "trade_change_second_person")
    desk.refused("second_trader", desk.decide(change), "No access to decide")
    desk.refused("viewer", desk.decide(change), "No access to decide")
    desk.refused(
        "first_approver", desk.decide(change, "withdrawn"), "trade_change_second_person"
    )
    approve = desk.decide(change, note="Synthetic check against the confirmation")
    desk.act("first_approver", approve)
    desk.act("first_approver", approve)
    listed = desk.listed("first_trader", change)
    assert (listed["state"], listed["mine"], listed["decidedBy"], listed["note"]) == (
        "approved",
        True,
        "First Approver",
        "Synthetic check against the confirmation",
    )
    number = desk.query(
        f"SELECT reference_number FROM trading.trade_references WHERE trade_id='{change.trade}';"
    )
    assert listed["tradeReference"] == f"TR-{int(number):06d}", listed
    assert listed["command"] == {
        "path": "futures/amend",
        "body": {"operationId": change.operation},
    }
    assert desk.listed("first_approver", change)["command"] is None
    saved = desk.act("first_trader", desk.amend(change))
    assert desk.act("first_trader", desk.amend(change)) == saved
    assert desk.drafted("first_trader", change) is None
    assert desk.versions(change.trade) == 2
    assert desk.listed("first_approver", change)["state"] == "saved"
    again = replace(change, operation=str(uuid4()), version=2, price="6")
    desk.refused("first_trader", desk.amend(again), NEEDED)


def check_exact(desk: Desk) -> None:
    """An approval covers one request of one person, in every value."""
    change = desk.approved(Change(desk.book(), price="5"))
    replaced = desk.propose("first_trader", replace(change, price="6"))
    desk.refused("first_trader", replaced, "trade_change_conflict")
    for other in (
        replace(change, price="5.05"),
        replace(change, lots="2"),
        replace(change, reason="Another reason"),
        replace(change, memo="An added memo"),
        replace(change, at="2020-12-18T16:30:00Z"),
        replace(change, operation=str(uuid4())),
    ):
        desk.refused("first_trader", desk.amend(other), NEEDED)
    desk.refused("second_trader", desk.amend(change), NEEDED)
    assert desk.versions(change.trade) == 1
    desk.act("first_trader", desk.amend(change))
    assert desk.versions(change.trade) == 2


def check_false_description(desk: Desk) -> None:
    """A proposal that describes another change than the request makes approves nothing."""
    change = Change(desk.book(), price="50")
    drafted = desk.drafted("first_trader", change)
    drafted["content"]["terms"]["executionPrice"] = 5
    drafted["changes"]["values"][0]["to"] = "5"
    desk.act("first_trader", desk.propose("first_trader", change, drafted))
    desk.act("first_approver", desk.decide(change))
    desk.refused("first_trader", desk.amend(change), NEEDED)
    # The list alone can be falsified without the terms. The approver would then have read something else.
    second = Change(desk.book(), price="50")
    drafted = desk.drafted("first_trader", second)
    drafted["changes"]["values"][0]["to"] = "5"
    desk.act("first_trader", desk.propose("first_trader", second, drafted))
    desk.act("first_approver", desk.decide(second))
    desk.refused("first_trader", desk.amend(second), NEEDED)


@contextmanager
def another_product(desk: Desk, *versions: tuple[object, ...]) -> Generator[None]:
    """Add a product whose reader is asked first and knows only these versions, for as long as the block runs."""
    fields = ("uuid", "integer", "uuid", "timestamptz", "jsonb")
    rows = ",".join(
        "("
        + ",".join(f"{literal(v)}::{t}" for v, t in zip(version, fields, strict=True))
        + ")"
        for version in versions
    )
    desk.query(
        "BEGIN;CREATE FUNCTION security.another_trade_versions(catalog uuid,trade uuid,operation uuid,described integer[])"
        " RETURNS SETOF security.trade_version LANGUAGE sql AS $$"
        f" SELECT v.trade_id,v.version,'{AT}'::timestamptz,NULL::uuid,'Synthetic',NULL::integer,v.starts,v.terms"
        f" FROM(VALUES{rows})v(trade_id,version,operation_id,starts,terms) WHERE v.trade_id=coalesce(trade,v.trade_id)"
        " AND v.operation_id=coalesce(operation,v.operation_id)$$;"
        "ALTER FUNCTION security.another_trade_versions(uuid,uuid,uuid,integer[]) OWNER TO openetrm_security_owner;"
        "INSERT INTO security.trade_version_readers VALUES('another','security.another_trade_versions');COMMIT;"
    )
    try:
        yield
    finally:
        desk.query(
            "BEGIN;ALTER TABLE security.trade_version_readers DISABLE TRIGGER USER;"
            "DELETE FROM security.trade_version_readers WHERE product='another';"
            "ALTER TABLE security.trade_version_readers ENABLE TRIGGER USER;"
            "DROP FUNCTION security.another_trade_versions(uuid,uuid,uuid,integer[]);COMMIT;"
        )


def check_one_trade(desk: Desk) -> None:
    """A request that already saved another trade decides nothing about this one."""
    change = Change(desk.book(), price="5")
    # Another product may hold the same request number: here as a booking, which itself needs nobody.
    with another_product(desk, (str(uuid4()), 1, change.operation, None, {})):
        desk.refused("first_trader", desk.amend(change), NEEDED)
        drafted = desk.drafted("first_trader", change)
        assert drafted["content"]["tradeId"] == change.trade, drafted

    # Another trader who knows the number books a trade with it. The change was not saved, and cannot be any more.
    taken = desk.approved(Change(desk.book(), price="5"))
    waiting = Change(desk.book(), price="5")
    desk.act("first_trader", desk.propose("first_trader", waiting))
    for change in (taken, waiting):
        desk.book("second_trader", change.operation)
        assert desk.listed("first_trader", change)["state"] == "request_used"
        assert desk.listed("first_trader", change)["command"] is None
        assert desk.versions(change.trade) == 1
        desk.refused("first_trader", desk.amend(change), "futures_conflict")
    desk.refused("first_approver", desk.decide(waiting), "trade_change_request_used")

    # So can a trade of a kind that has no later versions, and that no reader knows.
    other = desk.approved(Change(desk.book(), price="5"))
    desk.query(
        "INSERT INTO trading.trades SELECT catalog_id,gen_random_uuid(),book_id,"
        f"'{other.operation}',actor_id,request,publication_order,effective_at"
        f" FROM trading.trades WHERE id='{other.trade}';"
    )
    assert desk.listed("first_trader", other)["state"] == "request_used"


def check_earlier_start(desk: Desk) -> None:
    """A change that starts before the last one also replaces the terms before that one, and the list says so."""
    trade, last = str(uuid4()), str(uuid4())
    months = [f"2021-{month}-01T00:00:00Z" for month in ("02", "06", "09")]
    for start, earlier in zip(months, (True, False, False), strict=True):
        with another_product(
            desk,
            (trade, 1, str(uuid4()), None, {"price": 50}),
            (trade, 2, str(uuid4()), months[1], {"price": 60, "from": months[1]}),
            (trade, 3, last, start, {"price": 70, "from": start}),
        ):
            change = json.loads(
                desk.query(
                    f"SELECT security.trade_change('{desk.catalog}','{trade}','{last}');"
                )
            )
        assert change["changes"]["replacesEarlier"] is earlier, (start, change)
        assert {
            "path": ["price"],
            "from": "60",
            "to": "70",
        } in change["changes"]["values"]


def check_decided_once(desk: Desk) -> None:
    """A rejection says why, the sender can withdraw, and neither can be decided again."""
    rejected, withdrawn = (
        Change(desk.book(), price="5"),
        Change(desk.book(), price="6"),
    )
    for change in (rejected, withdrawn):
        desk.act("first_trader", desk.propose("first_trader", change))
    desk.refused(
        "first_approver",
        desk.decide(rejected, "rejected"),
        "trade_change_decision_input",
    )
    desk.refused(
        "first_approver", desk.decide(rejected, "other"), "trade_change_decision_input"
    )
    desk.act("first_approver", desk.decide(rejected, "rejected", "Wrong price"))
    desk.act("first_trader", desk.decide(withdrawn, "withdrawn"))
    for change, state in ((rejected, "rejected"), (withdrawn, "withdrawn")):
        again = desk.propose("first_trader", change)
        desk.refused("first_trader", again, "trade_change_decided")
        assert desk.listed("first_approver", change)["state"] == state
        desk.refused("first_approver", desk.decide(change), "trade_change_decided")
        desk.refused("first_trader", desk.amend(change), NEEDED)
    desk.refused(
        "first_approver", desk.decide(Change(rejected.trade)), "trade_change_missing"
    )


def check_passed(desk: Desk) -> None:
    """An approval ends with its time, with its approver's role or account, and with the version it was given for."""
    late = desk.approved(Change(desk.book(), price="5"))
    waiting = Change(desk.book(), price="5")
    desk.act("first_trader", desk.propose("first_trader", waiting))
    desk.query(
        "ALTER TABLE security.trade_change_proposals DISABLE TRIGGER USER;"
        "UPDATE security.trade_change_proposals SET proposed_at=proposed_at-interval '4 days',expires_at=expires_at-interval '4 days'"
        f" WHERE operation_id IN('{late.operation}','{waiting.operation}');"
        "ALTER TABLE security.trade_change_proposals ENABLE TRIGGER USER;"
    )
    desk.refused("first_trader", desk.amend(late), NEEDED)
    desk.refused("first_approver", desk.decide(waiting), "trade_change_expired")
    assert desk.listed("first_approver", late)["state"] == "expired"
    again = desk.propose("first_trader", waiting)
    desk.refused("first_trader", again, "trade_change_expired")

    change = desk.approved(Change(desk.book(), price="5"))
    approver = "(SELECT principal_id FROM security.identity_bindings WHERE subject='second_approver')"
    second = Change(desk.book(), price="5")
    desk.act("first_trader", desk.propose("first_trader", second))
    desk.act("second_approver", desk.decide(second))
    for undo, redo in (
        (
            f"UPDATE security.role_grants SET revoked=true WHERE principal_id={approver};",
            f"UPDATE security.role_grants SET revoked=false WHERE principal_id={approver};",
        ),
        (
            f"UPDATE security.workspace_memberships SET enabled=false WHERE principal_id={approver};",
            f"UPDATE security.workspace_memberships SET enabled=true WHERE principal_id={approver};",
        ),
        (
            f"SET session_replication_role=replica;UPDATE security.principals SET kind='service' WHERE id={approver};",
            f"SET session_replication_role=replica;UPDATE security.principals SET kind='human' WHERE id={approver};",
        ),
    ):
        desk.query(undo)
        desk.refused("first_trader", desk.amend(second), NEEDED)
        assert desk.listed("first_trader", second)["state"] == "approver_left"
        desk.query(redo)
    desk.act("first_trader", desk.amend(second))

    rival = Change(change.trade, price="7")
    desk.act("first_trader", desk.propose("first_trader", rival))
    late = Change(change.trade, price="8")
    late_request = desk.propose("first_trader", late)
    desk.act("first_trader", desk.amend(change))
    desk.refused("first_trader", late_request, "trade_change_out_of_date")
    assert desk.listed("first_approver", rival)["state"] == "out_of_date"
    desk.refused("first_approver", desk.decide(rival), "trade_change_out_of_date")
    desk.refused("first_trader", desk.amend(rival), "futures_revision_conflict")


def check_not_people(desk: Desk) -> None:
    """A service account holding both roles can neither change a trade alone nor ask for or give an approval."""
    change = Change(desk.book(), price="5")
    drafted = desk.drafted("first_trader", change)
    desk.refused("service_trader", desk.amend(change), NEEDED)
    human = "An active human request is required"
    desk.refused(
        "service_trader", desk.propose("service_trader", change, drafted), human
    )
    desk.act("first_trader", desk.propose("first_trader", change, drafted))
    desk.refused("service_trader", desk.decide(change), human)


def check_past_view(desk: Desk) -> None:
    """Looking at the desk as it was on a past day, nobody asks for or decides an approval."""
    change = Change(desk.book(), price="5")
    send = desk.propose("first_trader", change)
    past = desk.act(
        "first_trader",
        f"SELECT security.resolve_operation_context('{desk.catalog}','{AT[:10]}',NULL);",
    )
    view = f"SELECT security.use_market_context('{desk.catalog}','{past}');"
    desk.refused("first_trader", view + send, "historical_read_only")
    desk.act("first_trader", send)
    desk.refused("first_approver", view + desk.decide(change), "historical_read_only")


def check_free_hours(desk: Desk) -> None:
    """Within the free hours after booking a trader changes a trade alone; after them a second person is needed."""
    desk.policy(1, 24)
    recent, old = desk.book(), desk.book()
    desk.query(
        "ALTER TABLE trading.booking_facts DISABLE TRIGGER USER;"
        "UPDATE trading.booking_facts SET label_captured_at=label_captured_at-interval '25 hours'"
        f" WHERE trade_id='{old}';ALTER TABLE trading.booking_facts ENABLE TRIGGER USER;"
    )
    desk.act("first_trader", desk.amend(Change(recent, price="5")))
    desk.refused("first_trader", desk.amend(Change(old, price="5")), NEEDED)
    desk.policy(1)
    desk.refused("first_trader", desk.amend(Change(recent, version=2)), NEEDED)


def check_unread_versions(desk: Desk) -> None:
    """A version that nothing can read is refused, and each table of trade versions that asks for approval has its reader."""
    guarded = desk.query(
        "SELECT string_agg(c.relname,',' ORDER BY c.relname) FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid"
        " WHERE t.tgname='second_person' AND t.tgdeferrable AND t.tginitdeferred;"
    )
    assert guarded == (
        "gas_trade_revisions,ppa_trade_revisions,swap_trade_revisions,trade_revisions"
    )
    readers = desk.query(
        "SELECT string_agg(product,',' ORDER BY product) FROM security.trade_version_readers;"
    )
    assert readers == "futures,gas,power_purchase,swap"
    change = Change(desk.book(), price="5")
    desk.query(
        "ALTER TABLE security.trade_version_readers DISABLE TRIGGER USER;"
        "DELETE FROM security.trade_version_readers WHERE product='futures';"
    )
    desk.refused("first_trader", desk.amend(change), "trade_change_terms")
    desk.query(
        "INSERT INTO security.trade_version_readers VALUES('futures','security.futures_trade_versions');"
        "ALTER TABLE security.trade_version_readers ENABLE TRIGGER USER;"
    )
    desk.refused("first_trader", desk.amend(change), NEEDED)


def check_storage(desk: Desk) -> None:
    """The application cannot write or read the records except through the functions, and nobody rewrites them."""
    for table, key in (
        ("trade_change_proposals", "operation_id"),
        ("trade_change_decisions", "operation_id"),
        ("trade_version_readers", "product"),
    ):
        desk.refused(
            "first_approver",
            f"SELECT count(*) FROM security.{table};",
            "permission denied",
        )
        try:
            desk.query(f"UPDATE security.{table} SET {key}={key};")
        except RuntimeError as error:
            assert "immutable" in str(error), error
        else:
            raise AssertionError("Expected an immutable record")
    desk.refused(
        "first_trader",
        f"SELECT security.trade_change('{desk.catalog}','{uuid4()}','{uuid4()}');",
        "permission denied",
    )
    # Reading trades and their parties is not enough, and neither is approving without reading the parties.
    directory = f"SELECT security.trade_change_directory('{desk.catalog}');"
    for name in ("viewer", "analyst"):
        desk.refused(name, directory, "No access to trade changes")
    parties = (
        "FROM security.roles WHERE code='trade_change_approver'",
        "permission='ReadTradeParties'",
    )
    desk.query(
        f"DELETE FROM security.role_permissions WHERE role_id=(SELECT id {parties[0]}) AND {parties[1]};"
    )
    desk.refused("first_approver", directory, "No access to trade changes")
    desk.query(
        f"INSERT INTO security.role_permissions SELECT id,'ReadTradeParties' {parties[0]};"
    )
    desk.act("first_approver", directory)


def checks(query: Callable[..., str], manifest: dict[str, Any]) -> None:
    """Check the rule on one workspace, first off, then on."""
    tenant, workspace = manifest["tenantId"], manifest["workspaceId"]
    query(trading_fixture(manifest["catalogId"]))
    query(f"SELECT security.initialize_operating_policies('{tenant}','{workspace}');")
    query(catalogue_fixture(manifest, ISSUER))
    desk = Desk(query, manifest)
    desk.person("administrator", "access_administrator")
    desk.person("first_trader", "trader", "trade_change_approver")
    desk.person("second_trader", "trader")
    desk.person("first_approver", "trade_change_approver")
    desk.person("second_approver", "trade_change_approver")
    desk.person("analyst", "risk_analyst")
    desk.person("service_trader", "trader", "trade_change_approver", kind="service")
    for check in (check_off, check_setting):
        run(check, desk)
    desk.policy(1)
    for check in (
        check_what_needs_approval,
        check_early_gate,
        check_second_person,
        check_exact,
        check_false_description,
        check_one_trade,
        check_earlier_start,
        check_decided_once,
        check_passed,
        check_not_people,
        check_past_view,
        check_free_hours,
        check_unread_versions,
        check_storage,
    ):
        run(check, desk)


def check_upgrade(query: Callable[..., str], migration: Path) -> None:
    """Before 0581 applies: refuse to rewrite a policy function that is not the one it was written against."""
    if not migration.name.startswith("0581_"):
        return
    policies = "security.operating_policy_directory()"
    save = "security.save_operating_policy(text,uuid,integer,jsonb)"
    fields = "security.operating_policy_fields(text)"
    start = "security.initialize_operating_policies(uuid,uuid)"
    owner = f"ALTER FUNCTION {start} OWNER TO CURRENT_USER;"
    changes = [(changed_text(helper), helper) for helper in (policies, save, start)]
    changes += [(changed_field(fields), fields), (owner, start)]
    check_guard(query, migration.read_text(), "0581", "trade_change_approval", changes)


def changed_field(signature: str) -> str:
    """Return the statement that changes one limit in the text of the settings."""
    return (
        "DO $change$BEGIN EXECUTE replace("
        f"pg_get_functiondef('{signature}'::regprocedure)"
        """,'"max":24,','"max":25,');END$change$;"""
    )


def run(check: Callable[[Desk], None], desk: Desk) -> None:
    """Run one check and say what it showed."""
    check(desk)
    print(f"PASS trade changes: {check.__doc__}", flush=True)


if __name__ == "__main__":
    from check_reference_editing import main

    main(checks=checks, before_migration=check_upgrade)
