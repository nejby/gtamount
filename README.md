# gtamount
![gtamount logo](Assets/gtamount.png)

gtamount is a addon mount for s&box that adds maps, vehicles and guns from original GTA Trilogy to Sandbox gamemode.
This mount only works with original GTA Trilogy games, Definitive Editions will never be supported.

![Tank and burning cars in Liberty City](Assets/screenshot1.jpg)

![Driving through Liberty City](Assets/screenshot2.jpg)

## AI Disclaimer
This project is a completly vibecoded slop. Sorry for disapointing anyone who hoped it's not gonna be AI coded. 
I truly apologize for that. Yes I believe it's possible to do this mount without AI coding at all.
But due to my lack of coding knowledge, I used Claude for this project.

Performance haven't been really checked on gpu's other than RTX 40 series, cards with 8GB VRAM should work great.
For any issues with bugs or perfomance please create an issue for this repository.

## Requirements 
- Your copy of Grand Theft Auto III from Steam or Retail/RGL (requires additional setup)

If you don't have the game, you can buy it directly from Rockstar digital store
http://store.rockstargames.com/game/buy-grand-theft-auto-the-trilogy
## Installation

1. Download latest release.
2. Extract gtamount folder to steamapps\common\sbox\mounts
3. GTA3 should appear in your mounts list.

## Using a copy that isn't from Steam

By default this addon defaults to Steam Version of GTA3, in order to change that use Choose GTA III folder.bat
In it choose your location where your GTA3 is installed, follow the instructions in the cmd window.
The bat file should only be launched from this directory "steamapps\common\sbox\mounts\gtamount"

## Multiplayer

Every player needs to have this mount installed in order to play with other players.


## Console settings

Open the console and type the name of a setting and a value, for example `gta3_traffic 0`. For the on/off settings, `1` is on and `0` is off.

**On/off settings.** The host sets these for everyone.

| Setting | Default | What it does |
|---|---|---|
| `gta3_peds` | on | People on the streets |
| `gta3_traffic` | on | Cars driving around |
| `gta3_parked` | on | Parked cars, boats and planes around the city |
| `gta3_boats` | on | People driving boats |
| `gta3_planes` | on | Dodos and airliners flying over the city |
| `gta3_trains` | on | Trains on the elevated line and in the subway |
| `gta3_bridge` | on | The lift bridge goes up and down. When off, it stays down |
| `gta3_time` | on | The clock runs, with day, night and changing weather |
| `gta3_wanted` | off | Wanted stars and the police that chase you |
| `gta3_bonnets` | off | Bonnets, boots and the back doors of vans can be opened by hand (not in the original game) |

**Numbers.** Only the values set by the host count, and they apply to everyone.

| Setting | Default | What it does |
|---|---|---|
| `gta3_peds_max` | 40 | How many people walk around near you |
| `gta3_traffic_max` | 14 | How many cars drive around near you |
| `gta3_police` | 6 | The most wanted stars you can get. Needs `gta3_wanted 1` |
| `gta3_hour` | -1 | Sets the hour, from 0 to 24. `-1` goes back to the normal clock |
| `gta3_clock` | 1 | Game minutes per real second. `0` stops the clock |
| `gta3_weather` | -1 | `0` sunny, `1` cloudy, `2` rainy, `3` foggy, `-1` changes like in the game |

**Graphics.** Every player sets this for themselves, and it is saved.

| Setting | Default | What it does |
|---|---|---|
| `gta3_detail` | 1 | How far away the city is drawn in full detail. `2` is twice as far, `0` is everywhere (slow) |

## Known issues

- Some mods may break the performance on the map
- Multiplayer is not perfect and there might appear some desync issues

## Building / working on it

You need s&box with its editor, and your own copy of GTA III.

1. Download or clone this repository.
2. Open `gtamount.sbproj` in the s&box editor. It compiles the code by itself.
3. To try the map, open `Assets/scenes/gta3_liberty_city.scene` and press Play.
4. To make a release, choose **GTA III > Build release** in the editor's menu, or type `gta3_build_release` in the console.
5. The finished mount is in `build/gtamount`. Copy that `gtamount` folder to `steamapps\common\sbox\mounts`.

The mount's code is in `Code`, its shaders are in `Assets/shaders`, and `Editor` has the tools that only the editor uses.

If your copy of the game isn't from Steam, install the mount first (see [Installation](#installation)) and use `Choose GTA III folder.bat` from the installed `gtamount` folder. It doesn't work from inside this repository.

If textures go missing after you have changed the code a few times, restart the editor.

## Credits

- Rockstar Games for creating GTA3 
- RE3 https://github.com/hottabxp/re3, their decompilation helped so much in this project.
- Facepunch for creating s&box
## License

The code of this project is under the [MIT License](LICENSE).

The license does not cover Grand Theft Auto III. The game, its models, textures, sounds and names belong to Rockstar Games and Take-Two Interactive. You need your own copy of the game.

This is a fan project. It is not made or supported by Rockstar Games, Take-Two Interactive or Facepunch.
