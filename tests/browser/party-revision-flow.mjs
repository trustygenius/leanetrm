export async function openPartyEditor({command,wait,click,set,submit,check,idle,url}){
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.body?.dataset.startupState==='ready'&&"+idle);
 await click('#profile-open');await set('#profile','editor');await click('#open');await click('#example');
 await click('#profile-open');await set('#zone','UTC');await submit('#preferences-form');
 await click('#nav-parties');
 await check('party editors load versioned legal entities',"!document.querySelector('#party-form').hidden&&document.querySelector('#party-list').innerText.includes('Synthetic entity')");
}

// Shared by the acceptance suite and the video. The optional pauses are only
// for reading; the business operations and assertions are exactly the same.
export async function reviseParty({click,set,submit,check},step=async()=>{}){
 await step('Create a legal entity. All data shown is synthetic.','#party-list');
 await set('#party-code','browser_entity');await set('#party-name','Synthetic browser entity');await set('#party-effective','2020-12-18T12:00');
 await step('Enter the name and the time it takes effect.','#party-form');
 await submit('#party-form');
 await check('legal entity can be created through the shared business operation',"document.querySelector('#party-list').innerText.includes('Synthetic browser entity')&&document.querySelector('#party-saved').textContent.includes('revision 1')");
 await step('Revision 1 is saved and appears in the directory.','#party-list');
 await click('#party-list button[data-party-code="browser_entity"]');
 await check('identity code is immutable while name is editable',"document.querySelector('#party-code').disabled&&!document.querySelector('#party-fields').disabled");
 await set('#party-name','Synthetic browser entity revised');await set('#party-effective','2020-12-18T13:00');
 await step('Change the name with a later effective time. The identity stays the same.','#party-form');
 await submit('#party-form');
 await check('editing appends history and preserves both party names',"[...document.querySelectorAll('#party-history tbody tr')].length===2&&[...document.querySelectorAll('#party-history td')].some(n=>n.textContent==='Synthetic browser entity')&&[...document.querySelectorAll('#party-history td')].some(n=>n.textContent==='Synthetic browser entity revised')&&document.querySelector('#party-saved').textContent.includes('revision 2')");
 await step('Revision 2 is saved. The original name remains in history.','#party-history');
 await click('#party-refresh');await click('#party-list button[data-party-code="browser_entity"]');
 await check('refreshed directory retains both revisions',"document.querySelector('#party-name').value==='Synthetic browser entity revised'&&document.querySelectorAll('#party-history tbody tr').length===2");
 await step('Refresh and reopen the entity to confirm the saved result.','#party-history');
}
