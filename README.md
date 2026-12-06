# NeuroJack Radio 1.0

NeuroJack Radio is a 64-bit Windows app that connects to a brain activity sensing headband and streams biofeedback readings to programs on this PC.

This is a personal biofeedback toy, not a medical device.

## Install

Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

NeuroJack Radio is portable. Download, unzip, and run the application.

## Run

Run NeuroJack Radio.exe, select your device and press Connect.

| Board | |
| --- | --- |
| Muse S | Default |
| Muse 2 | |
| Muse 2016 | |
| Muse S (BLED dongle) | |
| Muse 2 (BLED dongle) | |
| Muse S Athena | |
| Synthetic Board | No device, simulated data stream |

The NeuroJack Radio window displays contact quality, brainwave bands, focus, relaxation, movement, and the pulse trend. The band bar sensitivity slider (2–20 seconds) changes the responsiveness of the on-screen bars. The trend slider (15–180 seconds) changes how much of the pulse trend is shown on screen. Reset Baseline starts the focus, relaxation, and heart opening baseline calculation over.

The tray icon shows good contact, weak contact, or signal lost. Minimize hides the window to the tray. "Minimize to system tray on close" is on by default: closing the window hides it and leaves the headset connected. Disconnect releases the headset and leaves the app running. Quit from the tray icon releases the headset and exits. Ending the process from Task Manager leaves a Muse connected until the headset times out.

A second launch asks the running copy to show its window, then exits. If port 8765 or 8766 is already taken, the window opens with Connect disabled and the status "Ports unavailable".

Settings are saved in `config\neurojack.json` next to the exe: device, optional MAC address, theme (`system`, `dark`, or `light`), both sliders, and the tray-on-close choice. System follows the Windows app theme, including a change while the radio is open. The session log is `logs\neurojack.log`. When that file passes 1 MB, the current file becomes the previous one and a new log starts. Only one previous log is kept.

## Readings

Live numbers are sent only while a plugin is connected, 12 times a second.

`focus` compares the fast waves (beta and gamma) with delta, theta, and alpha. `relax` is alpha's share of the whole mix. Both wait 10 seconds for a full band window, then take their ordinary level from the middle of the next 20 seconds. After that, the bar follows about 20 seconds of signal, so a brief wobble does not swing it. Each bar is the height above that saved ordinary level. Half is that saved level. A loud stretch stays high, and a quiet stretch stays low, without moving the saved level. Reset Baseline, or a dropout of about 20 seconds, starts the opening again. During the opening, and whenever `trusted` is false, these two stay at the last number or are null.

`heart_rate` is beats per minute. `hr_base` is the middle of the first 20 seconds of accepted pulse. `hr_rise` is the current rate above that mark. A high rate does not lift the mark. A rest about 2 bpm under it can lower the mark over about two minutes. Reset Baseline, or a dropout of about 20 seconds, starts the heart opening again.

`movement` runs from 0 to 1. Low is still. Around 0.40–0.60 is moving some, including a small rhythm. High is moving a lot. It is null when the board has no gyro.

`contact` is the fraction of EEG channels on skin, from 0 to 1. `trusted` is true when EEG is live, at least half the channels are on skin, and the motion and jaw gates are clear. `settling` is true during the 30 second opening. `paused` is present and true when the signal has stopped; the last focus, relaxation, and heart numbers are held. `reason` is a short status such as `warming up`, `contact`, `motion`, `jaw`, or `signal paused`, and is empty when the signal is trusted and the opening is finished.

`oxygen` is included only when the board has a red and infrared pair and BrainFlow's estimate falls between 70 and 100. `battery` is included when the board reports one.

Focus and relaxation are NeuroJack’s own band-power scores, held against a personal opening baseline so they do not drift with the last ten minutes. BrainFlow’s mindfulness and restfulness models are not used.

## Plugin API

This process is the only one that opens the headset. Plugins subscribe on loopback.

| Socket | Address | Framing |
| --- | --- | --- |
| WebSocket | `ws://127.0.0.1:8765` | One JSON text message per frame |
| TCP | `tcp://127.0.0.1:8766` | One JSON object per line, UTF-8, ended with `\n` |

Connections from anywhere other than this PC are refused. History replies and live frames share the same connection. A client may send a command at any time.

### Live frame

```json
{
  "state": "running",
  "board_id": 39,
  "board_name": "Muse S",
  "focus": 0.62,
  "relax": 0.41,
  "movement": 0.18,
  "heart_rate": 72.0,
  "hr_rise": 4.0,
  "hr_base": 68.0,
  "contact": 1.0,
  "channels": [
    { "name": "TP9", "kind": "eeg", "live": true, "value": 12.4, "std": 8.1 }
  ],
  "settling": false,
  "trusted": true,
  "reason": ""
}
```

`state` is `disconnected`, `connecting`, `disconnecting`, `warming`, or `running`. Numbers that are not available are JSON `null`. `channels` always lists the board's channels; `value` and `std` appear when that channel has samples. `kind` is `eeg`, `ppg`, `gyro`, or another board channel kind.

These fields are added only when they apply:

| Field | When |
| --- | --- |
| `paused` | The signal has paused. The value is `true`. |
| `bands` | Band powers for the current slider window. Each item is `name`, `hz`, and `power`. |
| `oxygen` | A red/infrared estimate between 70 and 100. |
| `battery` | The board reported a battery level. |

The band names are Delta `2–4`, Theta `4–8`, Alpha `8–13`, Beta `13–30`, and Gamma `30–45`.

### Commands

Send a JSON object with a `cmd` field on either socket.

`show` raises the window. `toggle` raises it, or hides it to the tray when it is already showing. Neither command sends a reply. A second double-click of the exe sends `show` and then exits.

`history` asks for stored samples:

```json
{"cmd":"history","series":"heart","seconds":20,"at":1733240000.5}
```

`series` defaults to `bands`. `seconds` is the width of the window, at least 1 and at most 600, and defaults to 30. When `at` is set, it is a Unix time in seconds and the window is centered on it. When `at` is omitted, the reply is the newest `seconds` of stored samples. Samples are kept for 10 minutes at 4 per second. A gap in the signal is a gap in `t`. Missing samples are not filled with zeros.

The reply is one JSON object on the same socket. Every reply includes `cmd`, `series`, `seconds`, `kept` (600), and `at` when the request had one. An unknown series returns `"error": "unknown series"`.

| `series` | Payload |
| --- | --- |
| `bands` | `t`, `step` (0.25), and `bands`. Each band has `name`, `hz`, and `power` arrays. Powers use a fixed 10 second window. The on-screen slider does not change them. |
| `gyro` | `t`, `step`, and `gyro`. Each axis has `name`, `value`, and `std` (the 1 second spread). |
| `contact` | `t`, `step`, and `contact`. |
| `movement` | `t`, `step`, and `movement`. Same 0–1 bar as the live frame. |
| `focus` | `t`, `step`, and `focus`. Null during the opening. |
| `relax` | `t`, `step`, and `relax`. Null during the opening. |
| `heart` | `t`, `step`, `heart_rate`, and `hr_rise`. |
| `traces` | The live waveform picture only. A request with `at` returns `"error": "traces only cover the live picture"`. |

`t` and each value array have the same length.

## Build

The .NET 10 SDK on 64-bit Windows builds it. BrainFlow 5.24 is in `packages`, because the public NuGet feed stops at 5.23. `NuGet.config` points the restore at that folder.

```powershell
dotnet publish "src\NeuroJack.Radio\NeuroJack.Radio.csproj" -c Release -o publish
```

The result is a framework-dependent `win-x64` folder. The .NET runtime stays out of it. Run it with the .NET 10 Desktop Runtime.

`publish\native` contains the unmanaged libraries the app loads, with the BrainFlow MIT license and the SimpleBLE notice beside them.

## Third-party software

BrainFlow is included under the MIT license. The text is `src\NeuroJack.Radio\ThirdParty\BrainFlow-LICENSE.txt`.

SimpleBLE is included under the Business Source License 1.1. The notice is `src\NeuroJack.Radio\ThirdParty\SimpleBLE-LICENSE.md`. It may travel inside this app for a personal, non-commercial download. It is not licensed to be pulled out and shipped on its own. A paid or commercial release needs a SimpleBLE license.
