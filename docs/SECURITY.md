# Security Policy — Android XYD

## Principles
- **No Exposed ADB**: ADB binds locally and is never exposed to external networks.
- **Clipboard Privacy**: Clipboard synchronization uses SHA-256 hashes for loop prevention and never logs or transmits clipboard contents.
- **Payload & Update Integrity**: Bundled SDK payloads and GitHub Release updates are verified with SHA-256 checksums (`VerifyPayload.ps1` and `GitHubUpdateService.VerifyFileSha256Async`).
- **Path Safety**: Remote and local file transfer paths reject directory traversal (`..`) and prevent silent overwrites on export.
- **Credential Hygiene**: No GitHub tokens or signing certificates are stored in source code.
