# Camera Finder - user guide

Camera Finder finds every IP device on the Ethernet cable - cameras, recorders, door controllers, PLCs, I/O
modules, sensors, switches, routers, printers, servers, embedded Linux boxes - whatever its brand or IP address,
tells you what each one is, and opens its web interface. You do not have to change the laptop's IP settings by hand.

## The idea in one paragraph

Plug the laptop into the device (or its switch) and press **Scan**. Camera Finder listens to the cable, asks with
every discovery protocol it knows (ONVIF, UPnP/SSDP, mDNS and the camera makers' own finder tools), sweeps the IP
ranges it hears, and identifies each device. If a device is in a range the laptop is not in, **isolated mode** gives
the Ethernet port a temporary address in that range - only that port, never Wi-Fi - so the device can be reached and
its page opened in the built-in browser. When you are done, **Restore network** (or closing Camera Finder) puts the
port back exactly as it was.

## Pages

| Page | What it is for |
|---|---|
| **Dashboard** | The Ethernet adapter and its link, isolated mode, how many devices were found and are reachable, IP conflicts, the latest devices, quick actions. |
| **Device Discovery** | The scan: pick the adapter, Scan, the device list and the selected device's panel (health, live bandwidth, video, switch port). Right-click a device for every action. |
| **Device Inventory** | Devices you saved, with a name, type, notes, links and ports. A saved device follows its MAC when its IP changes. Export to CSV/JSON, import JSON. |
| **Network Manager** | Every adapter's full configuration; isolated mode (start, restore, the saved original settings and every change); add an address by hand. |
| **Browser** | Device web interfaces in tabs: back/forward/refresh/home, zoom, full screen, downloads, history. Each device gets its own browser session. |
| **Network Diagnostics** | One-click diagnosis of link, addresses, DHCP, conflicts, overlapping ranges and gateways, with what to do; ping, TCP port check, ARP and route tables. |
| **Discovery History** | Every scan and what it found, with what is new and what is gone since the scan before. |
| **Settings** | Candidate ranges, timeouts and concurrency, extra ports, SNMP, login reuse, browser, theme, trusted certificates, logs. |

## A typical job

1. Plug into the device or the site's camera switch. Keep Wi-Fi connected if you want internet - it is not touched.
2. **Device Discovery** → pick the **Ethernet** adapter → **Scan**. The first time, Camera Finder asks to start
   isolated mode on that port. (Tick *Don't ask again* if you like.)
3. The list fills in. *Type* says what each device is, with "Possibly ..." when the evidence is thin. Right-click
   → **View details** shows why.
4. Double-click a device (or right-click → **Open web interface**). It opens in the **Browser** page.
5. Configure the device. Use **Save device profile / notes…** to remember it for next time.
6. **Restore network** (bottom right) or close Camera Finder. The Ethernet port is back as it was; the log confirms it
   matches the settings saved before.

## Isolated mode - what it does and does not do

- Changes **only the Ethernet adapter you scan**. Wi-Fi, VPN and virtual adapters are never changed.
- **Only adds**: temporary addresses in the devices' ranges and, for single devices, a route for that one device.
  The adapter's own address, DHCP, gateway, DNS and metric are never changed, so the **internet route stays as it was**.
- A range Wi-Fi already uses is never taken over: a device in it is reached through its own one-device route.
- The original settings are **saved before** the first change and **compared after** restoring.
- Every change is recorded before it is made. If Camera Finder or Windows stops unexpectedly, the **Camera Finder
  Network** service undoes the changes automatically (straight away, or at the next start).
- **Safe mode** (Device Discovery) changes nothing at all: it only listens and asks.

The changes are made by the Camera Finder Network service, which is installed with the app. The app itself runs
without administrator rights.

## Device types and confidence

| Confidence | Meaning | Example |
|---|---|---|
| High | Strong, specific evidence. | Answers ONVIF as a video device; Siemens S7 port with a Siemens MAC; it is the gateway. |
| Medium | One clear clue. | RTSP server answering; printer port 9100 open; Modbus/TCP port open. |
| Low ("Possibly ...") | Only a hint. | Only the manufacturer of the network chip. |
| Unknown | Nothing tells. Camera Finder does not guess. | A device that answers ARP and nothing else. |

The operating system is shown only when the device states it (an SSH greeting or server header), never guessed.

## Built-in browser and certificates

Devices often use self-signed HTTPS certificates. Camera Finder never accepts them silently: a yellow bar explains the
problem and shows the certificate's fingerprint. **Trust this certificate for this device** trusts exactly that
certificate for that address and port; if the device later shows a different certificate, you are asked again.
Trusted certificates are listed (and can be removed) in **Settings**.

Each device has its own browser session, so a login on one camera is never sent to another. The browser never saves
passwords, and device pages cannot use the camera, microphone, location or notifications. **Clear** (in the browser's
toolbar) forgets that device's cookies and logins. The globe button opens the page in your normal browser instead.

If Microsoft Edge WebView2 is missing (rare: it ships with Windows 11 and current Windows 10), pages open in your
default browser.

## Logins and SNMP

- Camera logins (for the health check, ONVIF settings and video) are stored encrypted for your Windows user (DPAPI)
  and are only tried on the device they were saved for. Trying the last working login on other cameras is an option
  in Settings, off by default.
- SNMP (used to identify switches and find a device's switch port) is **off** until you turn it on in Settings and
  give the site's read community. Camera Finder never guesses communities.

## Files

| What | Where |
|---|---|
| Inventory, history, settings, trusted certificates | `%LOCALAPPDATA%\CameraFinder\inventory.db` (SQLite) |
| Camera logins (encrypted) | `%LOCALAPPDATA%\CameraFinder\logins.dat` |
| App log | `%LOCALAPPDATA%\CameraFinder\logs\app.log` |
| Service log and network journal | `%PROGRAMDATA%\CameraFinder\logs\service.log`, `%PROGRAMDATA%\CameraFinder\network\` |

Logs are JSON lines (one event per line, with time, level and message).
