export async function run({command,wait,click,set,submit,persona,check,evaluate,idle,url,shot}){
  await command('Runtime.enable');await command('Page.enable');await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
  await command('Page.addScriptToEvaluateOnNewDocument',{source:`{const original=window.fetch;window.fetch=async(...args)=>{const response=await original(...args);if(!String(args[0]).endsWith('/power/catalog')||!response.ok)return response;const data=await response.clone().json();data.quantityChoices.push({...data.quantityChoices[0],commodityCode:'synthetic_other_commodity',label:'Synthetic other commodity quantity',specification:{...data.quantityChoices[0].specification,code:'synthetic_other_quantity'}});return new Response(JSON.stringify(data),{status:response.status,headers:{'Content-Type':'application/json'}});};}`});
  await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle);
  const basis=async kind=>{await evaluate("(()=>{const s=document.querySelector('#power-quantity-basis');s.value=[...s.options].find(o=>o.textContent.startsWith("+JSON.stringify(kind==='flat_power'?'Flat MW':'Total MWh')+")).value;s.dispatchEvent(new Event('change'));})()");};
  await click('#example');await click('#nav-power');
  await check('Power TOUs lists the published ISO products for readers without authoring tools',"document.querySelectorAll('#tou-list tbody tr').length>=7&&document.querySelector('#tou-list').textContent.includes('Mon–Sat HE07–HE22')&&document.querySelector('#tou-editor').hidden");
  await check('power choices come from the catalog, with no typed holiday list',"document.querySelectorAll('#power-block option:not([value=\"\"])').length===0&&document.querySelectorAll('#power-minutes option:not([value=\"\"])').length===0&&document.querySelectorAll('#power-labels option').length===2&&['pjm','nyiso','isone','miso','spp','ercot','caiso'].every(code=>document.querySelector('#power-product option[value='+code+']'))&&!document.querySelector('#power-holiday-dates')");
  await check('economic TOU choices start unselected rather than assumed',"['power-product','power-block','power-minutes'].every(id=>document.querySelector('#'+id).value==='')");
  await check("power quantities follow the selected curve's backend commodity identity","![...document.querySelector('#power-quantity-basis').options].some(o=>o.textContent==='Synthetic other commodity quantity')");
  await set('#power-product','pjm');await check('power intervals wait for a supported hours selection',"document.querySelectorAll('#power-block option:not([value=\"\"])').length>0&&document.querySelectorAll('#power-minutes option:not([value=\"\"])').length===0");await set('#power-block','all');await set('#power-minutes','60');
  await check('index classifications are typed or chosen, never prefilled',"document.querySelector('#power-price-type').value===''&&document.querySelectorAll('#power-price-types option').length===2");
  await set('#power-price-type','Test');await set('#power-timing','End of day');
  await check('native power page shows both published weekday grids read-only',"document.querySelectorAll('#power-normal-grid tbody tr').length===7&&document.querySelectorAll('#power-holiday-grid tbody tr').length===7&&[...document.querySelectorAll('.tou-cell')].every(c=>c.disabled)&&!document.querySelector('#power-form').hidden");
  await evaluate("(()=>{const s=document.querySelector('#power-contract');s.value=[...s.options].find(o=>o.textContent.startsWith('2021-03-01')).value;s.dispatchEvent(new Event('change'));})()");
  await basis('flat_power');await submit('#power-form');
  await check('power example uses real curve price and March DST hours',"document.querySelector('#power-summary').textContent.includes('743 hours')&&document.querySelector('#power-summary').textContent.includes('7,430 MWh')&&document.querySelector('#error').hidden");
  await basis('total_energy');await set('#power-mw','1');await set('#power-allocation','flat_rate');await check('power money display is advanced, defaults to three and has no quantity or price controls',"!document.querySelector('#power-advanced').open&&document.querySelector('#power-money-precision').value==='3'&&!document.querySelector('#power-quantity-precision')&&!document.querySelector('#power-price-precision')");await click('#power-advanced summary');await set('#power-money-precision','1');await submit('#power-form');
  await check('total-energy entry preserves one MWh and displays explicit interval units',"document.querySelector('#power-summary').textContent.includes('1 MWh')&&document.querySelector('#power-intervals').innerText.includes('MWh')");
  await check('advanced money display changes only final cash and preserves exact interval prices',"/amount -?[0-9,]+\\.\\d USD/.test(document.querySelector('#power-summary').textContent)&&[...document.querySelectorAll('#power-intervals td[title]')].some(c=>c.textContent.includes('USD/MWh')&&/^-?\\d+(\\.\\d+)?$/.test(c.title))");
  await basis('flat_power');await set('#power-mw','10');
  await set('#power-product','miso');await submit('#power-form');
  await check('MISO comparison visibly retains 744 hours',"document.querySelector('#power-summary').textContent.includes('744 hours')");
  await set('#power-product','pjm');await set('#power-block','peak');await submit('#power-form');
  await check('a closure in the index calendar is not a product holiday',"document.querySelector('#power-summary').textContent.includes('368 hours')&&document.querySelector('#power-holiday-note').textContent.includes('none in this period')");
  // May 2021 has 21 weekdays; Memorial Day, Monday 31 May, is closed in the product calendar: 20 peak days of 16 hours.
  await evaluate("(()=>{const s=document.querySelector('#power-contract');s.value=[...s.options].find(o=>o.textContent.startsWith('2021-05-01')).value;s.dispatchEvent(new Event('change'));})()");
  await submit('#power-form');
  await check('product calendar holiday removes a peak weekday and is shown',"document.querySelector('#power-summary').textContent.includes('320 hours')&&document.querySelector('#power-holiday-note').textContent.includes('May 31, 2021')");
  await set('#power-labels','HB');await submit('#power-form');
  await check('HB display is available without shifting hours',"document.querySelector('#power-summary').textContent.includes('320 hours')&&document.querySelector('#power-intervals').textContent.includes('HB07')");
  await check('published hour cells cannot independently override the selected product',"[...document.querySelectorAll('#power-normal-grid button')].every(b=>b.disabled)&&!document.querySelector('#power-result').hidden");
  await check('power screen contains no GUIDs',"!/[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}/i.test(document.querySelector('#power-page').innerText)");
  await shot('power-tou-standalone');
  const sampleCurve=await evaluate("document.querySelector('#power-curve').value");
  await click('#nav-market');await click('#curve-query-all');await check('original curve management remains available',"!document.querySelector('#market-page').hidden&&document.querySelectorAll('.curve-button').length===11");
  // The query returns to the board. Select the sample again to carry its contracts into Power.
  await click('.curve-button[data-curve="'+sampleCurve+'"]');
  // Reopening the page starts a fresh check: economic choices are made again, never remembered as defaults.
  await click('#nav-power');await set('#power-product','pjm');await set('#power-block','all');await set('#power-minutes','60');await set('#power-price-type','Test');await set('#power-timing','End of day');
  await evaluate("(()=>{const s=document.querySelector('#power-contract');s.value=[...s.options].find(o=>o.textContent.startsWith('2021-03-01')).value;s.dispatchEvent(new Event('change'));})()");
  await basis('flat_power');await submit('#power-form');
  await check('power has a cached result before permission refresh',"!document.querySelector('#power-result').hidden");
  const cookies=new Map();let csrf='';
  async function sideApi(path,body){
    const response=await fetch(url+'/api/'+path,{method:body===undefined?'GET':'POST',headers:{Origin:url,...(cookies.size?{Cookie:[...cookies.values()].join('; ')}:{}),...(body===undefined?{}:{'Content-Type':'application/json','X-Preview-CSRF':csrf})},body:body===undefined?undefined:JSON.stringify(body)});
    for(const cookie of response.headers.getSetCookie()){const part=cookie.split(';')[0];cookies.set(part.slice(0,part.indexOf('=')),part);}
    const data=await response.json();if(data.csrfToken)csrf=data.csrfToken;if(response.status!==200)throw Error('Synthetic access update failed: '+response.status);return data;
  }
  await sideApi('bootstrap');await sideApi('profile',{profile:'admin'});
  const viewer=(await sideApi('admin')).members.find(m=>m.login==='viewer');
  const changed=await sideApi('admin/update',{operationId:crypto.randomUUID(),id:viewer.id,expectedVersion:viewer.version,name:viewer.name,enabled:true,roles:[]});
  try{
    await click('#profile-open');
    await check('profile refresh after actual revocation clears every business panel',"document.querySelector('#power-page').hidden&&document.querySelector('#power-result').hidden&&document.querySelector('#power-intervals').children.length===0&&!document.querySelector('#no-access-page').hidden&&document.querySelector('#profile-access').textContent.includes('No workspace access')");
    await click('#profile-close');
  }finally{await sideApi('admin/update',{operationId:crypto.randomUUID(),id:viewer.id,expectedVersion:changed.version,name:viewer.name,enabled:true,roles:viewer.roles});}
  await click('#profile-open');
  await check('profile refresh restores currently granted access with the right user label',"document.querySelector('#profile-label').textContent==='Viewer'&&document.querySelector('#profile-access').textContent.includes('Read Market Data')&&document.querySelector('#no-access-page').hidden");await click('#profile-close');
  await click('#nav-market');
  await evaluate(`window.powerHistoricalCatalogs=[];{const send=window.fetch;window.fetch=async(input,init)=>{const response=await send(input,init);if(['/api/power/catalog','/api/tou-products'].includes(String(input)))window.powerHistoricalCatalogs.push({path:String(input),request:init?.body?JSON.parse(init.body):null,status:response.status,result:await response.clone().json()});return response;};}`);
  await set('#date-context-on','2020-12-17');await wait(idle);await click('#date-context-latest');await click('#nav-power');
  await check('Power TOUs applies pending history and explains its current-only scope without reading current catalogs',"window.powerHistoricalCatalogs.length===0&&!document.querySelector('#power-historical').hidden&&document.querySelector('#power-historical').textContent.includes('Choose Working data')&&document.querySelector('#power-products-card').hidden&&document.querySelector('#power-check-card').hidden&&document.querySelector('#tou-list').children.length===0&&document.querySelector('#error').hidden&&document.querySelector('#power-result').hidden","({catalogs:window.powerHistoricalCatalogs,error:document.querySelector('#error').textContent,effective:document.querySelector('#date-context-on').value,known:document.querySelector('#date-context-view').value})");
  await click('#current-view-context');
  await check('returning to working data restores the Power library and hours check',"document.querySelector('#power-historical').hidden&&!document.querySelector('#power-products-card').hidden&&!document.querySelector('#power-check-card').hidden&&document.querySelectorAll('#tou-list tbody tr').length>0&&document.querySelector('#error').hidden");
  await persona('editor');await click('#nav-power');await click('#tou-list tbody tr button');
  const version=await evaluate("document.querySelector('#tou-version').textContent");
  await set('#tou-name','Synthetic unsaved peak hours');await set('#tou-start','8');await set('#tou-end','20');
  const close=await evaluate("[...document.querySelector('#snapshot').options].find(o=>o.value&&o.value!==document.querySelector('#snapshot').value).value");
  await set('#snapshot',close);await wait(idle);
  await check('changing the working close preserves the independent TOU editor and its unsaved fields',`document.querySelector('#tou-name').value==='Synthetic unsaved peak hours'&&document.querySelector('#tou-start').value==='8'&&document.querySelector('#tou-end').value==='20'&&document.querySelector('#tou-version').textContent===${JSON.stringify(version)}&&document.querySelector('#error').hidden`);
  await click('#as-of-context>summary');await click('#current-view-context');
  await check('reselecting working data preserves the independent TOU editor',`document.querySelector('#tou-name').value==='Synthetic unsaved peak hours'&&document.querySelector('#tou-version').textContent===${JSON.stringify(version)}&&document.querySelector('#error').hidden`);
}
