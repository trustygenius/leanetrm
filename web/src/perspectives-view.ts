import type {DeskId} from './navigation-groups.js';
import {PendingCommand} from './pending-command.js';
import {
  activePerspective,
  clonePresetToDraft,
  firstAvailableLanding,
  formatUnavailableReason,
  pageLabelForDesk,
  parseSelectValue,
  presetLabel,
  reconcileLanding,
  schedulingDeskLabels,
  visibleGroupsForPerspective,
  type ActivePerspective,
  type PerspectiveCatalog,
  type PerspectiveDefinition,
  type PerspectiveGroup,
  type PerspectiveLanding,
  type PersonalPerspective,
} from './perspectives-model.js';

type Api = <T>(path: string, body?: unknown) => Promise<T>;

export type PerspectiveUiState = {
  page: string;
  entering: boolean;
  blotterView: string | null;
  riskView: string;
  facilityView: string;
  inReference: boolean;
};

const knownRejections = new Set([
  'perspective_invalid',
  'perspective_conflict',
  'perspective_name_conflict',
  'perspective_request_conflict',
  'perspective_limit',
  'access_denied',
  'request_format',
  'request_too_large',
  'request_token',
]);

type EditorDraft = {
  id: string | null;
  version: string | null;
  name: string;
  basePreset: string | null;
  schedulingDesk: DeskId | null;
  landing: PerspectiveLanding | null;
  groups: PerspectiveGroup[];
  activate: boolean;
  unavailableEntries: PersonalPerspective['unavailableEntries'];
};

export function setupPerspectives(o: {
  api: Api;
  act: (work: () => Promise<void>) => Promise<void>;
  busy: () => boolean;
  mayLeave: () => Promise<boolean>;
  openPage: (id: string, schedulingDesk: DeskId | null, confirmed?: boolean) => Promise<void>;
  openBlotterView: (name: string, confirmed?: boolean) => Promise<void>;
  currentState: () => PerspectiveUiState;
  onLayoutChanged?: () => void;
  onPendingChanged?: () => void;
}) {
  const bar = document.getElementById('perspective-bar') as HTMLElement;
  const selectEl = document.getElementById('perspective-select') as HTMLSelectElement;
  const manageBtn = document.getElementById('perspective-manage') as HTMLButtonElement;
  const noteEl = document.getElementById('perspective-note') as HTMLElement;
  const curatedMenus = document.getElementById('perspective-menus') as HTMLElement;
  const defaultMenus = document.getElementById('sidebar-menus') as HTMLElement;
  const sidebarToggle = document.getElementById('sidebar-toggle') as HTMLElement | null;
  const dialog = document.getElementById('perspective-dialog') as HTMLDialogElement;

  let catalog: PerspectiveCatalog | null = null;
  let current: ActivePerspective | null = null;
  let draft: EditorDraft | null = null;
  let confirmingDelete = false;
  let editorError = '';
  let editorStatus = '';
  let editorSaving = false;
  let awaitingLeave = false;
  let generation = 0;
  let catalogGeneration = 0;
  const pending = new PendingCommand(code => !!code && knownRejections.has(code));

  function cloneIconForPage(pageId: string): HTMLElement {
    const icon = document.createElement('span');
    icon.className = 'nav-icon';
    icon.setAttribute('aria-hidden', 'true');
    const sourceHost = pageId === 'reference'
      ? document.getElementById('reference-area-curves')
      : document.getElementById(`nav-${pageId}`);
    const source = sourceHost?.querySelector('.nav-icon');
    if (source) {
      for (const child of source.childNodes) icon.append(child.cloneNode(true));
    } else {
      icon.textContent = '•';
    }
    return icon;
  }

  function isAllMode(): boolean {
    return !current || (current.kind === 'preset' && current.code === 'all');
  }

  function currentSelectValue(): string {
    if (!catalog) return 'preset:all';
    if (!current || (current.kind === 'preset' && current.code === 'all')) return 'preset:all';
    return current.kind === 'personal' ? `personal:${current.id}` : `preset:${current.code}`;
  }

  function syncAriaControls() {
    sidebarToggle?.setAttribute('aria-controls', curatedMenus.hidden ? 'sidebar-menus' : 'perspective-menus');
  }

  function renderSwitcher() {
    if (!catalog || catalog.presets.length === 0) {
      bar.hidden = true;
      curatedMenus.hidden = true;
      defaultMenus.hidden = false;
      syncAriaControls();
      return;
    }
    bar.hidden = false;
    selectEl.replaceChildren();
    const builtInGroup = document.createElement('optgroup');
    builtInGroup.label = 'Built-in';
    for (const preset of catalog.presets) {
      builtInGroup.append(new Option(preset.name, `preset:${preset.code}`));
    }
    selectEl.append(builtInGroup);
    if (catalog.perspectives.length > 0) {
      const personalGroup = document.createElement('optgroup');
      personalGroup.label = 'Personal';
      for (const item of catalog.perspectives) {
        personalGroup.append(new Option(item.definition.name, `personal:${item.id}`));
      }
      selectEl.append(personalGroup);
    }
    selectEl.value = currentSelectValue();
    const notice = current?.unavailableNotice ?? null;
    noteEl.textContent = notice ?? '';
    noteEl.hidden = !notice;
  }

  function renderMenus() {
    if (!catalog || !current || isAllMode()) {
      defaultMenus.hidden = false;
      curatedMenus.hidden = true;
      curatedMenus.replaceChildren();
      syncAriaControls();
      o.onLayoutChanged?.();
      return;
    }
    defaultMenus.hidden = true;
    curatedMenus.hidden = false;
    syncAriaControls();
    const groups = visibleGroupsForPerspective(current, catalog);
    const desk = current.schedulingDesk;
    if (groups.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'perspective-empty';
      const msg = document.createElement('p');
      msg.textContent = 'No entries in this perspective are currently available.';
      const reset = document.createElement('button');
      reset.type = 'button';
      reset.className = 'secondary';
      reset.textContent = 'Switch to All';
      reset.onclick = () => void switchTo('preset:all');
      empty.append(msg, reset);
      curatedMenus.replaceChildren(empty);
      o.onLayoutChanged?.();
      return;
    }
    const collapsed = document.body.classList.contains('sidebar-collapsed');
    curatedMenus.replaceChildren(
      ...groups.map(group => {
        const details = document.createElement('details');
        details.className = 'nav-group';
        details.open = true;
        const summary = document.createElement('summary');
        summary.textContent = group.label;
        summary.hidden = collapsed;
        const nav = document.createElement('nav');
        nav.setAttribute('aria-label', group.label);
        for (const entry of group.entries) {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = entry.kind === 'blotter_view' ? 'nav-item nav-view' : 'nav-item';
          btn.disabled = o.busy();
          if (entry.kind === 'page') {
            btn.dataset.perspectivePage = entry.id;
            btn.title = entry.label;
            btn.setAttribute('aria-label', entry.label);
            const label = document.createElement('span');
            label.className = 'nav-text';
            label.textContent = entry.label;
            btn.append(cloneIconForPage(entry.id), label);
            btn.onclick = () => void o.openPage(entry.id, desk);
          } else {
            btn.dataset.perspectiveBlotterView = entry.name;
            btn.title = `Blotter view · ${entry.label}`;
            btn.setAttribute('aria-label', btn.title);
            const icon = document.createElement('span');
            icon.className = 'nav-icon';
            icon.setAttribute('aria-hidden', 'true');
            icon.textContent = '▤';
            const label = document.createElement('span');
            label.className = 'nav-text';
            label.textContent = entry.label;
            btn.append(icon, label);
            btn.onclick = () => void o.openBlotterView(entry.name);
          }
          nav.append(btn);
        }
        details.append(summary, nav);
        return details;
      }),
    );
    syncActive();
    o.onLayoutChanged?.();
  }

  function syncActive() {
    if (curatedMenus.hidden) return;
    const state = o.currentState();
    for (const btn of curatedMenus.querySelectorAll<HTMLButtonElement>('button.nav-item')) {
      btn.disabled = o.busy();
      if (btn.dataset.perspectivePage) {
        const pid = btn.dataset.perspectivePage;
        const active =
          pid === 'new-trade'
            ? state.page === 'futures' && state.entering
            : pid === 'futures'
              ? state.page === 'futures' && !state.entering && state.blotterView === null
              : pid === 'reference'
                ? state.inReference
                : pid === 'risk' || pid.startsWith('risk-')
                  ? state.page === 'risk' && state.riskView === pid
                  : pid === 'facilities' || pid.startsWith('facilities-')
                    ? state.page === 'facilities' && state.facilityView === pid
                    : state.page === pid;
        btn.classList.toggle('active', active);
      } else if (btn.dataset.perspectiveBlotterView) {
        btn.classList.toggle(
          'active',
          state.page === 'futures' && !state.entering && state.blotterView === btn.dataset.perspectiveBlotterView,
        );
      }
    }
  }

  function sync() {
    const disabled = o.busy();
    selectEl.disabled = disabled;
    manageBtn.disabled = disabled;
    syncActive();
    if (!curatedMenus.hidden) {
      const collapsed = document.body.classList.contains('sidebar-collapsed');
      for (const details of curatedMenus.querySelectorAll<HTMLDetailsElement>('details.nav-group')) {
        if (collapsed) details.open = true;
        const summary = details.querySelector<HTMLElement>(':scope > summary');
        if (summary) summary.hidden = collapsed;
      }
    }
  }

  async function openLandingIfNeeded(next: ActivePerspective, confirmed: boolean): Promise<boolean> {
    if (!catalog) return false;
    if (next.kind === 'preset' && next.code === 'all') return false;
    const landing = firstAvailableLanding(next, catalog);
    if (!landing) return false;
    if (landing.kind === 'page') {
      await o.openPage(landing.target, next.schedulingDesk, confirmed);
    } else {
      await o.openBlotterView(landing.name, confirmed);
    }
    return true;
  }

  async function switchTo(value: string) {
    if (!catalog || o.busy()) {
      selectEl.value = currentSelectValue();
      return;
    }
    const previousValue = currentSelectValue();
    if (value === previousValue) return;
    let target: ReturnType<typeof parseSelectValue>;
    try {
      target = parseSelectValue(value);
    } catch {
      selectEl.value = previousValue;
      return;
    }
    const switchingToAll = target.selectedKind === 'preset' && target.presetCode === 'all';
    if (!switchingToAll && !(await o.mayLeave())) {
      selectEl.value = previousValue;
      return;
    }
    const opGen = generation;
    await o.act(async () => {
      catalogGeneration++;
      try {
        const savedSelection = await o.api<PerspectiveCatalog['selection']>('perspectives/select', {
          requestId: crypto.randomUUID(),
          selectedKind: target.selectedKind,
          presetCode: target.presetCode,
          perspectiveId: target.perspectiveId,
        });
        if (opGen !== generation || !catalog) return;
        catalogGeneration++;
        catalog = {...catalog, selection: savedSelection, selectionUnavailable: null};
        current = activePerspective(catalog);
        renderSwitcher();
        renderMenus();
        await openLandingIfNeeded(current, true);
      } finally {
        if (opGen === generation) selectEl.value = currentSelectValue();
      }
    });
  }

  selectEl.onchange = () => void switchTo(selectEl.value);

  // --- Editor dialog ---

  function draftFromPersonal(item: PersonalPerspective): EditorDraft {
    return {
      id: item.id,
      version: item.version,
      name: item.definition.name,
      basePreset: item.definition.basePreset,
      schedulingDesk: item.definition.schedulingDesk,
      landing: structuredClone(item.definition.landing),
      groups: structuredClone(item.definition.sidebar.groups),
      activate: current?.kind === 'personal' && current.id === item.id,
      unavailableEntries: structuredClone(item.unavailableEntries),
    };
  }

  function blankDraft(): EditorDraft {
    const firstPage = catalog?.pages[0];
    const groups: PerspectiveGroup[] = firstPage
      ? [{label: firstPage.group, entries: [{kind: 'page', id: firstPage.id}]}]
      : [];
    return {
      id: null,
      version: null,
      name: '',
      basePreset: null,
      schedulingDesk: null,
      landing: firstPage ? {kind: 'page', target: firstPage.id} : null,
      groups,
      activate: true,
      unavailableEntries: [],
    };
  }

  function openEditor() {
    if (!catalog || o.busy()) return;
    confirmingDelete = false;
    editorError = '';
    editorStatus = '';
    if (!pending.command) {
      if (current?.kind === 'personal') {
        const currentId = current.id;
        const existing = catalog.perspectives.find(p => p.id === currentId);
        draft = existing ? draftFromPersonal(existing) : blankDraft();
      } else {
        draft = blankDraft();
      }
    }
    renderEditor();
    if (!dialog.open) dialog.showModal();
  }

  function unavailablePageLabels(d: EditorDraft): Map<string, string> {
    const labels = new Map<string, string>();
    for (const item of d.unavailableEntries) {
      if (item.kind === 'page' && item.id) labels.set(item.id, item.label);
    }
    return labels;
  }

  function availableLandingOptions(d: EditorDraft): {value: string; label: string}[] {
    if (!catalog) return [];
    const pagesById = new Map(catalog.pages.map(p => [p.id, p]));
    const fallbackLabels = unavailablePageLabels(d);
    const options: {value: string; label: string}[] = [];
    for (const group of d.groups) {
      for (const entry of group.entries) {
        if (entry.kind === 'page') {
          const page = pagesById.get(entry.id);
          const base = page?.label ?? fallbackLabels.get(entry.id) ?? 'Unavailable page';
          options.push({value: `page:${entry.id}`, label: pageLabelForDesk(entry.id, base, d.schedulingDesk)});
        } else {
          options.push({value: `blotter_view:${entry.name}`, label: `Blotter view · ${entry.name}`});
        }
      }
    }
    return options;
  }

  function landingKey(landing: PerspectiveLanding | null): string {
    if (!landing) return '';
    return landing.kind === 'page' ? `page:${landing.target}` : `blotter_view:${landing.name}`;
  }

  function buildDefinitionFromDraft(d: EditorDraft): PerspectiveDefinition {
    const name = d.name.trim();
    if (!name) throw Error('Enter a name for this perspective.');
    const groups = d.groups
      .map(g => ({label: g.label.trim(), entries: g.entries.slice()}))
      .filter(g => g.entries.length > 0);
    if (!groups.length) throw Error('Add at least one sidebar group with at least one entry.');
    if (groups.some(g => !g.label)) throw Error('Enter a label for every sidebar group.');
    const landing = reconcileLanding(d.landing, groups);
    if (!landing) throw Error('Choose a landing view from the included entries.');
    return {
      version: 1,
      name,
      basePreset: d.basePreset,
      schedulingDesk: d.schedulingDesk,
      landing,
      sidebar: {groups},
    };
  }

  function nextGroupLabel(groups: readonly PerspectiveGroup[]): string {
    const taken = new Set(groups.map(g => g.label.trim().toLowerCase()));
    for (let i = 1; i <= 99; i++) {
      const candidate = `Section ${i}`;
      if (!taken.has(candidate.toLowerCase())) return candidate;
    }
    return 'New section';
  }

  async function executePending() {
    if (!pending.command || editorSaving) return;
    const cmd = pending.command;
    const opGen = generation;
    catalogGeneration++;
    const wasUncertain = pending.sending();
    o.onPendingChanged?.();
    let responseReceived = false;
    editorSaving = true;
    editorError = '';
    editorStatus = 'Saving perspective…';
    renderEditor();
    try {
      const payload = {...cmd.body, requestId: cmd.operationId};
      const result = await o.api<Record<string, unknown>>(cmd.path, payload);
      if (opGen !== generation) return;
      responseReceived = true;
      const updatedCatalog = await o.api<PerspectiveCatalog>('perspectives/catalog');
      if (opGen !== generation) return;
      pending.clear();
      o.onPendingChanged?.();
      catalogGeneration++;
      catalog = updatedCatalog;
      current = activePerspective(catalog);
      renderSwitcher();
      renderMenus();
      if (cmd.path === 'perspectives/save') {
        const savedId = String(result.id ?? '');
        const saved = catalog.perspectives.find(p => p.id === savedId);
        if (saved) draft = draftFromPersonal(saved);
        if (result.activated && current) {
          // On a retry after an uncertain response, re-check unsaved edits before navigating away.
          const canNavigate = !wasUncertain || (await o.mayLeave());
          if (opGen !== generation) return;
          if (canNavigate) {
            editorStatus = 'Perspective saved and activated.';
            await o.act(async () => {
              await openLandingIfNeeded(current!, true);
            });
          } else {
            editorStatus = 'Perspective saved and activated. Staying on the current page to keep your unsaved edits.';
          }
        } else {
          editorStatus = 'Perspective saved.';
        }
      } else if (cmd.path === 'perspectives/delete') {
        draft = blankDraft();
        confirmingDelete = false;
        editorStatus = 'Perspective deleted.';
      }
    } catch (error) {
      if (opGen !== generation) return;
      const code = (error as {code?: string})?.code;
      pending.failed(code, wasUncertain || responseReceived);
      o.onPendingChanged?.();
      editorError = error instanceof Error ? error.message : 'The perspective change could not be completed.';
      editorStatus = '';
    } finally {
      if (opGen === generation) {
        editorSaving = false;
        renderEditor();
      }
    }
  }

  async function submitSave(event: Event) {
    event.preventDefault();
    if (!draft || editorSaving || awaitingLeave) return;
    editorError = '';
    const opGen = generation;
    try {
      const definition = buildDefinitionFromDraft(draft);
      if (draft.activate) {
        awaitingLeave = true;
        renderEditor();
        let allowed = false;
        try {
          allowed = await o.mayLeave();
        } finally {
          awaitingLeave = false;
        }
        if (opGen !== generation || !allowed) {
          if (opGen === generation) renderEditor();
          return;
        }
      }
      pending.begin(
        'perspectives/save',
        {
          id: draft.id,
          expectedVersion: draft.version,
          definition,
          activate: draft.activate,
        },
        () => crypto.randomUUID(),
        `Save perspective "${definition.name}"`,
      );
      await executePending();
    } catch (error) {
      if (opGen === generation) {
        editorError = error instanceof Error ? error.message : 'Check the perspective settings before saving.';
        renderEditor();
      }
    }
  }

  async function submitDelete() {
    if (!draft?.id || !draft.version || editorSaving || awaitingLeave) return;
    if (!confirmingDelete) {
      confirmingDelete = true;
      renderEditor();
      return;
    }
    editorError = '';
    try {
      pending.begin(
        'perspectives/delete',
        {id: draft.id, expectedVersion: draft.version},
        () => crypto.randomUUID(),
        `Delete perspective "${draft.name}"`,
      );
      await executePending();
    } catch (error) {
      editorError = error instanceof Error ? error.message : 'The perspective could not be deleted.';
      renderEditor();
    }
  }

  function renderEditor() {
    if (!catalog || !draft) return;
    const d = draft;
    const locked = editorSaving || awaitingLeave || !!pending.command;
    const pagesById = new Map(catalog.pages.map(p => [p.id, p]));
    const fallbackLabels = unavailablePageLabels(d);
    const unavailableViews = new Set(d.unavailableEntries.filter(u => u.kind === 'blotter_view' && u.name).map(u => u.name!));
    const usedPages = new Set(d.groups.flatMap(g => g.entries).filter(e => e.kind === 'page').map(e => e.id));
    const usedViews = new Set(d.groups.flatMap(g => g.entries).filter(e => e.kind === 'blotter_view').map(e => e.name));
    const unusedPages = catalog.pages.filter(p => !usedPages.has(p.id));
    const unusedViews = catalog.blotterViews.filter(v => !usedViews.has(v));
    d.landing = reconcileLanding(d.landing, d.groups);

    const shell = document.createElement('div');
    shell.className = 'perspective-dialog-shell';

    // Header
    const header = document.createElement('div');
    header.className = 'dialog-heading';
    const titleWrap = document.createElement('div');
    const title = document.createElement('h2');
    title.id = 'perspective-dialog-title';
    title.textContent = 'Manage perspectives';
    const subtitle = document.createElement('p');
    subtitle.className = 'field-help';
    subtitle.textContent =
      'Organize sidebar pages and saved Blotter views within this workspace. Perspectives do not change permissions, market close, knowledge cutoff, or pricing policies.';
    titleWrap.append(title, subtitle);
    const closeTop = document.createElement('button');
    closeTop.type = 'button';
    closeTop.className = 'icon-button';
    closeTop.setAttribute('aria-label', 'Close');
    closeTop.textContent = '×';
    closeTop.disabled = editorSaving || awaitingLeave;
    closeTop.onclick = () => dialog.close();
    header.append(titleWrap, closeTop);
    shell.append(header);

    // Pending recovery banner
    const pendingBox = document.createElement('div');
    pendingBox.id = 'perspective-pending';
    pendingBox.className = 'mode-banner perspective-pending';
    pendingBox.hidden = !pending.command;
    if (pending.command) {
      const pMsg = document.createElement('p');
      pMsg.textContent =
        'The last perspective request could not be confirmed. Retry sends the exact original request identity, or reload perspectives before discarding it.';
      const pActions = document.createElement('div');
      pActions.className = 'actions';
      const retryBtn = document.createElement('button');
      retryBtn.id = 'perspective-pending-retry';
      retryBtn.type = 'button';
      retryBtn.textContent = 'Retry original request';
      retryBtn.disabled = editorSaving;
      retryBtn.onclick = () => void executePending();
      const discardBtn = document.createElement('button');
      discardBtn.id = 'perspective-pending-discard';
      discardBtn.type = 'button';
      discardBtn.className = 'secondary';
      discardBtn.textContent = 'Reload and discard';
      discardBtn.disabled = editorSaving;
      discardBtn.onclick = () =>
        void (async () => {
          const opGen = generation;
          editorSaving = true;
          renderEditor();
          try {
            const updated = await o.api<PerspectiveCatalog>('perspectives/catalog');
            if (opGen !== generation) return;
            catalogGeneration++;
            catalog = updated;
            current = activePerspective(catalog);
            renderSwitcher();
            renderMenus();
            pending.clear();
            o.onPendingChanged?.();
            editorError = '';
            editorStatus = 'Reloaded saved perspectives.';
            draft = blankDraft();
          } catch (error) {
            if (opGen === generation) editorError = error instanceof Error ? error.message : 'Saved perspectives could not be reloaded.';
          } finally {
            if (opGen === generation) { editorSaving = false; renderEditor(); }
          }
        })();
      pActions.append(retryBtn, discardBtn);
      pendingBox.append(pMsg, pActions);
    }
    shell.append(pendingBox);

    if (editorError) {
      const err = document.createElement('div');
      err.className = 'perspective-error';
      err.setAttribute('role', 'alert');
      err.textContent = editorError;
      shell.append(err);
    }
    if (editorStatus) {
      const st = document.createElement('p');
      st.className = 'perspective-status';
      st.setAttribute('role', 'status');
      st.textContent = editorStatus;
      shell.append(st);
    }

    const body = document.createElement('div');
    body.className = 'perspective-dialog-grid';

    // Left column: personal list + clone preset
    const listCol = document.createElement('div');
    listCol.className = 'perspective-list-col';

    const listHeader = document.createElement('div');
    listHeader.className = 'perspective-col-head';
    const listHeading = document.createElement('h3');
    listHeading.textContent = `Personal perspectives (${catalog.perspectives.length}/${catalog.limits.maxPerspectives})`;
    const newBtn = document.createElement('button');
    newBtn.id = 'perspective-new-btn';
    newBtn.type = 'button';
    newBtn.className = 'secondary';
    newBtn.textContent = 'New';
    newBtn.disabled = locked || catalog.perspectives.length >= catalog.limits.maxPerspectives;
    newBtn.onclick = () => {
      draft = blankDraft();
      confirmingDelete = false;
      editorError = '';
      editorStatus = '';
      renderEditor();
    };
    listHeader.append(listHeading, newBtn);
    listCol.append(listHeader);

    const cloneRow = document.createElement('div');
    cloneRow.className = 'perspective-clone-row';
    const cloneLabel = document.createElement('label');
    cloneLabel.setAttribute('for', 'perspective-clone-source');
    cloneLabel.textContent = 'Clone a built-in preset';
    const cloneControls = document.createElement('div');
    cloneControls.className = 'perspective-inline';
    const cloneSelect = document.createElement('select');
    cloneSelect.id = 'perspective-clone-source';
    cloneSelect.disabled = locked;
    for (const preset of catalog.presets) {
      cloneSelect.append(new Option(preset.name, preset.code));
    }
    const cloneBtn = document.createElement('button');
    cloneBtn.id = 'perspective-clone-btn';
    cloneBtn.type = 'button';
    cloneBtn.className = 'secondary';
    cloneBtn.textContent = 'Clone';
    cloneBtn.disabled = locked || catalog.perspectives.length >= catalog.limits.maxPerspectives;
    cloneBtn.onclick = () => {
      const preset = catalog!.presets.find(p => p.code === cloneSelect.value);
      if (!preset) return;
      const cloned = clonePresetToDraft(preset, catalog!.perspectives.map(p => p.definition.name));
      draft = {
        id: null,
        version: null,
        name: cloned.name,
        basePreset: cloned.basePreset,
        schedulingDesk: cloned.schedulingDesk,
        landing: cloned.landing,
        groups: cloned.sidebar.groups,
        activate: true,
        unavailableEntries: [],
      };
      confirmingDelete = false;
      editorError = '';
      editorStatus = `Cloned from ${preset.name}. Review and save when ready.`;
      renderEditor();
    };
    cloneControls.append(cloneSelect, cloneBtn);
    cloneRow.append(cloneLabel, cloneControls);
    listCol.append(cloneRow);

    const savedList = document.createElement('div');
    savedList.className = 'perspective-saved-list';
    if (catalog.perspectives.length === 0) {
      const emptyNote = document.createElement('p');
      emptyNote.className = 'field-help';
      emptyNote.textContent = 'No personal perspectives saved yet. Clone a built-in preset or create one from scratch.';
      savedList.append(emptyNote);
    } else {
      for (const item of catalog.perspectives) {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'perspective-saved-item';
        btn.classList.toggle('active', d.id === item.id);
        btn.disabled = locked;
        const nameSpan = document.createElement('span');
        nameSpan.className = 'perspective-saved-name';
        nameSpan.textContent = item.definition.name;
        const metaSpan = document.createElement('span');
        metaSpan.className = 'perspective-saved-meta';
        const isActive = current?.kind === 'personal' && current.id === item.id;
        const parts: string[] = [];
        if (isActive) parts.push('Active');
        if (item.unavailableEntries.length) parts.push(`${item.unavailableEntries.length} unavailable`);
        metaSpan.textContent = parts.join(' · ');
        btn.append(nameSpan, metaSpan);
        btn.onclick = () => {
          draft = draftFromPersonal(item);
          confirmingDelete = false;
          editorError = '';
          editorStatus = '';
          renderEditor();
        };
        savedList.append(btn);
      }
    }
    listCol.append(savedList);
    body.append(listCol);

    // Right column: editor form
    const form = document.createElement('form');
    form.id = 'perspective-editor-form';
    form.className = 'perspective-editor-col';
    form.onsubmit = event => void submitSave(event);

    const modeHeading = document.createElement('h3');
    modeHeading.textContent = d.id ? `Edit "${d.name || 'perspective'}"` : 'New personal perspective';
    form.append(modeHeading);

    // Unavailable entries banner
    if (d.unavailableEntries.length > 0) {
      const warn = document.createElement('div');
      warn.className = 'mode-banner perspective-unavailable-box';
      const wTitle = document.createElement('strong');
      wTitle.textContent = 'Unavailable entries in saved perspective';
      const wList = document.createElement('ul');
      for (const item of d.unavailableEntries) {
        const li = document.createElement('li');
        li.textContent = `${item.label} — ${formatUnavailableReason(item.reason)}`;
        wList.append(li);
      }
      const removeUnavail = document.createElement('button');
      removeUnavail.type = 'button';
      removeUnavail.className = 'secondary';
      removeUnavail.textContent = 'Remove unavailable entries';
      removeUnavail.disabled = locked;
      removeUnavail.onclick = () => {
        const badPages = new Set(d.unavailableEntries.filter(u => u.kind === 'page' && u.id).map(u => u.id!));
        const badViews = new Set(d.unavailableEntries.filter(u => u.kind === 'blotter_view' && u.name).map(u => u.name!));
        d.groups = d.groups
          .map(g => ({
            ...g,
            entries: g.entries.filter(e => (e.kind === 'page' ? !badPages.has(e.id) : !badViews.has(e.name))),
          }))
          .filter(g => g.entries.length > 0);
        d.unavailableEntries = [];
        d.landing = reconcileLanding(d.landing, d.groups);
        renderEditor();
      };
      warn.append(wTitle, wList, removeUnavail);
      form.append(warn);
    }

    // Top metadata fields
    const metaGrid = document.createElement('div');
    metaGrid.className = 'perspective-meta-grid';

    const nameField = document.createElement('div');
    const nameLabel = document.createElement('label');
    nameLabel.setAttribute('for', 'perspective-name');
    nameLabel.textContent = 'Name';
    const nameInput = document.createElement('input');
    nameInput.id = 'perspective-name';
    nameInput.type = 'text';
    nameInput.required = true;
    nameInput.maxLength = catalog.limits.maxNameLength;
    nameInput.value = d.name;
    nameInput.disabled = locked;
    nameInput.oninput = () => {
      d.name = nameInput.value;
    };
    nameField.append(nameLabel, nameInput);

    const deskField = document.createElement('div');
    const deskLabel = document.createElement('label');
    deskLabel.setAttribute('for', 'perspective-desk');
    deskLabel.textContent = 'Scheduling desk';
    const deskSelect = document.createElement('select');
    deskSelect.id = 'perspective-desk';
    deskSelect.disabled = locked;
    deskSelect.append(new Option('Use active desk', ''));
    for (const [code, label] of Object.entries(schedulingDeskLabels)) {
      deskSelect.append(new Option(label, code));
    }
    deskSelect.value = d.schedulingDesk ?? '';
    deskSelect.onchange = () => {
      d.schedulingDesk = (deskSelect.value || null) as DeskId | null;
      renderEditor();
    };
    deskField.append(deskLabel, deskSelect);

    const landingField = document.createElement('div');
    const landingLabel = document.createElement('label');
    landingLabel.setAttribute('for', 'perspective-landing');
    landingLabel.textContent = 'Landing view';
    const landingSelect = document.createElement('select');
    landingSelect.id = 'perspective-landing';
    landingSelect.disabled = locked;
    for (const opt of availableLandingOptions(d)) {
      landingSelect.append(new Option(opt.label, opt.value));
    }
    landingSelect.value = landingKey(d.landing);
    landingSelect.onchange = () => {
      const val = landingSelect.value;
      if (val.startsWith('page:')) d.landing = {kind: 'page', target: val.slice(5)};
      else if (val.startsWith('blotter_view:')) d.landing = {kind: 'blotter_view', name: val.slice(13)};
    };
    landingField.append(landingLabel, landingSelect);

    metaGrid.append(nameField, deskField, landingField);
    form.append(metaGrid);

    // Groups editor
    const groupsHead = document.createElement('div');
    groupsHead.className = 'perspective-col-head';
    const groupsTitle = document.createElement('h4');
    groupsTitle.textContent = `Sidebar groups (${d.groups.length}/${catalog.limits.maxGroups})`;
    const addGroupBtn = document.createElement('button');
    addGroupBtn.type = 'button';
    addGroupBtn.className = 'secondary';
    addGroupBtn.textContent = 'Add group';
    addGroupBtn.disabled = locked || d.groups.length >= catalog.limits.maxGroups;
    addGroupBtn.onclick = () => {
      d.groups.push({label: nextGroupLabel(d.groups), entries: []});
      renderEditor();
    };
    groupsHead.append(groupsTitle, addGroupBtn);
    form.append(groupsHead);

    const groupsWrap = document.createElement('div');
    groupsWrap.className = 'perspective-groups-editor';
    d.groups.forEach((group, groupIndex) => {
      const card = document.createElement('div');
      card.className = 'perspective-group-card';

      const gTop = document.createElement('div');
      gTop.className = 'perspective-group-head';
      const gInput = document.createElement('input');
      gInput.type = 'text';
      gInput.required = true;
      gInput.maxLength = catalog!.limits.maxGroupLabelLength;
      gInput.value = group.label;
      gInput.disabled = locked;
      gInput.setAttribute('aria-label', `Group ${groupIndex + 1} label`);
      gInput.oninput = () => {
        group.label = gInput.value;
      };
      const gMoveUp = document.createElement('button');
      gMoveUp.type = 'button';
      gMoveUp.className = 'secondary';
      gMoveUp.textContent = '↑';
      gMoveUp.title = 'Move group up';
      gMoveUp.disabled = locked || groupIndex === 0;
      gMoveUp.onclick = () => {
        if (groupIndex <= 0) return;
        [d.groups[groupIndex - 1], d.groups[groupIndex]] = [d.groups[groupIndex], d.groups[groupIndex - 1]];
        renderEditor();
      };
      const gMoveDown = document.createElement('button');
      gMoveDown.type = 'button';
      gMoveDown.className = 'secondary';
      gMoveDown.textContent = '↓';
      gMoveDown.title = 'Move group down';
      gMoveDown.disabled = locked || groupIndex === d.groups.length - 1;
      gMoveDown.onclick = () => {
        if (groupIndex >= d.groups.length - 1) return;
        [d.groups[groupIndex], d.groups[groupIndex + 1]] = [d.groups[groupIndex + 1], d.groups[groupIndex]];
        renderEditor();
      };
      const gRemove = document.createElement('button');
      gRemove.type = 'button';
      gRemove.className = 'secondary';
      gRemove.textContent = 'Remove';
      gRemove.disabled = locked || d.groups.length <= 1;
      gRemove.onclick = () => {
        if (d.groups.length <= 1) return;
        const removed = d.groups.splice(groupIndex, 1)[0];
        if (removed) {
          d.unavailableEntries = d.unavailableEntries.filter(u =>
            !removed.entries.some(e => (e.kind === 'page' ? u.kind === 'page' && u.id === e.id : u.kind === 'blotter_view' && u.name === e.name)),
          );
        }
        d.landing = reconcileLanding(d.landing, d.groups);
        renderEditor();
      };
      gTop.append(gInput, gMoveUp, gMoveDown, gRemove);
      card.append(gTop);

      const entryList = document.createElement('ul');
      entryList.className = 'perspective-entry-list';
      group.entries.forEach((entry, entryIndex) => {
        const li = document.createElement('li');
        const label = document.createElement('span');
        if (entry.kind === 'page') {
          const spec = pagesById.get(entry.id);
          if (spec) {
            label.textContent = pageLabelForDesk(spec.id, spec.label, d.schedulingDesk);
          } else {
            const plain = fallbackLabels.get(entry.id) ?? 'Unavailable page';
            label.textContent = `${pageLabelForDesk(entry.id, plain, d.schedulingDesk)} (unavailable)`;
          }
        } else {
          label.textContent = unavailableViews.has(entry.name)
            ? `Blotter view · ${entry.name} (unavailable)`
            : `Blotter view · ${entry.name}`;
        }
        const actions = document.createElement('span');
        actions.className = 'perspective-entry-actions';
        const up = document.createElement('button');
        up.type = 'button';
        up.className = 'secondary';
        up.textContent = '↑';
        up.disabled = locked || entryIndex === 0;
        up.onclick = () => {
          if (entryIndex <= 0) return;
          [group.entries[entryIndex - 1], group.entries[entryIndex]] = [group.entries[entryIndex], group.entries[entryIndex - 1]];
          renderEditor();
        };
        const down = document.createElement('button');
        down.type = 'button';
        down.className = 'secondary';
        down.textContent = '↓';
        down.disabled = locked || entryIndex === group.entries.length - 1;
        down.onclick = () => {
          if (entryIndex >= group.entries.length - 1) return;
          [group.entries[entryIndex], group.entries[entryIndex + 1]] = [group.entries[entryIndex + 1], group.entries[entryIndex]];
          renderEditor();
        };
        const rm = document.createElement('button');
        rm.type = 'button';
        rm.className = 'secondary';
        rm.textContent = '×';
        rm.title = 'Remove entry';
        rm.disabled = locked;
        rm.onclick = () => {
          group.entries.splice(entryIndex, 1);
          d.unavailableEntries = d.unavailableEntries.filter(u =>
            entry.kind === 'page' ? !(u.kind === 'page' && u.id === entry.id) : !(u.kind === 'blotter_view' && u.name === entry.name),
          );
          d.landing = reconcileLanding(d.landing, d.groups);
          renderEditor();
        };
        actions.append(up, down, rm);
        li.append(label, actions);
        entryList.append(li);
      });
      card.append(entryList);

      // Inline add controls for pages and saved Blotter views
      if (group.entries.length < catalog!.limits.maxEntriesPerGroup) {
        const addRow = document.createElement('div');
        addRow.className = 'perspective-add-row';
        if (unusedPages.length > 0) {
          const pageSel = document.createElement('select');
          pageSel.disabled = locked;
          pageSel.setAttribute('aria-label', `Add page to ${group.label}`);
          pageSel.append(new Option('Add page…', ''));
          const bySection = new Map<string, typeof unusedPages>();
          for (const page of unusedPages) {
            const list = bySection.get(page.group) ?? [];
            list.push(page);
            bySection.set(page.group, list);
          }
          for (const [section, list] of bySection) {
            const og = document.createElement('optgroup');
            og.label = section;
            for (const p of list) {
              og.append(new Option(pageLabelForDesk(p.id, p.label, d.schedulingDesk), p.id));
            }
            pageSel.append(og);
          }
          pageSel.onchange = () => {
            if (!pageSel.value) return;
            group.entries.push({kind: 'page', id: pageSel.value});
            d.landing = reconcileLanding(d.landing, d.groups);
            renderEditor();
          };
          addRow.append(pageSel);
        }
        if (unusedViews.length > 0) {
          const viewSel = document.createElement('select');
          viewSel.disabled = locked;
          viewSel.setAttribute('aria-label', `Pin saved Blotter view to ${group.label}`);
          viewSel.append(new Option('Pin Blotter view…', ''));
          for (const viewName of unusedViews) {
            viewSel.append(new Option(viewName, viewName));
          }
          viewSel.onchange = () => {
            if (!viewSel.value) return;
            group.entries.push({kind: 'blotter_view', name: viewSel.value});
            d.landing = reconcileLanding(d.landing, d.groups);
            renderEditor();
          };
          addRow.append(viewSel);
        }
        if (addRow.childElementCount > 0) card.append(addRow);
      }

      groupsWrap.append(card);
    });
    form.append(groupsWrap);

    // Activate checkbox
    const activateLabel = document.createElement('label');
    activateLabel.className = 'check perspective-activate';
    const activateInput = document.createElement('input');
    activateInput.type = 'checkbox';
    activateInput.checked = d.activate;
    activateInput.disabled = locked;
    activateInput.onchange = () => {
      d.activate = activateInput.checked;
    };
    activateLabel.append(activateInput, document.createTextNode(' Switch to this perspective after saving'));
    form.append(activateLabel);

    // Action buttons
    const footer = document.createElement('div');
    footer.className = 'actions perspective-editor-actions';
    const saveBtn = document.createElement('button');
    saveBtn.id = 'perspective-save-btn';
    saveBtn.type = 'submit';
    saveBtn.textContent = d.id ? 'Save changes' : 'Save perspective';
    saveBtn.disabled = locked;
    footer.append(saveBtn);

    if (d.id) {
      const delBtn = document.createElement('button');
      delBtn.id = 'perspective-delete-btn';
      delBtn.type = 'button';
      delBtn.className = 'secondary';
      delBtn.textContent = confirmingDelete ? 'Confirm delete' : 'Delete perspective';
      delBtn.disabled = locked;
      delBtn.onclick = () => void submitDelete();
      footer.append(delBtn);
    }
    const cancelBtn = document.createElement('button');
    cancelBtn.type = 'button';
    cancelBtn.className = 'secondary';
    cancelBtn.textContent = 'Close';
    cancelBtn.disabled = editorSaving || awaitingLeave;
    cancelBtn.onclick = () => dialog.close();
    footer.append(cancelBtn);
    form.append(footer);

    // Collapsible Audit & technical details (keeps raw UUIDs out of primary UI)
    if (d.id) {
      const tech = document.createElement('details');
      tech.className = 'perspective-tech-details';
      const techSummary = document.createElement('summary');
      techSummary.textContent = 'Audit & technical details';
      const techDl = document.createElement('dl');
      const addRow = (term: string, value: string) => {
        const dt = document.createElement('dt');
        dt.textContent = term;
        const dd = document.createElement('dd');
        dd.textContent = value;
        techDl.append(dt, dd);
      };
      addRow('Perspective ID', d.id);
      if (d.version) addRow('Version', d.version);
      if (d.basePreset) addRow('Cloned from preset', catalog.presets.find(p => p.code === d.basePreset)?.name ?? presetLabel(d.basePreset));
      tech.append(techSummary, techDl);
      form.append(tech);
    }

    body.append(form);
    shell.append(body);
    dialog.replaceChildren(shell);
  }

  manageBtn.onclick = () => openEditor();

  async function refresh(applyLanding = false, read: Api = o.api): Promise<boolean> {
    const opGen = generation;
    const readGen = ++catalogGeneration;
    try {
      const nextCatalog = await read<PerspectiveCatalog>('perspectives/catalog');
      if (opGen !== generation || readGen !== catalogGeneration || editorSaving) return false;
      const previousKey = current ? (current.kind === 'personal' ? `personal:${current.id}` : `preset:${current.code}`) : null;
      catalog = nextCatalog;
      current = activePerspective(catalog);
      renderSwitcher();
      renderMenus();
      const nextKey = current.kind === 'personal' ? `personal:${current.id}` : `preset:${current.code}`;
      let navigated = false;
      if (applyLanding && nextKey !== previousKey) {
        await o.act(async () => {
          if (opGen !== generation || !current) return;
          navigated = await openLandingIfNeeded(current, true);
        });
      }
      if (opGen === generation && dialog.open) renderEditor();
      return navigated;
    } catch (error) {
      if (opGen !== generation || readGen !== catalogGeneration || editorSaving) return false;
      // Only clear perspectives and pending state on access denial; transient failures preserve state and pending retries.
      const code = (error as {code?: string})?.code;
      if (code === 'access_denied' || !catalog) {
        reset();
      }
      return false;
    }
  }

  function reset() {
    generation++;
    catalogGeneration++;
    catalog = null;
    current = null;
    draft = null;
    pending.clear();
    o.onPendingChanged?.();
    confirmingDelete = false;
    awaitingLeave = false;
    editorSaving = false;
    editorError = '';
    editorStatus = '';
    if (dialog.open) dialog.close();
    bar.hidden = true;
    curatedMenus.hidden = true;
    curatedMenus.replaceChildren();
    defaultMenus.hidden = false;
    syncAriaControls();
  }

  function locatePage(pageId: string): HTMLElement | null {
    if (curatedMenus.hidden) return null;
    const match = curatedMenus.querySelector<HTMLElement>(`button[data-perspective-page="${CSS.escape(pageId)}"]`);
    if (match && match.getClientRects().length) return match;
    return selectEl.getClientRects().length ? selectEl : null;
  }

  return {
    load: (read?: Api) => refresh(false, read),
    refresh,
    reset,
    sync,
    unconfirmed: () => !!pending.command,
    active: () => current,
    isAll: isAllMode,
    landing: () => (catalog && current && !isAllMode() ? firstAvailableLanding(current, catalog) : null),
    locatePage,
  };
}
