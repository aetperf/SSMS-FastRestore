# Contributing to SSMS FastRestore

Thank you for helping. Bug reports, fixes, tests, documentation and translations are all welcome. Please read the
[Code of Conduct](CODE_OF_CONDUCT.md) first, including its part on
[AI-assisted contributions](CODE_OF_CONDUCT.md#ai-assisted-contributions): AI tools are welcome, as long as what you
submit is tested and understood by you.

## Before you start

- **A bug**: open an issue with the versions (SSMS, SQL Server, FastTransfer, the extension: the **About** link of a
  wizard, **Copy diagnostics**), the steps, and what you expected.
- **A feature or a large change**: open an issue first, so that we agree on it before you write the code.
- **A security problem**: not in an issue, see [SECURITY.md](SECURITY.md).

## FastTransfer for development

The extension restores tables through **FastTransfer**, a commercial product of Architecture & Performance that is not
included. To run the extension end to end, get a trial license:
[FastTransfer trial](https://arpe.io/get-trial?product=FastTransfer).

If the standard trial is too short for your contribution, ask for a **longer trial** through the
[contact form of arpe.io](https://arpe.io/contact): say that it is for contributing to SSMS FastRestore, and which
change you are working on.

The build and the unit tests do not need FastTransfer, nor SSMS: only the end-to-end tests do.

## Build and test

Requirements: Visual Studio 2022/2026 or the VS Build Tools (MSBuild) and the .NET 10 SDK; see
[Build and install](README.md#build-and-install-local-unsigned) in the README.

```powershell
.\scripts\build.ps1          # both generations (SSMS 21/22 and SSMS 20), and the unit tests
.\scripts\ui-smoke.ps1       # after any UI change: walks the wizards, screenshots in artifacts\ui-smoke
.\scripts\install-local.ps1  # installs your build in SSMS 22 (close SSMS first); -Uninstall removes it
```

With SSMS installed, the build also runs the **SSMS contract tests** (the SSMS members the extension reaches by
reflection). `.\scripts\ui-live.ps1` restores real tables on a test instance, with FastTransfer and its license.

## Pull requests

1. Fork the repository and create a branch from an up-to-date `main`: one topic per branch.
2. **Enable Actions in your fork** (Actions tab › *I understand my workflows, go ahead and enable them*). The CI
   workflow then runs on each push to your fork's branches, on GitHub's free runners for public repositories: build and
   unit tests on Windows. Changes to the documentation alone run nothing.
3. Push to your fork, wait for the green run, then open the pull request to `main` and fill in its template: what and
   why, how you tested it, screenshots or a short video for anything that shows, the link to your green CI run.
4. A maintainer reviews it. The pull request's own CI run starts once a maintainer approves it (for a first
   contribution). Answer the review with new commits on the same branch; we merge.

Conventions:

- Code, UI text, comments and commit messages in **English**. Keep the style of the code around your change.
- No secrets, license files, backups, logs with customer data, or personal data (server, user names, local paths) in
  commits or screenshots.
- New behavior comes with a unit test where one fits (`tests/FastRestore.Core.Tests`), and with the README updated.

## License

The project is licensed under [Apache-2.0](LICENSE). By opening a pull request you agree that your contribution is
licensed under it too (section 5 of the license).
