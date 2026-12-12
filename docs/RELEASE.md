# Release Process — Android XYD

## Versioning
Semantic Versioning (`MAJOR.MINOR.PATCH`), e.g. `0.1.0`.

## Automated Release
Push a tag `vX.Y.Z` to trigger `.github/workflows/release.yml`, or run locally:
```powershell
.\scripts\Release.ps1 -Version 0.1.0
```

## Outputs (`releases/<version>/`)
- `Android-XYD-Setup-x64.msi`
- `checksums.txt` (SHA-256)
- `release-manifest.json`
- `SBOM.json`
- `RELEASE-NOTES.md`
