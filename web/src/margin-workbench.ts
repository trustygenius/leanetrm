import {renderDataGrid,emptyGridLayout,type GridHandle,type GridLayout} from './data-grid.js';
import {renderChart,clearChart} from './chart-view.js';
import {userTime} from './user-time-display.js';
import {
 auditDetails,marginComponentLabel,marginExclusionReasonLabel,
 marginMethodFamilyLabel,marginResultKindLabel
} from './display-labels.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type MarginReadContext={
 snapshotId:string;
 convention:string;
 knowledgeMode:'current'|'retained';
 contextId?:string|null;
};

export type MarginBookChoice={id:string;name:string;portfolioId:string;portfolioName:string;futuresCount:number};
export type MarginPortfolioChoice={id:string;name:string;bookCount:number;futuresCount:number};
export type MarginMethodologyDescriptor={
 id:string;label:string;methodFamily:string;methodVersion:string;resultKind:string;
 requiresExternalEntitlement:boolean;summary:string;
};
export type MarginCatalogResponse={
 convention:string;valuationAtUtc:string;knowledgeCutoffUtc:string;working:boolean;
 totalFuturesPositions:number;valuedFuturesPositions:number;unvaluedFuturesPositions:number;
 books:MarginBookChoice[];portfolios:MarginPortfolioChoice[];methodologies:MarginMethodologyDescriptor[];
};
export type MarginCurrencySummary={
 currencyCode:string;currencyDisplayCode:string;portfolioInitialMargin:string;maintenanceMargin:string|null;
 standaloneImSum:string;nettingBenefit:string;portfolioBasePv:string|null;portfolioDownPv:string|null;portfolioUpPv:string|null;
 totalExecutionPnl:string;worstScenario:string;contractCount:number;tradePositionCount:number;
 inputSha256:string;outputSha256:string;
};
export type MarginContractAttribution={
 contractKey:string;exchangeCode:string;productCode:string;futuresSeriesCode:string;commodityCode:string;
 curveCode:string;maturityPeriod:string;currencyCode:string;currencyDisplayCode:string;bookNames:string;
 longLots:string;shortLots:string;netLots:string;markPrice:string;shockSize:string|null;
 basePv:string|null;downShockPv:string|null;upShockPv:string|null;standaloneIm:string;portfolioContribution:string|null;
 executionPnl:string;grossNotional:string;positionCount:number;
};
export type MarginComponentLine={
 currencyCode:string;currencyDisplayCode:string;component:string;groupCode:string|null;amount:string;explanation:string;
};
export type MarginExcludedPosition={
 tradeId:string;bindingId:string;tradeReference?:string;bookName:string;exchangeCode:string;productCode:string;
 futuresSeriesCode:string;curveCode:string;signedLots:string;reason:string;
};
export type MarginEvaluateResponse={
 methodology:string;adapterId:string;methodFamily:string;methodVersion:string;softwareVersion:string;
 parameterSetVersion:string;resultKind:string;isOfficialClearingStatement:boolean;grossPositionMargined:boolean;
 valuationAtUtc:string;knowledgeCutoffUtc:string;provenanceNotice:string;
 currencySummaries:MarginCurrencySummary[];contracts:MarginContractAttribution[];
 components:MarginComponentLine[];excludedPositions:MarginExcludedPosition[];
};

type MethodologyId='NativeScenarioScan'|'LocalSpanRiskArray'|'BcbsIoscoSchedule';
type TableName='contracts'|'components'|'excluded';

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(css)n.className=css;
 return n;
};
const rawNum=(value:string|null|undefined)=>value?value.replace(/^\+/,''):'';
const isPositiveDecimal=(text:string)=>/^(?:0\.[0-9]*[1-9][0-9]*|[1-9][0-9]*(?:\.[0-9]+)?)$/.test(text);
const isNonNegDecimal=(text:string)=>/^(?:0(?:\.0+)?|0\.[0-9]*[1-9][0-9]*|[1-9][0-9]*(?:\.[0-9]+)?)$/.test(text);

const scenarioLabels:Record<string,string>={
 DownShock:'Down price shock',
 UpShock:'Up price shock',
 Flat:'Zero loss (flat)',
 Span16PointWorst:'16-scenario SPAN worst',
 Schedule_Posted:'BCBS–IOSCO Posted',
 Schedule_Received:'BCBS–IOSCO Received',
};

const fallbackMethodLabels:Record<string,string>={
 NativeScenarioScan:'Futures Scenario Scan (PV)',
 LocalSpanRiskArray:'16-Scenario SPAN Risk Array (Clean-Room)',
 BcbsIoscoSchedule:'BCBS-IOSCO Standardized Schedule (NGR)',
};

/**
 * Interactive Futures Margin Analytics workbench (Risk -> Margin, D532).
 * Presentation-only: all valuations, scenario PV shocks, SPAN risk arrays, BCBS-IOSCO schedules
 * and deterministic SHA-256 audit receipts are produced by the managed backend.
 */
export function setupMarginWorkbench(root:HTMLElement,o:{
 api:Api;
 context:()=>MarginReadContext;
 zone:()=>string;
 busy:()=>boolean;
}){
 let epoch=0,actionToken=0,working=false;
 let catalog:MarginCatalogResponse|undefined;
 let evaluation:MarginEvaluateResponse|undefined;
 let selectedCurrency:string|undefined;
 let selectedContractKey:string|undefined;

 let scopeValue='all';
 let methodology:MethodologyId='NativeScenarioScan';
 let grossPositionMargined=false;
 let shockFraction='0.10';
 let maintenanceRatio='';
 let priceScanFraction='0.10';
 let intraCommoditySpreadRate='0';
 let extremeMoveMultiplier='3.0';
 let extremeMoveCoverFraction='0.35';
 let initialToMaintenanceRatio='1.10';
 let direction:'Posted'|'Received'='Posted';
 let commodityAddOnRate='0.15';
 let netToGrossRatio='0.60';

 const tables=new Map<TableName,GridHandle>(),layouts=new Map<string,GridLayout>();
 const chartHosts=new Set<HTMLElement>();

 root.replaceChildren();
 root.classList.add('margin-workbench');

 const provenance=node('section',undefined,'margin-provenance-banner');provenance.dataset.margin='provenance';
 const statusLine=node('p',undefined,'margin-message');statusLine.dataset.margin='message';statusLine.setAttribute('role','status');
 const configCard=node('section',undefined,'margin-config-card');configCard.dataset.margin='config-card';
 const resultsHost=node('div',undefined,'margin-results');resultsHost.dataset.margin='results';

 root.append(provenance,statusLine,configCard,resultsHost);

 const isDisabled=()=>o.busy()||working;
 const cleanIso=(iso:string)=>iso.replace(/(\.\d{3})\d+/,'$1');
 const timeNode=(iso:string)=>userTime(cleanIso(iso),o.zone());
 const methodName=(id:string)=>catalog?.methodologies.find(m=>m.id===id)?.label??fallbackMethodLabels[id]??marginMethodFamilyLabel(id);
 const groupLabel=(code:string|null)=>!code||code.toUpperCase()==='PORTFOLIO'?'Portfolio':code;
 const contractLabel=(c:MarginContractAttribution)=>`${c.exchangeCode} ${c.productCode} · ${c.maturityPeriod} (${c.futuresSeriesCode})`;

 function clearTable(name:TableName){
  const grid=tables.get(name);if(!grid)return;
  if(grid.ready())layouts.set(name,grid.layout());
  grid.destroy();tables.delete(name);
 }
 function clearAllTables(){for(const name of [...tables.keys()])clearTable(name);}
 function clearAllCharts(){for(const h of chartHosts)clearChart(h);chartHosts.clear();}

 function drawTable(
  name:TableName,parent:HTMLElement,title:string,headers:string[],keys:string[],
  rows:string[][],rowKeys:string[],numeric:number[],open?:(index:number)=>boolean,displayRows?:string[][]
 ){
  clearTable(name);
  const section=node('section',undefined,'exchange-intake-table');
  const host=node('div');host.dataset.marginTable=name;host.setAttribute('aria-label',title);
  section.append(node('h4',title),host);parent.append(section);
  tables.set(name,renderDataGrid(host,'margin-workbench-'+name,JSON.stringify([name,evaluation?.methodology,selectedCurrency,evaluation?.valuationAtUtc]),headers,rows,numeric,isDisabled,{
   keys,rowKeys,searchText:(displayRows??rows).map(r=>r.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,
   layout:layouts.get(name)??emptyGridLayout(),onLayout:next=>layouts.set(name,next),stretch:true,
   ...displayRows?{displayRows}:{},
   ...open?{onRowOpen:open,onRowSelect:open}:{}
  }));
 }

 function renderProvenance(){
  provenance.replaceChildren();
  const lead=node('div',undefined,'margin-provenance-lead');
  lead.append(
   node('span','INTERNAL ESTIMATE','margin-provenance-pill'),
   node('strong','Futures margin analytics'),
   node('span','Internal analytical estimate only — not an official exchange or clearing-house margin call. All shocks and parameters are explicit inputs.')
  );
  provenance.append(lead);
  if(catalog){
   const meta=node('div',undefined,'margin-provenance-meta');
   const valSpan=node('span');valSpan.append('Valuation time: ',timeNode(catalog.valuationAtUtc));
   const cutSpan=node('span');cutSpan.append('Knowledge cutoff: ',timeNode(catalog.knowledgeCutoffUtc));
   meta.append(
    valSpan,
    cutSpan,
    node('span',`Booked futures: ${catalog.valuedFuturesPositions} valued / ${catalog.totalFuturesPositions} total${catalog.unvaluedFuturesPositions?` (${catalog.unvaluedFuturesPositions} unvalued)`:''}`),
    node('span',catalog.working?'Working data':'Historical view (read-only)')
   );
   provenance.append(meta);
  }
 }

 function renderConfigCard(){
  configCard.replaceChildren();
  if(!catalog){
   configCard.append(node('p','Select an active market close to inspect visible futures books and run margin analytics.','exchange-intake-empty'));
   return;
  }

  const form=node('form',undefined,'margin-config-form');form.dataset.margin='config-form';form.noValidate=true;
  const header=node('div',undefined,'margin-config-head');
  header.append(node('h3','Portfolio scope & explicit margin parameters'));
  const reloadBtn=node('button','Reload portfolio catalog','secondary');
  reloadBtn.type='button';reloadBtn.dataset.margin='reload-catalog';reloadBtn.disabled=isDisabled();
  reloadBtn.onclick=()=>{if(!isDisabled())void loadCatalog();};
  header.append(reloadBtn);
  form.append(header);

  const topGrid=node('div',undefined,'margin-config-grid');

  const scopeLabel=node('label','Book / portfolio scope');
  const scopeSel=node('select');scopeSel.dataset.margin='scope';
  scopeSel.append(new Option(`All visible futures books (${catalog.totalFuturesPositions} positions)`,'all'));
  if(catalog.portfolios.length){
   const pg=document.createElement('optgroup');pg.label='Portfolios';
   for(const p of catalog.portfolios)pg.append(new Option(`${p.name} (${p.bookCount} books · ${p.futuresCount} positions)`,`portfolio:${p.id}`));
   scopeSel.append(pg);
  }
  if(catalog.books.length){
   const bg=document.createElement('optgroup');bg.label='Books';
   for(const b of catalog.books)bg.append(new Option(`${b.name} · ${b.portfolioName} (${b.futuresCount} positions)`,`book:${b.id}`));
   scopeSel.append(bg);
  }
  const hasScope=[...scopeSel.options].some(opt=>opt.value===scopeValue);
  if(!hasScope)scopeValue='all';
  scopeSel.value=scopeValue;
  scopeSel.onchange=()=>{scopeValue=scopeSel.value;};
  scopeLabel.append(scopeSel);

  const methodLabel=node('label','Margin methodology');
  const methodSel=node('select');methodSel.dataset.margin='methodology';
  for(const m of catalog.methodologies)methodSel.append(new Option(m.label,m.id));
  methodSel.value=methodology;
  methodLabel.append(methodSel);

  topGrid.append(scopeLabel,methodLabel);
  form.append(topGrid);

  const methodDesc=node('p',undefined,'margin-method-summary');methodDesc.dataset.margin='method-summary';
  const paramsHost=node('div',undefined,'margin-params-grid');paramsHost.dataset.margin='params';
  form.append(methodDesc,paramsHost);

  const renderMethodParams=()=>{
   const desc=catalog!.methodologies.find(m=>m.id===methodology);
   methodDesc.textContent=desc
    ?`${desc.summary} (${marginMethodFamilyLabel(desc.methodFamily)} · ${marginResultKindLabel(desc.resultKind)})`
    :'';
   paramsHost.replaceChildren();

   const addText=(label:string,key:string,val:string,placeholder:string,onChange:(v:string)=>void)=>{
    const l=node('label',label);
    const inp=node('input');inp.type='text';inp.dataset.margin=key;inp.value=val;inp.placeholder=placeholder;
    inp.disabled=isDisabled();
    inp.oninput=()=>onChange(inp.value);
    l.append(inp);paramsHost.append(l);
   };
   const addGrossCheckbox=()=>{
    const l=node('label',undefined,'margin-check-field');
    const cb=node('input');cb.type='checkbox';cb.dataset.margin='param-gross';cb.checked=grossPositionMargined;
    cb.disabled=isDisabled();
    cb.onchange=()=>{grossPositionMargined=cb.checked;};
    l.append(cb,node('span','Gross position margined (no long/short offset)'));
    paramsHost.append(l);
   };

   if(methodology==='NativeScenarioScan'){
    addText('Price shock fraction (e.g. 0.10 = ±10%)','param-shock',shockFraction,'0.10',v=>{shockFraction=v;});
    addText('Maintenance ratio (optional, blank = omitted)','param-maint-ratio',maintenanceRatio,'e.g. 0.90',v=>{maintenanceRatio=v;});
    addGrossCheckbox();
   }else if(methodology==='LocalSpanRiskArray'){
    addText('Price scan fraction (e.g. 0.10 = ±10%)','param-scan',priceScanFraction,'0.10',v=>{priceScanFraction=v;});
    addText('Intra-commodity spread charge (per paired lot)','param-intra',intraCommoditySpreadRate,'0',v=>{intraCommoditySpreadRate=v;});
    addText('Extreme move multiplier (> 1.0)','param-extreme-mult',extremeMoveMultiplier,'3.0',v=>{extremeMoveMultiplier=v;});
    addText('Extreme move cover fraction (0..1)','param-extreme-cover',extremeMoveCoverFraction,'0.35',v=>{extremeMoveCoverFraction=v;});
    addText('Initial / maintenance ratio (≥ 1.0)','param-init-maint',initialToMaintenanceRatio,'1.10',v=>{initialToMaintenanceRatio=v;});
    addGrossCheckbox();
   }else{
    const dirLabel=node('label','Margin direction');
    const dirSel=node('select');dirSel.dataset.margin='param-direction';dirSel.disabled=isDisabled();
    dirSel.append(new Option('Posted (deliver initial margin)','Posted'),new Option('Received (collect initial margin)','Received'));
    dirSel.value=direction;
    dirSel.onchange=()=>{direction=dirSel.value==='Received'?'Received':'Posted';};
    dirLabel.append(dirSel);paramsHost.append(dirLabel);
    addText('Commodity add-on rate (e.g. 0.15 = 15%)','param-addon',commodityAddOnRate,'0.15',v=>{commodityAddOnRate=v;});
    addText('Net-to-Gross ratio (NGR, 0..1)','param-ngr',netToGrossRatio,'0.60',v=>{netToGrossRatio=v;});
   }
  };

  methodSel.onchange=()=>{
   methodology=methodSel.value as MethodologyId;
   renderMethodParams();
  };
  renderMethodParams();

  const actions=node('div',undefined,'margin-config-actions');
  const runBtn=node('button','Run margin assessment');runBtn.type='submit';runBtn.dataset.margin='evaluate-submit';runBtn.disabled=isDisabled();
  actions.append(runBtn);
  form.append(actions);

  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const payload=buildEvaluatePayload();
   if(typeof payload==='string'){statusLine.textContent=payload;return;}
   void runEvaluate(payload);
  };

  configCard.append(form);
 }

 function buildEvaluatePayload():Record<string,unknown>|string{
  let ctx:MarginReadContext;
  try{ctx=o.context();}catch(err){return err instanceof Error?err.message:String(err);}
  if(!ctx.snapshotId)return 'Select an active market close before running margin analytics.';

  const bookIds=scopeValue.startsWith('book:')?[scopeValue.slice(5)]:null;
  const portfolioIds=scopeValue.startsWith('portfolio:')?[scopeValue.slice(10)]:null;

  if(methodology==='NativeScenarioScan'){
   const shock=shockFraction.trim();
   if(!isPositiveDecimal(shock))return 'Supply an explicit positive price shock fraction (for example 0.10) before running Futures Scenario Scan.';
   const maint=maintenanceRatio.trim();
   if(maint&&!isPositiveDecimal(maint))return 'Maintenance ratio must be a positive decimal or left blank.';
   return {
    context:ctx,methodology,bookIds,portfolioIds,grossPositionMargined,
    shockFraction:shock,maintenanceRatio:maint||null
   };
  }
  if(methodology==='LocalSpanRiskArray'){
   const scan=priceScanFraction.trim(),intra=intraCommoditySpreadRate.trim(),extM=extremeMoveMultiplier.trim(),extC=extremeMoveCoverFraction.trim(),imr=initialToMaintenanceRatio.trim();
   if(!isPositiveDecimal(scan))return 'Supply an explicit positive price scan fraction (for example 0.10) for 16-Scenario SPAN.';
   if(!isNonNegDecimal(intra))return 'Supply a non-negative intra-commodity spread charge (0 or positive) for 16-Scenario SPAN.';
   if(!isPositiveDecimal(extM))return 'Supply an explicit extreme move multiplier (> 1.0, for example 3.0) for 16-Scenario SPAN.';
   if(!isPositiveDecimal(extC))return 'Supply an explicit extreme move cover fraction (0..1, for example 0.35) for 16-Scenario SPAN.';
   if(!isPositiveDecimal(imr))return 'Supply an explicit initial/maintenance ratio (≥ 1.0, for example 1.10) for 16-Scenario SPAN.';
   return {
    context:ctx,methodology,bookIds,portfolioIds,grossPositionMargined,
    priceScanFraction:scan,intraCommoditySpreadRate:intra,extremeMoveMultiplier:extM,
    extremeMoveCoverFraction:extC,initialToMaintenanceRatio:imr
   };
  }
  const addOn=commodityAddOnRate.trim(),ngr=netToGrossRatio.trim();
  if(!isPositiveDecimal(addOn))return 'Supply an explicit positive commodity add-on rate (for example 0.15) for BCBS–IOSCO schedule.';
  if(!isNonNegDecimal(ngr))return 'Supply an explicit Net-to-Gross ratio between 0 and 1 (for example 0.60) for BCBS–IOSCO schedule.';
  return {
   context:ctx,methodology,bookIds,portfolioIds,grossPositionMargined:false,
   direction,commodityAddOnRate:addOn,netToGrossRatio:ngr
  };
 }

 async function runEvaluate(payload:Record<string,unknown>){
  const token=++actionToken,ticket=++epoch;working=true;sync();
  statusLine.textContent=`Running ${methodName(methodology)} on live futures books…`;
  try{
   const res=await o.api<MarginEvaluateResponse>('margin/evaluate',payload);
   if(ticket!==epoch)return;
   evaluation=res;
   selectedCurrency=res.currencySummaries[0]?.currencyCode;
   selectedContractKey=undefined;
   renderResults();
   const ccyNote=res.currencySummaries.length
    ?res.currencySummaries.map(s=>`${s.portfolioInitialMargin} ${s.currencyDisplayCode}`).join(', ')
    :'no valued futures positions in scope';
   statusLine.textContent=`Completed ${methodName(res.methodology)} · Portfolio IM: ${ccyNote}${res.excludedPositions.length?` · ${res.excludedPositions.length} position(s) excluded`:''}.`;
  }catch(error){
   if(ticket===epoch)statusLine.textContent=error instanceof Error?error.message:String(error);
  }finally{
   if(token===actionToken){working=false;sync();}
  }
 }

 function renderResults(){
  clearAllCharts();clearAllTables();resultsHost.replaceChildren();
  if(!evaluation)return;

  if(!evaluation.currencySummaries.length){
   resultsHost.append(node('p','No valued futures positions were available in the selected scope for this methodology.','exchange-intake-empty'));
   if(evaluation.excludedPositions.length)renderExcludedSection(evaluation.excludedPositions);
   return;
  }

  if(evaluation.currencySummaries.length>1){
   const ccyTabs=node('div',undefined,'page-tabs margin-currency-tabs');ccyTabs.dataset.margin='currency-tabs';
   for(const s of evaluation.currencySummaries){
    const btn=node('button',`${s.currencyDisplayCode} (${s.contractCount} contracts)`,'side-panel-tab');
    btn.type='button';btn.classList.toggle('active',s.currencyCode===selectedCurrency);
    btn.setAttribute('aria-selected',String(s.currencyCode===selectedCurrency));
    btn.onclick=()=>{if(isDisabled())return;selectedCurrency=s.currencyCode;selectedContractKey=undefined;renderResults();};
    ccyTabs.append(btn);
   }
   resultsHost.append(ccyTabs);
  }

  const summary=evaluation.currencySummaries.find(s=>s.currencyCode===selectedCurrency)??evaluation.currencySummaries[0];
  selectedCurrency=summary.currencyCode;
  const ccy=summary.currencyDisplayCode;
  const ccyContracts=evaluation.contracts.filter(c=>c.currencyCode===summary.currencyCode);
  const ccyComponents=evaluation.components.filter(c=>c.currencyCode===summary.currencyCode);

  const kpiGrid=node('div',undefined,'margin-kpi-grid');kpiGrid.dataset.margin='summary';
  const addKpi=(label:string,value:string,sub:string,key:string,tone?:'accent'|'gain'|'warn')=>{
   const card=node('div',undefined,'margin-kpi-card');card.dataset.marginKpi=key;
   if(tone)card.dataset.tone=tone;
   card.append(
    node('span',label,'margin-kpi-label'),
    node('strong',value,'margin-kpi-value'),
    node('small',sub,'margin-kpi-sub')
   );
   kpiGrid.append(card);
  };
  addKpi('Portfolio Initial Margin',`${summary.portfolioInitialMargin} ${ccy}`,`${evaluation.grossPositionMargined?'Gross margined':evaluation.methodology==='NativeScenarioScan'?'Parallel ±shock across currency':'Netted portfolio'} · ${summary.contractCount} contracts`,'portfolio-im','accent');
  addKpi('Maintenance Margin',summary.maintenanceMargin?`${summary.maintenanceMargin} ${ccy}`:'—',summary.maintenanceMargin?'Explicit ratio / SPAN maintenance':'Not requested (optional)','maintenance-im');
  addKpi(evaluation.methodology==='BcbsIoscoSchedule'?'Gross Schedule IM':'Standalone IM Sum',`${summary.standaloneImSum} ${ccy}`,`${summary.tradePositionCount} trade position(s) in scope`,'standalone-im');
  addKpi(evaluation.methodology==='BcbsIoscoSchedule'?'NGR Relief':'Portfolio Netting Benefit',`${summary.nettingBenefit} ${ccy}`,'Standalone sum minus portfolio IM','netting-benefit',summary.nettingBenefit!=='0'&&summary.nettingBenefit!=='0.00'?'gain':undefined);
  addKpi('Worst-Case Scenario',scenarioLabels[summary.worstScenario]??summary.worstScenario,`Execution P&L: ${summary.totalExecutionPnl} ${ccy}`,'worst-scenario');
  addKpi('Coverage',`${summary.tradePositionCount} valued / ${evaluation.excludedPositions.length} excluded`,evaluation.excludedPositions.length?'Inspect excluded positions below':'All visible futures positions covered','coverage',evaluation.excludedPositions.length?'warn':undefined);
  resultsHost.append(kpiGrid);

  if(ccyContracts.length){
   const chartGrid=node('div',undefined,'margin-chart-grid');chartGrid.dataset.margin='charts';
   resultsHost.append(chartGrid);

   const ladderHost=node('div',undefined,'margin-chart-card');ladderHost.dataset.margin='chart-scenarios';
   chartGrid.append(ladderHost);chartHosts.add(ladderHost);
   if(evaluation.methodology==='NativeScenarioScan'){
    renderChart(ladderHost,{
     title:'Scenario PV Shock Ladder',
     subtitle:`Present value per contract (${ccy}) · Base vs Down/Up shock`,
     axis:'category',categoryTitle:'Contract',unit:ccy,kind:'bar',
     series:[
      {name:'Base PV',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.basePv}))},
      {name:'Down-shock PV',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.downShockPv}))},
      {name:'Up-shock PV',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.upShockPv}))}
     ]
    });
   }else if(evaluation.methodology==='BcbsIoscoSchedule'){
    renderChart(ladderHost,{
     title:'Gross vs Net Schedule Margin by Contract',
     subtitle:`BCBS–IOSCO NGR scaling (${ccy})`,
     axis:'category',categoryTitle:'Contract',unit:ccy,kind:'bar',
     series:[
      {name:'Gross schedule IM',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.standaloneIm}))},
      {name:'NGR-adjusted IM',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.portfolioContribution}))}
     ]
    });
   }else{
    renderChart(ladderHost,{
     title:'SPAN Down vs Up Scan Exposure',
     subtitle:`Per-contract signed scan impact (${ccy})`,
     axis:'category',categoryTitle:'Contract',unit:ccy,kind:'bar',
     series:[
      {name:'Down-move impact',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.downShockPv}))},
      {name:'Up-move impact',points:ccyContracts.map(c=>({x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,y:c.upShockPv}))}
     ]
    });
   }

   const attrHost=node('div',undefined,'margin-chart-card');attrHost.dataset.margin='chart-attribution';
   chartGrid.append(attrHost);chartHosts.add(attrHost);
   renderChart(attrHost,{
    title:evaluation.methodology==='BcbsIoscoSchedule'?'Gross Schedule IM by Contract':'Standalone Initial Margin by Contract',
    subtitle:`${ccyContracts.length} contract(s) · exact amounts (${ccy})`,
    axis:'category',categoryTitle:'Contract',unit:ccy,kind:'bar',orientation:'horizontal',
    series:[{
     name:evaluation.methodology==='BcbsIoscoSchedule'?'Gross Schedule IM':'Standalone IM',
     points:ccyContracts.map(c=>({
      x:c.contractKey,label:`${c.futuresSeriesCode} (${c.maturityPeriod})`,
      y:c.standaloneIm,text:`${c.standaloneIm} ${ccy}`
     }))
    }]
   });
  }

  const detailHost=node('section',undefined,'exchange-intake-detail');detailHost.dataset.margin='contract-detail';
  if(evaluation.methodology==='BcbsIoscoSchedule'){
   drawTable('contracts',resultsHost,`Contract & position schedule attribution (${ccy})`,
    ['Contract','Curve','Maturity','Books','Long','Short','Net','Mark','Add-on Rate','Gross IM','Net IM (NGR)','Execution P&L','Notional'],
    ['contract','curve','maturity','books','long','short','net','mark','addOn','grossIm','netIm','pnl','notional'],
    ccyContracts.map(c=>[
     c.contractKey,c.curveCode,c.maturityPeriod,c.bookNames,
     rawNum(c.longLots),rawNum(c.shortLots),rawNum(c.netLots),rawNum(c.markPrice),rawNum(c.shockSize),
     rawNum(c.standaloneIm),rawNum(c.portfolioContribution),rawNum(c.executionPnl),rawNum(c.grossNotional)
    ]),
    ccyContracts.map(c=>c.contractKey),[4,5,6,7,8,9,10,11,12],
    index=>{selectedContractKey=ccyContracts[index].contractKey;renderContractDetail(detailHost,ccyContracts[index],evaluation!.methodology);return true;},
    ccyContracts.map(c=>[
     contractLabel(c),c.curveCode,c.maturityPeriod,c.bookNames,
     c.longLots,c.shortLots,c.netLots,c.markPrice,c.shockSize??'—',
     c.standaloneIm,c.portfolioContribution??'—',c.executionPnl,c.grossNotional
    ]));
  }else{
   drawTable('contracts',resultsHost,`Contract & position margin attribution (${ccy})`,
    ['Contract','Curve','Maturity','Books','Long','Short','Net','Mark','Shock/Scan','Base PV','Down PV','Up PV','Standalone IM','Execution P&L','Notional'],
    ['contract','curve','maturity','books','long','short','net','mark','shock','basePv','downPv','upPv','im','pnl','notional'],
    ccyContracts.map(c=>[
     c.contractKey,c.curveCode,c.maturityPeriod,c.bookNames,
     rawNum(c.longLots),rawNum(c.shortLots),rawNum(c.netLots),rawNum(c.markPrice),rawNum(c.shockSize),
     rawNum(c.basePv),rawNum(c.downShockPv),rawNum(c.upShockPv),rawNum(c.standaloneIm),rawNum(c.executionPnl),rawNum(c.grossNotional)
    ]),
    ccyContracts.map(c=>c.contractKey),[4,5,6,7,8,9,10,11,12,13,14],
    index=>{selectedContractKey=ccyContracts[index].contractKey;renderContractDetail(detailHost,ccyContracts[index],evaluation!.methodology);return true;},
    ccyContracts.map(c=>[
     contractLabel(c),c.curveCode,c.maturityPeriod,c.bookNames,
     c.longLots,c.shortLots,c.netLots,c.markPrice,c.shockSize??'—',
     c.basePv??'—',c.downShockPv??'—',c.upShockPv??'—',c.standaloneIm,c.executionPnl,c.grossNotional
    ]));
  }

  if(ccyContracts.length){
   resultsHost.append(detailHost);
   const chosen=ccyContracts.find(c=>c.contractKey===selectedContractKey)??ccyContracts[0];
   selectedContractKey=chosen.contractKey;
   renderContractDetail(detailHost,chosen,evaluation.methodology);
  }

  if(ccyComponents.length){
   drawTable('components',resultsHost,`Margin component breakdown (${ccy})`,
    ['Component','Group','Currency','Amount','Explanation'],
    ['component','group','currency','amount','explanation'],
    ccyComponents.map(c=>[c.component,c.groupCode??'PORTFOLIO',c.currencyDisplayCode,rawNum(c.amount),c.explanation]),
    ccyComponents.map((c,i)=>`${c.component}:${c.groupCode??''}:${i}`),[3],undefined,
    ccyComponents.map(c=>[marginComponentLabel(c.component),groupLabel(c.groupCode),c.currencyDisplayCode,c.amount,c.explanation]));
  }

  if(evaluation.excludedPositions.length)renderExcludedSection(evaluation.excludedPositions);

  const auditCard=node('section',undefined,'margin-audit-card');auditCard.dataset.margin='audit';
  auditCard.append(node('h4','Assessment receipt & provenance'));
  const facts=node('dl',undefined,'exchange-intake-facts');
  const addF=(dt:string,dd:string|HTMLElement)=>{const val=node('dd');val.append(dd);facts.append(node('dt',dt),val);};
  addF('Methodology',`${methodName(evaluation.methodology)} (${marginMethodFamilyLabel(evaluation.methodFamily)})`);
  addF('Result classification',`${marginResultKindLabel(evaluation.resultKind)} · Official clearing call: ${evaluation.isOfficialClearingStatement?'Yes':'No'}`);
  addF('Valuation time',timeNode(evaluation.valuationAtUtc));
  addF('Knowledge cutoff',timeNode(evaluation.knowledgeCutoffUtc));
  auditCard.append(
   facts,
   node('p',evaluation.provenanceNotice,'exchange-intake-note'),
   auditDetails('Audit & technical details',[
    ['Adapter',evaluation.adapterId],
    ['Method version',evaluation.methodVersion],
    ['Software version',evaluation.softwareVersion],
    ['Parameter set',evaluation.parameterSetVersion],
    ['Input SHA-256',summary.inputSha256],
    ['Output SHA-256',summary.outputSha256]
   ])
  );
  resultsHost.append(auditCard);
 }

 function renderContractDetail(host:HTMLElement,c:MarginContractAttribution,method:string){
  host.replaceChildren();
  host.append(node('h3',`${contractLabel(c)} (${c.positionCount} position${c.positionCount===1?'':'s'})`));
  const facts=node('dl',undefined,'exchange-intake-facts');
  const addF=(dt:string,dd:string)=>{facts.append(node('dt',dt),node('dd',dd));};
  addF('Books',c.bookNames);
  addF('Long / Short / Net lots',`${c.longLots} / ${c.shortLots} / ${c.netLots}`);
  addF(method==='BcbsIoscoSchedule'?'Mark price / Add-on rate':'Mark price / Shock',`${c.markPrice} · ${c.shockSize??'—'}`);
  if(method==='BcbsIoscoSchedule'){
   addF('Gross / Net Schedule IM',`${c.standaloneIm} / ${c.portfolioContribution??'—'} ${c.currencyDisplayCode}`);
  }else{
   addF('Base / Down / Up PV',`${c.basePv??'—'} / ${c.downShockPv??'—'} / ${c.upShockPv??'—'} ${c.currencyDisplayCode}`);
   addF('Standalone IM',`${c.standaloneIm} ${c.currencyDisplayCode}${c.portfolioContribution?` · Portfolio contribution ${c.portfolioContribution} ${c.currencyDisplayCode}`:''}`);
  }
  addF('Execution P&L / Gross notional',`${c.executionPnl} / ${c.grossNotional} ${c.currencyDisplayCode}`);
  host.append(facts);
 }

 function renderExcludedSection(excluded:MarginExcludedPosition[]){
  drawTable('excluded',resultsHost,'Excluded / unvalued positions',
   ['Book','Exchange','Product','Series','Curve','Signed lots','Reason','Trade'],
   ['book','exchange','product','series','curve','lots','reason','trade'],
   excluded.map(e=>[e.bookName,e.exchangeCode,e.productCode,e.futuresSeriesCode,e.curveCode,rawNum(e.signedLots),e.reason,e.tradeReference??e.tradeId]),
   excluded.map(e=>e.bindingId),[5],undefined,
   excluded.map(e=>[e.bookName,e.exchangeCode,e.productCode,e.futuresSeriesCode,e.curveCode,e.signedLots,marginExclusionReasonLabel(e.reason),e.tradeReference??'—']));
 }

 async function loadCatalog(){
  const token=++actionToken,ticket=++epoch;working=true;sync();
  try{
   const ctx=o.context();
   if(!ctx.snapshotId){
    catalog=undefined;evaluation=undefined;clearAllCharts();clearAllTables();
    renderProvenance();renderConfigCard();resultsHost.replaceChildren();
    statusLine.textContent='Select an active market close to open margin analytics.';return;
   }
   statusLine.textContent='Loading futures books and margin catalog…';
   const data=await o.api<MarginCatalogResponse>('margin/catalog',{context:ctx});
   if(ticket!==epoch)return;
   catalog=data;
   evaluation=undefined;
   renderProvenance();
   renderConfigCard();
   clearAllCharts();clearAllTables();resultsHost.replaceChildren();
   statusLine.textContent=`Ready · ${data.valuedFuturesPositions} valued native futures position(s) across ${data.books.length} book(s). Review explicit parameters and click "Run margin assessment".`;
  }catch(error){
   if(ticket===epoch){
    catalog=undefined;evaluation=undefined;clearAllCharts();clearAllTables();
    renderProvenance();renderConfigCard();resultsHost.replaceChildren();
    statusLine.textContent=error instanceof Error?error.message:String(error);
   }
  }finally{
   if(token===actionToken){working=false;sync();}
  }
 }

 function refresh(){
  renderProvenance();
  if(catalog)renderConfigCard();
  if(evaluation)renderResults();
 }

 function leave(){
  clearAllCharts();clearAllTables();
 }

 function sync(){
  const disabled=isDisabled();
  root.querySelectorAll<HTMLButtonElement|HTMLInputElement|HTMLSelectElement>('button,input,select').forEach(el=>{
   if(!el.closest('.standard-data-grid')&&!el.closest('.table-filters')&&!el.closest('.grid-column-filters'))el.disabled=disabled;
  });
 }

 function reset(){
  epoch++;actionToken++;working=false;
  catalog=undefined;evaluation=undefined;selectedCurrency=undefined;selectedContractKey=undefined;
  scopeValue='all';methodology='NativeScenarioScan';grossPositionMargined=false;
  shockFraction='0.10';maintenanceRatio='';priceScanFraction='0.10';intraCommoditySpreadRate='0';
  extremeMoveMultiplier='3.0';extremeMoveCoverFraction='0.35';initialToMaintenanceRatio='1.10';
  direction='Posted';commodityAddOnRate='0.15';netToGrossRatio='0.60';
  clearAllCharts();clearAllTables();layouts.clear();
  provenance.replaceChildren();configCard.replaceChildren();resultsHost.replaceChildren();statusLine.textContent='';
 }

 renderProvenance();

 return {
  reset,
  leave,
  refresh,
  async load(){await loadCatalog();},
  sync
 };
}
