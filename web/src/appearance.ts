// A device preference shared by the workbench and its two pop-outs. Never store workspace data here.
const storageKey='leanetrm.appearance.v1';
const skins=['foundry','energy','daybreak'] as const;
type Skin=typeof skins[number];
type Tone='dark'|'light';
type Appearance={skin:Skin;tones:Record<Skin,Tone>};
const defaults=():Appearance=>({skin:'daybreak',tones:{foundry:'light',energy:'dark',daybreak:'dark'}});
function read(value:string|null):Appearance{
 const result=defaults();
 if(!value)return result;
 try{
  const stored=JSON.parse(value);
  if(skins.includes(stored?.skin))result.skin=stored.skin;
  for(const skin of skins){
   const tone=stored?.tones?.[skin];
   if(tone==='dark'||tone==='light')result.tones[skin]=tone;
  }
 }catch{/* Discard a damaged preference. */}
 return result;
}
function initial(){
 try{return read(localStorage.getItem(storageKey));}catch{return defaults();}
}
const preference=initial();
const root=document.documentElement;
const picker=document.getElementById('appearance');
const trigger=document.getElementById('appearance-open');
const note=document.getElementById('appearance-status');
function apply(){
 const {skin,tones}=preference;
 const tone=tones[skin];
 const changed=root.dataset.skin!==skin||root.dataset.tone!==tone;
 root.dataset.skin=skin;
 root.dataset.tone=tone;
 if(picker){
  for(const option of picker.querySelectorAll<HTMLButtonElement>('[data-choose-skin]')){
   const choice=option.dataset.chooseSkin as Skin;
   option.setAttribute('aria-pressed',String(choice===skin));
   option.dataset.preview=tones[choice];
   if(choice===skin&&trigger)trigger.title='Theme · '+option.getAttribute('aria-label');
  }
  for(const option of picker.querySelectorAll('[data-choose-tone]'))
   option.setAttribute('aria-pressed',String(option.getAttribute('data-choose-tone')===tone));
 }
 if(changed)document.dispatchEvent(new Event('appearancechange'));
}
apply();
window.addEventListener('storage',event=>{
 if(event.key===storageKey||event.key===null){
  Object.assign(preference,read(event.newValue));
  apply();
 }
});
picker?.addEventListener('click',event=>{
 const button=event.target instanceof Element?event.target.closest('button'):null;
 const skin=button?.dataset.chooseSkin as Skin|undefined,tone=button?.dataset.chooseTone;
 if(skin&&skins.includes(skin))preference.skin=skin;
 else if(tone==='dark'||tone==='light')preference.tones[preference.skin]=tone;
 else return;
 apply();
 try{
  localStorage.setItem(storageKey,JSON.stringify(preference));
  if(note)note.textContent='Saved on this browser.';
 }catch{
  if(note)note.textContent='Storage unavailable. This choice lasts until you reload.';
 }
 if(skin){
  picker?.hidePopover();
  trigger?.focus({preventScroll:true});
 }
});
export {};
