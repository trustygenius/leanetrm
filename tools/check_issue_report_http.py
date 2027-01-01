"""Issue reports through authenticated HTTP against a loopback synthetic tracker and local database."""
import json
from pathlib import Path
from uuid import uuid4
from fake_issue_tracker import TOKEN
from preview_client import PreviewClient

TITLE = 'Synthetic totals differ after an amendment'
BODY = 'Steps: open a synthetic trade, amend it, compare the totals.\nExpected: equal totals.'


def run_checks(url, query, tracker, log):
    answers = []

    def client(profile):
        value = PreviewClient(url)
        value.bootstrap()
        value.call('profile', {'profile': profile})
        return value

    def call(who, path, body=None, expected=200):
        answers.append(who.call(path, body, expected=expected))
        return answers[-1]

    admin, viewer = client('admin'), client('viewer')

    def submit(who=viewer, op=None, expected=200, **changes):
        return call(who, 'issue-reports', {'operationId': op or str(uuid4()), 'kind': 'bug', 'title': TITLE, 'body': BODY, **changes}, expected)

    def resolve(report, attempt, resolution, who=viewer, expected=200):
        return call(who, 'issue-reports/resolve', {'id': report['id'], 'expectedAttempt': attempt, 'resolution': resolution}, expected)

    def reconcile(report, who=viewer, expected=200):
        return call(who, 'issue-reports/reconcile', {'id': report['id']}, expected)

    def refused(response, code):
        assert response['code'] == code, response

    def created():
        return len(tracker.issues)

    def settled(report: dict[str, object], issues: int, **fields: object) -> None:
        """Require these fields of a report and this many issues in the tracker; say what was found instead."""
        found = {name: report[name] for name in fields}
        assert (found, created()) == (fields, issues), (
            f"Expected {fields} and {issues} issues; found {report} and {created()} issues. "
            f"The tracker last heard {tracker.requests[-4:]}."
        )

    def later(report):
        # Stands for the two minutes after which the earlier exchange can no longer be completing.
        query(f"UPDATE assistant.issue_reports SET dispatch_admitted_at=dispatch_admitted_at-interval '3 minutes' WHERE id='{report['id']}';")

    def policy(
        expected: int,
        mode: str | None,
        destination: str | None,
        limit: int | None,
        who: PreviewClient = admin,
        status: int = 200,
    ) -> dict[str, object]:
        return call(
            who,
            "settings/issue-reports",
            {
                "operationId": str(uuid4()),
                "expectedVersion": expected,
                "mode": mode,
                "destination": destination,
                "dailyLimit": limit,
            },
            status,
        )

    # Without a saved policy nothing is submitted and the tracker hears nothing.
    assert call(viewer, 'issue-reports') == {'repository': tracker.repository, 'reports': {'mode': None, 'destination': None, 'submissions': []}}
    refused(submit(expected=409), 'issue_reporting_disabled')
    assert tracker.requests == []
    assert call(admin, 'settings/issue-reports') == {'repository': tracker.repository, 'policy': {'current': None, 'history': []}}
    call(viewer, 'settings/issue-reports', expected=403)
    call(viewer, 'settings/issue-reports/reports', expected=403)
    policy(0, 'review_required', 'public_repository', 9, who=viewer, status=403)
    refused(policy(0, 'automatic', None, 9, status=422), 'issue_report_policy_input')
    refused(policy(0, 'review_required', 'elsewhere', 9, status=422), 'issue_report_policy_input')
    refused(policy(0, 'disabled', 'local_database', None, status=422), 'issue_report_policy_input')
    refused(policy(0, None, 'public_repository', 9, status=422), 'issue_report_policy_input')
    assert policy(0, 'review_required', 'public_repository', 9) == {'version': 1, 'mode': 'review_required', 'destination': 'public_repository', 'dailyLimit': 9}
    refused(policy(0, 'disabled', None, None, status=409), 'issue_report_policy_version_conflict')
    # A person whose roles do not include the permission reads and submits nothing.
    bystander = client('admin')
    call(bystander, 'admin/create', {'operationId': str(uuid4()), 'login': 'synthetic_report_bystander', 'name': 'Synthetic bystander', 'kind': 'human', 'roles': ['gas_operator']})
    bystander.call('profile', {'profile': 'synthetic_report_bystander'})
    call(bystander, 'issue-reports', expected=403)
    submit(who=bystander, expected=403)
    assert tracker.requests == []

    # A submission creates exactly one issue with the reviewed text, and every identical retry answers with it.
    operation = str(uuid4())
    first = submit(op=operation)
    settled(
        first,
        1,
        state="submitted",
        attempt=1,
        issueNumber=1,
        issueUrl=f"https://github.com/{tracker.repository}/issues/1",
    )
    issue = tracker.issues[0]
    assert issue['title'] == TITLE and issue['body'].startswith('Kind: bug\n\n' + BODY + '\n\n<!-- report ') and issue['body'].endswith(' -->')
    assert submit(op=operation) == first and created() == 1
    refused(submit(op=operation, title='A different synthetic title', expected=409), 'issue_report_conflict')
    for invalid in (dict(kind='praise'), dict(kind=None), dict(title='x'*121), dict(title=None), dict(title='   '), dict(body=None), dict(body='nul \x00 character')):
        refused(submit(expected=422, **invalid), 'issue_report_input')
    call(viewer, 'issue-reports', {'operationId': str(uuid4()), 'kind': 'bug', 'title': TITLE, 'body': BODY, 'repository': 'elsewhere/tracker'}, expected=400)
    assert created() == 1, 'A refused request reaches no tracker'
    print('PASS issue report submission: off until configured, permission required, one issue with the reviewed text, replay, conflict and bounded input', flush=True)

    # An answer that proves nothing was created settles as failed.
    tracker.behaviour = 'refuse'
    settled(submit(), 1, state="failed", errorCode="tracker_refused", issueNumber=None)

    # An unavailable tracker leaves the outcome uncertain. A retry sends nothing; a lookup that finds nothing says so.
    tracker.behaviour = 'unavailable'
    operation = str(uuid4())
    unknown = submit(op=operation)
    settled(unknown, 1, state="uncertain", errorCode="outcome_unknown")
    sent = len(tracker.requests)
    assert submit(op=operation) == unknown and len(tracker.requests) == sent
    assert reconcile(unknown) == {'report': unknown, 'lookup': 'absent'}
    refused(reconcile(unknown, expected=409), 'issue_report_wait')
    reconcile(unknown, who=admin, expected=404)
    resolve(unknown, 1, 'resend', who=admin, expected=404)
    refused(resolve(unknown, 3, 'resend', expected=409), 'issue_report_fence')
    refused(resolve(unknown, 1, 'guess', expected=422), 'issue_report_input')
    tracker.behaviour = 'create'
    refused(resolve(unknown, 1, 'resend', expected=409), 'issue_report_wait')
    assert created() == 1
    later(unknown)
    resent = resolve(unknown, 1, 'resend')
    settled(resent, 2, state="submitted", attempt=2, issueNumber=2)
    assert resolve(unknown, 1, 'resend') == resent and created() == 2

    # An issue created while its answer was lost is found by its marker, not created again.
    tracker.behaviour = 'lose'
    lost = submit()
    settled(lost, 3, state="uncertain")
    tracker.behaviour = 'create'
    found = reconcile(lost)
    assert found["lookup"] == "found", found
    settled(found["report"], 3, state="submitted", issueNumber=3)
    assert reconcile(lost) == {'report': found['report'], 'lookup': 'not_needed'}
    tracker.behaviour = 'lose'
    again = submit()
    tracker.behaviour = 'create'
    later(again)
    resent = resolve(again, 1, 'resend')
    settled(resent, 4, state="submitted", issueNumber=4)
    tracker.behaviour = 'lose'
    hidden = submit()
    settled(hidden, 5, state="uncertain")
    tracker.behaviour, tracker.token_status = 'create', 401
    later(hidden)
    unproven = resolve(hidden, 1, 'resend')
    settled(unproven, 5, state="uncertain", attempt=2)
    tracker.token_status = 201
    found = reconcile(hidden)
    assert found["lookup"] == "found", found
    settled(found["report"], 5, state="submitted", issueNumber=5)
    tracker.behaviour = 'unavailable'
    stuck = submit()
    tracker.behaviour = 'create'
    abandoned = resolve(stuck, 1, 'abandon')
    settled(abandoned, 5, state="abandoned")
    assert resolve(stuck, 1, "abandon") == abandoned
    refused(resolve(stuck, 1, 'resend', expected=409), 'issue_report_transition')
    mine = call(viewer, 'issue-reports')['reports']
    assert mine['mode'] == 'review_required' and mine['destination'] == 'public_repository'
    assert [r['state'] for r in mine['submissions']] == ['abandoned', 'submitted', 'submitted', 'submitted', 'submitted', 'failed', 'submitted']
    assert call(admin, 'issue-reports')['reports']['submissions'] == [], "One person's reports are not another's"
    print('PASS uncertain outcomes: no blind second issue, lookup by marker, a resend that waits and never fails unproven, explicit abandon, owner only', flush=True)

    # Local database storage and administrator review/publish flow over HTTP.
    assert policy(1, 'review_required', 'local_database', 10) == {'version': 2, 'mode': 'review_required', 'destination': 'local_database', 'dailyLimit': 10}
    sent = len(tracker.requests)
    local = submit(title='Synthetic local bug report', body='Stored locally until an administrator reviews and publishes it.')
    assert local['state'] == 'stored_locally' and local['destination'] == 'local_database' and local['repository'] is None and local['decisions'] == []
    assert len(tracker.requests) == sent and created() == 5, 'A local database report sends nothing to the external tracker'
    workspace_page = call(admin, 'settings/issue-reports/reports?limit=50&offset=0')['reports']
    assert workspace_page['storedLocallyCount'] == 1 and workspace_page['totalCount'] == 8
    found_local = next(r for r in workspace_page['reports'] if r['id'] == local['id'])
    assert found_local['body'] == 'Stored locally until an administrator reviews and publishes it.' and found_local['adminDecisions'] == ['publish']
    call(viewer, 'settings/issue-reports/publish', {'id': local['id'], 'expectedAttempt': 0}, expected=403)
    published = call(admin, 'settings/issue-reports/publish', {'id': local['id'], 'expectedAttempt': 0})
    settled(published, 6, state="submitted", issueNumber=6)
    assert published["publishedByName"]
    assert tracker.issues[-1]['title'] == 'Synthetic local bug report'
    assert tracker.issues[-1]['body'].startswith('Kind: bug\n\nStored locally until an administrator reviews and publishes it.\n\n<!-- report ')
    assert found_local['actorName'] not in tracker.issues[-1]['body']
    # Unconfirmed admin publish is reconciled through the workspace admin reconcile route.
    local_lost = submit(title='Synthetic local lost publish', body='Answer lost while publishing from workspace queue.')
    assert local_lost['state'] == 'stored_locally'
    tracker.behaviour = 'lose'
    uncertain_pub = call(admin, 'settings/issue-reports/publish', {'id': local_lost['id'], 'expectedAttempt': 0})
    settled(
        uncertain_pub,
        7,
        state="uncertain",
        adminDecisions=["look", "resend", "abandon"],
    )
    tracker.behaviour = 'create'
    reconciled_pub = call(admin, 'settings/issue-reports/reconcile', {'id': local_lost['id']})
    assert reconciled_pub["lookup"] == "found", reconciled_pub
    settled(reconciled_pub["report"], 7, state="submitted", issueNumber=7)
    print('PASS local database HTTP flow and administrator reviewed publication without leaking local provenance', flush=True)

    # The daily bound and a disabled policy stop new requests before the tracker hears of them.
    assert policy(2, 'review_required', 'public_repository', 9) == {'version': 3, 'mode': 'review_required', 'destination': 'public_repository', 'dailyLimit': 9}
    sent = len(tracker.requests)
    refused(submit(expected=429), 'issue_report_limit')
    policy(3, 'disabled', None, None)
    refused(submit(expected=409), 'issue_reporting_disabled')
    assert len(tracker.requests) == sent and created() == 7
    assert call(viewer, 'issue-reports')['reports']['mode'] == 'disabled'
    # The installation token reaches neither an answer nor the application log.
    assert TOKEN not in json.dumps(answers) and TOKEN not in Path(log).read_text()
    print('PASS issue report bounds: daily limit, disabled policy and no credential in any answer or the application log', flush=True)
