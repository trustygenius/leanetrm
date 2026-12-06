// D502: a curve's default price shock as the browser states and reads it. Ranges and resolution are the backend's.
export type ShockDefault={basis:'absolute'|'trading_ticks'|'model_price_steps';amount:string|null;ticks:number|null;priceSteps?:number;stability?:{first:string;second:string}};
export type ShockOwner={kind:'native_curve'|'defined_curve'|'custom_curve'}&Record<string,unknown>;
const plural=(count:number,word:string)=>`${count} ${word}${count===1?'':'s'}`;
/** A default in words: an amount in the curve's own price unit, or a number of its quote's trading ticks. */
export function shockDefaultText(value:ShockDefault):string{
  const size=value.basis==='model_price_steps'?`${value.priceSteps} model price steps; otherwise ${plural(value.ticks??0,'trading tick')}`:
    value.basis==='absolute'?`±${value.amount} in the curve's price unit`:`±${plural(value.ticks??0,'trading tick')}`;
  return size+(value.stability?`; relative stability: first ${value.stability.first}, second ${value.stability.second}`:'');
}

/** The default the fields state. Ranges are the backend's to check; only a stated basis and its own field are required here. */
export function shockDefaultValue(basis:string,amount:string,ticks:string,absoluteOnly:boolean,steps=''):ShockDefault{
  if(basis==='absolute'){
    if(!amount.trim())throw Error('Enter the default shock amount in the curve\'s price unit.');
    return {basis,amount:amount.trim(),ticks:null};
  }
  if((basis==='trading_ticks'||basis==='model_price_steps')&&!absoluteOnly){
    if(!/^\d+$/.test(ticks.trim()))throw Error('Enter the default shock as a whole number of trading ticks.');
    if(basis==='model_price_steps'){
      if(!steps)throw Error('Choose the number of model price steps.');
      return {basis,amount:null,ticks:Number(ticks.trim()),priceSteps:Number(steps)};
    }
    return {basis,amount:null,ticks:Number(ticks.trim())};
  }
  throw Error(basis==='trading_ticks'?'A custom curve\'s output has no trading tick: state its default shock as an absolute amount.'
    :'Choose how the curve\'s default price shock is stated.');
}

