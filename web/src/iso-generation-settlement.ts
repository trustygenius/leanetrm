import type {IsoVirtualsHost} from './iso-virtuals-view.js';
import {buildTopologyQuery, type IsoTopologyResponse} from './iso-markets-model.js';
import {userTime} from './user-time-display.js';
import {auditDetails} from './display-labels.js';
import {displayExactInstant, publicText} from './market-view.js';

type Position = {
  tradeId:string; tradeReference:string; operatorResource:string; node:string; nodeId:string; book:string;
  deliveryFrom:string; deliveryTo:string; currency:string; canDetermine:boolean;
  isoReferenceCatalogId:string; isoReferenceRevisionId:string;
};
type Totals = {
  net:string; dayAhead:string; deviation:string; realised:string; estimated:string; gaps:number;
  awardedMwh:string; meteredMwh:string; deviationMwh:string;
};
type Basis = {amount:string|null; congestion:string|null; loss:string|null; missing:number};
type Day = {
  operatingDate:string; ended:boolean; stale:boolean; sequence:number|null;
  totals:Totals; basis:Basis|null;
};
type Fact = {value:string|null; revision:number; seriesId:string};
type Price = {total:string; energy:string; congestion:string; loss:string; batchId:string; providerRevision:number};
type Line = {
  start:string; side:string; amount:string|null; energyMwh:string|null; awardedMwh:string|null;
  expectedMw:string|null; meter:Fact|null; price:Price|null; referencePrice:Price|null;
  award:Fact|null; instruction:Fact|null; available:Fact|null;
  state:string; reason:string|null; basis:Basis|null;
};
type Change = {
  start:string; side:string; label:string; beforeAmount:string|null; afterAmount:string|null;
  beforeState:string; afterState:string; difference:string; inputs:string[];
};
type Header = {sequence:number; knownAt:string; valuationAt:string; inputSha256:string; totals:Totals};
type Receipt = Header & {operatingDate:string; lines:Line[]; changes:Change[]};
type Month = {
  knownAt:string; days:Day[]; hours:{start:string; totals:Totals; basis:Basis|null}[]; lines:Line[]; totals:Totals; basis:Basis|null; receipts:Header[];
};
const transitions:Record<string,string> = {
  adjustment:'Adjustment', realised_withdrawn:'Realised amount withdrawn', estimate_restated:'Estimate restated',
  estimate_settled:'Estimate settled', estimate_withdrawn:'Estimate withdrawn', gap_resolved:'Gap resolved',
};
const reasons:Record<string,string> = {
  no_award:'Award missing', day_ahead_price:'Day-ahead price unavailable', real_time_price:'Real-time price missing',
  reading_out_of_range:'Reading out of range', reading_missing:'Reading missing', reading_overdue:'Reading overdue',
};
const inputs:Record<string,string> = {
  award:'Award', instruction:'Instruction', available:'Available output', meter:'Meter', price:'Price',
};
export const changeLabel = (label:string) => transitions[label] ?? 'Change';
export const dayStatus = (day:Pick<Day,'ended'|'sequence'|'stale'>) =>
  !day.ended ? 'Day open' : !day.sequence ? 'No receipt' : day.stale ? 'Inputs changed' : 'Current';
export function lineStatus(line:Pick<Line,'state'|'reason'>) {
  if (line.state === 'gap') return line.reason ? 'Gap · '+(reasons[line.reason] ?? 'Unavailable') : 'Gap';
  return line.state === 'realised' ? 'Realised' : line.state === 'estimated' ? 'Estimated' : 'Open';
}

type Host = Pick<IsoVirtualsHost,'api'|'zone'|'isDisabled'|'drawTable'|'setBusy'|'setMessage'|'redraw'> & {
  request:{forPayload:(body:unknown)=>string; clear:()=>void};
};
const sideName = (side:string) => side === 'day_ahead' ? 'Day-ahead' : 'Deviation';
const basisText = (basis:Basis|null) => basis?.missing ? 'Incomplete' : basis?.amount ?? '—';
function element<K extends keyof HTMLElementTagNameMap>(tag:K, text:string) {
  const node = document.createElement(tag);
  node.textContent = text;
  return node;
}

export function createGenerationSettlement(host:Host) {
  let positions:Position[] = [];
  let position:Position|undefined;
  let month:Month|undefined;
  let receipt:Receipt|undefined;
  let refreshRequired = false;
  let operatingDate = '';
  let reference = '';
  let generation = 0;
  const root = 'iso/generation/';

  function reset() {
    generation++;
    positions = [];
    position = month = receipt = undefined;
    refreshRequired = false;
    operatingDate = reference = '';
    host.request.clear();
  }

  async function run<T>(work:()=>Promise<T>, apply:(value:T)=>void) {
    const token = ++generation;
    host.setMessage('');
    host.setBusy(true);
    try {
      const value = await work();
      if (token === generation) apply(value);
    } catch (e) {
      if (token === generation) host.setMessage(publicText(e instanceof Error ? e.message : '') || 'Could not load settlement.');
    } finally {
      if (token === generation) {
        host.setBusy(false);
        host.redraw();
      }
    }
  }

  function load() {
    reset();
    return run(()=>host.api<Position[]>(root+'positions'), rows=>{positions=rows;});
  }

  function read(p:Position, date:string, node:string) {
    if (host.isDisabled()) return;
    const body = {tradeId:p.tradeId, operatingDate:date, referenceNodeId:node||null};
    void run(()=>host.api<Month>(root+'settlement',body), result=>{
      position = p;
      operatingDate = date;
      reference = node;
      month = result;
      receipt = undefined;
      refreshRequired = false;
    });
  }

  function determine(p:Position, day:Day) {
    if (host.isDisabled()) return;
    const body = {tradeId:p.tradeId, operatingDate:day.operatingDate};
    const requestId = host.request.forPayload(body);
    void run(async()=>{
      const saved = await host.api<Receipt>(root+'determine',{...body, requestId});
      const refreshed = await host.api<Month>(root+'settlement',{...body,referenceNodeId:reference||null})
        .catch(()=>undefined);
      return {saved,refreshed};
    }, ({saved,refreshed})=>{
      receipt = saved;
      host.request.clear();
      refreshRequired = !refreshed;
      if (!refreshed) {
        host.setMessage('Receipt '+saved.sequence+' confirmed for '+saved.operatingDate+'. The month could not be refreshed.');
        return;
      }
      month = refreshed;
      host.setMessage('Settlement receipt '+saved.sequence+' for '+saved.operatingDate+' loaded.');
    });
  }

  function referenceChoices(form:HTMLFormElement, p:Position, topology:IsoTopologyResponse) {
    const select = document.createElement('select');
    const label = element('label','Reference node');
    label.append(select);
    form.append(label);
    const options = new Map<string,string>();
    const draw = (page:IsoTopologyResponse['nodesPage'])=>{
      const chosen = select.value || (select.options.length ? '' : reference);
      const visible = page.rows.filter(n=>n.isoMarketCode==='pjm' && n.id!==p.nodeId);
      for (const n of visible) options.set(n.id,n.displayName+' · '+n.nodeCode);
      select.replaceChildren(new Option('No comparison',''));
      const ids = new Set(visible.map(n=>n.id));
      if (chosen) ids.add(chosen);
      for (const id of ids) select.append(new Option(options.get(id)??'Selected comparison',id));
      select.value = chosen;
    };
    draw(topology.nodesPage);
    if (topology.nodesPage.hasMore || topology.referenceRevisionId!==p.isoReferenceRevisionId || reference&&!options.has(reference)) {
      const search = document.createElement('input');
      search.type='search';
      search.placeholder='Node name or code';
      search.setAttribute('aria-label','Find a PJM reference node');
      const find=element('button','Find nodes');
      const previous=element('button','Previous');
      const next=element('button','Next');
      const status=element('span','');
      status.setAttribute('role','status');
      let offset=0, query='';
      async function page(start:number) {
        find.disabled=previous.disabled=next.disabled=true;
        try {
          const response=await host.api<IsoTopologyResponse>(buildTopologyQuery({
            iso:'pjm',search:query,offset:start,limit:200,
            referenceCatalogId:p.isoReferenceCatalogId,referenceRevisionId:p.isoReferenceRevisionId,
          }));
          const nodes=response.nodesPage;
          draw(nodes);
          offset=nodes.offset;
          status.textContent=nodes.total?'Nodes '+(offset+1)+'–'+(offset+nodes.rows.length)+' of '+nodes.total:'No matching nodes';
          previous.disabled=offset===0;
          next.disabled=!nodes.hasMore;
        } catch (e) {
          status.textContent=publicText(e instanceof Error?e.message:'') || 'Could not load nodes.';
        } finally {find.disabled=false;}
      }
      for (const button of [find,previous,next]) button.type='button';
      find.onclick=()=>{query=search.value.trim();void page(0);};
      previous.onclick=()=>void page(Math.max(0,offset-200));
      next.onclick=()=>void page(offset+200);
      form.append(search,find,previous,next,status);
      void page(0);
    }
    return select;
  }

  function render(body:HTMLElement, topology:IsoTopologyResponse) {
    if (!positions.length) {
      body.append(element('p','No generation positions available in this context.'));
      return;
    }
    host.drawTable('generation-positions',body,'PJM generation positions',
      ['Trade','Resource','Node','Book','From','To (exclusive)'],['trade','resource','node','book','from','to'],
      ()=>positions.map(p=>[p.tradeReference,p.operatorResource,p.node,p.book,p.deliveryFrom,p.deliveryTo]),
      positions.map(p=>p.tradeId),[],i=>{const p=positions[i]; read(p,p.deliveryFrom,''); return true;});
    const p = position;
    const result = month;
    if (!p || !result) return;
    body.append(element('h3',p.operatorResource+' · '+p.node+' · '+p.currency));
    const form = document.createElement('form');
    form.className = 'exchange-intake-fields';
    const date = document.createElement('input');
    date.type='date'; date.min=p.deliveryFrom; date.value=operatingDate; date.required=true;
    const dateLabel = element('label','PJM operating day');
    dateLabel.append(date);
    form.append(dateLabel);
    const select = referenceChoices(form,p,topology);
    form.append(element('button','Read month'));
    form.onsubmit=e=>{e.preventDefault();read(p,date.value,select.value);};
    body.append(form);
    if (refreshRequired) {
      body.append(element('p','Read the month again for current totals and receipt history.'));
    } else {
      renderMonth(body,p,result,form,date,select,topology);
    }
    renderLines(body,result);
  }

  function renderMonth(body:HTMLElement,p:Position,result:Month,form:HTMLFormElement,date:HTMLInputElement,
    select:HTMLSelectElement,topology:IsoTopologyResponse) {
    body.append(userTime(result.knownAt,host.zone(),'Known at '));
    const t=result.totals;
    body.append(element('p',operatingDate.slice(0,7)+' · Ended lines '+t.net+' '+p.currency+
      ' · Realised '+t.realised+' · Estimated '+t.estimated+' · Gaps '+t.gaps+
      (reference?' · Settled basis '+basisText(result.basis)+' (excluded from revenue)':'')));
    const days=result.days;
    host.drawTable('generation-days',body,'Operating days',
      ['Day','Receipt','Status','Gaps','Award MWh','Meter MWh','Deviation MWh','Day-ahead','Deviation','Net','Basis','Congestion','Loss'],
      ['day','receipt','status','gaps','award','meter','quantity','da','rt','net','basis','congestion','loss'],
      ()=>days.map(d=>[d.operatingDate,String(d.sequence??'—'),dayStatus(d),String(d.totals.gaps),
        d.totals.awardedMwh,d.totals.meteredMwh,d.totals.deviationMwh,d.totals.dayAhead,d.totals.deviation,d.totals.net,
        basisText(d.basis),d.basis?.congestion??'—',d.basis?.loss??'—']),
      days.map(d=>d.operatingDate),[3,4,5,6,7,8,9,10,11,12],
      i=>{read(p,days[i].operatingDate,reference);return true;});
    const day = days.find(d=>d.operatingDate===operatingDate)!;
    body.append(element('h4',operatingDate+' · '+dayStatus(day)));
    if (p.canDetermine && topology.working && day.ended) {
      const save = element('button','Determine '+day.operatingDate);
      save.type='button';
      form.oninput=()=>{save.disabled=date.value!==operatingDate || select.value!==reference;};
      save.onclick=()=>determine(p,day);
      body.append(save);
    }
    const history = result.receipts;
    if (history.length) host.drawTable('generation-receipts',body,'Recorded settlements',
      ['Receipt','Valued at','Known at','Realised','Estimated','Net','Gaps'],
      ['sequence','at','cutoff','realised','estimated','net','gaps'],
      zone=>history.map(h=>[String(h.sequence),displayExactInstant(h.valuationAt,zone),displayExactInstant(h.knownAt,zone),
        h.totals.realised,h.totals.estimated,h.totals.net,String(h.totals.gaps)]),
      history.map(h=>String(h.sequence)),[0,3,4,5,6],i=>{
        if (host.isDisabled()) return false;
        const request={tradeId:p.tradeId,operatingDate,sequence:history[i].sequence};
        void run(()=>host.api<Receipt>(root+'receipt',request),r=>{receipt=r;});
        return true;
      },true);
  }

  function renderLines(body:HTMLElement,result:Month) {
    const selected = receipt;
    if (selected) {
      if (!refreshRequired) {
        const current = element('button','Show current inputs');
        current.type='button';
        current.onclick=()=>{receipt=undefined;host.redraw();};
        body.append(current);
      }
      body.append(element('h4','Receipt '+selected.sequence+' · '+selected.operatingDate+' · Net '+selected.totals.net),
        userTime(selected.knownAt,host.zone(),'Known at '),
        auditDetails('Audit & technical details',[['Input SHA-256',selected.inputSha256]]));
      const changes=selected.changes;
      if (changes.length) host.drawTable('generation-changes',body,'Changes from receipt '+(selected.sequence-1),
        ['Start','Leg','Change','Before','After','Difference','Changed inputs'],
        ['start','side','label','before','after','difference','inputs'],
        zone=>changes.map(c=>[displayExactInstant(c.start,zone),sideName(c.side),changeLabel(c.label),
          c.beforeAmount??'—',c.afterAmount??'—',c.difference,c.inputs.map(k=>inputs[k]).join(', ')||'State only']),
        changes.map(c=>c.start+c.side),[3,4,5],undefined,true);
    }
    if (!selected && result.hours.length) {
      const hours = result.hours;
      const rollup = document.createElement('details');
      rollup.append(element('summary','Hourly reconciliation'));
      body.append(rollup);
      host.drawTable('generation-hours',rollup,'Hourly totals',
        ['Hour start','Award MWh','Meter MWh','Deviation MWh','Day-ahead','Deviation','Net','Gaps','Basis'],
        ['start','award','meter','energy','da','rt','net','gaps','basis'],
        zone=>hours.map(h=>[displayExactInstant(h.start,zone),h.totals.awardedMwh,h.totals.meteredMwh,h.totals.deviationMwh,
          h.totals.dayAhead,h.totals.deviation,h.totals.net,String(h.totals.gaps),basisText(h.basis)]),
        hours.map(h=>h.start),[1,2,3,4,5,6,7,8],undefined,true);
    }
    const lines=selected?.lines??result.lines;
    const details=document.createElement('section');
    host.drawTable('generation-lines',body,selected?'Receipt '+selected.sequence+' · Native intervals':'Current inputs · Native intervals',
      ['Start','Leg','Status','Award MWh','Expected MW','Meter MWh','Priced MWh','Price','Amount','Basis'],
      ['start','side','state','award','expected','meter','energy','price','amount','basis'],
      zone=>lines.map(l=>[displayExactInstant(l.start,zone),sideName(l.side),lineStatus(l),l.awardedMwh??'—',
        l.expectedMw??'—',l.meter?.value??'—',l.energyMwh??'—',l.price?.total??'—',l.amount??'—',basisText(l.basis)]),
      lines.map(l=>l.start+l.side),[3,4,5,6,7,8,9],i=>{
        const l=lines[i];
        const audit:[string,string][]=[];
        details.replaceChildren(element('h4',sideName(l.side)),userTime(l.start,host.zone()));
        for (const kind of ['award','instruction','available','meter'] as const) {
          const fact=l[kind];
          if (fact) {
            details.append(element('p',inputs[kind]+' · Revision '+fact.revision+' · '+(fact.value??'Withdrawn')));
            audit.push([inputs[kind]+' series',fact.seriesId]);
          }
        }
        for (const [name,price] of [['Settlement',l.price],['Reference',l.referencePrice]] as const) {
          if (!price) continue;
          details.append(element('p',name+' · Revision '+price.providerRevision+' · Energy '+price.energy+
            ' · Congestion '+price.congestion+' · Loss '+price.loss));
          audit.push([name+' price batch',price.batchId]);
        }
        if (audit.length) details.append(auditDetails('Audit & technical details',audit));
        return true;
      },true);
    body.append(details);
  }
  return {load,render,reset};
}
