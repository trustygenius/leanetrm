import {cloneRead} from './read-references.js';
import {publicText} from './market-view.js';
import {scenarioShift,selectedVolSurfaceBump,volSurfaceShift,parseVolShockMode,isCurveVolTarget,type ScenarioTarget,type ScenarioShift,type AnyVolShockTarget,type VolSurfaceShockTarget,type CurveVolShockTarget,type VolSurfaceBump,type VolSurfaceShift,type VolSurfaceShockBasis} from './risk-scenarios.js';
import {node} from './risk-report-elements.js';
import type {JointRequest,JointCapabilities,RiskTolerance,JointDerivativeAxisRequest} from './joint-risk.js';

type SelectedShift={targetId:string;label:string;unit:string;shift:ScenarioShift};
type SelectedVolShift={targetId:string;subScopeId:string;basis:VolSurfaceShockBasis;parameter?:string;label:string;unit:string;shift:VolSurfaceShift};
type SelectedVolAxis={targetId:string;subScopeId:string;basis:VolSurfaceShockBasis;parameter?:string;label:string;unit:string;bump:VolSurfaceBump};
type SelectedJointAxis={id:string;target:SelectedShift;volTarget?:undefined}|{id:string;volTarget:SelectedVolAxis;target?:undefined};
export type JointChoices={fields:Record<string,string>;staged:SelectedShift[];stagedVol?:SelectedVolShift[];scenarios:{id:string;label:string;shifts:SelectedShift[];volShifts?:SelectedVolShift[]}[];axes:SelectedJointAxis[];mixed:{id:string;firstAxis:string;secondAxis:string}[]};
const empty=():JointChoices=>({fields:{'price-settings':'configured'},staged:[],stagedVol:[],scenarios:[],axes:[],mixed:[]});
const volBasisUnit=(basis:VolSurfaceShockBasis,specLabel?:string)=>basis==='model_parameter'?(specLabel??'parameter unit'):basis==='relative'?'relative vol':'annualized vol';
function volSubScopeChoices(target:AnyVolShockTarget|undefined):{label:string;emptyText:string;options:{id:string;label:string}[]}|null{
 if(!target)return null;
 if(isCurveVolTarget(target)){
  if(!target.buckets?.length)return null;
  return {label:'Delivery month scope',emptyText:'Whole curve (all active months)',
   options:target.buckets.map(b=>({id:b.id,label:publicText(`${b.label} (${b.activeInputCount} ${b.activeInputCount===1?'input':'inputs'})`)}))};
 }
 if(!target.slices?.length)return null;
 return {label:'Expiry slice scope',emptyText:'Whole surface (all active expiries)',
  options:target.slices.map(s=>({id:s.id,label:publicText(`${s.label} (${s.activeSeriesCount} series${s.fitted?'':' · unfitted'})`)}))};
}
function volModeChoices(target:AnyVolShockTarget|undefined,subScopeId:string,isStress:boolean):{id:string;label:string;disabled?:boolean}[]{
 const base:{id:string;label:string;disabled?:boolean}[]=isStress
  ?[{id:'absolute',label:'Absolute (add vol points)'},{id:'relative',label:'Relative (multiply vol by 1 + shift)'}]
  :[{id:'absolute',label:'Absolute (annualized vol · vega/volga)'},{id:'relative',label:'Relative (% of vol · relative vega/volga)'}];
 if(!target||isCurveVolTarget(target))return base;
 const slice=subScopeId?target.slices?.find(s=>s.id===subScopeId):undefined;
 const canModelParam=slice?slice.fitted:target.allActiveSlicesFitted!==false;
 for(const p of target.modelParameters??[]){
  base.push({id:`param:${p.name}`,label:publicText(isStress?`Model · ${p.label} (add to parent)`:`Model · ${p.label} (${p.measureLabel})`),disabled:!canModelParam});
 }
 return base;
}
function volStillOffered(volById:Map<string,AnyVolShockTarget>,item:{targetId:string;subScopeId:string;basis:VolSurfaceShockBasis;parameter?:string}):boolean{
 const t=volById.get(item.targetId);if(!t)return false;
 if(isCurveVolTarget(t)){
  if(item.basis==='model_parameter')return false;
  return !item.subScopeId||t.buckets.some(b=>b.id===item.subScopeId);
 }
 const slice=item.subScopeId?t.slices?.find(s=>s.id===item.subScopeId):undefined;
 if(item.subScopeId&&!slice)return false;
 if(item.basis==='model_parameter'){
  if(slice?!slice.fitted:t.allActiveSlicesFitted===false)return false;
  if(!item.parameter||!t.modelParameters?.some(p=>p.name===item.parameter))return false;
 }
 return true;
}
/** Builds explicit transport from user choices. Target resolution and every numerical decision remain in the backend. */
export function setupJointEditor(host:HTMLFieldSetElement,changed:(event:Event)=>void,act:(work:()=>Promise<void>)=>Promise<void>){
 let state=empty(),targets:ScenarioTarget[]=[],volTargets:AnyVolShockTarget[]=[],caps:JointCapabilities|undefined,mode:'scenarios'|'derivatives'|undefined;
 const value=(key:string)=>state.fields[key]??'';
 const set=(key:string,next:string,event:Event)=>{state.fields[key]=next;changed(event);};
 const button=(text:string,id:string,action:()=>void)=>{const b=node('button',text);b.id=host.id+'-'+id;b.type='button';b.className='secondary';b.onclick=event=>void act(async()=>{action();changed(event);draw();});return b;};
 function input(parent:HTMLElement,key:string,label:string,required=false,type='text'){
  const field=node('label',label),control=node('input');control.id=host.id+'-'+key;control.type=type;control.value=value(key);control.required=required;control.maxLength=key==='label'?160:128;
  if(type==='text')control.autocomplete='off';control.oninput=event=>set(key,control.value,event);field.append(control);parent.append(field);return control;
 }
 function select(parent:HTMLElement,key:string,label:string,choices:{id:string;label:string;disabled?:boolean}[],refresh=false,emptyLabel='Choose…'){
  const field=node('label',label),control=node('select');control.id=host.id+'-'+key;
  control.append(new Option(emptyLabel,''),...choices.map(c=>{const o=new Option(c.label,c.id);if(c.disabled)o.disabled=true;return o;}));
  control.value=choices.some(c=>c.id===value(key)&&!c.disabled)?value(key):'';
  if(control.value!==value(key))state.fields[key]=control.value;
  control.onchange=event=>{set(key,control.value,event);if(refresh)draw();};field.append(control);parent.append(field);return control;
 }
 function chosenShift(sizeKey:string,convention:string):SelectedShift{
  const target=targets.find(t=>t.id===value('factor')),size=value(sizeKey).trim();
  if(!target||!size)throw Error('Choose a current target and enter its explicit signed shift or positive bump.');
  return {targetId:target.id,label:target.label,unit:target.unit,shift:scenarioShift(target,size,convention,{from:value('from'),to:value('to')})};
 }
 function chosenVolShift():SelectedVolShift{
  const target=volTargets.find(t=>t.id===value('vol-target'));
  const subScopeId=value('vol-scope');
  const shift=volSurfaceShift(target,value('vol-basis'),value('vol-shift'),caps?.volatilityStressConventions,subScopeId||undefined);
  const parsed=parseVolShockMode(value('vol-basis'),target)!;
  const subLabel=subScopeId?(isCurveVolTarget(target!)?target!.buckets.find(b=>b.id===subScopeId)?.label:target!.slices?.find(s=>s.id===subScopeId)?.label):undefined;
  const label=`${target!.label}${subLabel?` · ${subLabel}`:''}${parsed.spec?` · ${parsed.spec.label}`:''}`;
  return {targetId:target!.id,subScopeId,basis:parsed.basis,parameter:parsed.parameter,label,unit:volBasisUnit(parsed.basis,parsed.spec?.unitLabelSuffix),shift};
 }
 function chosenVolAxis():SelectedVolAxis{
  const target=volTargets.find(t=>t.id===value('vol-target'));
  const subScopeId=value('vol-scope');
  const bump=selectedVolSurfaceBump(target,value('vol-basis'),value('vol-bump'),caps?.volatilityBumpConventions,subScopeId||undefined);
  const parsed=parseVolShockMode(value('vol-basis'),target)!;
  const subLabel=subScopeId?(isCurveVolTarget(target!)?target!.buckets.find(b=>b.id===subScopeId)?.label:target!.slices?.find(s=>s.id===subScopeId)?.label):undefined;
  const label=`${target!.label}${subLabel?` · ${subLabel}`:''}${parsed.spec?` · ${parsed.spec.label}`:''}`;
  return {targetId:target!.id,subScopeId,basis:parsed.basis,parameter:parsed.parameter,label,unit:volBasisUnit(parsed.basis,parsed.spec?.unitLabelSuffix),bump};
 }
 function tolerance(kind:string):RiskTolerance{
  const absolute=value(kind+'-absolute').trim(),relative=value(kind+'-relative').trim();
  if(!absolute||!relative)throw Error('Enter both absolute and relative tolerances for every requested derivative type. Zero is an explicit choice.');
  return {absolute,relative};
 }
 function renderVolPicker(isStress:boolean){
  const selectedVol=volTargets.find(t=>t.id===value('vol-target'));
  const volFields=node('div');volFields.className='joint-risk-fields';host.append(volFields);
  select(volFields,'vol-target','Volatility surface or curve',volTargets.map(t=>({id:t.id,label:publicText(t.label)})),true,'Choose a volatility target…');
  const scopeInfo=volSubScopeChoices(selectedVol);
  if(scopeInfo)select(volFields,'vol-scope',scopeInfo.label,scopeInfo.options,true,scopeInfo.emptyText);
  else state.fields['vol-scope']='';
  select(volFields,'vol-basis',isStress?'Volatility shift convention':'Volatility shock kind',volModeChoices(selectedVol,value('vol-scope'),isStress),false,'Choose convention…');
  input(volFields,isStress?'vol-shift':'vol-bump',isStress?'Signed volatility shift':'Advanced volatility override (blank uses configured settings)');
  if(!isStress)volFields.append(button('Reset to configured','reset-volatility',()=>{state.fields['vol-bump']='';state.fields['vol-basis']=selectedVol?.shockDefault?.basis??'absolute';}));
 }
 function draw(){
  host.replaceChildren();if(!mode)return;
  const hasVol=volTargets.length>0;
  const heading=node('legend',mode==='scenarios'?'Named joint scenarios':hasVol?'Selected Greeks and cross-sensitivities':'Selected Greeks and cross-gamma');host.append(heading);
  if(!caps){host.append(node('p','Joint risk is unavailable in this catalog. Refresh the selected financial context.'));return;}
  const named=mode==='scenarios',parameters=node('div');parameters.className='joint-risk-fields';host.append(parameters);
  if(named){input(parameters,'name','Scenario set name / identifier',true);input(parameters,'version','Scenario set version',true);}
  else{
   const policies=node('div');policies.className='joint-risk-fields';
   host.append(node('p',hasVol
    ?'Each price or volatility axis produces first-order (Delta / Vega) and second-order (Gamma / Volga) sensitivities at half, nominal and double its effective bump. Select mixed pairs (Cross-gamma, Vanna, Cross-volga) explicitly below.'
    :'Each axis produces delta and diagonal gamma at half, nominal and double its effective bump. Select cross-gamma pairs explicitly below.'),policies);
   for(const kind of ['delta','gamma','mixed']){
    const label=hasVol
     ?(kind==='mixed'?'Cross-sensitivity':kind==='gamma'?'Second-order (Gamma / Volga)':'First-order (Delta / Vega)')
     :(kind==='mixed'?'Cross-gamma':kind==='gamma'?'Diagonal gamma':'Delta');
    input(policies,kind+'-absolute',label+' · absolute tolerance',kind!=='mixed'||state.mixed.length>0);
    input(policies,kind+'-relative',label+' · relative tolerance',kind!=='mixed'||state.mixed.length>0);
   }
   host.append(node('p','Absolute tolerances apply in each reported native sensitivity unit. Relative tolerances are dimensionless. Enter every policy explicitly.'));
  }
  const targetFields=node('div');targetFields.className='joint-risk-fields';host.append(targetFields);
  select(targetFields,'factor','Scenario target',targets.map(t=>({id:t.id,label:`${t.label} · ${t.unit}`})),true);
  if(targets.find(t=>t.id===value('factor'))?.kind==='delivery_bucket'){input(targetFields,'from','Delivery start',false,'date');input(targetFields,'to','Delivery end · exclusive',false,'date');}
  if(named){
   const stagedVol=state.stagedVol??[];
   input(targetFields,'shift','Signed absolute shift');host.append(button('Add shift to this scenario','add-shift',()=>{
    if(state.staged.length+stagedVol.length>=caps!.maxShifts)throw Error(`A scenario accepts at most ${caps!.maxShifts} shifts.`);
    state.staged.push(chosenShift('shift',caps!.shiftConvention));state.fields.shift='';
   }));
   if(hasVol&&caps.volatilityStressConventions){
    renderVolPicker(true);
    host.append(button('Add volatility shift to this scenario','add-vol-shift',()=>{
     if(state.staged.length+(state.stagedVol?.length??0)>=caps!.maxShifts)throw Error(`A scenario accepts at most ${caps!.maxShifts} shifts.`);
     state.stagedVol=[...(state.stagedVol??[]),chosenVolShift()];state.fields['vol-shift']='';
    }));
   }
   const staged=node('ol');
   state.staged.forEach((s,index)=>{const row=node('li',`${s.label} · ${s.shift.size} ${s.unit} `);row.append(button('Remove','remove-shift-'+index,()=>{state.staged.splice(index,1);}));staged.append(row);});
   (state.stagedVol??[]).forEach((s,index)=>{const row=node('li',`${publicText(s.label)} · ${s.shift.size} (${s.unit}) `);row.append(button('Remove','remove-vol-shift-'+index,()=>{state.stagedVol?.splice(index,1);}));staged.append(row);});
   host.append(staged);
   input(host,'label','Scenario label');host.append(button('Add named scenario to set','add-scenario',()=>{
    const volList=state.stagedVol??[];
    if(!value('label').trim()||(!state.staged.length&&!volList.length))throw Error('Enter a scenario label and add at least one shift.');
    if(state.scenarios.length>=caps!.maxScenarios)throw Error(`A set accepts at most ${caps!.maxScenarios} named scenarios.`);
    state.scenarios.push({id:crypto.randomUUID(),label:value('label').trim(),shifts:cloneRead(state.staged),...(volList.length?{volShifts:cloneRead(volList)}:{})});
    state.staged=[];state.stagedVol=[];state.fields.label='';
   }),button('Clear staged scenario','clear-staged',()=>{state.staged=[];state.stagedVol=[];state.fields.label='';state.fields.shift='';state.fields['vol-shift']='';}));
   const list=node('ol');list.className='joint-risk-list';state.scenarios.forEach((s,index)=>{
    const row=node('li');
    const summary=[...s.shifts.map(x=>`${x.label}: ${x.shift.size} ${x.unit}`),...(s.volShifts??[]).map(x=>`${publicText(x.label)}: ${x.shift.size} (${x.unit})`)].join('; ');
    row.append(node('strong',s.label),node('p',summary),button('Remove scenario','remove-scenario-'+index,()=>{state.scenarios.splice(index,1);}));
    list.append(row);
   });host.append(list,node('p',`${state.scenarios.length} scenarios in this set. Each branches independently from the selected parent; no probability is assigned.`));
  }else{
   select(targetFields,'price-settings','Price risk settings',[{id:'configured',label:'Configured curve settings with explicit overrides'},{id:'explicit',label:'Explicit legacy bumps'}],true);
   input(targetFields,'bump',value('price-settings')==='configured'?'Advanced absolute override (optional)':'Positive absolute bump');host.append(button('Add sensitivity axis','add-axis',()=>{
    if(state.axes.length>=caps!.maxAxes)throw Error(`Select at most ${caps!.maxAxes} sensitivity axes.`);
    let target:SelectedShift;
    if(value('price-settings')==='configured'&&!value('bump').trim()){
     const offered=targets.find(t=>t.id===value('factor'));
     if(!offered||offered.shockDefault?.status!=='configured'||!offered.shockDefault.size)throw Error('Configure this factor’s curve settings or enter a complete absolute override.');
     target={targetId:offered.id,label:offered.label,unit:offered.unit,
      shift:{...scenarioShift(offered,offered.shockDefault.size,caps!.bumpConvention,{from:value('from'),to:value('to')}),size:''}};
    }else target=chosenShift('bump',caps!.bumpConvention);
    state.axes.push({id:crypto.randomUUID(),target});state.fields.bump='';
   }));
   if(hasVol&&caps.volatilityBumpConventions){
    renderVolPicker(false);
    host.append(button('Add volatility sensitivity axis','add-vol-axis',()=>{
     if(state.axes.length>=caps!.maxAxes)throw Error(`Select at most ${caps!.maxAxes} sensitivity axes.`);
     state.axes.push({id:crypto.randomUUID(),volTarget:chosenVolAxis()});state.fields['vol-bump']='';
    }));
   }
   const axes=node('ol');axes.className='joint-risk-list';state.axes.forEach((axis,index)=>{
    const text=axis.volTarget
     ?`${publicText(axis.volTarget.label)} · ${axis.volTarget.bump.settings?.selection==='configured'?'Configured risk settings':`Override ±${axis.volTarget.bump.size} (${axis.volTarget.unit})`} `
     :`${axis.target.label} · ${axis.target.shift.size?'±'+axis.target.shift.size+' '+axis.target.unit+' · explicit override':'configured curve setting'} `;
    const row=node('li',text);
    if(axis.target)row.append(button('Reset to configured','reset-axis-'+index,()=>{state.fields['price-settings']='configured';axis.target!.shift.size='';}));
    row.append(button('Remove axis and its pairs','remove-axis-'+index,()=>{state.axes.splice(index,1);state.mixed=state.mixed.filter(p=>p.firstAxis!==axis.id&&p.secondAxis!==axis.id);}));
    axes.append(row);
   });host.append(axes);
   const pairs=node('div');pairs.className='joint-risk-fields';
   const choices=state.axes.map(a=>({id:a.id,label:a.volTarget?publicText(a.volTarget.label):a.target.label}));
   select(pairs,'first','First axis',choices);select(pairs,'second','Second axis',choices);
   host.append(pairs,button(hasVol?'Add mixed sensitivity pair':'Add cross-gamma pair','add-pair',()=>{
    const first=value('first'),second=value('second');
    if(!state.axes.some(a=>a.id===first)||!state.axes.some(a=>a.id===second)||first===second)throw Error('Choose two distinct current sensitivity axes.');
    if(state.mixed.length>=caps!.maxMixed)throw Error(`Select at most ${caps!.maxMixed} mixed pairs.`);
    if(state.mixed.some(p=>p.firstAxis===first&&p.secondAxis===second||p.firstAxis===second&&p.secondAxis===first))throw Error('This unordered pair is already selected.');
    state.mixed.push({id:crypto.randomUUID(),firstAxis:first,secondAxis:second});
   }));
   const list=node('ol');state.mixed.forEach((pair,index)=>{const row=node('li',`${choices.find(a=>a.id===pair.firstAxis)?.label} × ${choices.find(a=>a.id===pair.secondAxis)?.label} `);row.append(button('Remove pair','remove-pair-'+index,()=>{state.mixed.splice(index,1);}));list.append(row);});host.append(list);
  }
 }
 function request():JointRequest{
  if(!caps||!mode)throw Error('Choose an available joint report and refresh its catalog.');
  const offered=new Set(targets.map(t=>t.id)),volById=new Map(volTargets.map(t=>[t.id,t]));
  const selectedPrice=mode==='scenarios'?state.scenarios.flatMap(s=>s.shifts):state.axes.flatMap(a=>a.target?[a.target]:[]);
  const selectedVol=mode==='scenarios'?state.scenarios.flatMap(s=>s.volShifts??[]):state.axes.flatMap(a=>a.volTarget?[a.volTarget]:[]);
  if(selectedPrice.some(s=>!offered.has(s.targetId))||selectedVol.some(v=>!volStillOffered(volById,v)))
   throw Error('A selected joint target is no longer available. Remove or reselect it before running.');
  if(mode==='scenarios'){
   if(!value('name').trim()||!value('version').trim()||!state.scenarios.length)throw Error('Name and version the set, then add at least one named scenario.');
   if(state.staged.length||(state.stagedVol?.length??0)||value('label').trim()||value('shift').trim()||value('vol-shift').trim())
    throw Error('Add the staged scenario to the set, or clear it before running.');
   return {convention:caps.convention,scenarios:{id:value('name').trim(),version:value('version').trim(),convention:caps.scenarioConvention,
    scenarios:state.scenarios.map(s=>({id:s.id,label:s.label,shifts:s.shifts.map(x=>cloneRead(x.shift)),
     ...(s.volShifts?.length?{surfaceVolatility:s.volShifts.map(x=>cloneRead(x.shift))}:{})}))},derivatives:null};
  }
  if(!state.axes.length)throw Error('Add at least one sensitivity axis.');
  if(value('bump').trim()||value('vol-bump').trim())throw Error('Add or clear the staged axis before running.');
  const deltaTol=tolerance('delta'),gammaTol=tolerance('gamma');
  const axes:JointDerivativeAxisRequest[]=state.axes.map(a=>a.volTarget
   ?{id:a.id,volatilityBump:cloneRead(a.volTarget.bump),deltaTolerance:deltaTol,gammaTolerance:gammaTol}
   :{id:a.id,bump:{...cloneRead(a.target.shift),size:value('price-settings')==='configured'?'':a.target.shift.size},deltaTolerance:deltaTol,gammaTolerance:gammaTol});
  return {convention:caps.convention,scenarios:null,derivatives:{convention:caps.derivativeConvention,axes,
   mixed:state.mixed.map(p=>({...p,tolerance:tolerance('mixed')}))}};
 }
 return {show(next:typeof mode){mode=next;host.hidden=host.disabled=!mode;draw();},reset(){state=empty();targets=[];volTargets=[];caps=undefined;draw();},
  load(next:JointCapabilities|undefined,offered:ScenarioTarget[],offeredVol:VolSurfaceShockTarget[]=[],offeredCurveVol:CurveVolShockTarget[]=[]){
   caps=next?.convention==='portfolio_joint_risk_v1'?next:undefined;targets=offered;volTargets=[...offeredVol,...offeredCurveVol];draw();
  },
  priceSettings:()=>mode==='derivatives'&&value('price-settings')==='configured'&&state.axes.some(a=>a.target)?
   {version:'configured_curve_risk_v1',overrides:state.axes.flatMap(a=>a.target?.shift.size?[cloneRead(a.target.shift)]:[])}:undefined,
  choices:()=>cloneRead(state),put(kept:JointChoices){state=cloneRead(kept);state.fields['price-settings']??='explicit';if(!state.stagedVol)state.stagedVol=[];draw();},request};
}
