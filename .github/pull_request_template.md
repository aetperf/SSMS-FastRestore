## What and why

<!-- What this pull request changes, and why. Link the issue it closes: "Closes #123". -->

## How it was tested

<!-- The scripts run and what you checked by hand. Tick what applies, delete what does not. -->

- [ ] `.\scripts\build.ps1`: both generations build, the unit tests pass
- [ ] `.\scripts\ui-smoke.ps1` (any UI change): screenshots looked at, light, dark and blue
- [ ] Tried in SSMS: version(s) <!-- 22 / 21 / 20 -->, on SQL Server <!-- version -->
- [ ] Restored real tables (`.\scripts\ui-live.ps1`, or by hand): FastTransfer version <!-- x.y.z -->

## Screenshots / videos

<!-- For a change that shows: before and after, a screenshot or a short GIF of SSMS. Hide server names, user names
     and paths you do not want to publish. Write "None" when nothing shows. -->

## CI in your fork

<!-- The CI workflow runs on a push to any branch of a fork, once Actions are enabled in it (Actions tab > "I understand
     my workflows, go ahead and enable them"). Push this branch to your fork first and paste the link to its green
     run: the pull request's own run here waits for a maintainer's approval. Documentation-only changes run nothing. -->

- [ ] CI is green in my fork: <!-- https://github.com/<you>/SSMS-FastRestore/actions/runs/... -->
- [ ] Documentation only: no CI run

## Checklist

- [ ] One topic per pull request, branched from an up-to-date `main`
- [ ] Code, UI text and comments in English; `README.md` and `docs/` updated when the behavior changes
- [ ] No secret, license file, backup, or personal data (server, user, paths) in the code, logs or screenshots
- [ ] AI-assisted: I read, ran and understand every line, as the [Code of Conduct](https://github.com/aetperf/SSMS-FastRestore/blob/main/CODE_OF_CONDUCT.md#ai-assisted-contributions) asks <!-- delete if no AI tool was used -->
- [ ] I agree that my contribution is licensed under Apache-2.0, like the project
