import {renderRegularTable} from './regular-table.js';

type Venue='cme'|'ice';
type Revision='original'|'corrected';
type Row={
  venue:Venue;revision:Revision;businessDate:string;listing:string;source:string;sourceRevision:string;
  replaces:string|null;observedAt:string;publishedAt:string;knownAt:string;importedAt:string;price:string;
  margin:string;marginChange:string|null;currency:string;basePv:string;downPv:string;upPv:string;
  method:string;engineVersion:string;parameterRevision:string;receiptId:string;
};
type Desk={canImport:boolean;rows:Row[]};
type Options={
  api:<T>(path:string,body?:unknown)=>Promise<T>;act:(work:()=>Promise<void>)=>Promise<void>;
  busy:()=>boolean;identity:()=>string;instant:(value:string)=>string;
};
const venues=[['cme','CME'],['ice','ICE']] as const;
const revisionLabel=(revision:Revision)=>revision==='original'?'Original':'Correction';
const signed=(value:string)=>value==='0'||value.startsWith('-')?value:'+'+value;

function element<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,className?:string){
  const node=document.createElement(tag);
  if(text!==undefined)node.textContent=text;
  if(className)node.className=className;
  return node;
}

export function setupSyntheticExchangeMargin(host:HTMLElement,options:Options){
  const cards=host.querySelector<HTMLElement>('.exchange-margin-cards')!;
  const history=host.querySelector<HTMLElement>('.exchange-margin-history-grid')!;
  const details=host.querySelector<HTMLElement>('.exchange-margin-details')!;
  const status=host.querySelector<HTMLElement>('[role=status]')!;
  const permission=host.querySelector<HTMLElement>('.exchange-margin-permission')!;
  let importButtons:HTMLButtonElement[]=[];

  function sync(){
    for(const button of importButtons)button.disabled=options.busy();
  }

  function showDetail(row:Row){
    const fields=[
      ['Listing',row.listing],['Business date',row.businessDate],['Settlement price',row.price],
      ['Source revision',row.sourceRevision],...(row.replaces?[['Replaces',row.replaces]]:[]),
      ['Observed',options.instant(row.observedAt)],['Published',options.instant(row.publishedAt)],
      ['Knowledge cutoff',options.instant(row.knownAt)],['Imported',options.instant(row.importedAt)],
      ['Method',row.method],['Engine',row.engineVersion],['Parameters',row.parameterRevision],['Receipt',row.receiptId]
    ];
    const heading=element('h3',row.venue.toUpperCase()+' · '+revisionLabel(row.revision));
    const scenarios=element('dl',undefined,'exchange-margin-scenarios');
    for(const [label,value] of [['Down 10%',row.downPv],['Base',row.basePv],['Up 10%',row.upPv]]){
      const tile=element('div');
      tile.append(element('dt',label),element('dd',signed(value)+' '+row.currency));
      scenarios.append(tile);
    }
    const evidence=element('dl',undefined,'exchange-margin-evidence');
    for(const [label,value] of fields)evidence.append(element('dt',label),element('dd',value));
    details.replaceChildren(heading,element('p','Portfolio PV by scenario','exchange-margin-muted'),scenarios,evidence);
    details.hidden=false;
  }

  function bar(row:Row,max:number){
    const line=element('div',undefined,'exchange-margin-bar');
    line.dataset.revision=row.revision;
    const meter=element('meter');
    meter.min=0;
    meter.max=max;
    meter.value=Number(row.margin);
    meter.setAttribute('aria-label',revisionLabel(row.revision)+' estimate ('+row.currency+')');
    line.append(element('span',revisionLabel(row.revision)),meter,element('strong',row.margin));
    return line;
  }

  function render(desk:Desk,selected?:{venue:Venue;revision:Revision}){
    importButtons=[];
    permission.hidden=desk.canImport;
    cards.replaceChildren(...venues.map(([venue,label])=>{
      const rows=desk.rows.filter(row=>row.venue===venue);
      const original=rows.find(row=>row.revision==='original');
      const correction=rows.find(row=>row.revision==='corrected');
      const latest=correction??original;
      const card=element('article',undefined,'exchange-margin-venue');
      card.dataset.venue=venue;
      const head=element('div',undefined,'exchange-margin-venue-head');
      head.append(element('h2',label),element('span',!original?'Awaiting import':correction?'Correction imported':'Original imported','exchange-margin-state'));
      const metric=element('p',latest?.margin??'—','exchange-margin-metric');
      metric.append(element('span',latest?.currency??'XTS'));
      card.append(head,element('p','Initial margin estimate','exchange-margin-muted'),metric);
      if(correction?.marginChange!==null&&correction?.marginChange!==undefined)
        card.append(element('p',signed(correction.marginChange)+' '+correction.currency+' vs. original','exchange-margin-change'));
      if(latest){
        const bars=element('div',undefined,'exchange-margin-bars');
        const max=Math.max(...rows.map(row=>Number(row.margin)),1);
        bars.append(...rows.map(row=>bar(row,max)));
        card.append(bars);
      }
      if(desk.canImport&&!correction){
        const revision=original?'corrected':'original';
        const action=element('button',original?'Import correction':'Import original');
        action.type='button';
        action.setAttribute('aria-label',action.textContent+' for '+label);
        action.onclick=()=>void options.act(async()=>{
          status.textContent='';
          const updated=await options.api<Desk>('synthetic-exchange-margin/import',{venue,revision});
          render(updated,{venue,revision});
          status.textContent=label+' · '+revisionLabel(revision)+' retained.';
        });
        importButtons.push(action);
        card.append(action);
      }
      return card;
    }));
    renderRegularTable(history,'synthetic-exchange-margin',options.identity(),
      ['Venue','Revision','Business date','Settlement','Margin (XTS)','Change (XTS)'],
      desk.rows.map(row=>[row.venue.toUpperCase(),revisionLabel(row.revision),row.businessDate,row.price,row.margin,
        row.marginChange===null?'—':signed(row.marginChange)]),[3,4,5],options.busy,
      {onRowActivate:index=>showDetail(desk.rows[index])});
    const row=selected&&desk.rows.find(item=>item.venue===selected.venue&&item.revision===selected.revision);
    if(row)showDetail(row);
    else{details.hidden=true;details.replaceChildren();}
    sync();
  }

  async function load(){
    status.textContent='';
    cards.replaceChildren();history.replaceChildren();details.replaceChildren();
    details.hidden=true;permission.hidden=true;importButtons=[];
    render(await options.api<Desk>('synthetic-exchange-margin'));
  }

  return {load,sync};
}
