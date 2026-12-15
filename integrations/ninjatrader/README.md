# Compact 12.15 exit handling

These patches record the transition from the operator-installed Compact 12.08 panel. The complete current source is in src/ninjatrader. See the [operating rules](../../docs/COMPACT.md).

Apply the patch to a copy of the installed `MNQProtectionPanel.cs`. The 12.08 baseline SHA-256 is `1EC16400FD196F0D4C71B2CB4ACF0CCC9F5687F444F3F8C832E29EDA22DE0178`. Build against the installed NinjaTrader libraries and use the normal NinjaScript compile/reload path with the charts flat.

- The manual BE button targets one stop at fee-adjusted break-even or an already tighter stop. It cancels eligible closing-side manual and panel stop/limit orders and waits for cancellation confirmation. Linked orders outside the replacement scope and ATM/strategy-managed orders block replacement.
- If the break-even stop is invalid at the current quote, retain the old orders. If the quote crosses the level after cancellation and no stop remains, submit the standard risk stop when valid and report the fallback.
- A verified closing fill plus a flat account position permits cancellation of remaining manual standalone exits from that trade. Partial exits do not trigger cleanup.
- Integration build and 5,258 existing risk checks passed. The panel methods also passed a mock-account check for cancel and confirmation ordering, long/short stop placement, unrelated orders, and residual exit cleanup after a full fill. The broker lifecycle was not exercised with orders.

## Compact 12.15.1 follow-up

Apply the follow-up patch to Compact 12.15. The 12.15 source SHA-256 hashes are `EE3ACC547DB9EBFF76C97501C28D5C80071648FBAA5008AE4896A0E3DE00050E` for MNQProtectionPanel.cs and `B36872B84EC1068B0B02FB6DC469CDA53BF80636F9B3F43CEB452F780C98C463` for ProtectionMath.cs.

The operator reported that the button could produce no order when the position had no protection. The 12.08 loss-side path had put on a linked stop and limit. The 12.15 no-take request removed that limit but also prevented placement of the initial protective stop. This revision submits one risk-budget stop when break-even is invalid and arms its promotion for the same position. Changing the position or introducing a new exit abandons the pending promotion. Automatic breakout and runner targets remain on their own path. Native Flat can release a finished runner even when an expected quantity from an earlier callback is stale. Flat cleanup also excludes a stop already executing, based on order state and the execution gate.

Validation: 310-source native build, 5,258 existing risk checks and 28 assertions against the panel methods with a mocked account. Cases include unprotected long/short, hold and promote the same stop, terminal references from the previous trade, manual conversion of a runner, and closing-side cleanup. No broker orders were submitted during validation.
