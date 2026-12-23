"""Held-mark settlement checks for prices published after delivery.

A second synthetic real-time location whose daily contracts stay live through
their own delivery day. Every identity, mark, captured price and the 180-minute
lag is synthetic: nothing here states a market operator's publication timetable.
"""

from collections.abc import Callable
from copy import deepcopy
from datetime import UTC, date, datetime, timedelta
from fractions import Fraction
from typing import Any
from uuid import uuid4

from check_power_product_resolution import ZONE, delivery, request
from exact_values import fraction, instant
from interval_curve_fixture import HOLIDAYS, MARKED_AT
from power_collection_fixture import Collector
from preview_client import PreviewClient
from preview_fixture import CAT, REV, M, R, identity
from price_publication_fixture import index_binding

LOCATION = "test_product_held_hub"
INDEX = "test_product_held_lmp"
TARGET = "test_product_held_target"
# Input port of the mixed-tenor output: (source curve, synthetic mark).
CURVES = {
    "dailyPeak": ("test_product_held_peak_daily", 52),
    "dailyOffPeak": ("test_product_held_off_daily", 32),
    "peak": ("test_product_held_peak", 50),
    "offPeak": ("test_product_held_off", 30),
}
FORWARD_FROM = date(2020, 12, 18)
POLICY = "captured_held_mark_until_due_v1"
LAG_MINUTES = 180


def prepare(market: str, manifest: dict[str, Any]) -> str:
    """Add the held-mark location to the market fixture and pin it in the December 2020 frames.

    Daily contracts cover 18 to 31 December 2020 and expire at the next local
    midnight; one monthly contract covers January 2021.

    Args:
        market: The market fixture script, already holding the product-resolution source.
        manifest: The preview manifest; receives the capture source and the frame pins.

    Returns:
        The market fixture script with the location's definitions and marks.
    """
    source, now = identity("d", 797900), datetime.now(UTC).isoformat()

    def clone(table: str, change: str, key: str, value: str) -> str:
        return (
            f"INSERT INTO ref_data.{table} SELECT(jsonb_populate_record(NULL::ref_data.{table},to_jsonb(r)||"
            f"jsonb_build_object({change}))).* FROM ref_data.{table} r WHERE(catalog_id,revision_id,{key})=({R},{value});"
        )

    references = [
        clone(
            "locations",
            f"'code','{LOCATION}','name','Synthetic held-mark test hub'",
            "code",
            "'test_hub_a'",
        ),
        clone(
            "commodity_locations",
            f"'location_code','{LOCATION}'",
            "commodity_code,location_code",
            "'test_power','test_hub_a'",
        ),
        clone(
            "price_index_definitions",
            f"'code','{INDEX}','location_code','{LOCATION}','calendar_code','{HOLIDAYS}'",
            "code",
            "'test_power_price'",
        ),
        f"INSERT INTO ref_data.settlement_targets VALUES({R},'{TARGET}','index','{INDEX}',NULL);",
    ]
    definitions, observations, pinned, contracts = [], [], [], {}
    for branch, (code, mark) in enumerate(CURVES.values()):
        definitions.append(
            f"INSERT INTO market_data.curves VALUES({M},'{code}',{R},'test_power','{LOCATION}','test_power_outright',"
            f"'test_hourly_eastern','{TARGET}','direct','fixture','trader_mark','Synthetic held-mark source {branch}');"
        )
        if code.endswith("_daily"):
            starts = [FORWARD_FROM + timedelta(days=n) for n in range(14)]
            periods = [
                (
                    day,
                    day + timedelta(days=1),
                    datetime.combine(
                        day + timedelta(days=1), datetime.min.time(), ZONE
                    ),
                )
                for day in starts
            ]
        else:
            periods = [
                (date(2021, 1, 1), date(2021, 2, 1), datetime(2020, 12, 30, tzinfo=UTC))
            ]
        contracts[code] = []
        for ordinal, (start, end, expiry) in enumerate(periods):
            contract, series, observation = (
                identity("d", 797000 + branch * 100 + ordinal * 3 + n) for n in range(3)
            )
            definitions += [
                (
                    f"INSERT INTO market_data.contracts VALUES({M},'{contract}',{R},'forward','{start}','{end}',"
                    f"'{expiry.astimezone(UTC).isoformat()}',NULL);"
                ),
                (
                    f"INSERT INTO market_data.series VALUES({M},'{series}','{code}_{ordinal}',{R},'{contract}',"
                    "'test_power_outright',NULL);"
                ),
                f"INSERT INTO market_data.curve_members VALUES({M},'{code}','{contract}',{ordinal});",
            ]
            observations.append(
                f"INSERT INTO market_data.observations VALUES('{CAT}','{observation}','{REV}','{series}',{R},'fixture',"
                f"'{code}_{ordinal}','1','trader_mark','final','{MARKED_AT}','{now}',{mark},NULL);"
            )
            contracts[code].append(contract)
            pinned.append(observation)
    definitions.append(
        "INSERT INTO power_data.sources(id,catalog_id,name,provider,dataset,market,point,minutes,reference_catalog_id,"
        "reference_revision_id,location_code,clock_code,currency_code,quantity_code) "
        f"SELECT '{source}',catalog_id,'Synthetic RT held-mark capture',provider,dataset,market,'synthetic_held_hours',"
        f"minutes,reference_catalog_id,reference_revision_id,'{LOCATION}',clock_code,currency_code,quantity_code "
        f"FROM power_data.sources WHERE id='{manifest['powerProductSource']}';"
    )
    for marker, rows in (
        ("UPDATE ref_data.revisions SET", references),
        ("UPDATE market_data.revisions SET", definitions),
    ):
        if market.count(marker) != 1:
            raise ValueError(
                f"The market fixture must seal its revisions exactly once: {marker}"
            )
        market = market.replace(marker, "\n".join(rows) + "\n" + marker, 1)
    market = market.rsplit("COMMIT;", 1)[0] + "\n".join(observations) + "\nCOMMIT;\n"
    manifest["powerHeldSource"] = source
    for frame in manifest["frames"]:
        if frame["at"].startswith("2020-12-"):
            frame["observationIds"] = frame["observationIds"] + pinned
            frame["curveContracts"].update(deepcopy(contracts))
    return market


def sparse_capture(
    query: Callable[[str], str],
    manifest: dict[str, Any],
    source: str,
    job: str,
    hours: list[datetime],
) -> None:
    """Record the local hour ending as the captured price of each given hour of one operating day.

    Trusted sparse capture fixture. Certification uses real commit time; no
    publication/finality assertion or collector completeness is inferred.

    Args:
        query: Runs SQL in the launcher's owned database.
        manifest: The preview manifest.
        source: The capture source the prices belong to.
        job: The collection job the attempt is recorded under.
        hours: The UTC starts of the hours to record, all on one operating day.
    """
    token, catalog, day = (
        str(uuid4()),
        manifest["catalogId"],
        hours[0].astimezone(ZONE).date(),
    )
    rows = ",".join(
        f"('{token}','{source}','{at.isoformat()}','{(at + timedelta(hours=1)).isoformat()}',"
        f"{at.astimezone(ZONE).hour + 1},1,'{catalog}')"
        for at in hours
    )
    query(f"""BEGIN;
      INSERT INTO power_data.attempts(id,job_id,generation,worker_pid,security_generation,from_date,through_date,
        started_at,state,finished_at,error_code,catalog_id)
      SELECT '{token}',id,generation,pg_backend_pid(),(SELECT generation FROM security.epoch),'{day}','{day}',
        clock_timestamp(),'succeeded',clock_timestamp(),NULL,catalog_id FROM power_data.jobs WHERE id='{job}';
      INSERT INTO power_data.batches(id,catalog_id,publication_xid) VALUES('{token}','{catalog}',pg_current_xact_id());
      INSERT INTO power_data.prices(batch_id,source_id,starts_at,ends_at,price,provider_revision,catalog_id)
        VALUES {rows};COMMIT;""")
    query(f"SELECT power_data.certify('{catalog}');")


def day_hours(day: date) -> list[datetime]:
    """Return the UTC starts of the 24 hours of a December operating day on the synthetic eastern clock."""
    first = datetime.combine(day, datetime.min.time(), ZONE).astimezone(UTC)
    return [first + timedelta(hours=n) for n in range(24)]


def publish_output(
    client: PreviewClient,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    frame: dict[str, Any],
    product: dict[str, Any],
) -> dict[str, Any]:
    """Save and publish the held-mark output, bind its location and enroll the month's actual-only prefix.

    Args:
        client: The preview client; left on the approver profile.
        query: Runs SQL in the launcher's owned database.
        manifest: The preview manifest.
        frame: The valuation frame.
        product: The published TOU product the output selects.

    Returns:
        The saved curve.
    """
    client.call("profile", {"profile": "editor"})
    catalog = client.call("price-publications?snapshotId=" + frame["id"])
    member = next(
        i
        for i in catalog["indices"]
        if i["key"]["code"] == INDEX and i["quote"]["code"] == "test_power_outright"
    )
    publication = {
        "key": {"catalogId": catalog["catalogId"], "id": str(uuid4()), "version": 1},
        "references": catalog["references"],
        "publisher": {
            "key": {
                "catalogId": catalog["catalogId"],
                "id": str(uuid4()),
                "version": 1,
            },
            "name": "Synthetic held-mark publisher",
        },
        "name": "Synthetic RT held-mark prices",
        "commodities": [member["commodity"]],
        "indices": [
            index_binding(
                member,
                symbol="SYNTHETIC_RT_HELD",
                statistic="real_time_hourly_total_lmp",
            )
        ],
        "calendar": {
            "revision": catalog["references"],
            "code": "synthetic_eastern_holidays",
        },
        "clock": {"revision": catalog["references"], "code": "synthetic_eastern"},
        "implementation": "power_captured_hourly_v1",
    }
    client.call(
        "price-publications/save",
        {
            "requestId": str(uuid4()),
            "snapshotId": frame["id"],
            "expectedVersion": 0,
            "definition": publication,
        },
    )
    terms = {
        "implementation": "daily_then_monthly_forward_v1",
        "profileMapping": "exact_native_grid_terms_v1",
        "product": product["id"],
        "productVersion": str(product["version"]),
        "profile": "test_hourly_eastern",
        "market": "RT",
        "from": FORWARD_FROM.isoformat(),
        "cutover": "2021-01-01",
        "to": "2021-02-01",
        "settlementPublication": publication["key"]["id"],
        "settlementVersion": "1",
        "settlementIndex": INDEX,
        "settlementSource": manifest["powerHeldSource"],
        "settlementPolicy": POLICY,
        "settlementDueMinutes": str(LAG_MINUTES),
        "projectionPolicy": "flat_native_mark_replace_actual_v1",
    }
    sources = {port: f"source_{n}" for n, port in enumerate(CURVES)}
    definition: dict[str, Any] = {
        "code": "synthetic_rt_held_mark",
        "name": "Synthetic RT held mark",
        "output": "result",
        "nodes": [
            *[
                {
                    "id": sources[port],
                    "kind": "source",
                    "parameters": {"curve": code},
                    "inputs": {},
                }
                for port, (code, _) in CURVES.items()
            ],
            {
                "id": "hours",
                "kind": "power_intervals",
                "parameters": terms,
                "inputs": sources,
            },
            {
                "id": "result",
                "kind": "output",
                "parameters": {},
                "inputs": {"values": "hours"},
            },
        ],
    }

    def save(expected: int = 200, **parameters: str | None) -> dict[str, Any]:
        changed = deepcopy(definition)
        hours = next(n for n in changed["nodes"] if n["id"] == "hours")["parameters"]
        for name, value in parameters.items():
            if value is None:
                del hours[name]
            else:
                hours[name] = value
        body = {
            "requestId": str(uuid4()),
            "snapshotId": frame["id"],
            "definition": changed,
            "layout": {},
        }
        return client.call("custom-curves/save", body, expected=expected)

    # The lag is a required term of this policy alone; nothing is assumed for it.
    # Each refused draft differs from the saved one only in the named term.
    for invalid in (
        {"settlementDueMinutes": None},
        {"settlementDueMinutes": "0"},
        {"settlementDueMinutes": "10081"},
        {"settlementDueMinutes": "90.5"},
        {"settlementDueMinutes": "0180"},
        {"settlementPolicy": "captured_required_for_ended_v1"},
    ):
        assert save(422, **invalid)["code"] == "recipe_definition", invalid
    saved = save()
    assert (
        next(n for n in saved["definition"]["nodes"] if n["id"] == "hours")[
            "parameters"
        ]
        == terms
    )
    token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context('https://preview.invalid',"
        f"'approver','human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',60);"
    )
    # A lag stored as a JSON number is refused earlier, by the guard that requires text parameters.
    for tampered, refusal in (
        ("parameters-'settlementDueMinutes'", "power_settlement_binding"),
        (
            """jsonb_set(parameters,'{settlementDueMinutes}','"0"')""",
            "power_settlement_binding",
        ),
        (
            """jsonb_set(parameters,'{settlementDueMinutes}','"10081"')""",
            "power_settlement_binding",
        ),
        (
            """jsonb_set(parameters,'{settlementDueMinutes}','"soon"')""",
            "power_settlement_binding",
        ),
        (
            """jsonb_set(parameters,'{settlementDueMinutes}','"0180"')""",
            "power_settlement_binding",
        ),
        (
            """jsonb_set(parameters,'{settlementDueMinutes}','180')""",
            "power_interval_policy",
        ),
        (
            """jsonb_set(parameters,'{settlementPolicy}','"captured_required_for_ended_v1"')""",
            "power_settlement_binding",
        ),
    ):
        query(f"""BEGIN;
          UPDATE market_data.custom_curve_nodes SET parameters={tampered}
           WHERE(catalog_id,curve_id,version,kind)=('{manifest["catalogId"]}','{saved["id"]}',1,'power_intervals');
          SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context('{token}');
          DO $$BEGIN
           PERFORM security.publish_custom_curve('{manifest["catalogId"]}','{saved["id"]}',1,{saved["generation"]});
           RAISE EXCEPTION 'Expected held-mark publication refusal' USING ERRCODE='XX000';
          EXCEPTION WHEN SQLSTATE 'P0001' THEN IF SQLERRM<>'{refusal}' THEN RAISE;END IF;END$$;ROLLBACK;""")
    client.call("profile", {"profile": "approver"})
    client.call(
        "custom-curves/publish",
        {
            "snapshotId": frame["id"],
            "requestId": str(uuid4()),
            "shockDefault": {"basis": "absolute", "amount": "0.01", "ticks": None},
            "id": saved["id"],
            "version": 1,
            "generation": saved["generation"],
        },
    )
    segments = [
        {
            "effectiveFrom": "2020-01-01",
            "effectiveTo": "2032-01-01",
            "version": 1,
            "outputNode": "result",
        }
    ]
    client.call(
        "power-location-bindings",
        {
            "requestId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "location": LOCATION,
            "market": "RT",
            "deliveryFrom": "2020-12-18T05:00:00Z",
            "deliveryTo": "2021-02-01T05:00:00Z",
            "curveId": saved["id"],
            "policy": "follow_location_activation_v1",
            "reason": "Synthetic held-mark checks",
            "segments": segments,
        },
    )
    # The month's earlier days are actual-only: a real-time output may enroll that prefix too.
    history = {
        "requestId": str(uuid4()),
        "definitionRevisionId": manifest["revisionId"],
        "location": LOCATION,
        "curveId": saved["id"],
        "expectedActivationRevision": 1,
        "actualFrom": "2020-12-01T05:00:00Z",
        "reason": "Synthetic RT actual-only prefix",
        "segments": segments,
    }
    enrolled = client.call("power-location-bindings/history", history)
    assert client.call("power-location-bindings/history", history) == enrolled
    assert instant(enrolled["actualPrefix"]["from"]) == instant("2020-12-01T05:00:00Z")
    assert instant(enrolled["actualPrefix"]["to"]) == instant("2020-12-18T05:00:00Z")
    return saved


def run_checks(
    client: PreviewClient,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    frame: dict[str, Any],
    product: dict[str, Any],
) -> None:
    """Qualify a real-time hour that keeps its live daily mark until its captured price is due.

    The frame values at 2020-12-18T16:00Z, 11:00 on the synthetic eastern
    clock. With the 180-minute lag the price of the hour beginning 07:00 is due,
    and the hours beginning 08:00, 09:00 and 10:00 are awaiting theirs.

    Args:
        client: The preview client.
        query: Runs SQL in the launcher's owned database.
        manifest: The preview manifest.
        frame: The valuation frame.
        product: The published TOU product the output and the trade select.
    """
    valued, friday = instant(frame["at"]), FORWARD_FROM
    assert valued == instant("2020-12-18T16:00:00Z")
    saved = publish_output(client, query, manifest, frame, product)
    collector = Collector(
        query,
        manifest,
        {
            "rt": {
                "provider": "PJM",
                "sourceId": manifest["powerHeldSource"],
                "clock": "synthetic_eastern",
            }
        },
    )

    def capture(
        day: date, chosen: Callable[[datetime], bool] = lambda at: True
    ) -> None:
        hours = [at for at in day_hours(day) if chosen(at)]
        sparse_capture(
            query, manifest, manifest["powerHeldSource"], collector.jobs["rt"], hours
        )

    def preview(
        membership: str,
        pending: str,
        start: datetime,
        end: datetime,
        expected: int = 200,
    ) -> dict[str, Any]:
        known = client.call("interval-series")["knownAt"]
        body = request(
            manifest,
            frame["id"],
            known,
            membership,
            product,
            start.isoformat(),
            end.isoformat(),
        )
        body["terms"]["delivery"].update({"from": "2020-12-01", "to": "2021-01-01"})
        body["terms"]["memberships"][0]["side"]["location"] = LOCATION
        body.update(detailMonths=["2020-12-01"], pendingActuals=pending)
        return client.call("ppa/preview", body, expected=expected)

    def one_day(
        day: date,
        membership: str,
        pending: str = "estimate_until_actual_v1",
        expected: int = 200,
    ) -> dict[str, Any]:
        hours = day_hours(day)
        return preview(
            membership, pending, hours[0], hours[-1] + timedelta(hours=1), expected
        )

    def states(result: dict[str, Any]) -> list[str]:
        return [
            p["resolution"]["state"]
            for r in delivery(result)["rows"]
            for p in r["priceComponents"]
        ]

    def amounts(result: dict[str, Any]) -> list[Fraction]:
        return [fraction(r["amount"]) for r in delivery(result)["rows"]]

    for n in range(16):
        capture(date(2020, 12, 1) + timedelta(days=n))
    client.call("profile", {"profile": "trader"})
    # A prefix hour has no mark to hold: its captured price is required.
    assert (
        one_day(date(2020, 12, 17), "peak", expected=422)["code"]
        == "interval_actual_missing"
    )
    capture(date(2020, 12, 17))
    prefix = one_day(date(2020, 12, 17), "peak", "require_actuals_v1")
    assert states(prefix) == ["Actual"] * 16
    assert sum(amounts(prefix)) == 248
    assert fraction(prefix["valueExcludingOverdue"]) == 248 - 16 * 40
    # The hour beginning 07:00 ended three hours before valuation, so its price is due.
    due = timedelta(hours=1, minutes=LAG_MINUTES)
    capture(friday, lambda at: at + due < valued)
    assert one_day(friday, "peak", expected=422)["code"] == "interval_actual_missing"
    capture(friday, lambda at: at + due == valued)
    awaiting = one_day(friday, "peak")
    assert states(awaiting) == ["Actual"] + ["Unresolved"] * 3 + ["Projected"] * 12, (
        states(awaiting)
    )
    assert amounts(awaiting) == [8] + [52] * 15
    assert fraction(awaiting["valueExcludingOverdue"]) == 8 + 15 * 52 - 16 * 40
    for row in delivery(awaiting)["rows"][1:4]:
        resolution = row["priceComponents"][0]["resolution"]
        estimate = resolution["estimate"]
        assert resolution["price"] is None, resolution
        assert (
            Fraction(int(estimate["numerator"]), int(estimate["denominator"])) == 52
        ), resolution
        assert resolution["reason"]["code"] == "awaiting_actual", resolution
        assert instant(resolution["dueAt"]) == instant(
            row["interval"]["end"]
        ) + timedelta(minutes=LAG_MINUTES)
    # The valuation chooses whether an awaited price may be estimated; only awaiting hours are affected.
    assert (
        one_day(friday, "peak", "require_actuals_v1", expected=422)["code"]
        == "actuals_required"
    )
    off = one_day(friday, "off", "require_actuals_v1")
    assert states(off) == ["Actual"] * 7 + ["Projected"]
    assert amounts(off) == [1, 2, 3, 4, 5, 6, 7, 32]
    # A price that arrives before it is due replaces the held mark.
    capture(friday, lambda at: at.astimezone(ZONE).hour == 8)
    arrived = one_day(friday, "peak")
    assert states(arrived) == ["Actual"] * 2 + ["Unresolved"] * 2 + ["Projected"] * 12
    assert amounts(arrived) == [8, 9] + [52] * 14
    month = preview(
        "peak",
        "estimate_until_actual_v1",
        instant("2020-12-01T05:00:00Z"),
        instant("2021-01-01T05:00:00Z"),
    )
    counted = {
        state: states(month).count(state)
        for state in ("Actual", "Unresolved", "Projected")
    }
    assert counted == {
        "Actual": 13 * 16 + 2,
        "Unresolved": 2,
        "Projected": 12 + 8 * 16,
    }, counted
    # 13 collected weekdays at 248, Friday as above, then 8 remaining peak days at the daily mark.
    assert sum(amounts(month)) == 13 * 248 + 17 + 14 * 52 + 8 * 16 * 52
    assert fraction(month["valueExcludingOverdue"]) == sum(amounts(month)) - 352 * 40
    client.call("profile", {"profile": "editor"})
    curve = client.call(
        "custom-curves/preview",
        {
            "definition": saved["definition"],
            "snapshotId": frame["id"],
            "id": saved["id"],
            "version": 1,
        },
    )
    assert curve["columns"][-1] == "Price state"
    shown = [
        (row[2], row[-1])
        for row in curve["rows"]
        if instant(row[0]).astimezone(ZONE).date() == friday
    ]
    assert shown == [
        *[(str(n + 1), "Actual") for n in range(9)],
        *[("52", "Awaiting actual")] * 2,
        *[("52", "Projected")] * 12,
        ("32", "Projected"),
    ], shown
    print(
        "PASS RT held mark: explicit lag term and SQL guard, actual-only prefix, awaiting hours at the live daily mark, "
        "due-hour refusal, require-actuals refusal, arrival fixing, whole-month 210/2/140 partition and curve preview",
        flush=True,
    )
