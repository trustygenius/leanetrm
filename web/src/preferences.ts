import type {ContractDisplaySelection} from './contract-display.js';
import {defaultContractDisplay,readContractDisplay} from './contract-display.js';
import {navigationGroups} from './navigation-groups.js';
// The view a person opens to: the assistant over the whole workspace, or the workspace. Absent until they choose one.
export type AssistantView='ask'|'traditional';
// market is the Market filter's commodity code, or null for All markets.
export type Preferences={version:1;contractDisplay:ContractDisplaySelection;timeZone:string;browseBy:'commodity'|'marketType';market:string|null;marketType:'all'|'futures'|'forwards'|'rates';tab:'prices'|'inputs'|'dependencies';sidebarCollapsed:boolean;libraryCollapsed:boolean;assistantHidden:boolean;assistantMinimized:boolean;assistantSearchHistory:boolean;collapsedMenus:string[];collapsedCurveGroups:string[];assistantView?:AssistantView;};
// Collapsed groups are saved by navigation group id.
const groupIds:string[]=navigationGroups.map(group=>group.id);
export function validTimeZone(zone:unknown):zone is string {if(typeof zone!=='string')return false;try{new Intl.DateTimeFormat('en',{timeZone:zone});return true;}catch{return false;}}
// The time zones offered for a choice, UTC and the current choice first.
export function zoneChoices(current:string){return [...new Set(['UTC',current,...Intl.supportedValuesOf('timeZone')])].map(zone=>({value:zone,name:zone.replaceAll('_',' ')}));}
export function newPreferences(zone:string):Preferences {
  if(!validTimeZone(zone))throw Error('Choose a valid time zone.');
  return {version:1,contractDisplay:defaultContractDisplay(),timeZone:zone,browseBy:'commodity',market:null,marketType:'all',tab:'prices',sidebarCollapsed:false,libraryCollapsed:false,assistantHidden:false,assistantMinimized:false,assistantSearchHistory:false,collapsedMenus:[],collapsedCurveGroups:[]};
}
// Reads only the current form: every member but a view nobody has chosen, with collapsed menus naming current sidebar groups.
export function parsePreferences(raw:string):Preferences {
  const v=JSON.parse(raw);
  if(v?.version!==1||!validTimeZone(v.timeZone)||!['commodity','marketType'].includes(v.browseBy)||v.market!==null&&(typeof v.market!=='string'||!v.market||v.market.length>128)||!['all','futures','forwards','rates'].includes(v.marketType)||!['prices','inputs','dependencies'].includes(v.tab))throw Error('Saved profile settings could not be read. Please save your preferences again.');
  for(const name of ['sidebarCollapsed','libraryCollapsed','assistantHidden','assistantMinimized','assistantSearchHistory'])if(typeof v[name]!=='boolean')throw Error('Saved layout settings could not be read.');
  for(const name of ['collapsedMenus','collapsedCurveGroups'])if(!Array.isArray(v[name])||v[name].length>64||v[name].some((x:unknown)=>typeof x!=='string'||x.length>128)||new Set(v[name]).size!==v[name].length)throw Error('Saved menu settings could not be read.');
  if(v.collapsedMenus.some((x:string)=>!groupIds.includes(x)))throw Error('Saved menu settings could not be read.');
  if('assistantView' in v&&!['ask','traditional'].includes(v.assistantView))throw Error('Saved layout settings could not be read.');
  return {version:1,contractDisplay:readContractDisplay(v.contractDisplay),timeZone:v.timeZone,browseBy:v.browseBy,market:v.market,marketType:v.marketType,tab:v.tab,sidebarCollapsed:v.sidebarCollapsed,libraryCollapsed:v.libraryCollapsed,assistantHidden:v.assistantHidden,assistantMinimized:v.assistantMinimized,assistantSearchHistory:v.assistantSearchHistory,collapsedMenus:v.collapsedMenus,collapsedCurveGroups:v.collapsedCurveGroups,...('assistantView' in v?{assistantView:v.assistantView}:{})};
}
