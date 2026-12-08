import {hostProductModules} from './host-modules.js';
// Product editors share the desk's panel without duplicating their forms,
// native requests or recovery state. Each editor owns its product rules.
export type TicketProduct=string;
const products:readonly string[]=Object.freeze(['fx','gas','gas-locations','transport','park-loan','crude','lng','options','storage',...hostProductModules.ticketKeys]);
/** An unsaved ticket's adapter for the assistant's walkthrough: the control a field's fill is shown on, the fill itself, and a count that
 *  changes whenever the ticket does. A fill sets what the person could set; it sends no request and commits nothing. */
export type TicketFills={presentationField:(key:string)=>HTMLElement;presentationFill:(key:string,value:string)=>HTMLElement;presentationRevision:()=>number};
export type ProductSelection={bindingId:string;revision:number};
export type ProductEditor={root:HTMLElement;begin:()=>Promise<void>;inspect:(trade:string,selection?:ProductSelection)=>Promise<void>;reset:()=>void;
 unsaved:()=>boolean;pending:()=>boolean;sync:()=>void};
export function productTickets(editors:Record<string,ProductEditor>){
 const homes=new Map<TicketProduct,Comment>();
 for(const product of products){
  if(!Object.hasOwn(editors,product))throw Error(`Missing product ticket editor '${product}'.`);
  const home=document.createComment(`${product} editor home`);editors[product].root.before(home);homes.set(product,home);
 }
 let active:TicketProduct|undefined,activeTrade:string|undefined;
 function detach(){
  if(!active)return;const product=active;active=undefined;activeTrade=undefined;const editor=editors[product];
  editor.reset();editor.root.classList.remove('embedded-trade','inspect-trade');editor.root.hidden=true;homes.get(product)!.after(editor.root);
 }
 return{
  async open(product:TicketProduct,host:HTMLElement,trade?:string,selection?:ProductSelection){
   detach();const editor=editors[product];if(!editor)throw Error(`Unknown product ticket '${product}'.`);active=product;activeTrade=trade;host.replaceChildren(editor.root);editor.root.hidden=false;
   editor.root.classList.add('embedded-trade');editor.root.classList.toggle('inspect-trade',trade!==undefined);
   try{if(trade)await editor.inspect(trade,selection);else await editor.begin();}
   catch(error){detach();throw error;}
  },
  detach,active:()=>active,trade:()=>activeTrade,
  unsaved:()=>active!==undefined&&editors[active].unsaved(),
  pending:()=>products.filter(p=>editors[p].pending()),
  sync:()=>{if(active)editors[active].sync();},
 };
}
export type ProductTickets=ReturnType<typeof productTickets>;
