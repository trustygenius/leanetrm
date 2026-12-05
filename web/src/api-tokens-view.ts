import {renderRegularTable} from './regular-table.js';
import {auditDetails} from './display-labels.js';
import {displayInstant,displayName,friendly,publicText} from './market-view.js';
import {PendingCommand,type RequestCommand} from './pending-command.js';
import {zonedInput} from './user-time.js';
import {userZone} from './user-time-display.js';
import type {Member} from './access-log.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type ApiTokenRecord={
 id:string;
 name:string;
 tokenPrefix:string;
 principalId:string;
 principalLogin:string;
 principalName:string;
 principalKind:string;
 loginKind:string;
 scopes:string[];
 createdAt:string;
 expiresAt:string;
 revokedAt:string|null;
 revocationReason:string|null;
 createdBy:string|null;
 revokedBy:string|null;
 active:boolean;
};

export type ApiTokenAuditDetail={
 name?:string|null;
 tokenPrefix?:string|null;
 scopes?:string[]|null;
 expiresAt?:string|null;
 reason?:string|null;
 alreadyRevoked?:boolean|null;
};

export type ApiTokenAuditRecord={
 id:number|string;
 tokenId:string;
 principalId:string;
 event:string;
 at:string;
 operationId:string|null;
 actor:string|null;
 detail:ApiTokenAuditDetail|string|null;
};

export type ApiTokenDirectory={
 allowedScopes:string[];
 maxLifetimeDays:number;
 tokens:ApiTokenRecord[];
 audit:ApiTokenAuditRecord[];
};

type IssueResponse={token:string|null;replayed:boolean;record:ApiTokenRecord};
type RevokeResponse={replayed:boolean;record:ApiTokenRecord};

type OpenApiOperation={
 summary?:string;
 description?:string;
 'x-required-permissions'?:string[];
 requestBody?:{required?:boolean;content?:{'application/json'?:{schema?:{required?:string[];properties?:Record<string,unknown>;$ref?:string}}}};
 responses?:Record<string,{description?:string}>;
};

type OpenApiDocument={
 openapi:string;
 info?:{title?:string;version?:string;description?:string};
 'x-contracts'?:Record<string,unknown>;
 paths?:Record<string,Record<string,OpenApiOperation>>;
};

type EndpointEntry={
 key:string;
 method:string;
 path:string;
 summary:string;
 permissions:string[];
 requiredFields:string[];
 responses:[string,string][];
};

const scopeLabels:Readonly<Record<string,string>>={
 ReadMarketData:'Read market data',
 ReadTrades:'Read trades & blotter',
 RunScenario:'Run risk calculations & jobs',
};

const eventLabels:Readonly<Record<string,string>>={
 issued:'Issued',
 revoked:'Revoked',
 disabled:'Revoked (account disabled)',
};

const loginKindLabels:Readonly<Record<string,string>>={
 human_interactive:'Person',
 service_credential:'Service account',
};

const revocationReasonLabels:Readonly<Record<string,string>>={
 principal_disabled:'Account disabled',
 membership_disabled:'Workspace membership disabled',
};

const scopeLabel=(code:string)=>Object.hasOwn(scopeLabels,code)?scopeLabels[code]:friendly(code);
const eventLabel=(code:string)=>Object.hasOwn(eventLabels,code)?eventLabels[code]:friendly(code);
const loginKindLabel=(code:string)=>Object.hasOwn(loginKindLabels,code)?loginKindLabels[code]:friendly(code);
const revocationReasonLabel=(reason:string)=>Object.hasOwn(revocationReasonLabels,reason)?revocationReasonLabels[reason]:publicText(reason);

function auditDetailObject(detail:ApiTokenAuditDetail|string|null):ApiTokenAuditDetail|null{
 return detail&&typeof detail==='object'&&!Array.isArray(detail)?detail:null;
}

function formatAuditDetail(event:string,detail:ApiTokenAuditDetail|string|null,zone:string):string{
 if(detail===null||detail===undefined)return '—';
 if(typeof detail==='string')return detail.trim()?revocationReasonLabel(detail):'—';
 const obj=auditDetailObject(detail);
 if(!obj)return '—';
 if(event==='issued'){
  const parts:string[]=[];
  if(Array.isArray(obj.scopes)&&obj.scopes.length)parts.push(obj.scopes.map(scopeLabel).join(', '));
  if(typeof obj.expiresAt==='string'&&obj.expiresAt)parts.push(`Expires ${displayInstant(obj.expiresAt,zone)}`);
  return parts.length?parts.join(' · '):(obj.name?publicText(obj.name):'Issued');
 }
 if(event==='revoked'||event==='disabled'){
  const base=typeof obj.reason==='string'&&obj.reason?revocationReasonLabel(obj.reason):'Revoked';
  return obj.alreadyRevoked?`${base} (already revoked)`:base;
 }
 return typeof obj.reason==='string'&&obj.reason?revocationReasonLabel(obj.reason):(obj.name?publicText(obj.name):'—');
}

function sanitizeContractText(value:string):string{
 return publicText(value)
  .replace(/\s*\(D\d{2,4}\)/g,'')
  .replace(/\bD\d{3,4}\b\s*/g,'')
  .replace(/\s{2,}/g,' ')
  .trim();
}

function tokenStatus(record:ApiTokenRecord):{label:string;tone:'good'|'warn'|'muted'}{
 if(record.revokedAt)return {label:'Revoked',tone:'muted'};
 if(record.active)return {label:'Active',tone:'good'};
 return {label:'Expired / inactive',tone:'muted'};
}

export function knownApiTokenRejection(code:string|undefined):boolean{
 return !!code&&['api_token_input','api_token_principal','api_token_scope_invalid','api_token_scope_unavailable',
  'api_token_expiry','api_token_limit','api_token_conflict','api_token_not_found','access_denied','request_format',
  'request_too_large','request_token'].includes(code);
}

const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(css)n.className=css;
 return n;
};

function parseEndpoints(doc:OpenApiDocument):EndpointEntry[]{
 const entries:EndpointEntry[]=[];
 const paths=doc.paths??{};
 for(const [path,methods] of Object.entries(paths)){
  for(const [method,op] of Object.entries(methods??{})){
   const upper=method.toUpperCase();
   if(!['GET','POST','PUT','PATCH','DELETE'].includes(upper))continue;
   const perms=Array.isArray(op['x-required-permissions'])?op['x-required-permissions']:[];
   const reqSchema=op.requestBody?.content?.['application/json']?.schema;
   const requiredFields=Array.isArray(reqSchema?.required)?reqSchema.required:[];
   const responses=Object.entries(op.responses??{}).map(([code,r]):[string,string]=>[code,r?.description??'']);
   entries.push({key:`${upper} ${path}`,method:upper,path,summary:op.summary??op.description??'',permissions:perms,requiredFields,responses});
  }
 }
 return entries;
}

const arrayRequestFields=new Set(['bookIds','portfolioIds','bumps','shocks','curves','tradeIds']);

function curlTemplate(entry:EndpointEntry):string{
 const origin=typeof location==='object'&&location.origin&&location.origin!=='null'?location.origin:'https://openetrm.example';
 const path=entry.path
  .replaceAll('{id}','$JOB_ID')
  .replaceAll('{digest}','$ARTIFACT_DIGEST')
  .replaceAll('{index}','$CHUNK_INDEX');
 const url=`${origin}${path}`;
 if(entry.method==='GET'){
  return `curl -sS \\\n  -H "Authorization: Bearer $OPENETRM_TOKEN" \\\n  "${url}"`;
 }
 const sampleBody:Record<string,unknown>={};
 const requiresPinnedAt=entry.path==='/api/v1/risk/jobs';
 for(const field of entry.requiredFields){
  if(field==='context')sampleBody.context=requiresPinnedAt?{mode:'at',effectiveOn:'YYYY-MM-DD',knownAt:'YYYY-MM-DDTHH:MM:SS.000000Z'}:{mode:'current'};
  else if(field==='closeId'||field==='tradeId'||field==='requestId')sampleBody[field]='<uuid>';
  else if(arrayRequestFields.has(field))sampleBody[field]=[];
  else if(field==='offset')sampleBody[field]=0;
  else if(field==='limit')sampleBody[field]=25;
  else sampleBody[field]='<explicit-value>';
 }
 if(!Object.keys(sampleBody).length&&entry.path.endsWith('/cancel')){
  return `curl -sS -X ${entry.method} \\\n  -H "Authorization: Bearer $OPENETRM_TOKEN" \\\n  "${url}"`;
 }
 const bodyJson=JSON.stringify(Object.keys(sampleBody).length?sampleBody:{context:{mode:'current'}},null,2);
 return `curl -sS -X ${entry.method} \\\n  -H "Authorization: Bearer $OPENETRM_TOKEN" \\\n  -H "Content-Type: application/json" \\\n  -d '${bodyJson}' \\\n  "${url}"`;
}

/**
 * Programmatic API v1 token administration and OpenAPI 3.1 contract browser
 * inside Users & access. Presentation-only: hashing, scoping, live
 * permission intersection and revocation enforcement belong to the managed API
 * and PostgreSQL security functions.
 */
export function setupApiTokens(root:HTMLElement,o:{
 run:(work:()=>Promise<void>)=>Promise<void>;
 api:Api;
 busy:()=>boolean;
 zone:()=>string;
 profile:()=>string;
 members:()=>Member[]|undefined;
 onDenied:()=>void;
}){
 let directory:ApiTokenDirectory|undefined;
 let selectedTokenId:string|undefined;
 let revealedSecret:{token:string|null;name:string;prefix:string;replayed?:boolean}|undefined;
 let schemaDoc:OpenApiDocument|undefined;
 let endpoints:EndpointEntry[]=[];
 let selectedEndpointKey:string|undefined;
 let loadSeq=0,clearSeq=0;

 const pending=new PendingCommand(knownApiTokenRejection);
 const storageKey=()=>`openetrm.admin.tokens.request.${o.profile()}`;

 root.replaceChildren();
 root.classList.add('api-tokens-panel');
 root.dataset.ownControls='';

 const head=el('div',undefined,'card-heading');
 const headText=el('div');
 headText.append(
  el('h2','Programmatic API tokens'),
  el('p','Scoped bearer tokens for scripts, notebooks and services calling the read and risk API. Tokens obey the live intersection of their explicit scopes and the account’s current roles.','field-help')
 );
 const headActions=el('div',undefined,'actions');
 const refreshBtn=el('button','Refresh tokens','secondary');refreshBtn.type='button';refreshBtn.dataset.apiTokens='refresh';
 const schemaBtn=el('button','Load API contract (OpenAPI 3.1)','secondary');schemaBtn.type='button';schemaBtn.dataset.apiTokens='load-schema';
 headActions.append(schemaBtn,refreshBtn);
 head.append(headText,headActions);

 const pendingBox=el('div',undefined,'profile-note');pendingBox.dataset.apiTokens='pending';pendingBox.hidden=true;
 const pendingMsg=el('p','A token request is retained for reconciliation. Inspect issued tokens before retrying. Retry sends the original request at most once.');
 const retryBtn=el('button','Retry original request','secondary');retryBtn.type='button';retryBtn.dataset.apiTokens='retry';
 const discardBtn=el('button','Discard retained request','secondary');discardBtn.type='button';discardBtn.dataset.apiTokens='discard';
 pendingBox.append(pendingMsg,retryBtn,discardBtn);

 const privilegedBody=el('div',undefined,'api-tokens-body');
 const kpiRow=el('div',undefined,'api-tokens-kpis');kpiRow.dataset.apiTokens='kpis';

 const secretBox=el('section',undefined,'api-token-secret-box');
 secretBox.dataset.apiTokens='secret';secretBox.setAttribute('role','status');secretBox.hidden=true;

 const issueSection=el('section',undefined,'api-tokens-section');
 issueSection.append(el('h3','Issue API token'));
 const issueForm=el('form',undefined,'api-tokens-form');issueForm.dataset.apiTokens='issue-form';
 const fieldsGrid=el('div',undefined,'schedule-fields');

 const principalWrap=el('div');
 const principalLabel=el('label','Account (person or service)');principalLabel.htmlFor='api-token-principal';
 const principalSelect=el('select');principalSelect.id='api-token-principal';principalSelect.required=true;principalSelect.dataset.apiTokens='principal';
 principalWrap.append(principalLabel,principalSelect,el('p','Enabled human and service accounts only. Agent accounts use delegated assistant grants instead of API tokens.','field-help'));

 const nameWrap=el('div');
 const nameLabel=el('label','Token name');nameLabel.htmlFor='api-token-name';
 const nameInput=el('input');nameInput.id='api-token-name';nameInput.type='text';nameInput.required=true;nameInput.maxLength=80;nameInput.autocomplete='off';nameInput.placeholder='e.g. Nightly curve extract';nameInput.dataset.apiTokens='name';
 nameWrap.append(nameLabel,nameInput,el('p','Plain label (up to 80 characters) to identify the consumer.','field-help'));

 const expiryWrap=el('div');
 const expiryLabel=el('label','Expires at · ');expiryLabel.htmlFor='api-token-expires';
 const expiryZoneTag=userZone(o.zone());
 expiryLabel.append(expiryZoneTag);
 const expiryInput=el('input');expiryInput.id='api-token-expires';expiryInput.type='datetime-local';expiryInput.step='1';expiryInput.required=true;expiryInput.dataset.apiTokens='expires';
 const expiryControl=zonedInput(expiryInput,o.zone,o.api);
 const expiryHelp=el('p','Choose an explicit expiry instant in your selected time zone.','field-help');expiryHelp.dataset.apiTokens='expiry-help';
 expiryWrap.append(expiryLabel,expiryInput,expiryHelp);

 fieldsGrid.append(principalWrap,nameWrap,expiryWrap);

 const scopesWrap=el('fieldset',undefined,'api-tokens-scopes');scopesWrap.dataset.apiTokens='scopes';
 scopesWrap.append(el('legend','API scopes (choose 1 to 3)'));
 const scopesList=el('div',undefined,'admin-roles');
 scopesWrap.append(scopesList);

 const issueActions=el('div',undefined,'schedule-actions');
 const issueBtn=el('button','Issue token');issueBtn.type='submit';issueBtn.dataset.apiTokens='issue-submit';
 issueActions.append(issueBtn);

 issueForm.append(fieldsGrid,scopesWrap,issueActions);
 issueSection.append(issueForm);

 const tokensSection=el('section',undefined,'api-tokens-section');
 tokensSection.append(el('h3','Issued tokens'),el('p','Select a token row to inspect details or revoke it immediately.','field-help'));
 const tokensTableHost=el('div',undefined,'table-wrap');tokensTableHost.dataset.apiTokens='tokens-table';
 const tokenDetailHost=el('div',undefined,'api-token-detail');tokenDetailHost.dataset.apiTokens='token-detail';tokenDetailHost.hidden=true;
 tokensSection.append(tokensTableHost,tokenDetailHost);

 const auditSection=el('section',undefined,'api-tokens-section');
 auditSection.append(el('h3','Recent token events'),el('p','Latest 100 token issuances and revocations in this workspace.','field-help'));
 const auditTableHost=el('div',undefined,'table-wrap');auditTableHost.dataset.apiTokens='audit-table';
 auditSection.append(auditTableHost);

 const schemaSection=el('section',undefined,'api-tokens-section');schemaSection.dataset.apiTokens='schema-host';schemaSection.hidden=true;
 const schemaHead=el('div',undefined,'card-heading');
 const schemaTitle=el('h3','Programmatic API contract (OpenAPI 3.1)');
 const schemaCloseBtn=el('button','Hide contract','secondary');schemaCloseBtn.type='button';
 schemaCloseBtn.onclick=()=>{schemaSection.hidden=true;};
 schemaHead.append(schemaTitle,schemaCloseBtn);
 const schemaMeta=el('p',undefined,'field-help');
 const schemaContracts=el('dl',undefined,'api-tokens-contracts');
 const schemaTableHost=el('div',undefined,'table-wrap');schemaTableHost.dataset.apiTokens='schema-table';
 const schemaDetailHost=el('div',undefined,'api-token-detail');schemaDetailHost.dataset.apiTokens='schema-detail';schemaDetailHost.hidden=true;
 schemaSection.append(schemaHead,schemaMeta,schemaContracts,schemaTableHost,schemaDetailHost);

 privilegedBody.append(kpiRow,secretBox,issueSection,tokensSection,auditSection,schemaSection);
 root.append(head,pendingBox,privilegedBody);

 function restorePending(){
  try{
   const raw=sessionStorage.getItem(storageKey());
   if(!raw){pending.clear();return;}
   const parsed=JSON.parse(raw) as Partial<RequestCommand>|null;
   if(parsed&&typeof parsed==='object'
    &&typeof parsed.operationId==='string'&&parsed.operationId
    &&typeof parsed.path==='string'&&(parsed.path==='admin/tokens'||/^admin\/tokens\/[^/]+\/revoke$/.test(parsed.path))
    &&parsed.body&&typeof parsed.body==='object'&&!Array.isArray(parsed.body)){
    pending.command={path:parsed.path,operationId:parsed.operationId,body:parsed.body as Record<string,unknown>,uncertain:true};
   }else{
    pending.clear();
    sessionStorage.removeItem(storageKey());
   }
  }catch{pending.clear();}
 }

 function storePending(){
  try{
   if(pending.command)sessionStorage.setItem(storageKey(),JSON.stringify(pending.command));
   else sessionStorage.removeItem(storageKey());
  }catch{/* Retain pending identity in memory if storage is unavailable. */}
 }
 function syncPending(){
  const busy=o.busy(),hasPending=!!pending.command,hasDirectory=!!directory;
  root.hidden=!hasDirectory&&!hasPending;
  privilegedBody.hidden=!hasDirectory;
  headActions.hidden=!hasDirectory;
  pendingBox.hidden=!hasPending;
  issueBtn.disabled=busy||hasPending||!hasDirectory;
  retryBtn.disabled=busy||!hasPending;
  discardBtn.disabled=busy||!hasPending;
  refreshBtn.disabled=busy||!hasDirectory;
  schemaBtn.disabled=busy||!hasDirectory;
  const revokeBtn=tokenDetailHost.querySelector<HTMLButtonElement>('[data-api-tokens="revoke-submit"]');
  if(revokeBtn)revokeBtn.disabled=busy||hasPending||!hasDirectory;
 }
 function clearTables(){tokensTableHost.replaceChildren();auditTableHost.replaceChildren();schemaTableHost.replaceChildren();}
 function wipeSecret(){revealedSecret=undefined;secretBox.replaceChildren();secretBox.hidden=true;}

 function clear(){
  loadSeq++;clearSeq++;
  directory=undefined;
  selectedTokenId=undefined;
  schemaDoc=undefined;
  endpoints=[];
  selectedEndpointKey=undefined;
  wipeSecret();
  clearTables();
  kpiRow.replaceChildren();
  tokenDetailHost.replaceChildren();tokenDetailHost.hidden=true;
  schemaDetailHost.replaceChildren();schemaDetailHost.hidden=true;
  schemaSection.hidden=true;
  principalSelect.replaceChildren();
  scopesList.replaceChildren();
  issueForm.reset();
  expiryControl.clear();
  syncPending();
 }

 function renderSecret(){
  secretBox.replaceChildren();
  if(!revealedSecret){secretBox.hidden=true;return;}
  secretBox.hidden=false;
  if(!revealedSecret.token){
   const heading=el('strong',`Original token request already recorded · ${revealedSecret.name} (${revealedSecret.prefix}…)`);
   const note=el('p','The server confirmed the original issuance without creating a duplicate token. Because secrets are never stored in plain text, the one-time bearer token cannot be displayed again.','field-help');
   const dismissBtn=el('button','Dismiss notice','secondary');dismissBtn.type='button';
   dismissBtn.onclick=()=>wipeSecret();
   secretBox.append(heading,note,dismissBtn);
   return;
  }
  const heading=el('strong',`New API token issued · ${revealedSecret.name}`);
  const note=el('p','Copy this bearer token now. Only its SHA-256 digest is stored; once dismissed, navigated away from, or refreshed, the secret cannot be viewed again.','field-help');
  const code=el('code',revealedSecret.token,'api-token-secret-value');
  const actions=el('div',undefined,'actions');
  const copyBtn=el('button','Copy token','secondary');copyBtn.type='button';
  const copyStatus=el('span',undefined,'field-help');copyStatus.setAttribute('aria-live','polite');
  copyBtn.onclick=async()=>{
   try{
    if(navigator.clipboard?.writeText&&revealedSecret?.token){await navigator.clipboard.writeText(revealedSecret.token);copyStatus.textContent='Copied to clipboard.';}
    else copyStatus.textContent='Select and copy the token above.';
   }catch{copyStatus.textContent='Clipboard unavailable; select and copy the token above.';}
  };
  const dismissBtn=el('button','Dismiss secret','secondary');dismissBtn.type='button';
  dismissBtn.onclick=()=>wipeSecret();
  actions.append(copyBtn,dismissBtn,copyStatus);
  secretBox.append(heading,note,code,actions);
 }

 function renderPrincipals(){
  const prior=principalSelect.value;
  const eligible=(o.members()??[]).filter(m=>m.enabled&&(m.kind==='human'||m.kind==='service'));
  const first=new Option('Choose an account…','');
  principalSelect.replaceChildren(first,...eligible.map(m=>new Option(`${displayName(m.name)} (${m.login} · ${m.kind==='service'?'Service':'Person'})`,m.id)));
  principalSelect.value=eligible.some(m=>m.id===prior)?prior:'';
 }

 function renderScopes(){
  if(!directory)return;
  const checked=new Set([...scopesList.querySelectorAll<HTMLInputElement>('input:checked')].map(i=>i.value));
  scopesList.replaceChildren(...directory.allowedScopes.map(code=>{
   const wrap=el('div',undefined,'admin-role');
   const label=el('label');
   const box=el('input');box.type='checkbox';box.value=code;box.checked=checked.has(code);
   label.append(box,document.createTextNode(' '+scopeLabel(code)));
   wrap.append(label);
   return wrap;
  }));
 }

 function renderKpis(){
  kpiRow.replaceChildren();
  if(!directory)return;
  const activeCount=directory.tokens.filter(t=>t.active).length;
  const inactiveCount=directory.tokens.length-activeCount;
  const add=(label:string,value:string,sub:string)=>{
   const card=el('div',undefined,'margin-kpi-card');
   card.append(el('span',label,'margin-kpi-label'),el('strong',value,'margin-kpi-value'),el('small',sub,'margin-kpi-sub'));
   kpiRow.append(card);
  };
  add('Active tokens',String(activeCount),`${directory.tokens.length} total recorded`);
  add('Revoked / expired',String(inactiveCount),'Inactive credentials');
  add('Allowed v1 scopes',String(directory.allowedScopes.length),directory.allowedScopes.map(scopeLabel).join(', '));
  add('Max lifetime',`${directory.maxLifetimeDays} days`,'Explicit expiry required');
 }

 function renderTokenDetail(token:ApiTokenRecord|undefined){
  tokenDetailHost.replaceChildren();
  if(!token){tokenDetailHost.hidden=true;return;}
  tokenDetailHost.hidden=false;
  const status=tokenStatus(token);
  const headRow=el('div',undefined,'card-heading');
  headRow.append(el('h4',`${token.name} (${token.tokenPrefix}…)`),el('span',status.label,`api-token-status tone-${status.tone}`));
  const facts=el('dl',undefined,'exchange-intake-facts');
  const addFact=(k:string,v:string)=>{facts.append(el('dt',k),el('dd',v));};
  addFact('Account',`${displayName(token.principalName)} (${token.principalLogin})`);
  addFact('Account kind',loginKindLabel(token.loginKind));
  addFact('Scopes',token.scopes.map(scopeLabel).join(', '));
  addFact('Created',`${displayInstant(token.createdAt,o.zone())}${token.createdBy?` · by ${displayName(token.createdBy)}`:''}`);
  addFact('Expires',displayInstant(token.expiresAt,o.zone()));
  if(token.revokedAt){
   addFact('Revoked',`${displayInstant(token.revokedAt,o.zone())}${token.revokedBy?` · by ${displayName(token.revokedBy)}`:''}`);
   if(token.revocationReason)addFact('Revocation reason',revocationReasonLabel(token.revocationReason));
  }
  tokenDetailHost.append(headRow,facts);

  if(token.active){
   const revokeForm=el('form',undefined,'inline-form api-token-revoke-form');revokeForm.dataset.apiTokens='revoke-form';
   const reasonWrap=el('div');
   const reasonLabel=el('label','Revocation reason');reasonLabel.htmlFor='api-token-revoke-reason';
   const reasonInput=el('input');reasonInput.id='api-token-revoke-reason';reasonInput.type='text';reasonInput.required=true;reasonInput.maxLength=200;reasonInput.autocomplete='off';reasonInput.placeholder='e.g. Credential rotated or access ended';reasonInput.dataset.apiTokens='revoke-reason';
   reasonWrap.append(reasonLabel,reasonInput);
   const revokeBtn=el('button','Revoke token immediately','secondary');revokeBtn.type='submit';revokeBtn.dataset.apiTokens='revoke-submit';
   revokeBtn.disabled=o.busy()||!!pending.command;
   revokeForm.append(reasonWrap,revokeBtn);
   revokeForm.onsubmit=event=>{
    event.preventDefault();
    void o.run(async()=>{
     if(pending.command)throw Error('Reconcile the retained token request before revoking another token.');
     const reason=reasonInput.value.trim();
     if(!reason)throw Error('Enter a plain-text reason before revoking this token.');
     const command=pending.begin(`admin/tokens/${token.id}/revoke`,{reason});
     storePending();syncPending();
     await sendCommand(command);
    });
   };
   tokenDetailHost.append(revokeForm);
  }

  tokenDetailHost.append(auditDetails('Audit & technical details',[
   ['Token prefix',token.tokenPrefix],
   ['Token ID',token.id],
   ['Principal ID',token.principalId],
   ['Wire scopes',token.scopes.join(', ')],
  ]));
 }

 function renderTables(){
  tokensTableHost.replaceChildren();auditTableHost.replaceChildren();
  if(!directory)return;

  const tokenRows=directory.tokens.map(t=>{
   const st=tokenStatus(t);
   return [
    t.name,
    `${t.tokenPrefix}…`,
    `${displayName(t.principalName)} (${t.principalLogin})`,
    loginKindLabel(t.loginKind),
    t.scopes.map(scopeLabel).join(', '),
    st.label,
    displayInstant(t.expiresAt,o.zone()),
    displayInstant(t.createdAt,o.zone()),
   ];
  });
  renderRegularTable(
   tokensTableHost,'admin-api-tokens',JSON.stringify([o.profile(),o.zone()]),
   ['Name','Prefix','Account','Kind','Scopes','Status','Expires','Created'],
   tokenRows,[],o.busy,{
    noColumnFilter:[1,6,7],
    onRowActivate:idx=>{
     const picked=directory!.tokens[idx];
     if(!picked)return;
     selectedTokenId=picked.id;
     renderTokenDetail(picked);
    },
   }
  );

  const tokenNameById=new Map(directory.tokens.map(t=>[t.id,`${t.name} (${t.tokenPrefix}…)`]));
  const auditRows=directory.audit.map(a=>{
   const obj=auditDetailObject(a.detail);
   const fallbackName=obj?.name&&obj?.tokenPrefix?`${obj.name} (${obj.tokenPrefix}…)`:obj?.name??(obj?.tokenPrefix?`${obj.tokenPrefix}…`:'Recorded token');
   return [
    displayInstant(a.at,o.zone()),
    eventLabel(a.event),
    tokenNameById.get(a.tokenId)??fallbackName,
    a.actor?displayName(a.actor):'—',
    formatAuditDetail(a.event,a.detail,o.zone()),
   ];
  });
  renderRegularTable(
   auditTableHost,'admin-api-token-audit',JSON.stringify([o.profile(),o.zone()]),
   ['Recorded','Event','Token','By','Details'],
   auditRows,[],o.busy,{noColumnFilter:[0,4]}
  );

  const currentSelected=selectedTokenId?directory.tokens.find(t=>t.id===selectedTokenId):undefined;
  renderTokenDetail(currentSelected);
 }

 function renderEndpointDetail(entry:EndpointEntry|undefined){
  schemaDetailHost.replaceChildren();
  if(!entry){schemaDetailHost.hidden=true;return;}
  schemaDetailHost.hidden=false;
  const header=el('div',undefined,'card-heading');
  header.append(el('h4',`${entry.method} ${entry.path}`),el('span',entry.permissions.length?entry.permissions.map(scopeLabel).join(' · '):'Any valid token','unit-pill'));
  const summary=el('p',sanitizeContractText(entry.summary||'Programmatic endpoint.'),'field-help');
  const meta=el('dl',undefined,'exchange-intake-facts');
  meta.append(el('dt','Required scopes'),el('dd',entry.permissions.length?entry.permissions.map(scopeLabel).join(', '):'Any active v1 token'));
  if(entry.requiredFields.length)meta.append(el('dt','Required JSON fields'),el('dd',entry.requiredFields.join(', ')));
  if(entry.responses.length)meta.append(el('dt','Responses'),el('dd',entry.responses.map(([c,d])=>`${c}${d?' · '+sanitizeContractText(d):''}`).join(' | ')));

  const snippet=curlTemplate(entry);
  const pre=el('pre',snippet,'api-token-curl');
  const copyRow=el('div',undefined,'actions');
  const copyBtn=el('button','Copy curl template','secondary');copyBtn.type='button';
  const status=el('span',undefined,'field-help');status.setAttribute('aria-live','polite');
  copyBtn.onclick=async()=>{
   try{
    if(navigator.clipboard?.writeText){await navigator.clipboard.writeText(snippet);status.textContent='Copied curl template.';}
    else status.textContent='Select and copy the template above.';
   }catch{status.textContent='Clipboard unavailable; select and copy the template above.';}
  };
  copyRow.append(copyBtn,status);
  schemaDetailHost.append(header,summary,meta,pre,copyRow);
 }

 function renderSchema(){
  schemaTableHost.replaceChildren();
  schemaContracts.replaceChildren();
  if(!schemaDoc){schemaSection.hidden=true;return;}
  schemaSection.hidden=false;
  schemaTitle.textContent=`${schemaDoc.info?.title??'Programmatic API'} · v${schemaDoc.info?.version??'1.0.0'} (OpenAPI ${schemaDoc.openapi})`;
  schemaMeta.textContent=sanitizeContractText(schemaDoc.info?.description??'Live programmatic contract served by the managed backend.');
  const contracts=schemaDoc['x-contracts']??{};
  for(const [k,v] of Object.entries(contracts)){
   if(typeof v==='string')schemaContracts.append(el('dt',friendly(k)),el('dd',sanitizeContractText(v)));
  }
  const rows=endpoints.map(ep=>[
   ep.method,
   ep.path,
   ep.permissions.length?ep.permissions.map(scopeLabel).join(', '):'Any valid token',
   sanitizeContractText(ep.summary),
  ]);
  renderRegularTable(
   schemaTableHost,'admin-api-schema',JSON.stringify([schemaDoc.openapi,endpoints.length]),
   ['Method','Endpoint','Required scopes','Summary'],
   rows,[],o.busy,{
    noColumnFilter:[3],
    onRowActivate:idx=>{
     const picked=endpoints[idx];
     if(!picked)return;
     selectedEndpointKey=picked.key;
     renderEndpointDetail(picked);
    },
   }
  );
  renderEndpointDetail(selectedEndpointKey?endpoints.find(e=>e.key===selectedEndpointKey):undefined);
 }

 function render(){
  expiryZoneTag.textContent=o.zone();
  if(!directory){syncPending();return;}
  expiryHelp.textContent=`Choose an explicit expiry instant in your selected time zone (maximum ${directory.maxLifetimeDays} days).`;
  renderKpis();
  renderPrincipals();
  renderScopes();
  renderSecret();
  renderTables();
  if(schemaDoc)renderSchema();
  syncPending();
 }

 async function load():Promise<boolean>{
  const ticket=++loadSeq,actor=o.profile();
  wipeSecret();
  try{
   const read=await o.api<ApiTokenDirectory>('admin/tokens');
   if(ticket!==loadSeq||actor!==o.profile())return false;
   if(!read||!Array.isArray(read.allowedScopes)||!Array.isArray(read.tokens)||!Array.isArray(read.audit))
    throw Error('The API token directory is incomplete. Refresh tokens.');
   directory=read;
   restorePending();
   render();
   return true;
  }catch(error){
   if(ticket!==loadSeq||actor!==o.profile())return false;
   if((error as {status?:number}).status===404){clear();return false;}
   if((error as {code?:string}).code==='access_denied'){clear();o.onDenied();}
   throw error;
  }
 }

 async function sendCommand(command:RequestCommand){
  const owner=o.profile(),sessionEpoch=clearSeq,previouslyUncertain=pending.sending();
  storePending();syncPending();
  let result:IssueResponse|RevokeResponse;
  try{
   result=await o.api<IssueResponse|RevokeResponse>(command.path,{...command.body,operationId:command.operationId});
   if(owner!==o.profile()||pending.command!==command||sessionEpoch!==clearSeq)return;
  }catch(error){
   if(owner!==o.profile()||pending.command!==command)return;
   const code=(error as {code?:string}).code;
   pending.failed(code,previouslyUncertain);storePending();
   if(code==='access_denied'){clear();o.onDenied();}
   else syncPending();
   throw error;
  }
  pending.clear();storePending();
  const issued=command.path==='admin/tokens'?result as IssueResponse:undefined;
  selectedTokenId=result.record?.id??selectedTokenId;
  const loaded=await load();
  if(!loaded||owner!==o.profile()||sessionEpoch!==clearSeq||!directory)return;
  if(issued){
   revealedSecret={token:issued.token??null,name:issued.record.name,prefix:issued.record.tokenPrefix,replayed:issued.replayed};
   renderSecret();
   issueForm.reset();expiryControl.clear();renderPrincipals();renderScopes();
  }
  syncPending();
 }

 issueForm.onsubmit=event=>{
  event.preventDefault();
  void o.run(async()=>{
   if(pending.command)throw Error('Reconcile the retained token request before issuing another token.');
   if(!directory)throw Error('Refresh tokens to verify current administrative access.');
   const principalId=principalSelect.value;
   if(!principalId)throw Error('Choose an enabled person or service account.');
   const name=nameInput.value.trim();
   if(!name)throw Error('Enter a token name.');
   const scopes=[...scopesList.querySelectorAll<HTMLInputElement>('input:checked')].map(i=>i.value);
   if(!scopes.length)throw Error('Select at least one explicit API scope.');
   const expiresAt=await expiryControl.instant();
   const command=pending.begin('admin/tokens',{principalId,name,scopes,expiresAt});
   storePending();syncPending();
   await sendCommand(command);
  });
 };

 retryBtn.onclick=()=>void o.run(async()=>{if(pending.command)await sendCommand(pending.command);});
 discardBtn.onclick=()=>{if(o.busy())return;pending.clear();storePending();syncPending();};
 refreshBtn.onclick=()=>void o.run(async()=>{await load();});
 schemaBtn.onclick=()=>void o.run(async()=>{
  const ticket=loadSeq,actor=o.profile();
  let doc:OpenApiDocument;
  try{
   doc=await o.api<OpenApiDocument>('admin/tokens/schema');
  }catch(error){
   if(ticket===loadSeq&&actor===o.profile()&&(error as {code?:string}).code==='access_denied'){clear();o.onDenied();}
   throw error;
  }
  if(ticket!==loadSeq||actor!==o.profile()||!directory)return;
  if(!doc||typeof doc.openapi!=='string'||!doc.paths||typeof doc.paths!=='object')
   throw Error('The OpenAPI contract response is incomplete.');
  schemaDoc=doc;
  endpoints=parseEndpoints(doc);
  selectedEndpointKey=undefined;
  renderSchema();
 });

 return {
  load,
  clear,
  leave(){wipeSecret();},
  sync(){syncPending();},
  reset(){pending.clear();clear();},
  refresh(){expiryZoneTag.textContent=o.zone();expiryControl.refresh();if(directory)render();},
  syncMembers(){if(directory)renderPrincipals();},
  unconfirmed:()=>!!pending.command,
 };
}
