import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

// The unsaved option ticket's adapter for the assistant's walkthrough, drawn in a real browser over a synthetic catalog. No
// application runtime, account or database is attached.
const mount=`
 const {setupOptionTicket}=await import('/futures-option-view.js');
 const party={id:'synthetic-party',revision:1,code:'synthetic',name:'Synthetic party'};
 const listed=(series,right,strike,definition='definition-a')=>({definitionRevisionId:definition,series,product:'synthetic_option',name:'Synthetic_option',exchange:{code:'synthetic_exchange',name:'Synthetic exchange'},
  commodity:{code:'gas',name:'Gas'},underlyingSeries:'synthetic_future',right,strike,expiryAt:'2026-12-01T20:30:00Z',
  settlementPrice:'0.2',currency:'USD',multiplier:'1000',premiumTick:'0.01',minimumPremium:'0',maximumPremium:'100',exerciseStyle:'American',contraryInstructionsAllowed:false});
 const catalog={options:[listed('Call 3','call','3'),listed('Put 3','put','3'),listed('Twice','call','4'),listed('Twice','call','4','definition-b')],
  underlyings:['definition-a','definition-b'].map(definitionRevisionId=>({definitionRevisionId,series:'synthetic_future',name:'Synthetic future',deliveryFrom:'2026-12-01',deliveryTo:'2027-01-01'})),
  books:[{id:'synthetic-book',name:'Synthetic book',portfolio:'Synthetic portfolio'}],bookingActor:party,legalEntities:[party],counterparties:[party],canBook:true};
 const sent=[],events=[];
 const api=async(path,body)=>{sent.push(path);if(path==='options/catalog')return catalog;throw new TypeError('Synthetic lost response');};
 const ticket=setupOptionTicket({api,source:()=>({snapshotId:'synthetic-close'}),historical:()=>false,actor:()=>'synthetic-trader',instant:String,zone:()=>'UTC',onBooked:async()=>{},surface:()=>{},unsavedChanged:()=>{}});
 await ticket.begin();
 for(const kind of ['input','change','submit'])document.querySelector('#option-page form').addEventListener(kind,()=>events.push(kind));
 const value=id=>document.getElementById('option-'+id).value;
 const refusal=work=>{try{work();return null;}catch(error){return error.message;}};
`;
const browser=(name,body,expected)=>test(name,{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"><div id="option-page"></div></div>',async evaluate=>{
 assert.deepEqual(await evaluate(`(async()=>{${mount}${body}})()`),expected);
}));

browser('stated terms fill the listed series and the execution terms, and nothing else: no event, no request, no book or party',`
 const before=ticket.presentationRevision();
 const shown=[['option.series','Call 3'],['option.side','buy'],['option.lots','2'],['option.premium','0.25'],['option.premiumPaymentDate','2026-10-23'],['option.premiumStyle','premium_paid_up_front']]
  .map(([field,stated])=>ticket.presentationField(field)===ticket.presentationFill(field,stated)&&ticket.presentationField(field).id);
 const fact=label=>[...document.querySelectorAll('#option-page .option-fact')].find(row=>row.querySelector('.option-fact-label').textContent===label).querySelector('.option-fact-value').textContent;
 return {shown,series:['exchange','commodity','underlying','right','strike'].map(value),picked:fact('Series')!=='—',execution:['side','lots','premium','premium-date','premium-style'].map(value),
  untouched:['book','legal-entity','counterparty','clearing-broker','memo'].map(value),unsaved:ticket.unsaved(),revised:ticket.presentationRevision()>before,events,sent};
`,{shown:['option-exchange','option-side','option-lots','option-premium','option-premium-date','option-premium-style'],series:['synthetic_exchange','gas','synthetic_future','call','3'],picked:true,
 execution:['buy','2','0.25','2026-10-23','premium_paid_up_front'],untouched:['','','','',''],unsaved:true,revised:true,events:[],sent:['options/catalog']});

browser('a series the close does not list, or lists twice, a choice the ticket does not offer and a field it does not have are refused and change nothing',`
 const refused=[['option.series','Call 9'],['option.series','Twice'],['option.side','hold'],['option.premiumStyle','futures_style_margin'],['option.premiumPaymentDate','soon'],['option.book','synthetic-book'],['ticket.lots','2']]
  .map(([field,stated])=>refusal(()=>ticket.presentationFill(field,stated)));
 return {refused,series:['exchange','commodity','underlying','right','strike'].map(value),execution:['side','lots','premium','premium-date','premium-style'].map(value),book:value('book'),unsaved:ticket.unsaved(),sent};
`,{refused:['Call 9 is not listed at this close.','The option catalog lists Twice more than once.','This choice is not offered by the option ticket.','This choice is not offered by the option ticket.',
  'The option ticket does not accept this value.','The option ticket field is unavailable.','The option ticket field is unavailable.'],
 series:['','','','',''],execution:['','','','',''],book:'',unsaved:false,sent:['options/catalog']});

browser('a ticket whose booking awaits its outcome takes no fill',`
 for(const [id,stated] of [['exchange','synthetic_exchange'],['commodity','gas'],['underlying','synthetic_future'],['right','call'],['strike','3']]){
  const control=document.getElementById('option-'+id);control.value=stated;control.dispatchEvent(new Event('change',{bubbles:true}));
 }
 for(const id of ['book','legal-entity','counterparty','clearing-broker'])document.getElementById('option-'+id).selectedIndex=1;
 for(const [id,stated] of [['side','buy'],['lots','2'],['premium','0.2'],['premium-date','2026-11-02'],['premium-style','premium_paid_up_front']])document.getElementById('option-'+id).value=stated;
 document.querySelector('#option-page form').requestSubmit();await new Promise(resolve=>setTimeout(resolve,0));
 return {refused:refusal(()=>ticket.presentationFill('option.lots','5')),lots:value('lots'),booked:sent.filter(path=>path==='options/book').length};
`,{refused:'The unsaved option ticket is unavailable.',lots:'2',booked:1});
