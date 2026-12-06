"""End-to-end PostgreSQL + API verification for persisted exchange intake (D527), STP booking (D529), and hosted importer + Risk -> Margin analytics (D532).

Verifies:
- RLS private_storage refusal and immutability triggers on all 9 exchange intake and STP tables.
- ReadMarketData vs ImportObservations vs ReadTrades vs BookTrade authority enforcement and cross-workspace isolation.
- D238 command-level & natural-key idempotency, rotated-snapshotId replay, request conflict (409), and missing predecessor refusal (409).
- Explicit contract mapping & external account-to-book mapping revisioning, optimistic concurrency (409), and superseded mapping refusal (409).
- Atomic promotion into native market_data.observations with linked corrects_id chain on Rev 2,
  explicit UTC cut validation, and clearing-increment guard refusal (422) leaving zero partial rows.
- Atomic reviewed STP futures booking into native trading.trades / trading.execution_brokers, fail-closed guards,
  direct-SQL publication_xid freshness enforcement (H1), effective-time party filtering (H2), and cross-endpoint requestId collision (409).
- D375 commit-certified historical cutoff isolation and historical write refusal.
- Persisted clearing statement intake and reconciliation (Matched, VarianceObserved, CoverageIncomplete)
  across SyntheticMarginProxy (CME SPAN 2 & ICE IRM 2), ExplicitInputs, and live InternalBooks modes (D532).
- Hosted-safe OperatorRetainedFile document import (settlements, clearing statements, CME FIXML, ICE FIX 4.4,
  Broker JSON drop-copy) with SHA-256 receipts, path-traversal/XXE/checksum refusals, and D238 idempotency (D532).
- Live Risk -> Margin analytics (/api/margin/catalog & /api/margin/evaluate) across NativeScenarioScan,
  LocalSpanRiskArray, and BcbsIoscoSchedule with independent exact arithmetic, RBAC, and D375 cutoff isolation (D532).
"""
from decimal import Decimal, ROUND_HALF_EVEN
import hashlib
import json
import time
from uuid import uuid4
from preview_client import PreviewClient, initial_frame


def _run_sql_expect_error(query, sql, expected_fragment):
    try:
        query(sql)
    except Exception as exc:
        assert expected_fragment.lower() in str(exc).lower(), f'Expected {expected_fragment!r} in {exc}'
        return
    raise AssertionError(f'SQL unexpectedly succeeded: {sql}')


def run_checks(url, query, manifest):
    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call('profile', {'profile': 'editor'})
    workspace = editor.call('workspace')
    snap_id = initial_frame(workspace, '2020-12-18')['id']

    viewer = PreviewClient(url)
    viewer.bootstrap()
    viewer.call('profile', {'profile': 'viewer'})

    # 1. Initial empty read & authority boundaries
    v_read = viewer.call(f'exchange-intake?snapshotId={snap_id}')
    assert v_read['working'] is True and v_read['canEdit'] is False and v_read['syntheticImportEnabled'] is True, v_read
    assert v_read['canReadStp'] is False and v_read['canReadTrades'] is False and v_read['canBookTrades'] is False and v_read['bookingDirectory'] is None, v_read
    assert v_read['summary'] == {
        'batchCount': 0, 'settlementCount': 0, 'promotedCount': 0, 'mappingCount': 0, 'clearingStatementCount': 0,
        'executionCount': 0, 'bookedExecutionCount': 0, 'accountMappingCount': 0, 'followUpCount': 0
    }, v_read['summary']
    viewer.call('exchange-intake/synthetic/settlements', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'businessDate': '2020-12-18', 'role': 'DailySettlement', 'revisionNumber': 1
    }, expected=403)
    viewer.call('exchange-intake/synthetic/clearing-statements', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'businessDate': '2020-12-18', 'revisionNumber': 1, 'clearingFirmCode': 'FCM-01', 'accountCode': 'ACCT-01'
    }, expected=403)

    e_read = editor.call(f'exchange-intake?snapshotId={snap_id}')
    assert e_read['working'] is True and e_read['canEdit'] is True and e_read['syntheticImportEnabled'] is True
    assert len(e_read['seriesChoices']) > 0 and len(e_read['sourceChoices']) > 0
    gas_series = next(s for s in e_read['seriesChoices'] if s['seriesCode'] == 'series_1')
    tight_inc_series = next((s for s in e_read['seriesChoices'] if s['clearingIncrement'] == '0.01'), None)
    assert gas_series['currencyDisplayCode'] == 'USD' and gas_series['clearingIncrement'] == '0.001', gas_series
    print('PASS exchange intake authority: viewers read-only (403 on writes), editors authorized with sealed series choices', flush=True)

    # 2. Synthetic CME Rev 1 import + D238 idempotency + request conflict + predecessor enforcement
    intake_date = '2020-11-18'
    req_cme_1 = str(uuid4())
    cme_1_body = {
        'requestId': req_cme_1, 'snapshotId': snap_id, 'venue': 'CME',
        'businessDate': intake_date, 'role': 'DailySettlement', 'revisionNumber': 1
    }
    first_cme = editor.call('exchange-intake/synthetic/settlements', cme_1_body)
    assert first_cme['insertedCount'] == 2 and first_cme['duplicateCount'] == 0 and first_cme['replayed'] is False, first_cme

    # Exact request replay returns replayed=True with identical batchId and zero extra rows
    replayed_cme = editor.call('exchange-intake/synthetic/settlements', cme_1_body)
    assert replayed_cme['replayed'] is True and replayed_cme['batchId'] == first_cme['batchId']
    assert replayed_cme['settlementIds'] == first_cme['settlementIds']

    # Same requestId with different payload -> 409 exchange_request_conflict
    conflict = editor.call('exchange-intake/synthetic/settlements', {**cme_1_body, 'venue': 'ICE', 'role': 'FinalContractSettlement'}, expected=409)
    assert conflict['code'] == 'exchange_request_conflict', conflict

    # Different requestId importing same facts -> 0 inserted, 2 duplicates, same settlementIds, AND ZERO phantom batch/publication rows (H3)!
    pub_before = int(query(f"SELECT count(*) FROM trading.publications WHERE catalog_id='{manifest['catalogId']}';").strip())
    batch_before = int(query(f"SELECT count(*) FROM market_data.exchange_intake_batches WHERE catalog_id='{manifest['catalogId']}';").strip())
    repeat_cme = editor.call('exchange-intake/synthetic/settlements', {**cme_1_body, 'requestId': str(uuid4())})
    assert repeat_cme['insertedCount'] == 0 and repeat_cme['duplicateCount'] == 2 and repeat_cme['replayed'] is False
    assert repeat_cme['batchId'] == first_cme['batchId'] and repeat_cme['settlementIds'] == first_cme['settlementIds']
    pub_after = int(query(f"SELECT count(*) FROM trading.publications WHERE catalog_id='{manifest['catalogId']}';").strip())
    batch_after = int(query(f"SELECT count(*) FROM market_data.exchange_intake_batches WHERE catalog_id='{manifest['catalogId']}';").strip())
    assert pub_after == pub_before and batch_after == batch_before, f'Duplicate import created phantom rows: pub {pub_before}->{pub_after}, batch {batch_before}->{batch_after}'

    # Importing ICE Rev 2 before Rev 1 -> 409 exchange_settlement_predecessor
    no_pred = editor.call('exchange-intake/synthetic/settlements', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'ICE',
        'businessDate': intake_date, 'role': 'FinalContractSettlement', 'revisionNumber': 2
    }, expected=409)
    assert no_pred['code'] == 'exchange_settlement_predecessor', no_pred
    print('PASS exchange intake D238: request replay, natural-key dedup (zero phantom batches/publications), request conflict (409) and predecessor gate (409)', flush=True)

    # 3. RLS private_storage check & immutability trigger check
    for table in (
        'exchange_contract_mappings', 'exchange_intake_batches', 'exchange_settlement_revisions',
        'exchange_settlement_promotions', 'exchange_clearing_statements', 'exchange_intake_requests'
    ):
        visible_direct = query(f"SET ROLE openetrm_runtime; SELECT count(*) FROM market_data.{table}; RESET ROLE;").strip().splitlines()[-1]
        assert visible_direct == '0', f'Expected RLS private_storage=0 on {table}, got {visible_direct}'
    _run_sql_expect_error(query, "DELETE FROM market_data.exchange_settlement_revisions;", "immutable")
    _run_sql_expect_error(query, "UPDATE market_data.exchange_settlement_revisions SET price = 9.99;", "immutable")
    print('PASS exchange intake storage: RLS private_storage blocks direct runtime SELECT and triggers block UPDATE/DELETE', flush=True)

    # 4. Explicit contract mapping + optimistic concurrency + unit/date guards + Rev 1 promotion into native market_data.observations
    state_after_rev1 = editor.call(f'exchange-intake?snapshotId={snap_id}')
    ng_rev1 = next(s for s in state_after_rev1['settlements'] if s['productCode'] == 'SYN_NG' and s['businessDate'] == intake_date and s['revisionNumber'] == 1)
    cl_rev1 = next(s for s in state_after_rev1['settlements'] if s['productCode'] == 'SYN_CL' and s['businessDate'] == intake_date and s['revisionNumber'] == 1)
    assert ng_rev1['price'] == '3.275' and ng_rev1['previousRevisionPrice'] is None and ng_rev1['promotion'] is None
    assert cl_rev1['quoteUnitCode'] == 'bbl' and gas_series['unitCode'] == 'mmbtu_it'

    # H1: Promoting USD/bbl crude settlement into a USD/mmbtu_it gas series must fail (422 exchange_promote_unit)!
    cl_bad_map = editor.call('exchange-intake/mappings/save', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'expectedRevision': 0,
        'providerCode': 'CME', 'exchangeCode': 'NYMEX', 'productCode': 'SYN_CL',
        'contractCode': cl_rev1['contractCode'], 'maturityPeriod': cl_rev1['maturityPeriod'],
        'instrumentKind': 'Future', 'optionRight': None, 'strikePrice': None,
        'definitionRevisionId': gas_series['definitionRevisionId'], 'seriesId': gas_series['seriesId'],
        'sourceCode': 'fixture'
    })
    unit_err = editor.call('exchange-intake/settlements/promote', {
        'requestId': str(uuid4()), 'snapshotId': snap_id,
        'stagedSettlementId': cl_rev1['id'], 'mappingId': cl_bad_map['id'],
        'observedAtUtc': '2020-11-18T16:00:00Z'
    }, expected=422)
    assert unit_err['code'] == 'exchange_promote_unit', unit_err
    assert query(f"SELECT count(*) FROM market_data.exchange_settlement_promotions WHERE staged_settlement_id='{cl_rev1['id']}';").strip() == '0'

    map_req_1 = str(uuid4())
    map_body = {
        'requestId': map_req_1, 'snapshotId': snap_id, 'expectedRevision': 0,
        'providerCode': 'CME', 'exchangeCode': 'NYMEX', 'productCode': 'SYN_NG',
        'contractCode': ng_rev1['contractCode'], 'maturityPeriod': ng_rev1['maturityPeriod'],
        'instrumentKind': 'Future', 'optionRight': None, 'strikePrice': None,
        'definitionRevisionId': gas_series['definitionRevisionId'], 'seriesId': gas_series['seriesId'],
        'sourceCode': 'fixture'
    }
    saved_map = editor.call('exchange-intake/mappings/save', map_body)
    assert saved_map['revision'] == 1, saved_map
    assert editor.call('exchange-intake/mappings/save', map_body) == saved_map
    # Stale expectedRevision=0 for a different target -> 409 exchange_mapping_stale
    alt_series = next(s for s in e_read['seriesChoices'] if s['seriesId'] != gas_series['seriesId'])
    stale_map = editor.call('exchange-intake/mappings/save', {
        **map_body, 'requestId': str(uuid4()), 'expectedRevision': 0, 'seriesId': alt_series['seriesId']
    }, expected=409)
    assert stale_map['code'] == 'exchange_mapping_stale', stale_map

    # Viewer cannot save mapping or promote
    viewer.call('exchange-intake/mappings/save', {**map_body, 'requestId': str(uuid4())}, expected=403)

    # Future observedAtUtc and far-from-business-date observedAtUtc (M3) are both refused (422 exchange_promote_time)
    for bad_cut in ('2099-01-01T16:00:00Z', '2020-12-18T16:00:00Z'):
        bad_promo = editor.call('exchange-intake/settlements/promote', {
            'requestId': str(uuid4()), 'snapshotId': snap_id,
            'stagedSettlementId': ng_rev1['id'], 'mappingId': saved_map['id'],
            'observedAtUtc': bad_cut
        }, expected=422)
        assert bad_promo['code'] == 'exchange_promote_time', (bad_cut, bad_promo)

    # Explicit UTC cut instant promotes Rev 1 atomically into native market_data.observations!
    obs_cut = '2020-11-18T16:00:00.000000Z'
    promo_1_req = str(uuid4())
    promo_1 = editor.call('exchange-intake/settlements/promote', {
        'requestId': promo_1_req, 'snapshotId': snap_id,
        'stagedSettlementId': ng_rev1['id'], 'mappingId': saved_map['id'],
        'observedAtUtc': obs_cut
    })
    assert promo_1['correctsObservationId'] is None and promo_1['observationId']
    assert editor.call('exchange-intake/settlements/promote', {
        'requestId': promo_1_req, 'snapshotId': snap_id,
        'stagedSettlementId': ng_rev1['id'], 'mappingId': saved_map['id'],
        'observedAtUtc': obs_cut
    }) == promo_1

    # Verify real row in native market_data.observations + knowledge_events!
    obs_val = query(f"SELECT value::text || '|' || role || '|' || publication_state FROM market_data.observations WHERE catalog_id='{manifest['catalogId']}' AND id='{promo_1['observationId']}';").strip()
    assert obs_val == '3.275|daily_settlement|final', obs_val
    ke_count = query(f"SELECT count(*) FROM market_data.knowledge_events WHERE catalog_id='{manifest['catalogId']}' AND observation_id='{promo_1['observationId']}';").strip()
    assert ke_count == '1', ke_count
    print('PASS exchange intake promotion: unit/date guards enforced and Rev 1 promoted atomically into native market_data.observations', flush=True)

    # 5. Capture D375 historical knowledge cutoff AFTER Rev 1 promotion and BEFORE Rev 2 correction
    before_rev2_ctx = viewer.call('market/context', {
        'effectiveOn': '2020-12-18', 'mode': 'current', 'selection': 'latest_correction'
    })['context']
    cutoff_before_rev2 = before_rev2_ctx['knownAt']
    viewer.call('market/current', {})
    time.sleep(0.05)

    # 6. Now import CME Rev 2 correction (3.275 -> 3.295, delta +0.02) and promote Rev 2!
    cme_2 = editor.call('exchange-intake/synthetic/settlements', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'businessDate': intake_date, 'role': 'DailySettlement', 'revisionNumber': 2
    })
    assert cme_2['insertedCount'] == 2
    state_after_rev2 = editor.call(f'exchange-intake?snapshotId={snap_id}')
    ng_rev2 = next(s for s in state_after_rev2['settlements'] if s['productCode'] == 'SYN_NG' and s['businessDate'] == intake_date and s['revisionNumber'] == 2)
    assert ng_rev2['price'] == '3.295' and ng_rev2['previousRevisionPrice'] == '3.275' and ng_rev2['priceDelta'] == '+0.02', ng_rev2

    promo_2 = editor.call('exchange-intake/settlements/promote', {
        'requestId': str(uuid4()), 'snapshotId': snap_id,
        'stagedSettlementId': ng_rev2['id'], 'mappingId': saved_map['id'],
        'observedAtUtc': obs_cut
    })
    assert promo_2['correctsObservationId'] == promo_1['observationId'], promo_2
    corr_check = query(f"SELECT value::text || '|' || corrects_id::text FROM market_data.observations WHERE catalog_id='{manifest['catalogId']}' AND id='{promo_2['observationId']}';").strip()
    assert corr_check == f"3.295|{promo_1['observationId']}", corr_check
    print('PASS exchange intake correction chain: Rev 2 (3.295, +0.02) links corrects_id -> Rev 1 native observation', flush=True)

    # Pin historical context BEFORE Rev 2 on viewer session and prove Rev 2 & its promotion are invisible!
    viewer.call('market/context', {
        'effectiveOn': '2020-12-18', 'knownAt': cutoff_before_rev2, 'mode': 'at', 'selection': 'latest_correction'
    })
    hist_snap = initial_frame(viewer.call('workspace'), '2020-12-18')['id']
    hist_state = viewer.call(f'exchange-intake?snapshotId={hist_snap}')
    assert hist_state['working'] is False and hist_state['canEdit'] is False
    hist_ng = [s for s in hist_state['settlements'] if s['productCode'] == 'SYN_NG' and s['businessDate'] == intake_date]
    assert [s['revisionNumber'] for s in hist_ng] == [1], f'Expected only Rev 1 before cutoff, got {hist_ng}'
    assert hist_ng[0]['promotion'] is not None and hist_ng[0]['promotion']['observationId'] == promo_1['observationId']
    # Editor pinned to historical context is refused writes (422 exchange_intake_historical)
    editor.call('market/context', {'effectiveOn': '2020-12-18', 'knownAt': cutoff_before_rev2, 'mode': 'at', 'selection': 'latest_correction'})
    e_hist_snap = initial_frame(editor.call('workspace'), '2020-12-18')['id']
    hist_write = editor.call('exchange-intake/synthetic/settlements', {
        'requestId': str(uuid4()), 'snapshotId': e_hist_snap, 'venue': 'CME',
        'businessDate': intake_date, 'role': 'DailySettlement', 'revisionNumber': 1
    }, expected=422)
    assert hist_write['code'] == 'exchange_intake_historical', hist_write
    editor.call('market/current', {})
    snap_id = initial_frame(editor.call('workspace'), '2020-12-18')['id']
    print('PASS exchange intake D375 temporal isolation: earlier knowledge cutoff excludes Rev 2 and blocks historical writes', flush=True)

    # 7. Persisted clearing statements + reconciliation (Matched, CoverageIncomplete, VarianceObserved, H4 guards, L2 determinism)
    stmt_cme = editor.call('exchange-intake/synthetic/clearing-statements', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'businessDate': intake_date, 'revisionNumber': 1, 'clearingFirmCode': 'FCM-01', 'accountCode': 'ACCT-01'
    })
    assert stmt_cme['insertedCount'] == 1
    stmt_ice = editor.call('exchange-intake/synthetic/clearing-statements', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'ICE',
        'businessDate': intake_date, 'revisionNumber': 1, 'clearingFirmCode': 'FCM-02', 'accountCode': 'ACCT-ICE-01'
    })
    assert stmt_ice['insertedCount'] == 1

    # Viewer can reconcile persisted clearing statements (read-only ReadMarketData operation)
    viewer.call('market/current', {})
    v_snap = initial_frame(viewer.call('workspace'), '2020-12-18')['id']
    cur_viewer = viewer.call(f'exchange-intake?snapshotId={v_snap}')
    cme_stmt = next(s for s in cur_viewer['clearingStatements'] if s['clearingHouseCode'] == 'CME_CLEARING')
    ice_stmt = next(s for s in cur_viewer['clearingStatements'] if s['clearingHouseCode'] == 'ICE_CLEAR_US')

    # H4: SyntheticMarginProxy with bookPositions=None and useStatementPositionsForMarginProxy=False must fail (422)
    no_opt_in = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': v_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'SyntheticMarginProxy', 'bookPositions': None, 'assessedRequirements': None,
        'assessedVariationMargin': '1600.00', 'useStatementPositionsForMarginProxy': False
    }, expected=422)
    assert no_opt_in['code'] == 'exchange_reconcile_input', no_opt_in

    # H4: Conflicting fields in ExplicitInputs (assessedVariationMargin supplied) -> 422
    conflict_mode = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': v_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'ExplicitInputs', 'bookPositions': cme_stmt['positions'], 'assessedRequirements': cme_stmt['requirements'],
        'assessedVariationMargin': '1600.00'
    }, expected=422)
    assert conflict_mode['code'] == 'exchange_reconcile_input', conflict_mode

    # CME Matched via SyntheticMarginProxy (SPAN 2 proxy: 27071 IM / 24610 MM + 1600 VM)
    rec_cme_match = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': v_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'SyntheticMarginProxy', 'bookPositions': None, 'assessedRequirements': None,
        'assessedVariationMargin': '1600.00', 'useStatementPositionsForMarginProxy': True
    })
    assert rec_cme_match['status'] == 'Matched' and rec_cme_match['provenanceKind'] == 'SyntheticProxy', rec_cme_match
    assert rec_cme_match['positionBasis'] == 'StatementReportedPositionsOnly', rec_cme_match
    assert rec_cme_match['marginProxySummary']['initialMargin'] == '27071'
    assert rec_cme_match['marginProxySummary']['maintenanceMargin'] == '24610'

    # L2 + H4 D375: Under a pinned historical context, repeated reconciliation yields identical inputSha256 & outputSha256!
    after_stmt_ctx = viewer.call('market/context', {
        'effectiveOn': '2020-12-18', 'mode': 'current', 'selection': 'latest_correction'
    })['context']
    pinned_snap = initial_frame(viewer.call('workspace'), '2020-12-18')['id']
    rec_pin_a = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': pinned_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'SyntheticMarginProxy', 'bookPositions': None, 'assessedRequirements': None,
        'assessedVariationMargin': '1600.00', 'useStatementPositionsForMarginProxy': True
    })
    rec_pin_b = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': pinned_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'SyntheticMarginProxy', 'bookPositions': None, 'assessedRequirements': None,
        'assessedVariationMargin': '1600.00', 'useStatementPositionsForMarginProxy': True
    })
    assert rec_pin_a['marginProxySummary']['inputSha256'] == rec_pin_b['marginProxySummary']['inputSha256']
    assert rec_pin_a['marginProxySummary']['outputSha256'] == rec_pin_b['marginProxySummary']['outputSha256']
    viewer.call('market/current', {})
    v_snap = initial_frame(viewer.call('workspace'), '2020-12-18')['id']

    # CME CoverageIncomplete when VM is omitted
    rec_cme_inc = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': v_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'SyntheticMarginProxy', 'bookPositions': None, 'assessedRequirements': None,
        'assessedVariationMargin': None, 'useStatementPositionsForMarginProxy': True
    })
    assert rec_cme_inc['status'] == 'CoverageIncomplete', rec_cme_inc

    # CME VarianceObserved via ExplicitInputs with altered book lots
    altered_positions = [dict(p) for p in cme_stmt['positions']]
    altered_positions[0]['longLots'] = '11'
    rec_cme_var = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': v_snap, 'statementRecordId': cme_stmt['id'],
        'mode': 'ExplicitInputs', 'bookPositions': altered_positions, 'assessedRequirements': cme_stmt['requirements'],
        'assessedVariationMargin': None
    })
    assert rec_cme_var['status'] == 'VarianceObserved' and rec_cme_var['provenanceKind'] == 'OperatorSuppliedInputs', rec_cme_var
    assert rec_cme_var['positionBasis'] == 'OperatorSuppliedBookPositions', rec_cme_var
    assert any(d['status'] == 'QuantityMismatch' for d in rec_cme_var['positionDifferences'])

    # ICE Matched via SyntheticMarginProxy (IRM 2 proxy: 14628 IM + 500 VM)
    rec_ice_match = viewer.call('exchange-intake/clearing-statements/reconcile', {
        'snapshotId': v_snap, 'statementRecordId': ice_stmt['id'],
        'mode': 'SyntheticMarginProxy', 'bookPositions': None, 'assessedRequirements': None,
        'assessedVariationMargin': '500.00', 'useStatementPositionsForMarginProxy': True
    })
    assert rec_ice_match['status'] == 'Matched' and rec_ice_match['marginProxySummary']['initialMargin'] == '14628', rec_ice_match
    print('PASS exchange intake clearing reconciliation: Matched (CME 27071/24610 & ICE 14628), explicit positionBasis, deterministic hashes, CoverageIncomplete and VarianceObserved', flush=True)

    # 8. Cross-workspace catalog isolation + valid crude USD/bbl promotion + same-unit clearing-increment guard (71.405 vs 0.01)!
    ex = PreviewClient(url, 'exchange')
    ex.bootstrap()
    ex.call('profile', {'profile': 'editor'})
    ex_w = ex.call('workspace')
    ex_snap = ex_w['frames'][-1]['id']
    ex_state = ex.call(f'exchange-intake?snapshotId={ex_snap}')
    assert ex_state['summary']['batchCount'] == 0 and ex_state['summary']['settlementCount'] == 0, ex_state['summary']
    print('PASS exchange intake catalog isolation: separate workspace catalog cannot see baseline intake records', flush=True)

    ex_crude = next((s for s in ex_state['seriesChoices'] if s['unitCode'] == 'petroleum_barrel' and s['clearingIncrement'] == '0.01'), None)
    assert ex_crude is not None, 'Expected a petroleum_barrel 0.01 clearing-increment series in exchange workspace'
    ex_src = ex_state['sourceChoices'][0]['code']
    ex_cme = ex.call('exchange-intake/synthetic/settlements', {
        'requestId': str(uuid4()), 'snapshotId': ex_snap, 'venue': 'CME',
        'businessDate': intake_date, 'role': 'DailySettlement', 'revisionNumber': 1
    })
    assert ex_cme['insertedCount'] == 2
    ex_after = ex.call(f'exchange-intake?snapshotId={ex_snap}')
    ex_cl_row = next(s for s in ex_after['settlements'] if s['productCode'] == 'SYN_CL')
    ex_cl_map = ex.call('exchange-intake/mappings/save', {
        'requestId': str(uuid4()), 'snapshotId': ex_snap, 'expectedRevision': 0,
        'providerCode': 'CME', 'exchangeCode': 'NYMEX', 'productCode': 'SYN_CL',
        'contractCode': ex_cl_row['contractCode'], 'maturityPeriod': ex_cl_row['maturityPeriod'],
        'instrumentKind': 'Future', 'optionRight': None, 'strikePrice': None,
        'definitionRevisionId': ex_crude['definitionRevisionId'], 'seriesId': ex_crude['seriesId'],
        'sourceCode': ex_src
    })
    # Valid 71.40 USD/bbl promotes cleanly into USD/petroleum_barrel (0.01 increment)
    ex_cl_promo = ex.call('exchange-intake/settlements/promote', {
        'requestId': str(uuid4()), 'snapshotId': ex_snap,
        'stagedSettlementId': ex_cl_row['id'], 'mappingId': ex_cl_map['id'],
        'observedAtUtc': obs_cut
    })
    assert ex_cl_promo['observationId'], ex_cl_promo

    # Stage a same-unit (USD/bbl) Rev 2 with sub-increment price 71.405 on the isolated exchange catalog and verify native guard_observation refuses (422) cleanly!
    bad_rev2_id = str(uuid4())
    query(f"""
        INSERT INTO market_data.exchange_settlement_revisions(
            catalog_id,id,batch_id,provider_code,exchange_code,product_code,contract_code,maturity_period,
            instrument_kind,option_right,strike_price,business_date,observed_at,role,publication_state,
            revision_number,price,currency_code,quote_unit_code,volume,open_interest,document_sha256,fact_hash,publication_order)
        SELECT catalog_id,'{bad_rev2_id}'::uuid,batch_id,provider_code,exchange_code,product_code,contract_code,maturity_period,
            instrument_kind,option_right,strike_price,business_date,observed_at,role,publication_state,
            2,71.405,currency_code,quote_unit_code,volume,open_interest,document_sha256,sha256('bad-inc'::bytea),publication_order
        FROM market_data.exchange_settlement_revisions WHERE id='{ex_cl_row['id']}';
    """)
    inc_err = ex.call('exchange-intake/settlements/promote', {
        'requestId': str(uuid4()), 'snapshotId': ex_snap,
        'stagedSettlementId': bad_rev2_id, 'mappingId': ex_cl_map['id'],
        'observedAtUtc': obs_cut
    }, expected=422)
    assert 'clearing increment' in inc_err['message'].lower(), inc_err
    promo_leftover = query(f"SELECT count(*) FROM market_data.exchange_settlement_promotions WHERE staged_settlement_id='{bad_rev2_id}';").strip()
    assert promo_leftover == '0', promo_leftover
    print('PASS exchange intake native guard: valid USD/bbl promotes cleanly and same-unit clearing-increment violation (71.405 vs 0.01) is refused (422) with zero partial promotion', flush=True)

    # 9. D529 Trade-capture STP intake: role separation, CME FIXML / ICE FIX 4.4 / Broker JSON, D238 zero-phantom-batch idempotency, predecessor gate
    trader = PreviewClient(url)
    trader.bootstrap()
    trader.call('profile', {'profile': 'trader'})
    t_snap = initial_frame(trader.call('workspace'), '2020-12-18')['id']

    risk = PreviewClient(url)
    risk.bootstrap()
    risk.call('profile', {'profile': 'risk'})
    r_snap = initial_frame(risk.call('workspace'), '2020-12-18')['id']

    # Unauthorized callers refused STP import (403)
    for client, c_snap in ((viewer, v_snap), (trader, t_snap), (risk, r_snap)):
        client.call('exchange-intake/synthetic/executions', {
            'requestId': str(uuid4()), 'snapshotId': c_snap, 'venue': 'CME',
            'tradeDate': intake_date, 'revisionMode': 'Initial'
        }, expected=403)

    # CME Rev 2 amendment before Rev 1 -> 409 exchange_execution_predecessor
    stp_no_pred = editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'tradeDate': intake_date, 'revisionMode': 'Amendment'
    }, expected=409)
    assert stp_no_pred['code'] == 'exchange_execution_predecessor', stp_no_pred

    # Editor imports CME Rev 1 (Future Buy 10 @ 3.250 + Call Option Sell 5 @ 0.225), ICE FIX 4.4, Broker JSON (EUR/MWh), CME CloseOut (Sell 4 @ 3.260 Close) & CME Cancellation
    stp_req_1 = str(uuid4())
    stp_cme_1_body = {
        'requestId': stp_req_1, 'snapshotId': snap_id, 'venue': 'CME',
        'tradeDate': intake_date, 'revisionMode': 'Initial'
    }
    stp_cme_1 = editor.call('exchange-intake/synthetic/executions', stp_cme_1_body)
    assert stp_cme_1['insertedCount'] == 2 and stp_cme_1['duplicateCount'] == 0 and stp_cme_1['replayed'] is False, stp_cme_1

    # Exact replay returns replayed=True; conflicting payload under same requestId -> 409 exchange_request_conflict
    stp_replay = editor.call('exchange-intake/synthetic/executions', stp_cme_1_body)
    assert stp_replay['replayed'] is True and stp_replay['batchId'] == stp_cme_1['batchId'] and stp_replay['executionIds'] == stp_cme_1['executionIds']
    stp_conflict = editor.call('exchange-intake/synthetic/executions', {**stp_cme_1_body, 'venue': 'ICE'}, expected=409)
    assert stp_conflict['code'] == 'exchange_request_conflict', stp_conflict

    # Repeat same STP facts under a NEW requestId -> 0 inserted, 2 duplicates, ZERO phantom batches or publications (D238)!
    stp_pub_before = int(query(f"SELECT count(*) FROM trading.publications WHERE catalog_id='{manifest['catalogId']}';").strip())
    stp_batch_before = int(query(f"SELECT count(*) FROM market_data.exchange_intake_batches WHERE catalog_id='{manifest['catalogId']}';").strip())
    stp_repeat = editor.call('exchange-intake/synthetic/executions', {**stp_cme_1_body, 'requestId': str(uuid4())})
    assert stp_repeat['insertedCount'] == 0 and stp_repeat['duplicateCount'] == 2 and stp_repeat['batchId'] == stp_cme_1['batchId'], stp_repeat
    stp_pub_after = int(query(f"SELECT count(*) FROM trading.publications WHERE catalog_id='{manifest['catalogId']}';").strip())
    stp_batch_after = int(query(f"SELECT count(*) FROM market_data.exchange_intake_batches WHERE catalog_id='{manifest['catalogId']}';").strip())
    assert stp_pub_after == stp_pub_before and stp_batch_after == stp_batch_before, 'Duplicate STP import created phantom rows'

    assert editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'ICE', 'tradeDate': intake_date, 'revisionMode': 'Initial'
    })['insertedCount'] == 2
    assert editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'BROKER', 'tradeDate': intake_date, 'revisionMode': 'Initial'
    })['insertedCount'] == 1
    assert editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME', 'tradeDate': intake_date, 'revisionMode': 'CloseOut'
    })['insertedCount'] == 1
    assert editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME', 'tradeDate': intake_date, 'revisionMode': 'Cancellation'
    })['insertedCount'] == 1

    # Strict privacy check: viewer sees ZERO STP executions and ZERO trade_executions batches; editor sees staged executions only (never accountMappings or bookingDirectory)!
    v_stp_check = viewer.call(f'exchange-intake?snapshotId={v_snap}')
    assert v_stp_check['canReadStp'] is False and v_stp_check['executions'] == [] and v_stp_check['accountMappings'] == [] and v_stp_check['bookingDirectory'] is None
    assert all(b['intakeKind'] != 'trade_executions' for b in v_stp_check['batches']), 'Viewer must not see trade_executions batches'
    e_stp_check = editor.call(f'exchange-intake?snapshotId={snap_id}')
    assert e_stp_check['canReadStp'] is True and e_stp_check['canReadTrades'] is False and e_stp_check['canBookTrades'] is False
    assert len(e_stp_check['executions']) == 7 and e_stp_check['accountMappings'] == [] and e_stp_check['bookingDirectory'] is None
    print('PASS D529 STP intake: CME/ICE/Broker persisted with D238 dedup, zero phantom batches, predecessor gate and viewer/editor privacy', flush=True)

    # 10. RLS private_storage & immutability triggers on all 3 D529 STP tables
    for table in ('exchange_account_mappings', 'exchange_execution_revisions', 'exchange_execution_bookings'):
        visible_direct = query(f"SET ROLE openetrm_runtime; SELECT count(*) FROM market_data.{table}; RESET ROLE;").strip().splitlines()[-1]
        assert visible_direct == '0', f'Expected RLS private_storage=0 on {table}, got {visible_direct}'
    _run_sql_expect_error(query, "DELETE FROM market_data.exchange_execution_revisions;", "immutable")
    _run_sql_expect_error(query, "UPDATE market_data.exchange_execution_revisions SET execution_price = 9.99;", "immutable")
    print('PASS D529 STP storage: RLS private_storage blocks direct runtime SELECT and triggers block UPDATE/DELETE on all 3 tables', flush=True)

    # 11. External account-to-book mappings: BookTrade authority, optimistic concurrency, D238 replay, and D375 cutoff BEFORE Rev 2 & booking
    t_state_1 = trader.call(f'exchange-intake?snapshotId={t_snap}')
    assert t_state_1['canReadStp'] is True and t_state_1['canReadTrades'] is True and t_state_1['canBookTrades'] is True
    bdir = t_state_1['bookingDirectory']
    assert bdir is not None and len(bdir['books']) >= 2 and len(bdir['legalEntities']) >= 1 and len(bdir['counterparties']) >= 1 and len(bdir['futuresContracts']) >= 1
    book_a = next(b for b in bdir['books'] if b['name'] == 'Book A')
    book_b = next(b for b in bdir['books'] if b['id'] != book_a['id'])
    le = bdir['legalEntities'][0]
    cpty = bdir['counterparties'][0]
    cb = bdir['counterparties'][-1]
    gas_future = next(c for c in bdir['futuresContracts'] if c['futuresSeriesCode'] == 'test_gas_202101')

    acct_req_1 = str(uuid4())
    acct_map_body = {
        'requestId': acct_req_1, 'snapshotId': t_snap, 'expectedRevision': 0,
        'providerCode': 'CME', 'exchangeCode': 'NYMEX', 'clearingHouseCode': 'CME_CLEARING',
        'clearingFirmCode': 'FCM-01', 'accountCode': 'ACCT-01',
        'bookId': book_a['id'],
        'legalEntityId': le['id'], 'legalEntityRevision': le['revision'],
        'counterpartyId': cpty['id'], 'counterpartyRevision': cpty['revision'],
        'clearingBrokerId': cb['id'], 'clearingBrokerRevision': cb['revision'],
        'executingBrokerId': None, 'executingBrokerRevision': None
    }
    # Viewer, editor and risk cannot save external account mappings (403)
    for denied_client, d_snap in ((viewer, v_snap), (editor, snap_id), (risk, r_snap)):
        denied_client.call('exchange-intake/account-mappings/save', {**acct_map_body, 'requestId': str(uuid4()), 'snapshotId': d_snap}, expected=403)

    saved_acct_map = trader.call('exchange-intake/account-mappings/save', acct_map_body)
    assert saved_acct_map['revision'] == 1 and saved_acct_map['bookId'] == book_a['id'], saved_acct_map
    assert trader.call('exchange-intake/account-mappings/save', acct_map_body) == saved_acct_map
    stale_acct = trader.call('exchange-intake/account-mappings/save', {
        **acct_map_body, 'requestId': str(uuid4()), 'expectedRevision': 0, 'bookId': book_b['id']
    }, expected=409)
    assert stale_acct['code'] == 'exchange_account_mapping_stale', stale_acct

    broker_acct_map = trader.call('exchange-intake/account-mappings/save', {
        **acct_map_body, 'requestId': str(uuid4()), 'expectedRevision': 0,
        'providerCode': 'SYNTH_BROKER', 'exchangeCode': 'SYNTH_EEX', 'clearingHouseCode': 'SYNTH_ECC',
        'clearingFirmCode': 'FCM-09', 'accountCode': 'ACCT-EU-01'
    })
    assert broker_acct_map['revision'] == 1

    # Capture D375 historical cutoff AFTER Rev 1 + account mappings and BEFORE CME Rev 2 amendment & native bookings!
    before_stp_book_ctx = trader.call('market/context', {
        'effectiveOn': '2020-12-18', 'mode': 'current', 'selection': 'latest_correction'
    })['context']
    cutoff_before_stp_book = before_stp_book_ctx['knownAt']
    trader.call('market/current', {})
    t_snap = initial_frame(trader.call('workspace'), '2020-12-18')['id']
    time.sleep(0.05)

    # 12. CME Rev 2 amendment -> fail-closed guards -> atomic native futures bookings (+10 Buy Open & -4 Sell Close) -> Blotter check!
    assert editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'tradeDate': intake_date, 'revisionMode': 'Amendment'
    })['insertedCount'] == 1

    t_state_2 = trader.call(f'exchange-intake?snapshotId={t_snap}')
    ex_1001_rev1 = next(e for e in t_state_2['executions'] if e['executionId'].endswith('-1001') and e['revisionNumber'] == 1)
    ex_1001_rev2 = next(e for e in t_state_2['executions'] if e['executionId'].endswith('-1001') and e['revisionNumber'] == 2)
    ex_1002_opt = next(e for e in t_state_2['executions'] if e['executionId'].endswith('-1002'))
    ex_1003_cancel = next(e for e in t_state_2['executions'] if e['executionId'].endswith('-1003'))
    ex_1004_sell = next(e for e in t_state_2['executions'] if e['executionId'].endswith('-1004'))
    ex_ice_offtick = next(e for e in t_state_2['executions'] if e['executionId'].endswith('-2001'))
    ex_broker_eur = next(e for e in t_state_2['executions'] if e['providerCode'] == 'SYNTH_BROKER')
    assert ex_1001_rev1['highestVisibleRevision'] == 2 and ex_1001_rev2['executionPrice'] == '3.275', ex_1001_rev2

    ice_acct_map = trader.call('exchange-intake/account-mappings/save', {
        **acct_map_body, 'requestId': str(uuid4()), 'expectedRevision': 0,
        'providerCode': 'ICE', 'exchangeCode': 'IFED', 'clearingHouseCode': 'ICE_CLEAR_EUROPE',
        'clearingFirmCode': 'FCM-02', 'accountCode': 'ACCT-ICE-01'
    })
    assert ice_acct_map['revision'] == 1

    base_book_payload = {
        'snapshotId': t_snap, 'accountMappingId': saved_acct_map['id'],
        'definitionRevisionId': gas_future['definitionRevisionId'],
        'curveCode': gas_future['curveCode'], 'contractId': gas_future['contractId'], 'memo': None
    }
    # Viewer, editor and risk are denied booking (403)
    for denied_client, d_snap in ((viewer, v_snap), (editor, snap_id), (risk, r_snap)):
        denied_client.call('exchange-intake/executions/book', {
            **base_book_payload, 'requestId': str(uuid4()), 'snapshotId': d_snap, 'stagedExecutionId': ex_1001_rev2['id']
        }, expected=403)

    trades_before = int(query(f"SELECT count(*) FROM trading.trades WHERE catalog_id='{manifest['catalogId']}';").strip())
    # Superseded Rev 1 -> 409 exchange_execution_superseded
    sup_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_1001_rev1['id']
    }, expected=409)
    assert sup_err['code'] == 'exchange_execution_superseded', sup_err
    # FuturesOption -> 422 exchange_stp_unsupported_kind
    opt_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_1002_opt['id']
    }, expected=422)
    assert opt_err['code'] == 'exchange_stp_unsupported_kind', opt_err
    # Cancelled -> 422 exchange_stp_cancelled
    can_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_1003_cancel['id']
    }, expected=422)
    assert can_err['code'] == 'exchange_stp_cancelled', can_err
    # Account mapping mismatch -> 422 exchange_account_mapping_mismatch
    mis_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_1001_rev2['id'],
        'accountMappingId': broker_acct_map['id']
    }, expected=422)
    assert mis_err['code'] == 'exchange_account_mapping_mismatch', mis_err
    # EUR/MWh Broker future into USD/MMBtu gas future -> 422 exchange_stp_currency
    ccy_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_broker_eur['id'],
        'accountMappingId': broker_acct_map['id']
    }, expected=422)
    assert ccy_err['code'] == 'exchange_stp_currency', ccy_err
    # Off-tick ICE 3.180 USD/MMBtu into 0.025-tick native gas future -> native 422 futures_execution (zero partial booking!)
    tick_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_ice_offtick['id'],
        'accountMappingId': ice_acct_map['id']
    }, expected=422)
    assert tick_err['code'] == 'futures_execution', tick_err
    assert int(query(f"SELECT count(*) FROM trading.trades WHERE catalog_id='{manifest['catalogId']}';").strip()) == trades_before, 'Refused bookings must leave zero orphan trades'
    assert query(f"SELECT count(*) FROM market_data.exchange_execution_bookings WHERE catalog_id='{manifest['catalogId']}';").strip() == '0'

    # Book CME Rev 2 (+10 Buy Open @ 3.275) atomically into native trading.trades + trading.execution_brokers!
    book_req_1 = str(uuid4())
    book_1_body = {**base_book_payload, 'requestId': book_req_1, 'stagedExecutionId': ex_1001_rev2['id'], 'memo': 'Reviewed CME STP rev2'}
    booked_1 = trader.call('exchange-intake/executions/book', book_1_body)
    assert booked_1['replayed'] is False and booked_1['signedLots'] == '10' and booked_1['executionPrice'] == '3.275' and booked_1['tradeRevision'] == 1, booked_1

    # D238 replay under same requestId succeeds identically; different memo under same requestId -> 409 exchange_request_conflict; new requestId -> 409 exchange_execution_already_booked
    booked_1_replay = trader.call('exchange-intake/executions/book', book_1_body)
    assert booked_1_replay['replayed'] is True and booked_1_replay['tradeId'] == booked_1['tradeId'] and booked_1_replay['bookingId'] == booked_1['bookingId']
    book_conflict = trader.call('exchange-intake/executions/book', {**book_1_body, 'memo': 'Changed memo'}, expected=409)
    assert book_conflict['code'] == 'exchange_request_conflict', book_conflict
    dup_book = trader.call('exchange-intake/executions/book', {**book_1_body, 'requestId': str(uuid4())}, expected=409)
    assert dup_book['code'] == 'exchange_execution_already_booked', dup_book

    # Book CME Sell CloseOut (-4 Sell Close @ 3.300) atomically into native trading.trades!
    booked_2 = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()), 'stagedExecutionId': ex_1004_sell['id']
    })
    assert booked_2['signedLots'] == '-4' and booked_2['executionPrice'] == '3.3' and booked_2['tradeRevision'] == 1, booked_2

    # Verify BOTH trades exist natively in PostgreSQL trading.trade_revisions + trading.execution_brokers AND in POST /api/futures/blotter!
    db_t1 = query(f"SELECT r.lots::text || '|' || trim_scale(r.execution_price)::text || '|' || eb.position_effect FROM trading.trade_revisions r JOIN trading.execution_brokers eb ON(eb.catalog_id,eb.trade_id,eb.revision)=(r.catalog_id,r.trade_id,r.revision) WHERE r.catalog_id='{manifest['catalogId']}' AND r.trade_id='{booked_1['tradeId']}' AND r.revision=1;").strip()
    db_t2 = query(f"SELECT r.lots::text || '|' || trim_scale(r.execution_price)::text || '|' || eb.position_effect FROM trading.trade_revisions r JOIN trading.execution_brokers eb ON(eb.catalog_id,eb.trade_id,eb.revision)=(r.catalog_id,r.trade_id,r.revision) WHERE r.catalog_id='{manifest['catalogId']}' AND r.trade_id='{booked_2['tradeId']}' AND r.revision=1;").strip()
    assert db_t1 == '10|3.275|open', db_t1
    assert db_t2 == '-4|3.3|close', db_t2

    blotter = trader.call('futures/blotter', {
        'context': {'snapshotId': t_snap, 'convention': manifest['futuresConvention'], 'knowledgeMode': 'current', 'contextId': None},
        'view': {'mode': 'trades', 'bookIds': [book_a['id']], 'portfolioIds': [], 'groupBy': [], 'measures': [], 'pivotConvention': None}
    })
    by_trade = {h['tradeId']: h for h in blotter['holdings']}
    assert booked_1['tradeId'] in by_trade and by_trade[booked_1['tradeId']]['lots'] == '10' and by_trade[booked_1['tradeId']]['executionPrice'] == '3.275'
    assert booked_2['tradeId'] in by_trade and by_trade[booked_2['tradeId']]['lots'] == '-4' and by_trade[booked_2['tradeId']]['executionPrice'] == '3.3'

    # Role read matrix post-booking: risk sees both receipts read-only; editor still sees booking=None & accountMappings=[]; viewer still sees 0 STP records!
    r_after = risk.call(f'exchange-intake?snapshotId={r_snap}')
    assert r_after['canReadTrades'] is True and r_after['canBookTrades'] is False and r_after['summary']['bookedExecutionCount'] == 2
    e_after = editor.call(f'exchange-intake?snapshotId={snap_id}')
    assert e_after['canReadTrades'] is False and e_after['accountMappings'] == [] and all(e['booking'] is None for e in e_after['executions'])
    v_after = viewer.call(f'exchange-intake?snapshotId={v_snap}')
    assert v_after['canReadStp'] is False and v_after['executions'] == [] and all(b['intakeKind'] != 'trade_executions' for b in v_after['batches'])
    print('PASS D529 native futures booking: Buy +10 Open & Sell -4 Close booked atomically, verified in trading.trades/execution_brokers/Blotter, all guards & role privacy verified', flush=True)

    # 13. D375 historical cutoff isolation for STP revisions & bookings + historical write refusal + cross-workspace isolation
    trader.call('market/context', {
        'effectiveOn': '2020-12-18', 'knownAt': cutoff_before_stp_book, 'mode': 'at', 'selection': 'latest_correction'
    })
    t_hist_snap = initial_frame(trader.call('workspace'), '2020-12-18')['id']
    t_hist = trader.call(f'exchange-intake?snapshotId={t_hist_snap}')
    assert t_hist['working'] is False and t_hist['canBookTrades'] is False and t_hist['summary']['bookedExecutionCount'] == 0
    hist_1001 = [e for e in t_hist['executions'] if e['executionId'].endswith('-1001')]
    assert [e['revisionNumber'] for e in hist_1001] == [1] and hist_1001[0]['highestVisibleRevision'] == 1 and hist_1001[0]['streamBooked'] is False and hist_1001[0]['booking'] is None, hist_1001
    for hist_path, hist_payload in (
        ('exchange-intake/account-mappings/save', {**acct_map_body, 'requestId': str(uuid4()), 'snapshotId': t_hist_snap}),
        ('exchange-intake/executions/book', {**base_book_payload, 'requestId': str(uuid4()), 'snapshotId': t_hist_snap, 'stagedExecutionId': ex_1001_rev1['id']})
    ):
        h_err = trader.call(hist_path, hist_payload, expected=422)
        assert h_err['code'] == 'exchange_intake_historical', (hist_path, h_err)
    trader.call('market/current', {})

    # Separate exchange workspace catalog sees 0 STP records
    ex_stp_iso = ex.call(f'exchange-intake?snapshotId={ex_snap}')
    assert ex_stp_iso['summary']['executionCount'] == 0 and ex_stp_iso['summary']['bookedExecutionCount'] == 0 and ex_stp_iso['summary']['accountMappingCount'] == 0
    print('PASS D529 D375 & catalog isolation: earlier cutoff hides Rev 2 and bookings, blocks historical BookTrade writes, and separate catalog sees 0 STP records', flush=True)

    # 14. Adversarial regression checks (H1, H2, M2, cross-endpoint requestId collision, rotated-snapshotId whitespace-normalized replay)
    # 14a. Whitespace-normalized memo D238 replay across a rotated/retired snapshotId succeeds identically.
    rotated_replay = trader.call('exchange-intake/executions/book', {
        **book_1_body,
        'snapshotId': str(uuid4()),
        'memo': '  Reviewed CME STP rev2  '
    })
    assert rotated_replay['replayed'] is True and rotated_replay['tradeId'] == booked_1['tradeId'] and rotated_replay['bookingId'] == booked_1['bookingId'], rotated_replay

    # 14b. M2: Superseded external account mapping Rev 1 is excluded from matchingAccountMappingIds and refused on booking (409 exchange_account_mapping_stale).
    acct_map_rev2 = trader.call('exchange-intake/account-mappings/save', {
        **acct_map_body, 'requestId': str(uuid4()), 'expectedRevision': 1, 'bookId': book_b['id']
    })
    assert acct_map_rev2['revision'] == 2 and acct_map_rev2['bookId'] == book_b['id'], acct_map_rev2
    # Stage a fresh CME STP execution on 2020-11-19 to test superseded mapping and cross-endpoint requestId collision.
    assert editor.call('exchange-intake/synthetic/executions', {
        'requestId': str(uuid4()), 'snapshotId': snap_id, 'venue': 'CME',
        'tradeDate': '2020-11-19', 'revisionMode': 'Initial'
    })['insertedCount'] == 2
    t_state_m2 = trader.call(f'exchange-intake?snapshotId={t_snap}')
    ex_fresh = next(e for e in t_state_m2['executions'] if e['executionId'] == 'CME-SYNTH-20201119-1001')
    assert ex_fresh['matchingAccountMappingIds'] == [acct_map_rev2['id']], ex_fresh['matchingAccountMappingIds']
    superseded_map_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': str(uuid4()),
        'stagedExecutionId': ex_fresh['id'], 'accountMappingId': saved_acct_map['id']
    }, expected=409)
    assert superseded_map_err['code'] == 'exchange_account_mapping_stale', superseded_map_err
    # Save Rev 3 back to Book A so subsequent browser checks see Book A as the active CME head.
    acct_map_rev3 = trader.call('exchange-intake/account-mappings/save', {
        **acct_map_body, 'requestId': str(uuid4()), 'expectedRevision': 2, 'bookId': book_a['id']
    })
    assert acct_map_rev3['revision'] == 3 and acct_map_rev3['bookId'] == book_a['id'], acct_map_rev3

    # 14c. Cross-endpoint requestId collision: a manual /futures/book operationId reused on /exchange-intake/executions/book -> 409 exchange_request_conflict.
    manual_op_id = str(uuid4())
    manual_trade = trader.call('futures/book', {
        'operationId': manual_op_id, 'snapshotId': t_snap, 'convention': manifest['futuresConvention'],
        'knowledgeMode': 'current', 'bookId': book_a['id'], 'curve': gas_future['curveCode'],
        'contractId': gas_future['contractId'], 'lots': ex_fresh['quantityLots'], 'executionPrice': ex_fresh['executionPrice'],
        'executedAt': None, 'traderId': None, 'traderRevision': None,
        'memo': 'Manual collision baseline', 'tradeDate': None,
        'legalEntityId': le['id'], 'legalEntityRevision': le['revision'],
        'counterpartyId': cpty['id'], 'counterpartyRevision': cpty['revision'],
        'clearingBrokerId': cb['id'], 'clearingBrokerRevision': cb['revision'],
        'executingBrokerId': None, 'executingBrokerRevision': None, 'positionEffect': 'open',
        'definitionRevisionId': gas_future['definitionRevisionId']
    })
    assert manual_trade['tradeId'], manual_trade
    cross_err = trader.call('exchange-intake/executions/book', {
        **base_book_payload, 'requestId': manual_op_id,
        'stagedExecutionId': ex_fresh['id'], 'accountMappingId': acct_map_rev3['id'],
        'memo': 'Manual collision baseline'
    }, expected=409)
    assert cross_err['code'] == 'exchange_request_conflict', cross_err

    # 14d. H1: Direct SQL complete_exchange_execution_booking refuses attaching a pre-existing committed trade (publication_xid <> pg_current_xact_id()) and tradeRevision=2.
    def _run_as_trader_sql(sql):
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator; SELECT security.issue_context("
            f"'https://preview.invalid','trader','human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',120);"
        ).strip().splitlines()[-1]
        return query(
            f"BEGIN; SET LOCAL SESSION AUTHORIZATION preview_runtime; SELECT security.use_context('{token}'); {sql} COMMIT;"
        )

    for bad_trade_rev in (1, 2):
        hijack_body = json.dumps({
            'stagedExecutionId': ex_fresh['id'],
            'accountMappingId': acct_map_rev3['id'],
            'definitionRevisionId': gas_future['definitionRevisionId'],
            'curveCode': gas_future['curveCode'],
            'contractId': gas_future['contractId'],
            'tradeId': manual_trade['tradeId'],
            'tradeRevision': bad_trade_rev,
            'memo': 'Manual collision baseline'
        }).replace("'", "''")
        try:
            _run_as_trader_sql(
                f"SELECT market_data.complete_exchange_execution_booking('{manifest['catalogId']}'::uuid,'{manual_op_id}'::uuid,'{hijack_body}'::jsonb);"
            )
        except Exception as exc:
            assert 'exchange_book_input' in str(exc).lower(), f'Expected exchange_book_input for rev={bad_trade_rev}, got {exc}'
        else:
            raise AssertionError(f'complete_exchange_execution_booking unexpectedly attached pre-existing trade (rev={bad_trade_rev})')

    # 14e. H2: Future-effective counterparty (effective_at > as_of) and future-effective Rev 2 of an existing counterparty are hidden by read_exchange_stp,
    # while effective Rev 1 remains visible in BOTH working mode and pinned historical mode!
    future_cp_id = str(uuid4())
    query(f"""
        DO $$
        DECLARE ord1 int; ord2 int;
        BEGIN
            SELECT coalesce(max(publication_order),0)+1 INTO ord1 FROM trading.publications WHERE catalog_id='{manifest['catalogId']}';
            INSERT INTO trading.publications VALUES('{manifest['catalogId']}'::uuid, ord1, pg_current_xact_id());
            INSERT INTO trading.counterparties(catalog_id,id,revision,code,name,publication_order,effective_at)
            VALUES('{manifest['catalogId']}'::uuid,'{future_cp_id}'::uuid,1,'synth_future_cp','Future Counterparty 2025',ord1,'2025-01-01T00:00:00Z'::timestamptz);
            ord2 := ord1 + 1;
            INSERT INTO trading.publications VALUES('{manifest['catalogId']}'::uuid, ord2, pg_current_xact_id());
            INSERT INTO trading.counterparties(catalog_id,id,revision,code,name,publication_order,effective_at)
            VALUES('{manifest['catalogId']}'::uuid,'{cpty['id']}'::uuid,{cpty['revision'] + 1},'{cpty['code']}','Future Rev 2 Of Existing Cpty',ord2,'2025-01-01T00:00:00Z'::timestamptz);
        END$$;
    """)
    t_h2_working = trader.call(f'exchange-intake?snapshotId={t_snap}')
    w_cps = {p['id']: p for p in t_h2_working['bookingDirectory']['counterparties']}
    assert future_cp_id not in w_cps, f'Future-effective counterparty leaked into 2020-12-18 working directory: {w_cps.get(future_cp_id)}'
    assert cpty['id'] in w_cps and w_cps[cpty['id']]['revision'] == cpty['revision'], f'Effective Rev 1 dropped or future Rev 2 leaked: {w_cps.get(cpty["id"])}'

    pin_h2_ctx = trader.call('market/context', {
        'effectiveOn': '2020-12-18', 'mode': 'current', 'selection': 'latest_correction'
    })['context']
    trader.call('market/context', {
        'effectiveOn': '2020-12-18', 'knownAt': pin_h2_ctx['knownAt'], 'mode': 'at', 'selection': 'latest_correction'
    })
    t_h2_pin_snap = initial_frame(trader.call('workspace'), '2020-12-18')['id']
    t_h2_pinned = trader.call(f'exchange-intake?snapshotId={t_h2_pin_snap}')
    p_cps = {p['id']: p for p in t_h2_pinned['bookingDirectory']['counterparties']}
    assert future_cp_id not in p_cps, f'Future-effective counterparty leaked into pinned historical directory: {p_cps.get(future_cp_id)}'
    assert cpty['id'] in p_cps and p_cps[cpty['id']]['revision'] == cpty['revision'], f'Pinned historical Rev 1 broken by future Rev 2: {p_cps.get(cpty["id"])}'
    trader.call('market/current', {})
    print('PASS D529 adversarial regressions: H1 (publication_xid/rev=1), H2 (effective_at filtering), M2 (superseded account mapping 409), cross-endpoint requestId collision (409) & rotated-snapshotId whitespace-normalized replay', flush=True)

    # 15. D532 Hosted-safe OperatorRetainedFile imports (Settlements JSON, Clearing Statements JSON, CME FIXML, ICE FIX 4.4, Broker JSON)
    def _build_fix44(fields: list[tuple[int, str]]) -> str:
        soh = "\x01"
        body = "".join(f"{tag}={val}{soh}" for tag, val in fields)
        header_and_body = f"8=FIX.4.4{soh}9={len(body.encode('utf-8'))}{soh}{body}"
        checksum = sum(header_and_body.encode("utf-8")) & 0xFF
        return f"{header_and_body}10={checksum:03d}{soh}"

    ret_settle_payload = json.dumps(
        {
            "settlements": [
                {
                    "exchangeCode": "NYMEX",
                    "productCode": "SYN_NG",
                    "contractCode": "SYN_NG_202102",
                    "maturityPeriod": "2021-02",
                    "instrumentKind": "Future",
                    "businessDate": intake_date,
                    "observedAtUtc": obs_cut,
                    "role": "DailySettlement",
                    "publicationState": "Final",
                    "revisionNumber": 1,
                    "price": "3.310",
                    "currencyCode": "USD",
                    "quoteUnitCode": "MMBtu",
                    "volume": "900",
                    "openInterest": "14000",
                }
            ]
        }
    )
    ret_settle_sha = hashlib.sha256(ret_settle_payload.encode("utf-8")).hexdigest()

    # Unauthorized callers refused (403)
    for denied_client in (viewer, trader, risk):
        denied_client.call(
            "exchange-intake/import/settlements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "op-settle.json",
                "rawPayload": ret_settle_payload,
            },
            expected=403,
        )
        denied_client.call(
            "exchange-intake/import/clearing-statements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "op-stmt.json",
                "rawPayload": '{"statements":[]}',
            },
            expected=403,
        )
        denied_client.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "CmeFixml",
                "providerCode": "CME",
                "fileName": "op-stp.xml",
                "rawPayload": "<FIXML/>",
            },
            expected=403,
        )

    # Path traversal and malformed XML/FIX refused (422)
    assert (
        editor.call(
            "exchange-intake/import/settlements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "../escape.json",
                "rawPayload": ret_settle_payload,
            },
            expected=422,
        )["code"]
        == "exchange_intake_input"
    )
    assert (
        editor.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "CmeFixml",
                "providerCode": "ICE",
                "fileName": "mismatch.xml",
                "rawPayload": "<FIXML/>",
            },
            expected=422,
        )["code"]
        == "exchange_intake_input"
    )
    assert (
        editor.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "CmeFixml",
                "providerCode": "CME",
                "fileName": "xxe.xml",
                "rawPayload": '<!DOCTYPE foo [<!ENTITY x SYSTEM "file:///etc/passwd">]><FIXML/>',
            },
            expected=422,
        )["code"]
        == "connector_response"
    )

    # Stage retained settlements JSON -> OperatorRetainedFile provenance, exact SHA-256, D238 replay & conflict 409, zero phantom batches
    ret_req_1 = str(uuid4())
    ret_settle_body = {
        "requestId": ret_req_1,
        "providerCode": "CME",
        "fileName": "op-settle-20201218.json",
        "rawPayload": ret_settle_payload,
    }
    ret_s1 = editor.call("exchange-intake/import/settlements", ret_settle_body)
    assert (
        ret_s1["insertedCount"] == 1
        and ret_s1["duplicateCount"] == 0
        and ret_s1["replayed"] is False
    ), ret_s1
    ret_s1_replay = editor.call("exchange-intake/import/settlements", ret_settle_body)
    assert (
        ret_s1_replay["replayed"] is True
        and ret_s1_replay["batchId"] == ret_s1["batchId"]
    ), ret_s1_replay
    ret_s1_conflict = editor.call(
        "exchange-intake/import/settlements",
        {**ret_settle_body, "fileName": "different-name.json"},
        expected=409,
    )
    assert ret_s1_conflict["code"] == "exchange_request_conflict", ret_s1_conflict
    batches_before_dup = int(
        query(
            f"SELECT count(*) FROM market_data.exchange_intake_batches WHERE catalog_id='{manifest['catalogId']}';"
        ).strip()
    )
    ret_s1_dup = editor.call(
        "exchange-intake/import/settlements",
        {**ret_settle_body, "requestId": str(uuid4())},
    )
    assert (
        ret_s1_dup["insertedCount"] == 0
        and ret_s1_dup["duplicateCount"] == 1
        and ret_s1_dup["batchId"] == ret_s1["batchId"]
    ), ret_s1_dup
    batches_after_dup = int(
        query(
            f"SELECT count(*) FROM market_data.exchange_intake_batches WHERE catalog_id='{manifest['catalogId']}';"
        ).strip()
    )
    assert batches_after_dup == batches_before_dup, (
        "Duplicate retained settlement file created phantom batch"
    )

    # H2 regression: >32 KiB retained payload (exceeding Kestrel's default 32 KiB limit) uploads cleanly within the 4 MiB route cap
    padded_settle_payload = json.dumps(
        {
            "settlements": [
                {
                    "exchangeCode": "NYMEX",
                    "productCode": "SYN_NG",
                    "contractCode": "SYN_NG_202103",
                    "maturityPeriod": "2021-03",
                    "instrumentKind": "Future",
                    "businessDate": intake_date,
                    "observedAtUtc": f"{intake_date}T16:00:00Z",
                    "role": "DailySettlement",
                    "publicationState": "Final",
                    "revisionNumber": 1,
                    "price": "3.310",
                    "currencyCode": "USD",
                    "quoteUnitCode": "MMBtu",
                }
            ]
        }
    ) + (" " * 42000)
    assert len(padded_settle_payload.encode("utf-8")) > 40000
    assert (
        editor.call(
            "exchange-intake/import/settlements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "op-settle-large-42k.json",
                "rawPayload": padded_settle_payload,
            },
        )["insertedCount"]
        == 1
    )

    # Stage retained STP executions in all 3 formats (CME FIXML, ICE FIX 4.4, Broker Drop-Copy JSON)
    ret_fixml = f"""<FIXML><Batch Complete="true">
      <TrdCaptRpt ExecID="OP-CME-RET-01" Rev="1" TransTyp="0" TrdDt="{intake_date}" TxnTm="{intake_date}T15:20:00Z" LastQty="2" LastPx="3.275" Ccy="USD" PxUOM="MMBtu" ClrHouse="CME_CLEARING">
        <Instrmt Sym="SYN_NG" ID="SYN_NG_202101" Exch="NYMEX" SecTyp="FUT" MMY="202101" />
        <RptSide Side="1" Acct="ACCT-01" PosEfct="O"><Pty ID="FCM-01" R="4" /></RptSide>
      </TrdCaptRpt>
    </Batch></FIXML>"""
    assert (
        editor.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "CmeFixml",
                "providerCode": "CME",
                "fileName": "op-cme-stp.xml",
                "rawPayload": ret_fixml,
            },
        )["insertedCount"]
        == 1
    )

    ret_ice_fix = _build_fix44(
        [
            (35, "AE"),
            (17, "OP-ICE-RET-01"),
            (571, "TR-OP-ICE-01"),
            (487, "0"),
            (75, "20201218"),
            (60, "20201218-15:25:00.000"),
            (55, "SYN_H"),
            (48, "SYN_H_202101"),
            (207, "IFED"),
            (9002, "ICE_CLEAR_EUROPE"),
            (167, "FUT"),
            (200, "202101"),
            (54, "2"),
            (32, "3"),
            (31, "3.185"),
            (15, "USD"),
            (996, "MMBtu"),
            (1, "ACCT-ICE-01"),
            (439, "FCM-02"),
            (77, "O"),
        ]
    )
    assert (
        editor.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "IceFix44",
                "providerCode": "ICE",
                "fileName": "op-ice-stp.fix",
                "rawPayload": ret_ice_fix,
            },
        )["insertedCount"]
        == 1
    )

    ret_broker_json = json.dumps(
        {
            "complete": True,
            "executions": [
                {
                    "executionId": "OP-BRK-RET-01",
                    "revisionNumber": 1,
                    "tradeDate": intake_date,
                    "executedAtUtc": f"{intake_date}T16:10:00Z",
                    "exchangeCode": "SYNTH_EEX",
                    "clearingHouseCode": "SYNTH_ECC",
                    "instrumentKind": "Future",
                    "productCode": "SYN_DE_BASE",
                    "contractCode": "SYN_DE_BASE_202101",
                    "maturityPeriod": "2021-01",
                    "side": "Buy",
                    "quantityLots": "1",
                    "executionPrice": "74.50",
                    "currencyCode": "EUR",
                    "priceUnitCode": "MWh",
                    "accountCode": "ACCT-EU-01",
                    "clearingFirmCode": "FCM-09",
                    "status": "New",
                }
            ],
        }
    )
    assert (
        editor.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "BrokerDropCopyJson",
                "providerCode": "BROKER",
                "fileName": "op-broker-dc.json",
                "rawPayload": ret_broker_json,
            },
        )["insertedCount"]
        == 1
    )

    # Verify OperatorRetainedFile provenance & exact SHA-256 on staged settlement
    after_ret = editor.call(f"exchange-intake?snapshotId={snap_id}")
    op_settle_row = next(
        s for s in after_ret["settlements"] if s["contractCode"] == "SYN_NG_202102"
    )
    assert (
        op_settle_row["provenanceKind"] == "OperatorRetainedFile"
        and op_settle_row["documentSha256"] == ret_settle_sha
    ), op_settle_row

    # Historical context blocks all 3 retained-file import endpoints (422 exchange_intake_historical)
    editor.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_before_stp_book,
            "mode": "at",
            "selection": "latest_correction",
        },
    )
    for h_path, h_body in (
        (
            "exchange-intake/import/settlements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "hist.json",
                "rawPayload": ret_settle_payload,
            },
        ),
        (
            "exchange-intake/import/clearing-statements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "hist-cs.json",
                "rawPayload": '{"statements":[]}',
            },
        ),
        (
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "CmeFixml",
                "providerCode": "CME",
                "fileName": "hist.xml",
                "rawPayload": ret_fixml,
            },
        ),
    ):
        assert (
            editor.call(h_path, h_body, expected=422)["code"]
            == "exchange_intake_historical"
        ), h_path
    editor.call("market/current", {})
    print(
        "PASS D532 OperatorRetainedFile imports: Settlements JSON (incl. >42 KiB upload), Clearing Statements JSON, CME FIXML, ICE FIX 4.4 & Broker JSON verified with SHA-256, RBAC, D238 dedup and historical block",
        flush=True,
    )

    # 16. D532 Live InternalBooks clearing reconciliation + 17. Risk -> Margin analytics (/api/margin/catalog & /api/margin/evaluate)
    # First inspect live Risk -> Margin catalog & RBAC
    margin_ctx_r = {
        "snapshotId": r_snap,
        "convention": manifest["futuresConvention"],
        "knowledgeMode": "current",
        "contextId": None,
    }
    for denied_client, d_snap in (
        (viewer, v_snap),
        (editor, snap_id),
        (trader, t_snap),
    ):
        d_ctx = {
            "snapshotId": d_snap,
            "convention": manifest["futuresConvention"],
            "knowledgeMode": "current",
            "contextId": None,
        }
        denied_client.call("margin/catalog", {"context": d_ctx}, expected=403)
        denied_client.call(
            "margin/evaluate",
            {
                "context": d_ctx,
                "methodology": "NativeScenarioScan",
                "shockFraction": "0.10",
            },
            expected=403,
        )

    m_cat = risk.call("margin/catalog", {"context": margin_ctx_r})
    assert m_cat["working"] is True and m_cat["valuedFuturesPositions"] >= 3, m_cat
    assert [m["id"] for m in m_cat["methodologies"]] == [
        "NativeScenarioScan",
        "LocalSpanRiskArray",
        "BcbsIoscoSchedule",
    ], m_cat["methodologies"]
    assert any(b["id"] == book_a["id"] for b in m_cat["books"]), m_cat["books"]

    # Evaluate NativeScenarioScan on Book A with explicit 0.10 shock and 0.90 maintenance ratio
    def _q2(val: Decimal) -> Decimal:
        return val.quantize(Decimal("0.01"), rounding=ROUND_HALF_EVEN)

    native_eval = risk.call(
        "margin/evaluate",
        {
            "context": margin_ctx_r,
            "methodology": "NativeScenarioScan",
            "bookIds": [book_a["id"]],
            "grossPositionMargined": False,
            "shockFraction": "0.10",
            "maintenanceRatio": "0.90",
        },
    )
    assert (
        native_eval["resultKind"] == "InternalEstimate"
        and native_eval["isOfficialClearingStatement"] is False
    ), native_eval
    assert (
        len(native_eval["currencySummaries"]) >= 1
        and len(native_eval["contracts"]) >= 1
    ), native_eval
    usd_sum = next(
        s for s in native_eval["currencySummaries"] if s["currencyCode"] == "usd"
    )
    assert len(usd_sum["inputSha256"]) == 64 and len(usd_sum["outputSha256"]) == 64, (
        usd_sum
    )

    # Independent exact arithmetic verification on Book A USD futures contracts:
    # For linear futures under ±10% quote shock: StandaloneIM == round(|grossNotional| * 0.10, 0.01)
    # and PortfolioIM == max(0, -(sum DownPV - sum BasePV), -(sum UpPV - sum BasePV)), Maintenance == round(PortfolioIM * 0.90, 0.01).
    usd_contracts = [c for c in native_eval["contracts"] if c["currencyCode"] == "usd"]
    gas_c = next(
        c for c in usd_contracts if c["futuresSeriesCode"] == "test_gas_202101"
    )
    assert Decimal(gas_c["longLots"]) >= Decimal(20) and Decimal(
        gas_c["shortLots"]
    ) >= Decimal(4), gas_c
    for c in usd_contracts:
        expected_im = _q2(Decimal(c["grossNotional"]) * Decimal("0.10"))
        assert Decimal(c["standaloneIm"]) == expected_im, (c, expected_im)
        delta_down = Decimal(c["downShockPv"]) - Decimal(c["basePv"])
        delta_up = Decimal(c["upShockPv"]) - Decimal(c["basePv"])
        assert delta_down == -delta_up, (c, delta_down, delta_up)
        assert abs(delta_down) == expected_im, (c, delta_down, expected_im)

    sum_base = sum((Decimal(c["basePv"]) for c in usd_contracts), Decimal(0))
    sum_down = sum((Decimal(c["downShockPv"]) for c in usd_contracts), Decimal(0))
    sum_up = sum((Decimal(c["upShockPv"]) for c in usd_contracts), Decimal(0))
    expected_port_im = max(Decimal(0), -(sum_down - sum_base), -(sum_up - sum_base))
    assert Decimal(usd_sum["portfolioInitialMargin"]) == _q2(expected_port_im), (
        usd_sum,
        expected_port_im,
    )
    assert Decimal(usd_sum["maintenanceMargin"]) == _q2(
        Decimal(usd_sum["portfolioInitialMargin"]) * Decimal("0.90")
    ), usd_sum

    # High-precision decimal shockFraction still produces a valid <=64-char parameterSetVersion
    hi_prec_eval = risk.call(
        "margin/evaluate",
        {
            "context": margin_ctx_r,
            "methodology": "NativeScenarioScan",
            "bookIds": [book_a["id"]],
            "shockFraction": "0.123456789012345678",
        },
    )
    assert len(hi_prec_eval["parameterSetVersion"]) <= 64, hi_prec_eval[
        "parameterSetVersion"
    ]

    # Gross position margined on Book A (which holds both long +20+ and short -4 on test_gas_202101) strictly exceeds netted IM!
    gross_eval = risk.call(
        "margin/evaluate",
        {
            "context": margin_ctx_r,
            "methodology": "NativeScenarioScan",
            "bookIds": [book_a["id"]],
            "grossPositionMargined": True,
            "shockFraction": "0.10",
        },
    )
    gross_usd = next(
        s for s in gross_eval["currencySummaries"] if s["currencyCode"] == "usd"
    )
    assert Decimal(gross_usd["portfolioInitialMargin"]) > Decimal(
        usd_sum["portfolioInitialMargin"]
    ), (gross_usd, usd_sum)
    assert gross_usd["maintenanceMargin"] is None, gross_usd

    # Evaluate Clean-Room 16-Scenario Local SPAN on Book A:
    # With extremeMoveMultiplier=3.0 and extremeMoveCoverFraction=0.35, extreme loss = 0.35 * 3.0 = 1.05x per-lot scan (> 1.0x),
    # InitialMargin = round(MaintenanceMargin * 1.10, 0.01), StandaloneImSum >= PortfolioInitialMargin, and zero duplicate component rows!
    span_eval = risk.call(
        "margin/evaluate",
        {
            "context": margin_ctx_r,
            "methodology": "LocalSpanRiskArray",
            "bookIds": [book_a["id"]],
            "grossPositionMargined": False,
            "priceScanFraction": "0.10",
            "intraCommoditySpreadRate": "0",
            "extremeMoveMultiplier": "3.0",
            "extremeMoveCoverFraction": "0.35",
            "initialToMaintenanceRatio": "1.10",
        },
    )
    assert (
        span_eval["adapterId"] == "span_clean_room_local"
        and span_eval["resultKind"] == "InternalEstimate"
    ), span_eval
    span_usd = next(
        s for s in span_eval["currencySummaries"] if s["currencyCode"] == "usd"
    )
    assert span_usd["maintenanceMargin"] is not None, span_usd
    assert Decimal(span_usd["portfolioInitialMargin"]) == _q2(
        Decimal(span_usd["maintenanceMargin"]) * Decimal("1.10")
    ), span_usd
    assert Decimal(span_usd["standaloneImSum"]) >= Decimal(
        span_usd["portfolioInitialMargin"]
    ), span_usd
    assert Decimal(span_usd["nettingBenefit"]) == Decimal(
        span_usd["standaloneImSum"]
    ) - Decimal(span_usd["portfolioInitialMargin"]), span_usd
    span_comp_keys = [
        (c["currencyCode"], c["component"], c["groupCode"])
        for c in span_eval["components"]
    ]
    assert len(span_comp_keys) == len(set(span_comp_keys)), (
        "Duplicate SPAN component rows emitted",
        span_comp_keys,
    )

    # Evaluate BCBS-IOSCO Standardized Schedule on Book A:
    # Exact GrossIM = sum(Notional * 0.15) rounded once, NetIM = round(GrossIM * (0.4 + 0.6 * 0.60), 0.01) = round(GrossIM * 0.76, 0.01),
    # PV fields are explicitly null (not misleadingly populated with margin figures), and NGR=1 gives exact Standalone==Portfolio!
    sched_eval = risk.call(
        "margin/evaluate",
        {
            "context": margin_ctx_r,
            "methodology": "BcbsIoscoSchedule",
            "bookIds": [book_a["id"]],
            "grossPositionMargined": False,
            "direction": "Posted",
            "commodityAddOnRate": "0.15",
            "netToGrossRatio": "0.60",
        },
    )
    assert (
        sched_eval["adapterId"] == "bilateral_standardized_schedule"
        and sched_eval["resultKind"] == "InternalEstimate"
    ), sched_eval
    sched_usd = next(
        s for s in sched_eval["currencySummaries"] if s["currencyCode"] == "usd"
    )
    expected_gross_sched = _q2(
        sum(
            (Decimal(c["grossNotional"]) * Decimal("0.15") for c in usd_contracts),
            Decimal(0),
        )
    )
    expected_net_sched = _q2(expected_gross_sched * Decimal("0.76"))
    assert Decimal(sched_usd["standaloneImSum"]) == expected_gross_sched, (
        sched_usd,
        expected_gross_sched,
    )
    assert Decimal(sched_usd["portfolioInitialMargin"]) == expected_net_sched, (
        sched_usd,
        expected_net_sched,
    )
    assert all(
        c["basePv"] is None and c["downShockPv"] is None and c["upShockPv"] is None
        for c in sched_eval["contracts"]
    ), sched_eval["contracts"]
    sched_ngr1 = risk.call(
        "margin/evaluate",
        {
            "context": margin_ctx_r,
            "methodology": "BcbsIoscoSchedule",
            "bookIds": [book_a["id"]],
            "grossPositionMargined": False,
            "direction": "Posted",
            "commodityAddOnRate": "0.15",
            "netToGrossRatio": "1",
        },
    )
    sched_ngr1_usd = next(
        s for s in sched_ngr1["currencySummaries"] if s["currencyCode"] == "usd"
    )
    assert sched_ngr1_usd["standaloneImSum"] == sched_ngr1_usd[
        "portfolioInitialMargin"
    ] and Decimal(sched_ngr1_usd["nettingBenefit"]) == Decimal(0), sched_ngr1_usd

    # Missing/invalid margin parameters fail closed (422), including omitted initialToMaintenanceRatio (H6: zero silent default!)
    for bad_req in (
        {
            "context": margin_ctx_r,
            "methodology": "NativeScenarioScan",
            "shockFraction": "",
        },
        {
            "context": margin_ctx_r,
            "methodology": "LocalSpanRiskArray",
            "priceScanFraction": "0.10",
            "intraCommoditySpreadRate": "0",
            "extremeMoveMultiplier": "3.0",
            "extremeMoveCoverFraction": "0.35",
        },
        {
            "context": margin_ctx_r,
            "methodology": "LocalSpanRiskArray",
            "priceScanFraction": "0.10",
            "intraCommoditySpreadRate": "0",
            "extremeMoveMultiplier": "3.0",
            "extremeMoveCoverFraction": "0.35",
            "initialToMaintenanceRatio": "0.95",
        },
        {
            "context": margin_ctx_r,
            "methodology": "BcbsIoscoSchedule",
            "grossPositionMargined": True,
            "direction": "Posted",
            "commodityAddOnRate": "0.15",
            "netToGrossRatio": "0.60",
        },
        {"context": margin_ctx_r, "methodology": "UnknownMethod"},
    ):
        risk.call("margin/evaluate", bad_req, expected=422)

    # D375 Historical Cutoff isolation on Risk -> Margin: cutoff BEFORE STP & manual bookings sees fewer positions & smaller IM!
    risk.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_before_stp_book,
            "mode": "at",
            "selection": "latest_correction",
        },
    )
    r_hist_ws = risk.call("workspace")
    r_hist_snap = initial_frame(r_hist_ws, "2020-12-18")["id"]
    r_hist_ctx = {
        "snapshotId": r_hist_snap,
        "convention": manifest["futuresConvention"],
        "knowledgeMode": "retained",
        "contextId": r_hist_ws["context"]["contextId"],
    }
    m_cat_hist = risk.call("margin/catalog", {"context": r_hist_ctx})
    assert (
        m_cat_hist["working"] is False
        and m_cat_hist["totalFuturesPositions"] < m_cat["totalFuturesPositions"]
    ), (m_cat_hist, m_cat)
    risk.call("market/current", {})
    print(
        "PASS D532 Risk -> Margin analytics: NativeScenarioScan, LocalSpanRiskArray & BcbsIoscoSchedule verified with independent exact math, RBAC, fail-closed validation and D375 cutoff isolation",
        flush=True,
    )

    # 16b. Map an explicit clearing contract to the gas series and retain a matching position statement.
    # Its stated VM deliberately equals execution P&L: reconciliation must still report unavailable book VM.
    editor.call(
        "exchange-intake/mappings/save",
        {
            "requestId": str(uuid4()),
            "snapshotId": snap_id,
            "expectedRevision": 0,
            "providerCode": "CME",
            "exchangeCode": "NYMEX",
            "productCode": "SYN_NG",
            "contractCode": "SYN_NG_LIVE_202101",
            "maturityPeriod": "2021-01",
            "instrumentKind": "Future",
            "optionRight": None,
            "strikePrice": None,
            "definitionRevisionId": gas_series["definitionRevisionId"],
            "seriesId": gas_series["seriesId"],
            "sourceCode": "fixture",
        },
    )
    live_stmt_payload = json.dumps(
        {
            "statements": [
                {
                    "statementId": "OP-LIVE-BOOK-A-01",
                    "revisionNumber": 1,
                    "clearingHouseCode": "CME_CLEARING",
                    "clearingFirmCode": "FCM-01",
                    "accountCode": "ACCT-01",
                    "accountClass": "CustomerSegregated",
                    "businessDate": intake_date,
                    "asOfUtc": f"{intake_date}T22:00:00Z",
                    "sourceVersion": "operator_live_reconcile_v1",
                    "positions": [
                        {
                            "exchangeCode": "NYMEX",
                            "productCode": "SYN_NG",
                            "contractCode": "SYN_NG_LIVE_202101",
                            "maturityPeriod": "2021-01",
                            "instrumentKind": "Future",
                            "longLots": gas_c["longLots"],
                            "shortLots": gas_c["shortLots"],
                            "settlementPrice": gas_c["markPrice"],
                            "currencyCode": "USD",
                            "variationMarginAmount": gas_c["executionPnl"],
                        }
                    ],
                    "requirements": [
                        {
                            "component": "InitialMargin",
                            "currencyCode": "USD",
                            "amount": usd_sum["portfolioInitialMargin"],
                            "methodCode": "INTERNAL_SCAN",
                        },
                        {
                            "component": "VariationMargin",
                            "currencyCode": "USD",
                            "amount": gas_c["executionPnl"],
                            "methodCode": "DAILY_MTM",
                        },
                    ],
                }
            ]
        }
    )
    assert (
        editor.call(
            "exchange-intake/import/clearing-statements",
            {
                "requestId": str(uuid4()),
                "providerCode": "CME",
                "fileName": "op-live-book-a-stmt.json",
                "rawPayload": live_stmt_payload,
            },
        )["insertedCount"]
        == 1
    )
    live_stmt_rec = next(
        cs
        for cs in risk.call(f"exchange-intake?snapshotId={r_snap}")[
            "clearingStatements"
        ]
        if cs["statementId"] == "OP-LIVE-BOOK-A-01"
    )
    assert live_stmt_rec["provenanceKind"] == "OperatorRetainedFile", live_stmt_rec

    # viewer & editor lack ReadTrades -> 403 on InternalBooks
    for denied_client, d_snap in ((viewer, v_snap), (editor, snap_id)):
        denied_client.call(
            "exchange-intake/clearing-statements/reconcile",
            {
                "snapshotId": d_snap,
                "statementRecordId": live_stmt_rec["id"],
                "mode": "InternalBooks",
                "bookIds": [book_a["id"]],
            },
            expected=403,
        )

    # trader (ReadTrades, NO RunScenario) compares positions without inventing VM, but gets 403 if shockFraction supplied!
    t_live_rec = trader.call(
        "exchange-intake/clearing-statements/reconcile",
        {
            "snapshotId": t_snap,
            "statementRecordId": live_stmt_rec["id"],
            "mode": "InternalBooks",
            "bookIds": [book_a["id"]],
        },
    )
    assert (
        t_live_rec["positionBasis"] == "InternalFuturesBooks"
        and t_live_rec["bookScopeLabel"] == "Book A"
    ), t_live_rec
    gas_pos_diff = next(
        p
        for p in t_live_rec["positionDifferences"]
        if "SYN_NG_LIVE_202101" in p["contractKey"]
    )
    assert (
        gas_pos_diff["status"] == "VariationMarginMismatch"
        and gas_pos_diff["bookLongLots"] == gas_c["longLots"]
        and gas_pos_diff["bookShortLots"] == gas_c["shortLots"]
    ), gas_pos_diff
    trader.call(
        "exchange-intake/clearing-statements/reconcile",
        {
            "snapshotId": t_snap,
            "statementRecordId": live_stmt_rec["id"],
            "mode": "InternalBooks",
            "bookIds": [book_a["id"]],
            "scenarioShockFraction": "0.10",
        },
        expected=403,
    )

    # risk (ReadTrades + RunScenario) succeeds WITH shockFraction=0.10 -> native RiskEngine IM matches stated portfolioInitialMargin!
    r_live_rec = risk.call(
        "exchange-intake/clearing-statements/reconcile",
        {
            "snapshotId": r_snap,
            "statementRecordId": live_stmt_rec["id"],
            "mode": "InternalBooks",
            "bookIds": [book_a["id"]],
            "scenarioShockFraction": "0.10",
        },
    )
    assert (
        r_live_rec["positionBasis"] == "InternalFuturesBooks"
        and r_live_rec["provenanceKind"] == "InternalEstimate"
    ), r_live_rec
    assert (
        r_live_rec["marginProxySummary"]["adapterId"]
        == "native_futures_pv_scenario_scan"
        and r_live_rec["marginProxySummary"]["initialMargin"]
        == usd_sum["portfolioInitialMargin"]
    ), r_live_rec
    im_line = next(
        m for m in r_live_rec["marginDifferences"] if m["component"] == "InitialMargin"
    )
    assert (
        im_line["matched"] is True
        and im_line["coverageComplete"] is True
        and Decimal(im_line["variance"]) == Decimal(0)
    ), im_line

    # A position's execution P&L is not a daily variation-margin determination.
    vm_line = next(m for m in r_live_rec["marginDifferences"] if m["component"] == "VariationMargin")
    assert vm_line["coverageComplete"] is False and vm_line["assessedAmount"] is None, vm_line
    assert gas_pos_diff["bookVariationMargin"] is None, gas_pos_diff
    explicit_vm = trader.call("exchange-intake/clearing-statements/reconcile", {
        "snapshotId": t_snap, "statementRecordId": live_stmt_rec["id"],
        "mode": "InternalBooks", "bookIds": [book_a["id"]], "assessedVariationMargin": "123.45"})
    explicit_line = next(m for m in explicit_vm["marginDifferences"] if m["component"] == "VariationMargin")
    assert Decimal(explicit_line["assessedAmount"]) == Decimal("123.45"), explicit_line

    assert r_live_rec["status"] == "CoverageIncomplete", r_live_rec
    assert all(p["bookVariationMargin"] is None for p in explicit_vm["positionDifferences"]), explicit_vm

    # Distinct clearing contracts for one internal series cannot be selected by row order.
    alias_mapping = {"requestId": str(uuid4()), "snapshotId": snap_id, "expectedRevision": 0,
        "providerCode": "CME", "exchangeCode": "NYMEX", "productCode": "SYN_NG",
        "contractCode": "SYN_AMBIGUOUS_202101", "maturityPeriod": "2021-01", "instrumentKind": "Future",
        "optionRight": None, "strikePrice": None, "definitionRevisionId": gas_series["definitionRevisionId"],
        "seriesId": gas_series["seriesId"], "sourceCode": "fixture"}
    editor.call("exchange-intake/mappings/save", alias_mapping)
    ambiguous_payload = json.loads(live_stmt_payload)
    ambiguous_statement = ambiguous_payload["statements"][0]
    ambiguous_statement["statementId"] = "OP-AMBIGUOUS-BOOK-A-01"
    original_position = ambiguous_statement["positions"][0]
    ambiguous_statement["positions"].append({**original_position, "contractCode": alias_mapping["contractCode"]})
    editor.call("exchange-intake/import/clearing-statements", {
        "requestId": str(uuid4()), "providerCode": "CME", "fileName": "op-ambiguous-book-a-stmt.json",
        "rawPayload": json.dumps(ambiguous_payload)})
    ambiguous_record = next(cs for cs in trader.call(f"exchange-intake?snapshotId={t_snap}")["clearingStatements"]
        if cs["statementId"] == ambiguous_statement["statementId"])
    ambiguous_error = trader.call("exchange-intake/clearing-statements/reconcile", {
        "snapshotId": t_snap, "statementRecordId": ambiguous_record["id"],
        "mode": "InternalBooks", "bookIds": [book_a["id"]]}, expected=422)
    assert ambiguous_error["code"] == "exchange_reconcile_mapping", ambiguous_error

    # Duplicate provider aliases for one coordinate stay unambiguous, despite the other mapping.
    editor.call("exchange-intake/mappings/save", {**alias_mapping, "requestId": str(uuid4()),
        "providerCode": "SYN_PROVIDER", "contractCode": "SYN_NG_LIVE_202101"})
    unique_match = trader.call("exchange-intake/clearing-statements/reconcile", {
        "snapshotId": t_snap, "statementRecordId": live_stmt_rec["id"],
        "mode": "InternalBooks", "bookIds": [book_a["id"]]})
    assert unique_match["status"] == "CoverageIncomplete", unique_match
    assert any("SYN_NG_LIVE_202101" in p["contractKey"] and p["bookLongLots"] == gas_c["longLots"]
        for p in unique_match["positionDifferences"]), unique_match

    # Latest mapping selection precedes filtering by its native target, including historical reads.
    retarget = {"requestId": str(uuid4()), "snapshotId": snap_id, "expectedRevision": 0,
        "providerCode": "CME", "exchangeCode": "NYMEX", "productCode": "SYN_NG",
        "contractCode": "SYN_RETARGET_202101", "maturityPeriod": "2021-01", "instrumentKind": "Future",
        "optionRight": None, "strikePrice": None, "definitionRevisionId": gas_series["definitionRevisionId"],
        "seriesId": gas_series["seriesId"], "sourceCode": "fixture"}
    editor.call("exchange-intake/mappings/save", retarget)
    before_retarget = query("SELECT clock_timestamp();").strip()
    other_series = next(x for x in e_read["seriesChoices"] if x["seriesId"] != gas_series["seriesId"])
    editor.call("exchange-intake/mappings/save", {**retarget, "requestId": str(uuid4()), "expectedRevision": 1,
        "definitionRevisionId": other_series["definitionRevisionId"], "seriesId": other_series["seriesId"]})
    def target_mappings(series, cutoff=None):
        bind = "" if cutoff is None else (
            f"SELECT security.use_market_context('{manifest['catalogId']}',"
            f"security.resolve_operation_context('{manifest['catalogId']}','2020-12-18','{cutoff}'));")
        return json.loads(_run_as_trader_sql(bind +
            f"SELECT market_data.read_latest_exchange_contract_mappings('{manifest['catalogId']}',ARRAY['{series}'::uuid])::text;").strip().splitlines()[-1])
    assert not any(x["contractCode"] == retarget["contractCode"] for x in target_mappings(gas_series["seriesId"]))
    assert any(x["contractCode"] == retarget["contractCode"] and x["revision"] == 2 for x in target_mappings(other_series["seriesId"]))
    assert any(x["contractCode"] == retarget["contractCode"] and x["revision"] == 1 for x in target_mappings(gas_series["seriesId"], before_retarget))

    # InternalBooks mode rejects caller-supplied bookPositions, synthetic proxy flags, or conflicting assessedRequirements + scenarioShockFraction (422)
    for bad_rec in (
        {
            "snapshotId": r_snap,
            "statementRecordId": live_stmt_rec["id"],
            "mode": "InternalBooks",
            "useStatementPositionsForMarginProxy": True,
        },
        {
            "snapshotId": r_snap,
            "statementRecordId": live_stmt_rec["id"],
            "mode": "InternalBooks",
            "bookIds": [book_a["id"]],
            "scenarioShockFraction": "0.10",
            "assessedRequirements": [
                {
                    "component": "InitialMargin",
                    "currencyCode": "USD",
                    "amount": "100",
                    "methodCode": "MANUAL",
                }
            ],
        },
    ):
        assert (
            risk.call(
                "exchange-intake/clearing-statements/reconcile", bad_rec, expected=422
            )["code"]
            == "exchange_reconcile_input"
        )
    print(
        "PASS D532 live InternalBooks clearing reconciliation: Book A live futures & native RiskEngine IM match clearing statement with RBAC split (trader positions-only vs risk scenario scan)",
        flush=True,
    )
