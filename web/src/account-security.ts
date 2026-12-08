import {publicText} from './market-view.js';
import {PendingCommand} from './pending-command.js';
import {userTime} from './user-time-display.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type AccountSecurityState={
  hosted:boolean;
  mailConfigured:boolean;
  login?:string;
  passwordMinimum?:number;
  recoveryEmail?:string|null;
  recoveryEmailVerifiedAt?:string|null;
  pendingRecoveryEmail?:string|null;
  pendingExpiresAt?:string|null;
};
export type PasswordChangeResult={changed:boolean;changedAt?:string;revokedOtherSessions:number};
export type RecoveryEmailSentResult={verificationSent:boolean;email:string;expiresAt:string};
export type RecoveryEmailRemovedResult={removed:boolean;hadRecoveryEmail:boolean};

const definiteRejections=new Set([
  'account_input','current_password_invalid','password_unchanged','password_policy',
  'invalid_email','account_email_unchanged','account_mail_rate_limited',
  'account_command_conflict','account_state_changed','hosted_only',
  'credential_unavailable','access_denied','request_format','request_too_large','request_token',
]);

const terminalMailFailures=new Set(['mail_not_configured','mail_refused','mail_rate_limited']);

/** Refusals that prove the server wrote nothing, so the pending request identity can be released. */
export function knownAccountRejection(code:string|undefined):boolean{
  return !!code&&definiteRejections.has(code);
}

/** Whether a 503 recovery-email failure is a confirmed non-replayable provider refusal rather than an uncertain outcome. */
export function isTerminalMailFailure(code:string|undefined):boolean{
  return !!code&&terminalMailFailures.has(code);
}

/** Validate local password change fields before submitting to the backend. */
export function validatePasswordChange(current:string,next:string,confirm:string,minimum:number):string|null{
  if(!current)return 'Enter your current password.';
  if(!next)return 'Enter a new password.';
  if(next.length<minimum)return `Use at least ${minimum} characters for your new password.`;
  if(next!==confirm)return 'New passwords do not match.';
  if(next===current)return 'Choose a new password that differs from your current password.';
  return null;
}

/** Plain-language summary after a password change succeeds. */
export function passwordChangedSummary(revokedOtherSessions:number):string{
  if(revokedOtherSessions<=0)return 'Password changed. No other sessions were active.';
  if(revokedOtherSessions===1)return 'Password changed. 1 other session was signed out.';
  return `Password changed. ${revokedOtherSessions} other sessions were signed out.`;
}

/** Plain-language message for account security error codes. */
export function accountErrorMessage(code:string|undefined,minimum?:number):string|undefined{
  switch(code){
    case 'current_password_invalid':return 'Your current password is incorrect.';
    case 'password_unchanged':return 'Choose a new password that differs from your current password.';
    case 'password_policy':return minimum?`Use at least ${minimum} characters for your new password.`:'Your new password does not meet the workspace minimum length.';
    case 'invalid_email':return 'Enter a valid email address.';
    case 'account_email_unchanged':return 'That email address is already your verified recovery email.';
    case 'account_mail_rate_limited':return 'Too many verification emails were requested recently. Wait a moment and try again.';
    case 'mail_not_configured':return 'Outbound email is not configured for this workspace.';
    case 'mail_refused':return 'The outbound mail provider refused the verification email. Check the address or contact your workspace administrator.';
    case 'mail_rate_limited':return 'The outbound mail provider rate-limited this request. Wait a moment and submit again.';
    case 'credential_unavailable':return 'Account security key storage is unavailable in this workspace. Contact your workspace administrator.';
    case 'account_command_conflict':return 'That request was already used for a different account change. Refresh your profile and try again.';
    case 'account_state_changed':return 'Your account security settings changed while saving. Refresh your profile and try again.';
    case 'hosted_only':return 'Account security settings are available only in a hosted workspace.';
    case 'account_input':return 'Check the required fields and try again.';
    default:return undefined;
  }
}

export function recoveryEmailSummaryState(state:AccountSecurityState){
  const hasVerified=typeof state.recoveryEmail==='string'&&state.recoveryEmail.length>0;
  const hasPending=typeof state.pendingRecoveryEmail==='string'&&state.pendingRecoveryEmail.length>0;
  return {hasVerified,hasPending,canRemove:hasVerified||hasPending};
}

/** Hosted account security controls inside the profile dialog (password change and verified recovery email). */
export function setupAccountSecurity(options:{
  api:Api;
  act:(work:()=>Promise<void>)=>Promise<void>;
  busy:()=>boolean;
  zone:()=>string;
  identity:()=>string;
  hosted:()=>boolean;
}){
  const get=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T;
  const input=(id:string)=>get<HTMLInputElement>(id);
  const passwordPending=new PendingCommand(knownAccountRejection);
  const recoveryPending=new PendingCommand(knownAccountRejection);
  let state:AccountSecurityState|undefined,generation=0,recoveryKind:'set'|'remove'|undefined;

  function setError(message=''){
    const el=get('profile-security-error');
    el.textContent=publicText(message);
    el.hidden=!message;
  }
  function setStatus(nodes:string|(string|Node)[]){
    const el=get('profile-security-status');
    el.replaceChildren();
    if(typeof nodes==='string'){
      el.textContent=publicText(nodes);
      el.hidden=!nodes;
    }else{
      for(const part of nodes)el.append(typeof part==='string'?document.createTextNode(publicText(part)):part);
      el.hidden=nodes.length===0;
    }
  }
  function clearPasswordInputs(){
    input('profile-current-password').value='';
    input('profile-new-password').value='';
    input('profile-confirm-password').value='';
  }
  function clearPendingPassword(){
    passwordPending.clear();
  }
  function clearPendingRecovery(){
    recoveryPending.clear();
    recoveryKind=undefined;
  }

  function renderRecovery(){
    const section=get('profile-security');
    if(!state?.hosted){section.hidden=true;return;}
    section.hidden=false;
    get('profile-password-form').hidden=false;
    get('profile-recovery-box').hidden=false;
    const min=state.passwordMinimum??15;
    input('profile-new-password').minLength=min;
    get('profile-security-account').textContent=publicText(state.login?`Signed in as ${state.login}.`:'Signed in to this hosted workspace.');
    get('profile-new-password-help').textContent=publicText(`At least ${min} characters. Changing your password signs out all other active sessions.`);

    const verified=get('profile-recovery-verified');
    verified.replaceChildren();
    const {hasVerified,hasPending,canRemove}=recoveryEmailSummaryState(state);
    if(hasVerified){
      verified.append(document.createTextNode(publicText(`Verified recovery email: ${state.recoveryEmail}`)));
      if(state.recoveryEmailVerifiedAt){
        verified.append(document.createTextNode(' (verified '),userTime(state.recoveryEmailVerifiedAt,options.zone()),document.createTextNode(').'));
      }else{
        verified.append(document.createTextNode('.'));
      }
    }else{
      verified.textContent='No recovery email is set for this account.';
    }

    const pendingInfo=get('profile-recovery-pending-info');
    pendingInfo.replaceChildren();
    if(hasPending){
      pendingInfo.hidden=false;
      pendingInfo.append(document.createTextNode(publicText(`Verification link pending for ${state.pendingRecoveryEmail}`)));
      if(state.pendingExpiresAt){
        pendingInfo.append(document.createTextNode(' (expires '),userTime(state.pendingExpiresAt,options.zone()),document.createTextNode(').'));
      }else{
        pendingInfo.append(document.createTextNode('.'));
      }
    }else{
      pendingInfo.hidden=true;
    }

    get('profile-recovery-form').hidden=!state.mailConfigured;
    get('profile-recovery-unavailable').hidden=state.mailConfigured;
    get('profile-recovery-email-label').textContent=hasVerified?'New recovery email':'Recovery email';
    const removeBtn=get<HTMLButtonElement>('profile-recovery-remove');
    removeBtn.hidden=!canRemove;
    removeBtn.textContent=hasVerified?'Remove recovery email':'Cancel pending verification';
    sync();
  }

  function sync(){
    const busy=options.busy();
    const pwHeld=!!passwordPending.command;
    const recHeld=!!recoveryPending.command;
    get('profile-password-pending').hidden=!pwHeld;
    for(const id of ['profile-current-password','profile-new-password','profile-confirm-password','profile-password-submit']){
      get<HTMLInputElement|HTMLButtonElement>(id).disabled=busy||pwHeld;
    }
    get<HTMLButtonElement>('profile-password-retry').disabled=busy;
    get<HTMLButtonElement>('profile-password-discard').disabled=busy;

    get('profile-recovery-retry-box').hidden=!recHeld;
    if(recHeld){
      get('profile-recovery-retry-text').textContent=recoveryKind==='remove'
        ?'We could not confirm whether your recovery email was removed. Retry sends the same request safely.'
        :'We could not confirm whether the verification email was sent. Retry sends the same request safely without sending a duplicate link.';
    }
    get<HTMLInputElement>('profile-recovery-email').disabled=busy||recHeld;
    get<HTMLButtonElement>('profile-recovery-submit').disabled=busy||recHeld;
    get<HTMLButtonElement>('profile-recovery-remove').disabled=busy||recHeld;
    get<HTMLButtonElement>('profile-recovery-retry').disabled=busy;
    get<HTMLButtonElement>('profile-recovery-discard').disabled=busy;
  }

  async function load(preserveStatus=false){
    const section=get('profile-security');
    if(!options.hosted()){
      state=undefined;
      section.hidden=true;
      return;
    }
    const request=++generation,identity=options.identity();
    const current=()=>request===generation&&identity===options.identity();
    if(!preserveStatus){setError();setStatus('');}
    try{
      const next=await options.api<AccountSecurityState>('account/security');
      if(!current())return;
      state=next;
      renderRecovery();
    }catch(error){
      if(!current())return;
      state=undefined;
      section.hidden=false;
      get('profile-password-form').hidden=true;
      get('profile-recovery-box').hidden=true;
      get('profile-security-account').textContent='';
      const err=error as {code?:string;message?:string};
      setError(accountErrorMessage(err.code)??(error instanceof Error?error.message:'Account security details could not be loaded.'));
    }
  }

  async function sendPasswordChange(){
    const command=passwordPending.command,identity=options.identity();
    if(!command)return;
    const previouslyUncertain=passwordPending.sending();
    setError();setStatus('');sync();
    try{
      const res=await options.api<PasswordChangeResult>(command.path,{...command.body,operationId:command.operationId});
      if(identity!==options.identity()||passwordPending.command!==command)return;
      clearPendingPassword();
      clearPasswordInputs();
      setStatus(passwordChangedSummary(res.revokedOtherSessions));
      sync();
    }catch(error){
      if(identity!==options.identity()||passwordPending.command!==command)return;
      const err=error as {code?:string;status?:number;details?:{code?:string};message?:string};
      const detailCode=err.code??err.details?.code;
      passwordPending.failed(err.code,previouslyUncertain);
      if(passwordPending.command){
        setError('We could not confirm whether your password changed. Retry sends the same request safely, or discard to cancel.');
      }else{
        setError(accountErrorMessage(detailCode,state?.passwordMinimum)??(error instanceof Error?error.message:'Your password could not be changed.'));
      }
      sync();
    }
  }

  async function sendRecoveryCommand(){
    const command=recoveryPending.command,identity=options.identity(),kind=recoveryKind;
    if(!command||!kind)return;
    const previouslyUncertain=recoveryPending.sending();
    setError();setStatus('');sync();
    try{
      if(kind==='set'){
        const res=await options.api<RecoveryEmailSentResult>(command.path,{...command.body,operationId:command.operationId});
        if(identity!==options.identity()||recoveryPending.command!==command)return;
        clearPendingRecovery();
        input('profile-recovery-email').value='';
        await load(true);
        setStatus([
          `Verification link sent to ${res.email}. Open it before `,
          userTime(res.expiresAt,options.zone()),
          ' to confirm.',
        ]);
      }else{
        const res=await options.api<RecoveryEmailRemovedResult>(command.path,{...command.body,operationId:command.operationId});
        if(identity!==options.identity()||recoveryPending.command!==command)return;
        clearPendingRecovery();
        await load(true);
        setStatus(res.hadRecoveryEmail?'Recovery email removed.':'Pending verification cancelled.');
      }
      sync();
    }catch(error){
      if(identity!==options.identity()||recoveryPending.command!==command)return;
      const err=error as {code?:string;status?:number;details?:{code?:string};message?:string};
      const detailCode=err.code??err.details?.code;
      // Clear the kept operationId only for confirmed non-replayable provider refusals (mail_not_configured,
      // mail_refused, mail_rate_limited); retain it for uncertain outcomes (mail_outcome_unknown, mail_unavailable,
      // request_cancelled, or transport drops) so Retry recovers the original receipt without duplicating email.
      if(kind==='set'&&err.status===503&&isTerminalMailFailure(detailCode)){
        clearPendingRecovery();
        await load(true);
        setError(accountErrorMessage(detailCode)??(error instanceof Error?error.message:'The verification email could not be sent right now. Try again shortly.'));
      }else{
        recoveryPending.failed(err.code,previouslyUncertain);
        if(recoveryPending.command){
          setError('We could not confirm the update. Retry sends the same request safely.');
        }else{
          setError(accountErrorMessage(detailCode)??(error instanceof Error?error.message:'Your recovery email could not be updated.'));
        }
      }
      sync();
    }
  }

  get<HTMLFormElement>('profile-password-form').onsubmit=event=>{
    event.preventDefault();
    if(options.busy()||passwordPending.command)return;
    const current=input('profile-current-password').value;
    const next=input('profile-new-password').value;
    const confirm=input('profile-confirm-password').value;
    const validation=validatePasswordChange(current,next,confirm,state?.passwordMinimum??15);
    if(validation){setError(validation);return;}
    passwordPending.begin('account/password',{currentPassword:current,newPassword:next});
    void options.act(sendPasswordChange);
  };
  get('profile-password-retry').onclick=()=>{if(!options.busy()&&passwordPending.command)void options.act(sendPasswordChange);};
  get('profile-password-discard').onclick=()=>{if(options.busy())return;clearPendingPassword();clearPasswordInputs();setError();sync();};

  get<HTMLFormElement>('profile-recovery-form').onsubmit=event=>{
    event.preventDefault();
    if(options.busy()||recoveryPending.command)return;
    const email=input('profile-recovery-email').value.trim();
    if(!email){setError('Enter a valid email address.');return;}
    recoveryKind='set';
    recoveryPending.begin('account/recovery-email',{email});
    void options.act(sendRecoveryCommand);
  };
  get('profile-recovery-remove').onclick=()=>{
    if(options.busy()||recoveryPending.command)return;
    recoveryKind='remove';
    recoveryPending.begin('account/recovery-email/remove',{});
    void options.act(sendRecoveryCommand);
  };
  get('profile-recovery-retry').onclick=()=>{if(!options.busy()&&recoveryPending.command)void options.act(sendRecoveryCommand);};
  get('profile-recovery-discard').onclick=()=>{if(options.busy())return;clearPendingRecovery();setError();sync();};

  return {
    load:()=>load(false),
    sync,
    refresh(){if(state?.hosted)renderRecovery();},
    hide(){
      generation++;
      clearPendingPassword();
      clearPasswordInputs();
      input('profile-recovery-email').value='';
      setError();
      setStatus('');
      sync();
    },
    reset(){
      generation++;
      state=undefined;
      clearPendingPassword();
      clearPendingRecovery();
      clearPasswordInputs();
      input('profile-recovery-email').value='';
      setError();
      setStatus('');
      get('profile-security').hidden=true;
      sync();
    },
  };
}
