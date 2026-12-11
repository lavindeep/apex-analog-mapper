# Security policy

Apex Analog Mapper reads global keyboard input and drives a virtual game controller,
so it is a security-relevant tool. This document says what it touches, how it behaves,
and how to report a vulnerability.

## What the app touches

- Global keyboard input. The app reads keyboard events through Raw Input, reads key
  depth through the keyboard's own vendor HID interface, and installs a low-level
  keyboard hook. While the selected game is in the foreground, the hook blocks the
  mapped keys so the game sees controller input instead of keystrokes. Keystroke data
  stays in memory. The log records session events, calibrations and faults, never
  typing. It names a key only in a calibration line, or in a warning that the key
  presses deeper than its calibration.
- The keyboard's vendor interface. The app sends only read-only requests from the
  allowlist in `SensorRequest.cs`: a firmware version query (`0x90`) and a sensor read
  (`0xD7` on firmware 4.x, or `0xF3 0x50` on wired firmware 1.x). Nothing else is ever
  written to the keyboard, and the app never changes firmware or actuation settings. The
  sensor read goes only to a tested model, or to an untested one after you agree. A model
  whose firmware has no sensor read that anyone has found, such as the Apex Pro TKL
  Wireless Gen 3, gets only the firmware query.
- Capture files. The sensor check for an untested model keeps the keyboard's answers
  in memory. The app writes them to a file only when you press Export a capture and
  choose where to save it, and never uploads the file. It holds the app version, the
  time, the keyboard's model, product ID, firmware, Windows container ID and report
  sizes, its answer to the firmware query, the sensor readings from the last check
  with no key held and with one key held, and any answer the app couldn't read. It
  holds no record of typing. Each reading is a single moment and shows which keys were
  down right then.
- Issue links. After you export a capture, Open a new issue opens GitHub's keyboard
  support form in your browser. The link carries the keyboard's model, product ID and
  firmware, the card's status, the sensor check's result and the app version, so the
  form arrives filled in. Your browser sends that link to GitHub when you press the
  button. The capture itself goes up only if you attach it, and nothing is posted until
  you submit the form.
- A virtual controller through the ViGEmBus driver.

## Network posture

The app makes one kind of network request. It asks this repository's GitHub Releases
whether there is a newer version when it starts, unless it had an answer in the last six
hours, when you press Check for updates, and when you turn test versions on or off. The
check on start can be turned off on the Setup card. The request carries no account,
token or app version. There is no telemetry.

A new version downloads only when you press Update. Velopack checks the download against
the SHA-256 in the release's feed. That catches a damaged download, not a release
published by someone who controls this GitHub account. The download also replaces
Velopack's updater, `Update.exe`, at once. The new version installs when the app
restarts, never while mapping runs.

## What the installer touches

Setup.exe installs the app for the current user into `%LocalAppData%\ApexAnalogMapper`,
adds Start menu and desktop shortcuts, and registers an uninstall entry for the current
user. It needs no administrator rights and adds no service, driver or scheduled task.
Uninstalling removes all of that. Profiles, calibration, settings and the log live in
`%AppData%\ApexAnalogMapper` and stay after an uninstall, and so does Velopack's own
log in `%LocalAppData%\velopack`.

Your user account can change the files in the install folder, as with any app installed
for one user. Running the app as administrator, for a game that runs as administrator,
runs those files with administrator rights.

## Third-party kernel driver (ViGEmBus)

Virtual-controller output requires the ViGEmBus kernel driver. The app does not
bundle it, never downloads it, and never installs it. When the driver is missing the
app shows the version it needs and a button that opens the official releases page,
https://github.com/nefarius/ViGEmBus/releases, in your browser. Download it only from
there. Search results for "ViGEmBus download" include third-party mirrors, and no
mirror is official.

ViGEmBus is end of life. Its author archived the project in November 2023 and 1.22.0 is
the final release. The official binary is signed by Nefarius Software Solutions e.U.,
and 64-bit Windows checks that signature every time the driver loads.

## Unsigned binaries

Releases are unsigned. Windows SmartScreen will warn the first time you run the
installer. Every release lists the SHA-256 of each download in its notes and in
`SHA256SUMS.txt`. Check the installer's hash before running it.

## What the app never does

It never injects code into a game, never reads another process's memory, and never
installs a filter driver. Using it with online games that run anti-cheat may still
violate those games' terms of service. That is your call.

## Reporting a vulnerability

Open a public issue. This is a personal project with no private channel and no
bounty; I answer issues and pull requests, not email. Describe what the app does that
it should not, how you found it, and the version you ran. Responses are best effort.
