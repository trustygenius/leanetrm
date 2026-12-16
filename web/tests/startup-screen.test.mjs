import test from 'node:test';
import assert from 'node:assert/strict';
import {
  createStartupTracker,
  formatStartupDuration,
  formatStartupElapsed,
  pageDocumentTitle,
  registerPageNames,
  startupPageName,
} from '../dist/startup-screen.js';
import {ppaPageNames} from '../dist/ppa-side-label.js';

test('startup duration and elapsed formatters stay concise and readable', () => {
  assert.equal(formatStartupDuration(0), '0 ms');
  assert.equal(formatStartupDuration(84.4), '84 ms');
  assert.equal(formatStartupDuration(999), '999 ms');
  assert.equal(formatStartupDuration(1000), '1.0 s');
  assert.equal(formatStartupDuration(2360), '2.4 s');
  assert.equal(formatStartupElapsed(0), '0.0 s');
  assert.equal(formatStartupElapsed(450), '0.5 s');
  assert.equal(formatStartupElapsed(12400), '12.4 s');
});

test('startupPageName maps internal page keys to plain domain titles', () => {
  assert.equal(startupPageName('futures'), 'Blotter');
  assert.equal(startupPageName('market'), 'Curves & prices');
  assert.equal(startupPageName('dashboard'), 'Dashboard');
  assert.equal(startupPageName('admin'), 'Users & access');
  assert.equal(startupPageName('ai'), 'AI');
  assert.equal(startupPageName('risk'), 'Risk');
  assert.equal(startupPageName('end-of-day'), 'End of day');
  assert.equal(startupPageName('physical-operations'), 'Trade deliveries');
  assert.equal(startupPageName('no-access'), 'Workspace access');
});

test('market-reader startup advances monotonically through every real stage with timings', () => {
  let clock = 120;
  const tracker = createStartupTracker({now: () => clock});
  tracker.begin();
  const s1 = tracker.snapshot();
  assert.equal(s1.state, 'loading');
  assert.ok(s1.percent > 0 && s1.percent < 30, `unexpected starting percent: ${s1.percent}`);
  assert.equal(s1.steps[0].id, 'modules');
  assert.equal(s1.steps[0].state, 'done');
  assert.equal(s1.steps[0].durationMs, 120);
  assert.equal(s1.steps[1].id, 'session');
  assert.equal(s1.steps[1].state, 'active');

  clock = 310;
  tracker.finishStep('session', 'Private pilot · 14 permissions');
  tracker.configureMarket(true);
  tracker.startStep('preferences', 'Loading display preferences and perspectives…');
  const s2 = tracker.snapshot();
  assert.ok(s2.percent > s1.percent);
  assert.deepEqual(s2.steps.map(s => s.id), ['modules', 'session', 'preferences', 'market', 'context', 'workspace']);
  assert.equal(s2.steps.find(s => s.id === 'session').durationMs, 190);
  assert.equal(s2.steps.find(s => s.id === 'session').detail, 'Private pilot · 14 permissions');

  clock = 460;
  tracker.finishStep('preferences', 'America/New_York');
  tracker.startStep('market', 'Loading market curves and close conventions…');
  const s3 = tracker.snapshot();
  assert.ok(s3.percent > s2.percent);

  clock = 920;
  tracker.finishStep('market', '29 curves · 2 close conventions');
  tracker.startStep('context', 'Selecting latest market close and knowledge cutoff…');
  const s4 = tracker.snapshot();
  assert.ok(s4.percent > s3.percent);

  clock = 1150;
  tracker.finishStep('context', '2026-12-07 · New York close');
  tracker.startStep('workspace', 'Opening Blotter…', {detail: 'Blotter'});
  const s5 = tracker.snapshot();
  assert.ok(s5.percent > s4.percent && s5.percent < 95);

  clock = 1400;
  tracker.updateStatus('Loading Blotter directory and saved views…', {subProgress: 0.75});
  const s6 = tracker.snapshot();
  assert.ok(s6.percent > s5.percent && s6.percent < 100);

  clock = 1850;
  tracker.complete('Workspace ready.');
  const done = tracker.snapshot();
  assert.equal(done.state, 'ready');
  assert.equal(done.percent, 100);
  assert.equal(done.elapsedMs, 1850);
  assert.ok(done.steps.every(s => s.state === 'done'));

  // Late updates after completion cannot reopen or regress startup state.
  clock = 5000;
  tracker.startStep('workspace', 'Late update');
  tracker.fail('Late error');
  assert.equal(tracker.snapshot().state, 'ready');
  assert.equal(tracker.snapshot().elapsedMs, 1850);
});

test('admin-only startup omits market stages and scales monotonically to 100%', () => {
  let clock = 80;
  const tracker = createStartupTracker({now: () => clock});
  tracker.begin();
  const p1 = tracker.snapshot().percent;

  clock = 240;
  tracker.finishStep('session', 'Private pilot · 3 permissions');
  tracker.configureMarket(false);
  tracker.startStep('preferences', 'Loading display preferences and perspectives…');
  const s2 = tracker.snapshot();
  assert.deepEqual(s2.steps.map(s => s.id), ['modules', 'session', 'preferences', 'workspace']);
  assert.ok(s2.percent > p1);

  clock = 390;
  tracker.finishStep('preferences', 'UTC');
  tracker.startStep('workspace', 'Opening Users & access…', {detail: 'Users & access'});
  const s3 = tracker.snapshot();
  assert.ok(s3.percent > s2.percent && s3.percent < 100);

  clock = 640;
  tracker.complete();
  assert.equal(tracker.snapshot().percent, 100);
  assert.equal(tracker.snapshot().state, 'ready');
});

test('startup failure marks only the active step failed, preserves completed history, and freezes elapsed time', () => {
  let clock = 50;
  const tracker = createStartupTracker({now: () => clock});
  tracker.begin();
  clock = 200;
  tracker.finishStep('session', 'Synthetic preview · 8 permissions');
  tracker.configureMarket(true);
  tracker.startStep('preferences', 'Loading display preferences and perspectives…');
  clock = 350;
  tracker.finishStep('preferences', 'UTC');
  tracker.startStep('market', 'Loading market curves and close conventions…');
  clock = 700;
  tracker.fail('The market catalog is missing or inconsistent. Refresh and try again.');

  const failed = tracker.snapshot();
  assert.equal(failed.state, 'failed');
  assert.equal(failed.error, 'The market catalog is missing or inconsistent. Refresh and try again.');
  assert.equal(failed.elapsedMs, 700);
  assert.equal(failed.steps.find(s => s.id === 'modules').state, 'done');
  assert.equal(failed.steps.find(s => s.id === 'session').state, 'done');
  assert.equal(failed.steps.find(s => s.id === 'preferences').state, 'done');
  assert.equal(failed.steps.find(s => s.id === 'market').state, 'failed');
  assert.equal(failed.steps.find(s => s.id === 'market').durationMs, 350);
  assert.equal(failed.steps.find(s => s.id === 'context').state, 'pending');

  clock = 2500;
  assert.equal(tracker.snapshot().elapsedMs, 700);
});

test('pageDocumentTitle names the open page in the browser tab', () => {
  assert.equal(pageDocumentTitle('futures'), 'Blotter · LeanETRM');
  assert.equal(pageDocumentTitle('market'), 'Curves & prices · LeanETRM');
});

test('a product module names its own page, and a page is named once', () => {
  assert.equal(pageDocumentTitle('ppa'), 'LeanETRM');
  registerPageNames(ppaPageNames);
  assert.equal(pageDocumentTitle('ppa'), 'PPA bookings · LeanETRM');
  assert.equal(startupPageName('ppa'), 'PPA bookings');
  assert.throws(() => registerPageNames(ppaPageNames), /already has a name: ppa/);
  assert.throws(() => registerPageNames({'market': 'Other'}), /already has a name: market/);
  assert.equal(pageDocumentTitle('market'), 'Curves & prices · LeanETRM');
});

test('pageDocumentTitle names no page it does not know', () => {
  assert.equal(pageDocumentTitle('not-a-page'), 'LeanETRM');
});
