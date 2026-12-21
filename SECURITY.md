# Security policy

## Reporting a vulnerability

Please do not open a public issue for a security problem. Use GitHub's private reporting:
**Security tab > Report a vulnerability** on this repository ([private advisories](https://docs.github.com/en/code-security/security-advisories)).
Include the version, what you did, what you expected and what happened. Do not include real files, real device names or real keys.

You can expect a first answer within about 7 days. Fixes are released as a new signed version and noted in `CHANGELOG.md`; credit is given if you want it.

## Supported versions

Only the latest release is supported.

## What is in scope

- The Windows app, the Android companion app, the installer and updater, and the optional relay in `tools/relay/`.
- Weakening of these design rules counts as a vulnerability: remote (Global) chat access is off by default and time-boxed, only allowlisted devices are accepted,
  the chat vault is sealed on disk, an update is installed only after its SHA-256 and publisher signature are verified.

## Known limits (not vulnerabilities by themselves)

- The chat encryption has not been independently audited.
- A local link on your own network is plain HTTP; the page says so.
- The direct installer is signed, but a brand-new release may still show a short Windows SmartScreen notice.
