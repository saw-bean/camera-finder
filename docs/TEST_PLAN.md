# Test plan

Camera Finder is tested at three levels. The first two run automatically on every push; the third needs real
hardware and is done before a release is given to technicians.

## 1. Unit tests (every push, Linux and Windows)

`dotnet run --project tests/CameraFinder.Core.Tests -- --unit-only`

Covers, with simulated networks and fake Windows calls: discovery across several IP ranges, ARP sweep, proxy-ARP
filtering, ONVIF/SSDP/vendor protocol parsing (including hostile input), the device classifier and its confidence
levels, NetBIOS/banner/RTSP parsing, isolated mode (start, join, Wi-Fi range never taken over, typed addresses,
restore, crash recovery from the journal), the service protocol (validation of every field, a real pipe round trip,
restore when the app disconnects), the SQLite inventory (migrations, profiles following a MAC, export/import,
settings, certificate exceptions), diagnostics rules (DHCP failure, slow link, duplicate IP, overlapping ranges,
gateway competition) and the health check.

## 2. Windows integration tests (every push, GitHub's Windows machine, administrator)

| Test | What it proves |
|---|---|
| `TestRealWindowsIsolatedNetwork` | Real netsh on a real adapter: backup taken; joined address is a normal address that Windows itself uses to reach the device (so the browser works); the internet route and its source address do not change; one-device routes; typed address added/removed; public address refused; the adapter's own address can never be removed; Stop leaves the adapter identical to the backup; a "crash" is undone by Recover. |
| `TestRealWindowsServicePipe` | The service over its real pipe with the real ACL and caller check; invalid adapter ids refused; when the app disconnects (crash) the network is restored. |
| Service from the published exe | `sc create` with the real single-file exe, service starts, a foreign program (PowerShell) is refused and the refusal is logged, `sc stop` stops it. |
| UI smoke test | The published app runs the demo site in light and dark themes and screenshots every area (Sites with a demo site, the new-install helper, Device Manager with its filters and several devices selected, a device's tabs, Network with its Diagnosis tab, Web pages, Activity, Settings) and window. Any UI exception fails the build. Screenshots are attached to each CI run. |

## 3. Hardware tests (before each release)

Run on **one Windows 10 (22H2) and one Windows 11 (23H2 or later)** laptop, each with Wi-Fi connected to the
internet, installed with the release installer (not a developer build).

Keep Wi-Fi connected throughout and check **internet still works** (open a web page over Wi-Fi) at every ✓ marked 🌐.

| # | Setup | Steps | Expected |
|---|---|---|---|
| 1 | Install | Run setup as a normal user (accept UAC). | Service "Camera Finder Network" running (services.msc). App starts without a UAC prompt. |
| 2 | DHCP device | Laptop ↔ switch with a DHCP router and one camera. Scan. | Camera listed with type, manufacturer, ports, web page. Opens in the built-in browser. 🌐 |
| 3 | Static device, same range | Direct cable to a camera at the laptop's static range. Scan. | Found by sweep; no isolated-mode changes needed. 🌐 |
| 4 | Unfamiliar subnet | Direct cable to a factory-default Hikvision (192.0.0.64) or any device in a range the laptop is not in. Scan (accept isolated mode). | Device found, Network → Connection lists the added address; web page opens in the built-in browser **without binding tricks** (the browser itself reaches it). 🌐 |
| 5 | Device range = Wi-Fi range | Device at 192.168.1.64 on the cable while Wi-Fi is 192.168.1.0/24. | Isolated mode refuses to take over the range; the device is reached through a one-device /32 route; Wi-Fi internet unaffected. 🌐 |
| 6 | No web interface | A device with no HTTP (e.g. Kantech controller). | Listed; "no web interface" message; type from other evidence or Unknown, never a guess. |
| 7 | HTTPS self-signed | Camera with HTTPS only. Open. | Certificate bar appears (never silently accepted); "Trust" stores it; page loads; trust visible and removable in Settings. A different certificate on the same device triggers the bar again. |
| 8 | Several devices on an isolated switch | 3+ devices of different makers in 2-3 ranges + a PLC/I-O module if available. | All found; categories sensible with confidence; PLC on 102/44818/502 identified. |
| 9 | Duplicate IP | Two devices set to the same IP. | Row shows IP CONFLICT; log line; the Problems filter lists it; Network → Diagnosis shows a Problem with both MACs. |
| 10 | Cable unplugged | Unplug during and after a scan. | Sites shows no link; Network → Diagnosis "no link" with what to do; no crash. |
| 11 | App crash | With isolated mode on, end CameraFinder.exe in Task Manager. | Within seconds the service restores the adapter (Network → Connection after restart shows no changes; `ipconfig` shows only the original addresses). 🌐 |
| 12 | Windows restart | With isolated mode on, restart Windows (power off if possible). | After boot the service undoes the leftovers; service log says so. |
| 13 | Restore | Press Restore network. | "back to its original settings"; any difference is reported. |
| 14 | Update | Install the previous release, then let the new one update it. | UAC prompt on close, service stopped/updated/started, app relaunches as the normal user. |
| 15 | Uninstall | Uninstall. | Service removed; no addresses left on the adapter. |

Record the results (pass/fail, Windows build, adapter model) in the release notes.
