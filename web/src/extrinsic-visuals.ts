import {publicText} from './market-view.js';

// Shared pure-presentation visual components for extrinsic facility management GUIs
// (Battery Storage, Thermal Power Tolling, and Commercial Gas Storage).
// Numbers are parsed ONLY to place SVG marks and proportional bar widths; every figure
// displayed is an exact backend-supplied string with zero client-side financial math.

const SVG_NS='http://www.w3.org/2000/svg';

function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string){
 const node=document.createElement(tag);
 if(className)node.className=className;
 if(text!==undefined)node.textContent=publicText(text);
 return node;
}

export function svgNode<K extends keyof SVGElementTagNameMap>(tag:K,attrs:Record<string,string|number>={},text?:string){
 const node=document.createElementNS(SVG_NS,tag);
 for(const [k,v] of Object.entries(attrs))node.setAttribute(k,String(v));
 if(text!==undefined)node.textContent=text;
 return node;
}

export function parseVisualNumber(text:string|null|undefined):number{
 if(!text)return 0;
 const cleaned=text.replace(/,/g,'').trim();
 if(cleaned.includes('/')){
  const [n,d='1']=cleaned.split('/');
  const v=Number(n)/Number(d);
  return Number.isFinite(v)?v:0;
 }
 const v=Number(cleaned);
 return Number.isFinite(v)?v:0;
}

export type WaterfallSegment={
 id:string;
 label:string;
 displayValue:string;
 numericValue:number;
 tone:'intrinsic'|'extrinsic'|'fee'|'degradation'|'neutral';
 note?:string;
};

export type ValueWaterfallFootnote={
 label:string;
 value:string;
 note?:string;
 tone?:WaterfallSegment['tone'];
};

export type ValueWaterfallSpec={
 title:string;
 totalLabel:string;
 totalDisplayValue:string;
 currency:string;
 segments:readonly WaterfallSegment[];
 footnote?:ValueWaterfallFootnote;
};

/**
 * Proportional visual decomposition bar displaying additive backend-computed PV components
 * (Intrinsic, Extrinsic, Fees) with optional non-additive informational footnote (e.g. cycling wear).
 */
export function renderValueWaterfall(host:HTMLElement,spec:ValueWaterfallSpec):void{
 host.replaceChildren();
 const wrap=el('div','extrinsic-waterfall');
 const head=el('div','extrinsic-waterfall-head');
 head.append(
  el('span','extrinsic-waterfall-title',spec.title),
  el('strong','extrinsic-waterfall-total',`${spec.totalLabel}: ${spec.totalDisplayValue} ${spec.currency}`),
 );

 const nonZero=spec.segments.filter(s=>Math.abs(s.numericValue)>1e-9);
 const denom=nonZero.reduce((acc,s)=>acc+Math.abs(s.numericValue),0);

 const bar=el('div','extrinsic-waterfall-bar');
 bar.setAttribute('role','img');
 bar.setAttribute('aria-label',`${spec.title} · ${spec.totalLabel} ${spec.totalDisplayValue} ${spec.currency}`);

 const chips=el('div','extrinsic-waterfall-chips');
 const chipById=new Map<string,HTMLElement>();
 const segById=new Map<string,HTMLElement>();

 const setActive=(id:string|null)=>{
  for(const [key,node] of segById)node.classList.toggle('is-highlighted',id===key);
  for(const [key,node] of chipById)node.classList.toggle('is-highlighted',id===key);
 };

 if(denom>0){
  for(const seg of nonZero){
   const pct=Math.max(4,(Math.abs(seg.numericValue)/denom)*100);
   const piece=el('div',`extrinsic-waterfall-seg tone-${seg.tone}${seg.numericValue<0?' is-negative':''}`);
   piece.style.flex=`${pct.toFixed(2)} 1 0%`;
   piece.title=`${seg.label}: ${seg.displayValue} ${spec.currency}${seg.note?` · ${seg.note}`:''}`;
   piece.onmouseenter=()=>setActive(seg.id);
   piece.onmouseleave=()=>setActive(null);
   segById.set(seg.id,piece);
   bar.append(piece);
  }
 }else{
  const flat=el('div','extrinsic-waterfall-seg tone-neutral');
  flat.style.flex='1 1 100%';
  bar.append(flat);
 }

 for(const seg of spec.segments){
  const chip=el('div',`extrinsic-waterfall-chip tone-${seg.tone}`);
  const dot=el('i',`extrinsic-waterfall-dot tone-${seg.tone}${seg.numericValue<0?' is-negative':''}`);
  const meta=el('span','extrinsic-waterfall-chip-meta');
  meta.append(
   el('span','extrinsic-waterfall-chip-label',seg.label),
   el('strong','extrinsic-waterfall-chip-value',`${seg.displayValue} ${spec.currency}`),
  );
  if(seg.note)meta.append(el('span','extrinsic-waterfall-chip-note',seg.note));
  chip.append(dot,meta);
  chip.onmouseenter=()=>setActive(seg.id);
  chip.onmouseleave=()=>setActive(null);
  chipById.set(seg.id,chip);
  chips.append(chip);
 }

 wrap.append(head,bar,chips);
 if(spec.footnote){
  const fn=spec.footnote;
  const noteRow=el('div',`extrinsic-waterfall-footnote tone-${fn.tone??'neutral'}`);
  noteRow.append(
   el('i',`extrinsic-waterfall-dot tone-${fn.tone??'neutral'}`),
   el('span','extrinsic-waterfall-chip-label',fn.label),
   el('strong','extrinsic-waterfall-chip-value',`${fn.value} ${spec.currency}`),
  );
  if(fn.note)noteRow.append(el('span','extrinsic-waterfall-chip-note',`· ${fn.note}`));
  wrap.append(noteRow);
 }
 host.append(wrap);
}

export type FacilitySpecChip={label:string;value:string};

/** Compact factual ribbon of physical facility terms supplied by the backend. */
export function renderFacilitySpecRibbon(host:HTMLElement,chips:readonly FacilitySpecChip[]):void{
 host.replaceChildren();
 if(!chips.length)return;
 const ribbon=el('div','extrinsic-spec-ribbon');
 for(const c of chips){
  const item=el('div','extrinsic-spec-chip');
  item.append(el('span','extrinsic-spec-label',c.label),el('strong','extrinsic-spec-value',c.value));
  ribbon.append(item);
 }
 host.append(ribbon);
}

export type CrosshairDatum={
 index:number;
 xCenter:number;
 xLeft:number;
 width:number;
 title:string;
 metrics:readonly {label:string;value:string;tone?:string}[];
 markers?:readonly {y:number;className:string}[];
};

export type SvgCrosshairOptions={
 plotTop:number;
 plotBottom:number;
 emptyHint:string;
 data:readonly CrosshairDatum[];
};

/**
 * Interactive SVG crosshair + docked live inspection HUD with click/keyboard pin locking.
 * Pure presentation: displays exact backend interval/day strings on hover, focus, or click.
 */
export function attachSvgCrosshair(
 svg:SVGSVGElement,
 hudHost:HTMLElement,
 opts:SvgCrosshairOptions,
):void{
 hudHost.replaceChildren();
 if(!opts.data.length)return;

 const hud=el('div','extrinsic-hud');
 const hudHead=el('div','extrinsic-hud-head');
 const hudTitle=el('strong','extrinsic-hud-title',opts.emptyHint);
 const hudPinBadge=el('span','extrinsic-hud-pin');
 hudPinBadge.hidden=true;
 hudHead.append(hudTitle,hudPinBadge);
 const hudMetrics=el('div','extrinsic-hud-metrics');
 hud.append(hudHead,hudMetrics);
 hudHost.append(hud);

 const guide=svgNode('line',{
  x1:0,x2:0,y1:opts.plotTop,y2:opts.plotBottom,
  class:'extrinsic-crosshair-line',
  visibility:'hidden',
 });
 const markerGroup=svgNode('g',{class:'extrinsic-crosshair-markers',visibility:'hidden'});
 const hitGroup=svgNode('g',{class:'extrinsic-crosshair-hits'});
 svg.append(guide,markerGroup,hitGroup);

 let pinnedDatum:CrosshairDatum|null=null;

 const renderDatum=(d:CrosshairDatum|null)=>{
  if(!d){
   guide.setAttribute('visibility','hidden');
   markerGroup.setAttribute('visibility','hidden');
   hudTitle.textContent=publicText(opts.emptyHint);
   hudPinBadge.hidden=true;
   hudMetrics.replaceChildren();
   return;
  }
  guide.setAttribute('x1',d.xCenter.toFixed(1));
  guide.setAttribute('x2',d.xCenter.toFixed(1));
  guide.setAttribute('visibility','visible');
  markerGroup.replaceChildren();
  for(const m of d.markers??[]){
   markerGroup.append(svgNode('circle',{cx:d.xCenter.toFixed(1),cy:m.y.toFixed(1),r:3.8,class:m.className}));
  }
  markerGroup.setAttribute('visibility','visible');
  hudTitle.textContent=publicText(d.title);
  if(pinnedDatum===d){
   hudPinBadge.textContent='Pinned · click or press Enter to unpin';
   hudPinBadge.hidden=false;
  }else{
   hudPinBadge.textContent='Click or press Enter to pin';
   hudPinBadge.hidden=false;
  }
  hudMetrics.replaceChildren(...d.metrics.map(m=>{
   const cell=el('span',m.tone?`extrinsic-hud-metric tone-${m.tone}`:'extrinsic-hud-metric');
   cell.append(el('span','extrinsic-hud-metric-label',m.label),el('strong','extrinsic-hud-metric-value',m.value));
   return cell;
  }));
 };

 const togglePin=(d:CrosshairDatum)=>{
  pinnedDatum=pinnedDatum===d?null:d;
  renderDatum(d);
 };

 for(const d of opts.data){
  const rect=svgNode('rect',{
   x:d.xLeft.toFixed(1),
   y:opts.plotTop.toFixed(1),
   width:Math.max(0.5,d.width).toFixed(2),
   height:Math.max(1,opts.plotBottom-opts.plotTop).toFixed(1),
   fill:'transparent',
   class:'extrinsic-crosshair-hit',
   tabindex:0,
   role:'button',
   'aria-label':publicText(d.title),
  });
  rect.addEventListener('mouseenter',()=>{
   if(pinnedDatum===null)renderDatum(d);
  });
  rect.addEventListener('focus',()=>{
   if(pinnedDatum===null)renderDatum(d);
  });
  rect.addEventListener('blur',()=>{
   if(pinnedDatum===null)renderDatum(null);
  });
  rect.addEventListener('click',()=>togglePin(d));
  rect.addEventListener('keydown',event=>{
   const key=(event as KeyboardEvent).key;
   if(key==='Enter'||key===' '){
    event.preventDefault();
    togglePin(d);
   }
  });
  hitGroup.append(rect);
 }

 svg.addEventListener('mouseleave',()=>{
  if(pinnedDatum===null)renderDatum(null);
 });
}

/**
 * Formats a sensitivity refusal target into human curve names, supporting both
 * structured `{curves, month}` metadata and compound `"CURVE_A / CURVE_B (2026-07)"` strings.
 */
export function formatRefusalTarget(
 target:string,
 curveLabel:(code:string)=>string,
 curves?:readonly string[],
 month?:string|null,
):string{
 if(Array.isArray(curves)&&curves.length>0){
  const joined=curves.map(curveLabel).join(' / ');
  return month?`${joined} (${month})`:joined;
 }
 const match=/^(.*?)\s*\(([^()]+)\)$/.exec(target.trim());
 const rawCurves=match?match[1]:target;
 const suffix=match?` (${match[2]})`:'';
 const parts=rawCurves.split(/\s*\/\s*/).map(s=>s.trim()).filter(Boolean);
 if(!parts.length)return publicText(target);
 return `${parts.map(curveLabel).join(' / ')}${suffix}`;
}

export type ComparisonEntry<TView>={
 key:string;
 modelLabel:string;
 parameterSummary:string;
 totalDisplay:string;
 intrinsicDisplay:string;
 extrinsicDisplay:string;
 currency:string;
 extraMetricLabel:string;
 extraMetricValue:string;
 activeRecorded?:boolean;
 view:TView;
};

export type ModelComparisonBoard<TView>={
 record:(entry:ComparisonEntry<TView>)=>void;
 clear:()=>void;
 count:()=>number;
};

/**
 * Interactive side-by-side session comparison strip for stochastic evaluations on the same contract.
 * Displays exact backend evaluations evaluated in the current session with one-click reload into view.
 */
export function createModelComparisonBoard<TView>(
 host:HTMLElement,
 opts:{
  title?:string;
  onSelect:(entry:ComparisonEntry<TView>)=>void;
 },
):ModelComparisonBoard<TView>{
 const entries=new Map<string,ComparisonEntry<TView>>();
 let selectedKey:string|null=null;

 const render=()=>{
  host.replaceChildren();
  if(entries.size===0){
   host.hidden=true;
   return;
  }
  host.hidden=false;
  const wrap=el('div','extrinsic-compare-board');
  const head=el('div','extrinsic-compare-head');
  head.append(
   el('h4','storage-extrinsic-subhead',opts.title??'Session model comparison'),
   el('span','field-help',`${entries.size} evaluation${entries.size===1?'':'s'} compared in this session`),
  );
  const clearBtn=el('button','button-secondary extrinsic-compare-clear','Clear comparison');
  clearBtn.type='button';
  clearBtn.onclick=()=>{entries.clear();selectedKey=null;render();};
  head.append(clearBtn);

  const cards=el('div','extrinsic-compare-cards');
  for(const entry of entries.values()){
   const isSelected=entry.key===selectedKey;
   const card=el('div',`extrinsic-compare-card${isSelected?' is-selected':''}`);
   const top=el('div','extrinsic-compare-card-top');
   top.append(el('strong','extrinsic-compare-model',entry.modelLabel));
   if(entry.activeRecorded)top.append(el('span','extrinsic-compare-badge','Active policy'));
   const paramLine=el('p','extrinsic-compare-params',entry.parameterSummary);
   const metrics=el('dl','extrinsic-compare-dl');
   const addMetric=(k:string,v:string,accent=false)=>{
    const dt=el('dt','',k);
    const dd=el('dd',accent?'is-accent':'',v);
    metrics.append(dt,dd);
   };
   addMetric('Total PV',`${entry.totalDisplay} ${entry.currency}`,true);
   addMetric('Intrinsic',`${entry.intrinsicDisplay} ${entry.currency}`);
   addMetric('Extrinsic',`${entry.extrinsicDisplay} ${entry.currency}`,true);
   addMetric(entry.extraMetricLabel,entry.extraMetricValue);

   const loadBtn=el('button',isSelected?'button-secondary extrinsic-compare-load':'extrinsic-compare-load',isSelected?'Viewing':'Inspect');
   loadBtn.type='button';
   loadBtn.disabled=isSelected;
   loadBtn.onclick=()=>{
    selectedKey=entry.key;
    opts.onSelect(entry);
    render();
   };
   card.append(top,paramLine,metrics,loadBtn);
   cards.append(card);
  }

  wrap.append(head,cards);
  host.append(wrap);
 };

 render();
 return {
  record(entry:ComparisonEntry<TView>){
   const prior=entries.get(entry.key);
   entries.set(entry.key,prior?.activeRecorded&&!entry.activeRecorded?{...entry,activeRecorded:true}:entry);
   selectedKey=entry.key;
   render();
  },
  clear(){
   entries.clear();
   selectedKey=null;
   render();
  },
  count:()=>entries.size,
 };
}
