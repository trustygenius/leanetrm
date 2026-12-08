import test from 'node:test';
import assert from 'node:assert/strict';
import {
  accountErrorMessage,
  isTerminalMailFailure,
  knownAccountRejection,
  passwordChangedSummary,
  recoveryEmailSummaryState,
  validatePasswordChange,
} from '../dist/account-security.js';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};

const profileSecurityHtml=`<section id="profile-security" class="profile-security" hidden>
  <h3 id="profile-security-title" tabindex="-1">Account security</h3>
  <p id="profile-security-account"></p>
  <p id="profile-security-error" role="alert" hidden></p>
  <p id="profile-security-status" role="status" hidden></p>
  <form id="profile-password-form">
    <input id="profile-current-password" type="password">
    <input id="profile-new-password" type="password">
    <p id="profile-new-password-help"></p>
    <input id="profile-confirm-password" type="password">
    <button id="profile-password-submit" type="submit">Change password</button>
    <div id="profile-password-pending" hidden>
      <button id="profile-password-retry" type="button">Retry password change</button>
      <button id="profile-password-discard" type="button">Discard</button>
    </div>
  </form>
  <div id="profile-recovery-box">
    <p id="profile-recovery-verified"></p>
    <p id="profile-recovery-pending-info" hidden></p>
    <form id="profile-recovery-form" hidden>
      <label id="profile-recovery-email-label" for="profile-recovery-email">Recovery email</label>
      <input id="profile-recovery-email" type="email">
      <button id="profile-recovery-submit" type="submit">Send verification link</button>
    </form>
    <p id="profile-recovery-unavailable" hidden>Outbound email is not configured for this workspace.</p>
    <button id="profile-recovery-remove" type="button" hidden>Remove recovery email</button>
    <div id="profile-recovery-retry-box" hidden>
      <p id="profile-recovery-retry-text"></p>
      <button id="profile-recovery-retry" type="button">Retry request</button>
      <button id="profile-recovery-discard" type="button">Discard</button>
    </div>
  </div>
</section>`;

test('password change validation enforces minimum length, confirmation match and difference from current password',()=>{
  assert.match(validatePasswordChange('','SyntheticPass123','SyntheticPass123',15),/current password/i);
  assert.match(validatePasswordChange('OldPassword12345','','',15),/new password/i);
  assert.match(validatePasswordChange('OldPassword12345','short','short',15),/at least 15 characters/i);
  assert.match(validatePasswordChange('OldPassword12345','SyntheticPass1234','DifferentPass1234',15),/do not match/i);
  assert.match(validatePasswordChange('OldPassword12345','OldPassword12345','OldPassword12345',15),/differs from your current password/i);
  assert.equal(validatePasswordChange('OldPassword12345','NewSyntheticPass15!','NewSyntheticPass15!',15),null);
});

test('password change summary describes revoked sibling sessions clearly',()=>{
  assert.equal(passwordChangedSummary(0),'Password changed. No other sessions were active.');
  assert.equal(passwordChangedSummary(1),'Password changed. 1 other session was signed out.');
  assert.equal(passwordChangedSummary(3),'Password changed. 3 other sessions were signed out.');
});

test('definite account rejections release kept commands while uncertain failures retain them',()=>{
  for(const code of ['current_password_invalid','password_unchanged','password_policy','invalid_email','account_email_unchanged','account_mail_rate_limited','account_command_conflict','account_state_changed','credential_unavailable']){
    assert.equal(knownAccountRejection(code),true,code);
  }
  for(const code of [undefined,'response_unknown','mail_unavailable','mail_outcome_unknown','request_cancelled']){
    assert.equal(knownAccountRejection(code),false,String(code));
  }
  for(const code of ['mail_not_configured','mail_refused','mail_rate_limited']){
    assert.equal(isTerminalMailFailure(code),true,code);
  }
  for(const code of [undefined,'mail_unavailable','mail_outcome_unknown','request_cancelled']){
    assert.equal(isTerminalMailFailure(code),false,String(code));
  }
});

test('account error messages use plain operational language without raw wire codes',()=>{
  for(const code of ['current_password_invalid','password_unchanged','password_policy','invalid_email','account_email_unchanged','account_mail_rate_limited','mail_not_configured','mail_refused','mail_rate_limited','credential_unavailable','account_command_conflict','account_state_changed','hosted_only','account_input']){
    const text=accountErrorMessage(code,15);
    assert.ok(text&&text.length>10,code);
    assert.doesNotMatch(text,/[a-z]+_[a-z]+/,`raw wire code leaked for ${code}: ${text}`);
  }
  assert.match(accountErrorMessage('password_policy',15),/15 characters/);
});

test('recovery email summary state distinguishes verified, pending and empty accounts',()=>{
  assert.deepEqual(recoveryEmailSummaryState({hosted:true,mailConfigured:true,recoveryEmail:null,pendingRecoveryEmail:null}),{hasVerified:false,hasPending:false,canRemove:false});
  assert.deepEqual(recoveryEmailSummaryState({hosted:true,mailConfigured:false,recoveryEmail:'u@example.invalid',pendingRecoveryEmail:null}),{hasVerified:true,hasPending:false,canRemove:true});
  assert.deepEqual(recoveryEmailSummaryState({hosted:true,mailConfigured:true,recoveryEmail:null,pendingRecoveryEmail:'p@example.invalid'}),{hasVerified:false,hasPending:true,canRemove:true});
});

test('hosted profile security renders timestamps in the user time zone, refreshes live, distinguishes terminal vs uncertain 503s, and clears passwords on success or close',browser,()=>withBrowserPage(profileSecurityHtml,async evaluate=>{
  const outcome=await evaluate(`(async()=>{
    const {setupAccountSecurity}=await import('/account-security.js');
    const {refreshUserTimes}=await import('/user-time-display.js');
    const calls=[];
    let failNextPassword=true;
    let emailAttempt=0;
    let securityState={
      hosted:true,
      mailConfigured:true,
      login:'synthetic_trader',
      passwordMinimum:15,
      recoveryEmail:'trader@example.invalid',
      recoveryEmailVerifiedAt:'2026-01-01T00:30:00Z',
      pendingRecoveryEmail:'next@example.invalid',
      pendingExpiresAt:'2026-01-01T01:00:00Z',
    };
    const widget=setupAccountSecurity({
      hosted:()=>true,
      busy:()=>false,
      zone:()=>'America/Chicago',
      identity:()=>'ws:trader',
      act:work=>work(),
      api:async(path,body)=>{
        calls.push({path,body});
        if(path==='account/security')return securityState;
        if(path==='account/password'){
          if(failNextPassword){failNextPassword=false;throw Object.assign(Error('We could not confirm the result.'),{code:'response_unknown'});}
          return {changed:true,revokedOtherSessions:2};
        }
        if(path==='account/recovery-email'){
          emailAttempt++;
          if(emailAttempt===1)throw Object.assign(Error('Delivery was not confirmed.'),{status:503,details:{code:'mail_outcome_unknown'}});
          if(emailAttempt===2)return {verificationSent:true,email:body.email,expiresAt:'2026-01-01T02:00:00Z'};
          throw Object.assign(Error('Provider refused.'),{status:503,details:{code:'mail_refused'}});
        }
        if(path==='account/recovery-email/remove'){
          securityState={...securityState,recoveryEmail:null,recoveryEmailVerifiedAt:null,pendingRecoveryEmail:null,pendingExpiresAt:null};
          return {removed:true,hadRecoveryEmail:true};
        }
        throw Error('unexpected '+path);
      },
    });
    await widget.load();
    const initialVerified=document.querySelector('#profile-recovery-verified').textContent;
    const initialPending=document.querySelector('#profile-recovery-pending-info').textContent;
    refreshUserTimes(document,'Asia/Tokyo');
    const tokyoVerified=document.querySelector('#profile-recovery-verified').textContent;

    // Submit password change -> uncertain failure keeps operationId for retry, then retry succeeds with same operationId and clears inputs.
    document.querySelector('#profile-current-password').value='OldSyntheticPassword1!';
    document.querySelector('#profile-new-password').value='NewSyntheticPassword2!';
    document.querySelector('#profile-confirm-password').value='NewSyntheticPassword2!';
    document.querySelector('#profile-password-form').requestSubmit();
    await new Promise(r=>setTimeout(r,20));
    const pendingVisible=!document.querySelector('#profile-password-pending').hidden;
    document.querySelector('#profile-password-retry').click();
    await new Promise(r=>setTimeout(r,20));
    const pwCalls=calls.filter(c=>c.path==='account/password');
    const pwStatus=document.querySelector('#profile-security-status').textContent;
    const clearedInputs=[
      document.querySelector('#profile-current-password').value,
      document.querySelector('#profile-new-password').value,
      document.querySelector('#profile-confirm-password').value,
    ];

    // Uncertain 503 (mail_outcome_unknown) RETAINS kept operationId for safe Retry; Retry sends the exact same operationId.
    document.querySelector('#profile-recovery-email').value='uncertain@example.invalid';
    document.querySelector('#profile-recovery-form').requestSubmit();
    await new Promise(r=>setTimeout(r,20));
    const retryShownAfterUncertain=!document.querySelector('#profile-recovery-retry-box').hidden;
    document.querySelector('#profile-recovery-retry').click();
    await new Promise(r=>setTimeout(r,20));
    const recCallsAfterRetry=calls.filter(c=>c.path==='account/recovery-email').map(c=>c.body.operationId);

    // Terminal 503 (mail_refused) CLEARS kept operationId so user can submit again for a fresh link.
    document.querySelector('#profile-recovery-email').value='refused@example.invalid';
    document.querySelector('#profile-recovery-form').requestSubmit();
    await new Promise(r=>setTimeout(r,20));
    const retryHiddenAfterRefused=document.querySelector('#profile-recovery-retry-box').hidden;
    const errorAfterRefused=document.querySelector('#profile-security-error').textContent;

    // Remove recovery email clears verified and pending state.
    document.querySelector('#profile-recovery-remove').click();
    await new Promise(r=>setTimeout(r,20));
    const afterRemove=document.querySelector('#profile-recovery-verified').textContent;
    const removeHiddenAfter=document.querySelector('#profile-recovery-remove').hidden;

    // Hide wipes any unsent typed password.
    document.querySelector('#profile-current-password').value='LeftoverSecret';
    widget.hide();
    const wipedAfterHide=document.querySelector('#profile-current-password').value;

    return {initialVerified,initialPending,tokyoVerified,pendingVisible,pwOps:pwCalls.map(c=>c.body.operationId),pwStatus,clearedInputs,retryShownAfterUncertain,recCallsAfterRetry,retryHiddenAfterRefused,errorAfterRefused,afterRemove,removeHiddenAfter,wipedAfterHide};
  })()`);
  assert.match(outcome.initialVerified,/trader@example\.invalid/);
  assert.match(outcome.initialVerified,/Dec 31, 2025, 6:30 PM CST/);
  assert.doesNotMatch(outcome.initialVerified,/2026-01-01T00:30:00Z/);
  assert.match(outcome.initialPending,/next@example\.invalid/);
  assert.match(outcome.tokyoVerified,/Jan 1, 2026, 9:30 AM GMT\+9/);
  assert.equal(outcome.pendingVisible,true);
  assert.equal(outcome.pwOps.length,2);
  assert.equal(outcome.pwOps[0],outcome.pwOps[1],'retry must reuse exact D238 operationId');
  assert.equal(outcome.pwStatus,'Password changed. 2 other sessions were signed out.');
  assert.deepEqual(outcome.clearedInputs,['','','']);
  assert.equal(outcome.retryShownAfterUncertain,true,'uncertain 503 must keep Retry open');
  assert.equal(outcome.recCallsAfterRetry.length,2);
  assert.equal(outcome.recCallsAfterRetry[0],outcome.recCallsAfterRetry[1],'recovery retry must reuse exact operationId');
  assert.equal(outcome.retryHiddenAfterRefused,true,'terminal mail_refused 503 must release kept operationId');
  assert.match(outcome.errorAfterRefused,/refused/i);
  assert.equal(outcome.afterRemove,'No recovery email is set for this account.');
  assert.equal(outcome.removeHiddenAfter,true);
  assert.equal(outcome.wipedAfterHide,'');
}));

test('profile security stays hidden in non-hosted preview, shows load errors visibly, and hides email form when mail is unconfigured',browser,()=>withBrowserPage(profileSecurityHtml,async evaluate=>{
  const res=await evaluate(`(async()=>{
    const {setupAccountSecurity}=await import('/account-security.js');
    let hosted=false,failLoad=false;
    const widget=setupAccountSecurity({
      hosted:()=>hosted,
      busy:()=>false,
      zone:()=>'UTC',
      identity:()=>'ws:user',
      act:work=>work(),
      api:async()=>{
        if(failLoad)throw Error('Security endpoint unreachable.');
        return {hosted:true,mailConfigured:false,login:'eval_user',passwordMinimum:15,recoveryEmail:'kept@example.invalid',recoveryEmailVerifiedAt:null,pendingRecoveryEmail:null,pendingExpiresAt:null};
      },
    });
    await widget.load();
    const hiddenInPreview=document.querySelector('#profile-security').hidden;
    hosted=true;failLoad=true;
    await widget.load();
    const errorVisibleOnLoadFail=!document.querySelector('#profile-security').hidden
      &&!document.querySelector('#profile-security-error').hidden
      &&document.querySelector('#profile-password-form').hidden
      &&document.querySelector('#profile-recovery-box').hidden;
    failLoad=false;
    await widget.load();
    return {
      hiddenInPreview,
      errorVisibleOnLoadFail,
      shownInHosted:!document.querySelector('#profile-security').hidden,
      formsRestored:!document.querySelector('#profile-password-form').hidden&&!document.querySelector('#profile-recovery-box').hidden,
      emailFormHidden:document.querySelector('#profile-recovery-form').hidden,
      unavailableShown:!document.querySelector('#profile-recovery-unavailable').hidden,
      removeStillShown:!document.querySelector('#profile-recovery-remove').hidden,
    };
  })()`);
  assert.equal(res.hiddenInPreview,true);
  assert.equal(res.errorVisibleOnLoadFail,true);
  assert.equal(res.shownInHosted,true);
  assert.equal(res.formsRestored,true);
  assert.equal(res.emailFormHidden,true);
  assert.equal(res.unavailableShown,true);
  assert.equal(res.removeStillShown,true);
}));
