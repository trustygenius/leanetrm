import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

test('joint price axes use configured settings, retain explicit overrides, and reset without editing a curve',
 {skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<fieldset id="joint"></fieldset>',async evaluate=>{
 await evaluate(`(async()=>{
  window.errors=[];
  window.editor=(await import('/joint-risk-editor.js')).setupJointEditor(document.querySelector('#joint'),()=>{},async work=>{try{await work();}catch(e){errors.push(e.message);}});
  editor.load({convention:'portfolio_joint_risk_v1',scenarioConvention:'independent_joint_absolute_curve_scenarios_v1',
   derivativeConvention:'exact_central_half_nominal_double_v1',bumpConvention:'absolute_curve_coordinate_symmetric_v1',
   shiftConvention:'absolute_curve_coordinate_additive_v1',maxAxes:16,maxScenarios:16,maxPairs:16},
   [{id:'curve-a',label:'Synthetic curve A',unit:'USD/MWh',coordinate:'market_quote',kind:'contract',
    factor:{coordinate:'market_quote',target:{kind:'contract',curve:{code:'synthetic_a'}}},
    shockDefault:{status:'configured',size:'0.25',sources:[]}}]);
  editor.show('derivatives');
  window.choose=(key,value,event='input')=>{const e=document.querySelector('#joint-'+key);e.value=value;e.dispatchEvent(new Event(event,{bubbles:true}));};
  choose('factor','curve-a','change');
  for(const kind of ['delta','gamma']){choose(kind+'-absolute','0.001');choose(kind+'-relative','0.05');}
  document.querySelector('#joint-add-axis').click();
 })()`);
 assert.deepEqual(await evaluate("[editor.request().derivatives.axes[0].bump.size,editor.priceSettings(),errors]"),
  ['',{version:'configured_curve_risk_v1',overrides:[]},[]]);
 await evaluate("document.querySelector('#joint-remove-axis-0').click();choose('bump','0.75');document.querySelector('#joint-add-axis').click()");
 assert.deepEqual(await evaluate("[editor.request().derivatives.axes[0].bump.size,editor.priceSettings().overrides.map(x=>x.size)]"),['',['0.75']]);
 await evaluate("document.querySelector('#joint-reset-axis-0').click()");
 assert.deepEqual(await evaluate("editor.priceSettings()"),{version:'configured_curve_risk_v1',overrides:[]});
}));
