import {setupDescribedOperations,type DescribedOperationsOptions} from './described-operations-view.js';
import {renderRouteDiagram,type RouteDiagram} from './transport-flow-charts.js';

/** Retained chosen routes refer to exact native capacity claims. */
export function setupTransportRoutes(root:HTMLElement,o:DescribedOperationsOptions){
 const host=document.createElement('div');host.className='transport-insight';
 const operations=setupDescribedOperations(root,{...o,inspected:value=>{o.inspected?.(value);host.replaceChildren();const diagram=(value as {routeDiagram?:RouteDiagram|null}|null)?.routeDiagram;if(diagram)renderRouteDiagram(host,diagram);}},{kind:'route',path:'gas/transport/routes',scopeKey:'routeId',listKey:'routes',data:'transport-routes',commandData:'routeCommand',storage:'openetrm.transport.routes.request.',configurationPermission:'ConfigureGasServices',label:'Transport route plans',plural:'transport routes',configurationHeading:'Route definitions',operationsHeading:'Chosen route plans',boundary:'Manually selected routes over existing capacity claims. Nominations, measured transport, title, custody and cash remain separate.'});
 root.querySelector('[data-transport-routes="inspection"]')!.before(host);
 return operations;
}
