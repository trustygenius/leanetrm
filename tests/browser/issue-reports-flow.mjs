export async function openIssueReporting({command,wait,click,set,submit,persona,check,idle,url}){
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.body?.dataset.startupState==='ready'&&"+idle);
 await persona('admin');
 await click('#profile-open');await set('#zone','UTC');await submit('#preferences-form');
 await check('access administrator sees the Issue reporting card on Users & access',
  "!document.querySelector('#issue-report-policy-page').hidden&&document.querySelector('#issue-report-policy-page summary').textContent==='Issue reporting'");
}

// Shared by the browser acceptance suite and the feature video recording.
export async function runIssueReportsFlow({wait,click,set,submit,persona,evaluate,check,idle},step=async()=>{}){
 await evaluate("document.querySelector('#issue-report-policy-page details.card').open=true");
 await step('Open Issue reporting policy on Users & access. All data shown is synthetic.','#issue-report-policy-page');
 await set('#issue-report-policy-page [data-issue-report-field="mode"]','automatic');
 await set('#issue-report-policy-page [data-issue-report-field="destination"]','local_database');
 await set('#issue-report-policy-page [data-issue-report-field="dailyLimit"]','20');
 await step('Enable automatic issue reporting to the workspace local database with a daily limit of 20.','#issue-report-policy-page form');
 await submit('#issue-report-policy-page form');
 await wait(idle+"&&document.querySelector('#issue-report-policy-page [role=status]').textContent.includes('Automatic')&&document.querySelector('#issue-report-policy-page [role=status]').textContent.includes('Local database')");
 await check('saving automatic local database policy records the new version and guidance for enabling the assistant tool',
  "/Version \\d+/.test(document.querySelector('#issue-report-policy-page [role=status]').textContent)&&document.querySelector('#issue-report-policy-page [role=status]').textContent.includes('Automatic')&&document.querySelector('#issue-report-policy-page [role=status]').textContent.includes('Local database')&&document.querySelector('#issue-report-policy-page [data-issue-report-note=\"policy\"]').textContent.includes('Submit issue report')");
 await step('The automatic local database policy is active.','#issue-report-policy-page');

 await persona('viewer');
 await check('viewer can open Report an issue even without an external GitHub tracker configured',
  "!document.querySelector('#issue-report-open').hidden");
 await click('#issue-report-open');
 await wait("document.querySelector('#issue-report-dialog').open&&!!document.querySelector('#issue-report-dialog form')");
 await step('A signed-in user opens Report an issue and sees the local database notice.','#issue-report-dialog');
 await set('#issue-report-dialog select[name="kind"]','bug');
 await set('#issue-report-dialog input[name="title"]','Synthetic schedule totals mismatch');
 await set('#issue-report-dialog textarea[name="body"]','Steps: open a synthetic schedule and compare the period total against the line sum.');
 await evaluate("document.querySelector('#issue-report-dialog input[type=checkbox]').checked=true");
 await step('Fill in a synthetic bug report and confirm saving to the local database.','#issue-report-dialog form');
 await submit('#issue-report-dialog form');
 await wait("document.querySelector('#issue-report-dialog .issue-report-status').textContent.includes('Stored locally')");
 await check('submitting under local database policy stores the report locally and lists it in Your reports',
  "document.querySelector('#issue-report-dialog').innerText.includes('Synthetic schedule totals mismatch')&&document.querySelector('#issue-report-dialog').innerText.includes('Stored locally')");
 await step('The bug report is stored locally without leaving the workspace.','#issue-report-dialog');
 await evaluate("document.querySelector('#issue-report-dialog').close()");

 await persona('admin');
 await evaluate("document.querySelector('#issue-report-policy-page details.card').open=true");
 await wait(idle+"&&document.querySelectorAll('#issue-report-policy-page [data-issue-report-table] tbody tr').length>=1");
 await check('administrator sees workspace totals and the submitted bug in the Workspace issue reports table',
  "document.querySelector('#issue-report-policy-page [data-issue-report-summary]').textContent.includes('Stored locally: 1')&&document.querySelector('#issue-report-policy-page [data-issue-report-table]').innerText.includes('Synthetic schedule totals mismatch')");
 await step('The administrator inspects all workspace reports in the shared filterable table.','#issue-report-policy-page [data-issue-report-table]');
 await click('#issue-report-policy-page [data-issue-report-table] tbody tr');
 await wait("document.querySelector('#issue-report-policy-page [data-issue-report-details]').innerText.includes('Steps: open a synthetic schedule')");
 await check('selecting a report row opens full details with plain labels and keeps technical IDs inside Audit & technical details',
  "document.querySelector('#issue-report-policy-page [data-issue-report-details]').innerText.includes('Local database')&&document.querySelector('#issue-report-policy-page [data-issue-report-details]').innerText.includes('Direct')&&!/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i.test(document.body.innerText)");
 await step('Selecting a row opens its description, destination, source and audit disclosure.','#issue-report-policy-page [data-issue-report-details]');
}
