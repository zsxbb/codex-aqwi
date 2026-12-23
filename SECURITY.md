# Security Policy

## Reporting a Vulnerability
If you discover a security issue in **Codex Infinity** (such as an updater integrity issue, path traversal, or unexpected runtime behavior), please report it privately by opening a GitHub Security Advisory on `zsxbb/codex-aqwi` instead of posting publicly.

## Integrity & Updates
- Release builds published via GitHub Actions include a `CodexClient.exe.sha256` checksum file.
- The in-app updater automatically verifies the downloaded binary against the release SHA-256 checksum before applying an update.
- Never commit game assemblies, private credentials, or signing secrets to this repository.
