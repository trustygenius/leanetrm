import {whenVisible} from './visible-read.js';
import {batchReads} from './batch-reads.js';
import type {CurveShape} from './desk-model.js';
import {PendingCommand} from './pending-command.js';
import {readCurveShapes,curvesPerRead} from './curve-shapes.js';
import {setupAddWidget} from './dashboard-add.js';
import {setupPositions} from './dashboard-positions.js';
import {chartBody} from './dashboard-chart.js';
import {widgetInfo} from './dashboard-catalog.js';
import {curveBrowserBody,tradesBody,powerToolsBody,systemStatusBody} from './dashboard-records.js';
import {boardPointer} from './dashboard-pointer.js';
import {setupDock,type Dock} from './dock.js';
import {levelsBody,refusalNote,type DashboardMarket,type SharedShapes} from './dashboard-levels.js';
import {addWidget,newWidget,arrange,removeWidget,moveToSection,moveOnBoard,nudged,configuredCurves,morningSections,endOfSection,dashboardDock,dashboardDockRules,saveDock,
  type Arrangement,type DashboardLayout,type DashboardWidget,type Nudge,type Section,type WidgetKind} from './dashboard-layout.js';

type Stored={version:string|null;layout:DashboardLayout|null};
// A drawn widget body, kept by widget id while its content is unchanged: the close and context it was read at, what states its freshness
// again and what releases it.
type Drawn={content:string;readAt:string;body:HTMLElement;freshen?:(market:DashboardMarket)=>void;workspaceRefresh?:()=>void;dispose?:()=>void};
const kindName=(kind:WidgetKind)=>widgetInfo(kind).name;
const knownRejections=new Set(['dashboard_layout','dashboard_layout_conflict','dashboard_request_conflict','access_denied','request_format','request_too_large','request_token']);
// An account that has saved no dashboard starts from an empty Board.
const empty:DashboardLayout={version:1,arrangement:'board',widgets:[]};
// The Board's move and size controls, in the order they are offered.
const nudges:readonly {nudge:Nudge;text:string;label:string}[]=[
  {nudge:'left',text:'←',label:'Move left'},{nudge:'up',text:'↑',label:'Move up'},{nudge:'down',text:'↓',label:'Move down'},{nudge:'right',text:'→',label:'Move right'},
  {nudge:'narrower',text:'Narrower',label:'Narrower'},{nudge:'wider',text:'Wider',label:'Wider'},{nudge:'shorter',text:'Shorter',label:'Shorter'},{nudge:'taller',text:'Taller',label:'Taller'}];

// The close and context a widget's figures are read at; its freshness may be stated again only while the page reads at the same.
const readAt=(market:DashboardMarket)=>JSON.stringify([market.snapshotId,market.navigation.context?.contextId??null,market.historical]);

function element<K extends keyof HTMLElementTagNameMap>(tag:K,className='',text=''):HTMLElementTagNameMap[K]{
  const node=document.createElement(tag);node.className=className;node.textContent=text;return node;
}

export function setupDashboard(options:{api:<T>(path:string,body?:unknown)=>Promise<T>;act:(work:()=>Promise<void>)=>Promise<void>;busy:()=>boolean;historical:()=>boolean;market:()=>DashboardMarket;available:(page:string)=>boolean;open:(page:string)=>void;curve:(code:string,contractId:string|null)=>void}){
  const get=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T;
  const pending=new PendingCommand(code=>!!code&&knownRejections.has(code));
  const positions=setupPositions(options.api);
  let version:string|null=null,layout:DashboardLayout|undefined,conflict=false,generation=0;
  // Bodies are drawn once for a market and kept across layout edits; a new close, context or reload draws them again.
  let drawn=new Map<string,Drawn>(),arranged:Arrangement|undefined;
  let dock:Dock|undefined;
  const gestures=new Set<()=>void>();
  const editable=()=>!options.historical()&&!options.busy()&&!conflict&&!pending.command;
  function releaseLayout(){for(const dispose of gestures)dispose();gestures.clear();dock?.destroy();dock=undefined;}
  const resizeObserver=new ResizeObserver(()=>dock?.relayout());resizeObserver.observe(get('dashboard-widgets'));
  // The Board controls open for arranging, and the one to focus again once the saved layout is drawn.
  const arranging=new Set<string>();
  let refocus:{id:string;nudge:Nudge}|undefined;

  const shapeReaders=new Set<()=>void>();
  function forget(){generation++;releaseLayout();for(const cancel of shapeReaders)cancel();shapeReaders.clear();for(const {dispose} of drawn.values())dispose?.();drawn=new Map();get('dashboard-widgets').style.minHeight='';}

  function sharedShapes(market:DashboardMarket){
    const started=generation;
    const cancel=()=>reader.cancel();
    const reader=batchReads<string,CurveShape|string>({maximum:curvesPerRead,current:()=>started===generation,
      read:curves=>readCurveShapes(options.api,{snapshotId:market.snapshotId,context:market.navigation.context??undefined},curves),
      active:reading=>{if(reading)shapeReaders.add(cancel);else shapeReaders.delete(cancel);}});
    return (widget:DashboardWidget):SharedShapes=>reader.get(configuredCurves([widget]));
  }

  // The body of one widget, reading the market now on screen; shapes come from the render's shared read. For a body that waits for a reply,
  // `shown` settles once it shows what it read, or why it could not.
  function draw(widget:DashboardWidget,market:DashboardMarket,shapes:()=>SharedShapes):Omit<Drawn,'content'|'readAt'>&{shown?:Promise<void>} {
    switch(widget.kind){
      case 'latest_levels':return levelsBody(widget.config,market,shapes());
      case 'price_chart':return chartBody(widget.config,market,shapes(),options.api);
      case 'positions':return positions.body(widget.config,market);
      case 'curve_browser':return curveBrowserBody(widget.id,market,options.api,options);
      case 'trades':return tradesBody(widget.id,market,options.api,{...options,zone:()=>options.market().zone});
      case 'flows':return tradesBody(widget.id,market,options.api,{...options,zone:()=>options.market().zone},widget.config.desk);
      case 'power_tools':return powerToolsBody(widget.config.items,options);
      case 'system_status':return systemStatusBody(widget.config.topics,options.market);
    }
  }

  function boardControls(widget:DashboardWidget){
    const name=kindName(widget.kind),controls=element('details','dashboard-arrange');
    controls.open=arranging.has(widget.id);
    controls.ontoggle=()=>{if(controls.open)arranging.add(widget.id);else arranging.delete(widget.id);};
    const group=element('div','dashboard-arrange-buttons');group.setAttribute('role','group');group.setAttribute('aria-label',`Arrange ${name}`);
    for(const {nudge,text,label} of nudges){
      const button=element('button','secondary dashboard-edit',text),box=nudged(widget.board,nudge);
      button.type='button';button.dataset.widget=widget.id;button.dataset.nudge=nudge;button.setAttribute('aria-label',`${label}: ${name}`);
      if(box)button.onclick=()=>{refocus={id:widget.id,nudge};void options.act(()=>save(moveOnBoard(layout!,widget.id,box)));};
      else button.dataset.bound='true';
      group.append(button);
    }
    controls.append(element('summary','','Arrange'),group);
    return controls;
  }

  // A widget that throws shows its own refusal in place of its body; the other widgets and the page are unaffected.
  function widgetElement(widget:DashboardWidget,body:HTMLElement):HTMLElement {
    const card=element('article','card dashboard-widget'),title=element('h3','',kindName(widget.kind)),actions=element('div','dashboard-widget-actions');card.dataset.widgetId=widget.id;
    const remove=element('button','secondary dashboard-edit','×');remove.type='button';remove.title='Remove widget';remove.setAttribute('aria-label',`Remove ${kindName(widget.kind)}`);
    remove.onclick=()=>void options.act(()=>save(removeWidget(layout!,widget.id)));
    if(layout!.arrangement==='morning'){
      const section=element('select','dashboard-edit');section.setAttribute('aria-label',`${kindName(widget.kind)} section`);
      for(const {section:value,label} of morningSections(layout!))section.add(new Option(label,value,false,value===widget.morning.section));
      section.onchange=()=>void options.act(()=>save(moveToSection(layout!,widget.id,section.value as Section,endOfSection(layout!,section.value as Section))));
      actions.append(section);
    }else if(layout!.arrangement==='board')actions.append(boardControls(widget));
    actions.append(remove);
    const header=element('div','card-heading dashboard-widget-heading'),name=element('div','dashboard-widget-name');
    name.append(element('span','dashboard-widget-icon',widgetInfo(widget.kind).icon),title);header.append(name,actions);card.append(header,body);
    return card;
  }
  // The height of every drawn body. A body drawn in its place keeps it until what it reads is shown, or refused.
  const drawnHeights=()=>new Map([...drawn].map(([id,{body}])=>[id,body.getBoundingClientRect().height]));
  // A refusal takes the place of what a body shows or waits for, and gives back the height kept for it.
  function refuse(body:HTMLElement,error:unknown){body.replaceChildren(refusalNote(error));body.style.minHeight='';}
  function render(heights?:ReadonlyMap<string,number>){
    const host=get('dashboard-widgets');
    releaseLayout();
    get('dashboard-conflict').hidden=!conflict;
    if(!layout){forget();host.replaceChildren();return;}
    for(const arrangement of ['board','morning','dock'] as const)get('dashboard-'+arrangement).setAttribute('aria-pressed',String(layout.arrangement===arrangement));
    // A card has another size in another arrangement than the one last drawn, so no height is kept from there.
    if(layout.arrangement!==arranged){heights=undefined;for(const {body} of drawn.values())body.style.minHeight='';arranged=layout.arrangement;}
    // A widget no longer on the layout, or whose content changed, is released; one unchanged keeps its drawn body.
    const contents=new Map(layout.widgets.map(w=>[w.id,JSON.stringify([w.kind,w.config])]));
    for(const [id,{content,dispose}] of drawn)if(contents.get(id)!==content){dispose?.();drawn.delete(id);}
    let market:DashboardMarket|undefined,shapes:ReturnType<typeof sharedShapes>|undefined;
    const bodies=new Map(layout.widgets.map(widget=>{
      const kept=drawn.get(widget.id);
      if(kept)return [widget.id,kept.body];
      const body=element('div','dashboard-deferred');body.append(element('p','muted','Scroll to load this widget.'));
      try{
        if(widget.kind==='power_tools'||widget.kind==='system_status'){
          const made:{body:HTMLElement;freshen?:()=>void}=widget.kind==='power_tools'?powerToolsBody(widget.config.items,options):systemStatusBody(widget.config.topics,options.market);
          body.replaceChildren(made.body);drawn.set(widget.id,{body,workspaceRefresh:made.freshen,content:contents.get(widget.id)!,readAt:'workspace'});return [widget.id,body];
        }
        const now=market??=options.market();
        let made:ReturnType<typeof draw>|undefined;
        body.style.minHeight=(heights?.get(widget.id)??0)+'px';
        const cancel=whenVisible(body,async()=>{
          try{
            made=draw(widget,now,()=>(shapes??=sharedShapes(now))(widget));body.replaceChildren(made.body);sync();
            // A widget withdrawn while it waited keeps its height.
            await made.shown;if(made.body.parentElement===body)body.style.minHeight='';
          }catch(error){refuse(body,error);}
        });
        drawn.set(widget.id,{content:contents.get(widget.id)!,readAt:readAt(now),body,
          freshen:current=>made?.freshen?.(current),dispose:()=>{cancel();made?.dispose?.();}});
      }catch(error){refuse(body,error);}
      return [widget.id,body];
    }));
    if(layout.widgets.length===0){const emptyState=element('div','dashboard-empty');const add=element('button','','Add your first widget');add.type='button';add.classList.add('dashboard-edit');add.onclick=()=>adding.open();emptyState.append(element('span','dashboard-empty-icon','▦'),element('h3','','No widgets configured'),element('p','','Add a widget to display markets, trades, delivery schedules or status.'),add);host.replaceChildren(emptyState);sync();return;}
    if(layout.arrangement==='board'){
      const grid=element('div','dashboard-board');
      for(const widget of layout.widgets){
        const card=widgetElement(widget,bodies.get(widget.id)!),{x,y,w,h}=widget.board;
        card.style.gridColumn=`${x+1} / span ${w}`;card.style.gridRow=`${y+1} / span ${h}`;grid.append(card);
        const handle=card.querySelector<HTMLElement>('.dashboard-widget-heading')!,resize=element('button','dashboard-resize dashboard-edit','⌟');resize.type='button';resize.setAttribute('aria-label',`Resize ${kindName(widget.kind)}`);resize.title='Drag to resize · arrow keys to adjust';card.append(resize);
        const commit=(box:typeof widget.board)=>void options.act(()=>save(moveOnBoard(layout!,widget.id,box)));
        gestures.add(boardPointer(grid,card,handle,widget.board,'move',editable,commit));gestures.add(boardPointer(grid,card,resize,widget.board,'resize',editable,commit));
        resize.onkeydown=event=>{const nudge=({ArrowLeft:'narrower',ArrowRight:'wider',ArrowUp:'shorter',ArrowDown:'taller'} as const)[event.key as 'ArrowLeft'];if(!nudge||!editable())return;event.preventDefault();const box=nudged(widget.board,nudge);if(box)commit(box);};
      }
      host.replaceChildren(grid);
    }else if(layout.arrangement==='dock'){
      const dockHost=element('div','dashboard-dock');dockHost.id='dashboard-dock-layout';host.replaceChildren(dockHost);
      dock=setupDock(dockHost,{tabs:layout.widgets.map(widget=>({id:widget.id,label:kindName(widget.kind),body:widgetElement(widget,bodies.get(widget.id)!)})),initial:dashboardDock(layout),rules:dashboardDockRules,narrow:()=>host.clientWidth<760,label:'Dashboard widgets',maximizable:true,editable,
        changed:next=>{if(editable())void options.act(()=>save(saveDock(layout!,next)));}});
    }else host.replaceChildren(...morningSections(layout).map(({label,widgets})=>{
      const section=element('section','dashboard-section');
      section.append(element('h3','',label),...(widgets.length?widgets.map(w=>widgetElement(w,bodies.get(w.id)!)):[element('p','muted','Nothing in this section.')]));
      return section;
    }));
    sync();
  }
  function sync(){
    const readOnly=options.historical();
    get('dashboard-scope').textContent=readOnly?'Historical view · layout is read only.':layout?.arrangement==='dock'?'Drag tabs to dock, group or split. Drag dividers to resize.':layout?.arrangement==='morning'?'Choose a section in each widget’s header to organize your morning view.':'Drag a header to move a widget. Drag its corner to resize.';
    for(const control of document.querySelectorAll<HTMLButtonElement|HTMLSelectElement>('#dashboard-page .dashboard-edit'))control.disabled=!editable()||control.dataset.bound==='true';
    for(const id of ['dashboard-board','dashboard-morning','dashboard-dock'])get<HTMLButtonElement>(id).disabled=!editable()||!layout;
    get('dashboard-recovery').hidden=!pending.command;
    get<HTMLButtonElement>('dashboard-retry').disabled=readOnly||options.busy()||!pending.command;
    get<HTMLButtonElement>('dashboard-reload').disabled=options.busy();
    // A Board control keeps the keyboard focus across the save it made, once the controls can be used again.
    const target=refocus&&document.querySelector<HTMLButtonElement>(`#dashboard-widgets button[data-widget="${refocus.id}"][data-nudge="${refocus.nudge}"]`);
    if(target&&!target.disabled){target.focus();refocus=undefined;}
  }
  async function send(){
    const command=pending.command!,previouslyUncertain=pending.sending();
    try{
      const saved=await options.api<{version:string;layout:DashboardLayout}>(command.path,{...command.body,requestId:command.operationId});
      if(pending.command!==command)return;
      ({version,layout}=saved);pending.clear();conflict=false;
    }catch(error){
      if(pending.command!==command)return;
      pending.failed((error as {code?:string}).code,previouslyUncertain);
      if((error as {code?:string}).code!=='dashboard_layout_conflict')throw error;
      conflict=true;
    }
    render();
  }
  async function save(next:DashboardLayout){pending.begin('dashboard/layout',{layout:next,expectedVersion:version});try{await send();}catch(error){render();throw error;}}
  // The widgets drawn before are released and cleared before the layout is read, so a read that fails leaves none of their figures on the page.
  // Their space is held until that read settles, and each keeps its height until what it reads is shown: a page that became shorter would scroll
  // away from the widget a person is at, and a widget out of view is not read.
  async function load(){
    const host=get('dashboard-widgets'),space=host.getBoundingClientRect().height,heights=drawnHeights();
    forget();host.replaceChildren();host.style.minHeight=space+'px';
    const epoch=generation;
    try{
      const saved=await options.api<Stored>('dashboard/layout');
      if(epoch!==generation)return;
      pending.clear();conflict=false;version=saved.version;layout=saved.layout??empty;adding.refresh();render(heights);
    }finally{if(epoch===generation)host.style.minHeight='';}
  }
  const adding=setupAddWidget(get('dashboard-add'),{market:options.market,api:options.api,available:options.available,positions:positions.configurator(options.market),
    add:content=>options.act(()=>save(addWidget(layout!,newWidget(layout!,crypto.randomUUID(),content))))});
  const switchTo=(arrangement:Arrangement)=>()=>void options.act(()=>save(arrange(layout!,arrangement)));
  get('dashboard-board').onclick=switchTo('board');
  get('dashboard-morning').onclick=switchTo('morning');
  get('dashboard-dock').onclick=switchTo('dock');
  get('dashboard-reload').onclick=()=>void options.act(load);
  get('dashboard-retry').onclick=()=>void options.act(send);
  return {
    load,sync,
    // The live-correction refresh (D188): the widgets read again, and the add control offers the refreshed navigation. Only a live context calls it.
    async liveRefresh(){if(layout){const heights=drawnHeights();forget();adding.refresh();render(heights);}},
    // The close's badge changed after the widgets were drawn: each close footer read at the close and context now on screen states its
    // freshness again, with no read. A widget read at another close or context, or with no close to read at, is withdrawn: it says why, once,
    // in place of what it showed and keeps its height. It is left with no content of its own, so the next render draws it again.
    closeChanged(){
      for(const item of drawn.values())item.workspaceRefresh?.();
      let market:DashboardMarket|undefined,reason:unknown=Error('This widget was read at another close or context. Reload the dashboard.');
      try{market=options.market();}catch(error){reason=error;}
      const now=market&&readAt(market),heights=drawnHeights();
      for(const [id,{readAt:at,body,freshen,dispose}] of drawn){
        if(at==='workspace'||at==='withdrawn')continue;
        if(!market||at!==now){refuse(body,reason);body.style.minHeight=heights.get(id)+'px';dispose?.();drawn.set(id,{content:'',readAt:'withdrawn',body});continue;}
        try{freshen?.(market);}catch(error){refuse(body,error);}
      }
    },
    leave(){forget();get('dashboard-widgets').replaceChildren();},
    unconfirmed:()=>!!pending.command,
    reset(){forget();positions.reset();pending.clear();arranging.clear();refocus=undefined;version=null;layout=undefined;conflict=false;get('dashboard-widgets').replaceChildren();get('dashboard-conflict').hidden=true;},
  };
}
