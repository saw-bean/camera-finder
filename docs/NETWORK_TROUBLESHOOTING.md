# Network troubleshooting

Start with **Network → Diagnosis → Diagnose the network**: it checks the points below and says what to do. This page
explains them in more depth.

## "Isolated mode: unavailable"

The **Camera Finder Network** service is not running.

1. `Win + R` → `services.msc` → **Camera Finder Network** → Start. Startup type should be *Automatic*.
2. If it is missing, reinstall Camera Finder (setup installs it).
3. If it stops again, read `%PROGRAMDATA%\CameraFinder\logs\service.log`.

Without the service, Camera Finder still scans the adapter's own range, listens, and asks every discovery protocol.

## A device is found but cannot be reached

The *Found by* column says "Not reachable - ..." with the reason:

| Reason | Fix |
|---|---|
| safe mode is on | Turn safe mode off and scan again. |
| isolated mode is off | Scan again and accept isolated mode, or start it in Network → Connection. |
| more than N ranges were found | Raise *Ranges joined per scan* in Settings. |
| the laptop could not get an address in this range | Another device may hold every candidate address, or the service failed: see Activity and Network → Connection. |

Then right-click → **Reconnect (check again)**.

## A device shows "no IP" (found by MAC only)

It is waiting for a DHCP server and there is none on the cable (typical for a Kantech controller in factory DHCP
mode). Double-click it to give it an address. If it does not take it within a couple of minutes:

- Power-cycle it, or press its reset/enrol button, so it asks again at once.
- Check the activity log: "Another DHCP server answers on this cable" means the site's server should give it an
  address - check that server's scope or reservations instead.
- Some controllers only accept an address from their maker's tool or keep a static address after a reset; use the
  maker's utility (KT-Finder for Kantech) with the MAC shown.

## The device's range is the same as Wi-Fi's

Example: the camera is 192.168.1.64 on the cable, and the Wi-Fi network is also 192.168.1.0/24. Windows can only send a
range one way. Camera Finder does not take that range away from Wi-Fi; instead it adds a route for each such device
on the Ethernet port. If the device still does not answer, disconnect Wi-Fi while you work on it.

## No DHCP server answered (169.254.x.x)

Normal on a direct cable to a device or on a camera network without DHCP. Isolated mode adds addresses in the device
ranges; nothing to fix. If the site does have a DHCP server, check the switch port's VLAN and the server's scope.

## IP address conflict

Two devices answer for the same IP (the row shows **IP CONFLICT**). Both lose connections intermittently. Identify
them by MAC (on their labels) and give one a new address. If the conflict is with the laptop's own static address,
change the laptop's.

## Internet stops while plugged into the device network

The network diagnosis reports "Internet traffic goes through Ethernet" when the Ethernet adapter has a default gateway that
Windows prefers over Wi-Fi's. This comes from the adapter's own (static) settings, not from Camera Finder, which never
adds gateways. Remove the gateway from the Ethernet adapter's IPv4 settings (a camera network rarely needs one).

## Link problems

| Symptom | Likely cause |
|---|---|
| No link | Cable, connector, wrong port, device without power (PoE budget, injector). |
| 10 Mbit/s | Damaged cable or connector, or a port forced to 10 Mbit/s. |
| 100 Mbit/s on gigabit gear | One damaged pair of the four. Cameras that are 100 Mbit/s only are normal. |

## The page does not load in the built-in browser

- Certificate bar: the device uses a self-signed certificate; trust it if it is the device you plugged in.
- "page did not load": on the device's **Health** tab (or Network → Diagnosis with its IP), **Check port** on 80 / 443.
- Missing WebView2 runtime: install it from Microsoft, or untick *Open device pages in the built-in browser*.

## After a crash or power loss

Nothing to do: the service undoes isolated mode by itself (immediately when the app disappears, or at the next
Windows start). The service log records it. To confirm, Network → Connection shows no changes and `ipconfig` shows only
the adapter's own addresses.

## Collecting information for support

Network → Diagnosis → **Copy report**, plus `%LOCALAPPDATA%\CameraFinder\logs\app.log` and
`%PROGRAMDATA%\CameraFinder\logs\service.log` (JSON lines: time, level, message).
