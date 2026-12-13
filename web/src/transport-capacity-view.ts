import {setupDescribedOperations,type DescribedOperationsOptions} from './described-operations-view.js';
import {capacityCharts,renderCharts,disposeCharts,type CapacityInterval} from './transport-flow-charts.js';

type CapacityRead={capacityProfile?:CapacityInterval[];capacityUnit?:string};

/** Commercial capacity claims do not record physical flow, title or financial cash. */
export function setupTransportCapacity(root:HTMLElement,o:DescribedOperationsOptions){
 const host=document.createElement('section'),charts:HTMLElement[]=[];host.className='transport-insight';host.setAttribute('aria-label','Chosen against maximum capacity');
 let shown:CapacityRead|null=null;
 function draw(){
  disposeCharts(charts);host.replaceChildren();
  if(!shown?.capacityProfile)return;
  if(!shown.capacityProfile.length){host.append(Object.assign(document.createElement('p'),{className:'field-help',textContent:'No assessed capacity intervals for this entitlement at this business time.'}));return;}
  if(!shown.capacityUnit)throw Error('The capacity profile needs its exact quantity unit. Refresh.');
  charts.push(...renderCharts(host,capacityCharts(shown.capacityProfile,shown.capacityUnit,o.zone())));
 }
 const operations=setupDescribedOperations(root,{...o,inspected:value=>{o.inspected?.(value);shown=value as CapacityRead|null;draw();}},{kind:'transport',path:'gas/transport/capacity',scopeKey:'entitlementId',listKey:'entitlements',data:'transport-capacity',commandData:'transportCommand',storage:'openetrm.transport.capacity.request.',configurationPermission:'ConfigureGasServices',label:'Transport capacity',plural:'transport entitlements',configurationHeading:'Entitlement definitions',operationsHeading:'Chosen capacity claims',boundary:'Commercial entitlement and chosen capacity claims. This does not record physical transport, title, custody or cash.'});
 root.querySelector('[data-transport-capacity="inspection"]')!.before(host);
 return {...operations,refresh(){operations.refresh();draw();}};
}
