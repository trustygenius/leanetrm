# Changes to booked trades that a second person approves

Merged on `master` in PR #685 (D654). An installation has it once migrations 0581 to 0583 are applied
and a release that contains it is installed.

A workspace can require that somebody else approves a change to a booked trade before
it is saved. The rule is off until an access administrator turns it on.

## Turn it on

1. Under **Administration, Users & access**, give at least one other person the role
   **Trade change approver**. It reads trades and approves changes; it cannot book or
   change anything.
2. On the same page open **Trade change policy**, tick **A second person approves
   changes to booked trades** and save.
3. If traders may correct a new booking alone, state for how many hours after booking.
   Zero means every change needs approval.

The policy applies to every change saved from then on. Each version of it is kept with
its time.

## Send, approve, apply

1. The trader changes the trade where they always do: in the Blotter, a deal ticket,
   the power purchase page or exchange intake. The application says that somebody else
   has to approve the change and asks whether to send it. The trade does not change.
2. The approver opens **Trading, Trade changes**, reads each value now and after the
   change, and approves or rejects it. A rejection needs a reason. The page says when a
   change starts before the last one, because it then replaces older terms as well.
3. The trader opens the same page and chooses **Apply the change**. The trade gets its
   new version, once.

The trader can withdraw a change until it is decided. A change can be approved and
applied for three days after it was sent.

## What needs approval

| Change | Approval |
| --- | --- |
| Any term of a booked future, swap or physical gas trade, its brokers, parties and governing agreement included | Needed |
| Any term of a power purchase, the date the new terms start from included, and its early end | Needed, so also for a memo entered with another start date |
| Only the trader or the memo of a future or a swap; a gas trade records neither | Not needed, except for the first change of a swap booked before agreements were recorded, which gives it one |
| A change within the hours the policy allows after booking | Not needed |
| A new booking | Not needed |

## What the database checks

The rule is a commit-time constraint on the versions of a trade, so it holds for every
way of saving one. A later version is refused with `trade_change_needs_approval`
unless all of these are true:

- the same person sent the same request for the same trade, identical in every term, its
  effective time and its reason;
- the list of changes the approver read is the list the change makes;
- another person approved it, and that person still has an active account that may
  approve;
- three days have not passed;
- the trade is still at the version the change was made from.

People approve, not agents or services. The assistant can prepare a change for a
trader as before; under the rule the database refuses to save it, and the assistant
can neither send it for approval nor approve one.

## Requests

| Request | Meaning |
| --- | --- |
| A change's own route with the header `X-OpenETRM-Trade-Change: send-for-approval` | 202 with the values that change, and the trade as it was; or the ordinary answer when no approval is needed |
| `GET /api/trade-changes` | Every open change and the latest 50 others; needs **AmendTrade** or **ApproveTradeChanges**, and **ReadTrades** and **ReadTradeParties** |
| `POST /api/trade-changes/decide` | `approved`, `rejected` or `withdrawn`, with a note of up to 500 characters |

The routes that take the header are `futures/amend`, `swaps/amend`, `tickets/amend`,
`ppa/amend`, `ppa/terminate` and `exchange-intake/executions/amend`.

## Limits

- New bookings are not covered. A trader can still offset a trade and book it again.
- Two traders who both hold the approver role can approve each other's changes.
- An approval cannot be taken back. It ends after three days, or when the approver
  loses the role or the account.
- Nobody is notified. The approver and the trader look at the page.
- An access administrator can turn the rule off alone. The database keeps who did it
  and when; the page shows when.
- Only the sender can apply an approved change. If they leave, somebody else enters it
  and sends it again.
- An approved change is applied on the market close it was entered on. Where that close
  is no longer open, as after a change entered on live prices, it has to be entered
  again. In the example data a close is another one after each sign-in; a futures or swap
  change is then applied on the close of the same time, a gas or power purchase change may
  have to be entered again.
- If the governing agreement is revised after the approval, the change is no longer the
  one that was approved. It is refused, and has to be entered and sent again.
- If somebody else saves another trade with the request number of a change, the change
  shows as void and has to be entered again. The trade itself stays as it was.
- Sending a swap, gas or power purchase change prepares its schedule in the database.
  No trade uses it until the change is applied, and it stays if the change never is.
- The list names at most 200 values of one change and counts the others.
- A service that changes gas trades is refused while the rule is on.
