#!/usr/bin/env python3
"""End-to-end PostgreSQL 19, preview HTTP and hosted HTTPS qualification for programmatic API v1."""

from __future__ import annotations

import argparse
import hashlib
import http.client
import http.cookiejar
import json
import os
import re
import secrets
import shlex
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from datetime import UTC, datetime, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import (
    HTTPCookieProcessor,
    HTTPRedirectHandler,
    HTTPSHandler,
    Request,
    build_opener,
)
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

from assistant_context import migration_body
from close_session_fixture import grant as grant_close_session
from lifecycle_swap_client import SYNTHETIC_SWAP_REVIEW, LifecycleSwapClient
from preview_client import PreviewClient
from preview_fixture import (
    catalogue_fixture,
    futures_brokers,
    trade_booking,
    trading_fixture,
)
from preview_fixture import fixture as baseline_fixture
from seed_fixture_market import load_market
from seed_session_closes import seed as seed_session_closes
from synthetic_side_calendars import all_dates_policy

MIGRATION = "0483_programmatic_api_tokens.sql"
EXPECTED_HAS_PERMISSION_META = (
    "openetrm_security_owner|"
    "{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}|"
    "true|v|u|false|false|search_path=pg_catalog"
)
SWAP_CONVENTION = "independent_side_financial_swap_v2"


class ApiClient:
    """Stateless HTTP bearer-token client with no cookie jar, Origin or CSRF state."""

    def __init__(
        self,
        base_url: str,
        token: str | None = None,
        ssl_context: ssl.SSLContext | None = None,
    ) -> None:
        """Initialize an API client targeting ``base_url`` with an optional bearer token."""
        self.base_url = base_url.rstrip("/")
        self.token = token
        self.last_status: int | None = None
        handlers: list[Any] = []
        if ssl_context is not None:
            handlers.append(HTTPSHandler(context=ssl_context))
        self.opener = build_opener(*handlers)

    def call(
        self,
        path: str,
        body: Any | None = None,
        *,
        method: str | None = None,
        headers: dict[str, str] | None = None,
        expected: int | tuple[int, ...] = 200,
        timeout: int = 30,
    ) -> tuple[Any, Any]:
        """Send an HTTP request without cookies and verify the response status code."""
        req_headers: dict[str, str] = {}
        if self.token is not None:
            req_headers["Authorization"] = f"Bearer {self.token}"
        if headers:
            req_headers.update(headers)
        data: bytes | None = None
        if body is not None:
            req_headers.setdefault("Content-Type", "application/json")
            data = body if isinstance(body, bytes) else json.dumps(body).encode()
        http_method = method or ("GET" if body is None else "POST")
        request = Request(
            self.base_url + path, data=data, headers=req_headers, method=http_method
        )
        try:
            response = self.opener.open(request, timeout=timeout)
        except HTTPError as error:
            response = error
        with response:
            self.last_status = response.status
            raw = response.read().decode()
            expected_codes = (expected,) if isinstance(expected, int) else expected
            assert response.status in expected_codes, (
                f"{http_method} {path}: expected {expected_codes}, got {response.status}: {raw[:400]}"
            )
            content_type = response.headers.get("Content-Type", "")
            parsed = (
                json.loads(raw) if raw and "application/json" in content_type else raw
            )
            return parsed, response.headers


def assert_failed_bearer_rate_limit(client: ApiClient, maximum: int) -> None:
    """Require bad-bearer throttling without counting an earlier decaying failure.

    A short burst may cross a minute boundary. Keeping it below half the time
    needed to decay one failure permits at most one extra rejected request.
    Exact threshold and decay expectations belong to the controlled-clock
    managed checks; this HTTP check still refuses an absent limiter.
    """
    assert maximum > 0, "The qualification limit must be positive."
    deadline = time.monotonic() + 30.0 / maximum
    for _ in range(maximum + 2):
        error, _ = client.call("/api/v1/whoami", expected=(401, 429))
        assert time.monotonic() < deadline, (
            "The failed-bearer burst exceeded its qualification budget."
        )
        if client.last_status == 429:
            assert error["code"] == "rate_limited", error
            return
        assert error["code"] == "api_token_invalid", error
    raise AssertionError(
        "Failed bearer authentication was not rate limited within the bounded burst."
    )


class _NoRedirect(HTTPRedirectHandler):
    """Prevent automatic redirect following when verifying hosted auth boundaries."""

    def redirect_request(self, *args: Any, **kwargs: Any) -> Any:
        """Refuse redirects so 302 responses are inspected directly."""
        return None


class HostedBrowserClient:
    """Cookie and CSRF browser client for hosted HTTPS pilot qualification."""

    def __init__(self, origin: str, ca_file: Path) -> None:
        """Initialize a hosted browser session client trusted against ``ca_file``."""
        self.origin = origin
        self.cookies = http.cookiejar.CookieJar()
        self.csrf: str | None = None
        self.opener = build_opener(
            HTTPCookieProcessor(self.cookies),
            HTTPSHandler(context=ssl.create_default_context(cafile=str(ca_file))),
            _NoRedirect(),
        )

    def call(
        self,
        path: str,
        body: Any | None = None,
        *,
        form: bool = False,
        headers: dict[str, str] | None = None,
        expected: int | tuple[int, ...] = 200,
    ) -> tuple[Any, Any]:
        """Issue a browser request with cookie jar, Origin and CSRF token."""
        chosen = dict(headers or {})
        payload: bytes | None = None
        if body is not None:
            chosen.setdefault("Origin", self.origin)
            chosen["Content-Type"] = (
                "application/x-www-form-urlencoded" if form else "application/json"
            )
            if self.csrf and not form:
                chosen["X-Preview-CSRF"] = self.csrf
            payload = (
                body
                if isinstance(body, bytes)
                else (urlencode(body) if form else json.dumps(body)).encode()
            )
        request = Request(self.origin + path, data=payload, headers=chosen)
        try:
            response = self.opener.open(request, timeout=20)
        except HTTPError as error:
            response = error
        with response:
            raw = response.read().decode()
            expected_codes = (expected,) if isinstance(expected, int) else expected
            assert response.status in expected_codes, (
                f"{path}: expected {expected_codes}, got {response.status}: {raw[:400]}"
            )
            content_type = response.headers.get("Content-Type", "")
            parsed = (
                json.loads(raw) if raw and "application/json" in content_type else raw
            )
            return parsed, response.headers

    def form_token(self) -> str:
        """Fetch the hosted sign-in page and extract its antiforgery form token."""
        html, _ = self.call("/auth")
        match = re.search(r'name="__RequestVerificationToken" value="([^"]+)"', html)
        assert match is not None, "Missing antiforgery token on /auth"
        return match.group(1)

    def login(self, login: str, password: str) -> None:
        """Authenticate as a claimed local hosted account."""
        _, headers = self.call(
            "/auth/login",
            {
                "login": login,
                "password": password,
                "__RequestVerificationToken": self.form_token(),
            },
            form=True,
            expected=302,
        )
        assert headers["Location"] == "/", headers["Location"]

    def bootstrap(self) -> dict[str, Any]:
        """Bootstrap the hosted workspace session and capture the CSRF header token."""
        boot, _ = self.call("/api/bootstrap")
        self.csrf = boot["csrfToken"]
        return boot


def check(name: str, condition: bool, detail: Any = None) -> None:
    """Assert a qualification invariant and emit a PASS line."""
    assert condition, f"{name}: {detail}"
    print("PASS " + name, flush=True)


def utc_iso(delta: timedelta) -> str:
    """Format a UTC microsecond-precision ISO-8601 instant relative to now."""
    target = datetime.now(UTC) + delta
    return target.strftime("%Y-%m-%dT%H:%M:%S.%fZ")


def reserve_port() -> int:
    """Reserve and release an unused loopback TCP port."""
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def wait_ready(
    process: subprocess.Popen[str],
    url: str,
    log_path: Path,
    ssl_context: ssl.SSLContext | None = None,
) -> None:
    """Wait until the launched API responds at ``url`` or raise with its log."""
    opener = (
        build_opener(HTTPSHandler(context=ssl_context), _NoRedirect())
        if ssl_context is not None
        else build_opener(_NoRedirect())
    )
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise AssertionError(
                f"API exited early ({process.returncode}): {log_path.read_text()}"
            )
        try:
            with opener.open(Request(url), timeout=5) as response:
                if response.status == 200:
                    return
        except (OSError, URLError, HTTPError, http.client.HTTPException):
            time.sleep(0.1)
    process.terminate()
    process.wait(timeout=10)
    raise AssertionError(f"API readiness timed out for {url}: {log_path.read_text()}")


def run_db_qualification(query: Any, migrations: list[Path]) -> None:
    """Verify migration 0483 upgrade guards, metadata, RLS and role isolation."""
    target = next((p for p in migrations if p.name == MIGRATION), None)
    assert target is not None, f"Missing migration {MIGRATION}"
    prior = [p for p in migrations if p.name < MIGRATION]
    later = [p for p in migrations if p.name > MIGRATION]

    query(
        (ROOT / "db/bootstrap.sql").read_text()
        + "\n"
        + "\n".join(p.read_text() for p in prior)
    )

    sql_0483 = target.read_text()
    body_0483 = migration_body(sql_0483)

    guard_cases = [
        (
            "ALTER FUNCTION security.has_permission(text) SET work_mem='64kB';",
            "config drift",
        ),
        (
            "GRANT EXECUTE ON FUNCTION security.has_permission(text) TO PUBLIC;",
            "PUBLIC execute grant",
        ),
        (
            "REVOKE EXECUTE ON FUNCTION security.has_permission(text) FROM openetrm_runtime;",
            "revoked runtime grant",
        ),
        (
            "ALTER FUNCTION security.has_permission(text) OWNER TO CURRENT_USER;",
            "owner drift",
        ),
        (
            "ALTER FUNCTION security.has_permission(text) SECURITY INVOKER;",
            "SECURITY INVOKER drift",
        ),
        (
            "ALTER FUNCTION security.has_permission(text) STRICT;",
            "STRICT attribute drift",
        ),
        ("ALTER FUNCTION security.has_permission(text) STABLE;", "volatility drift"),
        (
            "ALTER FUNCTION security.has_permission(text) PARALLEL SAFE;",
            "parallelism drift",
        ),
        (
            (
                "CREATE OR REPLACE FUNCTION security.has_permission(permission text) RETURNS boolean "
                "LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$ SELECT false $$;"
            ),
            "body drift",
        ),
        (
            "ALTER FUNCTION security.authority_until(text) SET work_mem='64kB';",
            "authority_until config drift",
        ),
        (
            "ALTER FUNCTION risk.owner(uuid) STABLE;",
            "risk.owner volatility drift",
        ),
    ]
    for mutation, label in guard_cases:
        result = query(f"BEGIN;{mutation}\n{body_0483}\nROLLBACK;", checked=False)
        assert (
            result.returncode != 0
            and "programmatic_api_tokens_upgrade" in result.stderr
        ), (
            f"0483 guard did not refuse {label}: rc={result.returncode} stderr={result.stderr!r}"
        )
    check(
        "migration 0483 upgrade guards refuse all tampered security and risk helper variants",
        True,
    )

    query(sql_0483 + "\n" + "\n".join(p.read_text() for p in later))

    meta = query(
        "SELECT p.proowner::regrole::text || '|' || coalesce(p.proacl::text,'') || '|' || "
        "p.prosecdef::text || '|' || p.provolatile::text || '|' || p.proparallel::text || '|' || "
        "p.proisstrict::text || '|' || p.proleakproof::text || '|' || "
        "coalesce(array_to_string(p.proconfig, ','), '') "
        "FROM pg_proc p WHERE p.oid='security.has_permission(text)'::regprocedure;"
    )
    check(
        "security.has_permission preserves exact owner, ACL, volatility and search_path after 0483",
        meta == EXPECTED_HAS_PERMISSION_META,
        meta,
    )

    info_vol = query(
        "SELECT provolatile FROM pg_proc WHERE oid='security.api_token_info(text,text,uuid,uuid)'::regprocedure;"
    )
    check(
        "security.api_token_info is declared VOLATILE",
        info_vol == "v",
        info_vol,
    )

    fn_def = query(
        "SELECT pg_get_functiondef('security.has_permission(text)'::regprocedure);"
    )
    check(
        "security.has_permission preserves single checked_at timestamp and single-pass dispatch",
        fn_def.count("checked_at := clock_timestamp();") == 1
        and "has_permission_pre_" not in fn_def,
        fn_def.count("checked_at := clock_timestamp();"),
    )

    rls = query(
        "SELECT string_agg(c.relname || ':' || c.relowner::regrole::text || ':' || "
        "c.relrowsecurity::text || ':' || c.relforcerowsecurity::text, ',' ORDER BY c.relname) "
        "FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace "
        "WHERE n.nspname='security' AND c.relname IN ('api_tokens','api_token_audit');"
    )
    check(
        "api_tokens and api_token_audit are owned by openetrm_security_owner with forced RLS",
        rls
        == "api_token_audit:openetrm_security_owner:true:true,api_tokens:openetrm_security_owner:true:true",
        rls,
    )

    privs = query(
        "SELECT NOT has_table_privilege('openetrm_runtime','security.api_tokens','SELECT') "
        "AND NOT has_table_privilege('openetrm_runtime','security.api_token_audit','SELECT') "
        "AND NOT has_table_privilege('openetrm_authenticator','security.api_tokens','SELECT') "
        "AND NOT has_table_privilege('openetrm_authenticator','security.api_token_audit','SELECT') "
        "AND NOT has_function_privilege('openetrm_runtime','security.api_token_info(text,text,uuid,uuid)','EXECUTE') "
        "AND NOT has_function_privilege('openetrm_runtime','security.issue_api_token_context(text,text,uuid,uuid,name,integer)','EXECUTE') "
        "AND NOT has_function_privilege('openetrm_authenticator','security.list_api_tokens()','EXECUTE') "
        "AND NOT has_function_privilege('openetrm_authenticator','security.issue_api_token(uuid,uuid,text,text,text,text[],timestamptz)','EXECUTE') "
        "AND NOT has_function_privilege('openetrm_authenticator','security.revoke_api_token(uuid,uuid,text)','EXECUTE') "
        "AND NOT has_function_privilege('openetrm_authenticator','security.require_api_token()','EXECUTE');"
    )
    check(
        "runtime and authenticator database roles obey strict function and table isolation",
        privs == "t",
        privs,
    )


def run_preview_qualification(
    root: Path,
    manifest: dict[str, Any],
    query: Any,
    dotnet: Path,
    api_dll: Path,
    base_env: dict[str, str],
) -> None:
    """Exercise preview HTTP admin token management, /api/v1 reads, risk, concurrency and revocation."""
    port = reserve_port()
    url = f"http://127.0.0.1:{port}"
    log_path = root / "preview-api.log"
    log_handle: Any = None

    def start_preview() -> subprocess.Popen[str]:
        nonlocal log_handle
        if log_handle is not None:
            log_handle.close()
        log_handle = log_path.open("w")
        proc = subprocess.Popen(
            [str(dotnet), str(api_dll), "--local-preview"],
            cwd=ROOT,
            env={**base_env, "OPENETRM_PREVIEW_PORT": str(port)},
            stdout=log_handle,
            stderr=subprocess.STDOUT,
            text=True,
        )
        wait_ready(proc, f"{url}/api/health", log_path)
        return proc

    api = start_preview()
    try:
        # 1. Book one futures trade and one financial swap via trader browser session.
        trader = PreviewClient(url)
        trader.bootstrap()
        trader.call("profile", {"profile": "trader"})
        swap_client = LifecycleSwapClient(trader, **SYNTHETIC_SWAP_REVIEW)
        frames = trader.call("workspace")["frames"]
        booking_frame = next(f for f in frames if f["at"].startswith("2020-12-18"))
        futures_ctx = {
            "snapshotId": booking_frame["id"],
            "convention": "contract_lot_execution_pnl_v2",
            "knowledgeMode": "current",
        }
        swap_ctx = {**futures_ctx, "convention": SWAP_CONVENTION}
        f_catalog = trader.call("futures/catalog", futures_ctx)
        contract = next(
            k for k in f_catalog["contracts"] if k["deliveryFrom"] == "2021-01-01"
        )
        book_id = f_catalog["books"][0]["id"]
        tb = trade_booking()
        brokers = futures_brokers(tb)
        futures_trade_id = trader.call(
            "futures/book",
            {
                **futures_ctx,
                **tb,
                **brokers,
                "operationId": str(uuid4()),
                "bookId": book_id,
                "curve": contract["curve"],
                "contractId": contract["id"],
                "definitionRevisionId": contract["definitionRevisionId"],
                "lots": "10",
                "executionPrice": "2.9",
            },
        )["tradeId"]

        s_catalog = trader.call("swaps/catalog", swap_ctx)
        idx = next(i for i in s_catalog["indices"] if i["curve"] == "base_forward")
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
        swap_trade_id = swap_client.call(
            "swaps/book",
            {
                **swap_ctx,
                **tb,
                "bookId": book_id,
                "executedAt": None,
                "discounting": False,
                "definitionRevisionId": idx["definitionRevisionId"],
                "commodity": idx["commodity"],
                "operationId": str(uuid4()),
                "quantity": "100",
                "fixedCoefficient": "-1",
                "fixed": {
                    "calendarPolicy": all_dates_policy(observation=False),
                    "price": "3",
                    "currency": idx["currencyCode"],
                    "deliveryFrom": "2021-03-01",
                    "deliveryTo": "2021-04-01",
                    "paymentSchedule": payment,
                },
                "floating": {
                    "calendarPolicy": all_dates_policy(observation=True),
                    "settlement": {
                        "mode": "curve_target",
                        "index": None,
                        "projectionPolicy": None,
                    },
                    "curve": idx["curve"],
                    "index": idx["index"],
                    "currency": idx["currencyCode"],
                    "deliveryFrom": "2021-03-01",
                    "deliveryTo": "2021-04-01",
                    "paymentSchedule": payment,
                    "resetFrequency": "monthly",
                    "averagingMethod": "none",
                    "spread": "0",
                },
            },
        )["tradeId"]

        # Browser parity reference for curve evaluation.
        browser_eval = trader.call(
            "evaluate",
            {
                "snapshotId": booking_frame["id"],
                "curve": "base_forward",
                "includeSources": True,
            },
        )

        # 2. Non-admin refusal on /api/admin/tokens and /api/admin/tokens/schema.
        trader.call("admin/tokens", expected=403)
        trader.call("admin/tokens/schema", expected=403)
        trader.call(
            "admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": str(uuid4()),
                "name": "Unauthorized attempt",
                "scopes": ["ReadMarketData"],
                "expiresAt": utc_iso(timedelta(days=1)),
            },
            expected=403,
        )
        check(
            "non-administrator is refused /api/admin/tokens read, schema and issuance",
            True,
        )

        # 3. Admin creates service principal & verifies issuance validation.
        admin = PreviewClient(url)
        admin.bootstrap()
        admin.call("profile", {"profile": "admin"})
        directory = admin.call("admin")
        viewer_id = next(
            m["id"] for m in directory["members"] if m["login"] == "viewer"
        )
        risk_human_id = next(
            m["id"] for m in directory["members"] if m["login"] == "risk"
        )

        service_member = admin.call(
            "admin/create",
            {
                "operationId": str(uuid4()),
                "login": "svc_programmatic",
                "name": "Synthetic Programmatic Service",
                "kind": "service",
                "roles": ["trader", "risk_analyst"],
            },
        )
        service_id = service_member["id"]

        future_exp = utc_iso(timedelta(days=7))
        for bad_scopes in (
            ["BookTrade"],
            ["ManageAccess"],
            ["ReadJobs"],
            ["ReadTradeParties"],
            ["RunDealRisk"],
            ["RunValuation"],
            ["ReadGasOwnedHoldings"],
            ["ReadGasOperations"],
            [],
            ["ReadMarketData", "ReadMarketData"],
        ):
            err = admin.call(
                "admin/tokens",
                {
                    "operationId": str(uuid4()),
                    "principalId": service_id,
                    "name": "Bad scope",
                    "scopes": bad_scopes,
                    "expiresAt": future_exp,
                },
                expected=422,
            )
            assert err["code"] == "api_token_scope_invalid", err

        for bad_name in ("Bad\u0000Name", "Bad\nName"):
            err = admin.call(
                "admin/tokens",
                {
                    "operationId": str(uuid4()),
                    "principalId": service_id,
                    "name": bad_name,
                    "scopes": ["ReadMarketData"],
                    "expiresAt": future_exp,
                },
                expected=422,
            )
            assert err["code"] == "api_token_input", (bad_name, err)

        unavail = admin.call(
            "admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": viewer_id,
                "name": "Excess scope",
                "scopes": ["RunScenario"],
                "expiresAt": future_exp,
            },
            expected=422,
        )
        assert unavail["code"] == "api_token_scope_unavailable", unavail

        for bad_exp in (
            utc_iso(timedelta(seconds=-10)),
            utc_iso(timedelta(days=400)),
            "2027-01-01T00:00:00+02:00",
        ):
            err = admin.call(
                "admin/tokens",
                {
                    "operationId": str(uuid4()),
                    "principalId": service_id,
                    "name": "Bad expiry",
                    "scopes": ["ReadMarketData"],
                    "expiresAt": bad_exp,
                },
                expected=422,
            )
            assert err["code"] == "api_token_expiry", (bad_exp, err)

        unknown_principal = admin.call(
            "admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": str(uuid4()),
                "name": "Missing principal",
                "scopes": ["ReadMarketData"],
                "expiresAt": future_exp,
            },
            expected=422,
        )
        assert unknown_principal["code"] == "api_token_principal", unknown_principal
        admin.call(
            "admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": service_id,
                "name": "Extra field",
                "scopes": ["ReadMarketData"],
                "expiresAt": future_exp,
                "unexpected": True,
            },
            expected=400,
        )
        check(
            "admin token issuance refuses disallowed/unconsumed scopes, control chars, missing role grants, bad expiry and unmapped fields",
            True,
        )

        # 4. Issue service token + verify D238 idempotent replay and conflict.
        issue_op = str(uuid4())
        issue_payload = {
            "operationId": issue_op,
            "principalId": service_id,
            "name": "Synthetic risk pipeline",
            "scopes": ["RunScenario", "ReadMarketData", "ReadTrades"],
            "expiresAt": future_exp,
        }
        issued_svc = admin.call("admin/tokens", issue_payload)
        svc_token = issued_svc["token"]
        svc_token_id = issued_svc["record"]["id"]
        assert (
            isinstance(svc_token, str)
            and svc_token.startswith("oet_")
            and len(svc_token) == 68
        )
        assert issued_svc["replayed"] is False
        assert issued_svc["record"]["tokenPrefix"] == svc_token[:12]
        assert issued_svc["record"]["principalKind"] == "service"
        assert issued_svc["record"]["loginKind"] == "service_credential"
        assert issued_svc["record"]["scopes"] == [
            "ReadMarketData",
            "ReadTrades",
            "RunScenario",
        ]

        expected_digest = hashlib.sha256(svc_token.encode("ascii")).hexdigest()
        stored_digest = query(
            f"SELECT token_digest FROM security.api_tokens WHERE id='{svc_token_id}';"
        )
        assert stored_digest == expected_digest
        assert (
            query(
                f"SELECT count(*) FROM security.api_token_audit WHERE detail::text LIKE '%{svc_token}%';"
            )
            == "0"
        )
        assert (
            query(
                f"SELECT count(*) FROM security.api_tokens WHERE token_digest='{svc_token}';"
            )
            == "0"
        )

        replayed_svc = admin.call("admin/tokens", issue_payload)
        assert replayed_svc["replayed"] is True and replayed_svc["token"] is None
        assert replayed_svc["record"]["id"] == svc_token_id

        conflict_svc = admin.call(
            "admin/tokens", {**issue_payload, "name": "Different name"}, expected=409
        )
        assert conflict_svc["code"] == "api_token_conflict", conflict_svc
        check(
            "service token issuance hashes secrets, enforces D238 replay without secret echo and rejects conflict",
            True,
        )

        # Issue narrow-scope human token (ReadMarketData only even though risk human holds ReadTrades/RunScenario).
        issued_human = admin.call(
            "admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": risk_human_id,
                "name": "Market-only analyst token",
                "scopes": ["ReadMarketData"],
                "expiresAt": future_exp,
            },
        )
        human_token = issued_human["token"]
        human_token_id = issued_human["record"]["id"]
        assert issued_human["record"]["principalKind"] == "human"
        assert issued_human["record"]["loginKind"] == "human_interactive"

        token_listing = admin.call("admin/tokens")
        assert len(token_listing["tokens"]) == 2 and len(token_listing["audit"]) >= 2
        assert svc_token not in json.dumps(
            token_listing
        ) and human_token not in json.dumps(token_listing)
        admin_schema = admin.call("admin/tokens/schema")
        assert (
            admin_schema["openapi"] == "3.1.0"
            and "/api/v1/whoami" in admin_schema["paths"]
            and "/api/v1/risk/jobs" in admin_schema["paths"]
        )

        # Verify audit immutability at DB level.
        immut = query("DELETE FROM security.api_token_audit;", checked=False)
        assert immut.returncode != 0, "api_token_audit must reject DELETE"
        check(
            "admin token listing omits secrets, admin schema serves OpenAPI 3.1 and api_token_audit is immutable",
            True,
        )

        # 5. Auth boundary & isolation tests on /api/v1/*.
        anon = ApiClient(url)
        err, hdrs = anon.call("/api/v1/whoami", expected=401)
        assert err["code"] == "api_token_required"
        assert "Bearer" in hdrs.get("WWW-Authenticate", "")
        assert "no-store" in hdrs.get("Cache-Control", "")
        _, anon_schema_hdrs = anon.call("/api/admin/tokens/schema", expected=(401, 403))
        assert "no-store" in anon_schema_hdrs.get("Cache-Control", "")

        err_bad, _ = anon.call(
            "/api/v1/whoami", headers={"Authorization": "Bearer invalid"}, expected=401
        )
        assert err_bad["code"] == "api_token_invalid"
        err_basic, _ = anon.call(
            "/api/v1/whoami",
            headers={"Authorization": "Basic dGVzdDp0ZXN0"},
            expected=401,
        )
        assert err_basic["code"] == "api_token_invalid"

        # Valid browser session cookie WITHOUT Bearer header MUST be rejected on /api/v1/*.
        cookie_err = trader.call("v1/whoami", expected=401)
        assert cookie_err["code"] == "api_token_required", cookie_err
        cookie_closes = trader.call(
            "v1/closes", {"context": {"mode": "current"}, "limit": 10}, expected=401
        )
        assert cookie_closes["code"] == "api_token_required", cookie_closes

        svc_api = ApiClient(url, svc_token)
        human_api = ApiClient(url, human_token)

        # Mismatched Origin on /api/v1/* must still be refused with JSON 403 origin_denied.
        origin_err, _ = svc_api.call(
            "/api/v1/closes",
            {"context": {"mode": "current"}, "limit": 10},
            headers={"Origin": "http://attacker.invalid"},
            expected=403,
        )
        assert isinstance(origin_err, dict) and origin_err["code"] == "origin_denied", (
            origin_err
        )

        # Bearer token MUST NOT work on browser/admin/write endpoints.
        svc_api.call("/api/admin/tokens", expected=(401, 403))
        svc_api.call("/api/admin/tokens/schema", expected=(401, 403))
        svc_api.call(
            "/api/swaps/book", {"operationId": str(uuid4())}, expected=(401, 403)
        )
        svc_api.call(
            "/api/futures/book", {"operationId": str(uuid4())}, expected=(401, 403)
        )
        check(
            "cookie isolation, Bearer enforcement, JSON Origin guard and non-v1 exclusion hold",
            True,
        )

        # 6. /api/v1/whoami and /api/v1/schema.
        who_svc, _ = svc_api.call("/api/v1/whoami")
        assert who_svc["principal"]["kind"] == "service"
        assert who_svc["effectivePermissions"] == [
            "ReadMarketData",
            "ReadTrades",
            "RunScenario",
        ]
        who_human, _ = human_api.call("/api/v1/whoami")
        assert who_human["principal"]["kind"] == "human"
        assert who_human["effectivePermissions"] == ["ReadMarketData"]

        schema, _ = svc_api.call("/api/v1/schema")
        assert schema == admin_schema
        assert schema["openapi"] == "3.1.0" and "/api/v1/risk/jobs" in schema["paths"]
        assert (
            schema["paths"]["/api/v1/risk/jobs"]["get"]["responses"]["200"]["content"][
                "application/json"
            ]["schema"]["type"]
            == "array"
        )
        check(
            "whoami reflects live scope intersection and schema serves OpenAPI 3.1",
            True,
        )

        # Verify security.authority_until enforces API token scopes and clamps to token expiry (HIGH-2).
        human_digest = hashlib.sha256(human_token.encode("ascii")).hexdigest()
        human_cap = query(
            f"SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_api_token_context('{human_digest}','{manifest.get('identityIssuer', 'https://preview.invalid')}',"
            f"'{manifest['tenantId']}','{manifest['workspaceId']}','preview_runtime',60);"
        ).splitlines()[-1]
        auth_until_row = query(
            f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{human_cap}');"
            f"SELECT (security.authority_until('ReadMarketData') > clock_timestamp() AND isfinite(security.authority_until('ReadMarketData')))::text"
            f" || '|' || (security.authority_until('ReadTrades') = '-infinity'::timestamptz)::text"
            f" || '|' || (security.authority_until('RunScenario') = '-infinity'::timestamptz)::text"
            f" || '|' || (security.authority_until('ReadGasOwnedHoldings') = '-infinity'::timestamptz)::text"
            f" || '|' || (security.authority_until('WriteMarketDefinitions') = '-infinity'::timestamptz)::text;"
            f"ROLLBACK;"
        ).splitlines()[-1]
        check(
            "security.authority_until returns -infinity for out-of-scope permissions and clamps in-scope permissions",
            auth_until_row == "true|true|true|true|true",
            auth_until_row,
        )

        # 7. Explicit no-defaults, strict null-input rejection (MEDIUM-3) & validation checks.
        svc_api.call("/api/v1/closes", {"context": {"mode": "current"}}, expected=400)
        svc_api.call(
            "/api/v1/closes", {"context": {"mode": "current"}, "limit": 0}, expected=422
        )
        svc_api.call("/api/v1/closes", {"context": None, "limit": 10}, expected=422)
        svc_api.call(
            "/api/v1/contexts/resolve",
            {
                "mode": "current",
                "effectiveOn": "2020-12-18",
                "knownAt": utc_iso(timedelta(seconds=-1)),
            },
            expected=422,
        )
        svc_api.call(
            "/api/v1/closes",
            {"context": {"mode": "current"}, "limit": 10, "extra": 1},
            expected=400,
        )
        check(
            "explicit input contracts reject missing limits, null required objects, conflicting context fields and unmapped members",
            True,
        )

        # 8. Market reads parity (human ReadMarketData-only token).
        closes_resp, _ = human_api.call(
            "/api/v1/closes", {"context": {"mode": "current"}, "limit": 128}
        )
        target_close = next(
            c for c in closes_resp["closes"] if c["businessDate"] == "2020-12-18"
        )
        close_id = target_close["closeId"]

        # Null required arrays/objects on market, trading and risk endpoints must return 400 or 422 (never 500 or 200).
        svc_api.call(
            "/api/v1/curves/shapes",
            {"context": {"mode": "current"}, "closeId": close_id, "curves": None},
            expected=400,
        )
        svc_api.call(
            "/api/v1/trading/positions",
            {
                "context": {"mode": "current"},
                "closeId": close_id,
                "bookIds": None,
                "portfolioIds": [],
                "offset": 0,
                "limit": 10,
            },
            expected=400,
        )
        svc_api.call(
            "/api/v1/trading/blotter",
            {"context": {"mode": "current"}, "closeId": close_id, "view": None},
            expected=422,
        )
        svc_api.call(
            "/api/v1/risk/calculate",
            {
                "context": {"mode": "current"},
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
                "bumps": [],
                "convention": "portfolio_instrument_repricing_v1",
                "numericalPolicy": "exact_rational_portfolio_repricing_v1",
                "pricingPolicy": None,
            },
            expected=422,
        )
        svc_api.call(
            "/api/v1/risk/calculate",
            {
                "context": {"mode": "current"},
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
                "bumps": [None],
                "convention": "portfolio_instrument_repricing_v1",
                "numericalPolicy": "exact_rational_portfolio_repricing_v1",
                "pricingPolicy": None,
            },
            expected=422,
        )
        check(
            "null required JSON objects and arrays are rejected with 400/422 across market, trading and risk endpoints",
            True,
        )

        ctx_resolved, _ = human_api.call(
            "/api/v1/contexts/resolve", {"mode": "current", "effectiveOn": "2020-12-18"}
        )
        pinned_ctx = {
            "mode": "at",
            "effectiveOn": ctx_resolved["context"]["effectiveOn"],
            "knownAt": ctx_resolved["context"]["knownAt"],
            "knownThrough": ctx_resolved["context"]["knownThrough"],
            "restoreKey": ctx_resolved["restoreKey"],
        }
        ctx_repeat, _ = human_api.call("/api/v1/contexts/resolve", pinned_ctx)
        assert (
            ctx_repeat["context"]["contextId"] == ctx_resolved["context"]["contextId"]
        )
        human_api.call(
            "/api/v1/contexts/resolve",
            {**pinned_ctx, "restoreKey": "0" * 64},
            expected=422,
        )

        close_hist, _ = human_api.call(
            "/api/v1/closes/history",
            {
                "context": pinned_ctx,
                "session": target_close["session"],
                "businessDate": target_close["businessDate"],
            },
        )
        assert close_hist["history"]["inForce"]["id"] == close_id
        assert close_hist["history"]["inForce"]["recordedBy"] is None
        assert close_hist["history"]["revision"] >= 1

        nav, _ = human_api.call(
            "/api/v1/market/navigation", {"context": pinned_ctx, "closeId": close_id}
        )
        assert any(c["code"] == "base_forward" for c in nav["navigation"]["curves"])

        api_eval, _ = human_api.call(
            "/api/v1/curves/evaluate",
            {
                "context": pinned_ctx,
                "closeId": close_id,
                "curve": "base_forward",
                "includeSources": True,
            },
        )
        assert api_eval["points"] == browser_eval["points"], (
            "Curve evaluation must match browser parity"
        )

        shapes, _ = human_api.call(
            "/api/v1/curves/shapes",
            {"context": pinned_ctx, "closeId": close_id, "curves": ["base_forward"]},
        )
        assert (
            len(shapes["curves"]) == 1
            and shapes["curves"][0]["curve"] == "base_forward"
        )

        contract_id = api_eval["points"][0]["contractId"]
        history, _ = human_api.call(
            "/api/v1/curves/history",
            {
                "context": pinned_ctx,
                "closeId": close_id,
                "curve": "base_forward",
                "contractId": contract_id,
                "revisionPolicy": "exact_snapshot_pins_v1",
            },
        )
        assert len(history["points"]) >= 1
        check(
            "market reads (contexts, closes, navigation, evaluate, shapes, history) match exact parity",
            True,
        )

        # 9. Scope enforcement: ReadMarketData-only token refused trading and risk endpoints.
        for path, payload in (
            ("/api/v1/trading/directory", {"context": pinned_ctx, "closeId": close_id}),
            (
                "/api/v1/trading/positions",
                {
                    "context": pinned_ctx,
                    "closeId": close_id,
                    "bookIds": [book_id],
                    "portfolioIds": [],
                    "offset": 0,
                    "limit": 10,
                },
            ),
            (
                "/api/v1/risk/catalog",
                {
                    "context": pinned_ctx,
                    "closeId": close_id,
                    "bookIds": [book_id],
                    "portfolioIds": [],
                },
            ),
        ):
            denied_err, _ = human_api.call(path, payload, expected=403)
            assert (
                denied_err["code"] == "access_denied"
                and "test identity" not in denied_err["message"].lower()
            ), denied_err
        human_api.call("/api/v1/risk/jobs", expected=403)
        check(
            "narrow ReadMarketData token is denied trading and risk routes even when principal holds broader roles",
            True,
        )

        # 10. Trading reads + stateless concurrent temporal contexts (C1 before second booking, C2 after).
        c1_resp, _ = svc_api.call(
            "/api/v1/contexts/resolve", {"mode": "current", "effectiveOn": "2020-12-18"}
        )
        c1 = {
            "mode": "at",
            "effectiveOn": c1_resp["context"]["effectiveOn"],
            "knownAt": c1_resp["context"]["knownAt"],
            "knownThrough": c1_resp["context"]["knownThrough"],
            "restoreKey": c1_resp["restoreKey"],
        }
        directory_v1, _ = svc_api.call(
            "/api/v1/trading/directory", {"context": c1, "closeId": close_id}
        )
        assert any(b["id"] == book_id for b in directory_v1["books"])

        pos_c1_p0, _ = svc_api.call(
            "/api/v1/trading/positions",
            {
                "context": c1,
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
                "offset": 0,
                "limit": 1,
            },
        )
        assert pos_c1_p0["total"] == 2 and pos_c1_p0["nextOffset"] == 1

        # Book a third trade while C1 stays pinned in history.
        trader.call(
            "futures/book",
            {
                **futures_ctx,
                **tb,
                **brokers,
                "operationId": str(uuid4()),
                "bookId": book_id,
                "curve": contract["curve"],
                "contractId": contract["id"],
                "definitionRevisionId": contract["definitionRevisionId"],
                "lots": "5",
                "executionPrice": "3.0",
            },
        )
        # Second page at C1 MUST remain coherent with total=2 despite the new booking!
        pos_c1_p1, _ = svc_api.call(
            "/api/v1/trading/positions",
            {
                "context": c1,
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
                "offset": 1,
                "limit": 1,
            },
        )
        assert pos_c1_p1["total"] == 2 and pos_c1_p1["nextOffset"] is None

        c2_resp, _ = svc_api.call(
            "/api/v1/contexts/resolve", {"mode": "current", "effectiveOn": "2020-12-18"}
        )
        c2 = {
            "mode": "at",
            "effectiveOn": c2_resp["context"]["effectiveOn"],
            "knownAt": c2_resp["context"]["knownAt"],
            "knownThrough": c2_resp["context"]["knownThrough"],
            "restoreKey": c2_resp["restoreKey"],
        }

        def read_positions(ctx: dict[str, Any]) -> int:
            resp, _ = ApiClient(url, svc_token).call(
                "/api/v1/trading/positions",
                {
                    "context": ctx,
                    "closeId": close_id,
                    "bookIds": [book_id],
                    "portfolioIds": [],
                    "offset": 0,
                    "limit": 10,
                },
            )
            return int(resp["total"])

        with ThreadPoolExecutor(max_workers=6) as pool:
            tasks = [
                pool.submit(read_positions, c1 if i % 2 == 0 else c2) for i in range(12)
            ]
            totals = [t.result() for t in tasks]
        assert all(totals[i] == (2 if i % 2 == 0 else 3) for i in range(12)), totals

        blotter, _ = svc_api.call(
            "/api/v1/trading/blotter",
            {
                "context": c2,
                "closeId": close_id,
                "view": {
                    "mode": "trades",
                    "bookIds": [book_id],
                    "portfolioIds": [],
                    "groupBy": [],
                    "measures": [],
                    "pivotConvention": None,
                },
            },
        )
        assert len(blotter["holdings"]) == 3

        fut_read, _ = svc_api.call(
            "/api/v1/trading/futures/read",
            {"context": c2, "closeId": close_id, "tradeId": futures_trade_id},
        )
        assert fut_read["state"]["tradeId"] == futures_trade_id

        swp_read, _ = svc_api.call(
            "/api/v1/trading/swaps/read",
            {"context": c2, "closeId": close_id, "tradeId": swap_trade_id},
        )
        assert swp_read["state"]["tradeId"] == swap_trade_id
        check(
            "trading reads, multi-page pinned coherence and concurrent multi-context isolation pass",
            True,
        )

        # 11. Portfolio risk catalog, synchronous calculation and durable risk jobs (D238).
        risk_cat, _ = svc_api.call(
            "/api/v1/risk/catalog",
            {
                "context": c2,
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
            },
        )
        target_axis = risk_cat["scenarioTargets"][0]["factor"]
        bump = {
            "factor": target_axis,
            "size": "0.1",
            "convention": risk_cat["bumpConvention"],
        }
        calc, _ = svc_api.call(
            "/api/v1/risk/calculate",
            {
                "context": c2,
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
                "bumps": [bump],
                "convention": risk_cat["convention"],
                "numericalPolicy": risk_cat["numericalPolicy"],
                "pricingPolicy": risk_cat["pricingPolicy"],
                "detail": "books",
            },
        )
        assert (
            calc["convention"] == risk_cat["convention"]
            and calc["numericalPolicy"] == risk_cat["numericalPolicy"]
        ), calc

        # Risk job submission must reject mode="current" AND mode="end_of_day" (MEDIUM-4).
        for bad_job_ctx in (
            {"mode": "current"},
            {"mode": "end_of_day", "effectiveOn": "2020-12-18", "timeZone": "UTC"},
        ):
            ctx_job_err, _ = svc_api.call(
                "/api/v1/risk/jobs",
                {
                    "requestId": str(uuid4()),
                    "context": bad_job_ctx,
                    "closeId": close_id,
                    "bookIds": [book_id],
                    "portfolioIds": [],
                    "bumps": [bump],
                    "convention": risk_cat["convention"],
                    "numericalPolicy": risk_cat["numericalPolicy"],
                    "pricingPolicy": risk_cat["pricingPolicy"],
                    "detail": "books",
                },
                expected=422,
            )
            assert ctx_job_err["code"] == "risk_job_context", (bad_job_ctx, ctx_job_err)

        job_req_id = str(uuid4())
        job_payload = {
            "requestId": job_req_id,
            "context": c2,
            "closeId": close_id,
            "bookIds": [book_id],
            "portfolioIds": [],
            "bumps": [bump],
            "convention": risk_cat["convention"],
            "numericalPolicy": risk_cat["numericalPolicy"],
            "pricingPolicy": risk_cat["pricingPolicy"],
            "detail": "books",
        }
        job, _ = svc_api.call("/api/v1/risk/jobs", job_payload)
        job_id = job["id"]
        job_replay, _ = svc_api.call("/api/v1/risk/jobs", job_payload)
        assert job_replay["id"] == job_id
        conflict_job, _ = svc_api.call(
            "/api/v1/risk/jobs",
            {**job_payload, "bumps": [{**bump, "size": "0.2"}]},
            expected=409,
        )
        assert conflict_job["code"] == "risk_job_conflict", conflict_job

        jobs_list, _ = svc_api.call("/api/v1/risk/jobs")
        assert any(j["id"] == job_id for j in jobs_list)
        job_read, _ = svc_api.call(f"/api/v1/risk/jobs/{job_id}")
        assert job_read["id"] == job_id

        # Verify HIGH-1: risk.jobs pins api_token_id, revocation/expiry fences risk.authorized,
        # and gas-owned jobs are never visible or cancellable through API token contexts.
        assert (
            query(f"SELECT api_token_id FROM risk.jobs WHERE id='{job_id}';")
            == svc_token_id
        )
        assert (
            query(f"SELECT risk.authorized(j) FROM risk.jobs j WHERE j.id='{job_id}';")
            == "t"
        )
        fenced_expiry = query(
            f"BEGIN;"
            f"UPDATE security.api_tokens SET created_at=clock_timestamp()-interval '2 seconds',"
            f" expires_at=clock_timestamp()-interval '1 second' WHERE id='{svc_token_id}';"
            f"SELECT risk.authorized(j) FROM risk.jobs j WHERE j.id='{job_id}';"
            f"ROLLBACK;"
        ).splitlines()[-1]
        fenced_revoke = query(
            f"BEGIN;"
            f"UPDATE security.api_tokens SET revoked_at=clock_timestamp(),"
            f" revocation_reason='synthetic_fence' WHERE id='{svc_token_id}';"
            f"SELECT risk.authorized(j) FROM risk.jobs j WHERE j.id='{job_id}';"
            f"ROLLBACK;"
        ).splitlines()[-1]
        assert fenced_expiry == "f" and fenced_revoke == "f", (
            fenced_expiry,
            fenced_revoke,
        )

        svc_digest = hashlib.sha256(svc_token.encode("ascii")).hexdigest()
        svc_owner_cap = query(
            f"SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_api_token_context('{svc_digest}','{manifest.get('identityIssuer', 'https://preview.invalid')}',"
            f"'{manifest['tenantId']}','{manifest['workspaceId']}','preview_owner',60);"
        ).splitlines()[-1]
        gas_job_id = str(uuid4())
        gas_isolation = query(
            f"BEGIN;"
            f"SELECT security.use_context('{svc_owner_cap}');"
            f"DO $$ DECLARE r risk.jobs; listed jsonb; denied boolean := false; BEGIN "
            f" SELECT * INTO r FROM risk.jobs WHERE id='{job_id}';"
            f" UPDATE security.request_contexts SET read_sources=ARRAY[security.coordinates_from_inputs(r.catalog_id,r.input_business_on,r.input_known_at,r.input_system_id,r.input_timeline)] WHERE id='{svc_owner_cap}';"
            f" r.id := '{gas_job_id}'; r.request_id := gen_random_uuid(); r.api_token_id := NULL;"
            f" r.request := jsonb_set(r.request, '{{pricingPolicy,gasOwned}}', '{{\"synthetic\":true}}'::jsonb);"
            f" INSERT INTO risk.jobs VALUES (r.*);"
            f" IF NOT risk.needs_gas(r) OR NOT risk.authorized(r) THEN RAISE EXCEPTION 'gas fixture failed'; END IF;"
            f" listed := risk.list('{manifest['catalogId']}', 'portfolio_instrument_repricing_v1');"
            f" IF EXISTS(SELECT 1 FROM jsonb_array_elements(listed) e WHERE e->>'jobId'='{gas_job_id}') THEN "
            f"  RAISE EXCEPTION 'gas job leaked into api token risk.list'; END IF;"
            f" IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(listed) e WHERE e->>'jobId'='{job_id}') THEN "
            f"  RAISE EXCEPTION 'owned api token job missing from risk.list'; END IF;"
            f" BEGIN PERFORM risk.owner('{gas_job_id}');"
            f" EXCEPTION WHEN SQLSTATE '42501' THEN denied := true; END;"
            f" IF NOT denied THEN RAISE EXCEPTION 'gas job was not refused by risk.owner'; END IF;"
            f" UPDATE security.request_contexts SET api_token_id = NULL WHERE id='{svc_owner_cap}';"
            f" PERFORM risk.owner('{gas_job_id}');"
            f" listed := risk.list('{manifest['catalogId']}', 'portfolio_instrument_repricing_v1');"
            f" IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(listed) e WHERE e->>'jobId'='{gas_job_id}') THEN "
            f"  RAISE EXCEPTION 'interactive control did not see gas job'; END IF;"
            f"END $$;"
            f"SELECT 'ok';"
            f"ROLLBACK;"
        ).splitlines()[-1]
        check(
            "risk jobs pin api_token_id, fence revocation/expiry and isolate gas-owned jobs from API tokens",
            gas_isolation == "ok",
            gas_isolation,
        )

        job_cancelled, _ = svc_api.call(
            f"/api/v1/risk/jobs/{job_id}/cancel", method="POST"
        )
        assert job_cancelled["state"] == "cancelled", job_cancelled
        check(
            "portfolio risk catalog, calculation and D238 durable risk jobs lifecycle pass",
            True,
        )

        # 12. Server restart preserves token & pinned historical context usability.
        api.terminate()
        api.wait(timeout=10)
        api = start_preview()
        after_restart_who, _ = svc_api.call("/api/v1/whoami")
        assert after_restart_who["token"]["id"] == svc_token_id
        after_restart_pos, _ = svc_api.call(
            "/api/v1/trading/positions",
            {
                "context": c1,
                "closeId": close_id,
                "bookIds": [book_id],
                "portfolioIds": [],
                "offset": 0,
                "limit": 10,
            },
        )
        assert after_restart_pos["total"] == 2
        check(
            "server restart preserves API token auth and stateless historical context reads",
            True,
        )

        # Re-bootstrap admin and approver after server restart.
        admin = PreviewClient(url)
        admin.bootstrap()
        admin.call("profile", {"profile": "admin"})

        # 12b. D375 close replacement parity on /closes, /curves/evaluate and /curves/history (HIGH-3).
        pre_replace_resp, _ = human_api.call(
            "/api/v1/contexts/resolve", {"mode": "current", "effectiveOn": "2020-12-18"}
        )
        pre_replace_ctx = {
            "mode": "at",
            "effectiveOn": pre_replace_resp["context"]["effectiveOn"],
            "knownAt": pre_replace_resp["context"]["knownAt"],
            "knownThrough": pre_replace_resp["context"]["knownThrough"],
            "restoreKey": pre_replace_resp["restoreKey"],
        }
        grant_close_session(admin, query, manifest, "approver", target_close["session"])
        approver = PreviewClient(url)
        approver.bootstrap()
        approver.call("profile", {"profile": "approver"})
        approver_frame = next(
            f
            for f in approver.call("workspace")["frames"]
            if f["at"].startswith("2020-12-18")
        )
        replaced_close = approver.call(
            "market/closes/register",
            {
                "requestId": str(uuid4()),
                "snapshotId": approver_frame["id"],
                "name": "Synthetic restated API close",
                "session": target_close["session"],
                "businessDate": "2020-12-18",
            },
        )
        new_close_id = replaced_close["id"]
        assert new_close_id != close_id, (new_close_id, close_id)

        cur_closes, _ = human_api.call(
            "/api/v1/closes", {"context": {"mode": "current"}, "limit": 128}
        )
        cur_close_ids = {c["closeId"] for c in cur_closes["closes"]}
        assert new_close_id in cur_close_ids and close_id not in cur_close_ids, (
            cur_close_ids
        )
        assert all(c["replacedBy"] is None for c in cur_closes["closes"])

        stale_eval_err, _ = human_api.call(
            "/api/v1/curves/evaluate",
            {
                "context": {"mode": "current"},
                "closeId": close_id,
                "curve": "base_forward",
            },
            expected=422,
        )
        assert (
            stale_eval_err["code"] == "close_replaced"
            and new_close_id in stale_eval_err["message"]
        ), stale_eval_err
        human_api.call(
            "/api/v1/curves/evaluate",
            {
                "context": {"mode": "current"},
                "closeId": new_close_id,
                "curve": "base_forward",
            },
        )
        for rev_policy in ("exact_snapshot_pins_v1", "as_known_at_cutoff_v1"):
            hist_after, _ = human_api.call(
                "/api/v1/curves/history",
                {
                    "context": {"mode": "current"},
                    "closeId": new_close_id,
                    "curve": "base_forward",
                    "contractId": contract_id,
                    "revisionPolicy": rev_policy,
                },
            )
            assert len(hist_after["points"]) >= 1, (rev_policy, hist_after)

        # Under historical cutoff BEFORE replacement, C1 remains in force and C2 is invisible (D375).
        hist_closes, _ = human_api.call(
            "/api/v1/closes", {"context": pre_replace_ctx, "limit": 128}
        )
        hist_close_ids = {c["closeId"] for c in hist_closes["closes"]}
        assert close_id in hist_close_ids and new_close_id not in hist_close_ids, (
            hist_close_ids
        )
        human_api.call(
            "/api/v1/curves/evaluate",
            {
                "context": pre_replace_ctx,
                "closeId": close_id,
                "curve": "base_forward",
            },
        )
        hist_chain, _ = human_api.call(
            "/api/v1/closes/history",
            {
                "context": {"mode": "current"},
                "session": target_close["session"],
                "businessDate": "2020-12-18",
            },
        )
        assert hist_chain["history"]["inForce"]["id"] == new_close_id and any(
            c["id"] == close_id for c in hist_chain["history"]["replaced"]
        ), hist_chain
        assert (
            hist_chain["history"]["revision"] == close_hist["history"]["revision"] + 1
        )
        check(
            "D375 close replacement filters /closes and /curves/history to in-force closes while preserving pre-replacement cutoffs",
            True,
        )

        # 13. Live role shrinkage immediately reduces effective permissions without revoking token.
        admin.call(
            "admin/update",
            {
                "operationId": str(uuid4()),
                "id": service_id,
                "expectedVersion": service_member["version"],
                "name": service_member["name"],
                "enabled": True,
                "roles": ["viewer"],
            },
        )
        shrunk_who, _ = svc_api.call("/api/v1/whoami")
        assert shrunk_who["effectivePermissions"] == ["ReadMarketData"], shrunk_who
        svc_api.call("/api/v1/closes", {"context": {"mode": "current"}, "limit": 5})
        svc_api.call(
            "/api/v1/trading/directory",
            {"context": c2, "closeId": close_id},
            expected=403,
        )
        svc_api.call("/api/v1/risk/jobs", expected=403)
        check(
            "live role grant shrinkage immediately narrows active API token permissions",
            True,
        )

        # 14. Explicit revocation + control-char rejection + D238 replay + conflict.
        bad_revoke = admin.call(
            f"admin/tokens/{human_token_id}/revoke",
            {"operationId": str(uuid4()), "reason": "Bad\u0000Reason"},
            expected=422,
        )
        assert bad_revoke["code"] == "api_token_input", bad_revoke
        revoke_op = str(uuid4())
        revoked = admin.call(
            f"admin/tokens/{human_token_id}/revoke",
            {"operationId": revoke_op, "reason": "Routine rotation"},
        )
        assert revoked["replayed"] is False and revoked["record"]["active"] is False
        revoked_again = admin.call(
            f"admin/tokens/{human_token_id}/revoke",
            {"operationId": revoke_op, "reason": "Routine rotation"},
        )
        assert revoked_again["replayed"] is True
        admin.call(
            f"admin/tokens/{human_token_id}/revoke",
            {"operationId": revoke_op, "reason": "Changed reason"},
            expected=409,
        )
        human_api.call("/api/v1/whoami", expected=401)
        human_api.call(
            "/api/v1/closes", {"context": {"mode": "current"}, "limit": 5}, expected=401
        )
        check("explicit token revocation is immediate and obeys D238 idempotency", True)

        # 15. Disabling membership automatically revokes active tokens via trigger + audit row.
        admin.call(
            "admin/update",
            {
                "operationId": str(uuid4()),
                "id": service_id,
                "expectedVersion": service_member["version"] + 1,
                "name": service_member["name"],
                "enabled": False,
                "roles": ["viewer"],
            },
        )
        svc_api.call("/api/v1/whoami", expected=401)
        disable_reason = query(
            f"SELECT revocation_reason FROM security.api_tokens WHERE id='{svc_token_id}';"
        )
        disable_audit = query(
            f"SELECT count(*) FROM security.api_token_audit WHERE token_id='{svc_token_id}' AND event='disabled';"
        )
        assert disable_reason == "membership_disabled" and disable_audit == "1", (
            disable_reason,
            disable_audit,
        )
        check(
            "disabling workspace membership auto-revokes active tokens with immutable audit row",
            True,
        )

        # 16. Expiry enforcement.
        short_issued = admin.call(
            "admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": viewer_id,
                "name": "Short-lived token",
                "scopes": ["ReadMarketData"],
                "expiresAt": utc_iso(timedelta(seconds=2)),
            },
        )
        short_api = ApiClient(url, short_issued["token"])
        short_api.call("/api/v1/whoami")
        time.sleep(2.4)
        short_api.call("/api/v1/whoami", expected=401)
        check("expired programmatic API token is immediately refused with 401", True)
    finally:
        if api.poll() is None:
            api.terminate()
            api.wait(timeout=10)
        if log_handle is not None:
            log_handle.close()


def run_hosted_qualification(
    root: Path,
    manifest: dict[str, Any],
    query: Any,
    dotnet: Path,
    api_dll: Path,
    base_env: dict[str, str],
) -> None:
    """Exercise hosted HTTPS TLS-proxy mode for service and human programmatic tokens."""
    hosted_dir = root / "hosted"
    hosted_dir.mkdir(mode=0o700)
    state_dir, def_dir = hosted_dir / "state", hosted_dir / "manifest"
    state_dir.mkdir(mode=0o700)
    def_dir.mkdir(mode=0o700)
    api_port = reserve_port()

    class ProxyHandler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def forward(self) -> None:
            conn = http.client.HTTPConnection("127.0.0.1", api_port, timeout=20)
            headers = {
                k: v
                for k, v in self.headers.items()
                if k.lower()
                not in ("host", "x-forwarded-proto", "x-forwarded-for", "connection")
            }
            headers.update(
                {
                    "Host": self.headers["Host"],
                    "X-Forwarded-Proto": "https",
                    "X-Forwarded-For": self.client_address[0],
                }
            )
            body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
            try:
                conn.request(self.command, self.path, body, headers)
                resp = conn.getresponse()
                content = resp.read()
                self.send_response(resp.status)
                for key, value in resp.getheaders():
                    if key.lower() not in (
                        "connection",
                        "transfer-encoding",
                        "content-length",
                    ):
                        self.send_header(key, value)
                self.send_header("Content-Length", str(len(content)))
                self.end_headers()
                self.wfile.write(content)
            except ConnectionRefusedError:
                self.send_response(503)
                self.end_headers()
            finally:
                conn.close()

        do_GET = forward
        do_POST = forward

    proxy = ThreadingHTTPServer(("127.0.0.1", 0), ProxyHandler)
    origin = f"https://127.0.0.1:{proxy.server_port}"
    cert, key, pfx = (
        hosted_dir / "tls.pem",
        hosted_dir / "tls.key",
        hosted_dir / "protection.pfx",
    )
    subprocess.run(
        [
            "openssl",
            "req",
            "-x509",
            "-newkey",
            "rsa:2048",
            "-nodes",
            "-keyout",
            str(key),
            "-out",
            str(cert),
            "-days",
            "1",
            "-subj",
            "/CN=127.0.0.1",
            "-addext",
            "subjectAltName=IP:127.0.0.1",
        ],
        check=True,
        capture_output=True,
    )
    subprocess.run(
        [
            "openssl",
            "pkcs12",
            "-export",
            "-out",
            str(pfx),
            "-inkey",
            str(key),
            "-in",
            str(cert),
            "-passout",
            "pass:",
        ],
        check=True,
        capture_output=True,
    )
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain(cert, key)
    proxy.socket = tls.wrap_socket(proxy.socket, server_side=True)
    proxy_thread = threading.Thread(target=proxy.serve_forever, daemon=True)
    proxy_thread.start()

    selected_manifest = {
        **manifest,
        "mode": "hosted-pilot",
        "identityIssuer": origin + "/local",
    }
    (def_dir / "manifest.json").write_text(json.dumps(selected_manifest))
    for name, var in (
        ("runtime", "OPENETRM_PREVIEW_RUNTIME"),
        ("authenticator", "OPENETRM_PREVIEW_AUTHENTICATOR"),
    ):
        (hosted_dir / f"{name}.connection").write_text(base_env[var])
    cred_keys = [
        str(hosted_dir / name) for name in ("credential.key", "credential-retry.key")
    ]
    for cred_path in cred_keys:
        with os.fdopen(
            os.open(cred_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb"
        ) as fh:
            fh.write(secrets.token_bytes(32))
    limits = json.loads((ROOT / "deploy/process-limits.example.json").read_text())
    limits["signInAttemptsPerMinute"] = 6
    host_config = {
        "installationId": str(uuid4()),
        "publicOrigin": origin,
        "stateDirectory": str(state_dir),
        "webDirectory": str(root / "web"),
        "manifestDirectory": str(def_dir),
        "runtimeConnectionFile": str(hosted_dir / "runtime.connection"),
        "authenticatorConnectionFile": str(hosted_dir / "authenticator.connection"),
        "listenPort": api_port,
        "trustedProxyNetwork": "127.0.0.1/32",
        "protectionCertificateFile": str(pfx),
        "credentialKeyFile": cred_keys[0],
        "credentialRetryKeyFile": cred_keys[1],
        "limits": limits,
    }
    config_file = hosted_dir / "host.json"
    config_file.write_text(json.dumps(host_config))

    log_path = hosted_dir / "api.log"
    log_file = log_path.open("w")
    api = subprocess.Popen(
        [str(dotnet), str(api_dll), "--hosted-pilot"],
        cwd=ROOT,
        env={**base_env, "OPENETRM_HOSTED_CONFIG": str(config_file)},
        stdout=log_file,
        stderr=subprocess.STDOUT,
        text=True,
    )
    ssl_ctx = ssl.create_default_context(cafile=str(cert))
    try:
        wait_ready(api, f"{origin}/auth", log_path, ssl_context=ssl_ctx)

        password = "Synthetic hosted password 42!"
        tenant, workspace = manifest["tenantId"], manifest["workspaceId"]

        def provision(login: str, roles: list[str]) -> str:
            account, invite = str(uuid4()), secrets.token_hex(32)
            digest = hashlib.sha256(invite.encode()).hexdigest()
            role_list = ",".join(repr(r) for r in roles)
            query(
                f"INSERT INTO security.principals VALUES('{account}','human',true);"
                f"INSERT INTO security.identity_bindings VALUES('{origin}/local','{account}','{account}','human_interactive');"
                f"INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{account}','pending_{uuid4().hex[:12]}','Pending',true,1);"
                f"INSERT INTO security.hosted_accounts(principal_id,issuer,tenant_id,workspace_id) VALUES('{account}','{origin}/local','{tenant}','{workspace}');"
                f"INSERT INTO security.hosted_invitations(token_digest,principal_id,purpose,expires_at) VALUES('{digest}','{account}','claim',clock_timestamp()+interval '1 hour');"
                f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{account}',id,'{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false FROM security.roles WHERE code=ANY(ARRAY[{role_list}]);"
            )
            claimant = HostedBrowserClient(origin, cert)
            _, hdrs = claimant.call(
                "/auth/claim",
                {
                    "invitation": invite,
                    "login": login,
                    "name": f"Hosted {login}",
                    "password": password,
                    "__RequestVerificationToken": claimant.form_token(),
                },
                form=True,
                expected=302,
            )
            assert hdrs["Location"] == "/auth?claimed=1"
            return account

        provision("hosted_admin", ["access_administrator"])
        hosted_human_id = provision("hosted_analyst", ["trader", "risk_analyst"])

        admin_browser = HostedBrowserClient(origin, cert)
        admin_browser.login("hosted_admin", password)
        admin_browser.bootstrap()

        # Hosted /api/admin/create MUST refuse kind="human" (403) and service+access_administrator (422),
        # while admitting non-admin kind="service" (200), and /api/admin/update MUST refuse promoting service to access_administrator.
        admin_browser.call(
            "/api/admin/create",
            {
                "operationId": str(uuid4()),
                "login": "forged_human",
                "name": "Forged Human",
                "kind": "human",
                "roles": ["access_administrator"],
            },
            expected=403,
        )
        svc_admin_err, _ = admin_browser.call(
            "/api/admin/create",
            {
                "operationId": str(uuid4()),
                "login": "forged_svc_admin",
                "name": "Forged Service Admin",
                "kind": "service",
                "roles": ["access_administrator"],
            },
            expected=422,
        )
        assert svc_admin_err["code"] == "admin_input", svc_admin_err
        hosted_svc, _ = admin_browser.call(
            "/api/admin/create",
            {
                "operationId": str(uuid4()),
                "login": "hosted_svc_reader",
                "name": "Hosted Service Reader",
                "kind": "service",
                "roles": ["trader", "risk_analyst"],
            },
        )
        svc_promote_err, _ = admin_browser.call(
            "/api/admin/update",
            {
                "operationId": str(uuid4()),
                "id": hosted_svc["id"],
                "expectedVersion": hosted_svc["version"],
                "name": hosted_svc["name"],
                "enabled": True,
                "roles": ["trader", "risk_analyst", "access_administrator"],
            },
            expected=422,
        )
        assert svc_promote_err["code"] == "admin_input", svc_promote_err
        check(
            "hosted admin routes refuse kind='human' (403) and service access_administrator (422) while admitting non-admin services",
            True,
        )

        exp = utc_iso(timedelta(days=5))
        svc_tok, _ = admin_browser.call(
            "/api/admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": hosted_svc["id"],
                "name": "Hosted service token",
                "scopes": ["ReadMarketData", "ReadTrades", "RunScenario"],
                "expiresAt": exp,
            },
        )
        human_tok, _ = admin_browser.call(
            "/api/admin/tokens",
            {
                "operationId": str(uuid4()),
                "principalId": hosted_human_id,
                "name": "Hosted human token",
                "scopes": ["ReadMarketData", "ReadTrades"],
                "expiresAt": exp,
            },
        )

        hosted_admin_schema, hosted_schema_hdrs = admin_browser.call(
            "/api/admin/tokens/schema"
        )
        assert (
            hosted_admin_schema["openapi"] == "3.1.0"
            and "/api/v1/whoami" in hosted_admin_schema["paths"]
        )
        assert "no-store" in hosted_schema_hdrs.get("Cache-Control", "")

        # Signed-in hosted browser cookie without Bearer MUST get 401 api_token_required on /api/v1/*.
        cookie_v1, _ = admin_browser.call("/api/v1/whoami", expected=401)
        assert cookie_v1["code"] == "api_token_required", cookie_v1

        # Both hosted service and human tokens work over HTTPS without cookies, Origin or CSRF.
        hosted_svc_api = ApiClient(origin, svc_tok["token"], ssl_context=ssl_ctx)
        hosted_human_api = ApiClient(origin, human_tok["token"], ssl_context=ssl_ctx)

        # Valid Bearer accompanied by a bogus/revoked browser cookie MUST skip cookie auth (no Set-Cookie) (MEDIUM-1).
        who_s, who_s_hdrs = hosted_svc_api.call(
            "/api/v1/whoami",
            headers={"Cookie": "__Host-openetrm_account=stale-revoked-cookie-value"},
        )
        assert (
            who_s["mode"] == "hosted-pilot" and who_s["principal"]["kind"] == "service"
        )
        assert not who_s_hdrs.get_all("Set-Cookie"), who_s_hdrs.get_all("Set-Cookie")

        who_h, _ = hosted_human_api.call("/api/v1/whoami")
        assert who_h["mode"] == "hosted-pilot" and who_h["principal"]["kind"] == "human"

        closes_h, _ = hosted_human_api.call(
            "/api/v1/closes", {"context": {"mode": "current"}, "limit": 20}
        )
        close_id = next(
            c["closeId"]
            for c in closes_h["closes"]
            if c["businessDate"] == "2020-12-18"
        )
        dir_h, _ = hosted_human_api.call(
            "/api/v1/trading/directory",
            {"context": {"mode": "current"}, "closeId": close_id},
        )
        assert len(dir_h["books"]) >= 1
        hosted_svc_api.call(
            "/api/v1/risk/catalog",
            {
                "context": {"mode": "current"},
                "closeId": close_id,
                "bookIds": [dir_h["books"][0]["id"]],
                "portfolioIds": [],
            },
        )

        # Bearer token without hosted cookie CANNOT reach /api/admin/tokens or /api/admin/tokens/schema.
        err_admin, _ = hosted_svc_api.call("/api/admin/tokens", expected=401)
        assert err_admin["code"] == "sign_in_required", err_admin
        err_admin_schema, _ = hosted_svc_api.call(
            "/api/admin/tokens/schema", expected=401
        )
        assert err_admin_schema["code"] == "sign_in_required", err_admin_schema

        bad_api = ApiClient(origin, "oet_" + "0" * 64, ssl_context=ssl_ctx)
        assert_failed_bearer_rate_limit(bad_api, limits["signInAttemptsPerMinute"])
        check(
            "hosted HTTPS /api/v1 authenticates human & service tokens, skips cookie middleware and rate-limits bad bearers",
            True,
        )
    finally:
        if api.poll() is None:
            api.terminate()
            api.wait(timeout=10)
        log_file.close()
        proxy.shutdown()
        proxy.server_close()


def main() -> None:
    """Run all programmatic API database, preview HTTP and hosted HTTPS qualification checks."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    args = parser.parse_args()

    pg_bin = args.pg_bin.resolve()
    dotnet = args.dotnet.resolve()
    env = {
        k: v
        for k, v in os.environ.items()
        if not k.startswith(("PG", "OPENETRM_PREVIEW_", "ASPNETCORE_", "DOTNET_"))
    }
    env.update(
        {"PGTZ": "UTC", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1"}
    )

    if not args.no_build:
        subprocess.run(
            [
                str(dotnet),
                "build",
                "src/OpenEtrm.Api/OpenEtrm.Api.csproj",
                "--no-restore",
                "-v",
                "q",
            ],
            cwd=ROOT,
            env=env,
            check=True,
        )

    api_dll = ROOT / "src/OpenEtrm.Api/bin/Debug/net10.0/OpenEtrm.Api.dll"
    assert api_dll.is_file(), f"Missing built API binary: {api_dll}"

    owned = Path(tempfile.mkdtemp(prefix="oetrm-prog-api-", dir="/tmp")).resolve()
    os.chmod(owned, 0o700)
    data_dir = owned / "data"
    pg_port = str(reserve_port())
    psql_cmd = [
        str(pg_bin / "psql"),
        "-X",
        "-h",
        str(owned),
        "-p",
        pg_port,
        "-U",
        "preview_owner",
        "-d",
        "postgres",
        "-qAt",
        "-v",
        "ON_ERROR_STOP=1",
    ]

    def query(sql: str, *, checked: bool = True) -> Any:
        result = subprocess.run(
            psql_cmd,
            input=sql,
            text=True,
            capture_output=True,
            env=env,
            timeout=90,
            cwd=ROOT,
            check=False,
        )
        if checked and result.returncode:
            raise RuntimeError(result.stderr)
        return result.stdout.strip() if checked else result

    pg_started = False
    try:
        subprocess.run(
            [
                str(pg_bin / "initdb"),
                "-D",
                str(data_dir),
                "--auth-local=trust",
                "--auth-host=reject",
                "--encoding=UTF8",
                "--locale=C",
                "--no-instructions",
                "--username=preview_owner",
            ],
            check=True,
            capture_output=True,
            env=env,
            cwd=ROOT,
        )
        subprocess.run(
            [
                str(pg_bin / "pg_ctl"),
                "-D",
                str(data_dir),
                "-w",
                "-t",
                "15",
                "-l",
                str(owned / "postgres.log"),
                "-o",
                shlex.join(
                    [
                        "-k",
                        str(owned),
                        "-h",
                        "",
                        "-p",
                        pg_port,
                        "-c",
                        "track_commit_timestamp=on",
                    ]
                ),
                "start",
            ],
            check=True,
            capture_output=True,
            env=env,
            cwd=ROOT,
        )
        pg_started = True

        migrations = sorted((ROOT / "db/migrations").glob("[0-9][0-9][0-9][0-9]_*.sql"))
        run_db_qualification(query, migrations)

        reference, market, security, manifest = baseline_fixture(ROOT)
        query(reference)
        security = load_market(query, market, security, manifest)
        if security.strip():
            query(security)
        query(
            f"SELECT security.initialize_operating_policies('{manifest['tenantId']}','{manifest['workspaceId']}');"
        )
        query(
            trading_fixture(
                manifest["catalogId"], swap_defaults=False, bilateral_products=None
            )
        )
        query(catalogue_fixture(manifest, "https://preview.invalid"))
        seed_session_closes(query, manifest, working=(), input_markets=[])

        (owned / ".openetrm-preview").write_text(str(uuid4()))
        (owned / "manifest.json").write_text(json.dumps(manifest))
        (owned / "manifest.json").chmod(0o600)
        shutil.copyfile(
            ROOT / "deploy/process-limits.example.json", owned / "process-limits.json"
        )
        web_dir = owned / "web"
        web_dir.mkdir()
        (web_dir / "index.html").write_text("<!doctype html><title>OpenETRM</title>")

        cred_env: dict[str, str] = {}
        for var, filename in (
            ("OPENETRM_PREVIEW_CREDENTIAL_KEY", "credential.key"),
            ("OPENETRM_PREVIEW_CREDENTIAL_RETRY_KEY", "credential-retry.key"),
        ):
            key_path = owned / filename
            with os.fdopen(
                os.open(key_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb"
            ) as fh:
                fh.write(secrets.token_bytes(32))
            cred_env[var] = str(key_path)

        base_env = {
            **env,
            "OPENETRM_PREVIEW_ROOT": str(owned),
            "OPENETRM_PREVIEW_WEB": str(web_dir),
            "OPENETRM_PREVIEW_RUNTIME": (
                f"Host={owned};Port={pg_port};Database=postgres;Username=preview_runtime;"
                "SSL Mode=Disable;Timeout=5;Command Timeout=30;Maximum Pool Size=8"
            ),
            "OPENETRM_PREVIEW_AUTHENTICATOR": (
                f"Host={owned};Port={pg_port};Database=postgres;Username=preview_authenticator;"
                "SSL Mode=Disable;Timeout=5;Command Timeout=5;Maximum Pool Size=8"
            ),
            **cred_env,
        }

        run_preview_qualification(owned, manifest, query, dotnet, api_dll, base_env)
        run_hosted_qualification(owned, manifest, query, dotnet, api_dll, base_env)
        print("ALL PROGRAMMATIC API V1 QUALIFICATION CHECKS PASSED", flush=True)
    finally:
        if pg_started:
            subprocess.run(
                [
                    str(pg_bin / "pg_ctl"),
                    "-D",
                    str(data_dir),
                    "-w",
                    "-m",
                    "fast",
                    "stop",
                ],
                capture_output=True,
                env=env,
                cwd=ROOT,
                check=False,
            )
        shutil.rmtree(owned, ignore_errors=True)


if __name__ == "__main__":
    main()
