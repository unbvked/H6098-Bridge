# H6098 Bridge

**Make your Govee TV Backlight 3S follow your PC screen directly. No camera needed.**

I wanted my Govee backlight to match what my PC was actually showing, instead of what a camera saw. So this little Windows app reads the edges of the screen itself and sends the colours straight to the light over Bluetooth.

- **50 colour zones** around the screen, updated about 20 times a second
- **No camera and no cloud.** It talks to the light directly from your PC.
- **Gaming mode** for the quickest response, **Cinematic mode** for soft fades
- **Ignores black bars** in films, so the glow follows the picture
- **Adjustable** edge size, colour strength, brightness, speed and smoothing, all from the tray
- **Finds the light by itself.** Unpack, run, done.
- **Optional:** SignalRGB as the colour source

> **Only works with the Govee H6098.** Got a different model? [Claude could help you change it](#will-it-work-with-my-light).

The light itself is not modified, so the Govee app and camera still work when you pause or quit this.

![Tray menu](docs/tray-menu.png)

**Please note:** this is a hobby project, built with a lot of help from AI and tested on one PC with one H6098. If you try it on another setup, I'd love to hear how it goes. Open an issue with your light's model and what you saw.

It is not affiliated with, sponsored by or endorsed by Govee or SignalRGB. Their names are used only to say what this works with. Use it at your own risk.

## Will it work with my light?

| Light | Works? |
|---|---|
| Govee TV Backlight 3S, model **H6098** | Yes, this is the one it was made for |
| Any other Govee model | Not as it is. The app only looks for an H6098. |

The model number is usually on the control box, and in the Govee Home app under the light's settings.

Other models can have a different number of LEDs, a different layout, or a different way of talking over Bluetooth, so changing the model name alone is probably not enough.

### Have another model? Claude could help you change it

This app was built with [Claude](https://claude.ai), Anthropic's AI, and the source code is all here. You could ask Claude to adapt it for your light, even if you don't write code. Download the source, open the folder in Claude Code, and paste something like this:

```text
This app syncs a Govee H6098 to my PC screen. I have a Govee [YOUR MODEL] instead.
Read README.md and docs/how-it-works.md, then help me adapt it to my light.
First find out how my light differs: its Bluetooth name, number of zones, their
order, and the message format. Explain each step in plain words, and ask me before
sending anything to the real light. Lighting commands only: no firmware changes,
no factory resets and no guessing at unknown commands.
```

It may take some trial and error with your light in front of you, and some models may not be possible. If you get one working, please share it in an issue or pull request so others can use it.

## What you need

- Windows 11 with Bluetooth LE
- A Govee H6098, switched on and in Bluetooth range
- The main display in SDR. HDR is not supported.

## Install

1. **[Download the latest version](../../releases/latest)**. Under **Assets**, pick the file that starts with `H6098Bridge`, not "Source code".
2. Right-click the zip, choose **Extract All**, and pick a folder you want to keep it in, such as `Documents\H6098-Bridge`. Don't run it from inside the zip.
3. Close the Govee app on your phone. The light accepts one Bluetooth connection at a time.
4. Run `H6098Bridge.exe`. A small TV icon appears in the tray, and the light starts following the screen within a few seconds.

The program is not signed, so Windows may show a warning the first time.

To start it with Windows, press Win+R, type `shell:startup` and put a shortcut to `H6098Bridge.exe` in that folder.

To remove it, choose **Quit until next sign-in**, then delete the folder and the shortcut.

## Tray menu

| Setting | What it does |
|---|---|
| Pause lights | Stops and frees Bluetooth for the Govee app. Double-clicking the icon does the same. |
| Lights run by | This app (reads the screen) or SignalRGB |
| Mode | Cinematic fades between colours. Gaming shows them at once and responds fastest. |
| Smoothing | Length of the Cinematic fade. Longer is softer, but lags more. |
| Speed | 20, 22 or 24 updates a second. Go back to 20 if the light stops or jumps. |
| Detail | About 18, 26 or 34 colours at once |
| Edge size | How deep into the picture it looks, 8 to 40% of the screen height |
| Colour | Natural, richer or vivid |
| Ignore black bars | Looks inside the black bars of films |

## Settings file

`settings.txt` is created next to the program the first time you change a setting, and can be edited while it runs. It holds the tray settings, plus `light=`. Leave `light=` empty to use the first H6098 found. If there is more than one nearby, including a neighbour's, set its Bluetooth address, for example `light=AA:BB:CC:DD:EE:FF`. The address in use is written to `logs\bridge.log`.

## SignalRGB (optional)

Copy `H6098Canvas.js` from the `signalrgb` folder to `Documents\WhirlwindFX\Plugins`, restart SignalRGB, and set **Lights run by** to **SignalRGB**.

## Build and test

Nothing to install. It uses the C# compiler that comes with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File test.ps1
```

The program ends up in `out`. The tests use a simulated light and send nothing to real lights. They do read the screen, and briefly show a small test window.

## Known limits

- At 27 updates a second the test light froze for about half a second at a time, although it accepted every drawing. That is why Speed stops at 24.
- The light adds its own delay, which this app cannot remove. Filmed flashes took roughly 0.1 to 0.2 seconds from screen to wall.
- It is not known whether constant updates wear out the light's memory over the long term. A power-cut test suggested that drawings are not saved, but that is not proof.

How it works, including the Bluetooth format, is in [docs/how-it-works.md](docs/how-it-works.md).

## Licence

MIT, see [LICENSE](LICENSE). The Bluetooth encoding is ported from [govee-toolkit](https://github.com/damient/govee-toolkit), also MIT, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
