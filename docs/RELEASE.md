# Release and deployment

## Build locally

```
dotnet run --project tests/CameraFinder.Core.Tests -- --unit-only          # unit tests (any OS)
dotnet publish src/CameraFinder.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
pwsh tools/fetch-tools.ps1 -Destination publish/tools                       # ffprobe + iperf3, hash-checked
iscc /DAppVersion=1.0.0 /DSourceDir=..\publish installer\CameraFinder.iss  # Inno Setup 6
```

The real-network tests need Windows, administrator rights and `NETSH_TEST=1`:

```
$env:NETSH_TEST = "1"
dotnet run --project tests/CameraFinder.Core.Tests -c Release -- --only TestRealWindowsIsolatedNetwork
dotnet run --project tests/CameraFinder.Core.Tests -c Release -- --only TestRealWindowsServicePipe
```

They add and remove addresses on the machine's adapter (in 10.250.x.x and 11.250.0.x) and leave it as it was.

## Publish a release

1. Merge to `main` with CI green.
2. Run the hardware tests in [TEST_PLAN.md](TEST_PLAN.md) on Windows 10 and 11 with the CI installer artifact.
3. Create the release: on GitHub, **Releases → Draft a new release → Choose a tag → `vX.Y.Z` (create on publish) →
   Publish**, or `git tag vX.Y.Z && git push origin vX.Y.Z`.
4. CI builds, tests, signs (if configured) and attaches `CameraFinder-Setup-X.Y.Z.exe` and `CameraFinder-Setup.exe`.
5. Installed copies find it on their next start, download it (SHA-256 checked), and install it when closed. Windows
   asks for permission because setup updates the network service.

## Code signing

Unsigned builds work, but Windows SmartScreen warns on first download. To sign:

1. Get a code-signing certificate (OV or EV) as a `.pfx`.
2. Add repository secrets: `SIGNING_CERT_BASE64` (`[Convert]::ToBase64String([IO.File]::ReadAllBytes("cert.pfx"))`)
   and `SIGNING_CERT_PASSWORD`.
3. CI then signs `CameraFinder.exe` before it is packed, and the installer after it is built (SHA-256, timestamped).

EV certificates on hardware tokens cannot be used from GitHub-hosted runners; sign those releases on a machine with the
token instead (`signtool sign /fd sha256 /tr http://timestamp.digicert.com /td sha256 /a dist\*.exe`).

## What the installer does

- Installs to `Program Files\Camera Finder` (administrators only can write there - the service relies on that).
- Registers **Camera Finder Network** (`CameraFinder.exe --service`, LocalSystem, automatic, restarts on failure).
- Stops the service before replacing files (stopping restores any isolated-mode changes) and starts it afterwards.
- Adds the iperf3 firewall rule (private/domain networks only).
- Offers to download Npcap from npcap.com (hash-checked).
- Uninstall stops and removes the service, the firewall rule and `%PROGRAMDATA%\CameraFinder`. The user's inventory
  (`%LOCALAPPDATA%\CameraFinder`) is kept.

## Database migrations

`DeviceStore.Migrations` lists the schema versions. To change the schema, **append** a new script (never edit a released
one); `PRAGMA user_version` records the version, and an older app refuses a database from a newer one instead of
damaging it. Add a unit test that opens a database at the previous version and checks the migration.
