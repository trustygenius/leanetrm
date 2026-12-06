"""D502 curve-owned default price shocks: recorded revisions and the risk catalog's offered sizes, in an owned synthetic preview."""
from collections.abc import Callable
from datetime import datetime, timedelta
from decimal import Decimal
from uuid import uuid4

from check_portfolio_risk import initial_frame
from preview_client import PreviewClient


def run_checks(
    Client: Callable[[], PreviewClient],
    check: Callable[..., None],
    query: Callable[[str], str],
    run_worker: Callable[[], None] | None = None,
) -> None:
    """Qualify authoring, resolution, admission and replay of exact curve policies."""
    def client(profile):
        value = Client(); value.bootstrap(); value.call('profile', {'profile': profile}); return value
    risk, approver, editor, viewer = (client(p) for p in ('risk', 'approver', 'editor', 'viewer'))
    frame = initial_frame(risk.call('workspace'), '2020-12-18')
    at = datetime.fromisoformat(frame['at'].replace('Z', '+00:00'))

    def catalog(knowledge='current', context_id=None):
        context = {'snapshotId': frame['id'], 'convention': 'trading_workspace_v1', 'knowledgeMode': knowledge}
        if context_id:
            context['contextId'] = context_id
        return risk.call('portfolio/risk/catalog', {'context': context, 'bookIds': [], 'portfolioIds': []})

    before = catalog()
    targets = before['scenarioTargets']
    check('every catalog target states its default shock, and the synthetic books hold none yet',
          targets and all(t['shockDefault']['status'] == 'missing' and t['shockDefault']['size'] is None
                          and t['shockDefault']['sources'] for t in targets))
    # A held futures contract whose quote one seeded curve publishes, with that curve's own quote tick.
    target = next(t for t in targets if t['kind'] == 'contract' and t['coordinate'] == 'market_quote'
                  and len(t['shockDefault']['sources']) == 1 and t['shockDefault']['sources'][0]['owner']['kind'] == 'native_curve')
    owner = target['shockDefault']['sources'][0]['owner']
    tick = Decimal(query(f"""SELECT trim_scale(q.trading_tick) FROM market_data.curves c JOIN ref_data.quote_specifications q
        ON(q.catalog_id,q.revision_id,q.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code)
        WHERE(c.catalog_id,c.revision_id,c.code)=('{owner['curve']['revision']['catalogId']}','{owner['curve']['revision']['revisionId']}','{owner['curve']['code']}');"""))

    def setup(who):
        """The defaults editor's own read of the close: its certified context, within the session that records."""
        return who.call('curve-shock-defaults/setup', {'snapshotId': frame['id'], 'owners': [owner]})

    def record(who, command, expected=200):
        opened = setup(who) if expected != 403 else {'context': before['context'], 'asOf': frame['at']}
        return who.call('curve-shock-defaults/record', {'context': opened['context'], 'asOf': opened['asOf'], 'command': command}, expected=expected)

    first = {'requestId': str(uuid4()), 'owner': owner, 'expectedRevision': 0,
             'default': {'basis': 'trading_ticks', 'amount': None, 'ticks': 2}, 'effectiveAt': None, 'reason': 'Synthetic desk default'}
    opened = setup(viewer)
    check('a reader sees the curve has no default yet and cannot record one',
          not opened['canEdit'] and opened['states'][0]['status'] == 'missing' and opened['states'][0]['headRevision'] == 0)
    assert record(viewer, first, expected=403)['code'] == 'curve_shock_default_denied'
    check("ordinary curve editors may revise risk defaults", setup(editor)["canEdit"])
    edited = record(editor, first)
    assert record(approver, first, expected=403)["code"] == "curve_shock_default_denied"
    first = {**first, "requestId": str(uuid4())}
    recorded = record(editor, first)
    check(
        "a seeded curve receives its first default by revision and identical facts are not duplicated",
        edited["changed"]
        and recorded["revision"] == 1
        and not recorded["changed"]
        and recorded["id"] == edited["id"]
        and recorded["effectiveAt"] is None
        and recorded["default"]
        == {"basis": "trading_ticks", "amount": None, "ticks": 2},
    )
    check(
        "a retried revision returns its first outcome and a reused request identity cannot record another command",
        record(editor, first) == recorded
        and record(editor, {**first, "reason": "Another reason"}, expected=409)["code"]
        == "curve_shock_default_request_conflict",
    )

    # The catalog's own retained context was captured before the revision was recorded: the revision is not known there.
    retained = catalog('retained', before['context']['contextId'])
    check('a context whose cutoff precedes a revision does not see it',
          next(t for t in retained['scenarioTargets'] if t['id'] == target['id'])['shockDefault']['status'] == 'missing')
    after = catalog()
    offered = next(t for t in after['scenarioTargets'] if t['id'] == target['id'])['shockDefault']
    check('a later cutoff offers the default as a size in the target price unit, from the curve quote tick',
          offered['status'] == 'configured' and Decimal(offered['size']) == 2 * tick
          and offered['sources'][0]['revision'] == 1 and offered['sources'][0]['default']['ticks'] == 2)
    others = [t for t in after['scenarioTargets'] if owner not in [s['owner'] for s in t['shockDefault']['sources']]]
    check('targets of other curves keep no default', others and all(t['shockDefault']['status'] == 'missing' for t in others))

    # A revision dated after the run's instant applies only from its date.
    later = (at + timedelta(days=1)).isoformat().replace('+00:00', 'Z')
    second = {**first, 'requestId': str(uuid4()), 'expectedRevision': 1, 'effectiveAt': later,
              'default': {'basis': 'absolute', 'amount': '0.25', 'ticks': None}, 'reason': 'Wider from tomorrow'}
    assert (
        record(editor, {**second, "expectedRevision": 0}, expected=409)["code"]
        == "curve_shock_default_stale"
    )
    dated = record(editor, second)
    again = record(editor, {**second, 'requestId': str(uuid4())})
    check('the same default at the same date is the existing revision, not a second one',
          dated['revision'] == 2 and dated['changed'] and again['revision'] == 2 and not again['changed'] and again['id'] == dated['id'])
    # Fact identity includes owner, policy and effective instant, independently of later corrections.
    restated = record(editor, {**second, 'requestId': str(uuid4()), 'expectedRevision': 2,
                                 'default': {'basis': 'trading_ticks', 'amount': None, 'ticks': 2}})
    reverted = record(
        editor, {**second, "requestId": str(uuid4()), "expectedRevision": 3}
    )
    check(
        "a repeated historical fact returns its original revision without reverting the current default",
        (
            restated["revision"],
            restated["changed"],
            reverted["revision"],
            reverted["changed"],
        )
        == (3, True, 2, False)
        and reverted["id"] == dated["id"],
    )
    earlier = (at - timedelta(days=1)).isoformat().replace('+00:00', 'Z')
    backdated = record(
        editor,
        {
            **second,
            "requestId": str(uuid4()),
            "expectedRevision": 3,
            "effectiveAt": earlier,
        },
        expected=422,
    )
    undated = record(editor, {**second, 'requestId': str(uuid4()), 'expectedRevision': 3, 'effectiveAt': None}, expected=422)
    check('a revision cannot take effect before the revision it follows', backdated['code'] == undated['code'] == 'curve_shock_default_time')
    tick_custom = record(editor, {**first, 'requestId': str(uuid4()), 'expectedRevision': 4, 'effectiveAt': later,
                                    'default': {'basis': 'absolute', 'amount': '0.000000000000000001', 'ticks': None}}, expected=422)
    check('an amount without an exact half step is refused', tick_custom['code'] in ('curve_shock_default', 'curve_shock_default_input'))

    current = catalog()
    still = next(t for t in current['scenarioTargets'] if t['id'] == target['id'])['shockDefault']
    check('the run instant selects the revision in force, not the newest one', still['status'] == 'configured'
          and Decimal(still['size']) == 2 * tick and still['sources'][0]['revision'] == 1)
    opened = setup(viewer)
    history = viewer.call('curve-shock-defaults/history', {'context': opened['context'], 'asOf': opened['asOf'], 'owner': owner, 'offset': 0, 'limit': 1})
    rest = viewer.call('curve-shock-defaults/history', {'context': opened['context'], 'asOf': opened['asOf'], 'owner': owner, 'offset': 1, 'limit': 5})
    check(
        "a reader pages the curve history newest first with each reason and knowledge time",
        [r["revision"] for r in history["revisions"]] == [3]
        and history["hasMore"]
        and [r["revision"] for r in rest["revisions"]] == [2, 1]
        and not rest["hasMore"]
        and history["revisions"][0]["reason"] == "Wider from tomorrow"
        and rest["revisions"][0]["knownAt"],
    )

    # D506: one operation records a first default, in trading ticks from each curve's start, for every stated curve that has none,
    # all or none, and states exactly which curves it records, keeps and leaves to an amount.
    missing = []
    for target in catalog()['scenarioTargets']:
        for source in target['shockDefault']['sources']:
            if source['default'] is None and source['owner'] not in missing:
                missing.append(source['owner'])
    ticked = [o for o in missing if o['kind'] != 'custom_curve']
    assert len(ticked) > 1, 'The synthetic books price their targets from more than one curve without a default'
    held_back = ticked[-1]
    stated = [o for o in missing if o != held_back]
    first = {'requestId': str(uuid4()), 'snapshotId': frame['id'], 'owners': stated + [owner], 'ticks': 1,
             'reason': 'Synthetic first defaults', 'record': False}
    assert viewer.call('curve-shock-defaults/record-first', first, expected=403)['code'] == 'curve_shock_default_denied'
    preview = editor.call('curve-shock-defaults/record-first', first)
    check('a preview names each curve it would record and keeps a curve with its own revisions, recording nothing',
          len(preview['wouldRecord']) == len(ticked) - 1 and not preview['recorded']
          and len(preview['customNeedingAmount']) == len(missing) - len(ticked)
          and [k['label'] for k in preview['keptWithRevisions']] == [owner['curve']['code']]
          and all(s['default'] is None for t in catalog()['scenarioTargets'] for s in t['shockDefault']['sources'] if s['owner'] in missing))
    recorded = editor.call('curve-shock-defaults/record-first', {**first, 'record': True})
    check(
        "recording writes every previewed first default; a retry, with its curves in any order or as a review, returns its first outcome",
        [k["label"] for k in recorded["recorded"]]
        == [k["label"] for k in preview["wouldRecord"]]
        and not recorded["wouldRecord"]
        and editor.call("curve-shock-defaults/record-first", {**first, "record": True})
        == recorded
        and editor.call(
            "curve-shock-defaults/record-first",
            {**first, "record": True, "owners": first["owners"][::-1]},
        )
        == recorded
        and editor.call("curve-shock-defaults/record-first", first) == recorded,
    )
    check('a request identity that recorded cannot record or review other ticks, another reason or other curves',
          all(editor.call('curve-shock-defaults/record-first', {**first, **changed}, expected=409)['code'] == 'curve_shock_default_request_conflict'
              for changed in ({'record': True, 'ticks': 2}, {'record': True, 'reason': 'Another reason'}, {'ticks': 2},
                              {'record': True, 'owners': first['owners'] + [held_back]}, {'record': True, 'owners': [held_back]},
                              {'record': True, 'owners': first['owners'][:1]})))
    later = editor.call('curve-shock-defaults/record-first', {**first, 'requestId': str(uuid4()), 'owners': [held_back], 'record': True})
    check('another request records the curve the first one did not state', [k['owner'] for k in later['recorded']] == [held_back])
    after = catalog()
    check('each first default is the curve\'s only revision, and every target its curves publish is sized at a later cutoff',
          all(t['shockDefault']['status'] == 'configured' for t in after['scenarioTargets']
              if all(s['owner']['kind'] != 'custom_curve' for s in t['shockDefault']['sources']))
          and all(s['revision'] == 1 for t in after['scenarioTargets'] for s in t['shockDefault']['sources'] if s['owner'] in ticked))

    selected = next(
        t
        for t in after["scenarioTargets"]
        if t["kind"] == "contract" and t["shockDefault"]["status"] == "configured"
    )
    retained_context = {
        "snapshotId": frame["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "retained",
        "contextId": after["context"]["contextId"],
    }
    configured = {
        "context": retained_context,
        "bookIds": [],
        "portfolioIds": [],
        "detail": "holdings",
        "pricingPolicy": after["pricingPolicy"],
        "convention": after["convention"],
        "numericalPolicy": after["numericalPolicy"],
        "stress": [],
        "bumps": [
            {
                "factor": selected["factor"],
                "size": "",
                "convention": after["bumpConvention"],
            }
        ],
        "priceSettings": {"version": "configured_curve_risk_v1", "overrides": []},
    }
    calculated = risk.call("portfolio/risk", configured)
    receipt = calculated["priceSettings"]["factors"][0]
    check(
        "configured requests resolve native bumps in the backend and retain exact immutable settings receipts",
        receipt["selection"] == "configured"
        and receipt["sources"][0]["id"]
        and receipt["size"] == selected["shockDefault"]["size"]
        and calculated["factors"][0]["bump"] == receipt["size"],
    )
    overridden = {
        **configured,
        "priceSettings": {
            **configured["priceSettings"],
            "overrides": [{**configured["bumps"][0], "size": "0.5"}],
        },
    }
    explicit = risk.call("portfolio/risk", overridden)
    reset = risk.call("portfolio/risk", configured)
    check(
        "an explicit factor override changes only its report and reset restores the configured revision",
        explicit["priceSettings"]["factors"][0]["selection"] == "override"
        and explicit["factors"][0]["bump"] == "0.5"
        and reset["priceSettings"] == calculated["priceSettings"],
    )
    operation = {"requestId": str(uuid4()), "request": configured}
    job = risk.call("portfolio/risk/jobs", operation)
    check(
        "configured queued requests retain typed settings references and idempotent admission",
        job["state"] == "queued"
        and risk.call("portfolio/risk/jobs", operation)["id"] == job["id"]
        and int(
            query(
                f"SELECT count(*) FROM risk.job_curve_risk_settings WHERE job_id='{job['id']}';"
            )
        )
        > 0,
    )
    if run_worker:
        run_worker()
        completed = risk.call("portfolio/risk/jobs/" + job["id"])
        check(
            "a worker replays compiled bumps with the exact admitted settings provenance",
            completed["state"] == "completed"
            and completed["result"]["priceSettings"] == calculated["priceSettings"],
        )

    batch_targets = [
        t
        for t in after["scenarioTargets"]
        if t["kind"] == "contract" and t["shockDefault"]["status"] == "configured"
    ][:17]
    assert len(batch_targets) == 17, (
        "The synthetic catalogue must exercise more than one holdings part"
    )
    whole = {
        **configured,
        "bumps": [
            {"factor": t["factor"], "size": "", "convention": after["bumpConvention"]}
            for t in batch_targets
        ],
    }
    batch_command = {"requestId": str(uuid4()), "request": whole}
    batch = risk.call("portfolio/risk/jobs/batch", batch_command)
    check(
        "a complete configured universe is admitted atomically into two parts with one settings identity",
        len(batch["jobs"]) == 2
        and {j["run"]["part"] for j in batch["jobs"]} == {1, 2}
        and all(
            j["run"]["parts"] == 2 and j["run"]["id"] == batch_command["requestId"]
            for j in batch["jobs"]
        )
        and int(
            query(
                f"SELECT count(DISTINCT frame->>'priceSettingsAdmission') FROM risk.jobs WHERE frame#>>'{{run,id}}'='{batch_command['requestId']}';"
            )
        )
        == 1,
    )
    retried = risk.call("portfolio/risk/jobs/batch", batch_command)
    check(
        "a batch retry returns every admitted job without a second admission",
        [j["id"] for j in retried["jobs"]] == [j["id"] for j in batch["jobs"]]
        and retried["admission"] == batch["admission"],
    )
    assert isinstance(whole["priceSettings"], dict)
    changed = {
        **whole,
        "priceSettings": {
            **whole["priceSettings"],
            "overrides": [{**whole["bumps"][-1], "size": "0.75"}],
        },
    }
    assert (
        risk.call(
            "portfolio/risk/jobs/batch",
            {**batch_command, "request": changed},
            expected=409,
        )["code"]
        == "risk_job_conflict"
    )
    refused_id = str(uuid4())
    bad = {
        **whole,
        "priceSettings": {
            **whole["priceSettings"],
            "overrides": [{**whole["bumps"][-1], "size": "0"}],
        },
    }
    assert (
        risk.call(
            "portfolio/risk/jobs/batch",
            {"requestId": refused_id, "request": bad},
            expected=422,
        )["code"]
        == "risk_settings_override"
    )
    check(
        "an invalid last-part override leaves no admitted batch or partial jobs",
        query(
            f"SELECT count(*) FROM risk.jobs WHERE frame#>>'{{run,id}}'='{refused_id}';"
        )
        == "0"
        and query(
            f"SELECT count(*) FROM risk.configured_batches WHERE request_id='{refused_id}';"
        )
        == "0",
    )
    revised_target = next(
        t
        for t in batch_targets
        if len(t["shockDefault"]["sources"]) == 1
        and all(s["owner"] != owner for s in t["shockDefault"]["sources"])
    )
    revised_owner = revised_target["shockDefault"]["sources"][0]["owner"]
    setup_revision = editor.call(
        "curve-shock-defaults/setup",
        {"snapshotId": frame["id"], "owners": [revised_owner]},
    )
    policy = {
        "basis": "model_price_steps",
        "amount": None,
        "ticks": 3,
        "priceSteps": 4,
        "stability": {"first": "0.02", "second": "0.04"},
    }
    revised_command = {
        "context": setup_revision["context"],
        "asOf": setup_revision["asOf"],
        "command": {
            "requestId": str(uuid4()),
            "owner": revised_owner,
            "expectedRevision": setup_revision["states"][0]["headRevision"],
            "default": policy,
            "effectiveAt": frame["at"],
            "reason": "Synthetic post-admission policy edit",
        },
    }
    revision = editor.call("curve-shock-defaults/record", revised_command)
    assert editor.call("curve-shock-defaults/record", revised_command) == revision
    current_catalog = catalog()
    revised_offer = next(
        t for t in current_catalog["scenarioTargets"] if t["id"] == revised_target["id"]
    )
    check(
        "model-step sizing and relative stability are immutable policy facts, and an older cutoff keeps its earlier policy",
        revision["default"] == policy
        and revised_offer["shockDefault"]["stability"] == policy["stability"]
        and next(
            t
            for t in catalog("retained", after["context"]["contextId"])[
                "scenarioTargets"
            ]
            if t["id"] == revised_target["id"]
        )["shockDefault"]
        == revised_target["shockDefault"],
    )
    selected_axis = {
        "id": "synthetic_price_axis",
        "bump": {
            "factor": revised_offer["factor"],
            "size": "",
            "convention": after["bumpConvention"],
        },
        "deltaTolerance": {"absolute": "0.001", "relative": "0.9"},
        "gammaTolerance": {"absolute": "0.001", "relative": "0.9"},
    }
    joint_request = {
        **configured,
        "context": {
            **retained_context,
            "contextId": current_catalog["context"]["contextId"],
        },
        "bumps": [],
        "joint": {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": None,
            "derivatives": {
                "convention": "exact_central_half_nominal_double_v1",
                "axes": [selected_axis],
                "mixed": [],
            },
        },
    }
    joint = risk.call("portfolio/risk", joint_request)
    effective = joint["joint"]["request"]["derivatives"]["axes"][0]
    check(
        "joint derivatives use the resolved curve relative tolerances and retain calculation-owned absolute tolerances",
        effective["deltaTolerance"] == {"absolute": "0.001", "relative": "0.02"}
        and effective["gammaTolerance"] == {"absolute": "0.001", "relative": "0.04"},
    )
    explicit_joint = risk.call(
        "portfolio/risk",
        {
            **joint_request,
            "priceSettings": {
                **configured["priceSettings"],
                "overrides": [{**selected_axis["bump"], "size": "0.5"}],
            },
        },
    )
    assert (
        explicit_joint["joint"]["request"]["derivatives"]["axes"][0]["deltaTolerance"][
            "relative"
        ]
        == "0.9"
    )
    if run_worker:
        for _ in batch["jobs"]:
            run_worker()
        finished = [risk.call("portfolio/risk/jobs/" + j["id"]) for j in batch["jobs"]]
        check(
            "each multipart worker replays its exact settings subset",
            all(
                j["state"] == "completed" and j["result"]["priceSettings"]["factors"]
                for j in finished
            )
            and sum(len(j["result"]["priceSettings"]["factors"]) for j in finished)
            == 17,
        )

    # Ordinary booked-swap PV supplies the declared discount curve to parallel rho.
    workspace = risk.call("workspace")
    prior = max(
        (
            f
            for f in workspace["frames"]
            if f["id"] in workspace["initialFrameIds"] and f["at"] < frame["at"]
        ),
        key=lambda f: f["at"],
    )
    scope = {
        "context": retained_context,
        "view": {
            "mode": "trades",
            "bookIds": [],
            "portfolioIds": [],
            "groupBy": [],
            "measures": [],
            "pivotConvention": None,
        },
    }
    holdings = risk.call(
        "trading/blotter",
        {
            **scope,
            "context": {
                **scope["context"],
                "snapshotId": prior["id"],
                "knowledgeMode": "current",
                "contextId": None,
            },
        },
    )
    swap = next(
        h
        for h in holdings["holdings"]
        if h["instrumentType"] == "financial_swap"
        and h["definitionRevisionId"] == owner["curve"]["revision"]["revisionId"]
    )
    policies = risk.call("portfolio/pnl/policies")
    endpoint = lambda f: {
        "snapshotId": f["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "at",
    }
    pnl = {
        "opening": endpoint(prior),
        "closing": endpoint(frame),
        "knownAt": after["context"]["knownAt"],
        "bookIds": [swap["bookId"]],
        "portfolioIds": [],
        "tradeIds": [swap["tradeId"]],
        "accountingPolicy": policies["accounting"],
        "attributionPolicy": policies["rateAttribution"],
        "factorPolicy": policies["factors"],
        "factorBump": policies["factorBump"]["offered"],
        "time": {
            "mode": "opening_to_closing_clock_v1",
            "policy": policies["clockPolicy"],
            "clock": None,
        },
        "rates": {
            "policy": policies["ratePolicy"],
            "basisPoints": "1",
            "absoluteTolerance": "0.000001",
            "relativeTolerance": "0.1",
        },
    }
    report = risk.call("portfolio/pnl/run", pnl, timeout=300)["report"]
    rho = [
        c
        for p in report["positions"]
        for c in p["contributions"]
        if c.get("measure") == "signed_currency_per_positive_basis_point"
    ]
    assert report["rateFactors"] and rho, (
        report["rateFactors"],
        [(p["state"], p["contributions"]) for p in report["positions"]],
    )
    check(
        "P&L exposes parallel yield rho from ordinary booked-swap PV with full rate evidence",
        report["rateFactors"]
        and rho
        and all(c["perBasisPoint"] is not None for c in rho)
        and all(
            f["bump"]["basisPoints"] == "1" and f["evidence"]
            for f in report["rateFactors"]
        ),
    )
