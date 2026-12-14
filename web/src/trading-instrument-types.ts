import {hostProductModules} from './host-modules.js';
// Closed transport identities shared by position facts, page selections and
// owned-window references. Product valuation remains in the managed backend.
export const tradingInstrumentTypes:readonly string[]=Object.freeze([
  'future','financial_swap','heat_rate','physical_gas','physical_gas_transport','physical_gas_park_loan','physical_gas_park_custody','physical_crude','physical_lng','futures_option','gas_storage','fx_forward','fx_swap',
  ...hostProductModules.instrumentTypeCodes,
]);
export type TradingInstrumentType=string;
