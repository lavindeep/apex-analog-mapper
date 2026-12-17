# Apex Analog Mapper

Apex Analog Mapper turns how far you press a key on a SteelSeries Apex Pro into a
virtual Xbox 360 controller. W becomes a throttle, S a brake, and A and D a steering
stick that moves as far as you press.

It is a Windows app, MIT licensed, and in alpha.

## Why I built it

The Apex Pro's switches are hall effect sensors. The keyboard knows how far down every
key is, but games only ever see on and off. I wanted to drive Forza Horizon 5 and 6
with W and S as real throttle and brake and A and D as real steering, the way a pad
does it. SteelSeries doesn't expose the key depth to games, so this app reads it from
the keyboard and hands it to the game as a controller.

Forza is what I play and what the default profile is set up for. Any game that takes an
Xbox controller works.

## What you need

- Windows 10 or 11, 64-bit.
- An Apex Pro. The sensor readout has been checked on the original Apex Pro TKL with
  firmware 4.9.1 and 4.16.8. The Apex Pro TKL (2023) and the Apex Pro TKL Gen 3 don't
  work. Neither do their wireless versions, on a cable or through their receiver. Their
  firmware has no request for key depth that anyone has found, so the Keyboard page says
  they aren't supported and the app never reads them. The full-size Apex Pro and Apex
  Pro Gen 3 show up as untested. The app tells you the risk and asks before it reads
  their sensors, and calibration learns where each key's sensor is. If you own one of
  them, [Add support for your keyboard](docs/adding-a-keyboard.md) says how to get it
  tested.
- The ViGEmBus driver, which creates the virtual controller. See below.

## Install

1. Download `ApexAnalogMapper-win-Setup.exe` from the
   [latest release](https://github.com/lavindeep/apex-analog-mapper/releases).
2. Check its hash. The release notes list the SHA-256 of each download. In PowerShell,
   `(Get-FileHash .\ApexAnalogMapper-win-Setup.exe).Hash -eq '<the hash from the notes>'`
   should print True.
3. Run it. The installer isn't code-signed, so SmartScreen says it doesn't recognize
   the app. Choose More info, then Run anyway.

The installer is about 70 MB and the app takes about 210 MB once installed, because it
carries its own copy of .NET and keeps its install package for the next update. It
installs for your user only, with no administrator prompt, adds Start menu and desktop
shortcuts, and shows up in Settings > Apps for uninstalling.

If you installed v0.1.0 from its MSI, uninstall that first. The two versions share
nothing.

### The controller driver

The virtual controller needs [ViGEmBus 1.22.0](https://github.com/nefarius/ViGEmBus/releases).
Download it from that page only. Searching for it turns up mirror sites, and none of
them are official. The app never downloads or installs the driver for you. When it's
missing, Home says so and offers a button to the release page.

ViGEmBus is finished. Its author archived it in 2023 and 1.22.0 is the last release.
It is still what almost every virtual controller tool on Windows uses, and Windows
checks its signature every time it loads.

## Getting started

1. **Keyboard.** Plug in the Apex Pro. If Home doesn't name it under Keyboard, press
   **Manage** and choose it there. If it says **Not tested yet**, read the risk and
   privacy notes under **Try this keyboard**. If you agree, press **Accept the risk
   and check**. Keep your hands off the keyboard until it asks you to hold a key.
2. **Game.** Start the game once, then choose it under Game on Home. The app
   remembers the game by its executable, so a restarted game keeps working.
3. **Calibrate.** Every key the profile reads for depth needs calibrating once. For
   W, A, S and D in the Forza profile:
   1. Press **Calibrate** on Home. Select a key to see its live sensor reading and
      both steps. The marks show its released and fully pressed readings.
      On an untested keyboard, press **Find sensor** first. Take your hands off the
      keyboard, then hold the key all the way down when the app asks.
   2. With the key up and your hands off the keyboard, press **Set released**.
   3. Hold the key all the way down and press **Set fully pressed** with the mouse.
      Hold until the reading is saved. Press **Next key** to continue.
4. **Start.** Press Start. The app waits for the game to come to the front, then
   blocks W, A, S and D from reaching it as keys and sends them as the controller
   instead.

The calibration is per keyboard and firmware version. A key that reaches full output
before it bottoms out says so on its row, which just means the last bit of travel does
nothing.

## Playing

- **Start before the game, if you can.** Start works either way, but some games only
  look for controllers when they launch, and the virtual controller only exists while
  mapping runs.
- **Steam Input.** If the game runs through Steam, turn Steam Input off for it.
  Otherwise Steam grabs the virtual controller and may remap or hide it.
- **Stopping.** Stop on Home or Stop mapping at the top of any page, or Ctrl+Left Alt+F12
  from anywhere, even with
  the game in front. The controller goes to rest and disappears, and your keyboard
  is normal again at once.
- **Alt-tab.** Keys are only blocked while the game is in front. A key you're holding
  when you come back to the game stays off until you let go of it once. The app didn't
  see it go down, so it waits to see it come up before trusting it.
- **Every keyboard.** While mapping, the mapped keys are blocked on every keyboard
  plugged in, not just the Apex Pro. Windows doesn't tell a keyboard hook which
  keyboard a key came from. The app notices and tells you once.
- **Games that run as administrator.** If the game runs as administrator and this app
  doesn't, the app leaves the game alone. Your keys reach it as plain key presses and
  the controller stays at rest. Home says so. Close the app and run it as
  administrator too.
- **No keyboard settings to change.** Rapid trigger and actuation point only change
  when the keyboard sends key presses. The app reads key depth directly, so leave them
  however you like them.

If the keyboard stops answering mid-race, the analog keys fall back to on and off with
a short ramp. Home shows a warning until the readings come back. That's there
so a hiccup doesn't cut your throttle mid-corner. It isn't meant to be driven on.

## Forza settings

These are the deadzone settings I use in Forza Horizon 6's advanced controller
settings:

![Steering deadzone inside 0 and outside 100, steering linearity 50, acceleration deadzone inside 0 and outside 100, and deceleration, clutch and e-brake deadzones inside 0 and outside 20](docs/images/forza-deadzones.png)

The ones that matter are the steering, acceleration and deceleration inside deadzones
at 0. A key's sensor barely changes over the first part of the press, so an inside
deadzone on top of that leaves the start of the press doing nothing.

For the same reason, every trigger and stick in the Forza profile uses the Default
preset, whose curve turns those small early readings into output. It gives about half the
output a fifth of the way into the press and three quarters at halfway. A profile
that still has the bindings 0.5.0-alpha shipped moves to Default the first time this
version loads it, and the old file stays beside it as `.bak`. A profile you edited keeps
the curves it has, and a binding on one of the old curves shows Custom. If the wheel
stays still for the first third of the press in one of those, select the steering binding
on the Profile page and choose Default under Preset. Default also puts back the ramps and
the stick settings. Do the same for the throttle and brake bindings, then press Save.

## Sharing setups

Each profile is one small file in `%AppData%\ApexAnalogMapper\profiles`. To share
yours, post it in
[Show and tell](https://github.com/lavindeep/apex-analog-mapper/discussions/categories/show-and-tell)
with the game settings you drive it with. The form asks for the file's contents, so
open it in Notepad and paste all of it.

To use someone else's:

1. In Notepad, paste the text they posted and save it in that folder under a new name
   like `forza-alex.json`. Set "Save as type" to All files so the name doesn't end in
   `.txt`. Use letters, numbers, `-` and `_`, and don't call it `forza.json`, or it
   replaces your own Forza profile.
2. Restart the app. The profile shows up in the Profile list on Home under the name its
   author gave it.

If a setup works well for a game, I may ship it with the app as a built-in profile.

## Updates

The app looks for a newer version on GitHub when it starts, unless it had an answer in
the last six hours. To check by hand, turn off **Check for updates on startup** in Settings.
Nothing downloads until you press Update, and the new version installs when you
restart the app, never while mapping runs. While you're on a test version like an
alpha, you're offered the next test version too.

## Troubleshooting

- **The game doesn't react to the controller.** Check that Steam Input is off for the
  game, that the game is set to use a controller, and that you started mapping before
  launching it.
- **Keys still type in the game.** The app only blocks keys while the chosen game is in
  front. Check that Home shows the right game under Game, with no warning
  about running as administrator.
- **Start stays greyed out.** Home says what's missing, with a button to
  the fix when there is one.
- **A key's calibration is refused.** Let go of the key, then press Set released
  again. If the key was down during that step, the reading is refused and nothing is
  saved.
- **An untested keyboard's sensor check fails.** Press Export a capture on the Keyboard
  page, then Open a new issue. The issue form opens with the keyboard's model, hardware
  ID, firmware, what the page says, check result and the app version filled in. Choose the
  connection and attach the file. Expand **What the file includes** before sharing.
  The file lists the app and file format versions, the time, the keyboard model,
  product ID, firmware version or read error, Windows container ID and report sizes.
  It includes the firmware reply if available, sensor readings from the last check
  and any unreadable sensor reply. It holds no record of your typing,
  but each reading is a single moment and shows which keys were down right then. The
  app writes the file only when you export it and never uploads it. Once it's attached
  to an issue, anyone can read it.
- **Something else.** Open folder in Settings opens the folder with the log. It records
  sessions, calibrations and faults, never your typing. It names a key only when you
  calibrate it or when the app warns about its calibration. File paths in it can show
  your Windows user name, so read it over, then attach it to a
  [new issue](https://github.com/lavindeep/apex-analog-mapper/issues/new).

## Uninstall

Settings > Apps > Apex Analog Mapper > Uninstall. Your profiles, calibration and log
stay in `%AppData%\ApexAnalogMapper`. Delete that folder if you want them gone too.

## What it never does

The app never injects anything into a game, never reads another program's memory, and
never installs a driver of its own. It reads the keyboard, blocks keys with a normal
Windows keyboard hook, and drives a controller through ViGEmBus. Using it in an online
game with anti-cheat may still break that game's rules, and that's your call.
[SECURITY.md](SECURITY.md) lists everything the app touches.

## Building from source

You need Windows and the .NET 10 SDK.

```
dotnet build ApexAnalogMapper.slnx
dotnet test ApexAnalogMapper.slnx
```

`scripts/pack.ps1 -Version 0.6.0` builds the installer with the
[Velopack](https://velopack.io) CLI (`dotnet tool install -g vpk --version 1.2.0`).
[CONTRIBUTING.md](CONTRIBUTING.md) covers the hardware tests and how to send a change.

## License

MIT. See [LICENSE](LICENSE).
