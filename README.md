# PrismKeys

Custom per-key RGB animations and key-reactive effects for your keyboard, on Windows.

![The effects in PrismKeys, as cards with a picture of each](docs/effects.png)

## Supported keyboards

| Keyboard | Through | Status |
|---|---|---|
| Aula F75 (USB `258A:010C`) | Its cable | **Tested on the real keyboard** |
| Aula F75 KR, F87 Pro, F99; Leobog Hi75C Pro; Redragon K686 Eisa Pro; Kreo Swarm (same USB number) | Their cable | Made from documentation |
| Any keyboard with Windows Dynamic Lighting | USB, nothing else needed | Made from documentation |
| Keyboards with Vial firmware and per-key lights | USB, nothing else needed | Made from documentation |
| **Razer** BlackWidow, Huntsman, DeathStalker, Ornata, Cynosa | USB, nothing else needed | Made from documentation |
| **SteelSeries** Apex 3, 5, 7, 9, Pro and M750 | USB, nothing else needed | Made from documentation |
| **Logitech** G213, G410, G512, G513, G515, G810, G813, G815, G910, G915, G PRO, PRO X Rapid | USB, nothing else needed | Made from documentation |
| **Corsair** K55 RGB Pro, K57, K60, K65, K68, K70, K95, K100, Strafe RGB | USB, with iCUE closed | Made from documentation |
| **Asus** ROG Azoth, Claymore, Falchion, Strix Flare and Scope; TUF K1, K3, K5, K7 | USB, with Armoury Crate closed | Made from documentation |
| **HyperX** Alloy Elite, Elite 2, FPS RGB, Origins, Origins Core, 60, 65; Origins 2 65 | USB, with NGENUITY closed | Made from documentation |
| **Wooting** One, Two, 60HE, 80HE, UwU RGB | USB, nothing else needed | Made from documentation |
| **Ducky** One RGB, One 2 RGB, Shine 7; **Anne Pro 2** | USB, nothing else needed | Made from documentation |
| Other keyboards that [OpenRGB](https://openrgb.org) lists | OpenRGB, open and with its SDK server started. PrismKeys cannot tell for certain that such a keyboard does not save every color to its own memory, and says so when it plays | Made from documentation |
| Any keyboard over 2.4 GHz or Bluetooth | | Not supported |

The exact models are in [Keyboards.txt](src/PrismKeys/Keyboards.txt); those of Logitech are in [LogitechUsb.cs](src/PrismKeys/LogitechUsb.cs). None of them needs the maker's program. If Razer Synapse, SteelSeries GG or Logitech G HUB is open, PrismKeys goes through it instead, so that the two do not fight.

**Akko, Epomaker, Attack Shark and Keychron** do not work with their original firmware, and neither does the Skyloong GK68HE Pro. The only known commands for their lights write every change to the keyboard's own memory, which an animation would wear out within hours. PrismKeys leaves these out on purpose, through OpenRGB too. The Skyloong GK104 Pro and the Valkyrie VK99 are left out as well: it is not clear whether they save what they are sent. All of these do work if they have Vial firmware or Windows Dynamic Lighting.

"Made from documentation" means it was checked only against simulated keyboards that follow the maker's or the project's description. If yours does not work, or its keys are in the wrong place, please [open an issue](https://github.com/MaxSirbu/prismkeys/issues) with its exact name.

PrismKeys finds the keyboard by itself, draws it with its own keys and fits every effect to it, from a number pad to a full-size board, ANSI or ISO. In **Settings** you can pick another keyboard, or correct its shape.

![The same effects on a full-size keyboard](docs/full-size.png)

## Features

- **47 effects.** 28 play by themselves, such as Christmas wave, Snowfall, an Eclipse, a Fireplace, the Weather in your city, a Clock on the number row and a Snake game that plays itself. 19 react to the keys you press, such as Lightning, Water, Soap bubbles, a Word trail and an Explosive Enter.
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
2. Connect the keyboard with its cable. If the table above names a program, open or close it as it says.
3. For an Aula, close the Aula software completely, including its icon next to the clock.
4. Open PrismKeys, choose an effect and press **Start on keyboard**.

The animation plays while PrismKeys is running. When it stops, the keyboard goes back to its own effect.

## Good to know

- **It does not change the keyboard.** PrismKeys only asks a keyboard what it is and sends live colors, which are not stored. It never touches the firmware, and sends nothing to a device that does not say it is one of the kinds above.
- **If Windows or another program also controls the lights**, the two will fight over them. For Dynamic Lighting, turn off *Use Dynamic Lighting on my devices* in Windows Settings if the colors flicker.
- **Key presses stay private.** Reactive effects look at which keys are down only while such an effect is playing. Nothing is saved or sent anywhere. Today's map counts how often each key was pressed, not in what order, and forgets it at midnight or when the app closes.
- **And the sound.** The music effects listen to what goes to your speakers, never to the microphone, and only while they are playing. The sound is turned into levels and dropped at once.
- **So does your screen.** Screen colors reads a small version of the main screen only while it is playing, keeps just the average color of each key, and never saves or sends the picture.
- **The weather is the only thing that goes online.** Weather sends the coordinates of the city you typed to [Open-Meteo](https://open-meteo.com) every 15 minutes, and only while it is playing. Finding the city sends just the name you typed. There is no telemetry, no account and no background service. OpenRGB and the makers' programs are reached only on this computer, if you have them open. Nothing else leaves it, and nothing at all while another effect plays.
- Animations and settings are in `Documents\PrismKeys`.

## For developers

To build the app yourself you need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). This creates `dist\PrismKeys.exe`, a single file that runs without installing .NET; `-Destination <folder>` puts it somewhere else.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

| Path | What it is |
|---|---|
| `src/PrismKeys/KeyboardLinks.cs` | Finding keyboards, their shape, and which key each light belongs to |
| `src/PrismKeys/AulaLink.cs`, `AulaModels.cs` | The Aula F75 and its relatives |
| `src/PrismKeys/LampArrayLink.cs`, `VialLink.cs`, `OpenRgbLink.cs`, `MakerLinks.cs` | Dynamic Lighting, Vial, OpenRGB, and the programs of Razer, SteelSeries and Logitech |
| `src/PrismKeys/UsbLink.cs`, `UsbDrivers.cs`, `LogitechUsb.cs` | The keyboards of the big makers, straight over USB |
| `src/PrismKeys/Keyboards.txt`, `tools/keyboards.py` | Their models and lights, and the script that makes that file from OpenRGB's source |
| `src/PrismKeys/Hid.cs` | The only code that opens USB devices |
| `src/PrismKeys/Keys.cs`, `KeyLayout.cs`, `KeyShapes.cs` | The keys, and where they are on every size of keyboard |
| `src/PrismKeys/Effects.cs`, `MoreEffects.cs` | Effects that play by themselves |
| `src/PrismKeys/LightEffects.cs` | Eclipse, neon, disco ball and fireplace |
| `src/PrismKeys/KeyEffects.cs`, `TypingEffects.cs` | Effects that react to keys |
| `src/PrismKeys/MusicEffects.cs`, `Sound.cs` | The music effects, and how they listen |
| `src/PrismKeys/MediaImport.cs` | Turning a GIF or a video into an animation |
| `src/PrismKeys/LevelBar.cs` | The volume and brightness shown on the number keys |
| `src/PrismKeys/ScreenColors.cs`, `DesktopDuplication.cs` | The effect that follows the screen, and how it reads it |
| `src/PrismKeys/Weather.cs` | The Weather effect, and how it asks Open-Meteo |
| `src/PrismKeys/MainWindow.xaml`, `Previews.cs` | The window and its four pages, and the pictures on the cards |
| `src/PrismKeys/Lang.cs` | Both languages: `Lang.T("English", "Română")` |
| `tools/test_key.py` | Lights a single key, for diagnosis |

To add an effect, write a `KeyEffect` class and list it in `KeyEffect.CreateAll()`. Take positions from `Keys`, never fixed numbers: the checks run every effect on 36 keyboards.

To add a keyboard of the Aula kind, add a line to `AulaModel.All`. For another kind, write an `IKeyboardLink` and list its `Find` in `KeyboardSearch.Providers`.

Run the checks with the command below. They also save pictures of the window and of every effect to the folder you give. Add `--keyboard 40` to play on the connected keyboard for 40 seconds.

```powershell
cd tests
dotnet run -c Release -- <output folder>
```

## Credits

The format of the live color packets comes from [OpenRGB](https://openrgb.org), whose Sinowealth driver documents this family of keyboards. OpenRGB is also the source of the key maps of the F75's relatives, and of the commands and key maps of every keyboard driven straight over USB. The key positions in `tests/boards.txt` come from [QMK](https://qmk.fm).

PrismKeys is an independent project. It is not affiliated with or endorsed by Aula or any other maker named here.

## License

Copyright (C) 2026 MaxSirbu

PrismKeys is free software under the GNU General Public License, version 2 or (at your option) any later version. See [LICENSE](LICENSE).
