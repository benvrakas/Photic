# Photic

A graphics overhaul for Subnautica: path traced light, a simulated ocean, volumetric water, weather and upscaling. It is named after the photic zone, the depth that sunlight still reaches.

**Status: in development.** The first beta is on [Nexus Mods](https://www.nexusmods.com/subnautica/mods/4724). Things change daily, and the newest parts may not have been tried in the game. Photic is developed on the current Steam version of Subnautica in single player. Nitrox, other mods and Below Zero are untested.

## What it does
- **Light:** path tracing with bounced light, reflections and shadows from the sun, lamps and glowing plants. A simpler light made from voxels is meant for cards without ray tracing.
- **Sea:** waves from an ocean spectrum, foam, wakes, caustics and god rays shaped by the waves above.
- **Water:** turbidity per region, light beams, marine snow, and silt that swirls, spreads through caves and settles again.
- **Sky:** clouds, storms, lightning, haze, sea mist and rain.
- **Materials:** ground with real depth, glass that bends the view, eyeshine and glittering scales.
- **Picture:** FSR 3 upscaling and frame generation, DLSS and FSR 4 (you add the files of NVIDIA or AMD yourself, the menu leads you to them), and HDR output.
- **Menu (F9):** presets, a search and a slider for almost everything. Most effects can be switched back to the game's own, one by one. F10 turns the whole mod off and on.

## What it needs
- Windows and DirectX 12. Photic starts the game on DirectX 12 without changing the game's files.
- BepInEx 5.
- For path tracing: a card with DirectX Raytracing 1.1 and shader model 6.5, such as GeForce RTX 20 or Radeon RX 6000 and newer. **Only tested on an RTX 3080 Ti.** Reports from AMD cards are very welcome.

## Building
See [BUILDING.md](BUILDING.md). For how the game's engine behaves and how our work gets into its frame, read [docs/engine-notes.md](docs/engine-notes.md) before touching the plugin or the shaders.

| Folder | What is in it |
|---|---|
| `src/Photic` | The mod: settings, menu, and everything that hooks into the game |
| `src/Photic.EarlyStart` | Loads before the game's engine and switches it to DirectX 12 |
| `native/PhoticNative` | Ray tracing, light, water volume and silt on the graphics card |
| `native/PhoticUpscale`, `native/PhoticFrames` | DLSS, FSR, frame generation, HDR |
| `native/PhoticStart` | The small part that hands the engine a changed settings copy |
| `unity/PhoticShaders` | All shaders drawn by Unity |
| `tools` | Build scripts, and the generator of our own effect pictures |

## Contributing
Fork it, change it, and open a pull request if you want it in here.
- Say what you changed, on which card you tried it, and add a before and after picture if it changes the look.
- A new look gets a slider or a switch. An effect that replaces one of the game's keeps a way back to the original.
- Never add game files, or files of NVIDIA or AMD.

Day-to-day work happens in a private copy with test tools made for one PC, and finished steps are copied here. Pull requests are carried over by hand, so it can take a while. Numbers such as KI-80 or T-68 in comments point to that copy's lists of problems and trials.

## License
[MIT](LICENSE). Third-party parts have their own terms: [THIRD-PARTY.md](THIRD-PARTY.md).

Photic is an unofficial fan project. It is not made or endorsed by Unknown Worlds. Subnautica and its content belong to their owners, and this repository contains none of the game's files.
