# GH Tools

Windows tools for playing the PC release of Guitar Hero III with an Xbox PDP Riffmaster. The mapper supports both fret banks, Menu for Start, View for Back, green for Select, tilt for Star Power, and the whammy bar. The companion displays timed lyrics and records replays with physical strum timing.

## Build

Use a 64-bit Windows PC with Guitar Hero III installed, Visual Studio or Build Tools with the C++ desktop workload and a Windows SDK, and the .NET Framework compiler included with Windows. The mapper reads the paired USB receiver through the Windows GameInput runtime. Keep the game and the mapper at the same privilege level.

From the repository root in PowerShell, run:

```powershell
.\build.cmd build
```

The build runs the controller and overlay tests. The `build` folder contains `RiffmasterGH3.exe`, `GH3Lyrics.exe`, `GH3Audio.dll`, `GH3Replay.dll`, and the diagnostic and test executables. Start `build\RiffmasterGH3.exe` before opening GH3. It locates the installed game through Windows Installer and starts the companion when present. The mapper can also run by itself from a folder containing just `RiffmasterGH3.exe`.

If reports stop when GH3 has focus, check which GameInput runtime the mapper is using. On the original setup, `DisableGameInput` is set to DWORD `1` under `HKLM\SOFTWARE\Microsoft\GameInputRedist\Exe\RiffmasterGH3.exe` in the 64-bit registry view. That selects the Windows in-box reader for the mapper. Restart the mapper after changing the setting. Removing the per-executable value restores default runtime selection.

## Lyrics and replay

Keep the companion EXE and both capture DLLs together. Put an FFmpeg build with Chromaprint, libass, and libx264 on `PATH`. Place a generated `GH3Songs.index` beside the companion. An existing index from the same game installation can be reused. To generate one, use Python 3 and an existing copy of `vgmstream-cli.exe`:

```powershell
python .\tools\index_music.py 'C:\Games\Guitar Hero III' '.\build\GH3Songs.index' `
  --decoder 'C:\Tools\vgmstream-cli.exe' --scratch '.\scratch\music-index'
```

The overlay identifies the active song from GH3 audio. It reads `<game folder>\Lyrics\<song-id>.lrc` first. On a cache miss it looks up the artist and track name on LRCLIB and saves the matching timed lyrics in the same folder. You can add or edit your own `.lrc` files there. The companion needs permission to write in that folder to save lyrics automatically.

| Key in GH3 | Action |
| --- | --- |
| F6 / F7 | Show lyrics 250 ms earlier or later |
| F8 | Sync *My Name Is Jonas* manually at the first note |
| F9 | Reset song detection |
| F10 | Start a replay, then press again to save |

Replays include the game video, game audio when available, and a CSV of physical strums. The companion saves them in `Replays` beside its EXE. Switching away from the game ends the recording. The replay uses green rings for hits and red for misses or unclear results. When some strums are unclear, the save notification reports how many. Each strum pulses for about 200 ms, and fret guides stay visible at 10% opacity between strums. The score and fret-flash detection is calibrated for the 16:9 single-player HUD.

## Optional native tilt adapter

If GH3 already has a compatible 32-bit Santroller guitar backend, the optional wrapper preserves native fret and analog whammy input and applies the calibrated tilt thresholds. Build the wrapper in a separate folder:

```powershell
.\build-native-tilt.cmd build\native-tilt
```

Close GH3 before changing its DLLs. Back up the installed backend `xinput1_3.dll` and put a copy next to `GH3.exe` as `RiffmasterXInputBackend.dll`. Put the locally built wrapper in the same folder as `xinput1_3.dll`. Keep the backend's existing configuration. The mapper detects native mode when GH3 loads the adapter and `[overrides]` in the game's `input_config.ini` has `force_gh_guitar=1`. To undo the wrapper, close GH3 and restore your backed-up `xinput1_3.dll` under its original name.

## Source and diagnostics

| Path | Contents |
| --- | --- |
| `src/mapper` | Riffmaster reports, keyboard and mouse fallback, and foreground game detection |
| `src/native-tilt` | Optional 32-bit XInput wrapper |
| `src/singalong` | Game audio capture, song recognition, and lyrics overlay |
| `src/replay` | Window capture, strum logging, and replay annotations |
| `tests` | Controller decoding, song and lyrics timing, and replay matching checks |
| `tools` | Local song index builder and controller diagnostics |

Run `python .\tools\diagnostics\check_riffmaster.py 15` to print 15 seconds of guitar reports. The visual button and strum check, `python .\tools\diagnostics\riffmaster_live_test.py`, uses Tk and the GameInput redistributable. `build\tilt_probe.exe` writes raw tilt and whammy values to `tilt.csv` in the working directory. Start it in a scratch directory and stop it after sampling the movements you need. The focus probe accepts a runtime mode, a new log path, and the full game EXE path:

```powershell
python .\tools\diagnostics\gh3_route_probe.py inbox '.\gh3-focus.log' 'C:\Games\Guitar Hero III\GH3.exe'
.\build\lyrics_test.exe --audio '.\build\GH3Songs.index'
```
