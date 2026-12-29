# How it works

## Code

C# 5, compiled with the .NET Framework 4 compiler that comes with Windows.

| File | Purpose |
|---|---|
| `BleLab.cs` | Bluetooth connection, encoding, drawing frames, command line |
| `LiveTrial.cs` | Main loop, colour grouping (`Palette`), fading (`Blend`), pacing (`Rate`), offline tests |
| `GpuCapture.cs` | Desktop Duplication capture, 8x shrink on the GPU, zone colours, black bar sampling |
| `Bridge.cs` | Worker process, one Bluetooth session per run |
| `Tray.cs` | Tray icon, settings, black bar logic, main process that restarts the worker |

Without arguments the program starts the tray icon and one child process that runs the backlight. It is restarted if it stops.

## Colours

Each zone is a weighted average of its part of the edge. Strong colours and pixels near the edge count for more (`RichBox`), so a deep edge does not turn grey. The 50 zones are then grouped so that a drawing fits in 7, 9 or 11 Bluetooth packets, depending on the Detail setting.

## Bluetooth

Seen on one H6098. Other firmware may differ.

- Service `00010203-0405-0607-0809-0a0b0c0d1910`, write characteristic ending `2b11`, notify ending `2b10`
- 20-byte packets, last byte is an XOR checksum, 15 ms connection interval
- Encoded link: handshake `E7 01`, then `E7 02`, then AES-128-ECB on 16-byte blocks and RC4 on the rest. Ported from govee-toolkit.
- Drawing: `A3` packets, command type 3, body `9, 0, 100, background RGB, group count`, then per group `count, R, G, B, zone numbers`. The last packet has index `FF`. The reply is `A3 03 <status>`, 0 means accepted.
- Show the drawing: `33 05 0A 20 03`
- Power: read with `AA 01`, on with `33 01 01`
- Zones seen from the front: 0-8 left (bottom to top), 9-24 top (left to right), 25-33 right (top to bottom), 34-49 bottom (right to left)

## Local ports

The app listens on this PC only (127.0.0.1).

| Port | Content |
|---|---|
| UDP 46098 | Backlight colours from SignalRGB: `H50`, then 50 RGB colours |

## Measurements

From one setup, so treat them as a guide.

- Screen to the last Bluetooth packet: 16 ms median with a moving test window, about 18 colours, at 20 updates a second
- First packet to the light's confirmation: about 50 to 60 ms, with 1 to 33 colours alike
- Filmed screen to wall: 0.12 to 0.19 s at 20 updates a second. At 27 the light froze for about half a second at a time.
- "Accepted" does not mean "shown". Judge speed changes by eye or by filming.

## Commands on a real light

These need the app paused first. Use `auto` or the light's Bluetooth address. Run them with the console build, `out\test\H6098Test.exe`.

| Command | Purpose |
|---|---|
| `info auto` | Reads versions and link details, changes nothing |
| `sizetest auto` | Times drawings of different sizes, shows moving colours for about 20 s |
