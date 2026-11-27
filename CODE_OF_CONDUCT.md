# Code of Conduct

SSMS FastRestore is maintained by [Architecture & Performance](https://arpe.io). Everyone who takes part (issues, pull
requests, reviews, discussions) agrees to this code.

## Our standards

- Be respectful and patient. Criticize code and ideas, never people.
- Assume good faith; ask before concluding. Welcome newcomers and questions.
- Stay on topic and factual: the versions, the steps, what you expected and what happened.
- No harassment, insults, discriminatory language, sexual content, personal attacks or publishing someone's private
  information.
- Do not post secrets, license files, customer data, backups or anything you are not allowed to share, yours or
  anyone else's.

## AI-assisted contributions

Contributions written with the help of AI tools (code assistants, agents, chat models) are welcome, on the same
terms as any other: **the person who opens the pull request is its author and answers for every line of it.**

- **Tested.** Run what you submit: the build and the unit tests (`.\scripts\build.ps1`), the UI smoke test for a UI
  change, and the change itself in SSMS. Say in the pull request what you ran. Code that was generated and never run
  will be closed.
- **Mastered.** Read and understand every line before you submit it, and be ready to explain it and change it in
  review yourself. "The AI wrote it" is not an answer to a review comment.
- **Scoped.** One topic per pull request, no unrelated rewrites, reformatting or invented features. Keep the
  project's style and its existing helpers rather than new abstractions.
- **Checked.** Generated code may reproduce code under another license, call APIs that do not exist, or leak what was
  pasted into the tool: check it, and never paste secrets, licenses or private data into an AI tool.
- **Said.** Tick the AI box of the pull request template (a `Co-Authored-By:` trailer is fine too). This is not held
  against the contribution; it helps the review.
- **Human in the loop.** Reviews and replies are written by you. Bots that open pull requests or issues on their own,
  in bulk, or that answer review comments without a person behind them will be blocked.

## Enforcement

Maintainers may edit or remove comments, commits, issues and pull requests that break this code, and warn, suspend or
ban their authors, temporarily or for good. Report a problem privately through the
[contact form of arpe.io](https://arpe.io/contact) (mention SSMS FastRestore); reports are kept confidential.

This code applies in the project's spaces (this repository and its site) and whenever someone represents the
project. It draws on the [Contributor Covenant](https://www.contributor-covenant.org), version 2.1.
