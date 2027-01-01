"""The loopback fakes the API calls say when an answer ends its connection, so the API sends nothing more on it."""

import json
import sys
import unittest
from http.client import HTTPConnection
from pathlib import Path
from urllib.parse import urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from fake_issue_tracker import TOKEN, FakeIssueTracker
from fake_model_provider import FakeProvider, status

REPOSITORY = "synthetic-owner/synthetic-tracker"


def ending(url: str, method: str, path: str) -> tuple[int, str | None]:
    """Send one request and return its status and what the answer says of its connection."""
    connection = HTTPConnection(urlsplit(url).netloc, timeout=10)
    try:
        body = json.dumps({"title": "Synthetic", "body": "Synthetic"})
        connection.request(method, path, body, {"Authorization": "Bearer " + TOKEN})
        answer = connection.getresponse()
        answer.read()
        return answer.status, answer.getheader("Connection")
    finally:
        connection.close()


class ConnectionEndTests(unittest.TestCase):
    """An answer with a length leaves its reader free to send the next request on the connection that is closing."""

    def test_every_tracker_answer_says_it_ends_its_connection(self) -> None:
        tracker = FakeIssueTracker(REPOSITORY)
        self.addCleanup(tracker.close)
        issues = f"/repos/{REPOSITORY}/issues"
        listing = issues + "?per_page=20&page=1&direction=desc"
        for behaviour, method, path, code in (
            ("create", "POST", "/app/installations/42/access_tokens", 201),
            ("create", "POST", issues, 201),
            ("create", "GET", listing, 200),
            ("refuse", "POST", issues, 422),
            ("unavailable", "POST", issues, 503),
            ("create", "GET", "/elsewhere", 404),
        ):
            with self.subTest(method=method, path=path, code=code):
                tracker.behaviour = behaviour
                self.assertEqual(ending(tracker.url, method, path), (code, "close"))

    def test_a_provider_answer_with_a_length_says_it_ends_its_connection(self) -> None:
        provider = FakeProvider()
        self.addCleanup(provider.close)
        provider.respond(status(429, {"type": "error"}))
        for code in (429, 500):
            with self.subTest(code=code):
                self.assertEqual(
                    ending(provider.url, "POST", "/v1/messages"), (code, "close")
                )


if __name__ == "__main__":
    unittest.main()
