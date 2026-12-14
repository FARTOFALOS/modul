# modul

Claude Code loads this file; the shared entry for all agents is [`AGENTS.md`](AGENTS.md).

## Git: every change goes to `dev` (operator 14.12.2026, all his repositories)

- Commit each change as soon as it is made, with a message that says what changed and why, and push it at once:
  `git push origin HEAD:dev`. Work done in a worktree or a side branch is merged into `dev` and pushed the same way.
- Never push to the default branch (`main` / `master`) and never force-push `dev`. Once a week, or when the operator
  says, one pull request `dev → main` is reviewed and merged.
- A change the operator rejects is undone with `git revert` and the reason in its message, not deleted, so the next
  agent sees it was tried.
- Never commit secrets, tokens, passwords, personal data or large data files.
- Codex (reads `AGENTS.md`) and Claude Code (reads `CLAUDE.md`) follow the same rule.
