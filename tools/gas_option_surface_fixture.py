"""Listed gas options for a fitted volatility surface in the primary workspace (D522).

Adds European options on the February 2021 synthetic gas future, settled at the 2020-12-18 close from a stated
smile, and a gas location with a February 2021 month whose volatility a check can bind to the at-the-money
volatility of the options' fitted surface. The smile, strikes and settlements are invented for the check; they
are not market levels.
"""

from __future__ import annotations

from datetime import datetime
from decimal import Decimal
from pathlib import Path
from typing import Any

from delivery_quantity_fixture import add_fixture as location_fixture
from exchange_fixture import black76, option_settlement, smile_volatility
from preview_fixture import CAT, CURRENCY, REV, M, R, identity, monthly_value

PRODUCT = "synthetic_gas_option"
UNDERLYING = "test_gas_202102"
EXPIRY = "2021-01-27"
EXPIRY_AT = datetime.fromisoformat(f"{EXPIRY}T16:00:00+00:00")
CLOSE = "2020-12-18T16:00:00Z"
POINT = "synthetic_surface_point"
CURVE = "synthetic_surface_location"
# The February 2021 future's settlement at the close, on the baseline's monthly price path.
FUTURES = monthly_value(1, 1)
STRIKES = ("2.75", "2.85", "2.95", "3.05", "3.15", "3.25", "3.35")
# Volatility = base + skew*k + curve*k^2 + term*T, with k = ln(strike/futures) and T in years.
SMILE = ("0.50", "-0.20", "1.00", "0.10")
INCREMENT = "0.001"
FIRST = 96200
RULES = (
    ("exercise", "European-style; exercised only at expiration", "not_applicable"),
    (
        "expiry",
        "Expires at the close of trading on the business day before the last trading day of the underlying future",
        "unknown",
    ),
    (
        "automatic_exercise",
        "In the money against the underlying futures settlement at expiry is exercised; at the money calls are exercised and puts abandoned",
        "not_applicable",
    ),
    ("exercise_notice", "Exercise notice by the close of the expiry day", "unknown"),
)


def guarded(rows: list[str]) -> str:
    """Rows that load only into a schema that admits European options (migration 0397).

    The populated upgrade checks load the fixture into earlier schemas, which hold none.
    """
    admitted = (
        "EXISTS(SELECT 1 FROM pg_constraint "
        "WHERE conname='futures_option_products_european_instructions_check')"
    )
    return (
        f"DO $options$ BEGIN IF {admitted} THEN\n"
        + "\n".join(rows)
        + "\nEND IF; END $options$;"
    )


def series() -> list[tuple[str, str, Decimal]]:
    """Each listed series as (code, right, strike): a call and a put at every strike."""
    return [
        (f"{PRODUCT}_202102_{right[0]}{strike}", right, Decimal(strike))
        for strike in STRIKES
        for right in ("call", "put")
    ]


def reference_rows() -> list[str]:
    """The option product, its rules, contract unit, premium quote, expiry close time and series."""
    rows = [
        (
            "INSERT INTO ref_data.sources(catalog_id,revision_id,code,kind,locator,retrieved_at,"
            f"license_reference,distribution_review) VALUES({R},'{PRODUCT}','synthetic',"
            "'synthetic:gas-option-contract','2020-12-01T00:00:00Z',"
            "'Original synthetic option contract','not_reviewed');"
        ),
        f"INSERT INTO ref_data.units VALUES({R},'option_contract','contract','certificate');",
        f"INSERT INTO ref_data.measurement_bases VALUES({R},'test_gas_contracts','test_gas','certificate');",
        (
            f"INSERT INTO ref_data.quantity_specifications VALUES({R},'{PRODUCT}_contract',"
            "'test_gas','test_gas_contracts','option_contract','certificate');"
        ),
        (
            f"INSERT INTO ref_data.quote_specifications VALUES({R},'{PRODUCT}_quote','test_gas',"
            f"'outright','test_gas_quantity','{CURRENCY}',1,{INCREMENT},{INCREMENT},0,100000);"
        ),
    ]
    for kind, text, clock in RULES:
        exercise = (
            "'settlement_moneyness_v1',0,'exercise','abandon'"
            if kind == "automatic_exercise"
            else "NULL,NULL,NULL,NULL"
        )
        rows.append(
            f"INSERT INTO ref_data.futures_option_rules VALUES({R},'{PRODUCT}_{kind}','{kind}',1,'{text}',"
            f"'{clock}',NULL,'{PRODUCT}',{exercise});"
        )
    rows += [
        (
            "INSERT INTO ref_data.futures_option_products(catalog_id,revision_id,code,name,"
            "definition_state,exchange_code,underlying_product_code,quote_code,lot_quantity_code,"
            "multiplier,exercise_style,settlement_method,premium_style,"
            "contrary_instructions_allowed,strike_interval,strike_interval_source_code,"
            "exercise_rule_code,expiry_rule_code,automatic_exercise_rule_code,"
            f"exercise_notice_rule_code) VALUES({R},'{PRODUCT}',"
            "'Synthetic European gas futures option','synthetic','test_exchange',"
            f"'test_gas_future','{PRODUCT}_quote','{PRODUCT}_contract',40,'european',"
            "'exercise_into_future','premium_paid_up_front',false,0.05,"
            f"'{PRODUCT}','{PRODUCT}_exercise','{PRODUCT}_expiry',"
            f"'{PRODUCT}_automatic_exercise','{PRODUCT}_exercise_notice');"
        ),
        (
            "INSERT INTO ref_data.trading_close_times(catalog_id,revision_id,code,version,"
            "milestone,option_product_code,local_time,clock_code,source_code) "
            f"VALUES({R},'{PRODUCT}_expiry_close',1,'option_expiry','{PRODUCT}','16:00',"
            f"'test_utc','{PRODUCT}');"
        ),
    ]
    rows += [
        f"INSERT INTO ref_data.futures_option_series VALUES({R},'{code}','{PRODUCT}','{UNDERLYING}','{right}',{strike},"
        f"'synthetic','{EXPIRY}',ref_data.close_instant({R},'option_expiry','{PRODUCT}','{EXPIRY}'),NULL,'{PRODUCT}');"
        for code, right, strike in series()
    ]
    return rows


def add_fixture(
    reference: str, market: str, security: str, manifest: dict[str, Any]
) -> tuple[str, str, str, dict[str, Any]]:
    """Add the location, the options and their settlements at the close to the baseline fixture."""
    reference, market, security, manifest = location_fixture(
        reference,
        market,
        security,
        manifest,
        price="3.10",
        prefix="synthetic_surface",
        number=96100,
        curve_name="Synthetic surface-bound location",
        months=(("2021-02-01", "2021-03-01"),),
    )
    close = next(frame for frame in manifest["frames"] if frame["at"] == CLOSE)
    years = Decimal(
        (EXPIRY_AT - datetime.fromisoformat(CLOSE)).total_seconds()
    ) / Decimal(365 * 86400)
    price = black76(Path(__file__).resolve().parents[1])
    definitions = [
        (
            f"INSERT INTO market_data.curves VALUES({M},'{PRODUCT}',{R},'test_gas','test_hub_a',"
            f"'{PRODUCT}_quote','test_uniform','test_future_target','direct','fixture',"
            "'daily_settlement','Synthetic European gas futures option');"
        )
    ]
    observations, contracts = [], []
    for ordinal, (code, right, strike) in enumerate(series()):
        cid, sid, oid = (
            identity(prefix, FIRST + ordinal) for prefix in ("5", "9", "7")
        )
        contracts.append(cid)
        definitions += [
            (
                f"INSERT INTO market_data.contracts SELECT {M},'{cid}',{R},'future_option',"
                "'2021-02-01','2021-03-01',expiry_at,NULL,code FROM ref_data.futures_option_series "
                f"WHERE(catalog_id,revision_id,code)=({R},'{code}');"
            ),
            f"INSERT INTO market_data.curve_members VALUES({M},'{PRODUCT}','{cid}',{ordinal});",
            f"INSERT INTO market_data.series VALUES({M},'{sid}','{code}',{R},'{cid}','{PRODUCT}_quote',NULL);",
        ]
        volatility = smile_volatility(SMILE, FUTURES, strike, years, Decimal(0))
        value = option_settlement(
            price, FUTURES, strike, right, years, volatility, INCREMENT
        )
        observations.append(
            f"INSERT INTO market_data.observations VALUES('{CAT}','{oid}','{REV}','{sid}',{R},'fixture','{code}_close','1',"
            f"'daily_settlement','final','{CLOSE}',CURRENT_TIMESTAMP,{value},NULL);"
        )
        close["observationIds"] = [*close["observationIds"], oid]
    close["curveContracts"] = {**close["curveContracts"], PRODUCT: contracts}
    for marker, rows in (
        ("UPDATE ref_data.revisions SET", reference_rows()),
        ("UPDATE market_data.revisions SET", definitions),
    ):
        market = market.replace(marker, guarded(rows) + "\n" + marker, 1)
    market = market.rsplit("COMMIT;", 1)[0] + guarded(observations) + "\nCOMMIT;\n"
    return reference, market, security, manifest
