import './appearance.js';
import {createHostAppModules} from './host-app-modules.js';
import {hostProductModules} from './host-modules.js';
import {refreshUserTimes} from './user-time-display.js';
import {hydrateRiskReport} from './risk-report-artifact.js';
import {selectBookingAgreement,submitWithBookingAgreements} from './bilateral-desk.js';
import {workspaceView,workspaceDocument,releaseView,viewEvents,rememberWorkspaceView,onWorkspaceLeave,reattachHeaders,workspaceRegistered} from './workspace-view.js';
import {setupSettlementStatements} from './settlement-statements.js';
import {setupSettlementDocuments} from './settlement-documents.js';
import {setupDocumentRegister} from './document-register.js';
import {askForApproval,setupTradeChanges} from './trade-changes.js';
import {sentCode} from './trade-requests.js';
import {setupExchangeIntake} from './exchange-intake.js';
import {setupFxWorkspace} from './fx-workspace.js';
import {setupFxTradeTicket} from './fx-trade-view.js';
import {setupMarginWorkbench} from './margin-workbench.js';
import {readContractDisplay} from './contract-display.js';
import {isCurvePage,setupCurveWorkspace} from './curve-workspace.js';
import {setupLifecycle} from './lifecycle-view.js';
import {setupPhysicalOperations} from './physical-operations.js';
import {setupPointTraderMark} from './point-trader-mark-view.js';
import {setupCurveMarks} from './curve-mark-view.js';
import {sourceId as curveMarkSourceId} from './curve-mark-model.js';

import {isRiskView,riskReportViews,riskViewNames,riskViews,setupRiskViews} from './risk-views.js';
import {setupDeliverySetupSwitch} from './delivery-setup-switch.js';
import {consoleMenu,consoleViewName} from './console-menu.js';
import {setupReferenceConsole} from './reference-console.js';
import {setupFacilities} from './facilities-workspace.js';
import {requestDeadlines} from './request-deadline.js';
import {rememberPage,restoredPage} from './page-memory.js';
import {sameReferenceSource} from './reference-scope.js';
import {setupCrudeConfiguration} from './crude-setup-editor.js';
import {setupScheduleWorkspace,type ScheduleView} from './schedule-workspace.js';
import {setupCurveDefinitionEditor} from './curve-definition-editor.js';
import {setupVolSurfaceDefinitionEditor} from './vol-surface-definitions.js';
import {setupNativeCurveInspector} from './native-curve-inspector.js';
import {askCloseChoice,closeLink,closeLinkHref,type CloseTarget} from './close-choice.js';
import {streamBlotter} from './blotter-stream.js';
import {attachReadReferences,carryReadReferences,readReferenceHeaders,retainedKnowledge} from './read-references.js';
import {setupPhysicalLng} from './physical-lng-editor.js';
import {setupPhysicalCrude} from './physical-crude-editor.js';
import {productTickets} from './product-tickets.js';
import {setupGasConfiguration} from './gas-setup-editor.js';
import {setupGasTicket} from './gas-trade-view.js';
import {setupParkLoanTicket} from './park-loan-trade-view.js';
import {setupGasLocationTicket} from './gas-location-entry.js';
import {setupTransportTicket} from './transport-trade-view.js';
import {optionConvention,setupOptionTicket} from './futures-option-view.js';
import {setupGasStorageTicket} from './gas-storage-ticket.js';
import {setupVolSurfaces} from './vol-surface-view.js';
import {setupOptions} from './options-view.js';
import {refreshContextPanels} from './context-view.js';
import {showReadContext} from './read-context-label.js';
import {setupCustomCurves} from './custom-curves-view.js';
import {setupPriceSetup,type PriceSetupView} from './price-setup.js';
import {LiveUpdates,liveContextUpdate,type LiveSelection,type LiveContextUpdate,type LiveStatus} from './live-context.js';
import {setupMarketCalendar,closesOnDate,uniqueClose,curveCloseDepth,curveCloseStrip,type MarketDates} from './market-calendar.js';
import {comparableDates,otherSessionRefusal,sessionOffer,linkedFrame,workingSnapshot,type FrameClose} from './close-sessions.js';
import {setupCloseDetails} from './close-details.js';
import {closeConventionProfile} from './close-convention-profile.js';
import {setupReportingDefaultFields} from './reporting-fx-default.js';
import {setupHeaderReporting} from './reporting-context.js';
import {newestDate,newestClose,closeBadge,latestInstant,type CloseBadge,type CloseChoice} from './latest-close.js';
import {setupIntervalSeries} from './interval-series-view.js';
import {setupIntervalCurves} from './interval-curves-view.js';
import {setupRiskWorkspace} from './risk-workspace.js';
import {AsyncReadError,asyncReadRequest,createAsyncReadClient} from './async-read-client.js';
import {workspaceReadyMarker} from './workspace-ready.js';
import {pageDocumentTitle,registerPageNames,setupStartupScreen,startupPageName,type StartupScreenController} from './startup-screen.js';
import {startReads} from './start-reads.js';
import {riskAddress,riskReportAddress} from './risk-results.js';
import {setupJobs} from './jobs-view.js';
import {setupEndOfDay} from './end-of-day.js';
import {setupDashboard} from './dashboard-view.js';
import type {DashboardMarket} from './dashboard-levels.js';
import {setupReferenceEditor} from './reference-editor.js';
import {setupReferenceNavigation,type ReferenceHit} from './reference-navigation.js';
import {parseReferenceAddress,formatReferenceAddress,referenceSelection,type ReferenceAddress} from './reference-address.js';
import {setupPartyEditors} from './party-view.js';
import {amountText,prepareAmountDisplay,shownAmounts} from './amount-display.js';
import {withNotice} from './notice-text.js';
import {setupUnitConverter} from './units-view.js';
import {renderChart,clearChart} from './chart-view.js';
import {setupFutures} from './futures-view.js';
import {askAboutText,askSelectionText,askPivotText} from './blotter-row-menu.js';
import {dockedGroupsFrom} from './dock-model.js';
import {bookingFallback} from './new-trade.js';
import {acting} from './blotter-operations.js';
import {setupAdministration} from './admin-view.js';
import {setupAgentGrants} from './agent-grants.js';
import {setupAiSettings} from './ai-settings.js';
import {aiTabs} from './agent-settings.js';
import {type Context,setupDateEditor} from './date-editor.js';
import {renderRegularTable,clearTableFilters} from './regular-table.js';
import {type CurveWorkbook,curveWorkbook,rateWorkbook,renderWorkbook} from './curve-workbook.js';
import {type PricingGraph,pricingGraph,pricingEquation} from './pricing-view.js';
import {renderPricingGraph} from './pricing-graph-view.js';
import {weekendDays,displayName,type Row,type Frame,type Workspace,type CurveResult,type Point,type ReferenceDisplay,type ReferenceRevision,displayReferenceRows,referenceLabel,presentedReferences,val,publicText,friendly,curveName,setCurveNames,exactRow,indexedRow,commodityName,displayInstant,deliveryMonth,frameOptions,quoteUnit,publicColumns,timeLabels,allCurves,displayDate,pointDate,pointIdentity,deliveryLabel,historyPriceLabel,summaryTiles,contractCountText,priceSourceInputIds} from './market-view.js';
import {dataSections,keylessCategories,referenceGroups} from './data-sections.js';
import {renderReferenceItem,renderIndexPublications,type IndexPublication} from './reference-detail.js';
import {publicationsOfIndex} from './price-authoring-model.js';
import {renderFuturesProduct} from './futures-product-view.js';
import type {FuturesProductRead} from './futures-product-model.js';
import {type Preferences,newPreferences,validTimeZone,zoneChoices} from './preferences.js';
import {preferenceSession} from './preference-session.js';
import {setupOperatingPolicy} from './operating-policies.js';
import {setupIssueReportPolicy,setupIssueReports} from './issue-reports.js';
import {setupShortcutEditor} from './shortcut-view.js';
import {apiRefusal,readRefusal} from './api-refusal.js';
import {validateMarketNavigation,navigationCategories,navigationCurveKind,curveConfigurationAction,type MarketNavigation,type FrameSummary,type CurveConfiguration} from './market-navigation.js';
import {navigationGroups as sidebarGroups,schedulingDesks,pageGroup,pageAvailable,accountsDirectoryAvailable,firstPage,type DeskId} from './navigation-groups.js';
import {setupFacilityViews,facilityViewNames,facilityViews,isFacilityView} from './facilities-views.js';
import {setupSchedulingDesks} from './scheduling-desks.js';
import {setupSchedulingRoadmap} from './scheduling-roadmap.js';
import {setupPerspectives} from './perspectives-view.js';
import {pagePresentationTarget} from './assistant-walkthroughs.js';
import {setupAssistant} from './assistant-panel.js';
import {setupAskView} from './ask-view.js';
import {pageReport,focusedPanel,webPage,facilityReportSection,type TradeShown,type PageState,type PageContext,type Place,type PhysicalDesk} from './assistant-pages.js';
import {readPages,type Target,type TargetContext} from './assistant-events.js';
import {readCurveShapes,curvesPerRead} from './curve-shapes.js';
import {batchReads} from './batch-reads.js';
import {visibleReads} from './visible-read.js';
import type {CurveShape} from './desk-model.js';
import {commodityIcon,librarySparkline,marketBoard,renderBoard} from './market-board.js';
import {renderTile} from './tiles.js';
import {kindBadge} from './curve-kinds.js';
import {askInPanel,panelPlacement} from './side-panel.js';
import {answeredOverlays,type OverlayCatalog,type OverlayRequest,type OverlaySeries} from './time-chart.js';
import {type ContractHistory,type RevisionPolicy,revisionPolicies,historyBasis,historyChart,knownAtText,setupContractPanel} from './contract-panel.js';

registerPageNames(hostProductModules.pageNames);
const exampleId=new URLSearchParams(location.search).get('example')??'baseline';
if(!['baseline','exchange'].includes(exampleId))throw Error('Choose an available example.');
const apiRoot=exampleId==='exchange'?'/examples/exchange/api/':'/api/';
const $=<T extends HTMLElement=HTMLElement>(id:string):T=>{const node=document.getElementById(id);if(!node)throw Error('This page could not load. Please refresh.');return node as T;};
const select=(id:string)=>$<HTMLSelectElement>(id);
const groupNode=(id:string)=>$<HTMLDetailsElement>('nav-group-'+id);
const text=(id:string,value:string)=>{$(id).textContent=publicText(value);};
function el<K extends keyof HTMLElementTagNameMap>(tag:K,content?:string){const node=document.createElement(tag);if(content!==undefined)node.textContent=publicText(content);return node;}
function choose(id:string,options:{value:string;name:string}[],value:string){const node=select(id);node.replaceChildren(...options.map(o=>{const option=el('option',o.name);option.value=o.value;return option;}));node.value=value;}
let csrf='',workspace:Workspace|undefined,curve='',result:CurveResult|undefined,pricingContract='',showAllContracts=false,input='',draftFor='',busy=false,page='market';
type CurveDetailTab=Exclude<Preferences['tab'],'prices'>;
const drawnCurveTabs=new Set<CurveDetailTab>();
let curveDetails:{points:Point[];graphs:PricingGraph[];workbook?:CurveWorkbook}|undefined;
const sourceOnlyCurve=()=>result?.kind!=='rates'&&curveDetails?.workbook?.connections.length===0;
// The contract the panel shows, and its history: the revision policy (D237) and overlays the person chose, the read's answer and the
// overlays it returned, named from the catalog, or that the read failed. The panel opens on exact closes with no overlays.
let contractOpener:HTMLElement|undefined,contract='',historyPolicy:RevisionPolicy=revisionPolicies[0].policy,overlayRequests:OverlayRequest[]=[],historyData:ContractHistory|undefined,historySeries:OverlaySeries[]=[],historyFailed=false;
// The overlay catalog, read for one account.
let overlayCatalog:{scope:string;catalog:OverlayCatalog}|undefined;
let consoleTables:string[]|undefined,contextDirty=false,currentProfile='',administrationScope='',permissions:string[]=[];
// The active view's convention starts from the profile default; an explicit override belongs to this window.
let closeSession:string|null=null,closeSessionNames:ReadonlyMap<string,string>=new Map();
// The name of the close convention in use, or null while none is chosen.
const closeSessionName=()=>closeSession===null?null:closeSessionNames.get(closeSession)??closeSession;
let navigation:MarketNavigation|undefined,marketGeneration=0;
type WorkspacePlace={context:Context|null;restoreKey?:string;frame:string;session:string|null;unresolved?:WorkingTarget};
const viewHistory:WorkspacePlace[]=[];
// Preserve an unresolved selection across refused reads and retries without
// treating the editable date field as an applied market date.
type WorkingTarget={date:string;session:string|null;workingId?:string};
let pendingWorkingTarget:WorkingTarget|undefined;
const inspectedContexts=new Map<string,{context:Context;restoreKey?:string}>();
function currentPlace():WorkspacePlace{
 const context=historicalContext()??null,frame=select('snapshot').value;
 return {context,restoreKey:navigation?.restoreKey,frame,session:closeSession,
  unresolved:!context&&!frame?pendingWorkingTarget:undefined};
}

// The curve shapes the market board and the library draw, read at one close for one directory and account (markets-desk.md).
let boardShapes:{owner:MarketNavigation;scope:string;shapes:ReadonlyMap<string,CurveShape|string>}|undefined;
let liveSucceeded:Date|undefined;
let liveStream:EventSource|undefined,liveUpdates:LiveUpdates<LiveContextUpdate & {generation:number}>|undefined,liveId='',lastLiveUpdate:LiveContextUpdate|undefined;
type ReferencePage={table:string;rows:Row[];references:Record<string,Row[]>;referenceDisplay?:ReferenceDisplay|null;offset:number;pageSize:number;maximumOffset:number;hasMore:boolean;search:string;referenceRevision:{catalogId:string;revisionId:string};definitionRevisionId:string;context:Context|null;profile:string;referenceScope:'selected_table'};
let referencePage:ReferencePage|undefined;
// The reference category tab chosen; empty until one is chosen, when the page opens on Currencies.
let referenceTable='';
// The address of the reference list or item shown, and the list an item was opened from, which its breadcrumb returns to.
let shownReference='',referenceReturn:{table:string;search:string;offset:number}|undefined;
const canAdvanceReference=()=>!!referencePage&&referencePage.hasMore&&referencePage.offset+referencePage.pageSize<=referencePage.maximumOffset;
let hostedPilot=false;
const deadlines=requestDeadlines();
const startupScreen=setupStartupScreen();
type ProfileChoices={requestDeadlines:unknown;asyncReadProtocol?:string;issueTracker?:boolean;mode:string;profiles:{id:string;name:string}[];customProfiles:{id:string;name:string}[]};
let asyncReadsEnabled=false,asyncIdentityLost=false,curveRead:AbortController|undefined;
let pageRead:{page:string;controller:AbortController;pending:boolean}|undefined;
const hasPendingPageRead=()=>!!pageRead?.pending;
const readClient=createAsyncReadClient({root:apiRoot,getIdentity:()=>({profile:currentProfile,context:navigation?.context??null}),
 post:(path,body,signal)=>transport(path.slice(apiRoot.length),body,apiRoot,signal),createEventSource:viewEvents});
function cancelCurveRead(){curveRead?.abort();curveRead=undefined;$('market-page').dataset.readState='idle';}
function invalidateReadIdentity(){
 if(asyncIdentityLost)return;asyncIdentityLost=true;readClient.close();cancelCurveRead();pageRead?.controller.abort();pageRead=undefined;
 curve='';workspace=undefined;result=undefined;historyData=undefined;boardObserver?.cancel();boardObserver=undefined;boardShapes=undefined;
 forgetCurveQuery();select('commodity').replaceChildren();clearPrices();futures.reset(null);riskJobs.reset();text('curve-count','');$('curve-detail').hidden=true;$('market-board').hidden=true;
 text('error','The account or market context changed in another view. Reload the page to read its current authorized data.');$('error').hidden=false;syncControls();
}
function readPage(name:string,work:(signal:AbortSignal)=>Promise<void>){
 pageRead?.controller.abort();const reading:{page:string;controller:AbortController;pending:boolean}={page:name,controller:new AbortController(),pending:true};pageRead=reading;
 $(name+'-page').dataset.readState='pending';syncControls();
 void work(reading.controller.signal).catch(error=>{
  if(pageRead!==reading||reading.controller.signal.aborted||page!==name)return;
  const message=errorMessage(error);
  text('error',message);$('error').hidden=false;$(name+'-page').dataset.readState='failed';
  if(startupScreen.active()&&!sessionEnded)startupScreen.fail(message);
 }).finally(()=>{if(pageRead===reading){reading.pending=false;if($(name+'-page').dataset.readState==='pending')$(name+'-page').dataset.readState='ready';syncControls();}});
}
type StartupAccess={profile:string;permissions:string[]};
const can=(permission:string)=>permissions.includes(permission);
const historicalContext=()=>navigation?.context??undefined;
const canCorrect=()=>can('ImportObservations')&&!historicalContext();
let prefs:Preferences=newPreferences(Intl.DateTimeFormat().resolvedOptions().timeZone);
let marketDateGeneration=0,marketDatesLoaded=false;
// The workspace's newest close (D219): the last availability read for the whole workspace, the latest instant it had when
// the close now shown was selected, whether a newer-close check is due and whether one is running, and the close the page
// shows, which the As of select is on at every moment: a close that has been chosen is applied only once the person agrees.
let workspaceCloses:MarketDates|undefined,closeBasis:{close:string;latest:string}|undefined,closeCheckDue=false,checkingCloses=false,shownClose='',sessionEnded=false;
const data=()=>{if(!workspace)throw Error('Market data is still loading.');return workspace;};
const directory=()=>{if(!navigation)throw Error('Market navigation is still loading.');return navigation;};
const frame=()=>{const found=directory().frames.find(f=>f.id===select('snapshot').value);if(!found)throw Error('Choose a market date above.');return found;};
const selectedCurve=()=>exactRow(allCurves(data()),'code',curve);
const listedCurve=(code=curve)=>{const found=directory().curves.find(c=>c.code===code);if(!found)throw Error('Some market details are missing or inconsistent. Refresh and try again.');return found;};
function pointValueSelection(){
 const listed=navigation?.curves.find(item=>item.code===curve);if(!listed)return;
 const snapshot=select('snapshot').value;
 return {source:listed.source,curveCode:listed.code,label:displayName(listed.name),frame:navigation?.frames.find(item=>item.id===snapshot)??null,
  stamp:JSON.stringify([administrationScope,exampleId,currentProfile,snapshot,historicalContext()??null,contextDirty,closeSession])};
}
const isRates=()=>!!curve&&listedCurve().marketType==='rates';
const row=(table:string,key:string,value:string,reference=false)=>indexedRow((reference?data().references:data().definitions)[table],key,value);
const observation=(id:string)=>indexedRow(data().observations,'id',id);
const instant=(value:string)=>displayInstant(value,prefs.timeZone);
const unit=(quote:string)=>quoteUnit(quote,data());
function notice(message:string){const shown=$('notice');text('notice',withNotice(shown.hidden?'':shown.textContent??'',publicText(message)));shown.hidden=false;}
function noticeCleared(){$('notice').hidden=true;}
const savedPreferences=preferenceSession(api,notice);
const closeConventionDefaults=closeConventionProfile(api);
// The profile's default reporting currency and FX table, read for the date the header shows.
const reportingDefaultFields=setupReportingDefaultFields($('profile-reporting-default'),{api,snapshotId:()=>select('snapshot').value||null});
// The reporting currency of this window's view, read for the close and knowledge the header shows. It starts on the person's
// default and a choice made here stays until a reload or another sign-in (D645). Risk reads it, and shows it on the views whose
// next run converts with it: Reports and Run history show retained runs, which name their own, and VaR / ES does not convert.
const reportsInCurrency=(next:string)=>next==='risk';
function showHeaderReporting(){
 const converts=page==='risk'&&(riskViewsNav.current()==='risk-pnl'||riskViewsNav.current()==='risk-scenarios');
 $('reporting-currency-control').hidden=$('reporting-fx-table-control').hidden=!converts||!can('ReadMarketData');
}
const headerReporting=setupHeaderReporting({currency:$('reporting-currency-control'),table:$('reporting-fx-table-control')},{api,
 view:()=>{const snapshotId=select('snapshot').value;return snapshotId?{snapshotId,knownAt:historicalContext()?.knownAt??null}:null;},
 changed:()=>reportingChanged()});
// Entering Risk reads the header's FX tables again, so a table recorded since is offered; otherwise each view is read once.
async function loadHeaderReporting(again=false){if(reportsInCurrency(page))await headerReporting.load(can('ReadMarketData'),again);}
function reportingChanged(){if(page==='risk')riskJobs.reportingChanged();}
const preferenceIdentity=()=>administrationScope+':'+exampleId+':'+currentProfile;
async function persist(confirmZone=false):Promise<boolean>{
 try{await savedPreferences.save(prefs,confirmZone);return true;}
 catch(error){notice(error instanceof Error?error.message:'Your preferences could not be saved.');return false;}
}
async function loadProfile(read=api){clearTableFilters();prefs=await savedPreferences.load(administrationScope+':'+exampleId+':'+currentProfile,Intl.DateTimeFormat().resolvedOptions().timeZone,read);}
function syncControls(){
  renderWorkspaceMode();
  // A view that keeps its controls' states itself (data-own-controls: the deal ticket, coming-soon entries) is left as it drew them.
  document.querySelectorAll<HTMLButtonElement|HTMLInputElement|HTMLSelectElement|HTMLTextAreaElement>('button,input,select,textarea').forEach(n=>{if(!n.closest('[data-own-controls]'))n.disabled=busy;});
  if(asyncIdentityLost||sessionEnded)for(const control of document.querySelectorAll<HTMLInputElement|HTMLButtonElement|HTMLSelectElement>('#curve-query input,#curve-query button,#curve-query select'))control.disabled=true;
  if(!busy){$('save').toggleAttribute('disabled',!canCorrect());select('snapshot').disabled=['admin','ai'].includes(page);$('follow-live').toggleAttribute('disabled',!select('snapshot').value);}
  $('use-business-date-current').toggleAttribute('disabled',busy||!$<HTMLInputElement>('date-context-on').value);
  for(const chip of document.querySelectorAll<HTMLButtonElement>('#curve-closes button'))chip.disabled=busy||!!curveRead;
  for(const id of ['source-contract','pricing-contract'])select(id).disabled=busy||showAllContracts||!result?.points.length;
  for(const id of ['source-all','pricing-all'])$<HTMLButtonElement>(id).disabled=busy||!result||!result.points.length||(result.points.length<2&&!showAllContracts);
  $('reference-previous').toggleAttribute('disabled',busy||!referencePage||referencePage.offset===0);$('reference-next').toggleAttribute('disabled',busy||!canAdvanceReference());
  appModules.syncControls();settlementStatements.sync();settlementDocuments.sync();documentRegister.sync();tradeChanges.sync();exchangeIntake.sync();marginWorkbench.sync();deliverySetup.sync();referenceConsole.sync();riskViewsNav.sync();lifecycle.sync();physicalOperations.sync();pointTraderMark.sync();curveMarks.sync();curveWorkspace.sync();facilities.sync();facilityViewsNav.sync();syncFacilitiesTitle();desks.sync();syncScheduling();perspectives.sync();futures.sync();futures.follow();administration.sync();accessPolicy.sync();tradeChangePolicy.sync();assistantPolicy.sync();issueReportPolicy.sync();issueReports.sync();riskJobs.sync();parties.sync();agentGrants.sync();jobs.sync();endOfDay.sync();dashboard.sync();aiSettings.sync();referenceEditor.sync();dateEditor.sync();priceSetup.sync();volSurfaceDefinitions.sync();intervalSeries.sync();intervalCurves.sync();gas.sync();crude.sync();gasSetup.sync();crudeSetup.sync();marketCalendar.sync();renderCloseBadge();if(initialWorkspaceReady)customCurves.sync();assistant.sync();contractPanel.sync(busy);contractPanel.place();customCurves.place();refreshContextPanels();document.body.setAttribute('aria-busy',String(busy||!!curveRead||!!pageRead?.pending));if(startupScreen.active()&&initialWorkspaceReady&&!busy&&!curveRead&&!pageRead?.pending&&Boolean($('error').hidden))startupScreen.complete();markWorkspaceReady();

}
const closeDetails=setupCloseDetails((body,signal)=>api('market/closes/history',body,signal));
function renderWorkspaceMode(){
  const historical=!!historicalContext();
  $('date-context').dataset.contextMode=contextDirty?'draft':historical?'retained':'current';
  text('workspace-mode-label',contextDirty?'Unapplied historical selection':navigation?.live?'Live corrections · read only':historical?'Historical view · read only':'Working data · current knowledge');
  const knowledgeHelp='As known on is the information cutoff. Current knowledge allows information recorded up to now; an earlier cutoff excludes later corrections.';
  const dateHelp=appModules.contextDateHelp(page)??(page==='facilities'?'Business date selects effective operating records. Apply keeps working data with current knowledge unless you open As of details to pin a historical cutoff.':page==='jobs'?'Header dates apply to saved valuation reports. Job and node status stays current.':usesBusinessDate(page)?'Business date selects effective records. Changing it selects knowledge through that day’s end, capped at current knowledge.':'As of selects the market close and its business date.');
  text('context-date-help',knowledgeHelp+' '+dateHelp);
  text('knowledge-summary',contextDirty?'Unapplied context':navigation?.live?'Live corrections':historical?'Historical · read only':'Current knowledge');
  $('as-of-context-summary').title='Expand to choose a close convention or information cutoff.';
  renderAsOfClose();
  const expanded=$<HTMLDetailsElement>('as-of-context').open;
  $('as-of-context').dataset.contextMode=$('date-context').dataset.contextMode;
  $('context-actions').hidden=!showsContext(page)||!contextDirty&&!historical&&!expanded&&!viewHistory.length;
  $('back-view-context').hidden=!viewHistory.length;
  $('apply-view-context').hidden=!contextDirty&&!expanded;
  $('use-business-date-current').hidden=page!=='facilities';
  $('current-view-context').hidden=!contextDirty&&!historical&&!expanded;
  $('follow-live').hidden=historical||contextDirty||!['market','curve-definitions','custom-curves','futures'].includes(page);
  $('follow-live').toggleAttribute('disabled',busy||!select('snapshot').value);
}
// Collapsed, As of details names the close convention in use and nothing else, and says so when one still has to be chosen; a page
// read by business date has no close to name. Opened, it also states the selected close's instant, which the As of leaves out (D384).
function renderAsOfClose(){
  const byBusinessDate=usesBusinessDate(page),named=byBusinessDate?'As of details':closeSessionName()??'Choose a close convention';
  text('as-of-close',named);
  $('as-of-context-summary').setAttribute('aria-label',byBusinessDate?named:`As of details · ${named}`);
  $('as-of-context').dataset.close=byBusinessDate?'none':closeSession===null?'choose':'named';
  const applied=byBusinessDate||contextDirty||asyncIdentityLost||sessionEnded||!can('ReadMarketData')?undefined:navigation;
  const shown=applied?.frames.find(f=>f.id===select('snapshot').value);
  closeDetails.sync(applied,select('snapshot').value,closeSession,prefs.timeZone,busy);
  $('close-instant').hidden=!shown?.close;
  text('close-instant',shown?.close?`This close is at ${instant(shown.at)}, ${prefs.timeZone}.`:'');
}
async function responseFor(path:string,body?:unknown,root=apiRoot,signal?:AbortSignal,approval?:Readonly<Record<string,string>>):Promise<Response>{
  let response:Response;
  try{response=await fetch(root+path,{method:body===undefined?'GET':'POST',credentials:'same-origin',headers:{...readReferenceHeaders(body),'X-OpenETRM-View':workspaceView(),'X-OpenETRM-Document':workspaceDocument,...(path.startsWith('bootstrap?')?reattachHeaders():{}),...(body===undefined?{}:{'Content-Type':'application/json','X-Preview-CSRF':csrf}),...approval},body:body===undefined?undefined:JSON.stringify(body),signal:signal?AbortSignal.any([signal,AbortSignal.timeout(deadlines.milliseconds(path))]):AbortSignal.timeout(deadlines.milliseconds(path))});}
  catch{throw Object.assign(Error(body!==undefined?'We could not confirm the result. Refresh and check the saved changes before saving again.':'The app could not connect. Please refresh the page.'),{code:'response_unknown'});}
  signal?.throwIfAborted();
  if(response.status===401){sessionEnded=true;startupScreen.stop();futures.ended('signed_out');workspace=undefined;result=undefined;historyData=undefined;curve='';document.body.hidden=true;location.replace('/auth');throw Object.assign(Error('Sign in to continue.'),{code:'sign_in_required'});}
  if(!response.ok){const error=await apiRefusal(path,response,hostedPilot);signal?.throwIfAborted();Object.assign(error,{status:response.status});if(approval)throw error;return askForApproval(error,headers=>responseFor(path,body,root,signal,headers));}
  return response;
}
async function transport<T>(path:string,body?:unknown,root=apiRoot,signal?:AbortSignal):Promise<T>{
  const response=await responseFor(path,body,root,signal);signal?.throwIfAborted();
  const value=attachReadReferences(await response.json() as T,response.headers.get('X-OpenETRM-Read-References'));signal?.throwIfAborted();return value;
}
async function api<T>(path:string,body?:unknown,signal?:AbortSignal):Promise<T>{
 const reportIdentity=()=>JSON.stringify([apiRoot,administrationScope,exampleId,currentProfile,navigation?.context,sessionEnded]);
 const capturedReportIdentity=reportIdentity();
 const selectsContext=['profile','market/current','market/context'].includes(path)||/^assistant\/turns\/[^/]+\/view$/.test(path);
 if(selectsContext||['market/live','market/live/pause'].includes(path)){pageRead?.controller.abort();pageRead=undefined;readClient.reset();}
 const operation=asyncReadsEnabled?asyncReadRequest(path,body):undefined;
 const pageSignal=operation&&pageRead?.page===page?pageRead.controller.signal:undefined;
 const selectedSignal=signal&&pageSignal?AbortSignal.any([signal,pageSignal]):signal??pageSignal;
 if(operation&&asyncIdentityLost)throw Error('Reload the page before requesting data for the changed account or context.');
 let payload:T;
 try{
  const submit=()=>transport<T>(path,body,apiRoot,signal);
  if(operation){
   // The risk history manifest is bounded at 32 MiB (PortfolioRiskPreview.MaximumHistoryBytes), above the channel's 16 MiB
   // result limit: a manifest the channel refuses only for its size is read once more over HTTP.
   try{payload=await readClient.read<T>(operation.operation,operation.body,{signal:selectedSignal});}
   catch(error){
    if(!(path==='portfolio/risk/history'&&error instanceof AsyncReadError&&error.source==='server'&&error.code==='async_result_size'))throw error;
    selectedSignal?.throwIfAborted();payload=await transport<T>(path,body,apiRoot,selectedSignal);
   }
  }
  else if(/\/(book|amend)$/.test(path)){
   const scope=()=>JSON.stringify([apiRoot,administrationScope,exampleId,currentProfile,select('snapshot').value,closeSession,navigation?.context,contextDirty,sessionEnded]);
   const original=scope(),expectedProfile=currentProfile;
   const check=()=>{signal?.throwIfAborted();if(asyncIdentityLost||scope()!==original)throw Error('The account or market context changed. Open the booking again.');};
   const pair=path==='tickets/gas-locations/book'&&(body as {agreements?:string}|undefined)?.agreements==='separate_confirmations';
   payload=await submitWithBookingAgreements(submit,(operationId,agreementId)=>transport('desk/choose',{operationId,agreementId,expectedProfile},apiRoot,signal),selectBookingAgreement,check,pair?2:1);
  }else payload=await submit();
 }
 catch(error){
  if(operation&&error instanceof AsyncReadError){
   // A risk report too large to return interactively is still retained in full by a queued job (D499).
   const message=error.code==='async_result_size'&&path==='portfolio/risk'?'This report is too large to return from Run now. Queue it as a job instead: queued reports are kept in full.':error.message;
   if(error.source==='server')throw readRefusal(path,{code:error.code,message},hostedPilot);
   if(error.code==='async_read_identity')invalidateReadIdentity();
  }
  throw error;
 }
 selectedSignal?.throwIfAborted();
 payload=await hydrateRiskReport(payload,chunk=>api(chunk,undefined,selectedSignal),()=>{
  selectedSignal?.throwIfAborted();if(asyncIdentityLost||capturedReportIdentity!==reportIdentity())throw Error('The account or market context changed. Reload the report.');
 });
 if(selectsContext)stopLive();
 const displayed=shownAmounts(path,payload);
 if(displayed!==undefined)await prepareAmountDisplay(displayed,request=>transport<string[]>('amounts/display',request,apiRoot,selectedSignal),path==='history'?decimalTick():undefined);
 selectedSignal?.throwIfAborted();
 return payload;
}
function pageStatus(){return appModules.pageStatus(page)??(page==='settlement-statements'?'Settlement statements · issued gas trade bills by agreement and delivery month.':page==='settlement-documents'?'Counterparty documents · issued invoices, credit notes and net statements.':page==='document-register'?'Document register · agreement files, supporting documents, term sheets and confirmation files.':page==='trade-changes'?'Trade changes · changes to booked trades that a second person approves.':page==='exchange-intake'?'Exchange intake · persisted exchange settlements, mappings and clearing statements.':page==='fx-markets'?'FX markets · user-supplied FX tables, CIP curves, fixings and currency discount defaults.':page==='margin'?'Margin · futures initial margin analytics across booked positions.':page==='lifecycle'?'Lifecycle actions and policies at the selected close.':page==='end-of-day'?'End of day · current operational status by close session.':page==='physical-operations'?'Delivery work for the instrument you choose.':page==='facilities'?'Facilities · physical operations, allocations, Transport capacity and route plans.':page==='dashboard'?'Dashboard · widgets read at the selected market date and context.':page==='crude-setup'?'Crude delivery setup · exact delivery and pricing bindings.':page==='gas-setup'?'Gas delivery setup · immutable drafts and explicit publication.':page==='crude'?'Physical crude · fixed contractual standard volume.':page==='gas'?'Physical gas · reference-backed delivery points and independent delivery dates.':page==='interval-series'?'Interval data · working data, known at the chosen time.':page==='interval-curves'?'Hourly / sub-hourly prices · marks from the selected market date; shapes and actuals known at the chosen time.':page==='custom-curves'?'Curve builder · selected market context.':page==='vol-surface-definitions'?'Surface definitions · versioned volatility models, solver policies and dated default shocks.':page==='vol-surfaces'?'Vol surfaces · stored fits at the selected market date and knowledge cutoff.':page==='curve-marks'?'Volatility and correlation · exact monthly curve marks.':page==='options'?'Options · chains from the surface calibrated at the selected close.':page==='risk'?'Risk jobs and retained reports · current authority.':page==='jobs'?'Jobs and infrastructure · current authority.':page==='futures'?'Trading blotter · saved market inputs.':page==='admin'?'Workspace identity and access administration.':page==='ai'?'Page-assistant settings · current authority.':page==='schedules'?'Schedules and symbolic date mappings.':page==='configuration'?'Configure contract pricing and exact publication sources.':result?`Prices for ${instant(result.at)}`:select('snapshot').value?'Choose a curve to get started.':'Choose a curve and a market date to get started.');}
const errorMessage=(error:unknown)=>error instanceof Error?error.message:'Something went wrong. Please refresh the page.';
function showFailure(error:unknown){const message=errorMessage(error);text('error',message);$('error').hidden=false;text('status','Please check the message above.');if(startupScreen.active()&&!sessionEnded)startupScreen.fail(message);}
function clearFailure(){$('error').hidden=true;if(!busy)text('status',pageStatus());}
// `keepNotice` is for work that completes a change the person has already made, as reading a changed effective date's end-of-day
// knowledge does, or that is no action of theirs, as an update from the server is: what the page last said, such as that a risk run was
// cleared, stays on screen.
async function act(work:()=>Promise<void>,{keepNotice=false}={}){
  // Context changes, writes and reads are serialized. Never retry a mutation.
  // Errors and notices describe the previous action; the next one starts clean.
  if(busy)return;if(!startupScreen.active()&&startupScreen.state()==='failed')startupScreen.dismiss();cancelCurveRead();busy=true;
  try{syncControls();$('error').hidden=true;if(!keepNotice)$('notice').hidden=true;text('status','Loading…');await work();text('status',pageStatus());}
  catch(error){const message=errorMessage(error);if((error as {code?:string}).code===sentCode){notice(message);text('status',pageStatus());return;}text('error',message);$('error').hidden=false;text('status','Please check the message above.');if(startupScreen.active()&&!sessionEnded)startupScreen.fail(message);if(page==='custom-curves')await customCurves.recover().catch(()=>undefined);}
  finally{busy=false;syncControls();syncUnloadQuestion();if(closeCheckDue){closeCheckDue=false;void recheckNewestClose();}}
}
// A move of the person's that would give up the amendment the Blotter's panel holds, or the edits of a custom curve, as another page, another
// context or another close does, asks first, in the panel, whether to; and it asks before the page is busy, because every control, the question's own included,
// is disabled while it is. `modal` is a dialog open over the page, which keeps the panel out of reach, and is closed for the question.
// false means the person kept the amendment.
// `move` says what the move does to a custom curve's edits: 'discards' them (another page, context or account), changes the close ('closes'), which
// keeps the graph and gives up only an unpublished effective-version timeline, or 'keeps' them (preferences, following live). The Blotter's amendment
// is asked about for every move, and always through its own leave, which also closes its forms. 'page' moves to another page and leaves the
// context and account as they are, so the Blotter popped out of this window keeps its edits; every other move but 'keeps' gives them up, which is
// asked about first, whichever page this window shows. 'follows' starts following live corrections, which keeps a custom curve's edits but
// changes the context the Blotter popped out of this window reads.
type Move='discards'|'closes'|'keeps'|'page'|'follows';
let keptWindowEdits=false;
async function mayLeave(action:Move|'working'='discards',modal?:HTMLDialogElement){
  // Returning to working data keeps a pending parcel cost request for reconciliation.
  const move=action==='working'?'discards':action;
  keptWindowEdits=false;
  if(move!=='keeps'&&move!=='page'&&futures.windowEdits()){
    if(modal?.open)modal.close();
    if(!await futures.leaveWindow()){keptWindowEdits=true;return false;}
  }
  const modDecision=appModules.mayLeave(page,move,modal);
  if(modDecision!==undefined)return modDecision;
  if(page==='lifecycle'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();return lifecycle.leave();}
  if(page==='physical-operations'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();return physicalOperations.leave();}
  if(page==='curve-marks'&&move!=='keeps'){if(modal?.open&&curveMarks.unsaved())modal.close();return curveMarks.leave();}
  if(page==='market'&&move!=='keeps'&&move!=='follows'){if(modal?.open&&pointTraderMark.unsaved())modal.close();return pointTraderMark.leave();}
  if(page==='crude'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();return crude.leave();}
  if(page==='crude-setup'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();return crudeSetup.leave();}
  if(page==='gas-setup'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();return gasSetup.leave();}
  if(page==='configuration'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();return priceSetup.leave();}
  if(page==='schedules'&&move!=='keeps'&&move!=='follows'){if(modal?.open)modal.close();if(dateEditor.contractsEditing()&&!await dateEditor.leave('configuration'))return false;return dateEditor.leave('schedules',schedules.unsaved());}
  if(page==='reference'){
    if(move==='keeps'||move==='follows'||!referenceEditor.editing())return true;
    if(modal?.open)modal.close();
    return referenceEditor.leave();
  }
  if(page==='futures'){
    if(modal?.open&&futures.editing())modal.close();
    return futures.leave();
  }
  if(page==='facilities'&&move!=='keeps'&&move!=='follows')return facilities.leave(action==='working'&&(contextDirty||!!historicalContext()));
  if(page==='risk'&&move!=='keeps'){if(modal?.open&&riskJobs.edited())modal.close();return riskJobs.leave();}
  if(page!=='custom-curves'||move==='keeps'||move==='follows')return true;
  const scope=move==='closes'?'timeline':'edits';
  if(!customCurves.holds(scope))return true;
  if(modal?.open)modal.close();
  if(!await customCurves.leave(scope))return false;
  if(move==='discards'||move==='page')customCurves.discard();
  return true;
}
// Whether the page showing holds edits that a move to another page, context or account gives up: the Blotter's amendment or the edits
// its popped-out window holds, a custom curve's unsaved edits or a reference item's.
function holdsEdits(){return (page==='curve-marks'&&curveMarks.unsaved())||(page==='market'&&pointTraderMark.unsaved())||appModules.holdsEdits(page)||(page==='schedules'&&(dateEditor.datesUnsaved()||dateEditor.contractsEditing()||schedules.unsaved()))||(page==='configuration'&&priceSetup.editing())||(page==='gas-setup'&&gasSetup.unsaved())||(page==='crude-setup'&&crudeSetup.unsaved())||(page==='lifecycle'&&lifecycle.edited())||(page==='physical-operations'&&physicalOperations.edited())||(page==='facilities'&&facilities.edited())||futures.windowEdits()||(page==='futures'?futures.editing():page==='risk'?riskJobs.edited():page==='reference'?referenceEditor.editing():page==='custom-curves'&&customCurves.holds('edits'));}
// What the profile dialog does gives up what the Blotter holds, which is asked about with the dialog closed, for a modal dialog keeps the panel, and
// the question, out of reach. Keeping the amendment leaves the dialog closed and nothing done, which is said, for a closed dialog looks like a done one.
// So does running the report or saving the form instead of answering, after which there are no edits to say were kept.
async function mayLeaveForDialog(notDone:string,move:Move='discards',modal:HTMLDialogElement=$<HTMLDialogElement>('profile-dialog')){
  if(busy)return false;
  if(await mayLeave(move,modal))return true;
  notice(keptWindowEdits?`${notDone}, because you kept the edits in the Blotter’s window.`:page==='futures'?`${notDone}, because you ${futures.editing()?'kept the amendment you were editing':'stayed in the Blotter'}.`:`${notDone} · your ${page==='physical-operations'?'physical operation':page==='reference'?'reference':page==='risk'?'risk setup':'curve'} edits are unchanged.`);
  return false;
}
// Runs `work` as an action, once the person has agreed to leave what the page holds. A discarded curve that the work then failed to leave is read again.
// Settles when the move has finished or been refused.
function leaving(work:()=>Promise<void>,move:Move|'working'='discards'):Promise<void>{return (async()=>{if(busy)return;if(await mayLeave(move))await act(work);})();}
function action(name:string,run:()=>Promise<void>){const button=el('button',name);button.disabled=busy;button.type='button';button.onclick=()=>void act(run);return button;}
function decimalTick(){if(!workspace||!curve||listedCurve().marketType!=='futures')return undefined;return val(row('quote_specifications','code',val(selectedCurve(),'quote_code'),true),'clearing_increment');}
function table(target:string,headers:string[],rows:(string|HTMLElement)[][],numeric:number[]=[],displayRows?:string[][],onRowActivate?:(index:number)=>void){
  const referenceScope=[data().profile,page,referenceTable,referencePage?.referenceRevision,referencePage?.offset,referencePage?.search,historicalContext()];
  const marketScope=[data().profile,curve,result?.snapshotId??'',target==='history-values'?contract:'',target==='revisions'?input:'',...(['inputs','mappings'].includes(target)?[showAllContracts||target==='inputs'&&sourceOnlyCurve()?'all':pricingContract]:[])];
  renderRegularTable($(target),target,JSON.stringify(target==='reference'?referenceScope:marketScope),headers,rows,numeric,()=>busy,{displayRows,onRowActivate});
}

function forgetCorrection(){input='';draftFor='';$<HTMLInputElement>('correction-value').value='';text('correction-description','');}
// Keep the prior chart visible during a replacement read. Its source controls belong to the retired result.
function forgetPrices(){result=undefined;curveDetails=undefined;pricingContract='';closeContract();forgetCorrection();clearCurveTabs();}
function clearPrices(){forgetPrices();drawCurveCloses('none');text('build-info','');text('price-date','Choose a market date to view prices.');if(curve)renderSummary();clearChart($('curve-chart'),'Choose a market date above.');$('curve-chart').classList.add('empty');$('contracts').replaceChildren();$('inactive-contracts').hidden=true;$('inactive-contracts').replaceChildren();renderCurveTab(prefs.tab);}
const showsDate=(next:string)=>appModules.showsDate(next)??(next==='end-of-day'?false:next==='jobs'?can('ReadMarketData'):!['gas-setup','admin','ai','interval-series'].includes(next));
const usesBusinessDate=(next:string)=>appModules.usesBusinessDate(next)??['facilities','reference','schedules','jobs'].includes(next);
const showsContext=(next:string)=>showsDate(next)&&next!=='interval-curves';
async function setPage(next:string){
  if(next!==page)ask.leave();
  if(pageRead&&pageRead.page!==next){pageRead.controller.abort();pageRead=undefined;}
  if(next!=='market')cancelCurveRead();
  if(navigation?.live){
    if(['market','curve-definitions','custom-curves','futures','reference'].includes(next)){
      connectLive(navigation.live);
      if(next==='market'&&next!==page&&lastLiveUpdate)liveUpdates?.offer({...lastLiveUpdate,generation:lastLiveUpdate.live.generation},true);
    }else{
      const pinned=await api<{frame:{id:string};context:Context}>('market/live/pause',{selection:navigation.live.id,snapshotId:frame().id});
      stopLive();clearPrices();await reload(pinned.frame.id);dateEditor.showContext(pinned.context);
      $('live-status').hidden=false;$('live-status').dataset.state='updating';text('live-status','Paused · this screen retains the displayed context');
    }
  }
  invalidateMarketDates();
  // The action that opens a page showing As of then asks whether a newer close has arrived, after the page's own reads.
  closeCheckDue=showsDate(next)&&!appModules.skipsCloseCheck(next)&&!['jobs','facilities','curve-marks'].includes(next);
  // The Blotter is left on the person's word, whichever route took them, so no form of its panel stays held, with edits that the browser would be asked
  // about and that nothing can return to. Completed values are checked before they are shown again.
  if(page==='futures'&&next!=='futures')futures.leavePage();
  // Every route to the Blotter shows the Blotter itself: New trade's page (D421) is entered after this, by the routes that open it.
  if(next==='futures')futures.showDesk();
  // The Dashboard releases its widgets, and any run a widget follows, when left; it is read afresh when opened again.
  if(page==='dashboard'&&next!=='dashboard')dashboard.leave();
  // Vol surfaces releases its views, and stops checking on a fit, when left; it is read afresh when opened again.
  if(page==='vol-surfaces'&&next!=='vol-surfaces')volSurfaces.leave();
  if(page==='curve-marks'&&next!=='curve-marks')curveMarks.deactivate();
  if(page==='options'&&next!=='options')optionChains.leave();
  if(page==='exchange-intake'&&next!=='exchange-intake')exchangeIntake.leave();
  appModules.onLeavePage(page,next);
  if(page==='margin'&&next!=='margin')marginWorkbench.leave();
  if(page==='admin'&&next!=='admin')administration.leave();
  // Only the reference page has an address; another page leaves none behind.
  if(next!=='reference'&&location.hash.startsWith('#reference'))window.history.replaceState(window.history.state,'',location.pathname+location.search);
  if(next!=='risk'&&location.hash.startsWith('#risk'))window.history.replaceState(window.history.state,'',location.pathname+location.search);
  if(page==='lifecycle'&&next!==page)lifecycle.reset();
  if(page==='physical-operations'&&next!==page)physicalOperations.reset();
  page=next;document.title=pageDocumentTitle(next);for(const id of appModules.allPageElementIds())$(id).hidden=next!==id.slice(0,-5);$('curve-marks-page').hidden=next!=='curve-marks';$('settlement-statements-page').hidden=next!=='settlement-statements';$('settlement-documents-page').hidden=next!=='settlement-documents';$('document-register-page').hidden=next!=='document-register';$('trade-changes-page').hidden=next!=='trade-changes';$('exchange-intake-page').hidden=next!=='exchange-intake';$('fx-markets-page').hidden=next!=='fx-markets';$('margin-page').hidden=next!=='margin';$('lifecycle-page').hidden=next!=='lifecycle';$('physical-operations-page').hidden=next!=='physical-operations';rememberPage(()=>sessionStorage,administrationScope+':'+exampleId+':'+currentProfile,next);$('risk-page').hidden=next!=='risk';$('gas-setup-page').hidden=next!=='gas-setup';$('crude-setup-page').hidden=next!=='crude-setup';$('gas-page').hidden=next!=='gas';$('crude-page').hidden=next!=='crude';$('custom-curves-page').hidden=next!=='custom-curves';$('curve-definitions-page').hidden=next!=='curve-definitions';$('vol-surface-definitions-page').hidden=next!=='vol-surface-definitions';$('vol-surfaces-page').hidden=next!=='vol-surfaces';$('options-page').hidden=next!=='options';$('jobs-page').hidden=next!=='jobs';$('end-of-day-page').hidden=next!=='end-of-day';$('facilities-page').hidden=next!=='facilities';$('dashboard-page').hidden=next!=='dashboard';$('interval-series-page').hidden=next!=='interval-series';$('interval-curves-page').hidden=next!=='interval-curves';$('parties-page').hidden=next!=='parties';$('futures-page').hidden=next!=='futures'||futures.poppedOut();$('blotter-away').hidden=next!=='futures'||!futures.poppedOut();select('snapshot').closest<HTMLElement>('.date-control')!.hidden=!showsDate(next)||usesBusinessDate(next);$('context-toolbar').hidden=!showsDate(next);$('business-date-field').hidden=!usesBusinessDate(next);$<HTMLInputElement>('date-context-on').type=usesBusinessDate(next)?'date':'hidden';$('market-page').hidden=next!=='market';$('reference-page').hidden=next!=='reference';$('schedules-page').hidden=next!=='schedules';$('price-setup-page').hidden=next!=='configuration';$('date-context').hidden=!showsContext(next);$('admin-page').hidden=next!=='admin'||!can('ManageIdentities');$('ai-page').hidden=next!=='ai';$('access-policy-page').hidden=next!=='admin'||!can('ManageAccess');$('trade-change-policy-page').hidden=next!=='admin'||!can('ManageAccess');$('issue-report-policy-page').hidden=next!=='admin'||!can('ManageIssueReporting');$('assistant-policy-page').hidden=next!=='ai'||!can('ManageAgents');$('no-access-page').hidden=true;
  text('page-section',pageGroup(next).toUpperCase());showReadContext($('header-calculation-time'),null);text('page-title',appModules.pageTitle(next)??(next==='end-of-day'?'End of day':next==='settlement-statements'?'Statements':next==='settlement-documents'?'Documents':next==='document-register'?'Document register':next==='trade-changes'?'Trade changes':next==='exchange-intake'?'Exchange intake':next==='fx-markets'?'FX markets':next==='margin'?'Margin':next==='lifecycle'?'Lifecycle':next==='physical-operations'?deliveriesName():next==='facilities'?facilityViewNames[facilities.view()]:next==='gas-setup'||next==='crude-setup'?'Delivery setup':next==='dashboard'?'Dashboard':next==='risk'?'Risk':next==='jobs'?'Jobs':isCurvePage(next)?'Curves & prices':next==='custom-curves'?'Curve builder':next==='curve-definitions'?'Curve definitions':next==='vol-surface-definitions'?'Surface definitions':next==='vol-surfaces'?'Vol surfaces':next==='curve-marks'?'Volatility & correlation':next==='options'?'Options':next==='interval-series'?'Interval data':next==='parties'?'Entities & counterparties':next==='crude'?'Physical crude bookings':next==='gas'?'Physical gas bookings':next==='futures'?'Blotter':next==='admin'?'Users & access':next==='ai'?'AI':next==='configuration'||next==='schedules'?consoleViewName(next,pageView(next)!):'Reference data'));
  $('page-title').title=$('page-title').textContent??'';
  for(const name of ['lifecycle','physical-operations','settlement-statements','settlement-documents','document-register','trade-changes','exchange-intake','fx-markets','margin','dashboard','interval-series','curve-marks','vol-surfaces','options','end-of-day','admin','ai','jobs',...appModules.allNavButtonPages()])$('nav-'+name).classList.toggle('active',next===name);
  const inConsole=pageGroup(next)==='Reference Data';
  riskViewsNav.page(next);facilityViewsNav.page(next);if(next==='physical-operations'){const held=physicalOperations.pendingDesk();if(held)desks.want(held);}desks.page(schedulingEntry()??next);deliverySetup.show(next);curveWorkspace.show(next);referenceConsole.show(next,next==='reference'?referenceTable||undefined:undefined,pageView(next));
  // Curve builder has the title for its curve.
  $('page-title').classList.toggle('sr-only',next==='custom-curves');$('page-heading-slot').hidden=next!=='custom-curves';

  $('market-close-controls').hidden=$('close-session-control').hidden=usesBusinessDate(next);
  showHeaderReporting();$('as-of-context').closest<HTMLElement>('.as-of-widget')!.hidden=usesBusinessDate(next)&&!showsContext(next);
  renderBlotterViews();
  text('status',pageStatus());syncControls();
  // The menu lists reference tables from the catalog this account reads. Curve builder reads no catalog of its own.
  if(inConsole&&next!=='custom-curves'&&navigation&&!contextDirty){await loadWorkspace();referenceConsole.sync();}
}
function showView(view:Preferences['tab']){
  document.querySelectorAll<HTMLElement>('.view').forEach(n=>n.hidden=n.id!==`view-${view}`);
  document.querySelectorAll<HTMLButtonElement>('.tab').forEach(b=>{const active=b.dataset.view===view;b.classList.toggle('active',active);b.setAttribute('aria-selected',String(active));});
  renderCurveTab(view);
}
const compactNavigation=window.matchMedia('(max-width:760px)');
let mobileMenuOpen=false;
const sidebarIsCollapsed=()=>compactNavigation.matches?!mobileMenuOpen:prefs.sidebarCollapsed;
function renderLayout(){
  const collapsed=sidebarIsCollapsed(),sidebar=$('sidebar-toggle');
  document.body.classList.toggle('sidebar-collapsed',collapsed);document.body.classList.toggle('library-collapsed',prefs.libraryCollapsed);
  sidebar.setAttribute('aria-expanded',String(!collapsed));sidebar.title=collapsed?'Expand navigation':'Collapse navigation';sidebar.setAttribute('aria-label',sidebar.title);
  sidebar.textContent=compactNavigation.matches?(collapsed?'Menu':'Close'):(collapsed?'›':'‹');
  for(const {id} of sidebarGroups){const group=groupNode(id);group.open=collapsed||!prefs.collapsedMenus.includes(id);group.querySelector('summary')!.hidden=collapsed;}
  perspectives.sync();
  const library=$('library-toggle');library.setAttribute('aria-expanded',String(!prefs.libraryCollapsed));library.setAttribute('aria-label',prefs.libraryCollapsed?'Expand curve list':'Collapse curve list');library.title=prefs.libraryCollapsed?'Expand curve list':'Collapse curve list';$('curves').hidden=prefs.libraryCollapsed;
}
function renderTimeZones(){document.querySelectorAll<HTMLElement>('[data-user-time-zone]').forEach(n=>{n.textContent=prefs.timeZone;});}
function invalidateMarketDates(){
 marketDateGeneration++;marketDatesLoaded=false;
 curveClosesRead?.abort();
 marketCalendar.invalidate(contextDirty?'Apply the changed history and knowledge context first.':'Open the calendar to check available closes.');
}
type MarketDatesRequest={curve:string|null;timeZone:string;session:string;definition:unknown;maximumDates?:number};
const datesMismatch=()=>Error('The available market dates do not match this workspace. Reload the calendar.');
// What the calendar offers for one scope, checked as describing this workspace. It resolves to nothing when the
// workspace or the scope changed while it loaded, since that answer no longer applies.
async function readAvailability(request:MarketDatesRequest,signal?:AbortSignal):Promise<MarketDates|undefined>{
 const owner=directory(),generation=marketDateGeneration,stale=()=>navigation!==owner||generation!==marketDateGeneration;
 let catalog:MarketDates;
 try{catalog=await api<MarketDates>('market/dates',request,signal);}catch(error){if(stale())return undefined;throw error;}
 if(stale())return undefined;
 const frames=catalog.dates.flatMap(group=>group.frames);
 // Every close's time must be readable, as the newest close and the badge compare them, before anything keeps the answer.
 if(catalog.selectionPolicy!=='exact_snapshot_no_close_substitution_v1'||catalog.timeZone!==prefs.timeZone||catalog.curve!==request.curve||
  JSON.stringify(catalog.context??null)!==JSON.stringify(historicalContext()??null)||new Set(frames.map(close=>close.id)).size!==frames.length||
  catalog.dates.some(group=>!/^\d{4}-\d{2}-\d{2}$/.test(group.date)||!group.frames.length)||frames.some(close=>Number.isNaN(Date.parse(close.at))))
  throw datesMismatch();
 newestDate(catalog); // refuses a newest date its dates do not support
 return catalog;
}
// The same read for a page that selects from it, so every close must be one the page offers. A catalog ahead of the
// page's saved closes loads them once and is kept only while the selected close is still offered.
async function readMarketDates(request:MarketDatesRequest,refresh=true):Promise<MarketDates|undefined>{
 const catalog=await readAvailability(request);
 if(!catalog)return undefined;
 const owner=directory(),allowed=new Set([...select('snapshot').options].map(option=>option.value)),frames=catalog.dates.flatMap(group=>group.frames);
 if(frames.every(close=>allowed.has(close.id)&&owner.frames.some(frame=>frame.id===close.id&&frame.at===close.at)))return catalog;
 if(refresh&&catalog.frameCatalog?.durableSelection==='exact_recorded_close_pins_v1'&&frames.some(close=>!allowed.has(close.id))){
  const selected=select('snapshot').value;await reload(selected);
  if(selected&&select('snapshot').value!==selected){clearPrices();throw Error('The selected close is outside the current saved-close catalog. Choose an available close explicitly.');}
  return readMarketDates(request,false);
 }
 throw datesMismatch();
}
async function openMarketCalendar(date?:string):Promise<void>{
 if(!navigation||contextDirty)return;
 if(marketDatesLoaded){marketCalendar.show(date);return;}
 const definition=page==='custom-curves'?customCurves.dateDefinition():undefined;
 if(page==='custom-curves'&&!definition){marketCalendar.unavailable('Complete a curve graph or apply your formula to see available closes.');marketCalendar.show();return;}
 if(closeSession===null){marketCalendar.unavailable('Expand As of details to choose a close convention, or set a default in Profile.');marketCalendar.show();return;}
 const request={curve:(page==='market'||page==='power')&&curve?curve:null,timeZone:prefs.timeZone,session:closeSession,definition:definition??null};
 marketCalendar.loading();
 try{
  const catalog=await readMarketDates(request);
  if(!catalog)return;
  // Read for the whole workspace of working data, the calendar is as new as a check for a newer close, and the badge says what it found.
  if(request.curve===null&&request.definition===null&&!historicalContext())workspaceCloses=catalog;
  marketDatesLoaded=true;marketCalendar.update(catalog);marketCalendar.show(date);
 }catch(error){
  if((error as {code?:string}).code==='access_denied'){clearPrices();if(page==='custom-curves')customCurves.contextChanged();}
  marketCalendar.unavailable(page==='custom-curves'?'Complete a valid curve graph with available inputs to see its closes.':'Market-date availability could not be verified. Open the calendar to retry.');
  if(page==='custom-curves'&&['recipe_definition','custom_curve_definition','custom_curve_source','recipe_formula'].includes((error as {code?:string}).code??'')){marketCalendar.show();return;}
  throw error;
 }
}
// Opening working data on its newest close (D219, with D217's latest instant). The workspace-wide calendar's uniquely latest
// close is selected as if the person had picked it, several closes at that instant ask, and none selects nothing. The page
// that is showing then reads it.
const workspaceDates=(session:string):MarketDatesRequest=>({curve:null,timeZone:prefs.timeZone,session,definition:null,maximumDates:1});
async function selectWorkspaceClose(target?:WorkingTarget):Promise<CloseChoice>{
 const date=target?.date,workingId=target?.workingId;
 if(closeSession===null||target&&target.session!==closeSession)return {kind:'none'};
 // A one-date (newest only) read cannot resolve an older selection. Keep the full
 // workspace result for the badge, even on a page without its own curve scope.
 const session=closeSession,request=workspaceDates(session);
 if(date)delete request.maximumDates;
 const catalog=await readMarketDates(request);
 if(!catalog||closeSession!==session)return {kind:'none'};
 workspaceCloses=catalog;
 let choice:CloseChoice;
 if(!date)choice=newestClose(catalog);
 else if(workingId){
  // An unrecorded snapshot has no session close revision to follow.
  const snapshot=directory().frames.find(f=>f.id===workingId&&!f.close&&f.businessDate===date);
  choice=snapshot?{kind:'single',closeId:snapshot.id,date}:{kind:'none'};
 }else{
  const closeId=uniqueClose(catalog,date);
  if(closeId){
   const close=directory().frames.find(f=>f.id===closeId)?.close;
   if(!close||close.session!==session||close.businessDate!==date||close.replacedBy)throw datesMismatch();
   choice={kind:'single',closeId,date};
  }else choice=closesOnDate(catalog,date).length?{kind:'choose',date}:{kind:'none'};
 }
 if(choice.kind==='single'){select('snapshot').value=choice.closeId;closeChanged();if(!historicalContext())await initializeContext();}
 return choice;
}
// Resolve ambiguity on the same workspace calendar, independent of the page's own scope (D162).
function askWorkspaceClose(date:string){
 if(!workspaceCloses)return;
 marketDatesLoaded=false;marketCalendar.update(workspaceCloses);marketCalendar.show(date);
}
// A click on Newer close available. Selecting it loads the page like a close the person picked.
async function openNewestClose(){
 const choice=await selectWorkspaceClose();
 if(choice.kind==='single')await loadSelectedClose();
 else if(choice.kind==='choose')askWorkspaceClose(choice.date);
}
// A newer close can arrive while a session is open. Opening a page and returning to the window ask again, in the
// background and without polling. The badge reports what the check found and only a click on it selects the newer close.
// A check that could not be made leaves the badge as the last one left it, and the next page or focus asks again.
// Events during an active check share one follow-up, using the then-current scope.
async function recheckNewestClose(){
 if(sessionEnded||asyncIdentityLost||!navigation||contextDirty||historicalContext()||!showsDate(page)||appModules.skipsCloseCheck(page)||['jobs','facilities','curve-marks'].includes(page)||closeSession===null)return;
 if(checkingCloses){closeCheckDue=true;return;}
 const owner=navigation;checkingCloses=true;
 try{
  const catalog=await readAvailability(workspaceDates(closeSession));
  if(catalog&&navigation===owner){const before=workspaceCloses&&latestInstant(workspaceCloses);workspaceCloses=catalog;renderCloseBadge();if(before!==latestInstant(catalog)){curveCloses=undefined;void loadLastCloses();void renderCurveCloses();}}
 }catch{/* the badge stays as the last check left it */}
 finally{checkingCloses=false;if(closeCheckDue&&!busy){closeCheckDue=false;void recheckNewestClose();}}
}
// The badge compares the close shown with the workspace's newest. Its basis is the latest instant known when that close was
// selected (taken the first time the close is rendered, and again whenever it is selected), so a later close is news
// whoever selected the close. A historical or unapplied view has no newest close to claim, and a workspace without closes
// has nothing to compare.
function currentCloseBadge():CloseBadge|null{
 const shownFrame=shownClose&&!contextDirty?navigation?.frames.find(f=>f.id===shownClose):undefined;
 if(shownFrame&&!shownFrame.close)return 'working';
 const closes=workspaceCloses,shown=shownClose,latest=closes?latestInstant(closes):null;
 if(latest&&closeBasis?.close!==shown)closeBasis={close:shown,latest};
 return closes&&latest&&closeBasis&&!contextDirty&&!historicalContext()?closeBadge(shown,closeBasis.latest,closes):null;
}
// The dashboard's close footers say what the badge says.
function renderCloseBadge(){marketCalendar.badge(currentCloseBadge());if(page==='dashboard')dashboard.closeChanged();}
// The As of dates the selector offers: a historical view's own date's frames, or every frame of working data.
function offeredFrames(){const offer=sessionOffer(directory().frames,closeSession,historicalContext()?.effectiveOn??null);return [...offer.closes,...offer.working];}
// A working snapshot is offered apart from the session's closes and named as working data (D334).
function renderFrames(value:string){const frames=offeredFrames(),working=new Set(frames.filter(f=>!f.close).map(f=>f.id));
 choose('snapshot',[{value:'',name:closeSession===null?'Choose a session first':frames.length?'Choose a date…':'No inputs for this context date'},
  ...frameOptions(frames,prefs.timeZone).map(o=>working.has(o.value)?{...o,name:workingSnapshot(o.name)}:o)],value);select('snapshot').title=`Times shown in ${prefs.timeZone}`;shownClose=select('snapshot').value;invalidateMarketDates();}
// The board's shapes are those of one close of one directory, read for one account and context: any change of them leaves none read.
// Undefined waits for the user's first query. An explicitly empty search matches the selected market and type.
let curveQuery:string|undefined;
const curveSearch=$<HTMLInputElement>('curve-query-text');
let draftMarket:string|null=null;
let draftType:Preferences['marketType']='all';
function showCurveType(type:Preferences['marketType']){
  draftType=type;
  document.querySelectorAll<HTMLButtonElement>('#curve-query [data-type]').forEach(button=>{
    const active=button.dataset.type===type;
    button.classList.toggle('active',active);button.setAttribute('aria-pressed',String(active));
  });
}
function forgetCurveQuery(){
  draftMarket=null;select('commodity').value='';showCurveType('all');
  curveSearch.value='';clearCurveResults();
}
function clearCurveResults(){
  $('curve-library').hidden=true;$('curves').replaceChildren();
  curveQuery=undefined;forgetLastCloses();
  boardObserver?.cancel();boardObserver=undefined;boardLoading=undefined;boardShapes=undefined;observeBoard=()=>{};
  $('market-board-groups').replaceChildren();text('market-board-title','Choose curves');
}
const boardScope=()=>JSON.stringify([administrationScope,currentProfile,select('snapshot').value,closeSession,contextDirty,curveQuery,prefs.market,prefs.marketType]);
function readShapes():ReadonlyMap<string,CurveShape|string>{const kept=boardShapes;return kept&&kept.owner===navigation&&kept.scope===boardScope()?kept.shapes:new Map();}
function board(){
  if(asyncIdentityLost||sessionEnded||curveQuery===undefined)return {groups:[],by:prefs.browseBy,canChoose:false};
  return marketBoard(directory(),{by:prefs.browseBy,commodity:prefs.market,type:prefs.marketType,query:curveQuery},select('snapshot').value?readShapes():null);
}
// Choosing a curve, from the library or from its card on the board, or no curve, which shows the board again.
async function selectCurve(code:string,signal?:AbortSignal){
  signal?.throwIfAborted();
  const previous=curve?directory().curves.find(c=>c.code===curve)?.source:null;
  const selected=code?listedCurve(code).source:null;
  curve=code;
  if(JSON.stringify(previous)!==JSON.stringify(selected))workspace=undefined;
  invalidateMarketDates();
  const priced=curve&&select('snapshot').value&&!$('curve-detail').hidden&&!$('curve-chart').classList.contains('empty');
  if(priced)forgetPrices();
  else clearPrices();
  if(!curve){renderContext();await loadBoard();return;}
  const owner=navigation,generation=marketDateGeneration;
  try{
    if(select('snapshot').value)await build(signal);
    else{try{await loadWorkspace(signal);signal?.throwIfAborted();renderContext();}finally{if(navigation===owner&&marketDateGeneration===generation)deferCurveCloses(signal);}}
  }
  catch(error){
    if(!signal?.aborted&&navigation===owner&&marketDateGeneration===generation)clearPrices();
    throw error;
  }
}
function chooseCurve(code:string){
 if(busy)return;
 if(pointTraderMark.unsaved()){void pointTraderMark.leave().then(leave=>{if(leave)chooseCurve(code);});return;}
 if(pageRead?.page==='market'){pageRead.controller.abort();pageRead=undefined;}
 cancelCurveRead();const reading=curveRead=new AbortController();$('market-page').dataset.readState='pending';$('error').hidden=true;syncControls();
 // The chosen row is marked at once; the library is drawn again with the curve's prices.
 for(const row of document.querySelectorAll<HTMLElement>('#curves .curve-button[data-curve]')){row.classList.toggle('selected',row.dataset.curve===code);row.setAttribute('aria-pressed',String(row.dataset.curve===code));}
 void selectCurve(code,reading.signal).catch(error=>{if(curveRead===reading&&!reading.signal.aborted){text('error',errorMessage(error));$('error').hidden=false;}})
  .finally(()=>{if(curveRead===reading){curveRead=undefined;$('market-page').dataset.readState='ready';syncControls();}});
}
// The market board, while no curve is shown: every listed curve at the selected close, or what to choose before there is one.
function renderMarketBoard(){
  const shown=!asyncIdentityLost&&!sessionEnded&&(!curve||!workspace),close=navigation&&!contextDirty?navigation.frames.find(f=>f.id===select('snapshot').value):undefined;
  const waiting=curveQuery===undefined,groups=shown&&!waiting&&navigation?board().groups:[];
  const count=groups.reduce((total,group)=>total+group.cards.length,0),display=!contextDirty&&count>0;
  $('curve-query-new').hidden=waiting&&!curve;
  $('market-board').hidden=!shown;$('market-board-empty').hidden=display;$('market-board-groups').hidden=!display;
  text('market-board-title',waiting?'Choose curves':String(count)+(count===1?' curve':' curves')+(curveQuery?' matching “'+curveQuery+'”':''));
  text('market-board-status',close&&!waiting?'Prices at the close of '+instant(close.at):display?'Choose a market date to see prices.':'');
  text('market-board-empty-title',waiting?'Find curves at this close':!count?'No matching curves':'Apply the changed context');
  text('market-board-empty-help',waiting?'Choose a market to see all its curves, or narrow the query by name, code or type.':
    !count?'Try another name, code, market or type.':'Apply the changed context to see prices.');
  if(shown&&display)renderBoard($('market-board-groups'),groups,chooseCurve,busy,curve=>lastCloses.get(curve)?.businessDate??null,code=>{const configuration=directory().curveConfigurations.find(c=>c.curve===code);return configuration?curveConfigurationButton(curveName(code),configuration):null;});else $('market-board-groups').replaceChildren();
  // Last-close labels can replace cards after the first batch was observed.
  observeBoard();
}
// Optional card and library sparklines read only after their element enters the viewport.
// Every delayed reply is tied to the same account directory, close and context.
let boardObserver:{cancel:()=>void;reset:(targets:Iterable<Element>)=>void}|undefined,observeBoard=()=>{};
let boardLoading:{owner:object;generation:number;scope:string;reading:()=>boolean}|undefined;
async function loadBoard(){
  if(page==='market'&&curveQuery!==undefined&&!lastClosesRequested)void loadLastCloses();
  if(page==='market'&&navigation&&boardLoading?.owner===navigation&&boardLoading.generation===marketGeneration&&boardLoading.scope===boardScope()&&boardLoading.reading()){
    renderBrowse();renderMarketBoard();return;
  }
  boardObserver?.cancel();boardObserver=undefined;
  if(page!=='market'||contextDirty||!navigation)return;
  if(curveQuery===undefined||!select('snapshot').value){renderBrowse();renderMarketBoard();return;}
  const owner=directory(),started=marketGeneration,scope=boardScope(),source={snapshotId:frame().id,context:historicalContext()};
  const current=()=>boardObserver===observer&&page==='market'&&!contextDirty&&navigation===owner&&started===marketGeneration&&scope===boardScope();
  const reader=batchReads<string,CurveShape|string>({maximum:curvesPerRead,current,
    read:async curves=>{
      try{return await readCurveShapes(api,source,curves);}
      catch(error){return new Map(curves.map(code=>[code,`Curve shape unavailable · ${errorMessage(error)}`]));}
    },
    received:(read,curves)=>{
      const shapes=new Map(readShapes());for(const code of curves)shapes.set(code,read.get(code)??'Curve shape unavailable · the read did not return this curve');
      boardShapes={owner,scope,shapes};renderBrowse();renderMarketBoard();
    }});
  const visibility=visibleReads(current,target=>{void reader.get([(target as HTMLElement).dataset.curve!]);});
  const observer={reset:visibility.reset,cancel:()=>{reader.cancel();visibility.cancel();}};
  const observe=()=>{
    const targets:HTMLElement[]=[];
    for(const target of document.querySelectorAll<HTMLElement>('#curves .curve-button[data-curve],#market-board .market-card[data-curve]')){
      const code=target.dataset.curve!,entry=owner.curves.find(c=>c.code===code);
      if(!reader.has(code)&&typeof readShapes().get(code)!=='object'&&entry?.marketType!=='rates')targets.push(target);
    }
    observer.reset(targets);
  };
  boardObserver=observer;observeBoard=observe;boardLoading={owner,generation:started,scope,reading:reader.busy};renderBrowse();renderMarketBoard();
}
// Every curve keeps an inspection destination, even when its authoring is unavailable.
// Each listed curve's newest close in the chosen session, from the backend. A read that fails leaves the curves naming none.
let lastCloses:ReadonlyMap<string,{curve:string;id:string;businessDate:string;at:string}>=new Map(),lastClosesRead=0,lastClosesRequested=false;
const lastCloseText=(code:string)=>{const last=lastCloses.get(code);return last?` · last close ${displayDate(last.businessDate)}`:'';};
function forgetLastCloses(){lastClosesRead++;lastCloses=new Map();lastClosesRequested=false;}
async function loadLastCloses(){
 forgetLastCloses();
 if(!navigation||contextDirty||sessionEnded||asyncIdentityLost||closeSession===null||curveQuery===undefined||!board().groups.length)return;
 lastClosesRequested=true;
 const started=lastClosesRead,owner=navigation,session=closeSession;
 try{const read=await api<{curves:{curve:string;id:string;businessDate:string;at:string}[]}>('market/last-closes',{session});if(started===lastClosesRead&&navigation===owner&&closeSession===session&&!contextDirty&&!sessionEnded&&!asyncIdentityLost){lastCloses=new Map(read.curves.map(item=>[item.curve,item]));renderBrowse();renderMarketBoard();}}
 catch{if(started===lastClosesRead)lastClosesRequested=false;}
}
// The closes the curve in view can price, newest first. Reading them is separate from pricing, so a close the curve is missing from still lists the closes it has.
let curveCloses:{key:string;closes:{id:string;businessDate:string}[]}|undefined;
let curveClosesRead:AbortController|undefined;
// Reads the closes of the curve in view unless they are held: 'held' when they can be drawn, 'none' when there are none to show,
// 'stale' when another curve came into view meanwhile.
async function loadCurveCloses():Promise<'held'|'none'|'stale'>{
 if(!curve||!navigation||closeSession===null)return 'none';
 const offered=offeredFrames().filter(frame=>frame.close);
 const maximumDates=curveCloseDepth(offered,select('snapshot').value);
 const code=curve,key=JSON.stringify([code,closeSession,prefs.timeZone,historicalContext()?.contextId??null,maximumDates]);
 if(curveCloses?.key===key)return 'held';
 curveClosesRead?.abort();
 const reading=curveClosesRead=new AbortController();
 let catalog:MarketDates|undefined;
 // A read that failed or no longer applies is not remembered, so the next render asks again.
 try{catalog=await readAvailability({curve:code,timeZone:prefs.timeZone,session:closeSession,definition:null,maximumDates},reading.signal);}catch{catalog=undefined;}
 finally{if(curveClosesRead===reading)curveClosesRead=undefined;}
 if(reading.signal.aborted||curve!==code)return 'stale';
 if(!catalog)return 'none';
 curveCloses={key,closes:catalog.dates.flatMap(day=>day.frames.map(close=>({id:close.id,businessDate:close.businessDate}))).reverse()};
 return 'held';
}
function drawCurveCloses(state:'held'|'none'|'stale'){
 const host=$('curve-closes'),code=curve;
 if(state==='stale')return;
 if(state==='none'||!curveCloses){host.hidden=true;host.replaceChildren();return;}
 const list=el('ol');list.className='vol-close-list';
 for(const close of curveCloseStrip(curveCloses.closes,select('snapshot').value)){const current=close.id===select('snapshot').value,chip=el('button');chip.type='button';chip.className='vol-close-chip';chip.dataset.close=close.id;chip.setAttribute('aria-current',String(current));chip.append(el('span',displayDate(close.businessDate)));chip.disabled=busy||!!curveRead;if(!current)chip.onclick=()=>void offerClose(close.id,{page:'market',curve:code});const item=el('li');item.append(chip);list.append(item);}
 const label=el('span','Closes');label.className='vol-closes-label';host.replaceChildren(label,list);host.hidden=!curveCloses.closes.length;
}
function deferCurveCloses(signal?:AbortSignal){
 // Paint accepted prices (or the empty failed view) before its advisory read.
 const owner=navigation,generation=marketDateGeneration;
 requestAnimationFrame(()=>requestAnimationFrame(()=>{
  if(!signal?.aborted&&navigation===owner&&marketDateGeneration===generation)void renderCurveCloses();
 }));
}
async function renderCurveCloses(){
 // A replacement retains the old priced view until its successor is installed.
 // Advisory reads must not put the chosen curve's closes beside those old prices.
 const replacing=()=>!result&&!$('curve-chart').classList.contains('empty');
 if(replacing())return;
 const owner=navigation,generation=marketDateGeneration,state=await loadCurveCloses();
 if(navigation===owner&&marketDateGeneration===generation&&!replacing())drawCurveCloses(state);
}
// A close another page offers, other than the header's As of, is the person's to take: nothing moves until they choose (D361). Only a recorded close has an address a separate window can open.
const frameName=(f:FrameSummary)=>f.close?`${closeSessionNames.get(f.close.session)??f.close.session} · ${displayDate(f.close.businessDate)}`:workingSnapshot(instant(f.at));
async function offerClose(id:string,target:CloseTarget){
 if(id===select('snapshot').value)return;
 // A close recorded after this page listed its closes is in the backend's answer before it is in the directory.
 if(!directory().frames.some(f=>f.id===id))await act(()=>reload(select('snapshot').value));
 const frames=directory().frames,chosen=frames.find(f=>f.id===id);
 if(!chosen){text('error','That close is not available in this view. Choose a date in As of.');$('error').hidden=false;return;}
 const current=frames.find(f=>f.id===select('snapshot').value);
 const windowUrl=chosen.originCloseId&&!historicalContext()?closeLinkHref({...target,close:chosen.originCloseId},location.pathname,location.search):null;
 if(await askCloseChoice({close:frameName(chosen),current:current?frameName(current):'not chosen',windowUrl}))chooseClose(id,target);
}
// Applies to the opening of this window only: switching demo user starts from the newest close, as any opening does (D219).
let openedLink=closeLink(location.search),linkedFrameId='';
// A window opened at a named close starts there and says so. A close this view no longer offers is named as gone and nothing is chosen in its place.
async function selectLinkedClose(id:string):Promise<CloseChoice>{
 const note=$('close-window-note'),frame=linkedFrame(offeredFrames(),id);note.hidden=false;
 if(!frame||closeSession===null){text('close-window-note','This window’s close is not available in this view. Choose a date in As of.');return {kind:'none'};}
 const catalog=await readMarketDates(workspaceDates(closeSession));if(catalog)workspaceCloses=catalog;
 linkedFrameId=frame.id;select('snapshot').value=frame.id;closeChanged();await initializeContext();
 text('close-window-note',`Separate window · ${frameName(frame)}. Your other window keeps its own As of.`);
 return {kind:'single',closeId:frame.id,date:frame.close?.businessDate??''};
}
function curveConfigurationButton(name:string,configuration:CurveConfiguration,compact=false){
  const action=curveConfigurationAction(configuration),gear=el('button',compact?'⚙\uFE0E':action);gear.type='button';gear.className=compact?'curve-configure':'secondary';gear.dataset.curveConfigure=configuration.curve;gear.dataset.canEdit=String(configuration.canEdit);
  gear.title=`${action}: ${name}${configuration.reason?' · '+configuration.reason:''}`;gear.setAttribute('aria-label',`${action}: ${name}`);gear.disabled=busy||contextDirty;gear.onclick=()=>void openCurveConfiguration(configuration);return gear;
}
function curveRow(curveButton:HTMLButtonElement,name:string,configuration:CurveConfiguration){
  const row=el('div');row.className='curve-row';row.append(curveButton,curveConfigurationButton(name,configuration,true));return row;
}
// Rebuild options on directory changes only. Late price reads must leave edits alone.
function updateCurveMarkets(owner:MarketNavigation){
  if(curve&&!owner.curves.some(c=>c.code===curve)){
    curve='';clearPrices();$('curve-detail').hidden=true;
  }
  const markets=navigationCategories(owner).map(c=>({value:c.code,name:c.name}));
  const available=(code:string|null)=>code===null||markets.some(m=>m.value===code);
  if(curveQuery!==undefined&&!available(prefs.market))clearCurveResults();
  if(!available(draftMarket))draftMarket=null;
  choose('commodity',[{value:'',name:'All markets'},...markets],draftMarket??'');
}
function renderBrowse(){
  const owner=directory();
  const {groups,by,canChoose}=board();
  $('curve-library').hidden=groups.length<2;$('curve-grouping').hidden=!canChoose;
  select('browse-by').value=by;
  if(groups.length<2){$('curves').replaceChildren();return;}
  text('curve-count',String(groups.reduce((n,g)=>n+g.cards.length,0)));
  $('curves').replaceChildren(...groups.map(group=>{const section=el('details'),key=by+'|'+group.key;section.className='curve-group';section.open=!prefs.collapsedCurveGroups.includes(key);section.append(el('summary',group.name));
    section.ontoggle=()=>{if(!section.isConnected||navigation!==owner)return;const closed=prefs.collapsedCurveGroups.includes(key);if(closed===!section.open)return;prefs.collapsedCurveGroups=section.open?prefs.collapsedCurveGroups.filter(k=>k!==key):[...prefs.collapsedCurveGroups,key].slice(-64);persist();};
    // Named commodity and curve-kind icons distinguish identity; the sparkline is decorative.
    group.cards.forEach(c=>{const button=el('button'),line=librarySparkline(c),commodity=commodityIcon(c);button.dataset.curve=c.curve;button.className='curve-button'+(c.curve===curve?' selected':'');button.disabled=busy;button.setAttribute('aria-pressed',String(c.curve===curve));button.append(...commodity?[commodity]:[],kindBadge(c.curveKind),el('span',c.name),el('small',c.type+lastCloseText(c.curve)),...(line?[line]:[]));button.onclick=()=>chooseCurve(c.curve);const configuration=directory().curveConfigurations.find(item=>item.curve===c.curve);section.append(configuration?curveRow(button,c.name,configuration):button);});return section;}));
}
function renderContext(){
  const example=directory().example;$('example').hidden=!example;text('example-help',example?`${curveName(example.curve)} · ${instant(example.at)}`:'No market inputs have been imported.');renderLayout();renderBrowse();renderMarketBoard();$('curve-detail').hidden=!curve||!workspace;
  $('curve-power').hidden=!curve||!workspace?.powerCurveCodes.includes(curve);
  if(curve&&workspace){const c=selectedCurve(),listed=listedCurve(),kind=listed.marketType;renderSummary();text('curve-kind',navigationCurveKind(listed));text('curve-title',curveName(curve));$('curve-kind-badge').replaceChildren(kindBadge(listed.kind,'md'));
    // A rate curve's currency is its own (D359); its mark unit is stated by the evaluated result.
    const rateCurrency=kind==='rates'?val(c,'currency_code'):undefined;
    text('unit',rateCurrency?`${val(row('currencies','code',rateCurrency,true),'display_code')}${result?.kind==='rates'&&result.markUnitLabel?' · '+result.markUnitLabel:''}`:unit(val(c,'quote_code')));
    const configuration=directory().curveConfigurations.find(c=>c.curve===curve),link=$<HTMLButtonElement>('curve-definition-link');link.hidden=!configuration;
    if(configuration){link.textContent=curveConfigurationAction(configuration);link.title=configuration.reason??'Open the exact saved definition';link.disabled=busy||contextDirty;}
    text('chart-title',kind==='rates'?'Zero-rate curve':kind==='futures'?'Futures curve':kind==='forwards'?'Forward curve':'Mixed curve');
    text('source-title',kind==='rates'?'Rates behind this curve':'Prices behind this curve');text('source-help',kind==='rates'?'Annual zero rates for the listed maturities.':'Prices and conversion factors for the selected market date.');text('contracts-help',kind==='rates'?'Choose a maturity to see its rate history and how it’s priced.':'Choose a contract to see its price history and how it’s priced.');
    prepareCurveDetails();}
  showView(prefs.tab);
}
const rateTenor=(series:Row)=>data().definitions.rate_curve_tenors.find(t=>t.curve_code===curve&&t.series_id===series.id);
const rateMarkUnit=()=>result?.kind==='rates'&&result.markUnitLabel?result.markUnitLabel:'per year';
function inputUnit(series:Row){
  if(rateTenor(series))return `Annual zero rate (${rateMarkUnit()})`;
  if(series.quote_code)return unit(val(series,'quote_code'));const spec=row('value_specifications','code',val(series,'value_specification_code'),true);if(spec.kind==='dimensionless')return 'Ratio';
  const a=row('quantity_specifications','code',val(spec,'numerator_quantity_code'),true),b=row('quantity_specifications','code',val(spec,'denominator_quantity_code'),true);return `${commodityName(val(a,'commodity_code'),data())} ${val(row('units','code',val(a,'unit_code'),true),'symbol')} / ${commodityName(val(b,'commodity_code'),data())} ${val(row('units','code',val(b,'unit_code'),true),'symbol')}`;
}
function sourceName(series:Row){
  const tenor=rateTenor(series);if(tenor)return `Zero rate · ${val(tenor,'label')}`;
  if(!series.contract_id)return 'Conversion factor';
  const direct=data().definitions.curves.filter(c=>c.rule==='direct'&&c.quote_code===series.quote_code&&data().definitions.curve_members.some(m=>m.curve_code===c.code&&m.contract_id===series.contract_id));
  return direct.length===1?curveName(val(direct[0],'code')):'Market price';
}
function settlementText(){
  const target=row('settlement_targets','code',val(selectedCurve(),'settlement_target_code'),true);
  return target.kind==='future_series'?'Follows this futures contract':`${referenceName('price_index_definitions',val(target,'index_a_code'))}${target.index_b_code?' less '+referenceName('price_index_definitions',val(target,'index_b_code')):''}`;
}
// Convention labels come with the evaluated rate result; the browser names them and computes nothing.
function rateConvention(){
  if(!result||!result.convention)throw Error('This interest-rate convention cannot be displayed yet.');
  return result.convention;
}
function renderSummary(){
  const items=result&&curve?summaryTiles(result,result.kind==='rates'?'':settlementText()):[];
  $('curve-summary').hidden=!items.length;
  // A figure is one token that never splits; the curve's words, as its settlement, wrap in their tile instead.
  $('curve-summary').replaceChildren(...items.map(item=>renderTile({label:item.name,rows:[{figure:item.value}],words:!item.numeric})));
  const context=historicalContext(),banner=$('curve-mode');banner.hidden=!curve||contextDirty||(!context&&!canCorrect());
  banner.dataset.tone=context?'historical':'editor';
  text('curve-mode',context?`Historical view: ${displayDate(context.effectiveOn)}${context.knownAt?`, as known at ${instant(context.knownAt)}`:''}. Prices are read-only; return to working data to make changes.`:'You can correct source prices on the Price sources tab. Every earlier version stays available.');
}
function renderPrices(){
  if(!result)return;renderSummary();
  $<HTMLInputElement>('show-inactive-contracts').checked=prefs.contractDisplay.contracts==='captured_contracts_with_status_v1';
  const statuses=result.contractDisplay?.contracts.filter(c=>c.unavailableReason)??[];
  $('inactive-contracts').hidden=statuses.length===0;
  if(!statuses.length)$('inactive-contracts').replaceChildren();
  if(statuses.length)table('inactive-contracts',['Delivery period','Marking status','Boundary'],statuses.map(c=>[
    deliveryLabel(c.deliveryFrom,c.deliveryTo),c.expired?c.status:`${friendly(c.status)} · ${friendly(c.unavailableReason)}`,instant(c.expiry)]));
  const rates=result.kind==='rates';if(result.availability==='no_remaining_contracts'){pricingContract='';closeContract();text('price-date',`As of: ${instant(result.at)}`);text('build-info','No eligible live contracts');clearChart($('curve-chart'),'No eligible live contracts for this market date.');$('contracts').replaceChildren();return;}
  const exportCurve={snapshotId:result.snapshotId,curve:result.curve,contractDisplay:prefs.contractDisplay};
  renderChart($('curve-chart'),{exportImage:download=>void act(async()=>{try{await api('evaluate',exportCurve);}catch(error){clearPrices();throw error;}download();}),title:curveName(result.curve),axis:rates?'maturity':'delivery',unit:$('unit').textContent??'',series:[{name:curveName(result.curve),points:result.points.map(p=>({x:pointIdentity(p),label:rates?displayDate(pointDate(p)):deliveryLabel(p.deliveryFrom!,p.deliveryTo!),y:p.value}))}]});
  text('price-date',`As of: ${instant(result.at)}`);text('build-info',contractCountText(result));
  // A row, chosen or pressed with Enter, opens its contract in the panel, for the result it was drawn from.
  const shown=result;
  table('contracts',rates?['Maturity',`Zero rate (${rateMarkUnit()})`,'Discount factor']:['Delivery period','Price','Expires'],result.points.map(p=>[contractLabel(p),p.value,rates?p.displayDiscountFactor!:instant(p.expiry!)]),rates?[1,2]:[1],result.points.map(p=>[contractLabel(p),amountText(p.value,'price',p.priceTick),rates?amountText(p.discountFactor!,'factor'):instant(p.expiry!)]),
    index=>void act(async()=>{if(result===shown)await openContract(pointIdentity(shown.points[index]));}));
  $('contracts').querySelector('table')?.setAttribute('aria-describedby','contracts-help');
  renderContract();
}
async function build(signal?:AbortSignal){
  if(contextDirty)throw Error('Apply the changed context before viewing prices.');
  const owner=directory(),previousWorkspace=workspace,started=marketGeneration,scope=marketSelection(),closeGeneration=marketDateGeneration;
  try{
    const f=frame();if(!curve)throw Error('Choose a curve first.');
    const current=()=>{signal?.throwIfAborted();if(navigation!==owner||workspace!==previousWorkspace||started!==marketGeneration||scope!==marketSelection())throw staleSelection();};
    // Catalogue detail has its own HTTP read. Keep it out of the bounded price
    // result, and install neither response until both match this exact selection.
    const catalog=previousWorkspace??await readWorkspaceCatalog(signal);current();
    const hydrated=previousWorkspace??validateWorkspace(catalog,owner,started,scope);
    const {workspace:unexpectedWorkspace,...next}=await api<CurveResult & {workspace?:Workspace}>('evaluate',{snapshotId:f.id,curve,contractDisplay:prefs.contractDisplay,includeSources:true,sourceScope:"curve_lineage_v1",definitionScope:"curve_dependencies_v1"},signal);
    current();
    if(next.snapshotId!==f.id||next.curve!==curve||next.observationScope!=='curve_lineage_v1'||!Array.isArray(next.observations))throw Error('The selected price sources are missing or inconsistent. Refresh and try again.');
    if(unexpectedWorkspace!==undefined)throw Error('The price response contains an unexpected market catalog. Refresh and try again.');
    try{
      const selectedInputs=priceSourceInputIds(next,hydrated);
      // A contract-display change can reread this same curve and close under the same catalog.
      // Keep an inspected observation only while that read still selects it with the same correction access.
      if(input&&result&&(!previousWorkspace||result.curve!==next.curve||result.snapshotId!==next.snapshotId||
        result.inputSelection?.correctionsSupported!==next.inputSelection?.correctionsSupported||!selectedInputs.has(input)))
        forgetCorrection();
      if(result?.curve!==next.curve)drawCurveCloses('none');
      workspace=hydrated;data().observations=next.observations;result=next;renderContext();renderPrices();
    }
    catch(error){clearPrices();if(!previousWorkspace)workspace=undefined;throw error;}
  }finally{
    if(navigation===owner&&marketDateGeneration===closeGeneration)deferCurveCloses(signal);
  }
}
const contractLabel=(p:Point)=>result?.kind==='rates'?(p.label&&p.label!==p.maturity?`${p.label} · ${displayDate(pointDate(p))}`:displayDate(pointDate(p))):deliveryLabel(p.deliveryFrom!,p.deliveryTo!);
const staleSelection=()=>Error('The account or market selection changed. Reload before continuing.');
// Closes the contract panel without asking, and forgets the contract it showed and its history choices.
function closeContract(){contractPanel.reset();forgetContract();}
// The contract's row is marked open in every drawing of the table, as the panel is open on it.
function openRow(){const index=result?.points.findIndex(p=>pointIdentity(p)===contract)??-1;return index<0?undefined:$('contracts').querySelectorAll<HTMLElement>('tbody tr')[index];}
function markOpenRow(){$('contracts').querySelectorAll('tbody tr[aria-current]').forEach(row=>row.removeAttribute('aria-current'));if(contract)openRow()?.setAttribute('aria-current','true');}
function forgetContract(){contract='';historyData=undefined;historySeries=[];historyFailed=false;historyPolicy=revisionPolicies[0].policy;overlayRequests=[];}
// Opens a contract of the curve on screen in the panel and reads its history. The contract the panel shows already is only given focus,
// unless its history could not be read, which is then read again.
async function openContract(identity:string){
  if(!result)return;
  if(!result.points.some(p=>pointIdentity(p)===identity))throw Error('Please select this contract again.');
  const opener=contractPanel.current()===null?document.activeElement:undefined;
  if(!await contractPanel.open({kind:'curve-contract',curve:result.curve,contract:identity})||contract===identity&&!historyFailed)return;
  if(opener instanceof HTMLElement)contractOpener=opener;
  contract=identity;historyData=undefined;historySeries=[];historyFailed=false;
  renderContract();await history();
}
// Draws the panel's contract from the result on screen: its head, how it is priced and its history. A result that no longer prices
// it closes the panel, and says so.
function renderContract(){
  if(!result||!contract)return;
  const p=result.points.find(p=>pointIdentity(p)===contract);
  if(!p){closeContract();notice('The contract the panel showed has no price at this close, so the panel was closed.');return;}
  const rates=result.kind==='rates';
  const contractId=p.contractId,source=result.inputSelection?.source,pricedCurve=result.curve;
  const future=contractId&&source&&p.futureOpenForBooking&&knowledgeView()==='working'&&can('BookTrade')&&
    directory().curves.some(c=>c.code===pricedCurve&&c.source.definitionRevisionId===source.definitionRevisionId);
  contractPanel.head({kicker:`${curveName(result.curve)} · ${rates?'Maturity':'Contract'}`,title:contractLabel(p),sub:rates?`Discount factor ${p.displayDiscountFactor}`:`Expires ${instant(p.expiry!)}`,figure:rates?p.value:amountText(p.value,'price',p.priceTick),unit:$('unit').textContent??'',
    bookFuture:future?()=>openFutureTicket(pricedCurve,contractId!,source!.definitionRevisionId):undefined});
  const pricing=el('section');pricing.className='contract-flow pricing-flow';
  if(rates)pricing.append(el('h4',contractLabel(p)),rateFlow(p));else drawPricingGraph(pricing,pricingGraph(result,p));
  contractPanel.pricing().replaceChildren(pricing);
  markOpenRow();renderHistory();
}
function renderHistory(){
  if(!result||!contract)return;
  const choices={policy:historyPolicy,overlays:overlayRequests.length},rates=result.kind==='rates';
  if(!historyData){contractPanel.history({state:historyFailed?'failed':'reading',...choices});$('history-values').replaceChildren();return;}
  const p=result.points.find(p=>pointIdentity(p)===contract)!,points=historyData.points,labels=timeLabels(points.map(p=>p.at),prefs.timeZone);
  contractPanel.history({state:'read',...choices,basis:historyBasis(historyPolicy,historyData,instant),chart:{title:contractLabel(p),unit:$('unit').textContent??'',zone:prefs.timeZone,series:historyChart(historyData),overlays:historySeries}});
  table('history-values',['Market date',rates?`Zero rate (${rateMarkUnit()})`:'Price','Known at'],points.map((p,i)=>[labels[i],historyPriceLabel(p),knownAtText(p,instant)]),[1],
    points.map((p,i)=>[labels[i],p.value===null?historyPriceLabel(p):amountText(p.value,'price',decimalTick()),knownAtText(p,instant)]));
}
// The overlay catalog, read once for the account on screen.
async function readOverlayCatalog(){
  const scope=administrationScope+':'+currentProfile;
  if(overlayCatalog?.scope===scope)return overlayCatalog.catalog;
  const started=marketGeneration,catalog=await api<OverlayCatalog>('analytics/overlays');
  if(started!==marketGeneration||scope!==administrationScope+':'+currentProfile)throw staleSelection();
  if(typeof catalog?.policy!=='string'||!Array.isArray(catalog.overlays))throw Error('The overlay catalog is missing or inconsistent. Refresh and try again.');
  overlayCatalog={scope,catalog};return catalog;
}
// Reads the history of the panel's contract under the revision policy and overlays chosen. Each read, the catalog's included, is kept
// only for the result, contract, account, close and choices it was made for; one the person closed the panel during is dropped.
async function history(){
  if(!result||!contract)return;
  const owner=result,selected=contract,started=marketGeneration,scope=marketSelection(),policy=historyPolicy,overlays=overlayRequests;
  const current=()=>result===owner&&contract===selected&&started===marketGeneration&&scope===marketSelection()&&policy===historyPolicy&&overlays===overlayRequests;
  historyData=undefined;historySeries=[];historyFailed=false;renderHistory();
  try{
    const catalog=await readOverlayCatalog();
    if(!contract)return;if(!current())throw staleSelection();
    contractPanel.catalog(catalog);
    const next=await api<ContractHistory>('history',{revisionPolicy:policy,snapshotId:owner.snapshotId,curve:owner.curve,...(owner.kind==='rates'?{seriesId:selected}:{contractId:selected}),...(overlays.length?{overlays}:{})});
    if(!contract)return;if(!current())throw staleSelection();
    historyBasis(policy,next,instant);
    historySeries=answeredOverlays(overlays,next.overlays,catalog,'conflict' in historyChart(next));historyData=next;
  }catch(error){if(current()){historyFailed=true;renderHistory();}throw error;}
  renderHistory();
}
const canCorrectPrice=()=>canCorrect()&&result?.inputSelection?.correctionsSupported===true;
function renderInputs(){
  if(!result||!result.points.length){text('inputs',result?'No price sources are needed for an empty delivery window.':'Choose a market date to view price sources.');text('input-count','');return;}
  const used=new Set(sourcePoints().flatMap(p=>p.lineage));const obs=[...used].map(observation);text('input-count',`${obs.length} prices & factors`);
  table('inputs',[isRates()?'Tenor':'Delivery period','Input','Source','Value','Units',''],obs.map(o=>{const series=row('series','id',val(o,'series_id')),c=series.contract_id?row('contracts','id',val(series,'contract_id')):undefined;return [c?deliveryLabel(val(c,'delivery_from'),val(c,'delivery_to')):rateTenor(series)?val(rateTenor(series)!,'label'):'All months',sourceName(series),referenceName('sources',val(o,'source_code')),val(o,'value'),inputUnit(series),action(canCorrectPrice()?'Correct price':'View versions',async()=>{input=val(o,'id');renderRevisions();})];}),[3]);renderRevisions();
}
function renderRevisions(){
  if(!input||!result||!sourcePoints().some(p=>p.lineage.includes(input))){$('revision-card').hidden=true;return;}
  const o=observation(input),series=row('series','id',val(o,'series_id'));$('revision-card').hidden=false;text('correction-description',`${sourceName(series)} · ${instant(val(o,'observed_at'))} · ${inputUnit(series)}`);
  const editor=canCorrectPrice();$('correction-form').hidden=!editor;text('changes-title',`${editor?'Correct':'Versions of'} this ${isRates()?'rate':'price'}`);
  text('edit-help',isRates()?`Enter the annual zero rate in ${rateMarkUnit()}. Earlier versions stay available.`:'Earlier prices stay available. Saving adds a new version for you to view.');
  if(draftFor!==input){$<HTMLInputElement>('correction-value').value=val(o,'value');draftFor=input;}
  const revisions=data().observations.filter(r=>r.series_id===o.series_id&&r.source_code===o.source_code&&r.source_event_id===o.source_event_id&&r.observed_at===o.observed_at&&r.role===o.role);
  table('revisions',['Version','Value','Saved','Context'],revisions.map((r,i)=>[i===0?'Original':`Change ${i}`,val(r,'value'),instant(val(r,'received_at')),r.id===input?'Selected by context':'Recorded history']),[1]);
}
function pricingPoint(){
  if(!result)throw Error('Choose a market date first.');
  const point=result.points.find(p=>pointIdentity(p)===pricingContract);
  if(!point)throw Error('Choose a contract for the pricing breakdown.');return point;
}
function pricingPoints(){
  if(!result||!result.points.length)throw Error('The contract pricing details are unavailable.');
  return showAllContracts?result.points:[pricingPoint()];
}
function sourcePoints(){return sourceOnlyCurve()&&result?result.points:pricingPoints();}
function drawPricingGraph(target:HTMLElement,graph:PricingGraph){renderPricingGraph(target,graph,curveName,unit);}
// A maturity's discount factor from its zero rate, under the convention the evaluated result states.
function rateFlow(point:Point){
  const convention=rateConvention();
  if(point.mark===undefined||point.actualDays===undefined||point.discountFactor===undefined||point.displayDiscountFactor===undefined)throw Error('The rate calculation details are unavailable.');
  const flow=el('div');flow.className='rate-flow';
  for(const [title,value,detail] of [['Zero rate',`${point.mark} ${rateMarkUnit()}`,'Annual zero rate'],['Time to maturity',`${point.actualDays} days`,convention.dayCount],['Discount factor',point.displayDiscountFactor,convention.compounding]]){const card=el('div');card.className='rate-step';card.append(el('small',title),el('strong',value),el('span',detail));flow.append(card);}
  return flow;
}
function clearCurveTabs(){
  drawnCurveTabs.clear();
  document.body.classList.toggle('showing-all-contracts',showAllContracts&&!!result);
  for(const id of ['source-flow','dependencies','mappings','inputs','revisions'])$(id).replaceChildren();
  for(const id of ['source-contract','pricing-contract'])choose(id,[],'');
  text('input-count','');$('revision-card').hidden=true;
}
// Check the evaluated graph and rate conventions before presenting prices, whichever tab is open.
function prepareCurveDetails(){
  clearCurveTabs();curveDetails=undefined;
  if(!result?.points.length)return;
  if(!result.points.some(p=>pointIdentity(p)===pricingContract))pricingContract=pointIdentity(result.points[0]);
  const points=pricingPoints();
  if(result.kind==='rates'){
    rateConvention();
    if(points.some(p=>p.mark===undefined||p.actualDays===undefined||p.discountFactor===undefined||p.displayDiscountFactor===undefined))
      throw Error('The rate calculation details are unavailable.');
    curveDetails={points,graphs:[],workbook:showAllContracts?rateWorkbook(result):undefined};
  }else{
    const graphs=points.map(point=>pricingGraph(result!,point));
    const workbook=showAllContracts||graphs.every(graph=>graph.nodes.length===1)?curveWorkbook(result,unit,curveName):undefined;
    curveDetails={points,graphs,workbook};
  }
}
function renderCurveTab(view:Preferences['tab']){
  if(view==='prices'||page!=='market'||!curve||!workspace||contextDirty||drawnCurveTabs.has(view))return;
  if(!result&&select('snapshot').value)return;
  try{
    renderBreakdown(view);
    if(view==='inputs')renderInputs();
    drawnCurveTabs.add(view);
  }catch(error){clearCurveTabs();throw error;}
}
function renderBreakdown(view:CurveDetailTab){
  const sources=view==='inputs',selector=sources?'source-contract':'pricing-contract',toggle=sources?'source-all':'pricing-all';
  const target=$(sources?'source-flow':'dependencies');
  text(toggle,showAllContracts?'Show selected contract':'Show all contracts');$(toggle).setAttribute('aria-pressed',String(showAllContracts));
  if(sources)select(selector).closest<HTMLElement>('.pricing-toolbar')!.hidden=sourceOnlyCurve();
  if(!result||!curveDetails){
    target.replaceChildren(el('p',result?'No eligible live contracts for this market date.':'Choose a market date to see the contract pricing breakdown.'));
    return;
  }
  const {points,graphs,workbook}=curveDetails,rates=result.kind==='rates';
  choose(selector,result.points.map(p=>({value:pointIdentity(p),name:rates?displayDate(pointDate(p)):deliveryLabel(p.deliveryFrom!,p.deliveryTo!)})),pricingContract);
  const content=document.createDocumentFragment();
  if(workbook&&(showAllContracts||sources&&sourceOnlyCurve())){
    const host=el('section');renderWorkbook(host,workbook);content.append(host);
  }else if(rates){
    for(const point of points){const section=el('section');section.className='contract-flow pricing-flow';section.append(el('h4',contractLabel(point)),rateFlow(point));content.append(section);}
  }else{
    for(const graph of graphs){const section=el('section');section.className='contract-flow pricing-flow';drawPricingGraph(section,graph);content.append(section);}
  }
  target.replaceChildren(content);
  if(sources)return;
  if(rates){
    table('mappings',['Tenor','Maturity','Discount factor'],points.map(p=>[p.label??'',displayDate(pointDate(p)),p.discountFactor!]),[2]);
  }else{
    table('mappings',['Delivery period','Step','Curve','Calculation','Result','Units'],graphs.flatMap(graph=>graph.nodes.map((n,i)=>[deliveryLabel(graph.root.deliveryFrom,graph.root.deliveryTo),String(i+1),`${curveName(n.curve)} · ${deliveryLabel(n.deliveryFrom,n.deliveryTo)}`,pricingEquation(n,graph),n.value,unit(n.quote)])),[4]);
    $('mappings').append(el('p',`Settlement: ${settlementText()}.`));
  }
}

function referenceName(table:string,code:string,references=presentedReferences(data())){return referenceLabel(exactRow(references[table]??[],'code',code));}
const linkedTables:Record<string,string>={commodity_code:'commodities',fuel_commodity_code:'commodities',output_commodity_code:'commodities',currency_code:'currencies',quote_currency_code:'currencies',unit_code:'units',lot_unit_code:'units',from_unit_code:'units',to_unit_code:'units',quote_unit_code:'units',fuel_unit_code:'units',output_unit_code:'units',location_code:'locations',type_code:'location_types',exchange_code:'exchanges',clearing_house_code:'clearing_houses',source_code:'sources',qualification_source_code:'sources',product_code:'futures_products',series_code:'futures_series',clock_code:'clock_rules',market_clock_code:'clock_rules',calendar_code:'calendars',trading_calendar_code:'calendars',quantity_code:'quantity_specifications',basis_code:'measurement_bases',index_a_code:'price_index_definitions',index_b_code:'price_index_definitions',index_code:'price_index_definitions',numerator_quantity_code:'quantity_specifications',denominator_quantity_code:'quantity_specifications'};
type ReferenceRows=Pick<ReferencePage,'references'|'referenceDisplay'|'referenceRevision'>;
function referenceValue(r:Row,key:string,read:ReferenceRows){
  if(r[key]===null)return '—';if(key==='weekend_mask')return weekendDays(r[key]);const value=val(r,key);if(value==='true'||value==='false')return value==='true'?'Yes':'No';if(linkedTables[key]){const linked=linkedTables[key],rows=displayReferenceRows(linked,read.references[linked]??[],read.referenceDisplay,read.referenceRevision);return referenceName(linked,value,{[linked]:rows});}
  if(key.endsWith('_at')||key==='eligible_from')return instant(value);if(key==='code')return friendly(value);if(key==='name')return displayName(value);
  if(/^-?\d+(\.\d+)?$/.test(value)||['name','symbol','display_code','source_series_code','zone_name','series_label','delivery_from','delivery_to','event_date','date','locator','evidence'].includes(key))return value;
  return friendly(value);
}
function clearReference(){referencePage=undefined;shownReference='';referenceEditor.reset();unitConverter.reset();$('reference').replaceChildren();text('reference-page-status','');$('reference-item').replaceChildren();$('reference-item').hidden=true;$('reference-list').hidden=false;}
const referenceSections=()=>dataSections(Object.keys(data().references)).flatMap(g=>g.sections);
// The chosen category, shown as its group and tab, with its list or one of its items (`listed`). One no longer available is an
// error, and the next opening starts on Currencies.
function referenceCategory(){
  const selected=referenceTable||'currencies',section=referenceSections().find(s=>s.value===selected);
  if(!section){referenceTable='';referenceConsole.show('reference');throw Error('These details are unavailable. Please refresh the page.');}
  referenceTable=selected;referenceConsole.show('reference',selected);text('page-title',section.name);$('page-title').title=section.name;text('data-description',section.consumer);
  return section;
}
const listAddress=(table:string,search:string):ReferenceAddress=>search?{table,search}:{table};
// Field names on an item's own page; elsewhere `name` is a list's Description column.
const itemFieldNames:Record<string,string>={name:'Name',display_code:'Display code'};
// The address of what the page shows. A move from a list, to another list or an item, is a new history entry; opening an address,
// or the page from elsewhere, replaces the entry that led to it.
function addressReference(address:ReferenceAddress){
  const hash=formatReferenceAddress(address),current=parseReferenceAddress(location.hash);shownReference=hash;
  if(location.hash===hash)return;
  if(current&&current.code===undefined)window.history.pushState(window.history.state,'',hash);else window.history.replaceState(window.history.state,'',hash);
}
// Opens a category's tab, with its rows matching `search` when one is given, at the page an item of it was opened from.
async function showReference(table:string,search:string){
  clearReference();await loadWorkspace();
  if(!referenceSections().some(s=>s.value===table)){referenceConsole.show('reference');throw Error('That reference table is not available here.');}
  const offset=referenceReturn?.table===table&&referenceReturn.search===search?referenceReturn.offset:0;referenceReturn=undefined;
  referenceTable=table;$<HTMLInputElement>('reference-search').value=search;await loadReference(offset,search);
}
// The page an address names: a category's list, or one item of it with a breadcrumb back to that list.
async function openReferenceItem(address:ReferenceAddress){
  const {table,code,search=''}=address;
  if(code===undefined)return showReference(table,search);
  const from=referencePage;
  clearReference();if(contextDirty)throw Error('Apply the changed context first.');await loadWorkspace();
  if(!referenceSections().some(s=>s.value===table)){referenceConsole.show('reference');throw Error('That reference table is not available here.');}
  if((keylessCategories as readonly string[]).includes(table))throw Error('Rows of this category have no page of their own. Choose the category to list them.');
  if(from)referenceReturn={table:from.table,search:from.search,offset:from.offset};
  referenceTable=table;const section=referenceCategory(),owner=data(),context=historicalContext()??null;
  // The editor adds the item's display version to these facts once it has read it.
  const heading={list:{name:section.name,address:listAddress(table,search)},facts:[['As of',context?`${displayDate(context.effectiveOn)}${context.knownAt?`, as known at ${instant(context.knownAt)}`:''}`:'Working data']] as const};
  const current=()=>workspace===owner&&!contextDirty&&page==='reference'&&referenceTable===table;
  // The display version the page read showed, which the editor's read must match.
  let shownVersion=0;
  try{
    if(table==='futures_products'){
      const read=await api<FuturesProductRead&{context:Context|null;profile:string}>('reference/futures-product?'+new URLSearchParams({code}));
      if(!current()||!sameReferenceRead(owner,table,read,context)||read.product?.code!==code||![read.series,read.milestones,read.executionPolicies].every(Array.isArray)||!read.references)
        throw Error('The futures product is missing or inconsistent. Refresh and try again.');
      renderFuturesProduct($('reference-item'),read,{list:heading.list,facts:heading.facts,instant});
      shownVersion=read.referenceDisplay?.version??0;
    }else{
      const read=await api<ReferencePage>('reference/catalog?'+new URLSearchParams({table,code}));
      if(!current()||!sameReferencePage(owner,table,read,context)||read.rows.length!==1||read.rows[0].code!==code)
        throw Error('The reference item is missing or inconsistent. Refresh and try again.');
      const [row]=displayReferenceRows(table,read.rows,read.referenceDisplay,read.referenceRevision);
      const addressable=(linked:string|undefined)=>linked!==undefined&&referenceSections().some(s=>s.value===linked);
      // The heading names the item; the address retains its exact identity.
      renderReferenceItem($('reference-item'),{list:heading.list,title:referenceLabel(row),facts:heading.facts},
        publicColumns([row]).filter(c=>c.key!=='code').map(c=>({label:itemFieldNames[c.key]??c.name,value:referenceValue(row,c.key,read),editField:c.key,...(row[c.key]!==null&&addressable(linkedTables[c.key])?{linkTo:{table:linkedTables[c.key],code:String(row[c.key])}}:{})})));
      shownVersion=read.referenceDisplay?.version??0;
    }
    if(!Number.isSafeInteger(shownVersion))throw Error('The reference item is missing or inconsistent. Refresh and try again.');
    await referenceEditor.show(table,code,context,shownVersion);
    if(table==='price_index_definitions')await showIndexPublications(code,current);
  }catch(error){clearReference();throw error;}
  $('reference-list').hidden=true;
  addressReference(address);
}
// A price index's page names the publications that publish it now, each opening on the Publications page. Publications that cannot
// be read say why in their place; the index's own page stays.
async function showIndexPublications(code:string,current:()=>boolean){
  let read:{publications:IndexPublication[]}|{unavailable:string};
  try{
    const catalog=await api<{publications:Parameters<typeof publicationsOfIndex>[0]}>(`price-publications?snapshotId=${encodeURIComponent(select('snapshot').value)}`);
    read={publications:publicationsOfIndex(catalog.publications,code)};
  }catch(error){read={unavailable:`Its publications could not be read. ${error instanceof Error?error.message:''}`.trim()};}
  if(current())renderIndexPublications($('reference-item'),read,id=>leaving(async()=>{
    if(contextDirty)await applyContext();
    priceSetup.select('publications');await setPage('configuration');await priceSetup.openPublication(id);
  },contextDirty?'discards':'page'));
}
// A reference address from the browser's location or a link on the page; one naming no category shows no rows.
async function openReferenceAddress(hash:string){
  await setPage('reference');
  const address=parseReferenceAddress(hash);
  if(address)return openReferenceItem(address);
  clearReference();referenceNavigation.clear();referenceConsole.show('reference');
  throw Error('This address names no available reference category. Choose one from Reference Data.');
}
type ReferenceSearch={query:string;hits:ReferenceHit[];truncated:boolean;context:Context|null;profile:string};
async function searchReference(text:string){
  if(contextDirty)throw Error('Apply the changed context first.');await loadWorkspace();
  // The backend trims the text too and echoes what it searched.
  const q=text.trim();
  const owner=data(),context=historicalContext()??null;
  const found=await api<ReferenceSearch>('reference/search?'+new URLSearchParams({q}));
  if(workspace!==owner||contextDirty||page!=='reference'||found.query!==q||!Array.isArray(found.hits)||typeof found.truncated!=='boolean'||found.profile!==owner.profile||JSON.stringify(found.context)!==JSON.stringify(context))
    throw Error('The reference search is missing or inconsistent. Refresh and try again.');
  referenceNavigation.showHits(found.hits,found.truncated);
}
// Each category is checked against the exact server-selected source, account and context.
function sameReferenceRead(owner:Workspace,table:string,read:{referenceRevision?:ReferenceRevision;definitionRevisionId?:string;profile:string;context:Context|null},context:Context|null){
  return sameReferenceSource(owner,table,read,context);
}
function sameReferencePage(owner:Workspace,table:string,read:ReferencePage,context:Context|null){
  return sameReferenceRead(owner,table,read,context)&&read.table===table
    &&read.referenceScope==='selected_table'&&read.pageSize===200&&Number.isSafeInteger(read.maximumOffset)&&typeof read.hasMore==='boolean'&&Array.isArray(read.rows)&&read.rows.length<=200&&!!read.references;
}
function renderReference(){
  if(contextDirty||!referencePage)return;
  const {table:selected,rows,offset,hasMore}=referencePage;
  if(data().unitCatalog)unitConverter.populate({...data(),references:data().unitCatalog!.references},selected==='units'||selected==='unit_conversions');else unitConverter.reset();
  const displayRows=displayReferenceRows(selected,rows,referencePage.referenceDisplay,referencePage.referenceRevision),columns=publicColumns(displayRows).filter(c=>c.key!=='code'||!displayRows.every(row=>'name' in row)),shown=referencePage;
  // A row opens its item's page; rows of a category without codes have none.
  const open=(keylessCategories as readonly string[]).includes(selected)?undefined:(index:number)=>void act(()=>openReferenceItem({table:selected,code:String(rows[index].code),...shown.search?{search:shown.search}:{}}));
  table('reference',columns.map(c=>c.name),displayRows.map(r=>columns.map(c=>c.key==='name'?referenceLabel(r):referenceValue(r,c.key,shown))),[],undefined,open);
  const filter=$('reference').querySelector<HTMLInputElement>('.table-search')!;filter.placeholder='Filter this page…';filter.setAttribute('aria-label','Filter this page');
  text('reference-page-status',rows.length?`Rows ${offset+1}–${offset+rows.length}${hasMore?canAdvanceReference()?' · more available':' · Refine your search to see more results.':''}`:'No rows on this page.');
}
async function loadReference(offset=0,search=''){
  clearReference();if(contextDirty)throw Error('Apply the changed context first.');await loadWorkspace();
  const owner=data(),selected=referenceCategory().value,context=historicalContext()??null;
  const query=new URLSearchParams({table:selected,offset:String(offset),search});
  const next=await api<ReferencePage>('reference/catalog?'+query);
  if(workspace!==owner||contextDirty||page!=='reference'||referenceTable!==selected||!sameReferencePage(owner,selected,next,context)||next.offset!==offset||next.search!==search||next.maximumOffset<offset)
    throw Error('The reference page is missing or inconsistent. Refresh and try again.');
  referencePage=next;try{renderReference();}catch(error){clearReference();throw error;}
  addressReference(listAddress(selected,search));
}
function marketSelection(){return JSON.stringify([administrationScope,currentProfile,select('snapshot').value,curve,contextDirty]);}
function validateWorkspace(next:Workspace,owner:MarketNavigation,started:number,scope:string){
  if(next.referenceScope!=='definition_closure'||next.observationScope!=='on_demand'||!Array.isArray(next.observations)||next.observations.length||!Array.isArray(next.curveNames))throw Error('The market catalog is missing or inconsistent. Refresh and try again.');
  const revision=next.definitions?.revisions?.[0];
  const source=curve?owner.curves.find(c=>c.code===curve)?.source:{definitionRevisionId:owner.definitionRevision.revisionId,referenceCatalogId:owner.referenceRevision.catalogId,referenceRevisionId:owner.referenceRevision.revisionId};
  const sameRevision=source&&revision&&val(revision,'catalog_id')===owner.definitionRevision.catalogId&&val(revision,'id')===source.definitionRevisionId&&val(revision,'reference_catalog_id')===source.referenceCatalogId&&val(revision,'reference_revision_id')===source.referenceRevisionId;
  const summarize=({id,name,at,businessDate,originCloseId}:FrameSummary)=>({id,name,at,businessDate,originCloseId:originCloseId??null});
  const summaries=next.frames?.map(summarize);
  if(navigation!==owner||started!==marketGeneration||scope!==marketSelection()||contextDirty||next.profile!==owner.profile||!sameRevision||
     JSON.stringify((next as Workspace & {context?:Context}).context??null)!==JSON.stringify(owner.context)||JSON.stringify(summaries)!==JSON.stringify(owner.frames.map(summarize))||
     JSON.stringify(next.initialFrameIds)!==JSON.stringify(owner.initialFrameIds)||next.futuresConvention!==owner.futuresConvention)
    throw Error('The account or market selection changed, or the market catalog is inconsistent. Reload before continuing.');
  return next;
}
async function loadWorkspace(signal?:AbortSignal){
  if(workspace)return;
  const owner=directory(),started=marketGeneration,scope=marketSelection();
  const next=await readWorkspaceCatalog(signal);signal?.throwIfAborted();workspace=validateWorkspace(next,owner,started,scope);
}
function readWorkspaceCatalog(signal?:AbortSignal){
  const parameters=new URLSearchParams({frameDetail:'summary'});if(curve)parameters.set('curve',curve);if(select('snapshot').value)parameters.set('snapshotId',select('snapshot').value);
  return api<Workspace>(`workspace/catalog?${parameters}`,undefined,signal);
}
// Only an explicitly saved, still-published default initializes a new view.
async function loadCloseSessions(read=api,selected?:string|null){
 const choice=await closeConventionDefaults.load(preferenceIdentity(),read);
 const published=new Map(choice.conventions.map(s=>[s.code,s.name]));closeSessionNames=published;
 const session=selected===undefined?choice.session:selected;
 closeSession=session!==null&&published.has(session)?session:null;
 const withdrawn=session!==null&&closeSession===null;
 choose('close-session',[{value:'',name:withdrawn?'Default unavailable · choose a convention':'Choose a convention…'},...[...published].map(([value,name])=>({value,name}))],closeSession??'');
 $('close-session-status').hidden=!withdrawn;
 $<HTMLDetailsElement>('as-of-context').open=false;
 renderWorkspaceMode();
}
async function loadProfileCloseConvention(){
 const available=can('ReadMarketData');$('profile-close-convention').hidden=!available;
 if(!available){choose('default-close-session',[{value:'',name:'No default chosen'}],'');return;}
 const choice=await closeConventionDefaults.load(preferenceIdentity());
 const options=[{value:'',name:'No default chosen'},...choice.conventions.map(c=>({value:c.code,name:c.name}))];
 if(choice.session!==null&&!choice.conventions.some(c=>c.code===choice.session))options.push({value:choice.session,name:'Saved convention unavailable · choose another'});
 choose('default-close-session',options,choice.session??'');
 select('default-close-session').options[0].disabled=choice.session!==null;
}
let navigationSnapshot='';
async function loadNavigation(snapshot='',read=api){
  forgetLastCloses();
  cancelCurveRead();pageRead?.controller.abort();pageRead=undefined;readClient.reset();
  riskJobs.contextChanged();
  if(!nativeCurveInspector.element.hidden){nativeCurveInspector.element.hidden=true;curveDefinitions.element.hidden=false;}
  const started=++marketGeneration,profile=currentProfile,scope=administrationScope;
  closeDetails.clear();
  workspace=undefined;navigation=undefined;clearReference();referenceNavigation.clear();setCurveNames([]);$('curves').replaceChildren();
  const next=validateMarketNavigation(await read<MarketNavigation>(`workspace/navigation${snapshot?`?snapshotId=${encodeURIComponent(snapshot)}`:''}`));
  if(started!==marketGeneration||currentProfile!==profile||administrationScope!==scope||next.profile!==profile||contextDirty)
    throw Error('The account or market selection changed. Reload before continuing.');
  navigation=next;navigationSnapshot=snapshot;setCurveNames(next.curveNames);updateCurveMarkets(next);if(next.live)connectLive(next.live);else stopLive();
}
function stopLive(){liveStream?.close();liveUpdates?.stop();liveStream=undefined;liveUpdates=undefined;liveId='';lastLiveUpdate=undefined;$('live-status').hidden=true;$('live-retry').hidden=true;}
function showLiveStatus(status:LiveStatus){
 if(status.updatedAt)liveSucceeded=status.updatedAt;
 const last=status.updatedAt??liveSucceeded;
 const badge=$('live-status');badge.hidden=false;badge.dataset.state=status.state;
 const stamp=last?` · last refreshed ${last.toLocaleTimeString(undefined,{timeZone:prefs.timeZone})}`:' · waiting for a successful refresh';
 badge.textContent=(status.state==='live'?'Live':status.state==='updating'?'Updating · previous values may be stale':'Stale · disconnected or refresh failed')+stamp;
 $('live-retry').hidden=status.state!=='stale';
}
async function refreshLiveScreen(update:LiveContextUpdate){
 if(liveId!==update.live.id)throw Error('The live selection changed.');
 await loadNavigation();
 if(liveId!==update.live.id||!navigation?.live||!navigation.context)throw Error('The live selection changed.');
 renderFrames(navigation.frames[0]?.id??'');dateEditor.showContext(navigation.context);
 jobs.contextChanged();
 // The open contract panel is read again with the page (D188): its history at the new generation, or closed when the new result has no such contract.
 if(page==='market'){if(curve){const open=contract;historyData=undefined;historySeries=[];await build();if(open&&contract===open)await history();}await loadBoard();}
 else if(page==='custom-curves')await customCurves.liveRefresh();
 else if(page==='futures')await futures.liveRefresh();
 else if(page==='dashboard')await dashboard.liveRefresh();
 else if(page==='reference')await loadReference();
 else if(page==='fx-markets')await fxWorkspace.load();
 text('environment-context-note','Live corrections · fixed effective and market dates. Every risk run and queued job retains its admitted context.');
}
function connectLive(selection:LiveSelection){
 if(liveId===selection.id&&liveStream)return;
 const previous=liveId===selection.id?liveSucceeded:undefined;
 stopLive();liveSucceeded=previous;liveId=selection.id;showLiveStatus({state:'updating'});
 let cooldown=250;
 liveUpdates=new LiveUpdates({busy:()=>busy||document.hidden,schedule:work=>{const timer=setTimeout(work,cooldown);return()=>clearTimeout(timer);},status:showLiveStatus,
  apply:async update=>{if(liveId!==update.live.id)throw Error('The live selection changed.');busy=true;const started=performance.now();try{syncControls();permissions=(await api<{permissions:string[]}>('access')).permissions;await refreshLiveScreen(update);}finally{cooldown=Math.max(250,Math.min(10000,(performance.now()-started)*2));busy=false;syncControls();}}});
 const stream=liveStream=viewEvents(apiRoot+'market/live/events?selection='+encodeURIComponent(selection.id));
 stream.addEventListener('context',event=>{
  if(liveStream!==stream)return;
  try{const update=liveContextUpdate(JSON.parse((event as MessageEvent<string>).data),selection.id);lastLiveUpdate=update;liveUpdates?.reconnected();liveUpdates?.offer({...update,generation:update.live.generation});}
  catch{liveUpdates?.disconnected();}
 });
 stream.onerror=()=>{if(liveStream===stream)liveUpdates?.disconnected();};
}
async function reload(selected:string){await loadNavigation();curveCloses=undefined;renderFrames(selected);if(curve)await loadWorkspace();renderContext();await loadBoard();void renderCurveCloses();}
async function runCurveQuery(action:'run'|'new'|'all'){
  if(busy||!navigation||page!=='market'||asyncIdentityLost||sessionEnded)return;
  const owner=navigation,search=curveSearch.value.trim(),market=action==='run'?draftMarket:null,type=action==='run'?draftType:'all';
  if(!await mayLeave('page')||owner!==navigation||page!=='market'||busy||asyncIdentityLost||sessionEnded)return;
  if(pageRead?.page==='market'){pageRead.controller.abort();pageRead=undefined;}
  cancelCurveRead();
  await act(async()=>{
    if(prefs.market!==market||prefs.marketType!==type){
      prefs.market=market;prefs.marketType=type;persist();
    }
    if(action!=='run')forgetCurveQuery();
    if(action!=='new')curveQuery=action==='all'?'':search;
    await selectCurve('');
  });
  if(action==='new')curveSearch.focus();
}
$('curve-query').onsubmit=event=>{event.preventDefault();void runCurveQuery('run');};
$('curve-query-all').onclick=()=>void runCurveQuery('all');
$('curve-query-new').onclick=()=>void runCurveQuery('new');
select('commodity').onchange=()=>{draftMarket=select('commodity').value||null;};
select('browse-by').onchange=()=>{
  prefs.browseBy=select('browse-by').value as Preferences['browseBy'];persist();
  renderBrowse();renderMarketBoard();
};
document.querySelectorAll<HTMLButtonElement>('#curve-query [data-type]').forEach(button=>{
  button.onclick=()=>showCurveType(button.dataset.type as Preferences['marketType']);
});
async function openProfile(){
  try{
    const current=(await api<{permissions:string[]}>('access')).permissions;
    if(JSON.stringify([...current].sort())!==JSON.stringify([...permissions].sort()))await loadIdentity();
  }catch(error){if((error as {code?:string}).code==='access_denied'){text('profile-access','Workspace access could not be verified.');await loadIdentity();}throw error;}
  await profileChoices();await loadProfileCloseConvention();await reportingDefaultFields.load(can('ReadMarketData'));
  choose('zone',zoneChoices(prefs.timeZone),prefs.timeZone);$<HTMLInputElement>('show-assistant').checked=!prefs.assistantHidden;$<HTMLInputElement>('assistant-search-history').checked=prefs.assistantSearchHistory;select('preferred-browse').value=prefs.browseBy;$<HTMLDialogElement>('profile-dialog').showModal();
}
compactNavigation.addEventListener('change',()=>{mobileMenuOpen=false;renderLayout();});
$('sidebar-toggle').onclick=()=>{
 if(busy)return;
 if(compactNavigation.matches)mobileMenuOpen=!mobileMenuOpen;
 else{prefs.sidebarCollapsed=!prefs.sidebarCollapsed;persist();}
 renderLayout();
};
// Close before the destination handles the click: it may disable its control or focus a leave question.
$('sidebar-menus').addEventListener('click',event=>{
 if(compactNavigation.matches&&mobileMenuOpen&&(event.target as Element).closest('button.nav-item:not(:disabled),button.nav-desk:not(:disabled)')){
  mobileMenuOpen=false;renderLayout();$('sidebar-toggle').focus({preventScroll:true});
 }
},true);
$('perspective-menus').addEventListener('click',event=>{
 if(compactNavigation.matches&&mobileMenuOpen&&(event.target as Element).closest('button.nav-item:not(:disabled)')){
  mobileMenuOpen=false;renderLayout();$('sidebar-toggle').focus({preventScroll:true});
 }
},true);
$('library-toggle').onclick=()=>{if(busy)return;prefs.libraryCollapsed=!prefs.libraryCollapsed;renderLayout();persist();};
for(const {id} of sidebarGroups)groupNode(id).ontoggle=()=>{if(!currentProfile||sidebarIsCollapsed())return;const closed=prefs.collapsedMenus.includes(id),open=groupNode(id).open;if(closed===!open)return;prefs.collapsedMenus=open?prefs.collapsedMenus.filter(k=>k!==id):[...prefs.collapsedMenus,id];persist();};
function profileError(message=''){text('profile-error',message);$('profile-error').hidden=!message;}
// The page behind an open modal is inert, so its actions report within the modal.
async function profileAction(control:HTMLElement,work:()=>Promise<void>){
  let failed=false;
  await act(async()=>{profileError();try{await work();}catch(error){if(!$<HTMLDialogElement>('profile-dialog').open)throw error;profileError(errorMessage(error));failed=true;}});
  if(failed&&$<HTMLDialogElement>('profile-dialog').open)control.focus();
}
$('profile-dialog').addEventListener('close',()=>profileError());
$('profile-open').onclick=()=>void act(openProfile);for(const id of ['profile-close','profile-cancel'])$(id).onclick=()=>$<HTMLDialogElement>('profile-dialog').close();
$('show-inactive-contracts').onchange=()=>void act(async()=>{
 prefs.contractDisplay=readContractDisplay({version:'curve_display_v1',contracts:$<HTMLInputElement>('show-inactive-contracts').checked?'captured_contracts_with_status_v1':'eligible_contracts_v1'});
 if(!await persist(true))throw Error('The contract view preference was not confirmed. Retry or reload your profile.');
 await build();
});
$('preferences-form').onsubmit=event=>{event.preventDefault();void (async()=>{if(busy)return;if((['lifecycle','physical-operations'].includes(page)||page==='market'&&pointTraderMark.unsaved())&&!await mayLeaveForDialog('The preferences were not changed'))return;await profileAction($('profile-save'),async()=>{const zone=select('zone').value;if(!validTimeZone(zone))throw Error('Choose a valid time zone.');reportingDefaultFields.check();const selected=select('snapshot').value,zoneChanged=zone!==prefs.timeZone;prefs.timeZone=zone;if(zoneChanged){scheduleWorkspace?.calendar.reset();dateEditor.invalidatePreview();workspaceCloses=undefined;closeCheckDue=true;}await prepareAmountDisplay({points:result?.points,historyData},request=>transport<string[]>('amounts/display',request),decimalTick());prefs.browseBy=select('preferred-browse').value as Preferences['browseBy'];prefs.assistantHidden=!$<HTMLInputElement>('show-assistant').checked;prefs.assistantSearchHistory=$<HTMLInputElement>('assistant-search-history').checked;if(!await persist(true))throw Error('Your preferences were not confirmed. Retry Save or reload your profile.');if(can('ReadMarketData'))try{await closeConventionDefaults.save(select('default-close-session').value||null);}catch(error){throw Error('Display preferences were saved, but the default close convention was not confirmed. Retry Save preferences. '+errorMessage(error));}let reportingDefaultChanged=false,reportingDefaultFailure:Error|undefined;try{reportingDefaultChanged=await reportingDefaultFields.save();}catch(error){reportingDefaultFailure=Error('Display preferences were saved. '+errorMessage(error));}assistant.sync();if(navigation){renderFrames(selected);renderContext();renderPrices();renderReference();schedules.refresh();dateEditor.refresh();curveDefinitions.refresh();volSurfaceDefinitions.refresh();pointTraderMark.refresh();}renderTimeZones();appModules.refreshDisplay(!!navigation);customCurves.refresh();riskJobs.refresh();jobs.refresh();endOfDay.refresh();if(page==='lifecycle')await lifecycle.refresh();if(page==='physical-operations')await physicalOperations.refresh();if(page==='vol-surfaces')volSurfaces.refreshDisplay();if(page==='options')await optionChains.refresh();settlementStatements.refresh();facilities.refresh();administration.refresh();aiSettings.refresh();parties.refresh();intervalSeries.refresh();intervalCurves.refresh();crude.sync();lng.sync();exchangeIntake.refresh();fxWorkspace.refresh();marginWorkbench.refresh();futures.refreshDisplay();refreshUserTimes(document,prefs.timeZone);documentRegister.refresh();tradeChanges.refresh();
// The saved display preferences are on screen before a default that was not saved is reported, and the profile stays open for it.
if(reportingDefaultFailure)throw reportingDefaultFailure;
$<HTMLDialogElement>('profile-dialog').close();
// The pages that start on the default read it again where one is on screen; the others read it when they are opened.
if(reportingDefaultChanged){headerReporting.defaultChanged();if(page==='fx-markets')await fxWorkspace.load();else if(reportsInCurrency(page)){await loadHeaderReporting();reportingChanged();}}});})();};
function setHostMode(mode:string){
  if(mode!=='hosted-pilot'&&mode!=='local-synthetic-preview')throw Error('The workspace mode could not be verified. Please refresh.');
  hostedPilot=mode==='hosted-pilot';
  text('workspace-host-mode',hostedPilot?'Private pilot':'Synthetic preview');
  text('workspace-mode-description',hostedPilot?'Private trading workspace.':'Sample markets on a disposable local database.');
  text('workspace-footer',hostedPilot?'Private workspace. Generated marks and sample trades are labeled.':'Synthetic sample data. Every change stays in this disposable local preview.');
}
const bootstrapPath='bootstrap?includeFrames=false';
const startupBootstrapPath=bootstrapPath+'&includeAccess=true';
function renderProfileIdentity(){const name=[...select('profile').options].find(option=>option.value===currentProfile)?.textContent??'Current user';text('profile-label',name);text('profile-avatar',name.slice(0,1));text('profile-title',name);text('profile-access','Current permissions: '+(permissions.length?permissions.map(p=>friendly(p.replace(/([a-z])([A-Z])/g,'$1 $2'))).join(', '):'No workspace access'));$('profile-open').setAttribute('aria-label','Profile · '+name);}
async function profileChoices(initial?:ProfileChoices){const boot=initial??await api<ProfileChoices>(bootstrapPath);deadlines.read(boot.requestDeadlines);setHostMode(boot.mode);$('preview-access').hidden=hostedPilot;$('sign-out').hidden=!hostedPilot;choose('profile',[...boot.profiles,...boot.customProfiles.filter(p=>!boot.profiles.some(base=>base.id===p.id))].map(p=>({value:p.id,name:p.name})),currentProfile);renderProfileIdentity();}
$('sign-out').onclick=()=>void (async()=>{if(!await mayLeaveForDialog('You were not signed out'))return;await act(async()=>{futures.ended('signed_out');try{await api('logout',{});}catch(error){await blotterBack();throw error;}location.assign('/auth');});})();
// A sign-out or account change that failed after it ended the popped-out Blotter shows the Blotter here again, read afresh, rather than an empty page.
async function blotterBack(){if(page==='futures'&&select('snapshot').value){futures.reset('read');await futures.browse();}}
async function loadIdentity(initialAccess?:unknown,startup?:StartupScreenController){
  viewHistory.length=0;inspectedContexts.clear();
  schedulingRoadmap.show(null);perspectives.reset();lastListedBlotterViews='';
  cancelCurveRead();pageRead?.controller.abort();pageRead=undefined;readClient.reset();
  closeConventionDefaults.invalidate();
  closeDetails.clear();
  gasLocations.reset();$('gas-locations-page').hidden=true;
  parkLoan.reset();$('park-loan-page').hidden=true;
  transportTicket.reset();$('transport-page').hidden=true;
  pointTraderMark.reset();curveMarks.reset();$('curve-marks-page').hidden=true;
  appModules.resetAll(id=>{$(id).hidden=true;});
  endOfDay.reset();$('end-of-day-page').hidden=true;settlementStatements.reset();$('settlement-statements-page').hidden=true;settlementDocuments.reset();$('settlement-documents-page').hidden=true;documentRegister.reset();$('document-register-page').hidden=true;tradeChanges.reset();$('trade-changes-page').hidden=true;exchangeIntake.reset();$('exchange-intake-page').hidden=true;fxWorkspace.reset();$('fx-markets-page').hidden=true;marginWorkbench.reset();$('margin-page').hidden=true;lifecycle.reset();$('lifecycle-page').hidden=true;physicalOperations.reset();$('physical-operations-page').hidden=true;deliverySetup.reset();referenceConsole.reset();curveWorkspace.reset();customCurves.reset();$('custom-curves-page').hidden=true;volSurfaces.reset(true);$('vol-surfaces-page').hidden=true;optionChains.reset();$('options-page').hidden=true;riskJobs.reset();riskViewsNav.reset();$('risk-page').hidden=true;facilities.reset();facilityViewsNav.reset();$('facilities-page').hidden=true;jobs.reset();$('jobs-page').hidden=true;dashboard.reset();$('dashboard-page').hidden=true;

  intervalSeries.reset();intervalCurves.reset();gas.reset();crude.reset();lng.reset();$('lng-page').hidden=true;gasSetup.reset();crudeSetup.reset();$('crude-setup-page').hidden=true;$('gas-setup-page').hidden=true;$('gas-page').hidden=true;$('crude-page').hidden=true;referenceEditor.reset();$('interval-series-page').hidden=true;$('interval-curves-page').hidden=true;parties.reset();unitConverter.reset();futures.reset(null);blotterViews={listed:[],shown:null};renderBlotterViews();schedules.reset();dateEditor.reset();priceSetup.reset();curveDefinitions.reset();$('curve-definitions-page').hidden=true;volSurfaceDefinitions.reset();$('vol-surface-definitions-page').hidden=true;scheduleWorkspace?.reset();administration.reset();aiSettings.reset();agentGrants.reset();contextDirty=false;$('parties-page').hidden=true;$('futures-page').hidden=true;$('blotter-away').hidden=true;$('no-access-page').hidden=true;
  forgetCurveQuery();select('commodity').replaceChildren();
  $('context-toolbar').hidden=true;curve='';clearPrices();clearReference();referenceTable='';referenceReturn=undefined;referenceNavigation.clear();marketGeneration++;workspace=undefined;consoleTables=undefined;navigation=undefined;setCurveNames([]);permissions=[];choose('snapshot',[{value:'',name:'Choose a date…'}],'');marketCalendar.reset();pendingWorkingTarget=undefined;workspaceCloses=undefined;closeBasis=undefined;select('snapshot').closest<HTMLElement>('.date-control')!.hidden=true;$('curves').replaceChildren();$('market-page').hidden=true;$('reference-page').hidden=true;$('schedules-page').hidden=true;$('price-setup-page').hidden=true;$('admin-page').hidden=true;$('ai-page').hidden=true;accessPolicy.reset();tradeChangePolicy.reset();assistantPolicy.reset();issueReportPolicy.reset();issueReports.reset();$('date-context').hidden=true;
  // The last account's conversation goes before anything of this one is read; what this account kept is read below.
  assistant.reset();ask.reset();
  // Reporting choices and the tables read for them belong to the identity and permissions read before.
  headerReporting.forget();reportingDefaultFields.forget();
  if(initialAccess===undefined)permissions=(await api<{permissions:string[]}>('access')).permissions;
  else{
    const access=initialAccess as StartupAccess|null;
    if(!access||access.profile!==currentProfile||!Array.isArray(access.permissions)||!access.permissions.every(p=>typeof p==='string'))throw Error('The workspace access metadata is missing or inconsistent. Refresh and try again.');
    permissions=[...access.permissions];
  }
  if(startup?.active()){
    const modeLabel=hostedPilot?'Private pilot':'Synthetic preview';
    const permLabel=permissions.length===0?'No workspace permissions':`${permissions.length} ${permissions.length===1?'permission':'permissions'}`;
    startup.finishStep('session',`${modeLabel} · ${permLabel}`);
    startup.configureMarket(can('ReadMarketData'));
    startup.startStep('preferences','Loading display preferences and perspectives…');
  }
  // These reads need nothing from each other, so they start together; each is applied in its turn below.
  const openingRead=startReads(api,['settings/preferences',...(permissions.length>0?['perspectives/catalog']:[]),
    ...(can('ReadMarketData')?['workspace/navigation','close-sessions/catalog','close-sessions/choice']:[])]);
  await loadProfile(openingRead);draftMarket=prefs.market;showCurveType(prefs.marketType);renderTimeZones();assistant.reset();ask.reset();
  // Navigation follows current permissions; the backend still authorizes every operation.
  const read=can('ReadMarketData'),author=read&&(can('WriteMarketDefinitions')||can('SealMarketDefinitions'));
  for(const group of sidebarGroups){
    for(const page of group.pages)$('nav-'+page).hidden=!pageAvailable(page,permissions);
    groupNode(group.id).hidden=!group.pages.some(page=>pageAvailable(page,permissions));
  }
  // Scheduling then lists the entries of one desk.
  desks.start();
  if(permissions.length>0)await perspectives.load(openingRead);
  if(startup?.active())startup.finishStep('preferences',prefs.timeZone);
  $('schedule-inspector').hidden=true;
  const remembered=restoredPage(()=>sessionStorage,administrationScope+':'+exampleId+':'+currentProfile,permissions);
  const perspectiveLanding=!openedLink&&!remembered?perspectives.landing():null;
  const landingPage=perspectiveLanding?.kind==='page'&&pageAvailable(perspectiveLanding.target,permissions)?perspectiveLanding.target:perspectiveLanding?.kind==='blotter_view'&&pageAvailable('futures',permissions)?'futures':null;
  const first=openedLink&&pageAvailable(openedLink.page,permissions)?openedLink.page:remembered??landingPage??firstPage(permissions);
  // The newest close is chosen between the directory and the first page, which then reads it. A historical view the session
  // kept is not working data, so it chooses nothing.
  let opening:CloseChoice={kind:'none'};
  if(read){
    if(startup?.active())startup.startStep('market','Loading market directory and close conventions…');
    await loadNavigation('',openingRead);await loadCloseSessions(openingRead);curveCloses=undefined;renderFrames('');renderContext();
    if(startup?.active()){
      const currentNav=directory();
      const curveCount=currentNav.curves.length,convCount=closeSessionNames.size;
      const marketDetail=`${curveCount} ${curveCount===1?'curve':'curves'}`+(convCount>0?` · ${convCount} ${convCount===1?'close convention':'close conventions'}`:'');
      startup.finishStep('market',marketDetail);
      startup.startStep('context',historicalContext()?'Restoring historical view context…':'Selecting latest market close and knowledge cutoff…');
    }
    if(!historicalContext()){opening=openedLink?await selectLinkedClose(openedLink.close):await selectWorkspaceClose();await initializeContext();}else if(openedLink){$('close-window-note').hidden=false;text('close-window-note','This window’s close was not opened: this session is in a historical view. Return to working data, then choose it in As of.');}
    if(startup?.active()){
      const retained=historicalContext(),shown=directory().frames.find(f=>f.id===select('snapshot').value);
      const contextDetail=retained?`Historical view · ${displayDate(retained.effectiveOn)}`:shown?[shown.businessDate?displayDate(shown.businessDate):'',shown.name?displayName(shown.name):''].filter(Boolean).join(' · ')||'Selected market close':opening.kind==='choose'?'Multiple closes available':'Current working context';
      startup.finishStep('context',contextDetail);
    }
  }else renderLayout();
  // A reference address in the location opens that page in place of the first; failing to open it keeps the rest of the opening.
  const address=location.hash.startsWith('#reference')&&pageAvailable('reference',permissions)?location.hash:undefined;
  const riskLink=riskAddress(location.hash)&&pageAvailable('risk',permissions);
  const linked=!!openedLink||address!==undefined||!!riskLink;
  const landingLabel=riskLink?'Risk':address!==undefined?'Reference data':first!==null?startupPageName(first):'Workspace access';
  if(startup?.active())startup.startStep('workspace',`Opening ${landingLabel}…`,{detail:landingLabel});
  let unopened:unknown;
  if(first!==null){
    if(riskLink){await showPage('risk').catch(error=>{unopened=error;});}
    else if(address===undefined){
      const landingDesk=perspectiveLanding&&perspectives.active()?.schedulingDesk;
      if(first==='new-trade'){
        await setPage('futures');
        if(futures.poppedOut())futures.front();
        else if(select('snapshot').value)await futures.enterEntry();
        else futures.showEntry();
      }else if(isRiskView(first)){
        riskViewsNav.want(first);await showPage('risk');
      }else if(isFacilityView(first)){
        if(landingDesk)desks.want(landingDesk);
        facilityViewsNav.want(first);await showPage('facilities');
      }else if(perspectiveLanding?.kind==='blotter_view'&&first==='futures'){
        await setPage('futures');
      }else{
        if(landingDesk&&first==='physical-operations'&&landingDesk!=='power')desks.want(landingDesk);
        await showPage(first);
      }
      if(openedLink?.page==='market'&&first==='market')await selectCurve(openedLink.curve).catch(error=>{unopened=error;});else if(openedLink?.page==='vol-surfaces'&&first==='vol-surfaces')await volSurfaces.open(openedLink.product,openedLink.definitionRevisionId).catch(error=>{unopened=error;});
    }else await openReferenceAddress(address).catch(error=>{unopened=error;});
    if(startup?.active()&&(!$('nav-futures').hidden||pageAvailable('futures',permissions)))startup.updateStatus(`Loading ${landingLabel} and saved views…`,{subProgress:0.65});
    if(!$('nav-futures').hidden||pageAvailable('futures',permissions))await futures.views();
    if(!riskLink&&address===undefined&&perspectiveLanding?.kind==='blotter_view'&&first==='futures'){
      if(futures.poppedOut())futures.front();
      else{
        if(blotterViews.listed.includes(perspectiveLanding.name))await futures.openView(perspectiveLanding.name);
        if(select('snapshot').value)await futures.open();
      }
    }
    if(startup?.active()&&hasPendingPageRead())startup.updateStatus(`Loading ${landingLabel} data…`,{subProgress:0.8});
    closeCheckDue=false; // the read that chose the close is this page's check for a newer one
    if(opening.kind==='choose')askWorkspaceClose(opening.date);
    openedLink=null;
    await ask.open(linked);
  }
  else{$('no-access-page').hidden=false;text('page-title','Workspace access');text('status','This account has no current workspace permissions.');}
  if(unopened!==undefined)throw unopened;
}
select('close-session').onchange=()=>{
 const chosen=select('close-session').value;select('close-session').value=closeSession??'';
 if(!chosen||chosen===closeSession)return;
 leaving(async()=>{
  pendingWorkingTarget=undefined;closeSession=chosen;select('close-session').value=chosen;$('close-session-status').hidden=true;renderWorkspaceMode();
  clearPrices();renderFrames('');
  void loadLastCloses();renderBrowse();renderMarketBoard();await openNewestClose();
 },'closes');
};
$('open').onclick=()=>void (async()=>{if(!await mayLeaveForDialog('The user was not switched'))return;await profileAction($('open'),async()=>{text('environment-context-note','Current workspace · exact selected inputs');const next=select('profile').value;futures.ended('account_changed');savedPreferences.invalidate();headerReporting.forget();reportingDefaultFields.forget();try{await api('profile',{profile:next});}catch(error){await blotterBack();throw error;}currentProfile=next;try{await loadIdentity();}finally{renderProfileIdentity();}await profileChoices();$<HTMLDialogElement>('profile-dialog').close();});})();
// A newly selected As of close replaces what the previous one showed, and the badge takes its basis afresh.
function closeChanged(){
  pendingWorkingTarget=undefined;
  appModules.closeChanged();settlementStatements.reset();settlementDocuments.reset();exchangeIntake.reset();fxWorkspace.reset();marginWorkbench.reset();
  cancelCurveRead();pageRead?.controller.abort();pageRead=undefined;
  void renderCurveCloses();
  if(select('snapshot').value!==linkedFrameId)$('close-window-note').hidden=true;
  shownClose=select('snapshot').value;closeBasis=undefined;renderAsOfClose();
  marketCalendar.selectedChanged();dateEditor.contextChanged();priceSetup.reset();curveDefinitions.contextChanged();volSurfaceDefinitions.contextChanged();customCurves.snapshotChanged();riskJobs.contextChanged();gas.reset();crude.reset();parties.reset();futures.reset('inputs');clearPrices();
  // The board and the library show nothing of the previous close while the new one is read.
  if(navigation)renderBrowse();renderMarketBoard();
}
async function loadSelectedClose(){
  const selected=select('snapshot').value;
  if(selected&&navigationSnapshot!==selected){await loadNavigation(selected);renderFrames(selected);}
  if(page==='curve-marks'){curveMarks.load();return;}
  if(page==='schedules'){await dateEditor.load();return;}
  if(page==='curve-definitions'){if(!curveDefinitions.read())await curveDefinitions.load();return;}
  if(page==='vol-surface-definitions'){if(!volSurfaceDefinitions.read())await volSurfaceDefinitions.load();return;}
  if(page==='configuration'){await priceSetup.load();return;}
  if(page==='lifecycle'){await lifecycle.load();return;}
  if(page==='physical-operations'){await physicalOperations.load();return;}
 if(page==='gas-setup'){await gasSetup.load();return;}
  if(page==='crude-setup'){await crudeSetup.load();return;}
  if(await appModules.loadSelectedClose(page,false))return;
  if(!select('snapshot').value)return;
  if(await appModules.loadSelectedClose(page,true))return;
  if(page==='exchange-intake')await exchangeIntake.load();else if(page==='fx-markets')await fxWorkspace.load();else if(page==='margin')await marginWorkbench.load();else if(page==='facilities')await facilities.load();else if(page==='risk'){await loadHeaderReporting();await riskJobs.load();}else if(page==='crude')await crude.load();else if(page==='parties')await parties.load();else if(page==='futures')await futures.browse();else if(page==='custom-curves')await customCurves.load();else if(page==='interval-curves')await intervalCurves.load();else if(page==='market'){if(curve)await build();await loadBoard();}else if(page==='dashboard')await dashboard.load();else if(page==='vol-surfaces')await volSurfaces.refresh();else if(page==='options')await optionChains.refresh();
}
// A close the person chooses waits for them to agree to what choosing it gives up. The hidden select that every read and command takes its close from
// stays on the close the page shows until they do, so that nothing made while the question is open uses a close they have not confirmed, and keeping
// the amendment has nothing to put back. The calendar chooses through here, and so does anything that stands in for it with a change event.
function chooseClose(id:string,target?:CloseTarget){
  select('snapshot').value=shownClose;
  leaving(async()=>{
   if(target?.page==='vol-surfaces')volSurfaces.selectProduct(target.product,target.definitionRevisionId);
   select('snapshot').value=id;closeChanged();if(!historicalContext())await initializeContext();await loadSelectedClose();
  },'closes');
}
$('snapshot').onchange=()=>chooseClose(select('snapshot').value);
async function applyPointInputs(next:FrameSummary,current:()=>boolean){
 if(!current()||!await mayLeave('closes')||!current())return;
 await loadNavigation(next.id);if(!current())return;
 renderFrames(next.id);closeChanged();await initializeContext();await loadSelectedClose();
}
$('example').onclick=()=>leaving(async()=>{curve='';clearPrices();await currentInputs();const example=directory().example;if(!example)throw Error('No sample is configured.');const f=directory().frames.find(f=>directory().initialFrameIds.includes(f.id)&&new Date(f.at).getTime()===new Date(example.at).getTime());if(!f)throw Error('These sample prices are unavailable.');prefs.tab='prices';persist();curve=example.curve;clearPrices();renderFrames(f.id);await initializeContext();if(isCurvePage(page)||['custom-curves','curve-definitions','vol-surface-definitions','configuration'].includes(page))await loadSelectedClose();else await build();});
document.querySelectorAll<HTMLButtonElement>('.tab').forEach(b=>b.onclick=()=>{if(busy)return;prefs.tab=b.dataset.view as Preferences['tab'];persist();try{showView(prefs.tab);}catch(error){showFailure(error);}assistant.sync();});
let scheduleWorkspace:ReturnType<typeof setupScheduleWorkspace>|undefined;
const schedules=setupShortcutEditor(act,{time:api,load:()=>api('schedules'),preview:draft=>api('schedules/preview',draft),keep:draft=>api('schedules/keep',draft),resolve:body=>api('schedules/resolve',body)},()=>busy,()=>prefs.timeZone);
function dirtyContext(){forgetLastCloses();appModules.dirtyContext();settlementStatements.reset();settlementDocuments.reset();exchangeIntake.reset();fxWorkspace.reset();marginWorkbench.reset();cancelCurveRead();pageRead?.controller.abort();pageRead=undefined;priceSetup.reset();lifecycle.reset();physicalOperations.reset();facilities.reset();curveDefinitions.contextChanged();volSurfaceDefinitions.contextChanged();riskJobs.contextChanged();volSurfaces.reset();optionChains.reset();scheduleWorkspace?.calendar.reset();dateEditor.contextChanged();gasSetup.reset();crudeSetup.reset();stopLive();marketGeneration++;jobs.contextChanged();customCurves.contextChanged();intervalSeries.reset();intervalCurves.reset();gas.reset();crude.reset();parties.reset();clearReference();referenceNavigation.clear();futures.reset('inputs');contextDirty=true;facilities.sync();curveMarks.sync();clearPrices();if(page==='dashboard')dashboard.closeChanged();if(navigation)renderBrowse();renderMarketBoard();text('environment-context-note','Context changed · choose Apply to use it.');renderWorkspaceMode();}
const parties=setupPartyEditors({api,act,busy:()=>busy,zone:()=>prefs.timeZone,profile:()=>administrationScope+':'+currentProfile,source:()=>{if(contextDirty)throw Error('Apply the changed context first.');return frame().id;}});

const lifecycle=setupLifecycle($('lifecycle-page'),{api,act,busy:()=>busy,zone:()=>prefs.timeZone,
 identity:()=>administrationScope+':'+exampleId+':'+currentProfile,permission:can,historical:()=>!!historicalContext(),changed:()=>{syncUnloadQuestion();assistant.sync();},committed:()=>{futures.financialCommitted();riskJobs.financialChanged();},
 context:()=>{if(contextDirty)throw Error('Apply the changed header context first.');const retained=historicalContext();return {snapshotId:frame().id,convention:'trading_workspace_v1',knowledgeMode:retained?'retained':'current',...(retained?retainedKnowledge(retained):{})};}});
// Whether a physical request still unconfirmed on another desk holds Trade deliveries: its status and retry controls belong with
// that desk's trades.
function deliveriesHeld(desk:string){
  const held=physicalOperations.pendingDesk();return held!==null&&held!==desk;
}
function explainDeliveriesHeld(){
  notice('Check or retry the retained physical request before opening another desk’s deliveries.');
}
// An exact delivery opened from another page, on its trade's desk. A held desk is explained here, before this page is left.
async function openNativeDelivery(target:Parameters<typeof physicalOperations.open>[0]){
  if(busy)return;
  const desk=({physical_gas:'gas',physical_crude:'crude',physical_lng:'lng'} as const)[target.instrumentType];
  if(deliveriesHeld(desk)){explainDeliveriesHeld();return;}
  if(!await mayLeave('page'))return;
  await act(async()=>{
    if(contextDirty||!select('snapshot').value)throw Error('Apply an explicit financial close before opening native delivery operations.');
    desks.want(desk);await setPage('physical-operations');await physicalOperations.open(target);
  });
}
const physicalOperations=setupPhysicalOperations($('physical-operations-page'),{api,act,busy:()=>busy,zone:()=>prefs.timeZone,
 identity:()=>administrationScope+':'+exampleId+':'+currentProfile,permission:can,changed:()=>{syncUnloadQuestion();assistant.sync();},
 desk:()=>{const desk=desks.current();if(desk!=='gas'&&desk!=='crude'&&desk!=='lng')throw Error('Choose a desk that lists trade deliveries.');return desk;},
 context:()=>{if(contextDirty)throw Error('Apply the changed header context before reading physical operations.');const retained=historicalContext();return {snapshotId:frame().id,convention:'trading_workspace_v1',knowledgeMode:retained?'retained':'current',...(retained?retainedKnowledge(retained):{})};}});
const facilities=setupFacilities({api,act,busy:()=>busy,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+exampleId+':'+currentProfile,permission:can,
 nominationContext:()=>!contextDirty&&!historicalContext()&&select('snapshot').value?{snapshotId:select('snapshot').value,convention:'physical_gas_fixed_quantity_v4',knowledgeMode:'current',contextId:null}:null,
 closeContext:()=>{if(contextDirty||!select('snapshot').value)return null;const retained=historicalContext();return{snapshotId:select('snapshot').value,knowledgeMode:retained?'retained':'current',...(retained?{contextId:retained.contextId}:{})};},
 nativeDeliveryReason:()=>contextDirty?'Apply the changed context before opening native delivery operations.':!select('snapshot').value?'Choose a financial close in the Blotter before opening native delivery operations.':null,
 openNativeDelivery,
 context:()=>{if(contextDirty)throw Error('Apply the changed context before reading facilities.');return {effectiveOn:$<HTMLInputElement>('date-context-on').value,knowledgeMode:historicalContext()?'retained':'current',retained:historicalContext()??null,convention:'facility_business_date_end_utc_v1'};},
 changed:()=>{syncUnloadQuestion();assistant.sync();},tradeInspection:()=>select('snapshot').value?null:'Choose a market close in the Blotter before opening trades. Facility quantities do not select a price close.',openTrade:async(id,revision)=>{if(!await mayLeave())return;await act(async()=>{await setPage('futures');await futures.load();await futures.openTrade(id,'physical_gas',revision);});}});
const pointTraderMark=setupPointTraderMark($('point-trader-mark'),{api,act,busy:()=>busy,zone:()=>prefs.timeZone,
 identity:()=>administrationScope+':'+exampleId+':'+currentProfile,permission:can,historical:()=>contextDirty||!!historicalContext()||!!navigation?.live,
 selection:pointValueSelection,changed:()=>{if(initialWorkspaceReady){syncUnloadQuestion();assistant.sync();}},applyFrame:applyPointInputs});
const curveMarks=setupCurveMarks($('curve-marks-page'),{api,zone:()=>prefs.timeZone,actor:preferenceIdentity,permission:can,busy:()=>busy,active:()=>page==='curve-marks',
 catalogId:()=>navigation?.definitionRevision.catalogId,
 clock:()=>{
  const selected=select('snapshot').value,retained=historicalContext();
  return {stamp:JSON.stringify([selected,retained,contextDirty,navigation?.live?.id,closeSession]),
   unavailable:contextDirty||!!navigation?.live,frame:navigation?.frames.find(entry=>entry.id===selected),retained};
 },
 sources:()=>{
  if(!navigation)return [];
  const primary={definitionRevisionId:navigation.definitionRevision.revisionId,referenceCatalogId:navigation.referenceRevision.catalogId,
   referenceRevisionId:navigation.referenceRevision.revisionId};
  const sources=[{source:primary,label:'Current catalogue selection'}];
  for(const curve of navigation.curves){
   if(!sources.some(option=>curveMarkSourceId(option.source)===curveMarkSourceId(curve.source)))
    sources.push({source:curve.source,label:`Source for ${referenceName(curve.name,curve.code)}`});
  }
  return sources;
 },changed:()=>{if(initialWorkspaceReady)syncUnloadQuestion();}});
// Users & access and the agent editor open each other: an agent's account opens its agent, and a permission a tool needs opens the
// roles that grant it. Each link is offered only to a person who may open the other page, and leaves this one as the sidebar does.
const administration=setupAdministration(act,api,()=>busy,()=>prefs.timeZone,()=>administrationScope+':'+currentProfile,profileChoices,
  {available:()=>aiTabs(permissions).includes('agents'),
   open:name=>void leaving(async()=>{aiSettings.startOnAgents();await showPage('ai');aiSettings.openAgent(name);},'page')});
// A person's own agent grants, in the profile dialog (docs/ai-assistant.md §7.1).
const agentGrants=setupAgentGrants({api,act,busy:()=>busy,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile});
$('profile-dialog').addEventListener('close',agentGrants.hide);
// Administration › AI, each tab offered by its own permission (docs/ai-assistant.md §9).
const accessPolicy=setupOperatingPolicy($('access-policy-page'),'access',{api,act,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,can:()=>can('ManageAccess'),busy:()=>busy});
const tradeChangePolicy=setupOperatingPolicy($('trade-change-policy-page'),'trade_changes',{api,act,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,can:()=>can('ManageAccess'),busy:()=>busy});
const assistantPolicy=setupOperatingPolicy($('assistant-policy-page'),'assistant',{api,act,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,can:()=>can('ManageAgents'),busy:()=>busy});
const issueReportPolicy=setupIssueReportPolicy($('issue-report-policy-page'),{api,act,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,can:()=>can('ManageIssueReporting'),busy:()=>busy});
// Report an issue is reachable from every page, so it is a dialog and not a page of its own.
// Local database reporting works without an installation tracker connection.
const issueReports=setupIssueReports($('issue-report-dialog') as HTMLDialogElement,$('issue-report-open') as HTMLButtonElement,{api,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,can:()=>can('SubmitIssueReports')});
const aiSettings=setupAiSettings({api,act,busy:()=>busy,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,tabs:()=>aiTabs(permissions),onAgentsChanged:()=>assistant.refreshAgents(),onAskChanged:()=>ask.refresh(),
  permissionRoles:{available:()=>accountsDirectoryAvailable(permissions),
   open:permission=>void leaving(async()=>{await showPage('admin');administration.showPermission(permission);},'page')}});
// Curve definitions preview at the header's selected close.
const curveDefinitions=setupCurveDefinitionEditor(api,act,()=>{if(contextDirty)throw Error('Apply the changed market context first.');return select('snapshot').value;},
  ()=>prefs.timeZone,()=>busy,()=>contextDirty?'Apply the changed market context first.':historicalContext()?'Historical view is read-only. Return to current knowledge to edit.':null);
const volSurfaceDefinitions=setupVolSurfaceDefinitionEditor({api,run:act,snapshotId:()=>{if(contextDirty)throw Error('Apply the changed market context first.');return select('snapshot').value;},
  zone:()=>prefs.timeZone,isBusy:()=>busy,authoringUnavailable:()=>contextDirty?'Apply the changed market context first.':historicalContext()?'Historical view is read-only. Return to current knowledge to edit.':null});
$('vol-surface-definitions-page').append(volSurfaceDefinitions.element);
const nativeCurveInspector=setupNativeCurveInspector(()=>navigate('market')(),code=>leaving(async()=>{await setPage('custom-curves');await customCurves.load();await customCurves.openSource(code,directory().definitionRevision.revisionId);}),()=>busy,value=>instant(value));
$('curve-definition').append(curveDefinitions.element,nativeCurveInspector.element);nativeCurveInspector.element.hidden=true;
function openCurveConfiguration(configuration:CurveConfiguration){return act(async()=>{
  if(contextDirty)throw Error('Apply the changed market context first.');
  await setPage('curve-definitions');curveDefinitions.element.hidden=configuration.kind==='native';nativeCurveInspector.element.hidden=configuration.kind!=='native';
  if(configuration.kind==='definition')await curveDefinitions.openDefinition(configuration.id!,configuration.version!,configuration.reason);
  else{await loadWorkspace();nativeCurveInspector.show(data(),configuration,curveName(configuration.curve),can('WriteMarketDefinitions')&&!historicalContext());}
});}
$('curve-definition-link').onclick=()=>{const configuration=directory().curveConfigurations.find(c=>c.curve===curve);if(configuration)void openCurveConfiguration(configuration);};
let knowledgeEdited=false;
const keepCurrentBusinessDate=()=>page==='facilities'&&!historicalContext()&&!knowledgeEdited&&!$<HTMLDetailsElement>('as-of-context').open;
const dateEditor=setupDateEditor(act,api,()=>busy,()=>prefs.timeZone,dirtyContext,()=>administrationScope+':'+currentProfile,{holds:holdsEdits,mayChange:async()=>!busy&&await mayLeave()},work=>act(work,{keepNotice:true}),(title,events,owner)=>{if(events.length)scheduleWorkspace?.calendar.show(title,events,owner);else scheduleWorkspace?.calendar.clear(owner);},()=>{if(contextDirty)throw Error('Apply the changed context first.');return select('snapshot').value;},()=>{if(initialWorkspaceReady)syncUnloadQuestion();},keepCurrentBusinessDate);
const priceSetup=setupPriceSetup($('price-setup-page'),{api,act,zone:()=>prefs.timeZone,unsavedChanged:()=>{if(initialWorkspaceReady)syncUnloadQuestion();},busy:()=>busy,identity:()=>administrationScope+':'+exampleId+':'+currentProfile,historical:()=>contextDirty||!!historicalContext(),snapshot:()=>{if(contextDirty)throw Error('Apply the changed context first.');return select('snapshot').value;}});
$('date-context').addEventListener('input',dirtyContext);$('business-date-field').addEventListener('input',dirtyContext);
for(const event of ['input','change'])$('date-context-view').addEventListener(event,()=>{knowledgeEdited=true;});
$('date-context-latest').addEventListener('click',()=>{knowledgeEdited=true;});
$('as-of-context').addEventListener('toggle',renderWorkspaceMode);
document.addEventListener('input',refreshContextPanels);
document.addEventListener('change',refreshContextPanels);
async function applyContext(){
  jobs.contextChanged();
  const previous=currentPlace();
  const context=await dateEditor.context();
  await viewContext(await api<{context:Context;snapshotId:string|null;frameSelectionPolicy:string}>('market/context',{effectiveOn:context.effectiveOn,knownAt:context.knownAt,mode:'at',selection:'latest_correction',snapshotId:select('snapshot').value||null,frameSelectionPolicy:'preserve_origin_or_unique_asof_frame_v1'}));
  viewHistory.push(previous);renderWorkspaceMode();
}
async function viewContext(snapshot:{context:Context;restoreKey?:string;snapshotId?:string|null;frameSelectionPolicy?:string|null}){
  if(snapshot.context.contextId)inspectedContexts.set(snapshot.context.contextId,{context:snapshot.context,restoreKey:snapshot.restoreKey});
  if(snapshot.snapshotId&&snapshot.frameSelectionPolicy!=='preserve_origin_or_unique_asof_frame_v1')throw Error('The context returned an unsupported frame-selection policy.');
  appModules.applyContextReset();settlementStatements.reset();settlementDocuments.reset();exchangeIntake.reset();fxWorkspace.reset();marginWorkbench.reset();volSurfaceDefinitions.contextChanged();lifecycle.reset();physicalOperations.reset();facilities.reset();futures.reset('inputs');dateEditor.setContext(snapshot.context);contextDirty=false;knowledgeEdited=false;clearPrices();await reload(snapshot.snapshotId??'');$<HTMLDetailsElement>('as-of-context').open=false;
  text('environment-context-note','Historical view · working snapshots use the latest known corrections; stored closes retain their original inputs. Changes are disabled.');
}
async function loadContextPage(){if(await appModules.loadContextPage(page))return;if(page==='exchange-intake')await exchangeIntake.load();else if(page==='fx-markets')await fxWorkspace.load();else if(page==='margin')await marginWorkbench.load();else if(page==='facilities')await facilities.load();else if(page==='dashboard')await dashboard.load();else if(page==='reference')await loadReference();else if(page==='custom-curves')await customCurves.load();else if(page==='vol-surface-definitions')await volSurfaceDefinitions.load();else if(page==='interval-series')await intervalSeries.load();else if(page==='interval-curves')await intervalCurves.load();else if(page==='vol-surfaces')await volSurfaces.refresh();else if(page==='curve-marks')curveMarks.load();else if(page==='options')await optionChains.refresh();else await loadSelectedClose();}
$('apply-view-context').onclick=()=>leaving(async()=>{if(keepCurrentBusinessDate()){await useBusinessDateCurrent();return;}await applyContext();await loadContextPage();});
$('back-view-context').onclick=()=>leaving(async()=>{
 const previous=viewHistory.at(-1);if(!previous)return;
 if(previous.session!==null&&!closeSessionNames.has(previous.session))throw Error('The previous close convention is unavailable.');
 closeSession=previous.session;select('close-session').value=closeSession??'';
 if(previous.context)await restoreCutoff(previous.context,previous.restoreKey);
 else await openWorkingDay(previous.unresolved);
 if(previous.frame){
  if(!offeredFrames().some(f=>f.id===previous.frame))throw Error('The previously selected close is unavailable.');
  renderFrames(previous.frame);closeChanged();if(!previous.context)await initializeContext();
 }
 viewHistory.pop();renderWorkspaceMode();await loadContextPage();
},'closes');
async function restoreCutoff(context:Context,restoreKey?:string){
 const snapshot=await api<{context:Context;restoreKey:string}>('market/context',{effectiveOn:context.effectiveOn,knownAt:context.knownAt,mode:'at',selection:'latest_correction',restoreKey});
 if(snapshot.context.contextId!==context.contextId)throw Error('The saved selection could not be restored exactly.');
 await viewContext(snapshot);
}
async function currentInputs(target?:WorkingTarget){
 pendingWorkingTarget=target;
 workspaceCloses=undefined;closeBasis=undefined;
 volSurfaces.reset();optionChains.reset();
 appModules.currentInputsReset();settlementStatements.reset();settlementDocuments.reset();exchangeIntake.reset();fxWorkspace.reset();marginWorkbench.reset();priceSetup.reset();lifecycle.reset();physicalOperations.reset();facilities.reset();curveDefinitions.contextChanged();volSurfaceDefinitions.contextChanged();scheduleWorkspace?.calendar.reset();dateEditor.invalidatePreview();jobs.contextChanged();customCurves.contextChanged();intervalSeries.reset();intervalCurves.reset();gas.reset();crude.reset();parties.reset();unitConverter.reset();futures.reset('inputs');await api('market/current',{});contextDirty=false;knowledgeEdited=false;dateEditor.clearContext();clearPrices();await reload('');$<HTMLDetailsElement>('as-of-context').open=false;text('environment-context-note','Working data uses current knowledge. These controls select a historical context when applied.');}
async function useBusinessDateCurrent(){
  if(page!=='facilities')throw Error('Use an operating business date in Facilities.');
  const effectiveOn=$<HTMLInputElement>('date-context-on').value;
  if(!effectiveOn)throw Error('Choose an explicit business date for these operations.');
  await currentInputs();
  await dateEditor.initialize(effectiveOn);
  await facilities.load();
}
$('use-business-date-current').onclick=()=>leaving(useBusinessDateCurrent);
async function openWorkingDay(target?:WorkingTarget){
  await currentInputs(target);
  if(!target)return;
  await loadCloseSessions(api,target.session);renderFrames('');
  await dateEditor.initialize(target.date);marketCalendar.selectedChanged();
}
// Working data changes knowledge. Preserve the applied market day, even if
// no close was known then. Never use an unapplied business-date edit.
async function returnToWorking(){
  const previous=currentPlace(),wasHistorical=!!previous.context;
  const frame=navigation?.frames.find(f=>f.id===previous.frame);
  const date=previous.context?.effectiveOn??frame?.businessDate;
  const target=date&&(frame||!usesBusinessDate(page))
    ?{date,session:previous.session,workingId:frame&&!frame.close?frame.id:undefined}
    :previous.unresolved;
  await openWorkingDay(target);
  if(wasHistorical){viewHistory.push(previous);renderWorkspaceMode();}
  const choice=await selectWorkspaceClose(target);
  if(target&&choice.kind==='none')notice(`No current close is selected for ${displayDate(target.date)}. Choose an available close in As of.`);
  if(await appModules.loadCurrentInputsPage(page,wasHistorical)){}else if(page==='facilities')await facilities.load();else if(page==='reference')await loadReference();else if(page==='interval-series')await intervalSeries.load();
  else if(choice.kind==='single')await loadSelectedClose();
  else if(page==='custom-curves')await customCurves.load();else if(page==='vol-surface-definitions')await volSurfaceDefinitions.load();else if(page==='interval-curves')await intervalCurves.load();else if(page==='fx-markets')await fxWorkspace.load();
  if(page==='schedules'){await dateEditor.load();}
  if(choice.kind==='choose')askWorkspaceClose(choice.date);
}
// The time controls of working data show the selected close's effective date at current knowledge, ready to be changed (D217).
async function initializeContext(){await dateEditor.initialize(directory().frames.find(f=>f.id===select('snapshot').value)?.businessDate??'');}
$('current-view-context').onclick=()=>leaving(returnToWorking,'working');
$('follow-live').onclick=()=>leaving(async()=>{
 const selected=await api<LiveContextUpdate>('market/live',{snapshotId:frame().id,policy:'selected_facts_latest_committed_corrections_v1'});
 if(navigation){navigation.context=selected.context;navigation.live=selected.live;}
 contextDirty=false;connectLive(selected.live);lastLiveUpdate=selected;liveUpdates?.offer({...selected,generation:selected.live.generation});
},'follows');
$('live-retry').onclick=()=>{if(liveStream?.readyState===EventSource.CLOSED&&navigation?.live){liveStream=undefined;connectLive(navigation.live);}else if(lastLiveUpdate)liveUpdates?.offer({...lastLiveUpdate,generation:lastLiveUpdate.live.generation},true);};
// The contract panel of Curves & prices docks beside the page when the main area has the room and the assistant is closed; Curve builder
// shows its views' tab groups side by side only from a main area this wide (dock.ts).
const main=document.querySelector('main')!,phone=window.matchMedia('(max-width:760px)');
const panelDocked=()=>panelPlacement(main.clientWidth,document.body.classList.contains('assistant-open'))==='docked';
const customCurves=setupCustomCurves($('custom-curves-page'),{headingSlot:$('page-heading-slot'),api,act,openContractTerms:selection=>leaving(async()=>{priceSetup.select('contracts');await setPage('configuration');await priceSetup.openContract({...selection,nodeId:selection.nodeId??''});}),catalogSnapshot:()=>{if(contextDirty)throw Error('Apply the changed market context first.');return select('snapshot').value;},marketScopeChanged:invalidateMarketDates,unsavedChanged:()=>{if(initialWorkspaceReady)syncUnloadQuestion();},narrow:()=>main.clientWidth<dockedGroupsFrom,assistant:{available:()=>can('UseAgents'),draft:text=>assistant.draft(text)},busy:()=>busy,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile,historical:()=>contextDirty||!!historicalContext(),source:()=>{if(contextDirty)throw Error('Apply the changed market context first.');return {snapshotId:frame().id,context:historicalContext()};}});
scheduleWorkspace=setupScheduleWorkspace();
$('schedules-page').prepend($('schedules-page-prompt'));
// The hidden select remains the shared exact-frame adapter consumed by the
// existing pricing, trading and knowledge-context widgets. The calendar is its UI.
const marketCalendar=setupMarketCalendar($('market-date-calendar'),{
 zone:()=>prefs.timeZone,busy:()=>busy,enabled:()=>!!navigation&&can('ReadMarketData')&&!contextDirty,
 businessDate:()=>historicalContext()?.effectiveOn??pendingWorkingTarget?.date??'',
 selected:()=>select('snapshot').value,current:()=>navigation?.frames.find(frame=>frame.id===select('snapshot').value),
 open:()=>void act(()=>openMarketCalendar()),newer:()=>leaving(openNewestClose,'closes'),select:chooseClose,
 workspace:{enabled:()=>page==='market',open:()=>void act(async()=>{await selectCurve('');await openMarketCalendar();})}
});
const crudeSetup=setupCrudeConfiguration({api,act,zone:()=>prefs.timeZone,busy:()=>busy,actor:()=>administrationScope+':'+currentProfile,historical:()=>contextDirty||!!historicalContext(),source:()=>({snapshotId:contextDirty?'':select('snapshot').value}),marketLabel:()=>select('snapshot').value?`Market date: ${instant(frame().at)}`:'Select a market date above for preview.'});
const gasSetup=setupGasConfiguration({api,act,busy:()=>busy,actor:()=>administrationScope+':'+currentProfile,historical:()=>contextDirty||!!historicalContext(),source:()=>contextDirty?'':select('snapshot').value});
const curveWorkspace=setupCurveWorkspace({open:next=>navigate(next)(),available:next=>pageAvailable(next,permissions),busy:()=>busy,pendingContext:()=>contextDirty});
const deliverySetup=setupDeliverySetupSwitch({open:next=>navigate(next)(),available:next=>pageAvailable(next,permissions),busy:()=>busy});
const crude=setupPhysicalCrude({api,act,zone:()=>prefs.timeZone,busy:()=>busy,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,onBooked:ticketBooked});
const lng=setupPhysicalLng({api,act,zone:()=>prefs.timeZone,busy:()=>busy,canBook:()=>can('BookTrade'),source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,onBooked:ticketBooked});
const gas=setupGasTicket({api,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,instant,zone:()=>prefs.timeZone,onBooked:ticketBooked});
const gasLocations=setupGasLocationTicket({api,busy:()=>busy,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,instant,zone:()=>prefs.timeZone,onBooked:ticketBooked});
const parkLoan=setupParkLoanTicket({api,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,instant,zone:()=>prefs.timeZone,onBooked:ticketBooked});
const transportTicket=setupTransportTicket({api,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,instant,zone:()=>prefs.timeZone,onBooked:ticketBooked});
// Vol surfaces read the option product's stored surface at the applied context; a fit is admitted only in the current workspace.
// The applied trading context an option read is made at, and the close or working snapshot the header reads at.
const optionContext=()=>{
 if(contextDirty)throw Error('Apply the changed market context first.');
 const view=historicalContext();return {snapshotId:frame().id,convention:optionConvention,...(view?{...retainedKnowledge(view)!}:{knowledgeMode:'current' as const})};};
const frameHere=()=>{const f=frame() as Frame&{close?:FrameClose|null};return {closeId:f.close?f.originCloseId??null:null,at:f.at,close:f.close?{session:f.close.session,businessDate:f.close.businessDate}:null};};
document.addEventListener('appearancechange',()=>{if(page==='vol-surfaces')volSurfaces.refreshDisplay();});
const volSurfaces=setupVolSurfaces({api,zone:()=>prefs.timeZone,historical:()=>contextDirty||!!historicalContext(),context:optionContext,
 identity:()=>administrationScope+':'+exampleId+':'+currentProfile,
 chain:(product,expiryAt,series,definition)=>void openOptionChain(product,expiryAt,series,definition),
 openDefinitions:()=>void navigate('vol-surface-definitions')(),
 openJobs:()=>void act(()=>showPage('jobs')),
 // The page opens another close only as the header does: an offered one is chosen there, so every page reads it.
 // A frame's id is session-scoped, so a stored surface is found by its close, or for a working snapshot by its instant.
 frames:{here:frameHere,
  sessionName:code=>closeSessionNames.get(code)??code,open:(id,product,definitionRevisionId)=>void offerClose(id,{page:'vol-surfaces',product,definitionRevisionId}),
  // A working snapshot has no identity beyond its instant here, so one is offered only when no other working snapshot shares it.
  offered:surface=>{const matches=offeredFrames().filter(f=>{const close=(f as Frame&{close?:FrameClose|null}).close;
   return surface.closeId?!!close&&f.originCloseId===surface.closeId:!close&&Date.parse(f.at)===Date.parse(surface.valuationAt);});
   return matches.length===1?matches[0].id:null;}}});
// An option links to its product's surface: Vol surfaces opens on that product as its navigation opens the page, at the applied context.
const openVolSurface=(product:string,definitionRevisionId:string,series?:string)=>leaving(async()=>{if(contextDirty)await applyContext();await setPage('vol-surfaces');await volSurfaces.open(product,definitionRevisionId,series);},contextDirty?'discards':'page');
// Options reads its chains from those surfaces, sends the person to Vol surfaces to calibrate a close, and opens the option
// ticket in the Blotter on a series: the ticket selects it as a person would, or says this close does not list it.
const optionChains=setupOptions({api,zone:()=>prefs.timeZone,context:optionContext,frames:{here:frameHere,sessionName:code=>closeSessionNames.get(code)??code},
 openSurface:(product,definitionRevisionId,series)=>void openVolSurface(product,definitionRevisionId,series),
 openContract:(curve,id,definition)=>leaving(()=>openCurve(curve,id,definition),'page'),
 bookFuture:openFutureTicket,
 book:(series,definition)=>void leaving(async()=>{
  if(contextDirty)await applyContext();await setPage('futures');await futures.enterEntry();
  optionTicket.request({series,definition});try{await futures.openProduct('options');}finally{optionTicket.request(null);}
 },contextDirty?'discards':'page')});
function openFutureTicket(curve:string,id:string,definition:string){
 leaving(async()=>{
  await setPage('futures');await futures.enterEntry();await futures.openFutureContract(definition,curve,id);
 },'page');
}
// A series on its surface links to its row in the chain of its expiry.
const openOptionChain=(product:string,expiryAt:string,series:string,definition:string)=>leaving(async()=>{if(contextDirty)await applyContext();await setPage('options');await optionChains.open(product,expiryAt,series,definition);},contextDirty?'discards':'page');
const facilityActivity={
 available:()=>facilities.canReadTrades(),
 open:(profileId:string)=>leaving(async()=>{
  if(!facilities.canReadTrades())throw Error('Facility trades and volumes are unavailable under this account.');
  await setPage('facilities');await facilities.open('trades',profileId);
 },'page'),
};
const storageTicket=setupGasStorageTicket({api,facilityActivity,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,onBooked:ticketBooked});
const optionTicket=setupOptionTicket({api,source:()=>({snapshotId:frame().id}),historical:()=>contextDirty||!!historicalContext(),actor:()=>administrationScope+':'+currentProfile,instant,zone:()=>prefs.timeZone,onBooked:ticketBooked,surface:openVolSurface,unsavedChanged:()=>syncUnloadQuestion()});
const intervalCurves=setupIntervalCurves({api,act,busy:()=>busy,zone:()=>prefs.timeZone,frame:()=>frame().id,unit:async quote=>{await loadWorkspace();return unit(quote);}});
const intervalSeries=setupIntervalSeries({api,act,busy:()=>busy,zone:()=>prefs.timeZone,identity:()=>administrationScope+':'+currentProfile});
// The market the dashboard's widgets read in: the navigation and close on screen, the close's own label and its badge.
function dashboardMarket():DashboardMarket{
 if(contextDirty)throw Error('Apply the changed context to read this widget, or return to Working data.');
 const close=frame();
 return {navigation:directory(),snapshotId:close.id,zone:prefs.timeZone,historical:!!historicalContext(),close:{at:close.at,label:close.name||null,badge:currentCloseBadge()}};
}
const dashboard=setupDashboard({api,act,busy:()=>busy,historical:()=>contextDirty||!!historicalContext(),market:dashboardMarket,
 available:target=>pageAvailable(target,permissions),open:target=>navigate(target)(),curve:(code,contract)=>void act(()=>openCurve(code,contract))});
const riskJobs=setupRiskWorkspace({api,act,reporting:()=>headerReporting.current(),instant,failed:showFailure,failureCleared:clearFailure,busy:()=>busy,zone:()=>prefs.timeZone,identity:()=>exampleId+':'+administrationScope+':'+currentProfile,canRun:()=>can('RunScenario'),canRecordShockDefaults:()=>can('WriteMarketDefinitions')&&!historicalContext(),
  // What P&L explain compares: the header's close convention, named once, and its dates. They are read with the header, not with
  // the market catalog, which Risk does not load.
  convention:closeSessionName,frames:()=>comparableDates(navigation?.frames??[],closeSession,displayDate,instant),
  view:next=>riskViewsNav.select(next),changed:()=>{if(initialWorkspaceReady)syncUnloadQuestion();},source:()=>{if(contextDirty)throw Error('Apply the changed market context first.');return {snapshotId:frame().id,context:historicalContext()};}});
const endOfDay=setupEndOfDay($('end-of-day-page'),{api,act,busy:()=>busy,identity:()=>administrationScope+':'+currentProfile,instant,openJobs:()=>void act(()=>showPage('jobs'))});
const jobs=setupJobs({api,act,busy:()=>busy,identity:()=>administrationScope+':'+currentProfile,instant,zone:()=>prefs.timeZone,contextReady:()=>!contextDirty,openLifecycle:()=>leaving(async()=>{if(contextDirty)await applyContext();await setPage('lifecycle');await lifecycle.load();},contextDirty?'discards':'page')});
// A committed label changes current curves' names and units as well as the item's page: the market is read again, as after a correction,
// and so is the page.
const referenceEditor=setupReferenceEditor({host:$('reference-item'),api,act,busy:()=>busy,identity:()=>administrationScope+':'+currentProfile,instant,onCommitted:async()=>{
 const address=parseReferenceAddress(shownReference),selected=select('snapshot').value;
 clearPrices();await reload(selected);if(address)await openReferenceItem(address);
}});
const settlementStatements=setupSettlementStatements($('settlement-statements-page'),{api,zone:()=>prefs.timeZone,busy:()=>busy,
 context:()=>settlementStatementContext()});
// Statements and documents read in the header's context; a changed context must be applied first.
function settlementStatementContext(){if(contextDirty)throw Error('Apply the changed header context before reading settlements.');const retained=historicalContext();return {snapshotId:frame().id,convention:'trading_workspace_v1',knowledgeMode:retained?'retained':'current',...(retained?retainedKnowledge(retained):{})};}
const settlementDocuments=setupSettlementDocuments($('settlement-documents-page'),{api,busy:()=>busy,context:()=>settlementStatementContext()});
const documentRegister=setupDocumentRegister($('document-register-page'),{api,act,busy:()=>busy,zone:()=>prefs.timeZone,source:()=>{if(contextDirty)throw Error('Apply the changed context first.');return frame().id;}});
const tradeChanges=setupTradeChanges($('trade-changes-page'),{api,act,busy:()=>busy,zone:()=>prefs.timeZone});
const exchangeIntake=setupExchangeIntake($('exchange-intake-page'),{api,zone:()=>prefs.timeZone,busy:()=>busy,
 snapshotId:()=>{if(contextDirty)throw Error('Apply the changed header context before reading exchange intake.');return select('snapshot').value;},
 openInMargin:statement=>{
  if(contextDirty){notice('Apply the changed header context before opening Risk → Margin.');return;}
  void leaving(async()=>{await setPage('margin');await marginWorkbench.loadWithStatement(statement);},'page');
 }});
const fxWorkspace=setupFxWorkspace($('fx-markets-page'),{api,zone:()=>prefs.timeZone,busy:()=>busy,act,
 snapshotId:()=>{if(contextDirty)throw Error('Apply the changed header context before reading FX markets.');return select('snapshot').value||null;}});
const marginWorkbench=setupMarginWorkbench($('margin-page'),{api,zone:()=>prefs.timeZone,busy:()=>busy,
 context:()=>{
  if(contextDirty)throw Error('Apply the changed header context before reading margin analytics.');
  const retained=historicalContext();
  return {snapshotId:frame().id,convention:directory().futuresConvention,knowledgeMode:retained?'retained':'current',...(retained?retainedKnowledge(retained):{})};
 },
 openExchangeIntake:()=>void leaving(async()=>{if(contextDirty)await applyContext();await setPage('exchange-intake');await exchangeIntake.load();},contextDirty?'discards':'page')});

const appModules=createHostAppModules({
 $,select,api,act,busy:()=>busy,zone:()=>prefs.timeZone,can,instant,curveName,currentCurve:()=>curve,
 actor:()=>administrationScope+':'+currentProfile,
 identity:()=>administrationScope+':'+exampleId+':'+currentProfile,
 frame,frames:()=>navigation?.frames??[],contextDirty:()=>contextDirty,
 historicalContext:()=>historicalContext()??null,
 retainedKnowledge,facilityActivity,syncUnloadQuestion,mayLeave,setPage,askInPanel,
 openTradeInBlotter:async(id,instrumentType,revision)=>{await setPage('futures');await futures.load();await futures.openTrade(id,instrumentType as TradeShown['instrumentType'],revision);},
 ticketBooked,
 bookedReleased:receipt=>tickets.active()?futures.bookedReleased(receipt as never):Promise.resolve(false),
 enterBlotterEntry:()=>futures.enterEntry(),
 openBlotterProduct:product=>futures.openProduct(product),
});

const unitConverter=setupUnitConverter({api,act,busy:()=>busy});
// The knowledge the Blotter is read at: working data at current knowledge, the selected historical view, or live corrections.
const knowledgeView=()=>navigation?.live?'live' as const:historicalContext()?'historical' as const:'working' as const;
const fxHost=document.createElement('div');fxHost.id='fx-trade-ticket';fxHost.hidden=true;document.body.append(fxHost);
const fxTradeTicket=setupFxTradeTicket(fxHost,{api,act,busy:()=>busy,identity:()=>administrationScope+':'+exampleId+':'+currentProfile,zone:()=>prefs.timeZone,changed:()=>syncUnloadQuestion(),booked:ticketBooked,
 context:()=>{if(contextDirty)throw Error('Apply the changed header context before reading FX trade choices.');const retained=historicalContext();return {snapshotId:frame().id,convention:'fx_trade_v1',knowledgeMode:retained?'retained':'current',...(retained?retainedKnowledge(retained):{})};}});
const tickets=productTickets({
 fx:fxTradeTicket,
 ...appModules.tickets(),
 lng:{root:$('lng-page'),begin:lng.load,inspect:lng.inspect,reset:lng.reset,unsaved:lng.unsaved,pending:lng.pending,sync:lng.sync},
 crude:{root:$('crude-page'),begin:crude.load,inspect:crude.inspect,reset:crude.reset,unsaved:crude.unsaved,pending:crude.pending,sync:crude.sync},
 gas,
 'gas-locations':gasLocations,
 'park-loan':parkLoan,
 transport:transportTicket,
 options:optionTicket,
 storage:storageTicket,
});
async function ticketBooked(tradeId:string):Promise<void>{if(tickets.active())await futures.bookedExternal(tradeId);}
let lastListedBlotterViews='';
const futures=setupFutures({optionFills:optionTicket,lifecycle:()=>leaving(async()=>{if(contextDirty)await applyContext();await setPage('lifecycle');await lifecycle.load();},contextDirty?'discards':'page'),volSurface:openVolSurface,optionChain:openOptionChain,riskReportUrl:id=>riskReportAddress(id,{hosted:hostedPilot,example:exampleId}),narrow:()=>main.clientWidth<dockedGroupsFrom,assistant:{available:()=>can('UseAgents'),inPlace:kind=>assistant.draft(kind==='pivot'?askPivotText:askSelectionText),about:({reference})=>assistant.draft(askAboutText(reference))},window:{kind:'main',entry:{shown:newTradeShown,links:page=>pageAvailable(page,permissions),link:page=>navigate(page)()},example:exampleId as 'baseline'|'exchange',open:(url,target,features)=>window.open(url,target,features)},failed:showFailure,failureCleared:clearFailure,onViews:(listed,shown)=>{const serialized=JSON.stringify(listed);const changed=lastListedBlotterViews!==''&&lastListedBlotterViews!==serialized;lastListedBlotterViews=serialized;blotterViews={listed,shown};renderBlotterViews();perspectives.sync();if(changed&&permissions.length>0)void perspectives.refresh(false);},tickets,api,stream:(body,handlers,signal)=>streamBlotter((path,payload,abort)=>responseFor(path,payload,apiRoot,abort),body,handlers,signal),act,busy:()=>busy,updatesBlocked:()=>assistant.working(),canRunRisk:()=>permissions.includes('RunScenario'),canRecordShockDefaults:()=>can('WriteMarketDefinitions')&&!historicalContext(),bookingUnavailableReason:()=>bookingFallback({contextDirty,view:knowledgeView(),canBook:permissions.includes('BookTrade')}),knowledge:knowledgeView,contextDirty:()=>contextDirty,zone:()=>prefs.timeZone,profile:()=>administrationScope+':'+currentProfile,onReadContext:(asOf,knownAt)=>showReadContext($('header-calculation-time'),{asOf,knownAt,zone:prefs.timeZone}),notice,noticeCleared,curveListed:code=>!!navigation?.curves.some(c=>c.code===code),openCurve,reported:()=>assistant.sync(),unsavedChanged:()=>syncUnloadQuestion(),source:()=>{if(contextDirty)throw Error('Apply the changed market context first.');return {snapshotId:frame().id,convention:directory().futuresConvention,context:historicalContext()};}});
// The contract panel beside the curve's chart and table: docked when the main area has the room and the assistant is closed, an overlay
// otherwise, and on a phone a sheet over the page. Closing it returns focus to the contract's row, or else to what opened it.
const contractPanel=setupContractPanel($('contract-panel'),{
  docked:panelDocked,sheet:()=>phone.matches&&!$('market-page').hidden&&!assistant.full(),
  closed:()=>{const row=openRow();forgetContract();markOpenRow();(row??(contractOpener?.isConnected?contractOpener:undefined))?.focus();contractOpener=undefined;},
  policy:policy=>void act(async()=>{historyPolicy=policy;await history();}),
  overlays:requests=>void act(async()=>{overlayRequests=requests;await history();})});
let mainWidth=main.clientWidth;
new ResizeObserver(()=>{if(main.clientWidth!==mainWidth){mainWidth=main.clientWidth;contractPanel.place();customCurves.place();}}).observe(main);
new MutationObserver(()=>{contractPanel.place();customCurves.place();}).observe(document.body,{attributes:true,attributeFilter:['class']});
const referenceNavigation=setupReferenceNavigation({host:$('reference-page'),groups:()=>dataSections(Object.keys(data().references))});
// A category chosen while an item holds unsaved edits asks first; kept, the menu shows the item's category still.
function openReferenceTable(table:string){
  leaving(async()=>{if(contextDirty)await applyContext();referenceTable=table;await showPage('reference');},contextDirty?'discards':'page');
}
// Contract pricing and Publications share one page, as Date rules and Date schedules do: the view such a page shows, which names it.
const pageView=(next:string)=>next==='configuration'?priceSetup.view():next==='schedules'?scheduleWorkspace?.view():undefined;
// An entry that is a view of a page opens that view. The two date views keep each other's edits, so moving between them asks nothing;
// any other move asks about the edits it leaves.
function openView(next:string,view:string){
  if(next==='schedules'&&page==='schedules'&&!contextDirty){
    const name=consoleViewName(next,view);scheduleWorkspace?.show(view as ScheduleView);text('page-title',name);$('page-title').title=name;referenceConsole.show(next,undefined,view);assistant.sync();return;
  }
  leaving(async()=>{
    if(contextDirty&&readsContext.includes(next))await applyContext();
    if(next==='schedules')scheduleWorkspace?.show(view as ScheduleView);else priceSetup.select(view as PriceSetupView);
    await showPage(next);
  },contextDirty&&readsContext.includes(next)?'discards':'page');
}
const referenceConsole=setupReferenceConsole({host:$('reference-console'),areas:$('nav-reference'),busy:()=>busy,pendingContext:()=>contextDirty,
  // A changed context drops the catalog until it is read again; the menu keeps the tables this account last read. Before any is read,
  // as when Curve builder opens first, a reader of reference data is listed every table: opening one reads the catalog, which says
  // whether this account has it.
  menu:()=>{
    if(workspace)consoleTables=Object.keys(workspace.references);
    return consoleMenu({pageAvailable:next=>pageAvailable(next,permissions),tables:consoleTables??(pageAvailable('reference',permissions)?referenceGroups.flatMap(g=>g.sections.map(s=>s.value)):[])});
  },
  open:entry=>{if(entry.table)openReferenceTable(entry.table);else if(entry.view)openView(entry.page,entry.view);else navigate(entry.page)();},
  search:text=>leaving(async()=>{if(page!=='reference')await showPage('reference');await searchReference(text);},'page')});
// A reference address the person follows, types or returns to with Back opens what it names.
// The address stays with the page shown, so that a reload opens what is on screen, while the person is asked about edits the
// move would give up, and when it is not opened: another read is in progress, or the person kept their edits.
window.addEventListener('hashchange',()=>{
  const hash=location.hash;
  if(!hash.startsWith('#reference')||page==='reference'&&hash===shownReference)return;
  const restore=()=>{if(location.hash===hash)window.history.replaceState(window.history.state,'',page==='reference'?shownReference||hash:location.pathname+location.search);};
  if(busy){restore();return;}
  if(holdsEdits())restore();
  void (async()=>{if(await mayLeave())await act(async()=>{ask.leave();if(contextDirty)await applyContext();await openReferenceAddress(hash);});else restore();})();
});
window.addEventListener('hashchange',()=>{
 const id=riskAddress(location.hash);if(!id)return;
 const displayed=page==='risk'?riskJobs.address():'';
 window.history.replaceState(window.history.state,'',location.pathname+location.search+displayed);
 if(busy)return;
 void (async()=>{if(!await mayLeave())return;await act(async()=>{ask.leave();if(page!=='risk'){await setPage('risk');await loadHeaderReporting(true);await riskJobs.load(id);}else await riskJobs.openJob(id);});})();
});
$('reference-search-form').onsubmit=event=>{event.preventDefault();void act(()=>loadReference(0,$<HTMLInputElement>('reference-search').value));};
$('reference-previous').onclick=()=>void act(()=>loadReference(Math.max(0,referencePage!.offset-referencePage!.pageSize),referencePage!.search));
$('reference-next').onclick=()=>void act(()=>loadReference(referencePage!.offset+referencePage!.pageSize,referencePage!.search));
for(const id of ['source-contract','pricing-contract'])select(id).onchange=()=>void act(async()=>{pricingContract=select(id).value;forgetCorrection();prepareCurveDetails();renderCurveTab(prefs.tab);});
for(const id of ['source-all','pricing-all'])$(id).onclick=()=>void act(async()=>{showAllContracts=!showAllContracts;prepareCurveDetails();renderCurveTab(prefs.tab);});
$('curve-all-markets').onclick=()=>chooseCurve('');
$('correction-form').onsubmit=event=>{event.preventDefault();void act(async()=>{const current=frame(),next=await api<{frame:Frame;observationId:string}>('corrections',{snapshotId:current.id,observationId:input,value:$<HTMLInputElement>('correction-value').value});closeCheckDue=true;clearPrices();await reload(next.frame.id);input=next.observationId;await build();notice('Your change was saved. The market date now shows the corrected prices. Earlier versions are still available.');});};
// Opens a page as its navigation does. The assistant's moves and Back open pages the same way.
async function showPage(next:string){
  if(await appModules.showPage(next))return;
  switch(next){
    case 'market':
      await setPage('market');
      readPage('market',async signal=>{
        if(curve&&!result&&select('snapshot').value)await build(signal);
        else renderCurveTab(prefs.tab);
        await loadBoard();
      });return;
    case 'custom-curves':await setPage('custom-curves');await customCurves.load();return;
    case 'vol-surfaces':await setPage('vol-surfaces');await volSurfaces.refresh();return;
    case 'curve-marks':await setPage('curve-marks');curveMarks.load();return;
    case 'options':await setPage('options');await optionChains.refresh();return;
    case 'interval-series':await setPage('interval-series');await intervalSeries.load();return;
    case 'interval-curves':await setPage('interval-curves');await intervalCurves.load();return;
    case 'crude-setup':await setPage('crude-setup');await crudeSetup.load();return;
    case 'gas-setup':await setPage('gas-setup');await gasSetup.load();return;
    case 'crude':await setPage('futures');await futures.enterEntry();await futures.openProduct('crude');return;
    case 'gas':await setPage('futures');await futures.enterEntry();await futures.openProduct('gas');return;
    case 'dashboard':await setPage('dashboard');await dashboard.load();return;
    case 'lifecycle':await setPage('lifecycle');await lifecycle.load();return;
    case 'physical-operations':await setPage('physical-operations');await physicalOperations.load();return;
    case 'settlement-statements':await setPage('settlement-statements');await settlementStatements.load();return;
    case 'settlement-documents':await setPage('settlement-documents');await settlementDocuments.load();return;
    case 'document-register':await setPage('document-register');await documentRegister.load();return;
    case 'trade-changes':await setPage('trade-changes');await tradeChanges.load();return;
    case 'exchange-intake':await setPage('exchange-intake');await exchangeIntake.load();return;
    case 'fx-markets':await setPage('fx-markets');await fxWorkspace.load();return;
    case 'margin':await setPage('margin');await marginWorkbench.load();return;
    case 'facilities':await setPage('facilities');await facilities.load();return;
    case 'risk':await setPage('risk');readPage('risk',async()=>{await loadHeaderReporting(true);await riskJobs.load();});return;
    case 'end-of-day':await setPage('end-of-day');await endOfDay.load();return;
    case 'jobs':await setPage('jobs');await jobs.load();return;
    case 'reference':await setPage('reference');$<HTMLInputElement>('reference-search').value='';await loadReference();return;
    case 'schedules':await setPage('schedules');await schedules.load();await dateEditor.load();scheduleWorkspace?.show();return;
    case 'configuration':await setPage('configuration');await priceSetup.load();return;
    case 'curve-definitions':await setPage('curve-definitions');curveDefinitions.element.hidden=false;nativeCurveInspector.element.hidden=true;await curveDefinitions.load();return;
    case 'vol-surface-definitions':await setPage('vol-surface-definitions');await volSurfaceDefinitions.load();return;
    case 'parties':await setPage('parties');await parties.load();return;
    case 'admin':await setPage('admin');await accessPolicy.load();await tradeChangePolicy.load();await issueReportPolicy.load();if(can('ManageIdentities'))await administration.load();return;
    case 'ai':await setPage('ai');await assistantPolicy.load();await aiSettings.load();return;
    // A Blotter in a window of its own is brought to the front, and drawn nowhere else.
    case 'futures':await setPage('futures');if(futures.poppedOut()){futures.front();return;}if(select('snapshot').value)readPage('futures',signal=>futures.open(signal));return;
    default:throw Error('This page could not load. Please refresh.');
  }
}
// Pages that read the selected historical view apply a changed one before they open.
// New trade (D421) is the Blotter's page shown another way, so the app's page stays the Blotter's and its guards, reads and context
// controls apply unchanged: the title and the sidebar's mark follow what the Blotter view says it shows. Its sidebar entry opens it through the leave question
// of the page it is left from; while the Blotter is in its own window it shows where the Blotter went, as the Blotter's entry does.
let newTradeTitle:string|null=null;
function newTradeShown(title:string|null){newTradeTitle=title;if(page!=='futures')return;text('page-title',title??'Blotter');$('page-title').title=title??'Blotter';renderBlotterViews();}
$('nav-new-trade').onclick=()=>{
  if(page==='futures'&&futures.entry()&&(futures.entryRead()||!select('snapshot').value))return;
  leaving(async()=>{
    if(contextDirty)await applyContext();
    await setPage('futures');
    if(futures.poppedOut()){futures.front();return;}
    if(select('snapshot').value)await futures.enterEntry();else futures.showEntry();
  },contextDirty?'discards':'page');
};
const readsContext=['settlement-statements','settlement-documents','document-register','trade-changes','exchange-intake','fx-markets','margin','lifecycle','physical-operations','crude-setup','gas-setup','gas','crude','dashboard','market','curve-definitions','vol-surface-definitions','custom-curves','vol-surfaces','curve-marks','options','interval-curves','reference','configuration','schedules','parties','futures',...appModules.allReadsContextPages()];
// `arrive` runs as the move begins, after its leave question is answered: a view or desk chosen with the move is set there.
const navigate=(next:string,arrive?:()=>void)=>()=>leaving(async()=>{if(contextDirty&&readsContext.includes(next))await applyContext();arrive?.();await showPage(next);},contextDirty&&readsContext.includes(next)?'discards':'page');
const riskViewsNav=setupRiskViews({show:view=>{riskJobs.showView(view);text('page-title',riskViewNames[view]);$('page-title').title=riskViewNames[view];showHeaderReporting();syncControls();},open:()=>navigate('risk')(),onPage:()=>page==='risk',busy:()=>busy,available:()=>pageAvailable('risk',permissions)});
const facilityViewsNav=setupFacilityViews({view:()=>facilities.view(),choose:view=>facilities.chooseView(view),prepare:view=>facilities.prepareView(view),open:arrive=>navigate('facilities',arrive)(),onPage:()=>page==='facilities',busy:()=>busy,
 available:view=>pageAvailable(view,permissions)&&facilities.viewAvailable(view),
 // Arriving without a chosen entry, such as on reload: a view of the desk shown, when the shown section is not one of that desk's.
 fallback:()=>{const desk=schedulingDesks.find(d=>d.id===desks.current());return desk&&!desk.pages.includes(facilities.view())?facilityViews.find(view=>desk.pages.includes(view)&&facilities.viewAvailable(view)):undefined;}});
// The Scheduling entry the app shows, or null on a page outside Scheduling or while that page is not shown, as after access ends.
const schedulingEntry=()=>(page==='facilities'||page==='physical-operations'||appModules.isSchedulingEntryPage(page))&&!$(page+'-page').hidden?page==='facilities'?facilities.view():page:null;
const desks=setupSchedulingDesks({permissions:()=>permissions,owner:()=>administrationScope+':'+exampleId+':'+currentProfile,storage:()=>sessionStorage,open:(entry,arrive)=>isFacilityView(entry)?facilityViewsNav.open(entry,arrive):navigate(entry,arrive)(),busy:()=>busy,
 // An unconfirmed physical request keeps Trade deliveries on its own desk until it is checked or retried. Another desk still opens
 // on an entry of its own that is not Trade deliveries.
 may:(desk,entry)=>entry!=='physical-operations'||!deliveriesHeld(desk),refuse:explainDeliveriesHeld});
// Trade deliveries is Cargoes on the LNG desk. The eyebrow names the desk beside the group.
const deliveriesName=()=>desks.current()==='lng'?'Cargoes':'Trade deliveries';
const schedulingRoadmap=setupSchedulingRoadmap($('scheduling-roadmap'));
function syncScheduling(){
  const entry=schedulingEntry();if(entry)desks.follow(entry);
  schedulingRoadmap.show(entry?desks.current():null);
  const name=deliveriesName(),nav=$('nav-physical-operations');
  if(nav.title!==name){nav.title=name;nav.setAttribute('aria-label',name);nav.querySelector('.nav-text')!.textContent=name;}
  if(!entry)return;
  if(entry==='physical-operations'&&$('page-title').textContent!==name){text('page-title',name);$('page-title').title=name;}
  const section=(pageGroup(page)+(desks.label()?' · '+desks.label():'')).toUpperCase();
  if($('page-section').textContent!==section)text('page-section',section);
}
// Facilities is one page: its title is the view its shown section belongs to, and follows a section opened from anywhere.
function syncFacilitiesTitle(){if(page!=='facilities'||$('facilities-page').hidden)return;const name=facilityViewNames[facilities.view()];if($('page-title').textContent!==name){text('page-title',name);$('page-title').title=name;}}
for(const name of ['lifecycle','physical-operations','settlement-statements','settlement-documents','document-register','trade-changes','exchange-intake','fx-markets','margin','dashboard','vol-surfaces','curve-marks','options','interval-series','end-of-day','jobs','admin','ai','futures',...appModules.allNavButtonPages()])

  $('nav-'+name).onclick=navigate(name);
// Reference Data reopens on the last entry used, or on the first this account has.
// The saved Blotter views the person lists in the sidebar, each under the Blotter, which is marked while none of them is the view it shows.
let blotterViews:{listed:string[];shown:string|null}={listed:[],shown:null};
const openBlotterViewDirect=async(name:string)=>{if(contextDirty)await applyContext();await setPage('futures');if(futures.poppedOut()){futures.front();notice('The Blotter is in its own window, now in front. Choose the saved view there.');return;}await futures.openView(name);if(select('snapshot').value)await futures.open();};
const openBlotterView=(name:string,confirmed=false)=>confirmed?openBlotterViewDirect(name):leaving(()=>openBlotterViewDirect(name),contextDirty?'discards':'page');
function renderBlotterViews(){
  const entering=page==='futures'&&newTradeTitle!==null,shown=page==='futures'&&!entering&&blotterViews.listed.includes(blotterViews.shown??'')?blotterViews.shown:null;
  $('nav-new-trade').classList.toggle('active',entering);
  $('nav-futures').classList.toggle('active',page==='futures'&&!entering&&shown===null);
  $('nav-blotter-views').replaceChildren(...blotterViews.listed.map(name=>{
    const entry=document.createElement('button'),icon=document.createElement('span'),label=document.createElement('span');
    entry.type='button';entry.className='nav-item nav-view';entry.classList.toggle('active',name===shown);entry.title=entry.ariaLabel=`Blotter view · ${name}`;entry.disabled=busy;
    icon.className='nav-icon';icon.ariaHidden='true';icon.textContent='▤';label.className='nav-text';label.textContent=name;entry.append(icon,label);
    entry.onclick=()=>void openBlotterView(name);
    return entry;
  }));
}
const perspectives=setupPerspectives({
  onPendingChanged:syncUnloadQuestion,
  api,act,busy:()=>busy,mayLeave:()=>mayLeaveForDialog('The perspective was not changed',contextDirty?'discards':'page',$<HTMLDialogElement>('perspective-dialog')),
  openPage:async(id:string,schedulingDesk:DeskId|null,confirmed=false)=>{
    if(!pageAvailable(id,permissions))return;
    const deliveriesDesk=schedulingDesk&&schedulingDesk!=='power'?schedulingDesk:null;
    if(confirmed){
      if(id==='new-trade'){
        if(contextDirty)await applyContext();
        await setPage('futures');
        if(futures.poppedOut()){futures.front();return;}
        if(select('snapshot').value)await futures.enterEntry();else futures.showEntry();
        return;
      }
      const basePage=isRiskView(id)?'risk':isFacilityView(id)?'facilities':id;
      if(contextDirty&&readsContext.includes(basePage))await applyContext();
      if(isRiskView(id)){if(page==='risk')riskViewsNav.select(id);else{riskViewsNav.want(id);await showPage('risk');}return;}
      if(isFacilityView(id)){if(schedulingDesk)desks.want(schedulingDesk);facilityViewsNav.want(id);await showPage('facilities');return;}
      if(id==='physical-operations'&&deliveriesDesk){
        if(deliveriesHeld(deliveriesDesk)){explainDeliveriesHeld();return;}
        desks.want(deliveriesDesk);
      }
      await showPage(id);
      return;
    }
    if(id==='new-trade'){$('nav-new-trade').click();return;}
    if(id==='reference'){await navigate('reference')();return;}
    if(isRiskView(id)){riskViewsNav.open(id);return;}
    if(isFacilityView(id)){
      await facilityViewsNav.open(id,schedulingDesk?()=>desks.want(schedulingDesk):undefined);
      return;
    }
    if(id==='physical-operations'&&deliveriesDesk){
      if(deliveriesHeld(deliveriesDesk)){explainDeliveriesHeld();return;}
      await navigate('physical-operations',()=>desks.want(deliveriesDesk))();
      return;
    }
    await navigate(id)();
  },
  openBlotterView,
  currentState:()=>({
    page,
    entering:page==='futures'&&newTradeTitle!==null,
    blotterView:page==='futures'&&newTradeTitle===null&&blotterViews.listed.includes(blotterViews.shown??'')?blotterViews.shown:null,
    riskView:riskViewsNav.current(),
    facilityView:facilities.view(),
    inReference:pageGroup(page)==='Reference Data',
  }),
});
$('curve-power').onclick=navigate('power');

// What the page shows, as the assistant's Looking at reports it and an ask sends it (docs/ai-assistant.md §8, §10.1).
function pageState():PageState{
  const modState=appModules.pageState(page);
  if(modState!==undefined)return modState as PageState;
  switch(page){
    case 'market':return {page,curve:curve||null,tab:prefs.tab};
    case 'curve-definitions':case 'vol-surface-definitions':return {page};
    case 'schedules':return {page,scheduleView:scheduleWorkspace?.view()};
    case 'reference':return {page,...referenceSelection(shownReference)};
    case 'parties':return {page,kind:select('party-kind').value};
    case 'futures':return {page,...futures.report()};
    case 'lifecycle':return {page};
    case 'physical-operations':return {page,physical:physicalOperations.shown(),desk:physicalOperations.desk(),businessDate:physicalOperations.businessDate()};
    case 'facilities':return {page,businessDate:$<HTMLInputElement>('date-context-on').value,facilityLedger:facilities.selected(),parcelId:facilities.selectedParcel(),facilitySection:facilities.section()};
    case 'jobs':return {page,job:jobs.shown()};
    case 'crude-setup':case 'gas-setup':case 'gas':case 'crude':return {page};
    case 'custom-curves':return {page,...customCurves.report()};
    case 'risk':{const view=riskViewsNav.current();return {page,view,assistant:view==='risk-pnl'?riskJobs.pnlAssistant():riskJobs.assistant()};}
    case 'interval-series':return {page,assistant:intervalSeries.assistant()};
    case 'interval-curves':return {page,assistant:intervalCurves.assistant()};
    case 'dashboard':case 'configuration':case 'admin':case 'ai':case 'vol-surfaces':case 'curve-marks':case 'options':return {page};
    default:throw Error('This page could not load. Please refresh.');
  }
}
function pageContext():PageContext{
  if(contextDirty)return {mode:'unapplied'};
  const chosen=select('snapshot').value,shown=chosen?navigation?.frames.find(f=>f.id===chosen):undefined,frameLabel=shown?instant(shown.at):null,view=historicalContext();
  if(page==='physical-operations'&&physicalOperations.businessDate()){const businessDate=physicalOperations.businessDate()!;return view?{mode:'retained',contextId:view.contextId!,effectiveOn:view.effectiveOn,knownAtLabel:instant(view.knownAt!),frameId:null,frameLabel:null}:{mode:'current',businessDate,frameId:null,frameLabel:null};}
  const modContext=appModules.pageContext(page,{view:view??null,instant,businessDateInput:()=>$<HTMLInputElement>('date-context-on').value});
  if(modContext!==undefined)return modContext as PageContext;
  if(page==='facilities')return view?{mode:'retained',contextId:view.contextId!,effectiveOn:view.effectiveOn,knownAtLabel:instant(view.knownAt!),frameId:null,frameLabel:null}
    :{mode:'current',businessDate:$<HTMLInputElement>('date-context-on').value,frameId:null,frameLabel:null};
  return view?{mode:'retained',contextId:view.contextId!,effectiveOn:view.effectiveOn,knownAtLabel:instant(view.knownAt!),frameId:shown?.id??null,frameLabel}
    :{mode:'current',frameId:shown?.id??null,frameLabel};
}
const place=():Place=>({page,report:pageReport(pageState()),context:pageContext()});
// Edits not yet saved, and requests whose outcome is unconfirmed, on the page a move would leave.
function unsaved(){
  const modUnsaved=appModules.unsaved(page);
  if(modUnsaved!==undefined)return modUnsaved;
  switch(page){
    case 'market':return pointTraderMark.unsaved()||pointTraderMark.pending();
    case 'curve-marks':return curveMarks.unsaved()||curveMarks.pending();
    case 'lifecycle':return lifecycle.edited();
    case 'physical-operations':return physicalOperations.edited();
    case 'facilities':return facilities.edited();
    case 'crude-setup':return crudeSetup.unsaved();
    case 'gas-setup':return gasSetup.unsaved();
    case 'gas':return gas.unsaved();
    case 'crude':return crude.unsaved();
    case 'futures':return futures.unsaved();
    case 'risk':return riskJobs.edited()||riskJobs.unconfirmed();
    case 'parties':return parties.unsaved();
    case 'reference':return referenceEditor.unsaved();
    case 'configuration':return priceSetup.unsaved();
    case 'schedules':return schedules.unsaved()||dateEditor.datesUnsaved()||dateEditor.contractsUnsaved();
    case 'custom-curves':return customCurves.unconfirmed();
    case 'interval-series':return intervalSeries.unconfirmed();
    case 'dashboard':return dashboard.unconfirmed();
    case 'jobs':return jobs.unconfirmed();
    case 'admin':return administration.unconfirmed()||accessPolicy.unconfirmed()||tradeChangePolicy.unconfirmed()||issueReportPolicy.unconfirmed();
    case 'ai':return aiSettings.unconfirmed()||assistantPolicy.unconfirmed();
    default:return false;
  }
}
// Opens a target's page with what it selects: the curve directory, a curve or its inputs, a reference table, a party
// kind, a Blotter view or a trade, or on Curve builder a proposed curve or a draft the assistant saved. A page target, and a
// view the page shows by itself, Curve builder's report among them, open as navigation opens them.
// The entry pages a target opens: New trade's chooser and the tickets the assistant goes to.
const entryReports:readonly string[]=['blotter_new_trade','blotter_new_future','blotter_new_swap','blotter_new_option'];
async function showTarget(report:string,selection:Record<string,unknown>|null,kind?:Target['kind'],signal?:AbortSignal){
  signal?.throwIfAborted();
  const next=webPage(report);
  // Each date destination opens the exact view its reader describes.
  if(report==='contract_definitions'){scheduleWorkspace?.show('contracts');await showPage('schedules');return;}
  if(report==='schedules'){scheduleWorkspace?.show('exchange');await showPage('schedules');return;}
  if(entryReports.includes(report)){
    if(futures.poppedOut())throw Error('Bring the Blotter back to this window before opening a ticket here.');
    await setPage('futures');signal?.throwIfAborted();
    await futures.enterEntry(signal);signal?.throwIfAborted();
    await futures.openEntry(report==='blotter_new_trade'?null:report==='blotter_new_future'?'futures':report==='blotter_new_swap'?'swaps':'options',signal);return;
  }
  if(!selection)return showPage(next);
  // What a target names is checked before the page changes, so a target the page cannot show leaves it as it was.
  switch(report){
    case 'custom_curves':{
      if(kind!=='proposal'&&kind!=='draft')return showPage('custom-curves');
      const scope=()=>JSON.stringify([marketSelection(),historicalContext()?.contextId]);
      const requested=scope(),editor=customCurves.guard();
      if(kind==='draft'){
        const draft=await api<{id:string;version:number}>('assistant/curve-draft',selection);
        if(requested!==scope())throw Error('The account or financial context changed. Open the saved draft again.');
        signal?.throwIfAborted();await setPage('custom-curves');await customCurves.load();
        if(requested!==scope())throw Error('The account or financial context changed. Open the saved draft again.');
        await customCurves.openSaved(draft,editor);return;
      }
      const proposal=await api<Parameters<typeof customCurves.openPrepared>[0]>('assistant/curve-proposal',selection);
      if(requested!==scope())throw Error('The account or financial context changed. Review the proposed curve again.');
      signal?.throwIfAborted();await setPage('custom-curves');await customCurves.load();
      if(requested!==scope())throw Error('The account or financial context changed. Review the proposed curve again.');
      customCurves.openPrepared(proposal,editor);return;
    }
    case 'curves':{
      const code=String(selection.curve);
      if(selection.view!=='curves'&&!directory().curves.some(c=>c.code===code))throw Error('That curve is not in this market data.');
      signal?.throwIfAborted();await setPage('market');
      if(selection.view==='curves')return selectCurve('');
      prefs.tab=selection.view==='observations'?'inputs':prefs.tab==='inputs'?'prices':prefs.tab;persist();
      return selectCurve(code);
    }
    case 'reference_data':{
      const table=String(selection.table),search=String(selection.search);await loadWorkspace();signal?.throwIfAborted();
      if(!referenceSections().some(s=>s.value===table))throw Error('That reference table is not available here.');
      signal?.throwIfAborted();await setPage('reference');await showReference(table,search);return;
    }
    // A job's history opens its details on the page of the directory that lists it, found before the page changes.
    case 'jobs':{const job=await jobs.locateJob(String(selection.job));signal?.throwIfAborted();await setPage('jobs');jobs.showJob(job);return;}
    // Risk opens on the view the place showed (D392).
    case 'risk_jobs':{
      const view=riskViews.find(v=>riskReportViews[v]===selection.view);
      if(!view)throw Error('That Risk view is not one this page shows.');
      await showPage('risk');signal?.throwIfAborted();riskViewsNav.select(view);return;
    }
    case 'parties':{
      const kind=String(selection.kind);
      if(![...select('party-kind').options].some(o=>o.value===kind))throw Error('That kind of party is not one this page shows.');
      signal?.throwIfAborted();await setPage('parties');select('party-kind').value=kind;await parties.load();return;
    }
    case 'blotter':
      // What the target names is for the Blotter's own window, which only the person changes there: it is brought to the front as it is.
      if(futures.poppedOut()){signal?.throwIfAborted();await setPage('futures');futures.front();notice('The Blotter is in its own window, now in front. Choose there what the assistant pointed to.');return;}
      if(selection.view==='trade')futures.requireTradeRows();
      signal?.throwIfAborted();await setPage('futures');futures.reset('read');
      if(selection.view==='trade'){
        if(select('snapshot').value)await futures.load();signal?.throwIfAborted();
        await futures.openTrade(String(selection.tradeId),selection.instrumentType as TradeShown['instrumentType'],selection.revision as number|null,signal);
      }else await futures.show(selection as Parameters<typeof futures.show>[0]);
      return;
    default:return showPage(next);
  }
}
// Opens Curves & prices on a curve, and one of its contracts in the panel when a contract is named. A contract the close
// does not price leaves only the curve, and says so.
async function openCurve(code:string,contractId:string|null,definitionRevisionId?:string){
  if(definitionRevisionId&&directory().curves.find(c=>c.code===code)?.source.definitionRevisionId!==definitionRevisionId)
    throw Error('The selected contract’s market definition is unavailable in Curves & prices at this close.');
  await showTarget('curves',{view:'prices',curve:code});
  if(contractId===null)return;
  if(definitionRevisionId&&result&&result.inputSelection?.source.definitionRevisionId!==definitionRevisionId)
    throw Error('The curve price belongs to another definition. Select the contract in its original market definition.');
  if(!result){notice("Choose a market date to see this contract's price history.");return;}
  const point=result.points.find(p=>p.contractId===contractId||p.seriesId===contractId);
  if(!point){notice('That contract has no price at this close, so its price history is not shown.');return;}
  await openContract(pointIdentity(point));
}
// Selects knowledge and an As of frame, as a target pins them or a place showed them, before a page opens there. Working data's time
// controls then show the frame's effective date at current knowledge, as returning to working data leaves them (D217).
async function selectContext(knowledge:TargetContext&{businessDate?:string},sourceTurnId?:string){
  if(knowledge.mode==='current'){if(contextDirty||historicalContext())await currentInputs();}
  else if(contextDirty||historicalContext()?.contextId!==knowledge.contextId)await selectRetained(knowledge.contextId!,sourceTurnId);
  const frame=knowledge.frameId??'';
  if(select('snapshot').value!==frame){
    if(frame&&!offeredFrames().some(f=>f.id===frame))throw Error(otherSessionRefusal(directory().frames,frame,closeSession,closeSessionNames)??'That As of date is not available in this session. Choose an As of date, or ask again.');
    renderFrames(frame);
    closeChanged();
  }
  if(knowledge.mode==='current'){if(knowledge.businessDate)await dateEditor.initialize(knowledge.businessDate);else await initializeContext();}
}
// Restore captured coordinates, or reconstruct the named question's inputs.
async function selectRetained(contextId:string,sourceTurnId?:string){
  const inspected=inspectedContexts.get(contextId);if(inspected){await restoreCutoff(inspected.context,inspected.restoreKey);return;}
  jobs.contextChanged();customCurves.contextChanged();intervalSeries.reset();intervalCurves.reset();parties.reset();unitConverter.reset();futures.reset('inputs');appModules.retainedLookupReset();
  if(!sourceTurnId)throw Error('The original input coordinates are unavailable. Reopen their recorded source.');
  const snapshot=await api<{context:Context;restoreKey:string}>(`assistant/turns/${sourceTurnId}/view`,{selection:'latest_correction'});
  if(snapshot.context.contextId!==contextId)throw Error('The historical view could not be selected exactly. Reload the page.');
  await viewContext(snapshot);
}
// Back restores the place a move left: its knowledge and frame, then its page and what that showed.
async function restorePlace(origin:Place){
  const originPanel=focusedPanel(origin.report);
  let desk:PhysicalDesk|undefined;
  if(originPanel.kind==='physical_operations'&&originPanel.selection.desk!==undefined){
    const selected=originPanel.selection.desk;
    if(selected!=='gas'&&selected!=='crude'&&selected!=='lng')throw Error('The original scheduling desk is not supported.');
    if(deliveriesHeld(selected))throw Error('Check or retry the retained physical request before opening another desk’s deliveries.');
    desk=selected;
  }
  const c=origin.context;
  if(c.mode!=='unapplied')await selectContext(c.mode==='current'?{mode:'current',contextId:null,frameId:c.frameId,businessDate:c.businessDate}:{mode:'retained',contextId:c.contextId,frameId:c.frameId});
  if(desk!==undefined)desks.want(desk);
  if(origin.page==='facilities'){
    await setPage('facilities');
    if(originPanel.kind==='facility_quantities')await facilities.load(originPanel.selection.ledgerId as string|null??'',false);
    else if(originPanel.kind==='crude_parcels')await facilities.open('crude-parcels',(originPanel.selection.parcelId as string|null)??undefined);
    else{
      const section=facilityReportSection(originPanel.kind);
      if(!section)throw Error('The original operations workspace is not supported.');
      await facilities.open(section);
    }
    return;
  }
  if(readPages.includes(originPanel.kind))await showTarget(originPanel.kind,originPanel.selection);else await showPage(origin.page);
}
function tableName(code:string){
  const section=workspace?dataSections(Object.keys(workspace.references)).flatMap(g=>g.sections).find(s=>s.value===code):undefined;
  return section?.name??friendly(code);
}
// The assistant panel, for a person who uses agents (docs/ai-assistant.md §10.1).
const assistantReads=()=>!appModules.assistantUnavailable(page)&&page!=='configuration'&&page!=='curve-marks'&&page!=='exchange-intake'&&page!=='fx-markets'&&page!=='margin';
$('assistant-hide').onclick=()=>{prefs.assistantMinimized=true;persist();assistant.sync();};
const assistant=setupAssistant({synced:()=>ask.sync(),launcherHidden:()=>prefs.assistantHidden,launcherMinimized:()=>prefs.assistantMinimized,restoreLauncher:()=>{prefs.assistantMinimized=false;persist();},api,root:apiRoot,identity:()=>administrationScope+':'+currentProfile,zone:()=>prefs.timeZone,
  // What the assistant changed is read again where the person is: New trade's page reads nothing of it and stays.
  changed:async()=>{const canMove=!unsaved()&&!perspectives.unconfirmed()&&!(page==='futures'&&futures.entry());const navigated=await perspectives.refresh(canMove);if(canMove&&!navigated)await showPage(page);},
  presentationRevision:()=>futures.presentationRevision(),
  presentationLocate:step=>{
    if(step.kind==='go'){
      // A ticket is opened from the Blotter's own button where the Blotter is shown, and from New trade's sidebar entry anywhere else.
      const id=step.target.page.startsWith('blotter_new_')?(page==='futures'&&!futures.entry()?'futures-new':'nav-new-trade'):step.target.page.startsWith('blotter')?'nav-futures':'nav-'+webPage(step.target.page);
      const control=$(id);if(control?.getClientRects().length&&!control.closest('[hidden]'))return control;
      if(!perspectives.isAll()&&id.startsWith('nav-')){const curated=perspectives.locatePage(id.slice(4));if(curated)return curated;}
      // A Scheduling entry of another desk is reached through that desk's control.
      const chip=id.startsWith('nav-')?desks.chip(id.slice(4)):null;return chip?.getClientRects().length&&!chip.closest('[hidden]')?chip:null;
    }
    return page==='futures'?futures.presentationLocate(step):pagePresentationTarget(main);
  },
  presentation:async(step,signal)=>{
    signal.throwIfAborted();
    if(step.kind==='go'){
      if(navigation?.live)throw Error('Pause live data yourself before a walkthrough moves pages.');
      if(unsaved()||futures.windowEdits()||perspectives.unconfirmed())throw Error('Finish unsaved changes before moving.');
      if(busy)throw Error('The page is busy.');
      await acting(act,async()=>{try{await showTarget(step.target.page,step.target.selection,step.target.kind,signal);if(step.target.page.startsWith('blotter')&&!entryReports.includes(step.target.page))await futures.valued();signal.throwIfAborted();}catch(error){if(!signal.aborted)throw error;}});signal.throwIfAborted();return step.target.page.startsWith('blotter')?futures.presentationTarget():pagePresentationTarget(main);
    }
    const shown=focusedPanel(pageReport(pageState())).kind;
    if((shown.startsWith('blotter')?'blotter':shown)!==(step.page.startsWith('blotter')?'blotter':step.page))throw Error('The page changed.');
    if(shown.startsWith('blotter'))return futures.present(step,signal);
    if(step.kind==='scroll_to'&&step.widget==='page'){const target=pagePresentationTarget(main);target.scrollIntoView({block:'nearest'});return target;}
    throw Error('This page cannot perform that presentation step.');
  },
  available:()=>can('UseAgents'),pageAvailable:assistantReads,pageBusy:()=>busy,act,place,names:()=>({curve:curveName,table:tableName}),
  // The Blotter popped out of this window may hold edits a move gives up, whichever page this window shows.
  trade:()=>futures.report().trade?.reference,unsaved:()=>unsaved()||futures.windowEdits()||perspectives.unconfirmed(),open:target=>showTarget(target.page,target.selection,target.kind),
  // A proposed curve or a saved draft opens under the header the page shows (D260).
  go:async target=>{
    if(target.context.mode==='operational'){
      if(historicalContext())throw Error('Return to working data before opening this operational page.');
    }else if(target.kind!=='proposal'&&target.kind!=='draft')await selectContext(target.context,target.sourceTurnId);
    await showTarget(target.page,target.selection,target.kind);
  },restore:restorePlace});
// Ask, the same panel over the whole workspace (docs/ask-view.md).
const ask=setupAskView({api,panel:assistant,uses:()=>can('UseAgents'),pageAvailable:assistantReads,choice:()=>prefs.assistantView,choose:view=>{prefs.assistantView=view;void persist();},notice});
// Coming back to the window asks whether a newer close arrived while it was away.
window.addEventListener('focus',()=>void recheckNewestClose());
// A main window that closes or goes elsewhere tells the Blotter it popped out, which then shows why it stops.
window.addEventListener('hashchange',rememberWorkspaceView);
onWorkspaceLeave(()=>{
 releaseView(apiRoot,csrf,workspaceView());
 closeCheckDue=false;cancelCurveRead();pageRead?.controller.abort();readClient.close();futures.ended('main_closed');});
// A reload, closing the tab and going back leave the page without the panel's own question, so the browser asks while the panel holds an
// amendment with edits, or a custom curve holds unsaved ones: the listener is on while it does, and off once the edits are saved or given up. A session that has ended cannot
// send what the form holds, and is not asked about.
const askBeforeUnload=(event:BeforeUnloadEvent)=>{if(sessionEnded)return;event.preventDefault();event.returnValue='';};
let askingBeforeUnload=false;
function syncUnloadQuestion(){
  const holds=perspectives.unconfirmed()||appModules.hasUnloadHold()||futures.editing()||customCurves.editing()||page==='schedules'&&dateEditor.contractsUnsaved()||page==='configuration'&&priceSetup.unsaved()||futures.windowEdits()||riskJobs.edited()||riskJobs.unconfirmed()||facilities.edited()||pointTraderMark.unsaved()||pointTraderMark.pending()||curveMarks.unsaved()||curveMarks.pending();
  if(holds===askingBeforeUnload)return;
  askingBeforeUnload=holds;
  if(holds)window.addEventListener('beforeunload',askBeforeUnload);else window.removeEventListener('beforeunload',askBeforeUnload);
}
let initialWorkspaceReady=false;
const markWorkspaceReady=workspaceReadyMarker(()=>initialWorkspaceReady&&!busy&&!curveRead&&!pageRead?.pending&&Boolean($('error').hidden),
 callback=>requestAnimationFrame(callback),()=>performance.mark('leanetrm:workspace-ready'));
void act(async()=>{
startupScreen.begin('Verifying session and workspace permissions…');
const [examples,boot]=await Promise.all([transport<{id:string;name:string;url:string}[]>('examples',undefined,'/api/'),api<ProfileChoices & {csrfToken:string;profile:string|null;runId:string;tenantId:string;workspaceId:string;access?:StartupAccess|null}>(startupBootstrapPath)]);
deadlines.read(boot.requestDeadlines);
const chooser=select('example-dataset');chooser.replaceChildren(...examples.map(e=>new Option(displayName(e.name),e.id)));chooser.value=exampleId;chooser.onchange=()=>void (async()=>{
  const selected=examples.find(e=>e.id===chooser.value);
  if(!selected)return;
  // Another example is another page load, which gives up what the panel holds unless the person keeps it: the select then shows the example the page is.
  if(holdsEdits()&&(busy||!await mayLeave())){chooser.value=exampleId;return;}
  location.assign(selected.url);
})();
workspaceRegistered();csrf=boot.csrfToken;asyncReadsEnabled=boot.asyncReadProtocol==='async_reads_v1';administrationScope=[boot.runId,boot.tenantId,boot.workspaceId].join(':');setHostMode(boot.mode);
  // Synthetic sign-in is an explicit loopback preview facility only.
  $('example').hidden=hostedPilot;if(hostedPilot&&!boot.profile)throw Error('The signed-in account could not be verified.');
  if(boot.profile===null?boot.access!==null:typeof boot.profile!=='string'||!boot.profile||boot.access===undefined||boot.access===null)throw Error('The workspace access metadata is missing or inconsistent. Refresh and try again.');
  currentProfile=boot.profile??'viewer';if(boot.profile===null){if(startupScreen.active())startupScreen.updateStatus('Initializing preview session and permissions…',{subProgress:0.55});await api('profile',{profile:currentProfile});}await loadIdentity(boot.profile===null?undefined:boot.access,startupScreen);await profileChoices(boot);initialWorkspaceReady=true;
});
