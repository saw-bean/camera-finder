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
| **Device & Network Diagnosis** | Everything to check or fix a device or the network in one place: status, live view, ping, path, ports, change IP, set clock, restart, compatibility mode; network diagnosis, ARP, routes; tips for common problems. |
| **Discovery History** | Every scan and what it found, with what is new and what is gone since the scan before. |
| **Settings** | Candidate ranges, timeouts and concurrency, extra ports, SNMP, login reuse, browser, theme, trusted certificates, logs. |

## A typical job

1. Plug into the device or the site's camera switch. Keep Wi-Fi connected if you want internet - it is not touched.
2. **Device Discovery** → pick the **Ethernet** adapter → **Scan**. The first time, Camera Finder asks to start
   isolated mode on that port. (Tick *Don't ask again* if you like.)
3. The list fills in. *Type* says what each device is, with "Possibly ..." when the evidence is thin. Right-click
   → **View details** shows why.
4. Click a device to open it: its status, live view and settings. **Open web page** opens its web page in the **Browser**.
   The panel on the right shows how the device is doing. See *The device panel* below.
5. Configure the device. Use **Save device profile / notes…** to remember it for next time.
6. **Restore network** (bottom right) or close Camera Finder. The Ethernet port is back as it was; the log confirms it
   matches the settings saved before.

## The device list and the device view

The list fills the page. Its **Status** column says how each device is doing, in plain words. After a scan, every
device is checked in the background a few at a time: online, login, clock, what the camera's own log shows (restarts,
dropped links), and anything else the health check finds. For example: "✓ Online, no problems found", "! The camera's
clock is 3 hours behind", "✕ The camera's link is running at only 10 Mbit/s". Hover over the status for the full
sentence and what to do. Problems are also written to the Activity log. A device in another address range shows
"open it to check it". The background check never adds a temporary IP; opening the device does.

**Click a device** to open it full-page (the device view). **← All devices** goes back to the list. A device with no
IP ("Has no IP") is given one when you click it. The device view checks the device fully, video included:

- **At the top** is the device's name and what it is (camera, switch, computer…), then one sentence in plain words
  about how it is doing:
  - green: all is well
  - amber: something needs attention
  - red: something is wrong
  - grey: still checking or **still finding out what the device is**

  Underneath, it says **what to do** about it.
- **Open web page**, **Log in** and **More** (diagnose this device, change IP, set the clock, restart, copy the IP
  address). **Fix clock** appears only when the camera's clock is wrong. **Log in** asks for the camera's user name and password, the same ones as on its web page. They're used for its details and
  its video, and remembered for next time.
- **Tabs:**
  - **Overview** has one plain line for each area, each with a mark (✓, !, ✕), a sentence and what to do. **What it
    is** says, for example, "A camera (Dahua). Confirmed: it answers as one over ONVIF." For cameras there are also
    **Connection**, **Login**, **Video**, **Picture**, **Network use** and **Clock** lines.
  - **Live view** (cameras only) plays the camera's video right in the app. Use it when the camera's web page asks
    you to install a plugin (Dahua, Hikvision and others ask for an old *webplugin.exe* / ActiveX player). Modern
    browsers, including the one in Camera Finder, can't run those plugins, so installing it won't help. The live
    view doesn't need it. If the camera has several streams, pick one; the smallest starts first, which is lightest
    on the network.
  - **Configure** (every device): settings, read from the device and saved back without opening its web page. See
    *Configure a device* below.
  - **Channels** (recorders only): every channel, its camera video and its recording.
  - **Details** lists everything known about the device: IP, MAC, maker, model, ports, and from the camera itself its
    firmware, serial number, network settings and video streams. **Copy details** copies it for a ticket.

The numbers and graphs (bandwidth, stream address, delay, switch port, path, full diagnosis) are not in the panel:
they're on the **Diagnosis** page, under **This device**. The link at the bottom of Overview goes there.

Click a device to open it; **Open web page** is its first button.

### Camera pages that ask for a plugin (webplugin.exe)

Many cameras' web pages (Dahua, IndigoVision, Uniview, older Hikvision…) show **"Please click here to download and
install the plug-in"** in their live view. That plugin is an old Internet Explorer add-on (ActiveX/NPAPI). Chrome,
Edge and the browser in Camera Finder can't run it, so installing it does nothing there. When a page asks for it, a
yellow bar appears in the Browser with two ways to get the video:

- **▶ Watch live in Camera Finder** (best): plays the camera's video in the device panel's Live view tab, straight
  from the camera after its login. No plugin needed.
- **Open in compatibility mode**: opens the same page in a separate window that uses the Internet Explorer engine
  built into Windows. There the page's own plugin can be installed once (click its download link and run it; it comes
  from the camera), then press Refresh and the page plays video as it did in Internet Explorer. Use it when you need
  the camera's own page features (PTZ presets, its playback). Only that device opens in this window, and only that
  device is added to Windows' *Trusted sites* for your user so its plugin may run.

The ▶ button on the Browser toolbar offers the same two choices on any page.

### Configure a device (without its web page)

Open a device → **Configure**. The sections are listed on the left. Pick one, change what you need, and press **Save to
device**. **Undo changes** puts back what the device has, and **Read again** reads it again.

| Section | For | What you can change |
|---|---|---|
| **Name & notes** | every device | The name Camera Finder shows, its web page address, notes. Saved in Camera Finder (Inventory), not on the device. |
| **General** | cameras (ONVIF) | Camera name and location (as recorders and VMS software see them), host name. Shows maker, model, firmware and serial. |
| **Network** | cameras (ONVIF) | Fixed address (IP, mask, gateway) or DHCP, DNS servers. A new IP moves the camera straight away and Camera Finder follows it. |
| **Date & time** | cameras (ONVIF) | Time server (NTP) or this laptop's time, and the time zone. |
| **Video** | cameras (ONVIF) | For each stream: resolution, frame rate, maximum bitrate, key frame interval. |
| **Picture** | cameras (ONVIF) | Brightness, colour, contrast, sharpness, day/night, wide dynamic range, backlight compensation. |
| **System (SNMP)** | switches, routers, printers, UPS… | The name, location and contact the device shares over SNMP. Changing them needs the device's SNMP **write community**. Camera Finder never guesses it. |
| **Web page** | every device | Opens its web page, or compatibility mode, for everything else (users, firmware, schedules, alarms). |

Cameras need ONVIF turned on, and their login (**Log in**, entered once and remembered); changes usually need an
administrator login. Anything a camera doesn't share over ONVIF is listed at the top and stays in its web page.

### Fix a camera's clock

When a camera's clock is off by a minute or more, a **Fix clock** button appears next to **Log in**. It's also under
**More → Set the camera's clock…**, right-click → **Camera ▸ Set the clock…** and Diagnosis → **Fix cameras**. You can:

- **Set it to this laptop's time now.** Quick, but it can drift again.
- **Keep it right with a time server (NTP).** Enter the recorder's address (most recorders are time servers) or the
  site's time server. The camera must be able to reach it.

To set every camera at once: right-click → **Camera ▸ Clocks of several cameras…**, tick the cameras and press
**Set clocks**.

### Change a camera's IP address

**More → Change IP address…** (or right-click → **Camera ▸ Change IP address…**). Enter the new address, mask and gateway, or
choose DHCP. It uses the camera's login and ONVIF, so it works for any brand that supports ONVIF, without the maker's
own tool. The camera moves straight away; some restart (about a minute). Camera Finder then finds it at the new
address, adding a temporary address on the laptop if the new one is in another range.

**Several cameras at once:** right-click → **Camera ▸ IPs of several cameras…**. Enter the first address
(e.g. `192.168.1.101`), mask and gateway, and press **Fill in**. Addresses already in use and the gateway are skipped.
Double-click a new address to change it by hand. For cameras with no saved login, the login in the dialog is used.
The result of each camera shows in the list, and cameras that failed stay ticked so you can fix their login and try
again.

### Recorders (NVR/DVR): channels and recording

For a recorder, the **Channels** tab lists every channel:

- **Camera video**: ✓ when a camera on that channel is sending video, ✕ when there is no camera or it is offline.
- **Recording**: ✓ when it's recording (or recorded in the last few minutes), ✕ with the last time it recorded.

Channels with a camera that is **not being recorded** are red, and the Overview says which ones to check, for
example: "16 channels: 15 with a camera sending video, 14 recording. Not recording: 5 (Door)." The recorder needs ONVIF
turned on, and its login. Recording status needs ONVIF Profile G, which most current NVRs support. If it isn't shared,
the tab says so.

## Device & Network Diagnosis

Sidebar → **Diagnosis**. Pick a device at the top: it follows the device selected in Device Discovery, or type any IP
address. Then pick a tab:

- **This device**: quick buttons (**Check again**, **Ping**, **Trace the path**, **Open ports**, **Check port**,
  **Compatibility mode**), then its live measurements: video stream and its address, bandwidth graph, video check,
  live view delay, switch port, network path and the full diagnosis (with events and raw data).
- **Fix cameras**: change IP address, set the clock, restart the camera, and IPs or clocks of several cameras at once.
- **Network**: **Diagnose the network** (cable, addresses, DHCP, IP conflicts, overlapping ranges, gateways, each
  with what to do), neighbours (ARP), routes, adapters, and a report to paste in a ticket.
- **Tips**: short answers for the usual problems on site.

Right-click a device → **Diagnose this device…** (or More → Diagnose this device in the panel) opens this page with
it picked.

## The sidebar

- **Dashboard**
- **Devices**: Device Discovery (scan and the device panel), Browser (device web pages), Diagnosis, Inventory (saved
  devices and notes), History (past scans).
- **This laptop & app**: Network Manager (isolated mode, addresses on this laptop), Settings.

## The right-click menu

Open web page (also HTTPS, or in your own browser) · Diagnose this device · Check again · **Camera ▸** (change IP, set
the clock, restart, several cameras) · **Copy ▸** (IP, MAC) · Save profile / notes · Forget device.

## Devices with no IP address (found by MAC only)

Some devices - Kantech KT-400 and KT-1 door controllers are the classic case - come in "DHCP" mode: they wait for a
DHCP server to give them an address. Plugged straight into the laptop there is none, so they have **no IP at all**
and no IP scanner can see them. Camera Finder hears them asking (this needs Npcap) and lists them with their **MAC**,
the name they ask with (a Kantech asks as `KT-xx-xx-xx`) and their maker, in amber, with *no IP* in the address
column.

To reach one:

1. Click it (or right-click → **Give it an address (DHCP)…**).
2. Camera Finder starts isolated mode if needed, joins a free private range (e.g. `192.168.254.0/24`) on the Ethernet
   port, and answers **that device's MAC only** with an address such as `192.168.254.100`.
3. The device takes it the next time it asks - usually within a minute; power-cycling it makes it ask at once.
4. The row turns into a normal device, is checked (ports, web page, type) and selected. Click it and press **Open web
   page** to **set its permanent address there** (or with the maker's software, e.g. KT-Finder / EntraPass).

Looking for a particular one? Type its MAC, or just the last digits from its label (e.g. `3A0719`), in
**Stop when found** before scanning.

Safety: Camera Finder never answers a device you did not choose, gives no gateway or DNS (the device can only talk to
the laptop), uses 1-hour leases, never answers on Wi-Fi, and stops when you press Restore network or close the app.
If the cable already has a DHCP server, it says so and asks before answering - normally the site's server should give
the address. Not available in safe mode.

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
