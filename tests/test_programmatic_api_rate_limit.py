"""Behavior checks for the hosted failed-bearer qualification burst."""

from __future__ import annotations

import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from check_programmatic_api import ApiClient, assert_failed_bearer_rate_limit


class ScriptedApiClient(ApiClient):
    def __init__(self, responses: list[tuple[int, str]]) -> None:
        """Supply deterministic HTTP replies without opening a network connection."""
        super().__init__("https://synthetic.invalid", "oet_" + "0" * 64)
        self.responses = iter(responses)
        self.last_status: int | None = None
        self.requests = 0

    def call(
        self,
        path: str,
        body: object | None = None,
        *,
        method: str | None = None,
        headers: dict[str, str] | None = None,
        expected: int | tuple[int, ...] = 200,
        timeout: int = 30,
    ) -> tuple[dict[str, str], dict[str, str]]:
        self.requests += 1
        status, code = next(self.responses, (401, "api_token_invalid"))
        self.last_status = status
        allowed = (expected,) if isinstance(expected, int) else expected
        if status not in allowed:
            raise AssertionError(f"Unexpected HTTP {status}; allowed {allowed}")
        return {"code": code}, {}


class HostedRateLimitQualificationTests(unittest.TestCase):
    def test_earlier_failure_still_counts(self) -> None:
        client = ScriptedApiClient(
            [(401, "api_token_invalid")] * 5 + [(429, "rate_limited")]
        )
        with patch("check_programmatic_api.time.monotonic", return_value=0.0):
            assert_failed_bearer_rate_limit(client, 6)
        self.assertEqual(client.requests, 6)

    def test_earlier_failure_has_decayed_after_minute_rollover(self) -> None:
        client = ScriptedApiClient(
            [(401, "api_token_invalid")] * 6 + [(429, "rate_limited")]
        )
        with patch("check_programmatic_api.time.monotonic", return_value=0.0):
            assert_failed_bearer_rate_limit(client, 6)
        self.assertEqual(client.requests, 7)

    def test_burst_itself_crosses_the_minute_boundary(self) -> None:
        client = ScriptedApiClient(
            [(401, "api_token_invalid")] * 7 + [(429, "rate_limited")]
        )
        with patch("check_programmatic_api.time.monotonic", return_value=0.0):
            assert_failed_bearer_rate_limit(client, 6)
        self.assertEqual(client.requests, 8)

    def test_disabled_limiter_is_refused_with_bounded_requests(self) -> None:
        client = ScriptedApiClient([])
        with (
            patch("check_programmatic_api.time.monotonic", return_value=0.0),
            self.assertRaises(AssertionError),
        ):
            assert_failed_bearer_rate_limit(client, 6)
        self.assertLessEqual(client.requests, 8)

    def test_bad_bearer_must_never_authenticate(self) -> None:
        client = ScriptedApiClient([(200, "synthetic_unexpected_acceptance")])
        with self.assertRaises(AssertionError):
            assert_failed_bearer_rate_limit(client, 6)

    def test_slow_burst_cannot_qualify_the_limiter(self) -> None:
        client = ScriptedApiClient([(429, "rate_limited")])
        with (
            patch("check_programmatic_api.time.monotonic", side_effect=[0.0, 6.0]),
            self.assertRaisesRegex(AssertionError, "qualification budget"),
        ):
            assert_failed_bearer_rate_limit(client, 6)

    def test_unexpected_authentication_error_is_refused(self) -> None:
        client = ScriptedApiClient([(401, "synthetic_wrong_error")])
        with self.assertRaises(AssertionError):
            assert_failed_bearer_rate_limit(client, 6)

    def test_429_requires_the_rate_limited_error(self) -> None:
        client = ScriptedApiClient(
            [(401, "api_token_invalid")] * 5 + [(429, "synthetic_wrong_code")]
        )
        with self.assertRaises(AssertionError):
            assert_failed_bearer_rate_limit(client, 6)


if __name__ == "__main__":
    unittest.main()
