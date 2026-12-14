# Instructions for agents

Read README.md, docs/CURRENT-STACK.md and docs/VALIDATION.md first. Operator language is Russian. This is a real Windows trading installation; do not invent successful installation or fill confirmation.

Current standing from the authenticated chat on2026-11-06: trading tests use screen controls on Sim101; no trading API calls. Keeping historical Sim101ApiBridge source is not permission to call it. No live/OneUp executions or adoption of unrelated orders. Check exact account/instrument/quantity before each action; after unknown UI outcome reread position/orders before retrying. Authentication and trust prompts belong to the human.

Fixes and test evidence go in PRs. Preserve terminal-intent/authorization/ownership boundaries. No market tape, credentials, account IDs, logs, sqlite, personal workspace XML or third-party DLLs in public commits/releases. Build output with vendor code stays .local. A source archive is not a standalone NinjaTrader executable. Do not silently overwrite unrelated installed customizations.

Panel risk budget300 includes assumed commission2 per MNQ round trip, applies to remaining open quantity, never loosens an already tighter stop. Preserve closed-M5 rules and descriptive historical semantics in the separate DR Lab project. New account, broker or instrument requires explicit contract mapping and its own paper validation; IB support is not implemented.

Run tools/test.ps1 after lifecycle/risk changes, build.ps1 for native integration. Mark native/UI cases NOT_TESTED until observed. Capture failures before repairing. When changing installed DLL/source, back up and follow normal compile/reload or closed-process installer; never replace loaded DLL by force. Do not trade to manufacture evidence after an inconclusive UI observation.

## Git: every change goes to `dev` (operator 14.12.2026, all his repositories)

- Commit each change as soon as it is made, with a message that says what changed and why, and push it at once:
  `git push origin HEAD:dev`. Work done in a worktree or a side branch is merged into `dev` and pushed the same way.
- Never push to the default branch (`main` / `master`) and never force-push `dev`. Once a week, or when the operator
  says, one pull request `dev → main` is reviewed and merged.
- A change the operator rejects is undone with `git revert` and the reason in its message, not deleted, so the next
  agent sees it was tried.
- Never commit secrets, tokens, passwords, personal data or large data files.
- Codex (reads `AGENTS.md`) and Claude Code (reads `CLAUDE.md`) follow the same rule.
