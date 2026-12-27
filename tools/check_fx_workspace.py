"""End-to-end live HTTP API + PostgreSQL verification for the FX Markets workspace, FX reporting blotter/risk, and sub-unit conversion."""

import json
import time
from collections.abc import Callable
from datetime import datetime
from decimal import ROUND_HALF_EVEN, Decimal, localcontext
from fractions import Fraction
from pathlib import Path
from typing import Any
from urllib.parse import quote
from uuid import uuid4

from assistant_context import Contexts
from preview_client import PreviewClient, initial_frame
from preview_fixture import fixture as preview_fixture
from preview_fixture import futures_brokers, trade_booking
from synthetic_side_calendars import all_dates_policy


# The supported FX reporting leaf policy, which every FX workspace read states and money calculations name (D648).
NUMERICAL_POLICY = "fx_reporting_leaf_half_even_18_v1"


def prepare(market: str, manifest: dict[str, Any]) -> str:
    """Inject the synthetic market definitions the FX workspace checks need.

    These are EUR/GBP/CAD currencies, an alternate USD rate curve, a synthetic EUR gas forward curve, and a synthetic
    EUR/USD covered interest parity FX curve with its EUR rate curve, marked at the 2020-12-18 frame, and spot fixing series.
    """
    catalog = manifest["catalogId"]
    def_rev = manifest["revisionId"]
    ref_cat = manifest["referenceCatalogId"]
    ref_rev = manifest["referenceRevisionId"]
    ref_pair = f"'{ref_cat}','{ref_rev}'"
    extra_ref_sql = (
        "INSERT INTO ref_data.currencies(catalog_id,revision_id,code,display_code,name,display_minor_units) VALUES "
        f"('{ref_cat}','{ref_rev}','eur','EUR','Synthetic Euro',2),"
        f"('{ref_cat}','{ref_rev}','gbp','GBP','Synthetic Pound Sterling',2),"
        f"('{ref_cat}','{ref_rev}','cad','CAD','Synthetic Canadian Dollar',2) "
        "ON CONFLICT DO NOTHING;\n"
        "INSERT INTO ref_data.quote_specifications "
        "SELECT (jsonb_populate_record(NULL::ref_data.quote_specifications,"
        "row_to_json(q)::jsonb || jsonb_build_object("
        "'code','test_eur_gas_outright','currency_code','eur','multiplier',1))).* "
        "FROM ref_data.quote_specifications q "
        f"WHERE (q.catalog_id,q.revision_id,q.code)=({ref_pair},'test_gas_outright');\n"
        "INSERT INTO ref_data.price_index_definitions "
        "SELECT (jsonb_populate_record(NULL::ref_data.price_index_definitions,"
        "row_to_json(p)::jsonb || jsonb_build_object("
        "'code','test_eur_gas_index','currency_code','eur','quote_multiplier',1))).* "
        "FROM ref_data.price_index_definitions p "
        f"WHERE (p.catalog_id,p.revision_id,p.code)=({ref_pair},'test_price');\n"
        "INSERT INTO ref_data.settlement_targets(catalog_id,revision_id,code,kind,index_a_code,index_b_code) "
        f"VALUES ({ref_pair},'test_eur_gas_target','index','test_eur_gas_index',NULL);\n"
        # An FX spot fixing is a strictly positive dimensionless rate.
        f"INSERT INTO ref_data.value_specifications VALUES ({ref_pair},'test_fx_rate','dimensionless',NULL,NULL,0.000001,1000);\n"
    )
    from rate_curve_fixture import dated_curve

    alt_pillars = ["2021-01-18", "2021-06-18", "2021-12-18"]
    alt_series = [f"90000000-0000-0000-0000-00000000090{i}" for i in range(3)]
    alt_series_sql = "\n".join(
        f"INSERT INTO market_data.series VALUES('{catalog}','{def_rev}','{sid}','zero_rate_alt_{i}',{ref_pair},NULL,NULL,'test_zero_rate');"
        for i, sid in enumerate(alt_series)
    )
    eur_cid = "90000000-0000-0000-0000-000000000951"
    eur_sid = "90000000-0000-0000-0000-000000000952"
    eur_oid = "90000000-0000-0000-0000-000000000953"
    eur_curve_sql = (
        "INSERT INTO market_data.curves(catalog_id,revision_id,code,reference_catalog_id,reference_revision_id,"
        "commodity_code,location_code,quote_code,profile_code,settlement_target_code,rule,direct_source_code,direct_role,name) "
        f"VALUES ('{catalog}','{def_rev}','eur_gas_forward',{ref_pair},"
        "'test_gas','test_hub_a','test_eur_gas_outright','test_uniform','test_eur_gas_target','direct','fixture','trader_mark','Synthetic EUR gas forwards');\n"
        f"INSERT INTO market_data.contracts VALUES ('{catalog}','{def_rev}','{eur_cid}',{ref_pair},"
        "'forward','2021-01-01','2021-02-01','2020-12-29 20:00:00+00',NULL);\n"
        f"INSERT INTO market_data.curve_members VALUES ('{catalog}','{def_rev}','eur_gas_forward','{eur_cid}',0);\n"
        f"INSERT INTO market_data.series VALUES ('{catalog}','{def_rev}','{eur_sid}','eur_gas_forward_jan21',{ref_pair},'{eur_cid}','test_eur_gas_outright',NULL);\n"
    )
    eur_rate_pillars = ["2021-01-18", "2021-06-18", "2021-12-18"]
    eur_rate_series = [f"90000000-0000-0000-0000-00000000091{i}" for i in range(3)]
    eur_rate_obs = [f"90000000-0000-0000-0000-00000000092{i}" for i in range(3)]
    eur_rate_series_sql = "\n".join(
        f"INSERT INTO market_data.series VALUES('{catalog}','{def_rev}','{sid}','zero_rate_eur_{i}',{ref_pair},NULL,NULL,'test_zero_rate');"
        for i, sid in enumerate(eur_rate_series)
    )
    # A synthetic EUR/USD covered interest parity curve: London 16:00 fixings
    # released at 16:05, spot two London business days on, settled on New York days.
    # The discount-default upgrade check (tools/check_discount_default_upgrade.py) loads this
    # fixture into schemas that predate FX curves (0462).
    fx_spot_series = "90000000-0000-0000-0000-000000000960"
    fx_curve_sql = (
        f"INSERT INTO market_data.series VALUES('{catalog}','{def_rev}','{fx_spot_series}','fx_eur_usd_spot',{ref_pair},NULL,NULL,'test_fx_rate');\n"
        "DO $fx_curve$ BEGIN IF to_regclass('market_data.fx_curves') IS NOT NULL THEN\n"
        "INSERT INTO market_data.fx_curves(catalog_id,revision_id,code,reference_catalog_id,reference_revision_id,"
        "base_currency_code,quote_currency_code,spot_series_id,source_code,base_rate_curve_code,quote_rate_curve_code,"
        "publication_calendar_code,counting_calendar_code,value_calendar_code,source_clock_code,settlement_clock_code,"
        "anchor_time,release_time,settlement_time,spot_lag,basis_policy,bundle_policy,fixing_policy,carry_policy,"
        f"settlement_policy,date_policy) VALUES ('{catalog}','{def_rev}','fx_eur_usd',{ref_pair},'eur','usd',"
        f"'{fx_spot_series}','fixture','interest_rates_eur','interest_rates','test_london_days','test_london_days',"
        "'test_new_york_days','test_london_clock','test_new_york_clock','16:00','16:05','17:00',2,"
        "'fx_zero_basis_covered_interest_parity_v1','fx_same_anchor_bundle_v1','fx_scheduled_final_mid_v1',"
        "'fx_scheduled_gap_frozen_curves_v1','fx_local_days_usd_value_date_v1','fx_source_local_date_explicit_spot_time_v1');\n"
        "END IF; END $fx_curve$;\n"
    )
    eur_obs_sql = (
        f"\nINSERT INTO market_data.observations VALUES ('{catalog}','{eur_oid}','{def_rev}','{eur_sid}',{ref_pair},"
        "'fixture','eur_gas_jan21_obs','1','trader_mark','final','2020-12-18 16:00:00+00','2020-12-18 16:00:00+00',4.00,NULL);\n"
    ) + "".join(
        f"INSERT INTO market_data.observations VALUES ('{catalog}','{oid}','{def_rev}','{sid}',{ref_pair},"
        f"'fixture','eur_zero_rate_{i}','1','parameter','final','2020-12-18 16:00:00+00','2020-12-18 16:00:00+00',{rate},NULL);\n"
        for i, (sid, oid, rate) in enumerate(
            zip(eur_rate_series, eur_rate_obs, ("0.01", "0.012", "0.015"))
        )
    )
    for frame in manifest["frames"]:
        if str(frame["at"]).startswith("2020-12-18"):
            frame["observationIds"] = [*frame["observationIds"], eur_oid, *eur_rate_obs]
            frame["curveContracts"] = {
                **frame["curveContracts"],
                "eur_gas_forward": [eur_cid],
            }
    extra_market_sql = (
        alt_series_sql
        + "\n"
        + dated_curve(
            catalog,
            def_rev,
            ref_pair,
            "interest_rates_alt",
            "Alternate USD rates",
            alt_pillars,
            alt_series,
            currency="usd",
            source="fixture",
            interest_rate="test_interest",
            named=True,
        )
        + "\n"
        + eur_rate_series_sql
        + "\n"
        + dated_curve(
            catalog,
            def_rev,
            ref_pair,
            "interest_rates_eur",
            "Synthetic EUR rates",
            eur_rate_pillars,
            eur_rate_series,
            currency="eur",
            source="fixture",
            interest_rate=None,
        )
        + "\n"
        + eur_curve_sql
        + fx_curve_sql
    )
    assert "UPDATE ref_data.revisions SET" in market
    assert "UPDATE market_data.revisions SET" in market
    market = market.replace(
        "UPDATE ref_data.revisions SET",
        extra_ref_sql + "UPDATE ref_data.revisions SET",
        1,
    )
    market = market.replace(
        "UPDATE market_data.revisions SET",
        extra_market_sql + "UPDATE market_data.revisions SET",
        1,
    )
    if market.rstrip().endswith("COMMIT;"):
        head, sep, tail = market.rpartition("COMMIT;")
        return head + eur_obs_sql + sep + tail
    return market + eur_obs_sql


def check_reporting_default(
    viewer: PreviewClient,
    editor: PreviewClient,
    outsider: PreviewClient,
    table_id: str,
    workspace: str,
    cutoffs: tuple[str, str],
    contexts: Contexts,
    catalog: str,
) -> None:
    """Verify each person's default reporting currency and FX table (D644).

    The default is the person's own, names a currency and an FX table of the catalog, and is replaced or cleared by a
    later choice. The FX workspace read states it with the revision of the table in force in that read's view (D647).
    Saving the choice already saved changes nothing. A person who cannot read market data, an agent acting under a
    delegation and a request that does not state both members are refused.

    Args:
        viewer: A reader of market data, who saves a default.
        editor: Another person, whose default stays their own.
        outsider: A person without market data access.
        table_id: An FX table with two revisions.
        workspace: The FX workspace read at current knowledge.
        cutoffs: A knowledge cutoff before the table existed, then one that knows its first revision only.
        contexts: Binds request contexts in the disposable database, and runs SQL against it.
        catalog: The market catalog of the table.
    """
    query = contexts.query

    def stored() -> list[str]:
        rows = query(
            "SELECT currency_code||' '||fx_table_id||' '||chosen_at FROM presentation.reporting_fx_choices ORDER BY 1"
        )
        return [row for row in rows.splitlines() if row.strip()]

    def shown(client: PreviewClient, known_at: str | None = None) -> Any:
        cutoff = (
            ""
            if known_at is None
            else f"&knowledgeMode=at&knownAt={quote(known_at, safe='')}"
        )
        return client.call(workspace + cutoff)["reportingDefault"]

    def save(
        client: PreviewClient, body: dict[str, Any], request: str | None = None
    ) -> Any:
        """Save a choice as a new request, or as the request named."""
        return client.call(
            "fx/reporting-default", {"requestId": request or str(uuid4()), **body}
        )

    def receipts() -> int:
        return int(
            query("SELECT count(*) FROM presentation.reporting_fx_choice_requests;")
        )

    assert shown(viewer) is None
    assert stored() == []

    usd = {"currency": "usd", "tableId": table_id}
    assert save(viewer, usd) == {"default": usd}
    assert shown(viewer) == {**usd, "revision": 2, "unavailable": None}
    assert shown(viewer, cutoffs[1]) == {**usd, "revision": 1, "unavailable": None}
    assert shown(viewer, cutoffs[0]) == {
        **usd,
        "revision": None,
        "unavailable": "table",
    }
    assert shown(editor) is None, "A default is each person's own."
    first = stored()
    assert len(first) == 1 and first[0].startswith(f"usd {table_id} "), first

    assert save(viewer, usd) == {"default": usd}
    assert stored() == first, "Saving the default already saved must change nothing."

    eur = {"currency": "eur", "tableId": table_id}
    retried = str(uuid4())
    assert save(viewer, eur, retried) == {"default": eur}
    replaced = stored()
    assert len(replaced) == 1 and replaced[0].startswith(f"eur {table_id} "), replaced
    # A retried request receives its first outcome and changes nothing; its identity cannot name another choice (D238).
    assert save(viewer, eur, retried) == {"default": eur}
    assert stored() == replaced
    conflict = viewer.call(
        "fx/reporting-default",
        {"requestId": retried, **usd},
        expected=409,
    )
    assert conflict["code"] == "fx_reporting_default_request_conflict", conflict
    assert "_" not in conflict["message"], conflict
    assert stored() == replaced
    recorded = receipts()

    refusals = [
        ({"currency": "eur", "tableId": str(uuid4())}, "fx_reporting_default_table"),
        ({"currency": "zzz", "tableId": table_id}, "fx_reporting_default_currency"),
        ({"currency": "eur", "tableId": None}, "fx_reporting_default_input"),
        ({"currency": None, "tableId": table_id}, "fx_reporting_default_input"),
    ]
    refusals.append(
        (
            {"requestId": "00000000-0000-0000-0000-000000000000", **eur},
            "fx_reporting_default_input",
        )
    )
    for body, code in refusals:
        refused = viewer.call(
            "fx/reporting-default", {"requestId": str(uuid4()), **body}, expected=422
        )
        assert refused["code"] == code, (body, refused)
        assert "_" not in refused["message"], refused
    # A request states both members, as a value or as null, and nothing else: an omitted one is not read as a clear.
    for body in (
        {},
        {"currency": "eur"},
        {"tableId": table_id},
        {**eur, "revision": 2},
    ):
        viewer.call(
            "fx/reporting-default", {"requestId": str(uuid4()), **body}, expected=400
        )
    viewer.call("fx/reporting-default", eur, expected=400)
    outsider.call(
        "fx/reporting-default", {"requestId": str(uuid4()), **eur}, expected=403
    )
    outsider.call(workspace, expected=403)
    # An agent acting under a delegation is not a person choosing for themselves: it saves none and reads none.
    contexts.delegated_agent(
        "DO $$ BEGIN "
        f"PERFORM security.choose_reporting_fx('{catalog}','{uuid4()}','eur','{table_id}'); "
        "RAISE EXCEPTION 'An agent saved a default reporting currency'; "
        "EXCEPTION WHEN insufficient_privilege THEN "
        "IF SQLERRM<>'An active human request is required' THEN RAISE; END IF; END $$;\n"
        "DO $$ BEGIN "
        f"IF security.reporting_fx_choice('{catalog}')<>'{{\"default\":null}}'::jsonb "
        "THEN RAISE EXCEPTION 'An agent read a default reporting currency'; END IF; END $$;"
    )
    assert stored() == replaced, (
        "A refused choice must leave the saved default as it was."
    )
    assert receipts() == recorded, "A refused request records no outcome."
    assert shown(viewer) == {**eur, "revision": 2, "unavailable": None}

    cleared = {"currency": None, "tableId": None}
    assert save(viewer, cleared) == {"default": None}
    assert save(viewer, cleared) == {"default": None}
    assert shown(viewer) is None
    assert stored() == []
    # The earlier request retried after the clear returns its own outcome and does not save its choice again.
    assert save(viewer, eur, retried) == {"default": eur}
    assert stored() == []

    assert save(editor, usd) == {"default": usd}
    assert shown(viewer) is None, "A default is each person's own."
    assert save(editor, cleared) == {"default": None}
    print(
        "PASS reporting FX default HTTP (D644, D647): each person saves, replaces and clears their own default "
        "reporting currency and FX table; the FX workspace states it with the table revision in force in its view, or "
        "that the table has none there; the saved choice saved again changes nothing; a retried request returns "
        "its first outcome and saves nothing, also after a later clear, and its identity cannot name another choice; "
        "a missing or nil request identity, an unknown table, an "
        "undefined currency, a half-stated choice, a request that omits a member or adds one, a person without "
        "market data access and an agent under a delegation are refused and leave it as it was",
        flush=True,
    )


def check_fx_function_security(query: Callable[[str], str]) -> None:
    """Check the owner, definer rights and grants of the reporting default and FX table functions (D644, D647)."""
    # Signature: (definer rights, granted to the runtime). Every one is owned by the security owner and never PUBLIC.
    expected = {
        "security.reporting_fx_choice(uuid)": (True, True),
        "security.choose_reporting_fx(uuid,uuid,text,uuid)": (True, True),
        "security.read_fx_tables(uuid,uuid,timestamp with time zone)": (True, True),
        "security.fx_table_standings(uuid,uuid,timestamp with time zone)": (
            False,
            False,
        ),
        "risk.retain_fx_tables()": (True, False),
    }
    for signature, (definer, runtime) in expected.items():
        row = query(
            "SELECT pg_get_userbyid(p.proowner)||' '||p.prosecdef||' '"
            "||has_function_privilege('openetrm_runtime',p.oid,'EXECUTE')||' '"
            "||EXISTS(SELECT 1 FROM aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a "
            "WHERE a.grantee=0 AND a.privilege_type='EXECUTE') "
            f"FROM pg_proc p WHERE p.oid='{signature}'::regprocedure;"
        )
        assert (
            row
            == f"openetrm_security_owner {str(definer).lower()} {str(runtime).lower()} false"
        ), (
            signature,
            row,
        )
    assert (
        query("SELECT to_regprocedure('security.read_fx_tables(uuid,uuid)') IS NULL;")
        == "t"
    ), "The two-argument FX table read was replaced (D647) and must not remain."
    print(
        "PASS FX function security (D644, D647): the reporting default, FX table read, standing and job pin functions "
        "are owned by the security owner, run with the stated rights, are executable by the runtime only where it "
        "calls them and never by PUBLIC; the two-argument FX table read no longer exists",
        flush=True,
    )


def check_translated_pnl(
    url: str,
    trader: PreviewClient,
    editor: PreviewClient,
    frame: dict[str, Any],
    book: str,
    context: dict[str, Any],
    table_request: dict[str, Any],
    reporting_fx: dict[str, Any],
) -> None:
    """Run Trading P&L with a table FX selection against the database (D608).

    A USD swap held over two closes is reported in EUR from a table holding one EUR/USD rate for each close's day. Each
    expected amount is the native amount divided by that day's rate and rounded once, independently of the application.
    """

    def translated(native: dict[str, Any], rate: str) -> Decimal:
        with localcontext() as exact:
            exact.prec = 80
            return (Decimal(native["amount"]) / Decimal(rate)).quantize(
                Decimal("1e-18"), rounding=ROUND_HALF_EVEN
            )

    def amount(money: dict[str, Any]) -> Decimal:
        return Decimal(money["amount"])

    risk = PreviewClient(url)
    risk.bootstrap()
    risk.call("profile", {"profile": "risk"})
    policies = risk.call("portfolio/pnl/policies")
    workspace = risk.call("workspace")
    prior = max(
        (
            f
            for f in workspace["frames"]
            if f["id"] in workspace["initialFrameIds"] and f["at"] < frame["at"]
        ),
        key=lambda f: f["at"],
    )
    assert tuple(datetime.fromisoformat(f["at"]) for f in (prior, frame)) == tuple(
        datetime.fromisoformat(at)
        for at in ("2020-12-17T16:00:00Z", "2020-12-18T16:00:00Z")
    ), (
        prior["at"],
        frame["at"],
    )

    swaps = {**context, "convention": "independent_side_financial_swap_v2"}
    offer = trader.call("swaps/catalog", swaps)
    index = min(
        (
            i
            for i in offer["indices"]
            if i["commodity"] == "test_gas"
            and i["currencyCode"] == "usd"
            and "monthly_index_price" in i["averaging"]
        ),
        key=lambda i: i["curve"],
    )
    january = {
        "deliveryFrom": "2021-01-01",
        "deliveryTo": "2021-02-01",
        "currency": index["currencyCode"],
    }
    monthly = {
        "frequency": "monthly",
        "adjustment": "unadjusted",
        "calendar": None,
        "implementation": "monthly_payment_date_rules_v1",
    }
    swap = trader.call(
        "swaps/book",
        {
            **swaps,
            **trade_booking(),
            "snapshotId": prior["id"],
            "operationId": str(uuid4()),
            "definitionRevisionId": index["definitionRevisionId"],
            "commodity": index["commodity"],
            "bookId": book,
            "quantity": "1000",
            "fixedCoefficient": "-1",
            "discounting": True,
            "fixed": {
                "calendarPolicy": all_dates_policy(observation=False),
                **january,
                "price": "3",
                "paymentSchedule": {
                    **monthly,
                    "rule": "day_of_following_month",
                    "days": None,
                    "dayOfMonth": 18,
                    "dayBasis": None,
                    "shortMonth": "reject",
                },
            },
            "floating": {
                "calendarPolicy": all_dates_policy(observation=True),
                **january,
                "spread": "0",
                "settlement": {
                    "mode": "curve_target",
                    "index": None,
                    "projectionPolicy": None,
                },
                "curve": index["curve"],
                "index": index["index"],
                "resetFrequency": "monthly",
                "averagingMethod": "none",
                "paymentSchedule": {
                    **monthly,
                    "rule": "days_after_period_end",
                    "days": 46,
                    "dayOfMonth": None,
                    "dayBasis": "calendar_days",
                    "shortMonth": None,
                },
            },
        },
    )

    def cutoff() -> str:
        return risk.call(
            "futures/catalog",
            {**context, "convention": "contract_lot_execution_pnl_v2"},
        )["context"]["knownAt"]

    before_table = cutoff()
    time.sleep(0.05)
    table = editor.call(
        "fx/tables/save",
        {
            **table_request,
            "requestId": str(uuid4()),
            "code": "pnl_two_closes",
            "name": "Synthetic FX table for two closes",
            "expectedRevision": 0,
            "spotDate": "2020-12-17",
            "effectiveAt": "2020-12-17T16:00:00Z",
            "reason": "One EUR/USD rate for each close of a translated P&L",
            "entries": [
                {
                    "baseCurrency": "eur",
                    "quoteCurrency": "usd",
                    "valueDate": "2020-12-17",
                    "rate": "1.25",
                    "isSpot": True,
                },
                {
                    "baseCurrency": "eur",
                    "quoteCurrency": "usd",
                    "valueDate": "2020-12-18",
                    "rate": "1.28",
                    "isSpot": False,
                },
            ],
        },
    )
    assert table["revision"] == 1, table
    after_table = cutoff()
    time.sleep(0.05)
    later = cutoff()
    assert before_table < after_table < later, (before_table, after_table, later)

    def endpoint(at: dict[str, Any]) -> dict[str, Any]:
        return {
            "snapshotId": at["id"],
            "convention": "trading_workspace_v1",
            "knowledgeMode": "at",
        }

    two_closes = {
        **reporting_fx,
        "table": {**reporting_fx["table"], "tableId": table["tableId"], "revision": 1},
    }
    request = {
        "opening": endpoint(prior),
        "closing": endpoint(frame),
        "knownAt": later,
        "bookIds": [book],
        "portfolioIds": [],
        "tradeIds": [swap["tradeId"]],
        "accountingPolicy": policies["accounting"],
        "attributionPolicy": policies["attribution"],
        "factorPolicy": policies["factors"],
        "factorBump": policies["factorBump"]["offered"],
        "time": {
            "mode": "opening_to_closing_clock_v1",
            "policy": policies["clockPolicy"],
            "clock": None,
        },
    }

    def body(
        fx: dict[str, Any], opening_known: str | None, closing_known: str
    ) -> dict[str, Any]:
        known = (
            {"knownAt": closing_known}
            if opening_known is None
            else {
                "knownAt": None,
                "knowledge": {
                    "mode": "original_endpoints_v1",
                    "openingKnownAt": opening_known,
                    "closingKnownAt": closing_known,
                },
            }
        )
        return {**request, **known, "fx": fx}

    def run(
        fx: dict[str, Any], opening_known: str | None = None, closing_known: str = later
    ) -> dict[str, Any]:
        return risk.call(
            "portfolio/pnl/run", body(fx, opening_known, closing_known), timeout=300
        )["report"]

    native = risk.call("portfolio/pnl/run", request, timeout=300)["report"]
    values = native["totals"][0]["values"]
    assert native.get("reportingCurrency") is None, native.get("reportingCurrency")
    assert amount(values["openingValue"]) != 0 != amount(values["valueMovement"]), (
        values
    )
    assert all(amount(values[k]) == 0 for k in ("cash", "priorCash", "transfers")), (
        values
    )

    opening = translated(values["openingValue"], "1.25")
    closing = translated(values["closingValue"], "1.28")

    def complete(
        report: dict[str, Any],
        rates: tuple[str, str] = ("1.25", "1.28"),
        corrected: str | None = None,
    ) -> None:
        """The report translates at the opening and closing rates, with the opening corrected to `corrected`."""
        opening = translated(values["openingValue"], rates[0])
        closing = translated(values["closingValue"], rates[1])
        expected = {
            "openingValue": opening,
            "closingValue": closing,
            "valueMovement": closing - opening,
            "cash": Decimal(0),
            "priorCash": Decimal(0),
            "transfers": Decimal(0),
            "economicPnl": closing - opening,
        }
        correction = (
            Decimal(0)
            if corrected is None
            else translated(values["openingValue"], corrected) - opening
        )
        assert report["totals"] == native["totals"], (
            "An FX selection changed a native total."
        )
        fx = report["reportingCurrency"]
        assert (
            fx["policy"],
            fx["numericalPolicy"],
            fx["currencyLabel"],
            fx["totalError"],
        ) == (
            "fx_gross_pnl_translation_v2",
            "fx_reporting_leaf_half_even_18_v1",
            "EUR",
            None,
        ), fx
        (position,) = fx["positions"]
        for stated in (fx["total"], position["values"]):
            assert {k: amount(v) for k, v in stated.items()} == expected, (
                stated,
                expected,
            )
            assert {v["currency"]["code"] for v in stated.values()} == {"eur"}, stated
        for line in (fx["openingFxCorrection"], position["openingFxCorrection"]):
            assert line["errorCode"] is None, line
            assert amount(line["amount"]) == correction, (line, correction)
        assert position["errorCode"] is None and fx["unconvertedPriorFlows"] == [], fx
        bridge = fx["commissionBridge"]
        assert (
            bridge["policy"] == "fx_commission_unpaid_paid_bridge_v2"
            and bridge["rows"] == []
        ), bridge

    def unavailable(report: dict[str, Any], correction: str | None) -> None:
        assert report["totals"] == native["totals"], (
            "A missing FX rate changed a native total."
        )
        fx = report["reportingCurrency"]
        (position,) = fx["positions"]
        assert (fx["total"], fx["totalError"]) == (None, "fx_pnl_incomplete"), fx
        assert (position["values"], position["errorCode"]) == (
            None,
            "fx_rate_missing",
        ), position
        assert fx["unconvertedPriorFlows"] == [], fx["unconvertedPriorFlows"]
        if correction is None:
            assert amount(fx["openingFxCorrection"]["amount"]) == 0, fx[
                "openingFxCorrection"
            ]
        else:
            assert (
                fx["openingFxCorrection"]["amount"],
                fx["openingFxCorrection"]["errorCode"],
            ) == (None, correction), fx["openingFxCorrection"]
            assert position["openingFxCorrection"]["errorCode"] == "fx_rate_missing", (
                position
            )

    # One cutoff, and two cutoffs that both read the selected table revision.
    complete(run(two_closes))
    complete(run(two_closes, opening_known=after_table))
    # The opening cutoff precedes the table: its opening rate is unknown then, and nothing is assumed.
    unavailable(
        run(two_closes, opening_known=before_table), "fx_opening_correction_incomplete"
    )
    # A table with no revision in force at the opening close withholds the opening value; under two cutoffs neither
    # has an opening rate, so its correction is withheld too.
    unavailable(run(reporting_fx), None)
    # The server resolves the selection itself at the run's own closing view, whatever a page resolved (D646, D647):
    # a table its cutoff does not know is missing, and a revision that is not the one in force there is refused,
    # naming the one that is.
    early = risk.call(
        "portfolio/pnl/run",
        {**request, "knownAt": before_table, "fx": two_closes},
        expected=422,
        timeout=300,
    )
    assert early["code"] == "fx_bundle_missing", early
    unrecorded = risk.call(
        "portfolio/pnl/run",
        {
            **request,
            "fx": {**two_closes, "table": {**two_closes["table"], "revision": 2}},
        },
        expected=422,
        timeout=300,
    )
    assert unrecorded["code"] == "fx_table_revision", unrecorded
    assert "revision 1 is" in unrecorded["message"], unrecorded
    # A held currency the selection gives no path for is stated, never converted otherwise or reported native.
    response = risk.call(
        "portfolio/pnl/run",
        {
            **request,
            "fx": {**two_closes, "table": {**two_closes["table"], "paths": []}},
        },
        expected=(200, 422),
        timeout=300,
    )
    if risk.last_status == 422:
        assert response["code"].startswith("fx_"), response
        pathless = response["code"]
    else:
        report = response["report"]
        fx = report["reportingCurrency"]
        assert report["totals"] == native["totals"] and fx is not None, report
        assert fx["total"] is None and fx["totalError"], fx
        assert all(p["values"] is None and p["errorCode"] for p in fx["positions"]), fx
        pathless = fx["totalError"]
    print(
        "PASS Trading P&L reportingFx selection (D646, D647): a table the closing cutoff does not know is refused "
        "(fx_bundle_missing) and a revision not in force there is refused naming the one that is (fx_table_revision); "
        f"a held currency with no path ({pathless}) "
        "is stated, never converted otherwise or reported native",
        flush=True,
    )
    unavailable(
        run(reporting_fx, opening_known=after_table), "fx_opening_correction_incomplete"
    )

    # Revisions known later (D647): a correction of both days effective with the first revision, then a revision
    # effective between the closes. Each endpoint reads the revision in force at its own close under its own cutoff,
    # and the request names the revision in force at the closing view.
    for number, (effective, opening_rate, closing_rate) in enumerate(
        (
            ("2020-12-17T16:00:00Z", "1.24", "1.27"),
            ("2020-12-18T00:00:00Z", "1.20", "1.30"),
        ),
        2,
    ):
        revised = editor.call(
            "fx/tables/save",
            {
                **table_request,
                "requestId": str(uuid4()),
                "code": "pnl_two_closes",
                "name": "Synthetic FX table for two closes",
                "expectedRevision": number - 1,
                "spotDate": "2020-12-17",
                "effectiveAt": effective,
                "reason": f"Revision {number} effective at {effective}",
                "entries": [
                    {
                        "baseCurrency": "eur",
                        "quoteCurrency": "usd",
                        "valueDate": "2020-12-17",
                        "rate": opening_rate,
                        "isSpot": True,
                    },
                    {
                        "baseCurrency": "eur",
                        "quoteCurrency": "usd",
                        "valueDate": "2020-12-18",
                        "rate": closing_rate,
                        "isSpot": False,
                    },
                ],
            },
        )
        assert revised["revision"] == number, revised
    time.sleep(0.05)
    latest = cutoff()
    third = {**two_closes, "table": {**two_closes["table"], "revision": 3}}

    def revisions(report: dict[str, Any]) -> dict[tuple[str, datetime], int]:
        return {
            (
                rate["query"]["at"][:10],
                datetime.fromisoformat(rate["query"]["knownAt"]),
            ): leg["revision"]
            for rate in report["reportingCurrency"]["rates"]
            for leg in rate["legs"]
            if leg["kind"] == "fx_table"
        }

    known = {
        k: datetime.fromisoformat(v)
        for k, v in (("after", after_table), ("latest", latest))
    }
    # One cutoff: the corrected opening rate and the closing rate of the revision effective between the closes.
    one = run(third, closing_known=latest)
    complete(one, ("1.24", "1.30"))
    assert revisions(one) == {
        ("2020-12-17", known["latest"]): 2,
        ("2020-12-18", known["latest"]): 3,
    }, revisions(one)
    # Two cutoffs: the opening keeps the rate its cutoff knew, and the correction known by the closing cutoff is the
    # opening FX correction line.
    two = run(third, opening_known=after_table, closing_known=latest)
    complete(two, ("1.25", "1.30"), corrected="1.24")
    assert revisions(two) == {
        ("2020-12-17", known["after"]): 1,
        ("2020-12-17", known["latest"]): 2,
        ("2020-12-18", known["latest"]): 3,
    }, revisions(two)
    for superseded in (1, 2):
        stale = {**two_closes, "table": {**two_closes["table"], "revision": superseded}}
        refusal = risk.call(
            "portfolio/pnl/run", body(stale, None, latest), expected=422, timeout=300
        )
        assert refusal["code"] == "fx_table_revision", refusal
        assert "revision 3" in refusal["message"].lower(), refusal
    print(
        f"PASS Trading P&L reportingFx HTTP (D608): native {values['openingValue']['amount']} -> {values['closingValue']['amount']} USD "
        f"translated at 1.25 and 1.28 to {opening} -> {closing} EUR under one and two cutoffs; an opening cutoff before the table "
        "and a table with no revision in force at the opening leave native totals and withhold the translated total; with a "
        "correction and a revision effective between the closes known later, each endpoint reads the revision in force at its "
        "own close and cutoff (1.24 and 1.30 under one cutoff; 1.25, corrected to 1.24 on the opening FX correction line, and "
        "1.30 under two), and a request naming a superseded revision is refused (D647)",
        flush=True,
    )


def check_table_in_force(
    clients: dict[str, PreviewClient],
    snap_id: str,
    trading: dict[str, Any],
    table_request: dict[str, Any],
    selections: dict[str, Any],
    contexts: Contexts,
    catalog: str,
) -> None:
    """Every FX page reads the FX table revision in force in its view (D647).

    A table has three revisions known now: the first effective the day before the view's close, the second at the close
    and the third four hours after it. A view valued at the close reads the second only, a view at a knowledge cutoff
    that knew only the first reads the first, and a request without a snapshot, valued at its knowledge cutoff, reads the
    third. Every page refuses another revision and names the one in force, and so does the database when a risk job
    retains one. The database never values a view later than its knowledge cutoff.

    Args:
        clients: Signed-in people by profile: viewer, editor, trader and risk.
        snap_id: The market snapshot valued at 2020-12-18T16:00:00Z.
        trading: The trading context, the futures trade's identity, the blotter view and an FX trade's terms.
        table_request: An FX table save request supplying the reference revision and policies.
        selections: The reporting selection, FX valuation selection, FX-only risk request and FX conversion curve.
        contexts: Binds request contexts in the disposable database, and runs SQL against it.
        catalog: The market catalog the tables are recorded in.
    """
    viewer, editor, trader, risk = (
        clients[k] for k in ("viewer", "editor", "trader", "risk")
    )
    query = contexts.query
    workspace = f"fx/workspace?snapshotId={snap_id}"
    frame_at = next(
        f["at"] for f in viewer.call("workspace")["frames"] if f["id"] == snap_id
    )
    assert datetime.fromisoformat(frame_at) == datetime.fromisoformat(
        "2020-12-18T16:00:00Z"
    ), frame_at

    def entries(spot: str, forward: str) -> list[dict[str, Any]]:
        return [
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "valueDate": "2020-12-18",
                "rate": spot,
                "isSpot": True,
            },
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "valueDate": "2021-06-18",
                "rate": forward,
                "isSpot": False,
            },
        ]

    def cutoff() -> str:
        time.sleep(0.05)
        known = viewer.call(workspace)["context"]["knownAt"]
        time.sleep(0.05)
        return known

    revisions = (
        ("2020-12-17T16:00:00Z", "1.10", "1.12"),
        ("2020-12-18T16:00:00Z", "1.30", "1.32"),
        ("2020-12-18T20:00:00Z", "1.50", "1.52"),
    )
    cutoffs = []
    for number, (effective, spot, forward) in enumerate(revisions, 1):
        saved = editor.call(
            "fx/tables/save",
            {
                **table_request,
                "requestId": str(uuid4()),
                "code": "desk_fx_slice",
                "name": "Synthetic FX table in force by effective time",
                "expectedRevision": number - 1,
                "spotDate": "2020-12-18",
                "effectiveAt": effective,
                "reason": f"Revision {number} effective at {effective}",
                "entries": entries(spot, forward),
            },
        )
        assert saved["revision"] == number, saved
        cutoffs.append(cutoff())
    table_id = saved["tableId"]

    def standing(known_at: str | None = None) -> dict[int, str]:
        cut = (
            ""
            if known_at is None
            else f"&knowledgeMode=at&knownAt={quote(known_at, safe='')}"
        )
        listed = viewer.call(workspace + cut)["fxTables"]
        in_force = [t["tableId"] for t in listed if t["standing"] == "in_force"]
        assert len(in_force) == len(set(in_force)), "Two revisions of a table in force"
        return {
            t["revision"]: t["standing"] for t in listed if t["tableId"] == table_id
        }

    assert standing() == {
        1: "superseded",
        2: "in_force",
        3: "effective_later",
    }, standing()
    assert standing(cutoffs[0]) == {1: "in_force"}, standing(cutoffs[0])
    assert standing(cutoffs[1]) == {1: "superseded", 2: "in_force"}

    def refused(
        client: PreviewClient, path: str, body: dict[str, Any], named: int
    ) -> None:
        refusal = client.call(path, body, expected=422)
        assert refusal["code"] == "fx_table_revision", (path, refusal)
        assert f"revision {named}" in refusal["message"].lower(), refusal
        assert "_" not in refusal["message"], refusal

    convert = {
        "tableId": table_id,
        "valueDate": "2020-12-18",
        "sourceCurrency": "eur",
        "targetCurrency": "usd",
        "amount": "1000",
        "numericalPolicy": NUMERICAL_POLICY,
        "useUniqueSuggestedPath": True,
    }
    at_close = {**convert, "snapshotId": snap_id}
    converted = viewer.call("fx/tables/convert", {**at_close, "revision": 2})
    assert Fraction(converted["targetAmount"]) == 1300, converted
    for other in (1, 3):
        refused(viewer, "fx/tables/convert", {**at_close, "revision": other}, 2)
    # A blank effective date is refused as the workspace read refuses it, before the snapshot's date is compared.
    blank_day = {**at_close, "revision": 2, "effectiveOn": " "}
    blank = viewer.call("fx/tables/convert", blank_day, expected=422)
    assert blank["code"] == "temporal_context", blank
    # Without a snapshot the request is valued at its knowledge cutoff, when the third revision is in force.
    current = {**convert, "effectiveOn": "2020-12-18", "knowledgeMode": "current"}
    now = viewer.call("fx/tables/convert", {**current, "revision": 3})
    assert Fraction(now["targetAmount"]) == 1500, now
    refused(viewer, "fx/tables/convert", {**current, "revision": 2}, 3)

    paths = {
        "tableId": table_id,
        "reportingCurrency": "usd",
        "sourceCurrencies": ["eur"],
        "snapshotId": snap_id,
    }
    suggested = viewer.call("fx/tables/paths", {**paths, "revision": 2})
    assert [p["currencyCode"] for p in suggested["pathsByCurrency"]] == ["eur"]
    refused(viewer, "fx/tables/paths", {**paths, "revision": 1}, 2)

    reporting_fx = selections["reportingFx"]
    ref_obj = reporting_fx["currency"]["revision"]
    cash = {
        "tableId": table_id,
        "reportingCurrency": "usd",
        "numericalPolicy": NUMERICAL_POLICY,
        "snapshotId": snap_id,
        "paths": [
            {
                "currency": {"revision": ref_obj, "code": "eur"},
                "legs": [
                    {"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": False}
                ],
            }
        ],
        "items": [
            {
                "id": "eur-future",
                "amount": "1000",
                "currencyCode": "eur",
                "paymentDate": "2021-06-18",
            }
        ],
    }
    (item,) = viewer.call("fx/dated-cash", {**cash, "revision": 2})["items"]
    assert (
        Fraction(item["forwardNominalAmount"]),
        Fraction(item["spotCurrentAmount"]),
    ) == (1320, 1300), item
    refused(viewer, "fx/dated-cash", {**cash, "revision": 3}, 2)

    context = trading["context"]
    fx_trades = {**context, "convention": "fx_trade_v1"}
    ticket = trader.call("fx/trades/catalog", {"context": fx_trades})
    offered = [t["revision"] for t in ticket["fxTables"] if t["tableId"] == table_id]
    assert offered == [2], offered

    fx_valuation = {**selections["fxValuation"], "tableId": table_id}
    preview = {"context": fx_trades, "terms": trading["fxForward"]}
    # Undiscounted spot PV of buying 1,000,000 EUR at 1.20 against the in-force spot 1.30.
    previewed = trader.call(
        "fx/trades/preview", {**preview, "fxValuation": {**fx_valuation, "revision": 2}}
    )
    assert Fraction(previewed["valuation"]["presentValue"]) == 100000, previewed
    refused(
        trader,
        "fx/trades/preview",
        {**preview, "fxValuation": {**fx_valuation, "revision": 1}},
        2,
    )

    slice_fx = {**reporting_fx, "table": {**reporting_fx["table"], "tableId": table_id}}
    blotter = {"context": context, "view": trading["blotterView"]}
    translated = trader.call(
        "trading/blotter",
        {
            **blotter,
            "reportingFx": {**slice_fx, "table": {**slice_fx["table"], "revision": 2}},
        },
    )
    (row,) = (
        h for h in translated["holdings"] if h["tradeId"] == trading["futuresTradeId"]
    )
    with localcontext() as exact:
        exact.prec = 80
        expected = (Decimal(row["executionPnl"]) / Decimal("1.30")).quantize(
            Decimal("1e-18"), rounding=ROUND_HALF_EVEN
        )
    assert Decimal(row["reportingExecutionPnl"]) == expected, (row, expected)
    refused(
        trader,
        "trading/blotter",
        {
            **blotter,
            "reportingFx": {**slice_fx, "table": {**slice_fx["table"], "revision": 3}},
        },
        2,
    )
    refused(
        trader,
        "trading/blotter",
        {**blotter, "fxValuation": {**fx_valuation, "revision": 1}},
        2,
    )

    fx_risk = selections["fxRisk"]
    risk_catalog = risk.call(
        "portfolio/risk/catalog",
        {
            "context": context,
            "bookIds": fx_risk["bookIds"],
            "portfolioIds": [],
            "tradeIds": fx_risk["tradeIds"],
            "fxValuation": {**fx_valuation, "revision": 2},
        },
    )
    in_force = {
        **fx_risk,
        "context": {
            **context,
            "knowledgeMode": "retained",
            "contextId": risk_catalog["context"]["contextId"],
        },
        "fxValuation": {**fx_valuation, "revision": 2},
        "reportingFx": {**slice_fx, "table": {**slice_fx["table"], "revision": 2}},
    }
    for stale in (
        {**in_force, "fxValuation": {**fx_valuation, "revision": 1}},
        {
            **in_force,
            "reportingFx": {**slice_fx, "table": {**slice_fx["table"], "revision": 3}},
        },
    ):
        refused(risk, "portfolio/risk", stale, 2)
        refused(
            risk,
            "portfolio/risk/jobs",
            {"requestId": str(uuid4()), "request": stale},
            2,
        )

    # The database refuses a retained job whose pinned table revision is not in force in the job's own view, whatever
    # the application admitted: an accepted job copied with a superseded or an effective-later revision pinned is
    # refused, and its exact copy is admitted.
    queued = risk.call(
        "portfolio/risk/jobs", {"requestId": str(uuid4()), "request": in_force}
    )["id"]

    def revision_id(number: int) -> str:
        return query(
            f"SELECT id FROM market_data.fx_tables WHERE table_id='{table_id}' AND revision={number};"
        ).strip()

    def copy(revision: int, revision_id: str) -> str:
        pins = (
            "(SELECT jsonb_agg(CASE WHEN p->>'purpose'='instrument_fx_v1' "
            f"THEN p||jsonb_build_object('revision',{revision},'tableRevisionId','{revision_id}') ELSE p END "
            "ORDER BY o) FROM jsonb_array_elements(j.frame->'fxTablePins') WITH ORDINALITY x(p,o))"
        )
        return (
            "INSERT INTO risk.jobs SELECT (jsonb_populate_record(NULL::risk.jobs,to_jsonb(j)||jsonb_build_object("
            "'id',gen_random_uuid(),'request_id',gen_random_uuid(),"
            f"'request',jsonb_set(j.request,'{{fxValuation,revision}}','{revision}'),"
            f"'frame',jsonb_set(j.frame,'{{fxTablePins}}',{pins})))).* "
            f"FROM risk.jobs j WHERE j.id='{queued}';"
        )

    second = query(
        f"SELECT table_revision_id FROM risk.job_fx_tables WHERE job_id='{queued}' AND purpose='instrument_fx_v1';"
    ).strip()
    # The copy is written by the database owner under the risk person's bound request context, which records the
    # job's read inputs and is moved to the owner's login so that the context's reads resolve for it.
    bound = (
        "RESET SESSION AUTHORIZATION;\n"
        "UPDATE security.request_contexts c SET runtime_login=session_user,"
        "read_sources=ARRAY[security.coordinates_from_inputs("
        "j.catalog_id,j.input_business_on,j.input_known_at,j.input_system_id,j.input_timeline)] "
        f"FROM risk.jobs j WHERE j.id='{queued}' AND c.id=:'token';\n"
    )

    def written(revision: int, revision_id: str, then: str) -> str:
        return contexts.rolled_back(
            "",
            "risk",
            "human_interactive",
            contexts.workspace,
            "NULL",
            bound + copy(revision, revision_id) + "\n" + then,
        )

    # Only the FX pin admission is checked here; the job's other deferred checks are not under test.
    admit = "SET CONSTRAINTS risk.retained_fx_tables IMMEDIATE;"
    admitted = written(2, second, admit + " SELECT 'admitted';")
    assert "admitted" in admitted, admitted
    for stale in (1, 3):
        try:
            written(stale, revision_id(stale), admit)
        except RuntimeError as error:
            assert "fx_table_revision" in str(error), error
        else:
            raise AssertionError(
                f"A job pinning revision {stale}, not in force in its view, was admitted"
            )

    curve = selections["fxCurve"]

    def convert_node(source: str) -> dict[str, Any]:
        nodes = [
            {**n, "parameters": {**n["parameters"], "fxSource": source}}
            if n["kind"] == "fx_convert"
            else n
            for n in curve["nodes"]
        ]
        return {**curve, "code": "eur_gas_in_force", "nodes": nodes}

    for source in ("desk_fx_slice", "desk_fx_slice@2"):
        (point, *_) = editor.call(
            "custom-curves/preview",
            {"snapshotId": snap_id, "definition": convert_node(source)},
        )["points"]
        price = point["price"]
        # 4.00 EUR/MMBtu at the in-force EUR/USD 1.30.
        assert Fraction(price["numerator"]) / Fraction(
            price["denominator"]
        ) == Fraction(26, 5), (source, point)
    refused(
        editor,
        "custom-curves/preview",
        {"snapshotId": snap_id, "definition": convert_node("desk_fx_slice@1")},
        2,
    )

    chosen = {"currency": "eur", "tableId": table_id}
    assert viewer.call(
        "fx/reporting-default", {"requestId": str(uuid4()), **chosen}
    ) == {"default": chosen}
    for known_at, revision in ((None, 2), (cutoffs[0], 1)):
        cut = (
            ""
            if known_at is None
            else f"&knowledgeMode=at&knownAt={quote(known_at, safe='')}"
        )
        assert viewer.call(workspace + cut)["reportingDefault"] == {
            **chosen,
            "revision": revision,
            "unavailable": None,
        }
    assert viewer.call(
        "fx/reporting-default",
        {"requestId": str(uuid4()), "currency": None, "tableId": None},
    ) == {"default": None}

    # However late the instant the database is asked about, it values no later than the view's knowledge cutoff: a
    # revision known now but effective long after it stays effective later.
    for number, (effective, spot) in enumerate(
        (("2020-12-17T16:00:00Z", "1.10"), ("2199-12-18T16:00:00Z", "1.20")), 1
    ):
        far = editor.call(
            "fx/tables/save",
            {
                **table_request,
                "requestId": str(uuid4()),
                "code": "desk_fx_far",
                "name": "Synthetic FX table with a revision effective far later",
                "expectedRevision": number - 1,
                "spotDate": "2020-12-18",
                "effectiveAt": effective,
                "reason": f"Revision {number} effective at {effective}",
                "entries": entries(spot, spot),
            },
        )
        assert far["revision"] == number, far
    read = contexts.rolled_back(
        "",
        "viewer",
        "human_interactive",
        contexts.workspace,
        "NULL",
        f"SELECT security.read_fx_tables('{catalog}',"
        f"security.resolve_operation_context('{catalog}','2020-12-18',NULL),"
        "'2199-12-31T00:00:00Z'::timestamptz)::text;",
    )
    late = json.loads(read.splitlines()[-1])
    assert [
        (t["revision"], t["standing"]) for t in late if t["tableId"] == far["tableId"]
    ] == [(2, "effective_later"), (1, "in_force")], late
    print(
        "PASS FX table in force (D647): of three revisions effective the day before, at and after the close, a view at "
        "the close reads the second (EUR 1,000 = USD 1,300), a cutoff that knew only the first reads it, and a request "
        "without a snapshot reads the third; conversion, paths, dated cash, the FX trade ticket and preview, the "
        "blotter, Portfolio Risk, risk jobs, curve recipes and the default offer use the revision in force and refuse "
        "another naming it; the database refuses a retained job pinning a superseded or effective-later revision, and "
        "asked about an instant after the knowledge cutoff values at the cutoff",
        flush=True,
    )


def check_scheduled_fx_receipts(
    query: Callable[[str], str],
    manifest: dict[str, Any],
    editor: PreviewClient,
    approver: PreviewClient,
    native_check: Callable[[dict[str, Any]], None],
) -> tuple[str, str, int]:
    """Record a Friday close that retains the scheduled EUR/USD bundle, then check weekend cash receipts against it.

    Returns the recorded close and the session and version that retain the bundle.

    Args:
        query: Runs SQL as the database owner.
        manifest: The preview manifest.
        editor: The demo person who may import observations.
        approver: The demo person who may set currency discount defaults.
        native_check: Runs the native scheduled FX receipt check with its fixture.
    """
    from seed_session_closes import publish_session, record_close

    def_rev = manifest["revisionId"]
    fixing = editor.call(
        "fx/fixings/record",
        {
            "requestId": str(uuid4()),
            "definitionRevisionId": def_rev,
            "curveCode": "fx_eur_usd",
            "anchorAt": "2020-12-18T16:00:00Z",
            "publishedAt": "2020-12-18T16:05:00Z",
            "value": "1.20",
            "sourceEventId": "synthetic-fixing-2020-12-18",
            "sourceRevisionId": "1",
        },
    )
    # The fixing check may already have recorded this release and corrected it; the same fact returns its first release.
    assert fixing["value"] == "1.2" and fixing["correctsObservationId"] is None, fixing
    for currency, curve in (("usd", "interest_rates"), ("eur", "interest_rates_eur")):
        approver.call(
            "fx/currency-discount-defaults",
            {
                "requestId": str(uuid4()),
                "definitionRevisionId": def_rev,
                "currencyCode": currency,
                "curveCode": curve,
                "effectiveAt": "2020-12-18T16:00:00Z",
            },
        )
    (friday,) = [
        f
        for f in manifest["frames"]
        if str(f["at"])[:16].replace(" ", "T") == "2020-12-18T16:00"
    ]
    # A session of its own, so the seeded closes and the frames other checks find stay as they were.
    session, version = "synthetic_fx_receipts_1600", 1
    publish_session(
        query,
        manifest,
        session,
        "Synthetic 16:00 UTC close for scheduled FX receipts",
        [
            {
                "curves": sorted(friday["curveContracts"]),
                "cutoff": "16:00",
                "from": "2020-01-01",
                "to": "2100-01-01",
            }
        ],
    )
    close = record_close(
        query,
        manifest,
        session,
        version,
        {
            **friday,
            "observationIds": [*friday["observationIds"], fixing["observationId"]],
        },
    )
    native_check(
        {
            "referenceCatalogId": manifest["referenceCatalogId"],
            "referenceRevisionId": manifest["referenceRevisionId"],
            "definitionRevisionId": def_rev,
            "session": session,
            "sessionVersion": version,
            "knownAt": query(
                "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
            ),
        }
    )
    return close, session, version


def check_blotter_reporting_timing(
    trader: PreviewClient,
    context: dict[str, Any],
    book: str,
    reference: dict[str, str],
    definition_revision: str,
    close: tuple[str, str, int],
    fx_valuation: dict[str, Any],
    undiscounted_swap: str,
) -> None:
    """Translate the blotter into EUR through the scheduled EUR/USD bundle (D643).

    The USD swap booked with discounting values its payments on the USD currency default, which discounts by UTC date,
    so its row states that timing and converts with the bundle's dated rate, as the translated P&L would. A swap and
    the FX forwards and FX swap booked without discounting declare no current present value, and the futures
    execution P&L is none: they state no timing and convert with the instant rate, as the Blotter did before.

    Args:
        trader: The demo trader.
        context: A current-knowledge blotter context.
        book: The book holding the swap and the futures trade.
        reference: The reference catalog and revision of the currencies.
        definition_revision: The definition revision of the EUR/USD CIP curve.
        close: The Friday close that retains the bundle, with its session and version.
        fx_valuation: The FX table selection that values the book's undiscounted FX forwards and FX swap.
        undiscounted_swap: The trade of the book's swap booked without discounting.
    """
    recorded, code, version = close
    (snapshot,) = [
        f["id"]
        for f in trader.call("workspace")["frames"]
        if f.get("originCloseId") == recorded
    ]
    reporting = {
        "currency": {"revision": reference, "code": "eur"},
        "numericalPolicy": "fx_reporting_leaf_half_even_18_v1",
        "valuePolicy": "fx_declared_current_pv_v1",
        "paths": [
            {
                "currency": {"revision": reference, "code": "usd"},
                "legs": [
                    {
                        "definitionRevisionId": definition_revision,
                        "curve": "fx_eur_usd",
                        "session": code,
                        "sessionVersion": version,
                        "inverse": True,
                    }
                ],
            }
        ],
    }
    view = {
        "mode": "trades",
        "bookIds": [book],
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
    }
    blotter = trader.call(
        "trading/blotter",
        {
            "context": {**context, "snapshotId": snapshot},
            "view": view,
            "reportingFx": reporting,
            "fxValuation": fx_valuation,
        },
    )
    rates = {
        rate["use"]: Fraction(int(rate["numerator"]), int(rate["denominator"]))
        for rate in blotter["reportingTotals"]["rates"]
        if rate["sourceCurrency"] == "usd"
    }
    assert set(rates) == {"endpoint", "dated_endpoint"}, blotter["reportingTotals"]
    shown = {
        rate["use"]: rate["factorDecimal"]
        for rate in blotter["reportingTotals"]["rates"]
        if rate["sourceCurrency"] == "usd"
    }
    assert rates["endpoint"] != rates["dated_endpoint"], rates

    def rounded(amount: Fraction) -> Fraction:
        """Round once to the reporting numerical policy's 18 decimals, half to even."""
        with localcontext() as exact:
            exact.prec = 80
            value = Decimal(amount.numerator) / Decimal(amount.denominator)
            return Fraction(value.quantize(Decimal("1e-18"), rounding=ROUND_HALF_EVEN))

    holdings = blotter["holdings"]
    swaps = [h for h in holdings if h["instrumentType"] == "financial_swap"]
    discounted = [h for h in swaps if h["tradeId"] != undiscounted_swap]
    (undiscounted,) = [h for h in swaps if h["tradeId"] == undiscounted_swap]
    assert discounted, holdings
    for row in discounted:
        assert row.get("discountTiming") == "utc_date", row
        expected = rounded(Fraction(row["presentValue"]) * rates["dated_endpoint"])
        assert Fraction(row["reportingPresentValue"]) == expected, (row, expected)
        assert row["reportingFxRate"] == shown["dated_endpoint"], row
    # The other swap and the book's FX forwards and FX swap are booked undiscounted and declare no current present value.
    hedges = [h for h in holdings if h["instrumentType"] in ("fx_forward", "fx_swap")]
    assert hedges, holdings
    for row in [undiscounted, *hedges]:
        assert "discountTiming" not in row, row
        expected = rounded(Fraction(row["presentValue"]) * rates["endpoint"])
        assert Fraction(row["reportingPresentValue"]) == expected, (row, expected)
        assert row["reportingFxRate"] == shown["endpoint"], row
    futures = [h for h in holdings if h.get("executionPnl") is not None]
    assert futures, holdings
    for row in futures:
        assert "discountTiming" not in row, row
        expected = rounded(Fraction(row["executionPnl"]) * rates["endpoint"])
        assert Fraction(row["reportingExecutionPnl"]) == expected, (row, expected)
        assert row["reportingFxRate"] == shown["endpoint"], row
    assert blotter["reportingTotals"]["presentValue"] is not None, blotter[
        "reportingTotals"
    ]
    print(
        "PASS blotter reporting-currency timing: under the scheduled EUR/USD bundle a USD swap discounted by UTC date "
        "converts with the dated rate; undiscounted swap, FX forward and FX swap values and futures execution P&L, "
        "which state no timing, with the instant rate",
        flush=True,
    )


def fixture(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Return the standard synthetic preview fixture with this check's FX definitions, for the FX markets recording."""
    reference, market, access, manifest = preview_fixture(root)
    return reference, prepare(market, manifest), access, manifest


# Each FX write, as the workspace read names it, and the endpoint that performs it.
FX_WRITE_ENDPOINTS = {
    "canWriteTables": "fx/tables/save",
    "canImportFixings": "fx/fixings/record",
    "canSealDefaults": "fx/currency-discount-defaults",
}


def stated_writes(held: set[str]) -> dict[str, bool]:
    """Return the write flags a workspace read states to a person who holds only the given FX writes."""
    return {flag: flag in held for flag in FX_WRITE_ENDPOINTS}


def check_stated_writes(
    person: PreviewClient,
    workspace_read: str,
    held: set[str],
    requests: dict[str, dict[str, Any]],
) -> None:
    """Check a person's workspace read states the FX writes they hold, and each other endpoint denies them access.

    Args:
        person: The signed-in demo person.
        workspace_read: The current-knowledge workspace read path.
        held: The workspace flags of the FX writes the person's seeded role holds.
        requests: A well-formed request for each write, by workspace flag.
    """
    stated = person.call(workspace_read)["permissions"]
    assert stated == stated_writes(held), (held, stated)
    for flag, endpoint in FX_WRITE_ENDPOINTS.items():
        if flag not in held:
            refusal = person.call(endpoint, requests[flag], expected=403)
            assert refusal["code"] == "access_denied", (endpoint, refusal)


def check_fixing_release(
    editor: PreviewClient,
    viewer: PreviewClient,
    workspace_read: str,
    body: dict[str, Any],
) -> None:
    """Check the editor records the fixing release the others were refused, and that its correction is a revision (D238, D375).

    Args:
        editor: The demo person who may import observations.
        viewer: A demo person who may only read market data.
        workspace_read: The current-knowledge workspace read path.
        body: A first release of the synthetic EUR/USD fixing.
    """
    unknown_curve = editor.call(
        "fx/fixings/record",
        {**body, "requestId": str(uuid4()), "curveCode": "fx_unknown"},
        expected=403,
    )
    assert unknown_curve["code"] == "fx_fixing_source", unknown_curve
    first = editor.call("fx/fixings/record", body)
    assert first["changed"] is True and first["value"] == "1.2", first
    assert first["firstObservationId"] == first["observationId"], first
    assert first["correctsObservationId"] is None, first
    assert editor.call("fx/fixings/record", body) == first
    conflict = editor.call("fx/fixings/record", {**body, "value": "1.21"}, expected=409)
    assert conflict["code"] == "fx_fixing_request_conflict", conflict

    def fixings(path: str) -> list[tuple[str, str]]:
        """Return the curve's listed fixings, latest first, as (observation, value)."""
        (curve,) = [
            c for c in viewer.call(path)["fxCurves"] if c["code"] == body["curveCode"]
        ]
        return [(f["observationId"], f["value"]) for f in curve["fixings"]]

    restated = editor.call(
        "fx/fixings/record",
        {**body, "requestId": str(uuid4()), "value": "1.25"},
        expected=409,
    )
    assert restated["code"] == "fx_fixing_conflict", restated
    assert fixings(workspace_read) == [(first["observationId"], "1.2")]
    # This read's knowledge time follows the first fixing and precedes the correction sent after it.
    before_correction = viewer.call(workspace_read)["context"]["knownAt"]
    correction_body = {
        **body,
        "value": "1.21",
        "sourceRevisionId": "2",
        "correctsObservationId": first["observationId"],
    }
    correction = editor.call(
        "fx/fixings/record", {**correction_body, "requestId": str(uuid4())}
    )
    assert correction["changed"] is True, correction
    assert correction["firstObservationId"] == first["observationId"], correction
    assert correction["correctsObservationId"] == first["observationId"], correction
    listed = [(correction["observationId"], "1.21"), (first["observationId"], "1.2")]
    assert fixings(workspace_read) == listed
    resent = str(uuid4())
    again = editor.call("fx/fixings/record", {**correction_body, "requestId": resent})
    assert again == {**correction, "changed": False, "requestId": resent}, again
    other_event = editor.call(
        "fx/fixings/record",
        {
            **correction_body,
            "requestId": str(uuid4()),
            "sourceEventId": "synthetic-fixing-2020-12-18-other",
        },
        expected=422,
    )
    assert other_event["code"] == "fx_fixing_lineage", other_event
    assert fixings(workspace_read) == listed
    cutoff = (
        f"{workspace_read}&knowledgeMode=at&knownAt={quote(before_correction, safe='')}"
    )
    assert fixings(cutoff) == [(first["observationId"], "1.2")]
    print(
        "PASS FX fixing release: the editor records, replays and corrects the synthetic EUR/USD fixing; the correction is a "
        "new revision of the same release, unseen at an earlier knowledge cutoff; the same fact under a new request "
        "returns it unchanged; an unknown curve, another value for the same source revision and a correction naming "
        "another source event are refused",
        flush=True,
    )


def check_conversion_policy(
    viewer: PreviewClient, money: dict[str, Any], price: dict[str, Any]
) -> None:
    """Check money conversion refuses a request that selects no supported numerical policy, and price conversion one.

    Translating money rounds under the numerical policy, so a money conversion must name it. Converting a unit price
    is exact and takes none, so a price conversion that names one is refused rather than read as applying it.

    Args:
        viewer: A demo person who may read market data.
        money: A money conversion request that names the numerical policy the workspace read states.
        price: A unit price conversion request that names no numerical policy.
    """
    supported = money["numericalPolicy"]
    unnamed = {k: v for k, v in money.items() if k != "numericalPolicy"}
    refused = [
        ("money names no policy", unnamed, "fx_numeric_policy"),
        # No such table revision exists, so only a refusal made before reading anything can name the policy.
        (
            "money names no policy for an unknown table",
            {**unnamed, "revision": 999},
            "fx_numeric_policy",
        ),
        (
            "money names a null policy",
            {**money, "numericalPolicy": None},
            "fx_numeric_policy",
        ),
        (
            "money names an empty policy",
            {**money, "numericalPolicy": ""},
            "fx_numeric_policy",
        ),
        (
            "money names a blank policy",
            {**money, "numericalPolicy": " "},
            "fx_numeric_policy",
        ),
        (
            "money names an unsupported policy",
            {**money, "numericalPolicy": "fx_reporting_unsupported_v1"},
            "fx_numeric_policy",
        ),
        (
            "money names the policy in capitals",
            {**money, "numericalPolicy": supported.upper()},
            "fx_numeric_policy",
        ),
        (
            "a unit price names a policy",
            {**price, "numericalPolicy": supported},
            "fx_convert_input",
        ),
    ]
    for case, request, code in refused:
        refusal = viewer.call("fx/tables/convert", request, expected=422)
        assert refusal["code"] == code, (case, refusal)
    malformed = viewer.call(
        "fx/tables/convert", {**money, "numericalPolicy": 18}, expected=400
    )
    assert malformed["code"] == "request_format", malformed
    print(
        "PASS FX conversion HTTP: before reading anything, a money conversion that names no numerical policy, a null, "
        "empty, blank or unsupported one or one in other letter case is refused with fx_numeric_policy (422), and a "
        "non-string one as malformed (400); a unit price conversion that names a policy is refused with "
        "fx_convert_input",
        flush=True,
    )


def check_dated_cash_policy(viewer: PreviewClient, body: dict[str, Any]) -> None:
    """Check dated cash refuses a request that selects no supported numerical policy, before projecting anything.

    The policy is a required field, so leaving it out or sending null is refused as a malformed request, as for the
    request's other required fields; any other policy, blank included, is refused as an unsupported numerical policy.

    Args:
        viewer: A demo person who may read market data.
        body: A dated cash request, with an item it can translate, that names the numerical policy the workspace
            read states.
    """
    supported = body["numericalPolicy"]
    # Without paths no item is translated, so only the request itself can refuse the policy.
    untranslated = {**body, "paths": []}
    accepted = viewer.call("fx/dated-cash", untranslated)
    assert accepted["numericalPolicy"] == supported, accepted
    assert all(item["unavailableReason"] for item in accepted["items"]), accepted
    refused = [
        (
            "names no policy",
            {k: v for k, v in body.items() if k != "numericalPolicy"},
            400,
            "request_format",
        ),
        (
            "names a null policy",
            {**body, "numericalPolicy": None},
            400,
            "request_format",
        ),
        (
            "names an unsupported policy",
            {**body, "numericalPolicy": "fx_reporting_unsupported_v1"},
            422,
            "fx_numeric_policy",
        ),
        (
            "names the policy in capitals",
            {**body, "numericalPolicy": supported.upper()},
            422,
            "fx_numeric_policy",
        ),
        (
            "names a blank policy, translating nothing",
            {**untranslated, "numericalPolicy": " "},
            422,
            "fx_numeric_policy",
        ),
        (
            "names an unsupported policy, translating nothing",
            {**untranslated, "numericalPolicy": "fx_reporting_unsupported_v1"},
            422,
            "fx_numeric_policy",
        ),
    ]
    for case, request, status, code in refused:
        refusal = viewer.call("fx/dated-cash", request, expected=status)
        assert refusal["code"] == code, (case, refusal)
    print(
        "PASS FX dated cash HTTP: a request that names no numerical policy or a null one is refused as malformed (400); "
        "any other policy, blank or in other letter case, is refused with fx_numeric_policy (422), whether or not an "
        "item would be translated; the supported policy is answered and stated",
        flush=True,
    )


def check_fx_currencies(
    viewer: PreviewClient,
    query: Callable[[str], str],
    money: dict[str, Any],
    price: dict[str, Any],
    dated: dict[str, Any],
    ref_cat: str,
) -> None:
    """Check every currency an FX calculator names is defined in its table's reference revision (D648).

    A currency the table's reference revision does not define is refused with fx_currency before any shortcut: an
    unknown code converted to itself, one unknown side, an unknown leg or path currency, and a code that only another
    reference revision defines. A real same-currency amount still converts without a pair.

    Args:
        viewer: A demo person who may read market data.
        query: Runs SQL against the check's database as its owner.
        money: A EUR to USD money conversion naming the supported numerical policy, at the 2020-12-18 view.
        price: A CAD to USD unit price conversion with an explicit leg.
        dated: A dated cash request in USD naming the supported numerical policy.
        ref_cat: The reference catalog of the table's reference revision.
    """
    # A second reference revision of the same catalog defines a currency the table's revision does not.
    query(
        "WITH r AS (INSERT INTO ref_data.revisions(catalog_id,id,revision_key) "
        f"VALUES ('{ref_cat}','91000000-0000-0000-0000-000000000001','synthetic_other_currencies') RETURNING catalog_id,id) "
        "INSERT INTO ref_data.currencies(catalog_id,revision_id,code,display_code,name,display_minor_units) "
        "SELECT catalog_id,id,'chf','CHF','Synthetic Swiss Franc',2 FROM r RETURNING code;"
    )
    refused = [
        (
            "fx/tables/convert",
            "an unknown code to itself",
            {**money, "sourceCurrency": "zzz", "targetCurrency": "zzz"},
        ),
        (
            "fx/tables/convert",
            "an unknown target",
            {**money, "targetCurrency": "zzz"},
        ),
        (
            "fx/tables/convert",
            "an unknown source",
            {**money, "sourceCurrency": "zzz"},
        ),
        (
            "fx/tables/convert",
            "a code in another reference revision to itself",
            {**money, "sourceCurrency": "chf", "targetCurrency": "chf"},
        ),
        (
            "fx/tables/convert",
            "a currency in its code's other letter case",
            {**money, "sourceCurrency": "EUR", "targetCurrency": "EUR"},
        ),
        (
            "fx/tables/convert",
            "an unknown leg currency",
            {
                **money,
                "useUniqueSuggestedPath": False,
                "legs": [
                    {"baseCurrency": "eur", "quoteCurrency": "zzz", "inverse": False},
                    {"baseCurrency": "zzz", "quoteCurrency": "usd", "inverse": False},
                ],
            },
        ),
        (
            "fx/tables/convert",
            "a unit price of an unknown code to itself",
            {**price, "sourceCurrency": "zzz", "targetCurrency": "zzz", "legs": []},
        ),
        (
            "fx/tables/paths",
            "an unknown reporting currency",
            {**_view(money), "reportingCurrency": "zzz"},
        ),
        (
            "fx/tables/paths",
            "an unknown source currency",
            {
                **_view(money),
                "reportingCurrency": "usd",
                "sourceCurrencies": ["eur", "chf"],
            },
        ),
        (
            "fx/dated-cash",
            "an unknown reporting currency",
            {**dated, "reportingCurrency": "zzz", "paths": []},
        ),
        (
            "fx/dated-cash",
            "an item in a code of another reference revision",
            {**dated, "items": [{**dated["items"][0], "currencyCode": "chf"}]},
        ),
        (
            "fx/dated-cash",
            "an unknown path currency",
            {
                **dated,
                "paths": [
                    {
                        **dated["paths"][0],
                        "currency": {**dated["paths"][0]["currency"], "code": "zzz"},
                    }
                ],
            },
        ),
        (
            "fx/dated-cash",
            "an unknown path leg currency",
            {
                **dated,
                "paths": [
                    {
                        **dated["paths"][0],
                        "legs": [
                            {
                                "baseCurrency": "eur",
                                "quoteCurrency": "zzz",
                                "inverse": False,
                            }
                        ],
                    }
                ],
            },
        ),
    ]
    for path, case, request in refused:
        refusal = viewer.call(path, request, expected=422)
        assert refusal["code"] == "fx_currency", (path, case, refusal)

    # A real same-currency amount converts at one, naming no pair, and the result states the policy it used.
    same = viewer.call(
        "fx/tables/convert",
        {**money, "sourceCurrency": "eur", "targetCurrency": "eur", "amount": "12.345"},
    )
    assert same["status"] == "converted" and same["legs"] == [], same
    assert Fraction(same["targetAmount"]) == Fraction("12.345"), same
    assert same["numericalPolicy"] == money["numericalPolicy"], same
    only_reporting = viewer.call(
        "fx/tables/paths",
        {**_view(money), "reportingCurrency": "usd", "sourceCurrencies": ["usd"]},
    )
    assert only_reporting["pathsByCurrency"] == [], only_reporting
    print(
        "PASS FX currencies (D648): the converter, path suggestion and dated cash refuse with fx_currency an unknown "
        "code converted to itself, one unknown side, an unknown leg or path currency, a code in other letter case and "
        "a code only another reference revision defines; a real same-currency amount converts at one with no pair",
        flush=True,
    )


def check_fx_rounding(
    viewer: PreviewClient,
    money: dict[str, Any],
    price: dict[str, Any],
    dated: dict[str, Any],
) -> None:
    """Check money rounds each translated leaf half-even to 18 places, a total adds them, and a unit price is exact.

    USD to EUR on 2021-06-18 divides by the table's 1.22, which has no finite decimal: 1/1.22 =
    0.8196721311475409836..., which rounds to 0.819672131147540984. Two such leaves and EUR 2 total
    3.639344262295081968, where rounding the exact total would give ...967.

    Args:
        viewer: A demo person who may read market data.
        money: A EUR to USD money conversion naming the supported numerical policy, at the 2020-12-18 view.
        price: A CAD to USD unit price conversion with an explicit leg.
        dated: A dated cash request naming the supported numerical policy.
    """
    usd_eur_leg = [{"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": True}]
    forward = {
        "valueDate": "2021-06-18",
        "useUniqueSuggestedPath": False,
        "legs": usd_eur_leg,
    }
    rounded = viewer.call(
        "fx/tables/convert",
        {
            **money,
            **forward,
            "sourceCurrency": "usd",
            "targetCurrency": "eur",
            "amount": "1",
        },
    )
    assert rounded["targetAmount"] == "0.819672131147540984", rounded
    exact = viewer.call(
        "fx/tables/convert",
        {
            **price,
            **forward,
            "sourceCurrency": "usd",
            "targetCurrency": "eur",
            "price": "1",
            "sourceQuantity": "test_gas_quantity",
            "targetQuantity": "test_gas_quantity",
        },
    )
    assert Fraction(
        int(exact["targetNumerator"]), int(exact["targetDenominator"])
    ) == Fraction(50, 61), exact
    totals = viewer.call(
        "fx/dated-cash",
        {
            **dated,
            "reportingCurrency": "eur",
            "paths": [
                {
                    "currency": {**dated["paths"][0]["currency"], "code": "usd"},
                    "legs": usd_eur_leg,
                }
            ],
            "items": [
                {
                    "id": "usd-a",
                    "amount": "1",
                    "currencyCode": "usd",
                    "paymentDate": "2021-06-18",
                },
                {
                    "id": "usd-b",
                    "amount": "1",
                    "currencyCode": "usd",
                    "paymentDate": "2021-06-18",
                },
                {
                    "id": "eur-c",
                    "amount": "2",
                    "currencyCode": "eur",
                    "paymentDate": "2021-06-18",
                },
            ],
        },
    )
    leaves = {i["id"]: i["forwardNominalAmount"] for i in totals["items"]}
    assert leaves == {
        "usd-a": "0.819672131147540984",
        "usd-b": "0.819672131147540984",
        "eur-c": "2",
    }, totals
    assert totals["totalError"] is None, totals
    assert totals["totalForwardNominal"] == "3.639344262295081968", totals
    assert Fraction(totals["totalSpotCurrent"]) == Fraction("3.6"), totals
    print(
        "PASS FX rounding (D648): a money conversion rounds its leaf half-even to 18 places (USD 1 at 1/1.22 = EUR "
        "0.819672131147540984); a dated cash total adds its rounded leaves (EUR 3.639344262295081968, not the "
        "exact total's ...967); a unit price converts exactly (50/61)",
        flush=True,
    )


def _view(request: dict[str, Any]) -> dict[str, Any]:
    """Return the table revision and view a calculator request names."""
    return {k: request[k] for k in ("tableId", "revision", "effectiveOn")}


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    run_worker: Callable[[], None] | None = None,
    native_check: Callable[[dict[str, Any]], None] | None = None,
) -> None:
    """Verify FX workspace HTTP endpoints, D238/D375, conversion, dated cash, blotter, FX risk and durable risk.jobs worker replay."""
    ref_cat = manifest["referenceCatalogId"]
    ref_rev = manifest["referenceRevisionId"]
    def_rev = manifest["revisionId"]

    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call("profile", {"profile": "editor"})
    workspace = editor.call("workspace")
    frame = initial_frame(workspace, "2020-12-18")
    snap_id = frame["id"]

    viewer = PreviewClient(url)
    viewer.bootstrap()
    viewer.call("profile", {"profile": "viewer"})

    approver = PreviewClient(url)
    approver.bootstrap()
    approver.call("profile", {"profile": "approver"})

    # 1. Workspace discovery & RBAC boundaries.
    v_ws = viewer.call(f"fx/workspace?snapshotId={snap_id}")
    assert {c["code"] for c in v_ws["currencies"]} >= {"usd", "eur", "gbp", "cad"}

    entries_rev1 = [
        {
            "baseCurrency": "eur",
            "quoteCurrency": "usd",
            "valueDate": "2020-12-18",
            "rate": "1.20",
            "isSpot": True,
        },
        {
            "baseCurrency": "eur",
            "quoteCurrency": "usd",
            "valueDate": "2021-06-18",
            "rate": "1.22",
            "isSpot": False,
        },
        {
            "baseCurrency": "usd",
            "quoteCurrency": "cad",
            "valueDate": "2020-12-18",
            "rate": "1.28",
            "isSpot": True,
        },
        {
            "baseCurrency": "gbp",
            "quoteCurrency": "usd",
            "valueDate": "2020-12-18",
            "rate": "1.35",
            "isSpot": True,
        },
    ]
    req_save_1 = str(uuid4())
    save_body = {
        "requestId": req_save_1,
        "code": "desk_fx_live",
        "name": "Synthetic desk FX table",
        "expectedRevision": 0,
        "referenceCatalogId": ref_cat,
        "referenceRevisionId": ref_rev,
        "spotDate": "2020-12-18",
        "interpolationPolicy": "fx_table_linear_days_v1",
        "extrapolationPolicy": "none",
        "effectiveAt": "2020-12-18T16:00:00Z",
        "reason": "Initial live HTTP desk FX table",
        "entries": entries_rev1,
    }
    # The seeded roles: the editor writes definitions and imports observations, the approver seals, the viewer reads.
    write_requests = {
        "canWriteTables": save_body,
        "canImportFixings": {
            "requestId": str(uuid4()),
            "definitionRevisionId": def_rev,
            "curveCode": "fx_eur_usd",
            "anchorAt": "2020-12-18T16:00:00Z",
            "publishedAt": "2020-12-18T16:05:00Z",
            "value": "1.20",
            "sourceEventId": "synthetic-fixing-2020-12-18",
            "sourceRevisionId": "1",
        },
        "canSealDefaults": {
            "requestId": str(uuid4()),
            "definitionRevisionId": def_rev,
            "currencyCode": "usd",
            "curveCode": "interest_rates_alt",
            "effectiveAt": "2020-12-18T16:00:00Z",
        },
    }
    writers = (
        (editor, {"canWriteTables", "canImportFixings"}),
        (approver, {"canSealDefaults"}),
    )
    for person, held in ((viewer, set()), *writers):
        check_stated_writes(
            person, f"fx/workspace?snapshotId={snap_id}", held, write_requests
        )
    print(
        "PASS FX workspace RBAC: each person's read states the FX writes they hold and every other write endpoint denies them access (403)",
        flush=True,
    )
    check_fixing_release(
        editor,
        viewer,
        f"fx/workspace?snapshotId={snap_id}",
        write_requests["canImportFixings"],
    )

    # 2. Save Rev 1 (JSON), D238 replay, 409 request conflict, 422 duplicate inverse pair, CSV upload, Rev 2 & D375 cutoff.
    rev1 = editor.call("fx/tables/save", save_body)
    assert rev1["changed"] is True and rev1["revision"] == 1, rev1
    table_id = rev1["tableId"]

    replayed = editor.call("fx/tables/save", save_body)
    assert replayed == rev1, (replayed, rev1)

    conflict = editor.call(
        "fx/tables/save",
        {**save_body, "name": "Conflicting payload under same requestId"},
        expected=409,
    )
    assert conflict["code"] == "fx_table_request_conflict", conflict

    bad_inv = editor.call(
        "fx/tables/save",
        {
            **save_body,
            "requestId": str(uuid4()),
            "entries": [
                *entries_rev1,
                {
                    "baseCurrency": "usd",
                    "quoteCurrency": "eur",
                    "valueDate": "2020-12-18",
                    "rate": "0.83",
                    "isSpot": True,
                },
            ],
        },
        expected=422,
    )
    assert bad_inv["code"] in {"fx_table_entries", "fx_table_duplicate_pair"}, bad_inv

    # Raw CSV upload creates a triangulatable 3-pair table (with EUR/USD, USD/CAD, AND EUR/CAD -> ambiguous paths!).
    csv_payload = (
        "base_currency,quote_currency,value_date,rate,is_spot\n"
        "EUR,USD,2020-12-18,1.25,true\n"
        "USD,CAD,2020-12-18,1.28,true\n"
        "EUR,CAD,2020-12-18,1.61,true\n"
    )
    csv_table = editor.call(
        "fx/tables/save",
        {
            "requestId": str(uuid4()),
            "code": "desk_fx_csv",
            "name": "Synthetic CSV FX table",
            "expectedRevision": 0,
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "spotDate": "2020-12-18",
            "interpolationPolicy": "fx_table_linear_days_v1",
            "extrapolationPolicy": "none",
            "effectiveAt": "2020-12-18T16:00:00Z",
            "reason": "CSV upload check",
            "csv": csv_payload,
        },
    )
    assert csv_table["changed"] is True and len(csv_table["entries"]) == 3, csv_table

    # Capture certified knownAt after Rev 1, then save Rev 2 updating EUR/USD spot to 1.25.
    time.sleep(0.05)
    ws_after_rev1 = viewer.call(f"fx/workspace?snapshotId={snap_id}")
    cutoff_after_rev1 = ws_after_rev1["context"]["knownAt"]
    time.sleep(0.05)

    rev2_body = {
        **save_body,
        "requestId": str(uuid4()),
        "expectedRevision": 1,
        "reason": "Update EUR/USD spot to 1.25",
        "entries": [{**entries_rev1[0], "rate": "1.25"}, *entries_rev1[1:]],
    }
    rev2 = editor.call("fx/tables/save", rev2_body)
    assert (
        rev2["changed"] is True
        and rev2["revision"] == 2
        and rev2["tableId"] == table_id
    ), rev2

    noop = editor.call(
        "fx/tables/save",
        {**rev2_body, "requestId": str(uuid4()), "expectedRevision": 2},
    )
    assert noop["changed"] is False and noop["revision"] == 2, noop

    stale = editor.call(
        "fx/tables/save",
        {
            **rev2_body,
            "requestId": str(uuid4()),
            "expectedRevision": 1,
            "entries": [{**entries_rev1[0], "rate": "1.30"}, *entries_rev1[1:]],
        },
        expected=409,
    )
    assert stale["code"] == "fx_table_stale", stale

    # D375 historical cutoff excludes Rev 2 and disables write permissions even for editor.
    hist_ws = viewer.call(
        f"fx/workspace?snapshotId={snap_id}&knowledgeMode=at&knownAt={quote(cutoff_after_rev1, safe='')}"
    )
    hist_revs = [t["revision"] for t in hist_ws["fxTables"] if t["tableId"] == table_id]
    assert hist_revs == [1], f"Historical cutoff leaked Rev 2: {hist_revs}"
    editor_hist_query = editor.call(
        f"fx/workspace?snapshotId={snap_id}&knowledgeMode=at&knownAt={quote(cutoff_after_rev1, safe='')}"
    )
    assert editor_hist_query["permissions"] == {
        "canWriteTables": False,
        "canImportFixings": False,
        "canSealDefaults": False,
    }, f"Explicit historical cutoff must be read-only: {editor_hist_query['permissions']}"

    # Session historical header context (applied via /api/market/context) must also bind GET /api/fx/workspace?snapshotId=...
    # without query-string knownAt/knowledgeMode (matching web/src/fx-workspace.ts), stay read-only, and refuse FX writes.
    hist_ctx = editor.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_after_rev1,
            "mode": "at",
            "selection": "latest_correction",
            "snapshotId": snap_id,
            "frameSelectionPolicy": "preserve_origin_or_unique_asof_frame_v1",
        },
    )
    hist_snap_id = hist_ctx["snapshotId"]
    session_hist_ws = editor.call(f"fx/workspace?snapshotId={hist_snap_id}")
    session_hist_revs = [
        t["revision"] for t in session_hist_ws["fxTables"] if t["tableId"] == table_id
    ]
    assert session_hist_revs == [1], (
        f"Session historical header context leaked Rev 2: {session_hist_revs}"
    )
    assert session_hist_ws["permissions"] == {
        "canWriteTables": False,
        "canImportFixings": False,
        "canSealDefaults": False,
    }, f"Session historical header context must be read-only: {session_hist_ws['permissions']}"
    hist_write_refused = editor.call(
        "fx/tables/save",
        {**rev2_body, "requestId": str(uuid4()), "expectedRevision": 2},
        expected=422,
    )
    assert hist_write_refused["code"] == "historical_read_only", hist_write_refused
    # The person's own default reporting currency is not FX data: a historical view does not refuse it (D644).
    hist_default = {"currency": "eur", "tableId": table_id}
    assert editor.call(
        "fx/reporting-default", {"requestId": str(uuid4()), **hist_default}
    ) == {"default": hist_default}
    assert editor.call(
        "fx/reporting-default",
        {"requestId": str(uuid4()), "currency": None, "tableId": None},
    ) == {"default": None}
    hist_current_refused = editor.call(
        f"fx/workspace?snapshotId={hist_snap_id}&knowledgeMode=current",
        expected=422,
    )
    assert hist_current_refused["code"] == "historical_read_only", hist_current_refused
    later_cutoff = viewer.call(f"fx/workspace?snapshotId={snap_id}")["context"]["knownAt"]
    hist_later_refused = editor.call(
        f"fx/workspace?snapshotId={hist_snap_id}&knowledgeMode=at&knownAt={quote(later_cutoff, safe='')}",
        expected=422,
    )
    assert hist_later_refused["code"] == "temporal_context", hist_later_refused
    # Historical session context must also bind POST /fx/tables/convert, /fx/tables/paths, and /fx/dated-cash
    # even when the caller omits knownAt/knowledgeMode (never silently substituting current knowledge). Revision 2
    # is not known in that view, so each refuses it and names the revision in force there (D647).
    hist_conv_rev2 = editor.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": NUMERICAL_POLICY,
            "useUniqueSuggestedPath": True,
        },
        expected=422,
    )
    assert hist_conv_rev2["code"] == "fx_table_revision", hist_conv_rev2
    assert "revision 1 is" in hist_conv_rev2["message"], hist_conv_rev2
    hist_conv_current = editor.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": NUMERICAL_POLICY,
            "useUniqueSuggestedPath": True,
            "knowledgeMode": "current",
        },
        expected=422,
    )
    assert hist_conv_current["code"] == "historical_read_only", hist_conv_current
    hist_conv_rev1 = editor.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": NUMERICAL_POLICY,
            "useUniqueSuggestedPath": True,
        },
    )
    assert hist_conv_rev1["status"] == "converted" and Fraction(
        hist_conv_rev1["targetAmount"]
    ) == Fraction(1200), hist_conv_rev1
    hist_paths_rev2 = editor.call(
        "fx/tables/paths",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "usd",
            "sourceCurrencies": ["eur"],
        },
        expected=422,
    )
    assert hist_paths_rev2["code"] == "fx_table_revision", hist_paths_rev2
    assert "revision 1 is" in hist_paths_rev2["message"], hist_paths_rev2
    hist_cash_rev2 = editor.call(
        "fx/dated-cash",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "usd",
            "numericalPolicy": NUMERICAL_POLICY,
            "paths": [
                {
                    "currency": {
                        "code": "eur",
                        "revision": {"catalogId": ref_cat, "revisionId": ref_rev},
                    },
                    "legs": [
                        {
                            "baseCurrency": "eur",
                            "quoteCurrency": "usd",
                            "inverse": False,
                        }
                    ],
                }
            ],
            "items": [
                {
                    "id": "C-hist",
                    "amount": "100",
                    "currencyCode": "eur",
                    "paymentDate": "2020-12-18",
                }
            ],
        },
        expected=422,
    )
    assert hist_cash_rev2["code"] == "fx_table_revision", hist_cash_rev2
    assert "revision 1 is" in hist_cash_rev2["message"], hist_cash_rev2
    # Historical session refuses forward effectiveOn (> session EffectiveOn) and mismatched snapshotId/effectiveOn.
    hist_fwd_ws = editor.call(
        "fx/workspace?effectiveOn=2020-12-25",
        expected=422,
    )
    assert hist_fwd_ws["code"] == "temporal_context", hist_fwd_ws
    hist_fwd_conv = editor.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 1,
            "effectiveOn": "2020-12-25",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": NUMERICAL_POLICY,
            "useUniqueSuggestedPath": True,
        },
        expected=422,
    )
    assert hist_fwd_conv["code"] == "temporal_context", hist_fwd_conv
    # Unauthorized caller in a historical session gets 403 (not 422 historical_read_only).
    viewer.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_after_rev1,
            "mode": "at",
            "selection": "latest_correction",
        },
    )
    viewer.call(
        "fx/tables/save",
        {**rev2_body, "requestId": str(uuid4()), "expectedRevision": 2},
        expected=403,
    )
    viewer.call("market/current", {})
    # Strictly earlier sub-cutoff (knownAt < retainedCutoff) inside a historical session succeeds under parent bound.
    editor.call("market/current", {})
    later_ctx = editor.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": later_cutoff,
            "mode": "at",
            "selection": "latest_correction",
            "snapshotId": snap_id,
            "frameSelectionPolicy": "preserve_origin_or_unique_asof_frame_v1",
        },
    )
    sub_cut_ws = editor.call(
        f"fx/workspace?snapshotId={later_ctx['snapshotId']}&knowledgeMode=at&knownAt={quote(cutoff_after_rev1, safe='')}"
    )
    assert [
        t["revision"] for t in sub_cut_ws["fxTables"] if t["tableId"] == table_id
    ] == [1], sub_cut_ws["fxTables"]
    assert sub_cut_ws["permissions"] == {
        "canWriteTables": False,
        "canImportFixings": False,
        "canSealDefaults": False,
    }, sub_cut_ws["permissions"]
    # Duplicate query params, missing knowledgeMode for knownAt, unsupported end_of_day, and split snapshotId/effectiveOn refuse cleanly.
    dup_q = editor.call(
        f"fx/workspace?snapshotId={later_ctx['snapshotId']}&knownAt={quote(cutoff_after_rev1, safe='')}&knownAt={quote(later_cutoff, safe='')}",
        expected=422,
    )
    assert dup_q["code"] == "fx_workspace_query", dup_q
    no_mode = editor.call(
        f"fx/workspace?snapshotId={later_ctx['snapshotId']}&knownAt={quote(cutoff_after_rev1, safe='')}",
        expected=422,
    )
    assert no_mode["code"] == "temporal_context", no_mode
    eod_refused = editor.call(
        f"fx/workspace?snapshotId={later_ctx['snapshotId']}&knowledgeMode=end_of_day",
        expected=422,
    )
    assert eod_refused["code"] == "temporal_context", eod_refused
    editor.call("market/current", {})
    split_day = editor.call(
        f"fx/workspace?snapshotId={snap_id}&effectiveOn=2020-12-25",
        expected=422,
    )
    assert split_day["code"] == "temporal_context", split_day
    editor_back = editor.call(f"fx/workspace?snapshotId={snap_id}")
    assert editor_back["permissions"] == {
        "canWriteTables": True,
        "canImportFixings": True,
        "canSealDefaults": False,
    }, editor_back["permissions"]
    assert sorted(
        t["revision"] for t in editor_back["fxTables"] if t["tableId"] == table_id
    ) == [1, 2]
    print(
        "PASS FX table HTTP lifecycle: JSON & CSV save, D238 replay/409 conflict/409 stale, 422 inverse guard, D375 cutoff & session historical context isolation",
        flush=True,
    )

    outsider = PreviewClient(url)
    outsider.bootstrap()
    outsider.call("profile", {"profile": "admin"})
    check_reporting_default(
        viewer,
        editor,
        outsider,
        table_id,
        f"fx/workspace?snapshotId={snap_id}",
        (v_ws["context"]["knownAt"], cutoff_after_rev1),
        Contexts(query, manifest),
        manifest["catalogId"],
    )
    check_fx_function_security(query)

    # 3. Conversion calculator: money amount, forward valueDate under explicit effectiveOn, triangulation ambiguity prompt + explicit path, sub-unit quote multiplier price, and backend path suggestion endpoint.
    numerical_policy = v_ws["policies"]["numerical"]
    assert numerical_policy == NUMERICAL_POLICY, v_ws["policies"]
    money_body = {
        "tableId": table_id,
        "revision": 2,
        "effectiveOn": "2020-12-18",
        "valueDate": "2020-12-18",
        "sourceCurrency": "eur",
        "targetCurrency": "usd",
        "amount": "1000",
        "numericalPolicy": numerical_policy,
        "useUniqueSuggestedPath": True,
    }
    # AECO CAD/GJ -> USD/MMBtu exact unit+FX conversion (1 MMBtu = 105505585262/10^11 GJ, USD/CAD = 1.28):
    # 3.20 CAD/GJ * (1/1.28 USD/CAD) * (105505585262/10^11 GJ/MMBtu) = 2.63763963155 USD/MMBtu.
    aeco_body = {
        "tableId": table_id,
        "revision": 2,
        "effectiveOn": "2020-12-18",
        "valueDate": "2020-12-18",
        "sourceCurrency": "cad",
        "targetCurrency": "usd",
        "price": "3.20",
        "sourceQuantity": "test_gas_gigajoule",
        "sourceMultiplier": "1",
        "targetQuantity": "test_gas_quantity",
        "targetMultiplier": "1",
        "legs": [
            {"baseCurrency": "usd", "quoteCurrency": "cad", "inverse": True},
        ],
    }
    check_conversion_policy(viewer, money_body, aeco_body)
    conv_money = viewer.call("fx/tables/convert", money_body)
    assert conv_money["status"] == "converted" and Fraction(
        conv_money["targetAmount"]
    ) == Fraction(1250), conv_money
    assert conv_money["numericalPolicy"] == numerical_policy, conv_money

    # Forward valueDate (2021-06-18) resolved against 2020-12-18 effectiveOn (EUR/USD 2021-06-18 = 1.22).
    conv_forward = viewer.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2021-06-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": numerical_policy,
            "useUniqueSuggestedPath": True,
        },
    )
    assert conv_forward["status"] == "converted" and Fraction(
        conv_forward["targetAmount"]
    ) == Fraction(1220), conv_forward

    # Backend path suggestion endpoint (unique 2-leg GBP -> EUR + ambiguous 2-route EUR -> CAD).
    unique_paths = viewer.call(
        "fx/tables/paths",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "eur",
            "sourceCurrencies": ["gbp"],
        },
    )
    gbp_paths = unique_paths["pathsByCurrency"][0]["suggestedPaths"]
    assert len(gbp_paths) == 1 and len(gbp_paths[0]["legs"]) == 2, unique_paths

    # A read names its market date: with no snapshot and no effective date there is none to read, whatever the
    # cutoff, and none is taken from the server clock.
    eur_usd_path = {
        "currency": {
            "code": "eur",
            "revision": {"catalogId": ref_cat, "revisionId": ref_rev},
        },
        "legs": [{"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": False}],
    }
    undated_reads = {
        "fx/tables/convert": {
            "tableId": table_id,
            "revision": 2,
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": NUMERICAL_POLICY,
            "useUniqueSuggestedPath": True,
        },
        "fx/tables/paths": {
            "tableId": table_id,
            "revision": 2,
            "reportingCurrency": "eur",
            "sourceCurrencies": ["gbp"],
        },
        "fx/dated-cash": {
            "tableId": table_id,
            "revision": 2,
            "reportingCurrency": "usd",
            "numericalPolicy": NUMERICAL_POLICY,
            "paths": [eur_usd_path],
            "items": [
                {
                    "id": "C-undated",
                    "amount": "100",
                    "currencyCode": "eur",
                    "paymentDate": "2020-12-18",
                }
            ],
        },
    }
    undated_cutoff = quote(
        viewer.call(f"fx/workspace?snapshotId={snap_id}")["context"]["knownAt"], safe=""
    )
    for undated in (
        "fx/workspace",
        "fx/workspace?knowledgeMode=current",
        f"fx/workspace?knowledgeMode=at&knownAt={undated_cutoff}",
    ):
        refusal = viewer.call(undated, expected=422)
        assert refusal["code"] == "fx_market_date", (undated, refusal)
    for endpoint, body in undated_reads.items():
        refusal = viewer.call(endpoint, body, expected=422)
        assert refusal["code"] == "fx_market_date", (endpoint, refusal)
    print(
        "PASS FX reads without a market date: the workspace, path, conversion and dated cash reads refuse instead of reading the server's date",
        flush=True,
    )

    ambig_paths = viewer.call(
        "fx/tables/paths",
        {
            "tableId": csv_table["tableId"],
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "cad",
            "sourceCurrencies": ["eur"],
        },
    )
    assert len(ambig_paths["pathsByCurrency"][0]["suggestedPaths"]) == 2, ambig_paths

    # Ambiguous EUR -> CAD in CSV table prompts for explicit path (2 routes: direct EUR/CAD vs EUR/USD -> USD/CAD).
    ambiguous = viewer.call(
        "fx/tables/convert",
        {
            "tableId": csv_table["tableId"],
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "cad",
            "amount": "100",
            "numericalPolicy": numerical_policy,
            "useUniqueSuggestedPath": True,
        },
    )
    assert (
        ambiguous["status"] == "path_selection_required"
        and len(ambiguous["suggestedPaths"]) == 2
    ), ambiguous

    explicit_tri = viewer.call(
        "fx/tables/convert",
        {
            "tableId": csv_table["tableId"],
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "cad",
            "amount": "100",
            "numericalPolicy": numerical_policy,
            "legs": [
                {"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": False},
                {"baseCurrency": "usd", "quoteCurrency": "cad", "inverse": False},
            ],
        },
    )
    assert explicit_tri["status"] == "converted" and Fraction(
        explicit_tri["targetAmount"]
    ) == Fraction(160), explicit_tri

    aeco_conv = viewer.call("fx/tables/convert", aeco_body)
    expected_aeco = (
        Fraction(320, 100)
        * Fraction(100, 128)
        * Fraction(105505585262, 100_000_000_000)
    )
    assert (
        aeco_conv["status"] == "converted"
        and Fraction(aeco_conv["targetPrice"]) == expected_aeco
    ), aeco_conv

    # UK NBP 60 p/therm (GBP/therm * 0.01) -> EUR/MWh exact unit+FX+multiplier conversion:
    # 60 * 0.01 GBP/therm * (1.35/1.25 EUR/GBP) * (18/5 GJ/MWh) / (105505585262/10^12 GJ/therm).
    nbp_request = {
        "tableId": table_id,
        "revision": 2,
        "effectiveOn": "2020-12-18",
        "valueDate": "2020-12-18",
        "sourceCurrency": "gbp",
        "targetCurrency": "eur",
        "price": "60",
        "sourceQuantity": "test_gas_therm_it",
        "sourceMultiplier": "0.01",
        "targetQuantity": "test_gas_megawatt_hour",
        "targetMultiplier": "1",
        "legs": [
            {"baseCurrency": "gbp", "quoteCurrency": "usd", "inverse": False},
            {"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": True},
        ],
    }
    nbp_conv = viewer.call("fx/tables/convert", nbp_request)
    expected_nbp = (
        Fraction(60, 100)
        * Fraction(135, 125)
        * Fraction(18, 5)
        * Fraction(1_000_000_000_000, 105505585262)
    )
    assert (
        nbp_conv["status"] == "converted"
        and Fraction(nbp_conv["targetPrice"]) == expected_nbp
    ), nbp_conv

    # A unit price states both multipliers; an omitted or blank one is refused, never read as 1.
    for field, value in (("sourceMultiplier", None), ("targetMultiplier", " ")):
        request = {k: v for k, v in nbp_request.items() if k != field}
        if value is not None:
            request[field] = value
        refused = viewer.call("fx/tables/convert", request, expected=422)
        assert refused["code"] == "fx_convert_input" and field in str(refused), refused
    # A money amount has no unit, so unit fields are refused rather than ignored.
    money_request = {
        k: v
        for k, v in nbp_request.items()
        if k not in {"price", "sourceQuantity", "targetQuantity", "targetMultiplier"}
    }
    money_with_unit = viewer.call(
        "fx/tables/convert", {**money_request, "amount": "60"}, expected=422
    )
    assert money_with_unit["code"] == "fx_convert_input", money_with_unit
    print(
        "PASS FX conversion HTTP: exact money stating its numerical policy, forward valueDate, backend /fx/tables/paths, triangulation prompt + explicit legs, AECO CAD/GJ->USD/MMBtu and UK NBP p/therm->EUR/MWh and explicit multipliers",
        flush=True,
    )

    # 4. Dated cash projection: forward nominal != spot current, missing path fails closed.
    ref_obj = {"catalogId": ref_cat, "revisionId": ref_rev}
    dated_body = {
        "tableId": table_id,
        "revision": 2,
        "effectiveOn": "2020-12-18",
        "reportingCurrency": "usd",
        "numericalPolicy": numerical_policy,
        "paths": [
            {
                "currency": {"revision": ref_obj, "code": "eur"},
                "legs": [
                    {
                        "baseCurrency": "eur",
                        "quoteCurrency": "usd",
                        "inverse": False,
                    }
                ],
            }
        ],
        "items": [
            {
                "id": "eur-future",
                "amount": "1000",
                "currencyCode": "eur",
                "paymentDate": "2021-06-18",
            },
            {
                "id": "gbp-unmapped",
                "amount": "500",
                "currencyCode": "gbp",
                "paymentDate": "2021-06-18",
            },
        ],
    }
    dated = viewer.call("fx/dated-cash", dated_body)
    eur_item = next(i for i in dated["items"] if i["id"] == "eur-future")
    gbp_item = next(i for i in dated["items"] if i["id"] == "gbp-unmapped")
    assert Fraction(eur_item["forwardNominalAmount"]) == Fraction(1220), eur_item
    assert Fraction(eur_item["spotCurrentAmount"]) == Fraction(1250), eur_item
    assert gbp_item["unavailableReason"] is not None
    assert dated["totalForwardNominal"] is None and dated["totalError"] is not None, (
        dated
    )
    print(
        "PASS FX dated cash HTTP: separates future forward nominal (1220) from spot current (1250) and fails closed on missing path",
        flush=True,
    )
    check_dated_cash_policy(viewer, dated_body)
    check_fx_currencies(viewer, query, money_body, aeco_body, dated_body, ref_cat)
    check_fx_rounding(viewer, money_body, aeco_body, dated_body)

    # 5. Currency discount default governance over HTTP.
    dd_body = write_requests["canSealDefaults"]
    dd_saved = approver.call("fx/currency-discount-defaults", dd_body)
    assert (
        dd_saved["changed"] is True and dd_saved["curveCode"] == "interest_rates_alt"
    ), dd_saved
    assert approver.call("fx/currency-discount-defaults", dd_body) == dd_saved
    dd_conflict = approver.call(
        "fx/currency-discount-defaults",
        {**dd_body, "curveCode": "interest_rates"},
        expected=409,
    )
    assert dd_conflict["code"] == "currency_discount_request_conflict", dd_conflict
    dd_revert = approver.call(
        "fx/currency-discount-defaults",
        {**dd_body, "requestId": str(uuid4()), "curveCode": "interest_rates"},
    )
    assert (
        dd_revert["changed"] is True and dd_revert["curveCode"] == "interest_rates"
    ), dd_revert
    print(
        "PASS FX currency discount default HTTP: the approver's save, D238 replay, 409 conflict and revert",
        flush=True,
    )

    # 6. Book a synthetic futures trade (non-zero USD PV) and verify Blotter reportingFx + Portfolio Risk reportingFx & FX Delta/Gamma!
    trader = PreviewClient(url)
    trader.bootstrap()
    trader.call("profile", {"profile": "trader"})
    book = "d1000000-0000-0000-0000-000000000001"
    base_ctx = {
        "snapshotId": snap_id,
        "knowledgeMode": "current",
        "convention": "trading_workspace_v1",
    }
    fut_ctx = {**base_ctx, "convention": "contract_lot_execution_pnl_v2"}
    futures_cat = trader.call("futures/catalog", fut_ctx)
    contract = next(k for k in futures_cat["contracts"] if k["curve"] == "future")
    exec_price = str(Decimal(contract["mark"]) - Decimal(contract["tick"]))
    booked_fut = trader.call(
        "futures/book",
        {
            **fut_ctx,
            **trade_booking(),
            **futures_brokers(trade_booking()),
            "operationId": str(uuid4()),
            "bookId": book,
            "curve": contract["curve"],
            "contractId": contract["id"],
            "definitionRevisionId": contract["definitionRevisionId"],
            "lots": "10",
            "executionPrice": exec_price,
        },
    )
    assert booked_fut["tradeId"], booked_fut

    reporting_fx = {
        "currency": {"revision": ref_obj, "code": "eur"},
        "numericalPolicy": "fx_reporting_leaf_half_even_18_v1",
        "valuePolicy": "fx_declared_current_pv_v1",
        "paths": [],
        "table": {
            "tableId": table_id,
            "revision": 2,
            "paths": [
                {
                    "currency": {"revision": ref_obj, "code": "usd"},
                    "legs": [
                        {
                            "baseCurrency": "eur",
                            "quoteCurrency": "usd",
                            "inverse": True,
                        }
                    ],
                }
            ],
        },
    }
    blotter_view = {
        "mode": "trades",
        "bookIds": [book],
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
    }
    # Pivot mode refuses reportingFx explicitly rather than silently dropping it.
    pivot_refused = trader.call(
        "trading/blotter",
        {
            "context": base_ctx,
            "view": {**blotter_view, "mode": "pivot"},
            "reportingFx": reporting_fx,
        },
        expected=422,
    )
    assert pivot_refused["code"] == "blotter_reporting_fx_pivot", pivot_refused

    blotter = trader.call(
        "trading/blotter",
        {"context": base_ctx, "view": blotter_view, "reportingFx": reporting_fx},
    )
    row = next(h for h in blotter["holdings"] if h["tradeId"] == booked_fut["tradeId"])
    native_pv = Fraction(row["executionPnl"])
    assert native_pv != 0, row
    # Inverse EUR/USD = 1.25 -> factor = 4/5 = 0.8
    expected_eur_pv = native_pv * Fraction(4, 5)
    assert Fraction(row["reportingExecutionPnl"]) == expected_eur_pv, row
    assert row["reportingCurrency"] == "EUR", row
    assert blotter["reportingTotals"]["currencyLabel"] == "EUR", blotter[
        "reportingTotals"
    ]
    assert Fraction(blotter["reportingTotals"]["executionPnl"]) == expected_eur_pv, (
        blotter["reportingTotals"]
    )
    # A saved default reporting currency (D644) is not an input: the same read without a selection stays native.
    saved_default = {"currency": "eur", "tableId": reporting_fx["table"]["tableId"]}
    assert trader.call(
        "fx/reporting-default", {"requestId": str(uuid4()), **saved_default}
    ) == {"default": saved_default}
    native = trader.call("trading/blotter", {"context": base_ctx, "view": blotter_view})
    native_row = next(
        h for h in native["holdings"] if h["tradeId"] == booked_fut["tradeId"]
    )
    assert Fraction(native_row["executionPnl"]) == native_pv, native_row
    assert native.get("reportingTotals") is None, native.get("reportingTotals")
    assert not any(key.startswith("reporting") for key in native_row), native_row
    assert trader.call(
        "fx/reporting-default",
        {"requestId": str(uuid4()), "currency": None, "tableId": None},
    ) == {"default": None}
    print(
        f"PASS Blotter reportingFx HTTP: pivot-mode refusal + native {native_pv} USD execution P&L translated via table Rev 2 to {expected_eur_pv} EUR; with a default reporting currency saved, the read without a selection stays native",
        flush=True,
    )

    # Portfolio Risk with reportingFx + symmetric EUR/USD bump -> verify exact non-zero FX Delta & FX Gamma!
    risk_client = PreviewClient(url)
    risk_client.bootstrap()
    risk_client.call("profile", {"profile": "risk"})
    risk_cat = risk_client.call(
        "portfolio/risk/catalog",
        {"context": base_ctx, "bookIds": [book], "portfolioIds": []},
    )
    retained_ctx = {
        **base_ctx,
        "knowledgeMode": "retained",
        "contextId": risk_cat["context"]["contextId"],
    }
    fut_factor = next(f for f in risk_cat["factors"] if "future" in f["curves"])
    risk_body = {
        "context": retained_ctx,
        "bookIds": [book],
        "portfolioIds": [],
        "detail": "holdings",
        "bumps": [
            {
                "factor": fut_factor["factor"],
                "size": "0.1",
                "convention": risk_cat["bumpConvention"],
            }
        ],
        "convention": risk_cat["convention"],
        "numericalPolicy": risk_cat["numericalPolicy"],
        "pricingPolicy": risk_cat["pricingPolicy"],
        "stress": [],
        "reportingFx": reporting_fx,
        "fxBumps": [
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "size": "0.01",
                "convention": "symmetric_absolute_fx_rate_bump_v1",
            }
        ],
    }
    # Negative risk.jobs FX contract refusals.
    no_rfx_body = {k: v for k, v in risk_body.items() if k != "reportingFx"}
    no_rfx_refused = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": no_rfx_body},
        expected=422,
    )
    assert no_rfx_refused["code"] == "fx_risk_input", no_rfx_refused

    joint_fx_body = {
        **risk_body,
        "bumps": [],
        "joint": {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": {
                "id": "fx_mode_check",
                "version": "1",
                "convention": "named_joint_scenarios_v1",
                "scenarios": [
                    {
                        "id": "s1",
                        "label": "Synthetic up",
                        "shifts": [
                            {
                                "factor": fut_factor["factor"],
                                "size": "0.1",
                                "convention": "curve_shift_parent_additive_v1",
                            }
                        ],
                    }
                ],
            },
            "derivatives": None,
        },
    }
    mode_refused = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": joint_fx_body},
        expected=422,
    )
    assert mode_refused["code"] == "fx_risk_mode_unsupported", mode_refused

    risk_report = risk_client.call("portfolio/risk", risk_body)
    rcr = risk_report["reportingCurrencyRisk"]
    assert (
        rcr is not None
        and rcr["currencyLabel"] == "EUR"
        and rcr["tableName"] == "Synthetic desk FX table"
    ), rcr
    measure = rcr["measures"][0]
    assert Fraction(measure["portfolioTotal"]) == expected_eur_pv, measure
    fx_sens = measure["fxSensitivities"][0]
    assert fx_sens["pair"] == "EUR/USD", fx_sens
    port_vals = fx_sens["portfolio"]
    assert Fraction(port_vals["base"]) == expected_eur_pv, port_vals
    delta = Fraction(port_vals["delta"])
    gamma = Fraction(port_vals["gamma"])
    # Inverse-pair translation PV(R) = PV_USD / R:
    # For PV_USD > 0, d(PV_USD / R)/dR < 0 (negative delta) and d²(PV_USD / R)/dR² > 0 (positive gamma convexity)!
    assert (delta < 0) == (native_pv > 0), (
        f"Unexpected FX delta sign: {delta} for native PV {native_pv}"
    )
    assert (gamma > 0) == (native_pv > 0), (
        f"Unexpected FX gamma convexity: {gamma} for native PV {native_pv}"
    )

    # Queue futures-only FX reporting risk job (D563) + verify D238 replay, 409 conflict, RLS & immutability.
    job1_req_id = str(uuid4())
    queued1 = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": job1_req_id, "request": risk_body},
    )
    job1_id = queued1["id"]
    assert queued1["state"] == "queued", queued1
    replay1 = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": job1_req_id, "request": risk_body},
    )
    assert replay1["id"] == job1_id, replay1
    conflict_body = {
        **risk_body,
        "fxBumps": [{**risk_body["fxBumps"][0], "size": "0.02"}],
    }
    conflict1 = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": job1_req_id, "request": conflict_body},
        expected=409,
    )
    assert conflict1["code"] == "risk_job_conflict", conflict1

    pin_count_1 = query(
        f"SELECT count(*) FROM risk.job_fx_tables WHERE job_id='{job1_id}' AND purpose='reporting_fx_v1' AND revision=2;"
    )
    assert pin_count_1 == "1", (
        f"Expected 1 reporting_fx_v1 pin for job1, got {pin_count_1}"
    )

    # Verify RLS / REVOKE blocks direct access by runtime & worker roles, and UPDATE/DELETE is immutable.
    for role in ("preview_runtime", "openetrm_risk_worker"):
        denied = False
        try:
            query(
                f"BEGIN;SET LOCAL SESSION AUTHORIZATION {role};SELECT count(*) FROM risk.job_fx_tables;ROLLBACK;"
            )
        except RuntimeError as exc:
            denied = "permission denied" in str(exc).lower()
        assert denied, (
            f"Expected direct SELECT on risk.job_fx_tables to be denied for {role}"
        )
    imm_refused = False
    try:
        query(
            f"BEGIN;DELETE FROM risk.job_fx_tables WHERE job_id='{job1_id}';ROLLBACK;"
        )
    except RuntimeError:
        imm_refused = True
    assert imm_refused, (
        "Expected DELETE on risk.job_fx_tables to be refused by immutability trigger"
    )

    # Persist & publish a DB-backed fx_convert custom curve (0529) converting eur_gas_forward (EUR/MMBtu) -> USD/MMBtu via desk_fx_live@2.
    fx_curve_def = {
        "code": "eur_gas_in_usd",
        "name": "Synthetic EUR gas converted to USD",
        "output": "result",
        "nodes": [
            {
                "id": "source",
                "kind": "source",
                "parameters": {"curve": "eur_gas_forward"},
                "inputs": {},
            },
            {
                "id": "select",
                "kind": "select",
                "parameters": {
                    "mode": "positions",
                    "first": "1",
                    "count": "1",
                    "binding": "each_sample",
                },
                "inputs": {"source": "source"},
            },
            {
                "id": "dates",
                "kind": "dates",
                "parameters": {
                    "mode": "context",
                    "sampling": "context_utc_time",
                    "corrections": "exact_context_frame_history_latest_visible",
                },
                "inputs": {},
            },
            {
                "id": "sample",
                "kind": "sample",
                "parameters": {},
                "inputs": {"selection": "select", "dates": "dates"},
            },
            {
                "id": "convert",
                "kind": "fx_convert",
                "parameters": {
                    "targetCurrency": "usd",
                    "targetQuantity": "test_gas_quantity",
                    "targetMultiplier": "1",
                    "fxSource": "desk_fx_live@2",
                    "fxDateBasis": "spot",
                    "conversionPolicy": "fx_and_unit_exact_conversion_v1",
                },
                "inputs": {"values": "sample"},
            },
            {
                "id": "result",
                "kind": "output",
                "parameters": {},
                "inputs": {"values": "convert"},
            },
        ],
    }
    saved_cc = editor.call(
        "custom-curves/save",
        {
            "requestId": str(uuid4()),
            "snapshotId": snap_id,
            "definition": fx_curve_def,
            "layout": {},
        },
    )
    assert saved_cc["state"] == "draft" and saved_cc["version"] == 1, saved_cc
    published_cc = approver.call(
        "custom-curves/publish",
        {
            "requestId": str(uuid4()),
            "snapshotId": snap_id,
            "id": saved_cc["id"],
            "version": saved_cc["version"],
            "generation": saved_cc["generation"],
            "shockDefault": {"basis": "absolute", "amount": "0.01", "ticks": None},
        },
    )
    assert published_cc["state"] == "published", published_cc
    cc_preview = editor.call(
        "custom-curves/preview",
        {
            "snapshotId": snap_id,
            "definition": fx_curve_def,
            "id": published_cc["id"],
            "version": published_cc["version"],
        },
    )
    # 4.00 EUR/MMBtu * 1.25 EUR/USD = 5.00 USD/MMBtu
    pt0 = cc_preview["points"][0]["price"]
    assert Fraction(pt0["numerator"]) / Fraction(pt0["denominator"]) == Fraction(
        5, 1
    ), cc_preview

    # Book a USD swap referencing the published fx_convert custom curve (native PV = (5.00 - 4.50) * 100 = +50 USD).
    swap_ctx = {**base_ctx, "convention": "independent_side_financial_swap_v2"}
    swap_cat = trader.call("swaps/catalog", swap_ctx)
    usd_idx = next(
        i
        for i in swap_cat["indices"]
        if i["curve"] == "base_forward" and i["definitionRevisionId"] == def_rev
    )
    fx_proj = next(
        p["reference"]
        for p in usd_idx["customProjections"]
        if p["reference"]["curveId"] == published_cc["id"]
    )
    payment = {
        "frequency": "monthly",
        "rule": "days_after_period_end",
        "days": 18,
        "dayOfMonth": None,
        "dayBasis": "calendar_days",
        "shortMonth": None,
        "adjustment": "unadjusted",
        "calendar": None,
        "implementation": "monthly_payment_date_rules_v1",
    }
    swap_book_body = {
        **swap_ctx,
        **trade_booking(),
        "operationId": str(uuid4()),
        "bookId": book,
        "definitionRevisionId": usd_idx["definitionRevisionId"],
        "commodity": usd_idx["commodity"],
        "quantity": "100",
        "fixedCoefficient": "-1",
        "discounting": False,
        "fixed": {
            "calendarPolicy": all_dates_policy(observation=False),
            "price": "4.50",
            "currency": usd_idx["currencyCode"],
            "deliveryFrom": "2021-01-01",
            "deliveryTo": "2021-02-01",
            "paymentSchedule": payment,
        },
        "floating": {
            "calendarPolicy": all_dates_policy(observation=True),
            "spread": "0",
            "settlement": {
                "mode": "curve_target",
                "index": None,
                "projectionPolicy": None,
            },
            "curve": usd_idx["curve"],
            "index": usd_idx["index"],
            "currency": usd_idx["currencyCode"],
            "deliveryFrom": "2021-01-01",
            "deliveryTo": "2021-02-01",
            "paymentSchedule": payment,
            "resetFrequency": "monthly",
            "averagingMethod": "none",
            "customProjection": fx_proj,
        },
    }
    booked_swap = trader.call("swaps/book", swap_book_body)
    assert booked_swap["tradeId"], booked_swap

    # Re-capture retained context (now including the booked FX-converted custom curve swap!)
    risk_cat2 = risk_client.call(
        "portfolio/risk/catalog",
        {"context": base_ctx, "bookIds": [book], "portfolioIds": []},
    )
    retained_ctx2 = {
        **base_ctx,
        "knowledgeMode": "retained",
        "contextId": risk_cat2["context"]["contextId"],
    }
    eur_factor = next(
        f for f in risk_cat2["factors"] if "eur_gas_forward" in f["curves"]
    )
    risk_body2 = {
        **risk_body,
        "context": retained_ctx2,
        "bumps": [
            {
                "factor": eur_factor["factor"],
                "size": "0.1",
                "convention": risk_cat2["bumpConvention"],
            }
        ],
    }
    interactive2 = risk_client.call("portfolio/risk", risk_body2)
    rcr2 = interactive2["reportingCurrencyRisk"]
    swap_measure = next(
        m for m in rcr2["measures"] if m["measure"] == "swap_present_value"
    )
    # Swap native PV(R) = (4.00 * R - 4.50) * 100 in USD; reporting EUR PV(R) = (400*R - 450) / R = 400 - 450/R.
    # Under fx_reporting_leaf_half_even_18_v1:
    # Base (1.25): 400 - 360 = 40 EUR;
    # Up (1.26): 54 / 1.26 = 300/7 -> 42.857142857142857143 EUR;
    # Down (1.24): 46 / 1.24 = 1150/31 -> 37.096774193548387097 EUR!
    swap_fx_port = swap_measure["fxSensitivities"][0]["portfolio"]
    assert Decimal(swap_fx_port["base"]) == Decimal(40), swap_fx_port
    assert Decimal(swap_fx_port["up"]) == Decimal("42.857142857142857143"), swap_fx_port
    assert Decimal(swap_fx_port["down"]) == Decimal("37.096774193548387097"), (
        swap_fx_port
    )

    job2_req_id = str(uuid4())
    queued2 = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": job2_req_id, "request": risk_body2},
    )
    job2_id = queued2["id"]
    pin_purposes = sorted(
        query(
            f"SELECT purpose FROM risk.job_fx_tables WHERE job_id='{job2_id}' AND revision=2 ORDER BY purpose;"
        ).splitlines()
    )
    assert pin_purposes == ["custom_curve_fx_v1", "reporting_fx_v1"], pin_purposes

    # Save Rev 3 (EUR/USD = 1.40) AFTER queueing both jobs and BEFORE running the worker to prove immutability!
    entries_rev3 = [{**entries_rev1[0], "rate": "1.40"}, *entries_rev1[1:]]
    saved_rev3 = editor.call(
        "fx/tables/save",
        {
            **save_body,
            "requestId": str(uuid4()),
            "expectedRevision": 2,
            "effectiveAt": "2020-12-19T16:00:00Z",
            "reason": "Post-queue FX table revision 3 (1.40), effective the next day, must not alter pinned Rev 2 worker jobs",
            "entries": entries_rev3,
        },
    )
    assert saved_rev3["revision"] == 3, saved_rev3

    assert run_worker is not None, (
        "run_worker is required for durable FX risk job verification"
    )
    run_worker()
    run_worker()

    done1 = risk_client.call(f"portfolio/risk/jobs/{job1_id}")
    assert done1["state"] == "completed", done1
    assert (
        done1["result"]["reportingCurrencyRisk"] == risk_report["reportingCurrencyRisk"]
    ), (
        done1["result"]["reportingCurrencyRisk"],
        risk_report["reportingCurrencyRisk"],
    )
    assert done1["result"]["factors"] == risk_report["factors"], (
        done1["result"]["factors"],
        risk_report["factors"],
    )

    done2 = risk_client.call(f"portfolio/risk/jobs/{job2_id}")
    assert done2["state"] == "completed", done2
    assert (
        done2["result"]["reportingCurrencyRisk"]
        == interactive2["reportingCurrencyRisk"]
    ), (
        done2["result"]["reportingCurrencyRisk"],
        interactive2["reportingCurrencyRisk"],
    )
    assert done2["result"]["factors"] == interactive2["factors"], (
        done2["result"]["factors"],
        interactive2["factors"],
    )

    print(
        f"PASS Portfolio Risk & durable risk-worker FX (D563): interactive + worker bit-for-bit parity on Rev 2 (despite post-queue Rev 3), "
        f"DB-persisted fx_convert custom curve dual-pin (base=40 EUR, up=300/7, down=1150/31), RLS/immutability, and EUR/USD delta={delta}, gamma={gamma}",
        flush=True,
    )

    # 8. Phase 4B (D565): Bookable FX Forward & FX Swap hedges, D516 cross-book unit reuse, Blotter with/without fxValuation,
    #    and interactive + durable worker FX-only sensitivity runs pinned to instrument_fx_v1.
    book_b = "d1000000-0000-0000-0000-000000000002"
    fx_trade_ctx = {**base_ctx, "convention": "fx_trade_v1"}
    fx_cat = trader.call("fx/trades/catalog", {"context": fx_trade_ctx})
    assert fx_cat["canBook"] is True and len(fx_cat["fxTables"]) >= 1, fx_cat
    fx_owner = fx_cat["ownerId"]

    # Explicit fxValuation pinning desk_fx_live Rev 2 (EUR/USD spot 2020-12-18 = 1.25, forward 2021-06-18 = 1.22).
    fx_val_rev2 = {
        "tableId": table_id,
        "revision": 2,
        "paths": [
            {
                "fromCurrency": "eur",
                "toCurrency": "usd",
                "legs": [
                    {
                        "baseCurrency": "eur",
                        "quoteCurrency": "usd",
                        "inverse": False,
                    }
                ],
            }
        ],
    }

    fwd_terms = {
        "instrumentKind": "fx_forward",
        "referenceCatalogId": ref_cat,
        "referenceRevisionId": ref_rev,
        "baseCurrency": "eur",
        "quoteCurrency": "usd",
        "valuationCurrency": "usd",
        "valuationPolicy": "fx_two_curve_spot_pv_v1",
        "direction": "buy_base",
        "baseNotional": "1000000",
        "nearValueDate": "2021-06-18",
        "nearRate": "1.20",
        "farValueDate": None,
        "farRate": None,
        "farBaseNotional": None,
        "farBaseRatioNum": None,
        "farBaseRatioDen": None,
        "discounting": False,
    }
    # Undiscounted TwoCurveSpotPv: PV = 1,000,000 * (1.25 - 1.20) = +50,000 USD!
    fwd_preview = trader.call(
        "fx/trades/preview",
        {"context": fx_trade_ctx, "terms": fwd_terms, "fxValuation": fx_val_rev2},
    )
    assert Fraction(fwd_preview["valuation"]["presentValue"]) == Fraction(50000), (
        fwd_preview
    )

    fwd1_op = str(uuid4())
    fwd1_id = str(uuid4())
    fwd1_body = {
        "context": fx_trade_ctx,
        "operationId": fwd1_op,
        "tradeId": fwd1_id,
        "ownerId": fx_owner,
        "bookId": book,
        "tradeDate": "2020-12-18",
        **trade_booking(),
        "terms": fwd_terms,
    }
    booked_fwd1 = trader.call("fx/trades/book", fwd1_body)
    assert booked_fwd1["changed"] is True and booked_fwd1["tradeId"] == fwd1_id, (
        booked_fwd1
    )
    # D238 exact HTTP booking replay returns identical receipt!
    replayed_fwd1 = trader.call("fx/trades/book", fwd1_body)
    assert replayed_fwd1 == booked_fwd1, (replayed_fwd1, booked_fwd1)
    status_fwd1 = trader.call(
        "fx/trades/status",
        {"context": fx_trade_ctx, "ownerId": fx_owner, "operationId": fwd1_op},
    )
    assert status_fwd1 == booked_fwd1, status_fwd1

    # D516 cross-book unit reuse: Book B books sell_base 400,000 with identical canonical economics -> same instrumentId, distinct bindingId!
    fwd2_id = str(uuid4())
    booked_fwd2 = trader.call(
        "fx/trades/book",
        {
            **fwd1_body,
            "operationId": str(uuid4()),
            "tradeId": fwd2_id,
            "bookId": book_b,
            "terms": {
                **fwd_terms,
                "direction": "sell_base",
                "baseNotional": "400000",
            },
        },
    )
    assert booked_fwd2["instrumentId"] == booked_fwd1["instrumentId"], (
        booked_fwd1,
        booked_fwd2,
    )
    assert booked_fwd2["bindingId"] != booked_fwd1["bindingId"], (
        booked_fwd1,
        booked_fwd2,
    )

    # Uneven FX Swap (ObservedForwardPv, undiscounted):
    # Near 2020-12-18 (F=1.25): buy 1,000,000 EUR @ 1.24 -> +10,000 USD;
    # Far  2021-06-18 (F=1.22): sell 1,500,000 EUR @ 1.21 -> -15,000 USD;
    # Total PV = -5,000 USD!
    # M4 regression: explicit conflicting farBaseRatioNum/Den is refused cleanly (never silently overwritten).
    bad_ratio_refused = trader.call(
        "fx/trades/book",
        {
            **fwd1_body,
            "operationId": str(uuid4()),
            "tradeId": str(uuid4()),
            "bookId": book,
            "terms": {
                **fwd_terms,
                "instrumentKind": "fx_swap",
                "valuationPolicy": "fx_observed_forward_pv_v1",
                "nearValueDate": "2020-12-18",
                "nearRate": "1.24",
                "farValueDate": "2021-06-18",
                "farRate": "1.21",
                "farBaseNotional": "1500000",
                "farBaseRatioNum": "9",
                "farBaseRatioDen": "1",
            },
        },
        expected=422,
    )
    assert bad_ratio_refused["code"] == "fx_trade_input", bad_ratio_refused

    swap_fx_id = str(uuid4())
    booked_fx_swap = trader.call(
        "fx/trades/book",
        {
            **fwd1_body,
            "operationId": str(uuid4()),
            "tradeId": swap_fx_id,
            "bookId": book,
            "terms": {
                **fwd_terms,
                "instrumentKind": "fx_swap",
                "valuationPolicy": "fx_observed_forward_pv_v1",
                "nearValueDate": "2020-12-18",
                "nearRate": "1.24",
                "farValueDate": "2021-06-18",
                "farRate": "1.21",
                "farBaseNotional": "1500000",
            },
        },
    )
    assert booked_fx_swap["changed"] is True, booked_fx_swap
    read_fx_swap = trader.call(
        "fx/trades/get", {"context": fx_trade_ctx, "tradeId": swap_fx_id}
    )
    assert len(read_fx_swap["sides"]) == 4, read_fx_swap
    val_fx_swap = trader.call(
        "fx/trades/valuation",
        {"context": fx_trade_ctx, "tradeId": swap_fx_id, "fxValuation": fx_val_rev2},
    )
    assert Fraction(val_fx_swap["presentValue"]) == Fraction(-5000), val_fx_swap

    # Blotter without fxValuation -> FX positions explicitly report unavailableReason='fx_table_not_selected'.
    blotter_view = {
        "mode": "trades",
        "bookIds": [book, book_b],
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
    }
    blotter_no_fx = trader.call(
        "trading/blotter", {"context": base_ctx, "view": blotter_view}
    )
    no_fx_fwd = next(h for h in blotter_no_fx["holdings"] if h["tradeId"] == fwd1_id)
    assert (
        no_fx_fwd["presentValue"] is None
        and no_fx_fwd["unavailableReason"] == "fx_table_not_selected"
    ), no_fx_fwd

    # Blotter WITH explicit fxValuation (Rev 2) -> exact PVs (+50,000, -20,000, -5,000 USD)!
    blotter_with_fx = trader.call(
        "trading/blotter",
        {
            "context": base_ctx,
            "view": blotter_view,
            "fxValuation": fx_val_rev2,
        },
    )
    by_trade = {h["tradeId"]: h for h in blotter_with_fx["holdings"]}
    assert Fraction(by_trade[fwd1_id]["presentValue"]) == Fraction(50000), by_trade[
        fwd1_id
    ]
    assert Fraction(by_trade[fwd2_id]["presentValue"]) == Fraction(-20000), by_trade[
        fwd2_id
    ]
    assert Fraction(by_trade[swap_fx_id]["presentValue"]) == Fraction(-5000), by_trade[
        swap_fx_id
    ]

    # FX-only Portfolio Risk (bumps=[], fxValuation Rev 2, reportingFx EUR Rev 2, fxBumps=[EUR/USD ±0.01])!
    fx_risk_cat = risk_client.call(
        "portfolio/risk/catalog",
        {
            "context": base_ctx,
            "bookIds": [book, book_b],
            "portfolioIds": [],
            "tradeIds": [fwd1_id, fwd2_id, swap_fx_id],
            "fxValuation": fx_val_rev2,
        },
    )
    fx_retained_ctx = {
        **base_ctx,
        "knowledgeMode": "retained",
        "contextId": fx_risk_cat["context"]["contextId"],
    }
    fx_only_risk_body = {
        "context": fx_retained_ctx,
        "bookIds": [book, book_b],
        "portfolioIds": [],
        "tradeIds": [fwd1_id, fwd2_id, swap_fx_id],
        "bumps": [],
        "convention": fx_risk_cat["convention"],
        "numericalPolicy": fx_risk_cat["numericalPolicy"],
        "pricingPolicy": fx_risk_cat["pricingPolicy"],
        "detail": "books",
        "stress": [],
        "fxValuation": fx_val_rev2,
        "reportingFx": reporting_fx,
        "fxBumps": [
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "size": "0.01",
                "convention": "symmetric_absolute_fx_rate_bump_v1",
            }
        ],
    }
    # H2 regression: unknown currency in fxBumps returns 422 fx_bump (not 500), and all-excluded portfolio + reportingFx succeeds cleanly.
    bad_bump_ccy = risk_client.call(
        "portfolio/risk",
        {
            **fx_only_risk_body,
            "fxBumps": [
                {
                    "baseCurrency": "zzz",
                    "quoteCurrency": "usd",
                    "size": "0.01",
                    "convention": "symmetric_absolute_fx_rate_bump_v1",
                }
            ],
        },
        expected=422,
    )
    assert bad_bump_ccy["code"] == "fx_bump", bad_bump_ccy

    all_excluded_rfx = risk_client.call(
        "portfolio/risk",
        {
            **fx_only_risk_body,
            "fxValuation": None,
        },
        expected=422,
    )
    assert all_excluded_rfx["code"] == "risk_position", all_excluded_rfx

    interactive_fx = risk_client.call("portfolio/risk", fx_only_risk_body)
    assert interactive_fx["factors"] == [], interactive_fx
    assert len(interactive_fx["fxRisk"]) == 1, interactive_fx
    native_fx_totals = {
        (t["measure"], t["bookId"]): t["values"]
        for t in interactive_fx["fxRisk"][0]["totals"]
    }
    # Book A FX Forward: PV(S) = 1,000,000*(S-1.20) -> Base=50,000, Up=60,000, Down=40,000, Delta=+1,000,000, Gamma=0!
    fwd_a = native_fx_totals[("fx_forward_present_value", book)]
    assert Fraction(fwd_a["base"]) == Fraction(50000), fwd_a
    assert Fraction(fwd_a["delta"]) == Fraction(1000000), fwd_a
    assert Fraction(fwd_a["gamma"]) == Fraction(0), fwd_a
    # Book B FX Forward: PV(S) = -400,000*(S-1.20) -> Base=-20,000, Delta=-400,000, Gamma=0!
    fwd_b = native_fx_totals[("fx_forward_present_value", book_b)]
    assert Fraction(fwd_b["base"]) == Fraction(-20000), fwd_b
    assert Fraction(fwd_b["delta"]) == Fraction(-400000), fwd_b
    # Book A FX Swap: PV(S) = 1,000,000*(S_near-1.24) - 1,500,000*(S_far-1.21) -> Delta = 1,000,000 - 1,500,000 = -500,000!
    swap_a = native_fx_totals[("fx_swap_present_value", book)]
    assert Fraction(swap_a["base"]) == Fraction(-5000), swap_a
    assert Fraction(swap_a["delta"]) == Fraction(-500000), swap_a
    assert Fraction(swap_a["gamma"]) == Fraction(0), swap_a

    # Queue FX-only risk job, verify instrument_fx_v1 + reporting_fx_v1 pins, save Rev 4 (1.60), run worker, verify bit-for-bit parity!
    queued_fx = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": fx_only_risk_body},
    )
    job_fx_id = queued_fx["id"]
    fx_job_pins = sorted(
        query(
            f"SELECT purpose FROM risk.job_fx_tables WHERE job_id='{job_fx_id}' AND revision=2 ORDER BY purpose;"
        ).splitlines()
    )
    assert fx_job_pins == ["instrument_fx_v1", "reporting_fx_v1"], fx_job_pins

    entries_rev4 = [{**entries_rev1[0], "rate": "1.60"}, *entries_rev1[1:]]
    saved_rev4 = editor.call(
        "fx/tables/save",
        {
            **save_body,
            "requestId": str(uuid4()),
            "expectedRevision": 3,
            "effectiveAt": "2020-12-19T16:00:00Z",
            "reason": "Post-queue FX table revision 4 (1.60), effective the next day, must not alter pinned Rev 2 instrument_fx_v1 worker job",
            "entries": entries_rev4,
        },
    )
    assert saved_rev4["revision"] == 4, saved_rev4

    run_worker()
    done_fx = risk_client.call(f"portfolio/risk/jobs/{job_fx_id}")
    assert done_fx["state"] == "completed", done_fx
    assert done_fx["result"]["fxRisk"] == interactive_fx["fxRisk"], (
        done_fx["result"]["fxRisk"],
        interactive_fx["fxRisk"],
    )
    assert (
        done_fx["result"]["reportingCurrencyRisk"]
        == interactive_fx["reportingCurrencyRisk"]
    ), (
        done_fx["result"]["reportingCurrencyRisk"],
        interactive_fx["reportingCurrencyRisk"],
    )
    print(
        "PASS FX Forward & FX Swap end-to-end HTTP + durable worker (D565): D516 cross-book reuse, D238 replay, "
        "Blotter explicit fxValuation vs fx_table_not_selected, FX-only sensitivity run (fwd Delta=+1000000/-400000, swap Delta=-500000), "
        "and durable instrument_fx_v1 + reporting_fx_v1 worker bit-for-bit parity despite post-queue Rev 4",
        flush=True,
    )

    check_table_in_force(
        {"viewer": viewer, "editor": editor, "trader": trader, "risk": risk_client},
        snap_id,
        {
            "context": base_ctx,
            "futuresTradeId": booked_fut["tradeId"],
            "blotterView": blotter_view,
            "fxForward": fwd_terms,
        },
        save_body,
        {
            "reportingFx": reporting_fx,
            "fxValuation": fx_val_rev2,
            "fxRisk": fx_only_risk_body,
            "fxCurve": fx_curve_def,
        },
        Contexts(query, manifest),
        manifest["catalogId"],
    )
    check_translated_pnl(
        url, trader, editor, frame, book, base_ctx, save_body, reporting_fx
    )

    # 9. Recorded close hydration (header-only close frame -> MarketCloses.Hydrate) & approver historical write refusal.
    from close_session_fixture import record as record_close

    recorded = record_close(approver, frame, "Synthetic FX workspace close")
    recorded_id = recorded["id"]
    editor_close_frame_id = None
    for who, expected_perms in [
        (
            editor,
            {
                "canWriteTables": True,
                "canImportFixings": True,
                "canSealDefaults": False,
            },
        ),
        (
            approver,
            {
                "canWriteTables": False,
                "canImportFixings": False,
                "canSealDefaults": True,
            },
        ),
        (
            viewer,
            {
                "canWriteTables": False,
                "canImportFixings": False,
                "canSealDefaults": False,
            },
        ),
    ]:
        nav_ws = who.call("workspace")
        close_frame = next(
            f for f in nav_ws["frames"] if f.get("originCloseId") == recorded_id
        )
        if who is editor:
            editor_close_frame_id = close_frame["id"]
        close_fx = who.call(f"fx/workspace?snapshotId={close_frame['id']}")
        assert close_fx["context"]["effectiveOn"] == "2020-12-18", close_fx["context"]
        assert close_fx["permissions"] == expected_perms, (
            close_fx["permissions"],
            expected_perms,
        )
        assert any(
            t["tableId"] == table_id and t["revision"] == 4
            for t in close_fx["fxTables"]
        ), close_fx["fxTables"]

    # Replacing a recorded close refuses stale close reads on GET /api/fx/workspace (D334/D375).
    replacement = record_close(approver, frame, "Synthetic FX workspace replacement close")
    assert replacement["id"] != recorded_id, replacement
    replaced_err = editor.call(
        f"fx/workspace?snapshotId={editor_close_frame_id}",
        expected=422,
    )
    assert replaced_err["code"] == "close_replaced", replaced_err
    # The calculators read in the page's view, so they refuse the replaced close too (D647).
    replaced_convert = editor.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 4,
            "snapshotId": editor_close_frame_id,
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "numericalPolicy": NUMERICAL_POLICY,
            "useUniqueSuggestedPath": True,
        },
        expected=422,
    )
    assert replaced_convert["code"] == "close_replaced", replaced_convert

    approver.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_after_rev1,
            "mode": "at",
            "selection": "latest_correction",
        },
    )
    approver_hist_refused = approver.call(
        "fx/currency-discount-defaults",
        {
            "requestId": str(uuid4()),
            "definitionRevisionId": def_rev,
            "currencyCode": "usd",
            "curveCode": "interest_rates_alt",
            "effectiveAt": "2020-12-18T16:00:00Z",
        },
        expected=422,
    )
    assert approver_hist_refused["code"] == "historical_read_only", approver_hist_refused
    approver.call("market/current", {})
    print(
        "PASS FX workspace recorded-close hydration, role permissions on recorded closes, and approver historical write refusal",
        flush=True,
    )
    if native_check is not None:
        close = check_scheduled_fx_receipts(
            query, manifest, editor, approver, native_check
        )
        check_blotter_reporting_timing(
            trader,
            base_ctx,
            book,
            ref_obj,
            manifest["revisionId"],
            close,
            fx_val_rev2,
            booked_swap["tradeId"],
        )
