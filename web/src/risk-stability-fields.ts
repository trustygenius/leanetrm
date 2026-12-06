export type RelativeStability={first:string;second:string};

/** Optional relative policy; bounds and canonical decimal conversion belong to the backend. */
export function riskStabilityFields(id:string){
 const element=document.createElement('fieldset'),legend=document.createElement('legend'),mode=document.createElement('select');
 legend.textContent='Derivative stability';mode.id=id+'-stability';
 mode.append(new Option('Explicit calculation tolerances','calculation'),new Option('Configured relative tolerances','configured'));
 const fields=document.createElement('div'),first=document.createElement('input'),second=document.createElement('input');
 const label=(text:string,control:HTMLElement)=>{const label=document.createElement('label');label.textContent=text;label.append(control);return label;};
 first.id=id+'-first-relative';second.id=id+'-second-relative';
 for(const input of [first,second]){input.inputMode='decimal';input.maxLength=45;input.autocomplete='off';}
 fields.append(label('First derivative · relative tolerance',first),label('Second derivative · relative tolerance',second));
 const help=document.createElement('p');help.className='field-help';help.textContent='Applies to half, nominal and double checks where supported. Absolute tolerances remain explicit calculation settings.';
 const sync=()=>{fields.hidden=mode.value!=='configured';};mode.onchange=sync;
 element.append(legend,label('Relative tolerance policy',mode),fields,help);sync();
 return {element,
  value():RelativeStability|undefined{
   if(mode.value!=='configured')return undefined;
   if(!first.value.trim()||!second.value.trim())throw Error('State both relative stability tolerances.');
   return {first:first.value.trim(),second:second.value.trim()};
  },
  set(value?:RelativeStability){mode.value=value?'configured':'calculation';first.value=value?.first??'';second.value=value?.second??'';sync();},
  disabled(value:boolean){for(const control of [mode,first,second])control.disabled=value;},
 };
}
