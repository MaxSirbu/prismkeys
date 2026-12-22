# PrismKeys

Custom per-key RGB animations and key-reactive effects for your keyboard, on Windows.

![The effects in PrismKeys, as cards with a picture of each](docs/effects.png)

## Supported keyboards

| Keyboard | Connection | Status |
|---|---|---|
| Aula F75 (USB `258A:010C`) | Cable | Works |
| Aula F75 | 2.4 GHz, Bluetooth | Not supported |

The goal is to support every RGB keyboard. Today it is only the one above.

## Features

- **50 effects.** 29 play by themselves, such as Christmas wave, Snowfall, an Eclipse, a Fireplace, the Weather in your city, a Clock on the number row and a Snake game that plays itself. 21 react to the keys you press, such as Lightning, Water, Dominoes, Soap bubbles, a Word trail and an Explosive Enter.
- **Music.** Two effects follow the sound your computer plays: an Equalizer and a Music pulse.
- **Screen colors.** One of the effects makes the keys follow the colors on your main screen, for films and games.
- **Adjustable.** Every effect has a speed, and most let you pick the colors.
- **Volume on the keys.** When the volume changes, for example with the knob, keys 1 to 0 show it for a moment.
- **Brightness from anywhere.** Ctrl+Alt+↑ and ↓ change the keyboard brightness, even while the window is closed.
- **Easy to find.** Search effects by name, show only your favorites, or only those that react to keys. See them as cards with a picture, which moves when the mouse is on it, or as a list.
- **One click plays an effect.** Its ⋮ menu, shown when the mouse is on it, adds it to your favorites or opens it to change its speed and colors. The Favorites filter shows only your favorites.
- **Sorting.** In your own order, by name, recently used first or most used first.
- **Your own order.** In the list view, drag effects up or down with the mouse.
- **Your own animations.** Draw them frame by frame in Create effect; My effects keeps them. Each one is a small `.json` file you can share.
- **From a GIF or a video.** Import… turns a GIF or a video (MP4, MOV, WMV, AVI, MKV) into an animation: each key takes the colour of its part of the picture.
- **Runs in the tray**, and can start with Windows.
- **English and Romanian.**

![Drawing an animation](docs/editor.png)

## Getting started

You need Windows 10 or 11 (64-bit).

1. Download `PrismKeys.exe` from the [latest release](https://github.com/MaxSirbu/prismkeys/releases/latest). There is nothing to install. The file is not signed, so Windows may show a warning the first time you open it.
2. Connect the keyboard with its cable.
3. Close the Aula software completely, including its icon next to the clock.
4. Open PrismKeys, choose an effect and press **Start on keyboard**.

The animation plays while PrismKeys is running. When it stops, the keyboard goes back to its own effect.

## Good to know

- **It does not change the keyboard.** PrismKeys only asks for the model and sends live colors, which the keyboard does not store. It never touches the firmware.
- **Key presses stay private.** Reactive effects look at which keys are down only while such an effect is playing. Nothing is saved or sent anywhere. Today's map counts how often each key was pressed, not in what order, and forgets it at midnight or when the app closes.
- **And the sound.** The music effects listen to what goes to your speakers, never to the microphone, and only while they are playing. The sound is turned into levels and dropped at once.
- **So does your screen.** Screen colors reads a small version of the main screen only while it is playing, keeps just the average color of each key, and never saves or sends the picture.
- **The weather is the only thing that goes online.** Weather sends the coordinates of the city you typed to [Open-Meteo](https://open-meteo.com) every 15 minutes, and only while it is playing. Finding the city sends just the name you typed. Nothing else leaves the computer, and nothing at all while another effect plays.
- Animations and settings are in `Documents\PrismKeys`.

## For developers

To build the app yourself you need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). This creates `dist\PrismKeys.exe`, a single file that runs without installing .NET; `-Destination <folder>` puts it somewhere else.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

| Path | What it is |
|---|---|
| `src/PrismKeys/Device.cs` | The only code that talks to the keyboard |
| `src/PrismKeys/Keys.cs` | Position and LED index of every key |
| `src/PrismKeys/Effects.cs`, `MoreEffects.cs` | Effects that play by themselves |
| `src/PrismKeys/LightEffects.cs` | Eclipse, neon, disco ball, candle and fireplace |
| `src/PrismKeys/KeyEffects.cs`, `TypingEffects.cs` | Effects that react to keys |
| `src/PrismKeys/MusicEffects.cs`, `Sound.cs` | The music effects, and how they listen |
| `src/PrismKeys/MediaImport.cs` | Turning a GIF or a video into an animation |
| `src/PrismKeys/LevelBar.cs` | The volume and brightness shown on the number keys |
| `src/PrismKeys/ScreenColors.cs`, `DesktopDuplication.cs` | The effect that follows the screen, and how it reads it |
| `src/PrismKeys/Weather.cs` | The Weather effect, and how it asks Open-Meteo |
| `src/PrismKeys/MainWindow.xaml`, `Previews.cs` | The window and its four pages, and the pictures on the cards |
| `src/PrismKeys/Lang.cs` | Both languages: `Lang.T("English", "Română")` |
| `tools/test_key.py` | Lights a single key, for diagnosis |

To add an effect, write a `KeyEffect` class and list it in `KeyEffect.CreateAll()`.

Run the checks with the command below. They also save pictures of the window and of every effect to the folder you give. Add `--keyboard 40` to play on the connected keyboard for 40 seconds.

```powershell
cd tests
dotnet run -c Release -- <output folder>
```

## Credits

The format of the live color packets comes from [OpenRGB](https://openrgb.org), whose Sinowealth driver documents this family of keyboards.

PrismKeys is an independent project. It is not affiliated with or endorsed by Aula.

## License

Copyright (C) 2026 MaxSirbu

PrismKeys is free software under the GNU General Public License, version 2 or (at your option) any later version. See [LICENSE](LICENSE).
