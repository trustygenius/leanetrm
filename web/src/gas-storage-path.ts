import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {renderRegularTable} from './regular-table.js';

export type StoragePathDay={gasDay:string;injection:string;withdrawal:string;opening:string;closing:string;band:number;
 injectionFuel:string;withdrawalFuel:string;openingExact:string;closingExact:string};
export type StorageDayPrice={gasDay:string;injectionCost:string;withdrawalValue:string};
export type StorageProposal={implementation:string;inventoryStep:string;objective:string;objectiveBasis:string;presentValue:string;currency:string;
 inTerm?:boolean;planConvention?:string;actualsId?:string|null;actualsRevision?:number|null;completedDayCount?:number;inProgressDayCount?:number;
 firstForwardGasDay?:string|null;reconciledOpeningInventory?:string|null;reconciledOpeningInventoryExact?:string|null;
 path:StoragePathDay[];prices:StorageDayPrice[]};
export const storageSearchNames:Readonly<Record<string,string>>={
 gas_storage_inventory_lattice_search_v1:'Original exact inventory search',
 gas_storage_inventory_range_search_v2:'Exact inventory search for annual terms'};

/** Exact backend daily rows, paged and filterable, with the selected day's details. */
export function storagePathTable(host:HTMLElement,key:string,days:StoragePathDay[],unit:string){
 const rows=document.createElement('div'),detail=document.createElement('div');host.append(rows,detail);
 const headers=['Gas day',`Opening · ${unit}`,`Injection · ${unit}`,`Withdrawal · ${unit}`,`Closing · ${unit}`,'Ratchet band'];
 let layout=emptyGridLayout();
 const grid=renderDataGrid(rows,key,'daily-storage-path',headers,days.map(d=>[d.gasDay,d.opening,d.injection,d.withdrawal,d.closing,String(d.band+1)]),[1,2,3,4,5],()=>false,
  {keys:['day','opening','injection','withdrawal','closing','band'],rowKeys:days.map(d=>d.gasDay),layout,onLayout:value=>layout=value,pageSize:31,
   onRowOpen:index=>storageDayDetail(detail,key+'-detail',days[index])});
 return()=>{grid.destroy();host.replaceChildren();};
}

/** One gas day's exact backend path fields. */
export function storageDayDetail(host:HTMLElement,key:string,d:StoragePathDay){
 renderRegularTable(host,key,d.gasDay,['Daily field','Value'],[
  ['Gas day',d.gasDay],['Opening inventory, exact',d.openingExact],['Injection',d.injection],['Injection fuel',d.injectionFuel],
  ['Withdrawal',d.withdrawal],['Withdrawal fuel',d.withdrawalFuel],['Closing inventory, exact',d.closingExact]],[],()=>false);
}
