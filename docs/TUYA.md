# Tuya / Smart Life

[Back to PhoneBox](../README.md) · [User guide](GUIDE.md)

The **Tuya / Smart Life** widget controls the devices of a Smart Life or Tuya Smart app account: lights (on/off,
brightness, colour temperature, colour), plugs (sockets, timers, child lock, power draw), curtains (open / stop /
close, position), air conditioners and thermostats (mode, target temperature, fan speed), fans, heaters,
dehumidifiers, robot vacuums and sensors (temperature, humidity, door, motion, battery…). Tap a tile to switch the
device; tap **⋯** (or hold the tile) for all of its controls. The controls are built from each device's own
specification, so a device PhoneBox has never seen still gets the right sliders and buttons. Tap-to-Run scenes from
the app can be shown as buttons too.

The agent talks to the Tuya cloud with your cloud project's Access ID and Access Secret. The secret stays on the
computer (the settings page sends it back only to the desktop browser); the phone only sees the devices its Tuya
widgets list, may only control those whose widget allows it, and every command is checked against the device's
specification first.

## Set it up

1. Sign in at [platform.tuya.com](https://platform.tuya.com) with a developer account (free; it is a separate account
   from the app's).
2. **Cloud › Development › Create Cloud Project**: industry *Smart Home*, development method *Smart Home*, and the
   **data center of your app account** (accounts registered in Turkey and most of Europe: *Central Europe*). Keep
   the services it proposes (IoT Core, Authorization Token Management, Smart Home Basic Service). For scenes, also
   add *Smart Home Scene Linkage* if it is offered.
3. In the project, **Devices › Link App Account › Add App Account** shows a QR code: scan it with the Smart Life (or
   Tuya Smart) app (*Me* tab, scan icon at the top) and confirm. Your devices appear in the list.
4. In the project's **Overview**, copy the **Access ID / Client ID** and the **Access Secret / Client Secret**.
5. In PhoneBox's settings, **General › Tuya / Smart Life**: pick the same data center, paste both values, press
   **Test** (it should say *Connected: N devices*) and **Save**.
6. **Pages**: add the *Smart home* template (or the *Tuya / Smart Life* widget to any page), select the widget and
   pick the devices (**＋ Add all** adds every device). Per device you can set a display name, an icon and whether
   the phone may control it. Save.

## API quota

The free *IoT Core* trial allows roughly **26,000 API calls a month** (Cloud › Cloud Services shows the usage). The
agent keeps the number of calls down: it reads every device with its state in one call, only while a phone shows a
Tuya widget, at most every *Refresh every* seconds (60 by default); the device specifications are kept for 12 hours
and the scenes for 30 minutes; after a command it shows the new values without reading the device again. A panel
that shows the Tuya page all day at 60 seconds needs about 1,440 calls a day: raise *Refresh every* (120–300 s) if
the page is always on screen, or keep it on a page you visit. When the trial runs out, extend it from the project
(*Extend Trial Period*).

## Troubleshooting

| Message | What to do |
| --- | --- |
| *Tuya refused the signature* | The Access Secret is wrong (copy it again). |
| *Tuya does not know this Access ID* | The Access ID is wrong, or the data center differs from the project's. |
| *Connected, but no devices* | Link the app account (step 3), and check that the project uses the app account's data center. |
| *Tuya refused: … lacks the API* | Add the services from step 2 to the project (Service API › Go to Authorize). |
| *quota or trial has run out* | Extend the IoT Core trial, or raise *Refresh every*. |
| *The device is offline* | The device is not connected to the Tuya cloud (the app shows it offline too). |

## Development notes

- Agent: [`TuyaCloud.cs`](../agent/PhoneBox.Agent/TuyaCloud.cs) (signed OpenAPI requests, caches, permission checks),
  endpoints in `Program.cs`: `GET /api/tuya/state?ids=…&scenes=true`, `POST /api/tuya/command/{id}?c=[{"code":…,"value":…}]`
  (in the query: the phone's proxy carries no request body), `POST /api/tuya/scene/{home}/{scene}`; the settings page
  uses the local-only `GET /api/tuya/devices` and `POST /api/tuya/test`.
- Panel: [`widgets/tuya.js`](../android/app/src/main/assets/www/widgets/tuya.js); demo data in `tools/pages/demo.js`.
- Translations: the widget's words are in `i18n.js` (`TUYA_I18N`); only English and Turkish so far.
