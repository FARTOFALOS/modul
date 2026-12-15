# Compact 12.15 exit handling

This patch targets the operator-installed Compact 12.08 panel. The panel in the repository’s original source distribution is older and has a different order lifecycle.

Apply the patch to a copy of the installed `MNQProtectionPanel.cs`. The 12.08 baseline SHA-256 is `1EC16400FD196F0D4C71B2CB4ACF0CCC9F5687F444F3F8C832E29EDA22DE0178`. Build against the installed NinjaTrader libraries and use the normal NinjaScript compile/reload path with the charts flat.

- The manual BE button targets one stop at fee-adjusted break-even or an already tighter stop. It cancels eligible closing-side manual and panel stop/limit orders and waits for cancellation confirmation. Linked orders outside the replacement scope and ATM/strategy-managed orders block replacement.
- If the break-even stop is invalid at the current quote, retain the old orders. If the quote crosses the level after cancellation and no stop remains, submit the standard risk stop when valid and report the fallback.
- A verified closing fill plus a flat account position permits cancellation of remaining manual standalone exits from that trade. Partial exits do not trigger cleanup.
- Integration build and 5,258 existing risk checks passed. The panel methods also passed a mock-account check for cancel and confirmation ordering, long/short stop placement, unrelated orders, and residual exit cleanup after a full fill. The broker lifecycle was not exercised with orders.
