"""Exercise the synthetic exchange margin flow in a newly created preview."""
from concurrent.futures import ThreadPoolExecutor

from preview_client import PreviewClient


def run_checks(url, query, manifest):
    endpoint = 'synthetic-exchange-margin'
    baseline = PreviewClient(url)
    baseline.bootstrap()
    baseline.call('profile', {'profile': 'editor'})
    baseline.call(endpoint, expected=404)

    viewer = PreviewClient(url, 'exchange')
    viewer.bootstrap()
    viewer.call('profile', {'profile': 'viewer'})
    opening = viewer.call(endpoint)
    assert opening['rows'] == [] and not opening['canImport'], opening
    viewer.call(endpoint + '/import', {'venue': 'cme', 'revision': 'original'}, expected=403)

    def editor():
        client = PreviewClient(url, 'exchange')
        client.bootstrap()
        client.call('profile', {'profile': 'editor'})
        assert client.call(endpoint)['canImport']
        return client

    client = editor()
    client.call(endpoint + '/import', {'venue': 'cme', 'revision': 'corrected'}, expected=422)
    client.call(endpoint + '/import', {'venue': 'unknown', 'revision': 'original'}, expected=422)
    original = {'venue': 'cme', 'revision': 'original'}
    other = editor()
    with ThreadPoolExecutor(max_workers=2) as pool:
        reads = list(pool.map(lambda actor: actor.call(endpoint + '/import', original), [client, other]))
    assert reads[0]['rows'] == reads[1]['rows'] and len(reads[0]['rows']) == 1, reads
    retained_original = reads[0]['rows'][0]
    assert retained_original['price'] == '80' and retained_original['margin'] == '160'

    for venue, revision in (('cme', 'corrected'), ('ice', 'original'), ('ice', 'corrected')):
        client.call(endpoint + '/import', {'venue': venue, 'revision': revision})
    state = viewer.call(endpoint)
    assert state['rows'][0] == retained_original
    assert [(r['venue'], r['revision'], r['price'], r['margin'], r['marginChange']) for r in state['rows']] == [
        ('cme', 'original', '80', '160', None), ('cme', 'corrected', '84', '168', '8'),
        ('ice', 'original', '50', '75', None), ('ice', 'corrected', '55', '82.5', '7.5'),
    ], state
    assert state['rows'][1]['replaces'] == retained_original['sourceRevision']
    assert state['rows'][1]['knownAt'] > retained_original['knownAt']
    assert client.call(endpoint + '/import', original)['rows'] == state['rows']
    assert query(f"SELECT count(*) FROM preview_exchange.settlement_imports WHERE catalog_id='{manifest['catalogId']}'").strip() == '4'
    print('PASS synthetic exchange imports: workspace isolation, read-only profiles, concurrent replay, retained revisions and exact margin change.', flush=True)
