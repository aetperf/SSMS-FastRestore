# Security policy

## Supported versions

The latest release, and the latest preview (`-rcN`) when it is newer. Fixes go into the next release.

## Reporting a vulnerability

Please **do not open a public issue**. Report it privately:

- on GitHub: the **Security** tab of this repository › **Report a vulnerability**;
- or through the [contact form of arpe.io](https://arpe.io/contact), mentioning SSMS FastRestore.

Say which version, what an attacker can do, and how to reproduce it. We answer within five working days and tell you
when the fix is released; we credit you in the release notes if you wish.

Within scope: the extension (its assemblies, its engine, the install scripts, how it starts FastTransfer and what it
passes to it) and the release workflow. FastTransfer and the ADBC drivers are separate commercial products: report
their issues through the same contact form.

## How releases are protected

- The extension's assemblies, engine and install script are signed by **Architecture & Performance** (SSL.com
  certificate); the notes of each release say whether its `.vsix` package is signed too. `SHA256SUMS` holds the
  SHA-256 of each release's files.
- The extension starts only a `FastTransfer.exe` signed by Architecture & Performance (an unsigned development build
  only when that option is turned on).
- Releases are built and signed by the workflow of this repository, from a tag that only maintainers can push.
