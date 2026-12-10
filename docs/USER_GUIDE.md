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

## The six areas

| Area | What it is for |
|---|---|
| **Sites** | One per customer: its devices, login, SNMP community, notes and service reports. Picked by itself when you scan its network. Also the Ethernet link and what the last scan found. |
| **Device Manager** | The scan and the device list: filters (All, Cameras, Recorders, Network gear, Problems), search, Add by IP, several devices at once. Click a device to open its page (Overview, Live view, Configure, Health, Logs). |
| **Network** | **Connection**: every adapter's full configuration, isolated mode (start, restore, the saved original settings and every change), add an address by hand. **Diagnosis**: the network diagnosis, ARP, routes, adapters, and ping / trace / port check to any address. |
| **Web pages** | Device web interfaces in tabs: back/forward/refresh/home, zoom, full screen, downloads, history. Each device gets its own browser session. |
| **Activity** | **This session**: everything Camera Finder did and found. **Past scans**: every scan and what it found, with what is new and what is gone since the scan before. **Service report…** for this visit. |
| **Settings** (bottom of the sidebar) | Candidate ranges, timeouts and concurrency, extra ports, SNMP, login reuse, browser, theme, trusted certificates, logs, and the tips (F1). |

## Sites (customers)

A site is one customer's network: its devices, names and notes, the **site login** and **SNMP community**, and its
service reports. After a scan Camera Finder recognizes the site by itself:

- by the **router's MAC address** (surest), or
- by the same **gateway** and address range, or
- by an address range only that site has.

The site becomes the current one (shown at the bottom of the sidebar and in Device Manager's header), learns what it
did not know yet, and the scan's devices are filed under it. If two sites look the same, nothing is picked: open the
right one on **Sites**. A network that is not a site yet gets a banner on **Sites**: **Save as a new site**.

- **+ New site / Edit…**: name, address, contact, notes, how it is recognized (gateway, ranges), its login and SNMP
  community. The site login is tried on the site's devices after each device's own login. The first login that works
  on a site device becomes the site login if it has none yet. Logins are encrypted for your Windows user.
- **Open** (or double-click): work on this site.
- **Service report…**: see below.
- **Export… / Import…**: a site file (`.cfsite`) with the site, its devices, names and notes, and (if you tick it) its
  logins and SNMP community, **encrypted with a password you choose** (at least 8 characters). Without the password the
  file shows nothing, not even the site's name; a wrong password or an edited file is refused. Give the password
  separately (by phone, not in the same e-mail).
- **Delete**: the site goes; its devices stay in Saved devices.

### Service report

**Sites → Service report…** (or Activity, or the new-install helper). Add your name (remembered) and notes, then
**Save report…**: a web page that opens in your browser, to print or save as PDF (Ctrl+P). It lists:

- how many devices were checked, with a problem, needing attention, and changes made;
- **Needs attention**: each device with what was found and what to do;
- **Changes made on this visit**: new addresses, clocks, restarts, settings and passwords changed with Camera Finder,
  with each device's answer;
- your notes, and every device with its status.

**Copy as text** puts the same in the clipboard for an e-mail or a ticket. Nothing is sent anywhere.

## A typical job

1. Plug into the device or the site's camera switch. Keep Wi-Fi connected if you want internet - it is not touched.
2. **Device Manager** → **Scan** (F5). The list is empty until you scan. Camera Finder uses the wired Ethernet adapter;
   the status bar says which (click it, or **Scan ▾**, to change it and the other scan options). The first time, it asks
   to start isolated mode on that port. (Tick *Don't ask again* if you like.)
3. The list fills in. *Type* says what each device is, with "Possibly ..." when the evidence is thin. The device's
   Overview tab (*About this device*) shows why. Use the filters (**Problems** shows only what needs attention) or the
   search box (Ctrl+F) to find a device. A device the scan does not list: **Add by IP**.
4. Click a device to open its page: its status, live view, settings, and health with its log. **Open web page** opens
   its web page under **Web pages**. See *The device list and a device's page* below.
5. Configure the device (**Configure** tab). **Configure → Name & notes** remembers it for next time.
6. **Service report** (Sites or Activity): what is there, what needs attention, what you changed, your notes. Save it
   and print it or save it as PDF.
7. **⋯ → Restore network** (or Network, or close Camera Finder). The Ethernet port is back as it was; the log confirms it
   matches the settings saved before.

## The device list and a device's page

The list fills the page. Its **Status** column says how each device is doing, in plain words. After a scan, every
device is checked in the background a few at a time: online, login, clock, what the camera's own log shows (restarts,
dropped links), and anything else the health check finds. For example: "✓ Online, no problems found", "! The camera's
clock is 3 hours behind", "✕ The camera's link is running at only 10 Mbit/s". Hover over the status for the full
sentence and what to do. Problems are also written to the Activity log. A device in another address range shows
"open it to check it". The background check never adds a temporary IP; opening the device does.

The screen is kept quiet on purpose: one row on top (**search**, the **filters** with their counts, **Add by IP**,
**Scan ▾**, **⋯**) and the list. Each row starts with a **tick box** and a **status dot** (red, amber, green, grey);
only problems are coloured. After a scan, problems come first. The columns are Name, Status, IP and Type; **⋯ →
Columns** adds Make, MAC and Ports.

- **Scan ▾**: adapter, listen time, *stop when found*, safe mode, demo, isolated mode.
- **⋯**: export the list (CSV), Saved devices… (every device you gave a name or notes, with CSV/JSON export and
  import), Columns, Restore network, Scan options.
- The status bar shows the latest thing Camera Finder did (click it for **Activity**) and what Scan will use.

**Several devices at once:** tick them (the box, Ctrl-click, or Space; **Ctrl+A** ticks every device shown, e.g. after
the **Cameras** filter). While anything is ticked, the top row becomes the **action bar**: **Change IP…**, **Sync
time**, **Change password…**, **Restart…** and **More ▾** (New install, Save to the site, Export, Copy IP addresses).
Right-click on a ticked device gives the same. Only cameras are changed; other devices are left out. Changing the
filter unticks what it hides, so you never change a device you cannot see.

**Click a device** (anywhere but its tick box) to open its page in place of the list. **←** (or Backspace / Esc) goes
back to the list; the line next to it says where you are (site › Device Manager › device). A device with no IP ("Has no IP") is given one when you click it. The device's page
checks it fully, video included:

- **At the top** is the device's name and what it is (camera, switch, computer…), then one sentence in plain words
  about how it is doing:
  - green: all is well
  - amber: something needs attention
  - red: something is wrong
  - grey: still checking or **still finding out what the device is**

  Underneath, it says **what to do** about it.
- **Open web page ▾** (also with HTTPS, in your own browser, or in compatibility mode), **Log in**, **Tools ▾** (check
  again, ping, trace the path, check a port, open ports, security details) and **More ▾** (change IP, set the clock,
  restart, copy the IP address, copy all details). **Fix clock** appears only when the camera's clock is wrong. **Log in** asks for the camera's user name and password, the same ones as on its web page. They're used for its details and
  its video, and remembered for next time.
- **Tabs:**
  - **Overview** has one plain line for each area, each with a mark (✓, !, ✕), a sentence and what to do. **What it
    is** says, for example, "A camera (Dahua). Confirmed: it answers as one over ONVIF." For cameras there are also
    **Connection**, **Login**, **Video**, **Picture**, **Network use**, **Clock** and **Security** lines. Beside them:
    the last live picture (click it to watch live) and a few key facts (make and model, IP, MAC, firmware, serial,
    switch port). **All details…** shows everything known about it; **More → Copy all details** copies it for a ticket.
  - **Live view** (cameras only) plays the camera's video right in the app. Use it when the camera's web page asks
    you to install a plugin (Dahua, Hikvision and others ask for an old *webplugin.exe* / ActiveX player). Modern
    browsers, including the one in Camera Finder, can't run those plugins, so installing it won't help. The live
    view doesn't need it. If the camera has several streams, pick one; the smallest starts first, which is lightest
    on the network.
  - **Configure** (every device): settings, read from the device and saved back without opening its web page. See
    *Configure a device* below.
  - **Channels** (recorders only): every channel, its camera video and its recording.
  - **Health**: the numbers and graphs (video stream and its address, bandwidth graph, video check, live view delay,
    switch port, network path), the full diagnosis (with events and raw data) and, at the bottom, every line Camera
    Finder logged about this device. Results of **Tools ▾** checks show at its top. The link at the bottom of Overview
    goes there.

Click a device to open it; **Open web page** is its first button.

### Camera pages that ask for a plugin (webplugin.exe)

Many cameras' web pages (Dahua, IndigoVision, Uniview, older Hikvision…) show **"Please click here to download and
install the plug-in"** in their live view. That plugin is an old Internet Explorer add-on (ActiveX/NPAPI). Chrome,
Edge and the browser in Camera Finder can't run it, so installing it does nothing there. When a page asks for it, a
yellow bar appears in the Browser with two ways to get the video:

- **▶ Watch live in Camera Finder** (best): plays the camera's video in the device's Live view tab, straight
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
| **Name & notes** | every device | The name Camera Finder shows, its web page address, notes. Saved in Camera Finder (Saved devices), not on the device. |
| **General** | cameras (ONVIF) | Camera name and location (as recorders and VMS software see them), host name. Shows maker, model, firmware and serial. |
| **Network** | cameras (ONVIF) | Fixed address (IP, mask, gateway) or DHCP, DNS servers. A new IP moves the camera straight away and Camera Finder follows it. |
| **Date & time** | cameras (ONVIF) | Time server (NTP) or this laptop's time, and the time zone. |
| **Video** | cameras (ONVIF) | For each stream: resolution, frame rate, maximum bitrate, key frame interval. |
| **Picture** | cameras (ONVIF) | Brightness, colour, contrast, sharpness, day/night, wide dynamic range, backlight compensation. |
| **Users & passwords** | cameras (ONVIF) | The camera's users and their level. Pick one, type a new password twice, **Save to device**. When it is the user Camera Finder logs in as, the new password is saved for that camera. |
| **System (SNMP)** | switches, routers, printers, UPS… | The name, location and contact the device shares over SNMP. Changing them needs the device's SNMP **write community**. Camera Finder never guesses it. |
| **Web page** | every device | Opens its web page, or compatibility mode, for everything else (firmware, schedules, alarms). |

Cameras need ONVIF turned on, and their login (**Log in**, entered once and remembered); changes usually need an
administrator login. Anything a camera doesn't share over ONVIF is listed at the top and stays in its web page.

### Fix a camera's clock

When a camera's clock is off by a minute or more, a **Fix clock** button appears next to **Log in**. It's also under
**More → Set the camera's clock…** and right-click → **Camera ▸ Set the clock…**. You can:

- **Set it to this laptop's time now.** Quick, but it can drift again.
- **Keep it right with a time server (NTP).** Enter the recorder's address (most recorders are time servers) or the
  site's time server. The camera must be able to reach it.

To set several cameras at once: select them in Device Manager (Ctrl-click, or the **Cameras** filter and Ctrl+A) →
**Sync time**, then press **Set clocks**.

### Change a camera's IP address

**More → Change IP address…** (or right-click → **Camera ▸ Change IP address…**). Enter the new address, mask and gateway, or
choose DHCP. It uses the camera's login and ONVIF, so it works for any brand that supports ONVIF, without the maker's
own tool. The camera moves straight away; some restart (about a minute). Camera Finder then finds it at the new
address, adding a temporary address on the laptop if the new one is in another range.

**Several cameras at once:** select them in Device Manager (Ctrl-click, or the **Cameras** filter and Ctrl+A) →
**Change IP…**. Enter the first address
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

## Network → Diagnosis

Sidebar → **Network** → **Diagnosis**. **Diagnose the network** checks the cable, addresses, DHCP, IP conflicts,
overlapping ranges and gateways, each with what to do. There are also the neighbours (ARP), routes, adapters, a report
to paste in a ticket, and **ping**, **trace** or a **port check** to any address, also ones the scan did not find.

A device's own checks are under **Tools ▾** on its page, with the results and numbers on its **Health** tab (right-click → **Health checks** goes there).

## Help and shortcuts

**F1** (or Settings → **Tips for the site**) opens short answers for the usual problems on site.

| Key | Does |
|---|---|
| F5 | Scan |
| Ctrl+F | Search the device list |
| Enter | Open the selected device |
| Backspace or Esc | Back to the list |
| Ctrl+A | Tick every device shown |
| Space | Tick or untick the device |
| F1 | Tips |

## The right-click menu

Open web page (also HTTPS, or in your own browser) · Health checks · Check again · **Camera ▸** (change IP, set the
clock, restart, change password) · **Copy ▸** (IP, MAC) · Save profile / notes · Forget device. With several devices
selected: Change IP addresses · Sync time · Change password · Restart · New install helper · Save to the site · Export ·
Copy IP addresses.

## Passwords

- One camera: its page → **Configure → Users & passwords**.
- Several: select them → **Change password…**. Enter the user (usually `admin`) and the new password twice. Each camera
  is changed with its own saved login; cameras without one are skipped and listed.
- A new password needs at least 8 characters with letters and numbers, not the user name and not a common password
  (cameras may have stricter rules and say so).
- Recorders and VMS software that log in as that user need the new password too.

## Security line

Every device's Overview (and the Status column) has a **Security** line built from what the scan and the check saw.
Nothing is tried or guessed.

| Seen | Level | What to do |
|---|---|---|
| Telnet open (port 23) | amber | Turn Telnet off in the device's settings. |
| ONVIF answers without a login | amber | Turn on ONVIF user authentication. |
| FTP open (port 21) | info | Turn FTP off unless something uses it. |
| Web page without HTTPS | info | Turn on HTTPS in the device's network settings. |
| UPnP answers | info | Turn UPnP off unless remote access needs it. |

**Health → Security** lists them with what to do.

## Live view snapshot

On a camera's **Live view**, **Snapshot** saves the picture on screen as a JPEG (in Pictures\Camera Finder by default),
named after the camera and the time.

## New install

For freshly installed cameras: select them (Ctrl-click, or the Cameras filter and Ctrl+A) → **New install…**. One
button per step, ticked when done, each asking before it changes anything:

1. **Addresses**: their permanent IPs, in order.
2. **Clocks**: this laptop's time (then a time server in Configure → Date & time).
3. **Passwords**: the site's own instead of the factory one.
4. **Names**: where each one is.
5. **Save to the site**: kept under the site with their names.
6. **Service report**.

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
- **Safe mode** (Device Manager) changes nothing at all: it only listens and asks.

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
  and are tried on the device they were saved for, then the current site's login (if the site has one). Trying the
  last working login on other cameras is an option in Settings, off by default.
- **Settings → Saved logins** lists what each saved login is for (device, site, SNMP) and its user name, never the
  password. **Forget** or **Forget all** removes them.
- SNMP (used to identify switches and find a device's switch port) is **off** until you turn it on in Settings and
  give the site's read community. Camera Finder never guesses communities.

## Files

| What | Where |
|---|---|
| Sites, saved devices, history, settings, trusted certificates | `%LOCALAPPDATA%\CameraFinder\inventory.db` (SQLite) |
| Snapshots | `Pictures\Camera Finder` (by default) |
| Camera logins (encrypted) | `%LOCALAPPDATA%\CameraFinder\logins.dat` |
| App log | `%LOCALAPPDATA%\CameraFinder\logs\app.log` |
| Service log and network journal | `%PROGRAMDATA%\CameraFinder\logs\service.log`, `%PROGRAMDATA%\CameraFinder\network\` |

Logs are JSON lines (one event per line, with time, level and message).
