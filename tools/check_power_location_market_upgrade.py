"""Populated D541 upgrade check for migration 0584, one price curve for each market of a power location (D655).

Before the migration a hub has one published day-ahead curve and a trade delivers power there. The migration must keep the
assignment, its request and the trade's terms as recorded and still price the trade from the same curve. Afterwards the
hub takes a real-time curve too, the older trade keeps its day-ahead one, retried commands return their first outcomes and
a new trade can name the market it settles on.
"""

import json
from collections.abc import Callable
from pathlib import Path
from typing import Any
from uuid import uuid4

from check_fx_cash_fixing_upgrade import refused
from check_reference_editing import main
from interval_curve_fixture import prepare
from ppa_demo_terms import profile_terms
from preview_fixture import fixture, trade_booking, trading_fixture
from seed_fixture_market import load_market

MIGRATION = "0584_power_location_markets.sql"
HUB = "test_hub_a"
FROM, TO = "2031-11-01T04:00:00Z", "2031-12-01T05:00:00Z"
FUNCTIONS = (
    "security.publish_power_location(uuid,uuid,text,text,timestamptz,timestamptz,uuid,uuid,text,jsonb)",
    "security.read_power_locations(uuid,uuid,uuid,jsonb)",
    "security.retain_ppa_terms(uuid,jsonb,integer,timestamptz,uuid)",
    "security.ppa_side_document(uuid,uuid)",
)

Query = Callable[[str], str]


def _text(value: object) -> str:
    """Return the value as a JSON literal."""
    return "'" + json.dumps(value).replace("'", "''") + "'::jsonb"


class Hub:
    """The synthetic hub's commands and reads, each as the demo person who may make it."""

    def __init__(self, query: Query, root: Path) -> None:
        """Seal the interval curve fixture and its synthetic books and parties."""
        reference, market, security, manifest = prepare(*fixture(root))
        query(reference)
        query(load_market(query, market, security, manifest))
        self.query = query
        self.manifest = manifest
        self.catalog = manifest["catalogId"]
        query(trading_fixture(self.catalog))

    def told(self, person: str, sql: str, setup: str = "") -> str:
        """Run statements as the person, after any setup, and return the last line they answer, if any."""
        m = self.manifest
        lines = self.query(
            f"BEGIN;{setup}SET LOCAL SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context('https://preview.invalid',"
            f"'{person}','human_interactive','{m['tenantId']}','{m['workspaceId']}',NULL,'preview_runtime',120) AS token \\gset\n"
            f"SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context(:'token');\n{sql}COMMIT;"
        ).splitlines()
        return lines[-1] if lines else ""

    def curve(self, market: str) -> str:
        """Publish an hourly curve of the hub's monthly peak and off-peak forwards for the market."""
        m, curve = self.manifest, str(uuid4())
        product = self.query(
            "SELECT id FROM market_data.tou_products WHERE code='pjm';"
        )
        version = f"'{self.catalog}','{curve}',1"
        source = f"'{self.catalog}','{m['revisionId']}'"
        hours = {
            "implementation": "flat_forward_only_v1",
            "profileMapping": "exact_native_grid_terms_v1",
            "market": market,
            "from": "2031-11-01",
            "to": "2031-12-01",
        }
        self.told(
            "editor",
            f"INSERT INTO market_data.custom_curves VALUES('{self.catalog}','{curve}','synthetic_hub_{market.lower()}');"
            "INSERT INTO market_data.custom_curve_versions(catalog_id,curve_id,version,generation,state,name,output_node,engine_version,layout) "
            f"VALUES({version},1,'draft','Synthetic hub {market}','result','custom_curve_recipe_v2','{{}}');"
            f"INSERT INTO market_data.custom_curve_nodes VALUES({version},'peak','source','{{}}'),({version},'off','source','{{}}'),"
            f"({version},'hours','power_intervals',{_text(hours)}),({version},'result','output','{{}}');"
            f"INSERT INTO market_data.custom_curve_node_power_intervals VALUES({version},'hours','{self.catalog}','{product}',1,"
            f"'{m['referenceCatalogId']}','{m['referenceRevisionId']}','test_hourly_eastern');"
            f"INSERT INTO market_data.custom_curve_edges VALUES({version},'hours','peak','peak'),({version},'hours','offPeak','off'),"
            f"({version},'result','values','hours');"
            f"INSERT INTO market_data.custom_curve_node_sources VALUES({version},'peak',{source},'test_power_peak_product_monthly'),"
            f"({version},'off',{source},'test_power_offpeak_product_monthly');",
        )
        owner = {
            "kind": "custom_curve",
            "catalogId": self.catalog,
            "curveId": curve,
            "version": 1,
        }
        shock = {"basis": "absolute", "amount": "0.01", "ticks": None}
        self.told(
            "approver",
            f"SELECT security.publish_custom_curve('{self.catalog}','{curve}',1,1);"
            f"SELECT security.publish_curve_shock_default('{self.catalog}',{_text(owner)},{_text(shock)},'{uuid4()}');",
        )
        return curve

    def assign(self, market: str, curve: str, request: str) -> dict[str, Any]:
        """Assign the curve to the hub as the market's price."""
        contract = {
            "policy": "complete_effective_timeline_v1",
            "reason": "Synthetic hub price",
            "segments": [
                {
                    "effectiveFrom": "2020-01-01",
                    "effectiveTo": "2032-01-01",
                    "version": 1,
                    "outputNode": "result",
                }
            ],
        }
        return json.loads(
            self.told(
                "approver",
                f"SELECT security.publish_power_location('{self.catalog}','{self.manifest['revisionId']}','{HUB}','{market}','{FROM}','{TO}',"
                f"'{curve}','{request}','follow_location_activation_v1',{_text(contract)})::text;",
            )
        )

    def _stand_in_schedules(self, operation: str, sides: int) -> str:
        """Stage a stand-in schedule for each side, which only the application can generate.

        These checks read the contract's stored terms and never its schedule, so the booking's transaction skips the
        triggers that require a generated one. The application's own check prices the stored schedules.
        """
        m, held = self.manifest, f"'{self.catalog}'"
        statements = [
            "SET LOCAL session_replication_role=replica;",
            (
                "INSERT INTO trading.side_schedule_requests(catalog_id,request_id,actor_id,command_hash,permission) "
                f"SELECT {held},'{operation}',principal_id,sha256('{operation}'),'BookTrade' FROM security.identity_bindings WHERE subject='trader';"
            ),
        ]
        for slot in range(sides):
            side, schedule = str(uuid4()), str(uuid4())
            statements.append(
                f"INSERT INTO trading.sides VALUES({held},'{side}','power','{m['revisionId']}','{m['referenceCatalogId']}',"
                f"'{m['referenceRevisionId']}','stand_in_{side}','',sha256('{side}'));"
                f"INSERT INTO trading.side_schedules VALUES({held},'{schedule}','{side}','{operation}','side_schedule_blocks_v2',"
                f"'whole_term_side_blocks_v3',sha256('{schedule}'),1,0,0,1,0,0);"
                f"INSERT INTO trading.side_schedule_seals(catalog_id,schedule_id,content_hash) VALUES({held},'{schedule}',sha256('{schedule}'));"
                f"INSERT INTO trading.side_schedule_request_items VALUES({held},'{operation}',{slot},'{schedule}');"
            )
        return "".join(statements)

    def booked(self, operation: str, market: str | None = None) -> dict[str, Any]:
        """Book one megawatt for November, naming the market where one is given."""
        terms = profile_terms(self.manifest)
        if market is not None:
            terms["memberships"][0]["side"]["market"] = market
        at = "2020-12-15T16:00:00Z"
        payload = {
            "snapshotId": "00000000-0000-0000-0000-000000000581",
            "action": "booked",
            "tradeId": None,
            "expectedRevision": None,
            "bookId": "d1000000-0000-0000-0000-000000000001",
            "valuationAt": at,
            "effectiveAt": at,
            "boundaryAt": None,
            "coverageFrom": FROM,
            "coverageTo": TO,
            "quantity": "1",
            "reason": "Synthetic hub delivery",
            "memo": "",
            "booking": trade_booking(),
            "terms": terms,
        }
        staged = (
            self.query(
                f"SELECT count(*) FROM trading.side_schedule_requests WHERE request_id='{operation}';"
            )
            != "0"
        )
        setup = (
            ""
            if staged
            else self._stand_in_schedules(operation, len(terms["memberships"]))
        )
        return json.loads(
            self.told(
                "trader",
                f"SELECT security.save_ppa_booking('{self.catalog}','{operation}',{_text(payload)})::text;",
                setup,
            )
        )

    def terms(self, booked: dict[str, Any]) -> dict[str, Any]:
        """Return the trade's retained terms."""
        instrument = booked["bindings"][0]["instrumentId"]
        return json.loads(
            self.told(
                "trader",
                f"SELECT security.read_ppa_terms('{self.catalog}','{instrument}')::text;",
            )
        )["terms"]

    def prices(self, *demanded: str | None) -> list[tuple[str, str]]:
        """Return the (market, curve) that price November at the hub for deliveries naming each market, or none."""
        demands = [
            {"location": HUB, "from": FROM, "to": TO}
            | ({} if market is None else {"market": market})
            for market in demanded
        ]
        rows = self.told(
            "trader",
            f"SELECT security.resolve_operation_context('{self.catalog}','2020-12-15',NULL) AS context \\gset\n"
            "SELECT coalesce(jsonb_agg(jsonb_build_array(r->>'market',r->>'curve_id') ORDER BY r->>'market'),'[]')::text AS priced "
            f"FROM security.read_power_locations('{self.catalog}','{self.manifest['revisionId']}',:'context',{_text(demands)}) r \\gset\n"
            "SELECT security.finish_operation_read() \\g /dev/null\nSELECT :'priced';",
        )
        return [(market, curve) for market, curve in json.loads(rows)]

    def recorded(self) -> dict[str, Any]:
        """Return the assignments, their requests and the contracts' sides as stored, without what the migration adds."""
        return json.loads(
            self.query(
                "SELECT jsonb_build_object("
                "'assignments',(SELECT jsonb_agg(to_jsonb(b)-'prices_unnamed' ORDER BY b.curve_id) FROM market_data.power_location_graph_bindings b),"
                "'requests',(SELECT jsonb_agg(to_jsonb(r)-'curve_id' ORDER BY r.request_id) FROM market_data.power_location_binding_requests r),"
                "'sides',(SELECT jsonb_agg(to_jsonb(s)-'market' ORDER BY s.id) FROM trading.ppa_sides s),"
                "'trades',(SELECT jsonb_agg(to_jsonb(t) ORDER BY t.trade_id,t.revision) FROM trading.ppa_trade_revisions t))::text;"
            )
        )


def _functions(query: Query) -> list[Any]:
    """Return everything about the changed functions except their bodies."""
    return [
        json.loads(
            query(
                "SELECT jsonb_build_array(p.proowner::regrole::text,p.proacl::text[],p.prosecdef,p.proconfig,p.provolatile,p.proargnames,"
                f"p.prorettype::regtype::text)::text FROM pg_proc p WHERE p.oid='{name}'::regprocedure;"
            )
        )
        for name in FUNCTIONS
    ]


def qualification() -> None:
    """Assign a curve and book a trade before 0584, and reconcile and extend them after."""
    kept: dict[str, Any] = {}

    def before(query: Query, migration: Path) -> None:
        if migration.name != MIGRATION:
            return
        hub = Hub(query, migration.parents[2])
        day_ahead, request, operation = hub.curve("DA"), str(uuid4()), str(uuid4())
        assigned = hub.assign("DA", day_ahead, request)
        trade = hub.booked(operation)
        assert hub.prices(None) == [("DA", day_ahead)]
        real_time = hub.curve("RT")
        # Until the migration a second market is refused, and so is a contract that names one.
        refused(
            lambda: hub.assign("RT", real_time, str(uuid4())), "power_location_conflict"
        )
        refused(lambda: hub.booked(str(uuid4()), "RT"), "ppa_input")
        # A function changed locally is refused, not replaced.
        body = migration.read_text().split("BEGIN;", 1)[1].rsplit("COMMIT;", 1)[0]
        refused(
            lambda: query(
                f"BEGIN;ALTER FUNCTION {FUNCTIONS[1]} STABLE;{body}ROLLBACK;"
            ),
            f"power_location_markets: unexpected helper {FUNCTIONS[1]}",
        )
        kept.update(
            hub=hub,
            day_ahead=day_ahead,
            real_time=real_time,
            request=request,
            operation=operation,
            assigned=assigned,
            trade=trade,
            terms=hub.terms(trade),
            recorded=hub.recorded(),
            functions=_functions(query),
        )

    def after(query: Query, _: dict[str, Any]) -> None:
        hub, day_ahead, real_time = kept["hub"], kept["day_ahead"], kept["real_time"]
        hub.query = query
        assert hub.recorded() == kept["recorded"], (
            "The migration changed a recorded fact."
        )
        assert _functions(query) == kept["functions"], (
            "The migration changed a function's ownership or settings."
        )
        assert (
            query(
                "SELECT bool_and(prices_unnamed) FROM market_data.power_location_graph_bindings;"
            )
            == "t"
        )
        assert hub.terms(kept["trade"]) == kept["terms"]
        assert hub.prices(None) == hub.prices("DA") == [("DA", day_ahead)]
        assert hub.prices("RT") == []
        # Retried commands return their first outcomes.
        assert hub.assign("DA", day_ahead, kept["request"]) == kept["assigned"]
        assert hub.booked(kept["operation"]) == kept["trade"]
        hub.assign("RT", real_time, str(uuid4()))
        assert hub.prices(None) == [("DA", day_ahead)]
        assert hub.prices("RT") == [("RT", real_time)]
        assert hub.prices(None, "DA", "RT") == [("DA", day_ahead), ("RT", real_time)]
        refused(lambda: hub.prices("XX"), "power_location_input")
        refused(
            lambda: hub.assign("RT", day_ahead, str(uuid4())), "power_location_conflict"
        )
        named = hub.booked(str(uuid4()), "RT")
        assert hub.terms(named)["memberships"][0]["side"]["market"] == "RT"
        versions = query(
            "SELECT string_agg(DISTINCT coalesce(market,'none')||' '||definition_version,',') FROM trading.ppa_sides WHERE kind='energy';"
        )
        assert versions == "RT power_physical_side_v4,none power_physical_side_v3", (
            versions
        )
        assert hub.terms(kept["trade"]) == kept["terms"]
        for market in ("XX", ""):
            refused(lambda market=market: hub.booked(str(uuid4()), market), "ppa_input")
        print(
            "PASS power location markets upgrade: the assignment, its request, the trade and its price are unchanged; the hub takes a "
            "real-time curve; the older trade keeps its day-ahead one; retries keep their first outcomes; a new trade names its market"
        )

    main(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _root: ("", "", "", {}),
        through_migration="0584",
    )


if __name__ == "__main__":
    qualification()
