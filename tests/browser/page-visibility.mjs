// Every entry the sidebar offers opens a page the person can see: a page that reads its data into a section left hidden is a blank screen.
// The entries are read from the running sidebar, so an entry added later is covered without being listed here.
// A saved Blotter view listed in the sidebar has no id of its own and is known by its name.
const named=`[...document.querySelectorAll('#sidebar-menus button.nav-item')].map(button=>({button,name:button.id||'view '+button.textContent.trim(),title:button.title||button.textContent.trim()}))`;
const offeredEntries=`${named}.filter(entry=>entry.button.getClientRects().length>0).map(({name,title})=>({name,title}))`;
const shownPages=`[...document.querySelectorAll('[id$="-page"]')].filter(page=>{const box=page.getBoundingClientRect();return box.width>0&&box.height>0;}).map(page=>page.id)`;

export async function run({command,evaluate,wait,persona,check,idle,url}){
  await command('Page.enable');await command('Runtime.enable');
  await command('Page.navigate',{url:'about:blank'});await command('Page.navigate',{url:url+'/'});await wait(idle+"&&!!document.querySelector('#profile-label')");
  const opened=new Set();
  // No one account is offered every entry, so each account opens the entries it is offered.
  for(const account of await evaluate("[...document.querySelector('#profile').options].map(option=>option.value)")){
    await persona(account);
    const offered=await evaluate(offeredEntries);
    if(offered.length===0)throw Error('FAIL the sidebar offers '+account+' no entries');
    for(const {name,title} of offered){
      await evaluate(`${named}.find(entry=>entry.name===${JSON.stringify(name)}).button.click()`);await wait(idle,30000);
      await check(`${account} sees a page after opening ${title}`,
        `document.querySelector('#error').hidden&&${shownPages}.length>0`,
        `({title:document.querySelector('#page-title').textContent,shown:${shownPages},error:document.querySelector('#error').hidden?null:document.querySelector('#error').textContent.slice(0,300)})`);
      opened.add(name);
    }
  }
  // An entry offered to no account is not opened above. The standard fixture's accounts are offered all but these four, so the list is
  // exact: an entry that joins or leaves it is a change to this check, not a silent gap in it.
  const notOffered=['nav-facilities-crude','nav-rec-inventory','nav-settlement-statements','nav-settlement-documents'];
  const unopened=(await evaluate(`${named}.map(entry=>entry.name)`)).filter(name=>!opened.has(name));
  if(JSON.stringify(unopened)!==JSON.stringify(notOffered))throw Error('FAIL some account opens every sidebar entry but '+JSON.stringify(notOffered)+' · unopened '+JSON.stringify(unopened));
}
