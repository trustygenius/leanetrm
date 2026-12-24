"""Curve-owned captured-hour fixing checks in the runner's disposable fixture.

All prices, identities and collection events are synthetic. UTC operating grids
use the installed New York clock; these checks assert no ISO release timetable.
"""

import json
import time
from collections.abc import Callable
from copy import deepcopy
from datetime import UTC, datetime, timedelta, timezone
from fractions import Fraction
from typing import Any
from uuid import uuid4

from exact_values import fraction, instant
from power_collection_fixture import Collector
from ppa_demo_terms import profile_terms
from preview_client import PreviewClient, initial_frame
from price_publication_fixture import index_binding

DIRECT = "flat_native_mark_replace_actual_v1"
WHOLE = "flat_whole_month_residual_v1"


def january_quotes(market: str, manifest: dict[str, Any]) -> str:
    """Supply live January marks on the synthetic RT product hub, including five daily refinements."""
    from check_power_product_resolution import LOCATION
    from demo_date_plan import declare_outside_plan
    from preview_fixture import CAT, REV, M, R

    definitions = []
    observations = []
    members: dict[str, list[str]] = {}
    pins = []
    for code in ("test_jan_peak", "test_jan_off", "test_jan_nested"):
        members[code] = []
        definitions.append(
            f"INSERT INTO market_data.curves VALUES({M},'{code}',{R},'test_power','{LOCATION}',"
            f"'test_power_outright','test_hourly_eastern','test_product_target','direct','fixture','trader_mark','Synthetic {code}');"
        )
    for index, price in enumerate([60, 30, 90, 90, 90, 90, 90]):
        start, end = (
            ("2021-01-01", "2021-02-01")
            if index < 2
            else (f"2021-01-0{index + 2}", f"2021-01-0{index + 3}")
        )
        contract, series, pin = (str(uuid4()) for _ in range(3))
        pins.append(pin)
        definitions.extend(
            [
                f"INSERT INTO market_data.contracts VALUES({M},'{contract}',{R},'forward','{start}','{end}','2021-01-31T23:00:00Z',NULL);",
                f"INSERT INTO market_data.series VALUES({M},'{series}','test_jan_{index}',{R},'{contract}','test_power_outright',NULL);",
            ]
        )
        observations.append(
            f"INSERT INTO market_data.observations VALUES('{CAT}','{pin}','{REV}','{series}',{R},'fixture','test_jan_{index}',"
            f"'1','trader_mark','final','2020-11-01T16:00:00Z',clock_timestamp(),{price},NULL);"
        )
        if index == 0:
            members["test_jan_peak"].append(contract)
        members["test_jan_off" if index == 1 else "test_jan_nested"].append(contract)
    for code, contracts in members.items():
        for ordinal, contract in enumerate(contracts):
            definitions.append(
                f"INSERT INTO market_data.curve_members VALUES({M},'{code}','{contract}',{ordinal});"
            )
    for at in ("2020-12-21T16:00:00Z", "2021-01-05T05:00:00Z", "2021-01-09T05:00:00Z"):
        snapshot = deepcopy(manifest["frames"][0])
        snapshot["at"] = at
        snapshot["curveContracts"].update(members)
        snapshot["observationIds"].extend(pins)
        manifest["frames"].append(snapshot)
    sql = "\n".join(definitions)
    declare_outside_plan(manifest, sql)
    market = market.replace(
        "UPDATE market_data.revisions SET",
        sql + "\nUPDATE market_data.revisions SET",
        1,
    )
    return (
        market.rsplit("COMMIT;", 1)[0] + "\n" + "\n".join(observations) + "\nCOMMIT;\n"
    )


def prepare(market: str, manifest: dict[str, Any]) -> str:
    """Extend the owned interval fixture with captured and monthly-quote pricing frames."""
    import re

    from check_power_product_resolution import prepare_market
    from interval_curve_fixture import OFF, block_contracts
    from preview_fixture import M

    frame = deepcopy(manifest["frames"][0])
    frame["at"] = (datetime.now(UTC) + timedelta(minutes=3)).isoformat()
    manifest["powerSettlementAt"] = frame["at"]
    manifest["frames"].append(frame)
    sparse = deepcopy(manifest["frames"][0])
    sparse["at"] = "2020-12-20T16:00:00Z"
    assert not any(f["at"] == sparse["at"] for f in manifest["frames"])
    sparse["curveContracts"]["test_power_offpeak_product_monthly"] = []
    excluded = {row[2] for row in block_contracts()[OFF]}
    sparse["observationIds"] = [
        oid for oid in sparse["observationIds"] if oid not in excluded
    ]
    manifest["powerProductSparseAt"] = sparse["at"]
    manifest["frames"].append(sparse)

    # This owned synthetic bundle must be effective at the timed valuation too.
    # It changes no market calendar, contract dates or publication convention.
    pattern = re.compile(
        r"INSERT INTO market_data.revision_periods VALUES \("
        + re.escape(M)
        + r",'2020-01-01','[0-9-]+'\);"
    )
    periods = pattern.findall(market)
    assert len(periods) == 1
    period = periods[0]
    market = prepare_market(
        market.replace(
            period,
            f"INSERT INTO market_data.revision_periods VALUES ({M},'2020-01-01','2032-01-01');",
            1,
        ),
        manifest,
    )
    return january_quotes(market, manifest)


def check_january_quotes(
    client: PreviewClient, query: Callable[[str], str], manifest: dict[str, Any]
) -> None:
    """Reopen published curve versions through the location binding and value the same peak Side."""
    from check_power_product_resolution import LOCATION, delivery, request

    client.call("profile", {"profile": "editor"})
    catalog = client.call("custom-curves")
    operator = next(
        op for op in catalog["operators"] if op["kind"] == "power_intervals"
    )
    field = next(f for f in operator["fields"] if f["key"] == "projectionPolicy")
    assert {o["value"] for o in field["options"]} == {DIRECT, WHOLE}
    previous = next(
        v
        for v in catalog["recipes"]
        if v["definition"]["code"] == "synthetic_rt_products"
    )
    product = next(
        p for p in catalog["powerProducts"] if p["code"] == "synthetic_graph_peak"
    )
    workspace = client.call("workspace")
    before, first, week = (
        initial_frame(workspace, day)["id"]
        for day in ("2020-12-21", "2021-01-05", "2021-01-09")
    )
    collector = Collector(
        query,
        manifest,
        {
            "rt": {
                "provider": "PJM",
                "sourceId": manifest["powerProductSource"],
                "clock": "synthetic_eastern",
            }
        },
    )

    def publish(policy: str, peak: str) -> None:
        nonlocal previous
        client.call("profile", {"profile": "editor"})
        recipe = deepcopy(previous["definition"])
        nodes = {n["id"]: n["parameters"] for n in recipe["nodes"]}
        nodes["peak"]["curve"] = peak
        nodes["off"]["curve"] = "test_jan_off"
        nodes["hours"].update(
            {"from": "2021-01-01", "to": "2021-02-01", "projectionPolicy": policy}
        )
        body = {
            "definition": recipe,
            "snapshotId": before,
            "layout": {},
            "id": previous["id"],
            "version": previous["version"],
            "generation": previous["generation"],
            "expectedState": "published",
        }
        if policy == DIRECT:
            invalid = deepcopy(recipe)
            next(n for n in invalid["nodes"] if n["kind"] == "power_intervals")[
                "parameters"
            ]["projectionPolicy"] = DIRECT + "+" + WHOLE
            assert (
                client.call(
                    "custom-curves/save",
                    {**body, "definition": invalid, "requestId": str(uuid4())},
                    expected=422,
                )["code"]
                == "recipe_definition"
            )
        draft = client.call("custom-curves/save", {**body, "requestId": str(uuid4())})
        client.call("profile", {"profile": "approver"})
        client.call(
            "custom-curves/publish",
            {
                "snapshotId": before,
                "requestId": str(uuid4()),
                "shockDefault": {"basis": "absolute", "amount": "0.01", "ticks": None},
                "id": draft["id"],
                "version": draft["version"],
                "generation": draft["generation"],
            },
        )
        client.call(
            "custom-curves/activation",
            {
                "requestId": str(uuid4()),
                "curveId": draft["id"],
                "expectedRevision": draft["version"] - 1,
                "policy": "complete_effective_timeline_v1",
                "reason": "Synthetic January quote",
                "segments": [
                    {
                        "effectiveFrom": "2020-01-01",
                        "effectiveTo": "2032-01-01",
                        "version": draft["version"],
                        "outputNode": "result",
                    }
                ],
            },
        )
        previous = next(
            v
            for v in client.call("custom-curves")["recipes"]
            if v["id"] == draft["id"] and v["version"] == draft["version"]
        )
        assert previous["state"] == "published"
        assert (
            next(
                n
                for n in previous["definition"]["nodes"]
                if n["kind"] == "power_intervals"
            )["parameters"]
            == nodes["hours"]
        )
        client.call("profile", {"profile": "trader"})

    def value(
        snapshot: str, policy: str, expected: int, sparse: bool = False
    ) -> list[Fraction]:
        body = request(
            manifest,
            snapshot,
            client.call("interval-series")["knownAt"],
            "peak",
            product,
            "2021-01-29T12:00:00Z" if sparse else "2021-01-01T05:00:00Z",
            "2021-01-29T13:00:00Z" if sparse else "2021-02-01T05:00:00Z",
        )
        body.update(quantity="50", detailMonths=["2021-01-01"])
        body["terms"]["delivery"].update({"from": "2021-01-01", "to": "2021-02-01"})
        energy, cash = body["terms"]["memberships"]
        energy["side"]["location"] = LOCATION
        cash["side"]["fixedPrice"]["price"] = "50"
        result = client.call("ppa/preview", body)
        evidence = result["receipt"]["powerLocations"][0]
        assert (
            evidence["output"]["version"] == previous["version"]
            and evidence["settlement"]["projection"] == policy
        )
        assert fraction(result["valueExcludingOverdue"]) == expected, result[
            "valueExcludingOverdue"
        ]
        rows = delivery(result)["rows"]
        assert len(rows) == (1 if sparse else 320)
        return [fraction(r["amount"]) / fraction(r["quantity"]) for r in rows]

    def fix(day: int, price: str, revision: int) -> None:
        date = f"2021-01-{day:02d}"
        collector.publish(
            "rt", date, instant(date + "T05:00:00Z"), 24, 60, [price] * 24, revision
        )

    publish(DIRECT, "test_jan_peak")
    fix(4, "80", 1)
    assert value(first, DIRECT, 176000) == [80] * 16 + [60] * 304
    publish(WHOLE, "test_jan_peak")
    one = value(first, WHOLE, 160000)
    assert one[:16] == [80] * 16 and all(p * 19 == 1120 for p in one[16:])
    fix(4, "90", 2)
    for day in range(5, 9):
        fix(day, "90", 1)
    prices = value(week, WHOLE, 160000)
    assert prices == [90] * 80 + [50] * 240 and sum(prices) / 320 == 60
    assert value(week, WHOLE, 0, sparse=True) == [50]
    publish(WHOLE, "test_jan_nested")
    assert value(before, WHOLE, 160000) == prices
    assert value(before, WHOLE, 0, sparse=True) == [50]
    print(
        "PASS SW-11 / SW-13 / SW-22 saved monthly quotes, daily constraints and captures: 50 residual, 60 mean, 160000 vs 176000 direct",
        flush=True,
    )


def run_checks(client, query, manifest, frame, original, published, binding):
    client.call('profile', {'profile': 'editor'})
    privileges=query("SELECT bool_or(has_function_privilege(role_name,signature,'EXECUTE')) FROM unnest(ARRAY['openetrm_runtime','openetrm_risk_worker']) role_name CROSS JOIN unnest(ARRAY['power_data.read_prices_pre_portfolio_worker(uuid,timestamptz,timestamptz,timestamptz)','power_data.read_prices_pre_portfolio_worker(uuid,timestamptz,timestamptz,timestamptz,timestamptz)']) signature;")
    assert privileges=='f', privileges
    workspace = client.call('workspace')
    live = next(f for f in workspace['frames'] if instant(f['at']) == instant(manifest['powerSettlementAt']))
    valued_at = instant(live['at'])
    catalog = client.call('price-publications?snapshotId=' + frame['id'])
    source_id = manifest['intervalCurves']['source']
    source = json.loads(query(f"SELECT row_to_json(s)::text FROM power_data.sources s WHERE id='{source_id}';"))
    index = next(i for i in catalog['indices'] if i['key']['code'] == 'test_power_price' and i['quote']['code'] == 'test_power_outright')
    calendar = query(f"SELECT calendar_code FROM ref_data.price_index_definitions WHERE catalog_id='{manifest['referenceCatalogId']}' AND revision_id='{manifest['referenceRevisionId']}' AND code='test_power_price';")
    publication_id = str(uuid4())
    publication = {
        "key": {"catalogId": catalog["catalogId"], "id": publication_id, "version": 1},
        "references": catalog["references"],
        "publisher": {
            "key": {
                "catalogId": catalog["catalogId"],
                "id": str(uuid4()),
                "version": 1,
            },
            "name": "Synthetic hourly publisher",
        },
        "name": "Synthetic captured hourly LMPs",
        "commodities": [index["commodity"]],
        "indices": [
            index_binding(
                index, symbol="SYNTHETIC_HOURLY", statistic="day_ahead_hourly_total_lmp"
            )
        ],
        "calendar": next(
            c["reference"]
            for c in catalog["calendars"]
            if c["reference"]["code"] == calendar
        ),
        "clock": next(
            c["reference"]
            for c in catalog["clocks"]
            if c["reference"]["code"] == source["clock_code"]
        ),
        "implementation": "power_captured_hourly_v1",
    }
    save_publication = {
        "requestId": str(uuid4()),
        "snapshotId": frame["id"],
        "expectedVersion": 0,
        "definition": publication,
    }
    first_save = client.call("price-publications/save", save_publication)
    assert client.call("price-publications/save", save_publication) == first_save
    terms = {
        "settlementPublication": publication_id,
        "settlementVersion": "1",
        "settlementIndex": index["key"]["code"],
        "settlementSource": source_id,
        "settlementPolicy": "captured_required_for_ended_v1",
        "projectionPolicy": DIRECT,
    }
    settled = deepcopy(original)
    next(n for n in settled['nodes'] if n['kind'] == 'power_intervals')['parameters'].update(terms)
    # Read-only preview and saved publication use the same exact binding.
    current = client.call('custom-curves/preview', dict(definition=settled, snapshotId=frame['id']))
    assert current['summary']['anchors'] == 2
    for field, value in [('settlementIndex', 'missing'), ('settlementVersion', '99'), ('projectionPolicy', 'recalibrate')]:
        invalid = deepcopy(settled)
        next(n for n in invalid['nodes'] if n['kind'] == 'power_intervals')['parameters'][field] = value
        client.call('custom-curves/preview', dict(definition=invalid, snapshotId=frame['id']), expected=422)
    draft = client.call('custom-curves/save', dict(definition=settled, snapshotId=frame['id'], requestId=str(uuid4()), layout={},
        id=published['id'], version=2, generation=published['generation'], expectedState='published'))
    assert next(n for n in draft['definition']['nodes'] if n['kind'] == 'power_intervals')['parameters'] == next(n for n in settled['nodes'] if n['kind'] == 'power_intervals')['parameters']
    for field, value in [
        ("settlementPolicy", "assume_final"),
        ("projectionPolicy", DIRECT + "+" + WHOLE),
        ("projectionPolicy", ""),
    ]:
        token = query(
            f"SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context('https://preview.invalid','approver','human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',60);"
        )
        query(f"""BEGIN;
          UPDATE market_data.custom_curve_nodes SET parameters=jsonb_set(parameters,ARRAY['{field}'],to_jsonb('{value}'::text))
           WHERE(catalog_id,curve_id,version,kind)=('{manifest["catalogId"]}','{draft["id"]}',3,'power_intervals');
          SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context('{token}');
          DO $$BEGIN
           PERFORM security.publish_custom_curve('{manifest["catalogId"]}','{draft["id"]}',3,{draft["generation"]});
           RAISE EXCEPTION 'Expected settlement publication refusal' USING ERRCODE='XX000';
          EXCEPTION WHEN SQLSTATE 'P0001' THEN IF SQLERRM<>'power_settlement_binding' THEN RAISE;END IF;END$$;ROLLBACK;""")
    old_known = client.call('interval-series')['knownAt']
    client.call('profile', {'profile': 'approver'})
    client.call('custom-curves/publish', dict(snapshotId=frame['id'],requestId=str(uuid4()), shockDefault={'basis': 'absolute', 'amount': '0.01', 'ticks': None}, id=draft['id'], version=3, generation=draft['generation']))
    client.call('custom-curves/activation', dict(requestId=str(uuid4()), curveId=draft['id'], expectedRevision=2,
        policy='complete_effective_timeline_v1', reason='Synthetic captured interval pricing',
        segments=[dict(effectiveFrom='2020-01-01', effectiveTo='2032-01-01', version=3, outputNode='result')]))
    collector = Collector(query, manifest, {'pjm': dict(provider='PJM', sourceId=source_id, clock='synthetic_eastern')})
    first = collector.publish('pjm', '2031-11-01', instant('2031-11-01T04:00:00Z'), 24, 60, ['7'] * 24, 1)
    assert instant(first['knownAt']) < valued_at, 'The owned fixture must capture its original before its valuation instant'
    client.call('profile', {'profile': 'trader'})
    def physical(known, one_day=False, snapshot=None):
        return dict(snapshotId=snapshot or live['id'], definitionRevisionId=manifest['revisionId'], referenceCatalogId=manifest['referenceCatalogId'],
            referenceRevisionId=manifest['referenceRevisionId'], scope='draft', selectedIds=[], explicitSubset=False,
            terms=profile_terms(manifest), quantity='1', coverageFrom=binding['deliveryFrom'],
            coverageTo='2031-11-02T04:00:00Z' if one_day else binding['deliveryTo'], knownAt=known,
            pendingActuals='require_actuals_v1', detailMonths=['2031-11-01'])
    old = client.call('ppa/preview', physical(old_known))
    assert old['receipt']['powerLocations'][0]['output']['version'] == 2
    assert fraction(old['valueExcludingOverdue']) == 6080
    known = client.call('interval-series')['knownAt']
    mixed = client.call('ppa/preview', physical(known))
    assert fraction(mixed['valueExcludingOverdue']) == 5288, mixed['valueExcludingOverdue']
    fixed = client.call('ppa/preview', physical(known, True))
    assert fraction(fixed['valueExcludingOverdue']) == -792
    assert fixed['receipt']['powerLocations'][0]['settlement']['sourceId'] == source_id
    print('PASS physical captured pricing: saved output binding, prior activation, 24 actual + 697 forward hours, all-fixed Side PV and exact source evidence', flush=True)
    # Ended hours follow corrections at the selected cutoff, even with an expired
    # construction anchor. They have no live forward-price dependencies.
    past = deepcopy(settled)
    past.update(code='synthetic_ended_hours', name='Synthetic ended captured hours')
    next(n for n in past['nodes'] if n['kind'] == 'power_intervals')['parameters'].update({'from': '2020-12-14', 'to': '2020-12-15'})
    client.call('profile', {'profile': 'editor'})
    missing = client.call('custom-curves/preview', dict(definition=past, snapshotId=frame['id']), expected=422)
    assert missing['code'] == 'interval_actual_missing', missing
    past_first = collector.publish('pjm', '2020-12-14', instant('2020-12-14T05:00:00Z'), 24, 60, ['7'] * 24, 1)
    initial = client.call('custom-curves/preview', dict(definition=past, snapshotId=frame['id']))
    assert initial['summary']['anchors'] == 0 and all(r[2] == '7' and r[-1] == 'Actual' for r in initial['rows'])
    past_second = collector.publish('pjm', '2020-12-14', instant('2020-12-14T05:00:00Z'), 24, 60, ['9'] * 24, 2)
    revised = client.call('custom-curves/preview', dict(definition=past, snapshotId=frame['id']))
    assert revised['summary']['anchors'] == 0 and all(r[2] == '9' for r in revised['rows'])
    assert all(p['actual']['batchId'] == past_second['batchId'] for p in revised['trace']['intervalEvidence'])
    historical=type(client)(client.url)
    historical.bootstrap();historical.call('profile',{'profile':'editor'});historical.call('workspace')
    historical.call('market/context', dict(effectiveOn='2020-12-18', knownAt=past_first['knownAt'], mode='at', selection='latest_correction'))
    retained_frame=initial_frame(historical.call('workspace/navigation'),'2020-12-18')
    retained = historical.call('custom-curves/preview', dict(definition=past, snapshotId=retained_frame['id']))
    assert all(r[2] == '7' for r in retained['rows'])
    print('PASS ended captures: missing-price refusal, expired all-actual anchor, zero forward dependencies, corrected value and retained historical value', flush=True)
    check_january_quotes(client, query, manifest)
    remaining = (valued_at - datetime.now(timezone.utc)).total_seconds()
    if remaining > 0:
        print(f'Waiting {remaining:.0f}s for the owned DA correction boundary', flush=True)
        while datetime.now(timezone.utc) <= valued_at:
            time.sleep(min(1, max(0.01, (valued_at - datetime.now(timezone.utc)).total_seconds())))
    second = collector.publish('pjm', '2031-11-01', instant('2031-11-01T04:00:00Z'), 24, 60, ['9'] * 24, 2)
    assert instant(second['knownAt']) > valued_at
    client.call('profile', {'profile': 'trader'})
    retained_da = client.call('ppa/preview', physical(client.call('interval-series')['knownAt']))
    assert fraction(retained_da['valueExcludingOverdue']) == 5288
    print('PASS DA correction boundary: original known at valuation survives a later visible correction for future delivery', flush=True)
