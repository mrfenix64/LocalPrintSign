# Code Signing Policy

Free code signing provided by SignPath.io, certificate by SignPath Foundation.

## Team roles and authentication

All team members are required to have two-factor authentication (2FA/MFA) enabled on both GitHub and SignPath.

- **Authors:** repository maintainers and contributors submitting pull requests.
- **Reviewers:** repository maintainers reviewing every pull request and workflow change before merge.
- **Approvers:** repository owner(s) manually reviewing and approving every signing request in SignPath.

Every release build requires manual approval before signing. Automated bypass of signing approval is prohibited.

## Build environment

All signed binaries are built exclusively from the public GitHub repository on GitHub-hosted runners (`windows-latest`) via `.github/workflows/release.yml` with deterministic build settings and no external runtime dependencies or proprietary code.

The project does not bundle or sign third-party proprietary installers or libraries (CryptoPro CSP, Rutoken, JaCarta). Links in the user interface only open official vendor download pages in the user's web browser.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Network communication happens only with the HTTPS server explicitly chosen by the user during pairing (either embedded in the filename confirmed by the user or entered manually in the pairing dialog). Local logs never record bearer tokens, pairing keys, document payloads, signatures, PIN codes, or software license serial numbers.

## System changes and uninstallation

- **Installation:** copies `LocalPrintSign.exe` into `%LOCALAPPDATA%\LocalPrintSign\` without administrator privileges.
- **Autostart:** adds `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\LocalPrintSign` only when the user leaves the autostart checkbox enabled during pairing or enables it explicitly in the main window.
- **Uninstallation:** clicking **«Отключить и удалить помощник»** in the main window removes the autostart registry value, stops background workers, deletes local configuration and logs, and removes `%LOCALAPPDATA%\LocalPrintSign\`. Manual removal steps are documented in [README.md](README.md).
