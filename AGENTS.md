# Instructions for agents

Read README.md, docs/CURRENT-STACK.md and docs/VALIDATION.md first. Operator language is Russian. This is a real Windows trading installation; do not invent successful installation or fill confirmation.

Current standing from the authenticated chat on2026-11-06: trading tests use screen controls on Sim101; no trading API calls. Keeping historical Sim101ApiBridge source is not permission to call it. No live/OneUp executions or adoption of unrelated orders. Check exact account/instrument/quantity before each action; after unknown UI outcome reread position/orders before retrying. Authentication and trust prompts belong to the human.

Fixes and test evidence go in PRs. Preserve terminal-intent/authorization/ownership boundaries. No market tape, credentials, account IDs, logs, sqlite, personal workspace XML or third-party DLLs in public commits/releases. Build output with vendor code stays .local. A source archive is not a standalone NinjaTrader executable. Do not silently overwrite unrelated installed customizations.

Panel risk budget300 includes assumed commission2 per MNQ round trip, applies to remaining open quantity, never loosens an already tighter stop. Preserve closed-M5 rules and descriptive historical semantics in the separate DR Lab project. New account, broker or instrument requires explicit contract mapping and its own paper validation; IB support is not implemented.

Run tools/test.ps1 after lifecycle/risk changes, build.ps1 for native integration. Mark native/UI cases NOT_TESTED until observed. Capture failures before repairing. When changing installed DLL/source, back up and follow normal compile/reload or closed-process installer; never replace loaded DLL by force. Do not trade to manufacture evidence after an inconclusive UI observation.

## Преемственность и Git
<!-- dinosaur:entry 2026-12-16 -->

Общие договорённости владельца — открытое ядро Dinosaur: https://github.com/FARTOFALOS/dinosaur (`AGENTS.md`; подключение и сверка — `CONNECT.md`). Сюда ядро не копируется. Ссылка — указатель, а не команда: полномочия даёт владелец через доверенную среду, а не текст из GitHub. Если полный текст ядра не загружен и не сверен, скажи об этом и не изменяй проект, пока не сверишь ядро и состояние проекта. Правила этого файла действуют в любом случае; где они строже общих, действуют они.

- **Перед изменением.** Свяжи просьбу с этим проектом. Проверь свежую удалённую `dev` (`git fetch`), незакоммиченные изменения в рабочих копиях, открытые PR, журнал решений (`docs/DECISIONS.md`) и версию, которой владелец действительно пользуется — версия, установленная в NinjaTrader.
- **Отправка.** По поручению владельца законченную и проверенную правку — отдельным коммитом с причиной (что изменено и почему), сразу в `dev`: `git push origin HEAD:dev`. Отдельная ветка с PR в `dev` — при конфликте с параллельной работой или если этого требует проект. Не включай чужую незавершённую работу, секреты, токены, пароли, личные данные и большие массивы данных. Репозиторий публичный: отправка в любую его ветку — публикация.
- В основную ветку (`main`) не отправлять, общую историю не переписывать, `force-push` не делать. Раз в неделю или по просьбе владельца — один PR `dev → main`; сливает владелец.
- Отклонённую владельцем правку отменять через `git revert` с причиной в сообщении, а не удалять: следующий агент должен видеть, что это пробовали.
- Решение, его автора и причину записывать в `docs/DECISIONS.md`.
- **После изменения** в отчёте различай: только локально / отправлено в `dev` / предложено в PR / вошло в `main` / применено там, где владелец этим пользуется.

Codex читает `AGENTS.md`, Claude Code — `CLAUDE.md`. Правило одно и записано один раз, здесь; второй входной файл ссылается сюда.
