# Notes on the game's engine

Things that took effort to find out. Read this before touching the plugin, the shaders or the tests.

## Starting on DirectX 12
- The list of graphics versions is in `globalgamemanagers`, which the game reads before any mod code runs.
- `Photic.EarlyStart` runs before that. It writes a changed copy to `BepInEx/cache`, and `PhoticStart.dll` redirects the reading to it (`CreateFileW` in UnityPlayer's import table). The game's own file stays untouched.
- After two failed starts it goes back to DirectX 11, and `StartCheck.cs` says so in the game. `dx12-tries.txt` in the settings folder keeps count.

## Handing work to the graphics card on DX12
- **Unity's own way (`ExecuteCommandList` in its plugin interface) is not safe here.** The game has graphics jobs on, and the work then lands out of order. In a large base this lost the graphics card while loading.
- Switching graphics jobs off also cures it, but costs about 3 ms per frame.
- **What we do:** Unity records a do-nothing `DispatchCompute` as a marker. The plugin watches for it and puts our work right behind the Unity work that holds the marker.
- **Rays are cast in the same frame they are shown in** (since 2026-12-28). A frame goes like this:
  1. Start of the frame (`NativeRays.FrameStart`): new shapes are copied and built, while Unity uses none of its own buffers.
  2. Right before the camera draws (`Illumination.Prepare`, `NativeRays.Flush`): everything that moved, and the list of traced things.
  3. After the surfaces, the sea and the glass are drawn, a dispatch of 59 x 53 x (packet number) marks the place. The plugin records the rays there, in Unity's own list (`TraceHere` in `plugin.cpp`), and `frame_hooks.cpp` puts back what Unity had set.
  4. The light is added right after that. The order of the camera's command buffers matters: `Illumination.Reorder`.
- Start the game with `-photic-late` for the old way: rays at the start of the next frame, so all light is one frame old. It also takes over when the marker can't be watched. Shaders look things up through the camera that belongs to the light, so they work with both. The patches that hid the worst of it are out (T-73): fast turns show more wrong edges that way.
- `PhoticNative.dll` and `PhoticUpscale.dll` each have their own copy of `frame_hooks.cpp`. Both follow what Unity sets, so anything put back has to go through the list's own methods, or the other one loses track.
- Textures shared with Unity are bound to the marker, so Unity brings them into the right state.
- To read a traced result back in a test, wait **two** frames after asking for it.
- DLSS and FSR use the same trick, but in Unity's own list: the plugin records them where a compute dispatch of 61 x 53 passes by. Unity has then already put the textures in the right state.
- **Unity hands over textures "without type"** (`R16_TYPELESS` and so on). A view needs a real format, or the driver crashes much later in some unrelated place. `Typed()` in `plugin.cpp` lists them all. If the game dies while loading, run the test with `-Check`: the message about `CreateShaderResourceView` names the format.
- **An empty texture slot in a drawing shader can crash the driver too.** Give every texture a stand-in from the start (`Sea.cs`).
- **Frame generation must own the window's swap chain,** which the game makes before normal BepInEx plugins load. A preloader patcher (`Photic.EarlyStart`) loads our plugin early enough.

## Reading the scene
- Asking Unity for a mesh's buffers waits for the render thread, up to 134 ms in one frame. Terrain and grass are read from normal memory, other meshes only when the render thread is idle.
- A new mesh must not be copied until 2 frames later, or the copy is all zeros.
- The game has helper shapes the camera never draws, such as a 36 m box around each Seamoth. Layers the main camera leaves out are skipped.
- Unity's built-in ray tracing slows every frame until the game closes, up to 40 ms with the full scene. That is why we have our own plugin.

## Shaders
- The game ships its compute shaders for DX11 and OpenGL only. Ours replace the two for waves. `EyeHistogram` (automatic exposure) has the same gap.
- No shader in the game's main files uses tessellation.
- **`Graphics.DrawProcedural` draws every pass of a material** on the screen. A pass meant only for our own command buffers needs a `LightMode` tag that Unity does not know.
- Unity leaves shader versions for instancing out of the bundle unless `m_InstancingStripping` is 2 in the Unity project's graphics settings.
- **Two families store shine differently.** `MarmosetUBER` (bases, vehicles, creatures, most plants) stores the shine colour already multiplied by the highlight's strength. The `UWE/...` shaders (terrain, grass, some corals, lava; not `UWE/Marmoset/...`) store it raw and never show a reflected image. Terrain also writes its opacity where the gloss belongs. `RawShine.cs` turns that shine off while our light is on.
- A highlight is also multiplied by the brightness of its own lamp, with odd colour weights (0.04, 0.46, 0.006).
- **Sunlight under water** fades along the slanted path from the surface: `exp(-path * mix)`, where `mix` goes from the loss per colour to the smallest of the three with distance. The biome's `sunlightScale` is only for fog.
- **All other light under water** fades as `exp(-loss * (distance - startDistance))`. The first `startDistance` metres are clear, 25 m by default and set per biome.
- **Glow outside** goes from `_GlowStrength` by day to `_GlowStrengthNight` at night. `_UweLocalLightScalar` says how much daylight there is.
- Colour alpha below 1 in the surface data means terrain. The reverse is not true: fully opaque ground writes 1 too, so never rely on it alone.
- **All Harmony prefixes of a method run**, also after one of them returned false. A prefix with side effects has to check itself whether the original is skipped (`Upscaler.Later`).
- **The game's motion blur** is a command buffer before the screen effects. It smears whatever is there, so with upscaling it runs after it (`Upscaler.BlurLater`).
- **Glow of ground and grass:** `UWE/Terrain/...`, `UWE/SIG` and `UWE/SIG Terrain Grass` have no glow texture of their own. Glow = colour x the green channel of the `SIG` texture x a strength (`_EmissionScale` and similar, or `_SIGstr`: y by day, w at night).
- Terrain textures are ordinary images, projected onto the ground from three sides and blended per ground type. Each ground type is a layer drawn over the one below.

## Motion vectors
- **The game marks all terrain and grass "never record motion"** (`ForceNoMotion`), also when the camera moves. That is most of the picture, and it smears with anything that relies on motion: DLSS, FSR, frame generation, TAA. We change it where the game makes the pieces (`Upscaler.TerrainMoves`).

## Animated shapes
- Weights sit in vertex stream 2 with 1, 2 or 4 bones per corner. Most of these meshes can't be read from normal memory, but their buffers on the graphics card can.
- A newly spawned creature reaches the traced scene after a few seconds, because its mesh is only asked for when the render thread is idle.

- **Many creatures and plants have a hidden skeleton** (426 skinned parts): `SkinnedMeshRenderer.bones` is empty, so nothing outside Unity knows their pose. `HiddenBones.cs` lays it open once per object, close to the player, and puts the animation back where it was (at most 2.3 ms, one per look round).

## The sea ([code](../src/Photic/Sea.cs))
- The game's `WaterSurface` hands its patches over in `OnPreCull`, before our own hook on `Camera.onPreCull`.
- Its mesh reaches exactly as far as the camera sees (1 to 2 km), so from high up the sea ends below the horizon. Our shader pulls the last ring out.
- Doors in the Aurora switch the sea off (`DisableWaterRenderingVolume` → `Player.SetDisplaySurfaceWater(false)`). Teleporting past them leaves it on; `Scenes.InTheShip` does it for the tests.
- `WaterClipProxy` draws how far hulls are away, seen from above; that keeps the sea out of bases and vehicles.
- Every `WaterSurface` makes its own material in `Start`, and the main menu's water is another one than the world's.
- Things on the water get speed, not a new position: moving them by position makes the camera jerk.
- **One value that is not a number (NaN) turns the picture black,** in a patch that grows: the smoothing passes hand it to the neighbours and the memory of earlier frames keeps it. `normalize` on the card can give a direction a hair longer than 1 (3 in 2 billion, measured), so `pow(1 + d.y, 5)` got a negative base. Always `saturate` the base of a `pow`. `Sane()` and `Broken()` in `scene.hlsli` keep such values out of everything that is remembered; new passes that remember something need them too.
- **`GenerateMips` fills only the first layer of a texture array;** the smaller versions of all others stay 0. Use `Mips.Make` instead.
- The main menu has water of its own (`WaterBiomeManager`), whose textures are gone once a world loads. Never keep something of the game's across that; ask for it afresh.
- `ReadPixels` always reads the first layer of a texture array. Copy the layer to a flat texture first.

## Sky and time ([notes](sky.md))
- The game's day runs unevenly (`GetDayNightCycleTime`), so tests find a time by the height of the sun.
- At night `uSkyManager.GetLightDirection()` is the sun below the horizon; `GetRealLightDirection()` is the lamp that shines from above as moonlight.
- The game's last image step does not declare its depth of field textures as properties. `GetTexture` finds nothing and logs an error each time; catch them where the game sets them.

## Tests
- `tools/run-api-test.ps1 -Apis dx12 -Only <test>` loads a copy of a save, runs the test and puts the game back. Results land in `test-results/<test>`. Shorter: `bash tools/test.sh <test>`.
- `-Check` lets DirectX report wrong commands to `checker.txt` in that folder. Slower.
- If a test is cut off, run `tools/restore-game.ps1`.
- Every test ends with FAIL when the graphics driver reported errors (Windows event log, nvlddmkm 153), or when the game crashed.
- **An error of the card that DirectX's checker does not see** is inside a shader. `card-errors` swims the same way with one part switched off at a time; `NativeRays.LeaveOut` leaves out single passes. KI-39 was found that way: a root buffer that was not set yet. `scene.hlsli` is shared, so a shader that starts reading `Frame` needs it bound before it runs.
- The save has story events waiting (the Sea Emperor covers the whole screen). Tests block them.
- Every test rebuilds the C# code, so don't change code while one runs.
- `bash tools/test.sh a b c` runs all traced-light tests in one launch of the game.
- To look around yourself: `tools/play.ps1` (a new creative world with a glass base, recording every frame; `-Save slotNNNN` for a copy of a save) or `tools/play-nitrox.ps1` (Nitrox server on a copy of a Nitrox world; join through Multiplayer). Nitrox is started by our test plugin, so `Assembly-CSharp.dll` is not patched.
- `tools/play-nitrox.ps1 -TerrainTest` joins a copy of a Nitrox world twice by itself and checks that dug terrain stays (`../TerrainKeeper`). A copied world has the same player ids as the original, so the kept terrain also carries the name of the copy.

| Test | What it does |
|---|---|
| `gi`, `gi-check` | Light in the base and outside, right frame, traced distances |
| `tour` | Floating island, shallows, Lost River |
| `power-and-ride` | Power cut; ride in a Seamoth, with trails and grain in motion measured per mode |
| `fog` | New water against the game's by day: same look in one biome, biome edge, from above the surface |
| `fog-night` | The same at night: base and Seamoth |
| `fog-edge` | The game's own fog at a biome edge, and the numbers it uses |
| `fog-steady` | Does the water hold still? Records how much blocks of the picture swing near glowing things |
| `fish` | Glowing fish schools: our place for each school against the game's, and pictures with and without their light |
| `dust` | Dust and bubbles against the game's own, in a base, outside, from the Seamoth and in its beam. Also lists everything nearby that glows without giving light, and why |
| `card-errors` | Errors of the graphics driver while swimming into loading world, with one part of the mod switched off at a time, and a picture of each. `card-errors:0,7` does only those parts |
| `hitches` | Hitches on the same swim, back and forth, and where their time goes; with and without *Smoother Loading* |
| `ground-repeats` | The ground with and without repeats at five places. `ground-repeats:paint` takes straight-on pictures of the bare colours, measured by `tools/repeats.py` |
| `settings-menu` | Settings menu, with real mouse clicks: a picture of every page and preset, saving and loading, and whether every setting changes the picture |
| `reference` | Our light against the slow, nearly correct picture |
| `reflections` | Composed shots for reflections and path tracing: fabricator and corridor |
| `reflections-outside` | The same outside: base by day, Seamoth at night, and the raw surface data |
| `glow` | Light in the dark base split by source, at sunset and at night, with the reference |
| `dark-base` | Inside the base with the lights off, by a window: light coming in from outside |
| `raw-textures` | Audit: is everything of the game that we replace really off? With all glow switched off the picture must be black, at 11 places |
| `bones` | Puts nine kinds of creature in front of the camera and compares where they are drawn with where rays find them |
| `ray-reconstruction` | DLSS ray reconstruction next to DLSS with our own smoothing: pictures, shimmer, cost, and the guide pictures it gets. `ray-reconstruction:wreck,deep` does only those places |
| `wakes` | Wakes, rings and drifting foam: hulls of two sizes, a falling ball, a real Seamoth, streaks in calm and rough weather, cost |
| `kicked-dust` | Dust kicked up by swimming, a Seamoth and a falling thing: how much is raised, how fast it settles, pictures, cost |
| `silt` | The moving silt in tall caves: a diver, a Seamoth and a Prawn Suit (walking and on its jets) stir for 10 s; silt at seven heights right after and 30 s later, pictures, cost. `silt:jelly,diver` takes only that place and those cases |
| `horizon` | Under water at 5 m, 32 views: is there a line between the water and the underside of the sea? Look at the pictures too, a soft step passes `horizon:rays`: the god rays alone from 8 degrees below to 12 above the horizon, in four views: light, color and pattern. `horizon:lamps`: lamps at night from below at the surface and towards far creepvines. `horizon:sun`: god rays from the side and towards the sun, original beside. Several at once: `horizon:rays,lamps,sun` |
| `upscaling` | DLSS and FSR: jitter and motion direction, detail, cost |
| `upscaled-base` | Every way to enlarge the picture inside and outside a base: brightness, speckles after a quick turn, cost. `upscaled-base:in-corridor,off,dlss,player` picks views and ways; `player` uses the menu's settings with motion blur |
| `holograms` | The light of the scanner room's map with lights on and off, of the Seaglide's map at night, and of the Cyclops' hologram |
| `glass-moving` | Quick turns and dashes next to bent glass, some with a limb swinging past. The last picture of the movement is compared with the same view at rest. `-2-worst` shows the worst place: moving, at rest. `glass-moving:window-turn` picks views |
| `surface-data` | What the game says about surfaces against what our light makes of it: base colour, shine, gloss, glow, and which shaders write them. `surface-data:grass,coral` |
| `frame-generation` | Frame generation: frames shown per second, still and moving pictures taken from the desktop. Gets its own launch |
| `sea` | Our sea next to the game's in 12 views from above and below, with cost. `sea:open,night` does only those views, and adds each layer of the picture alone and the measurements of the waves. `sea:skim` puts the camera at the surface: is the height of the water we read back the one in the picture, and how does the waterline look. `sea:foam` goes from a calm day to a storm and to the shore: how much of the sea is white, our foam next to the game's, cost. `sea:surface` compares looking through the surface and waves that mirror waves, each on and off at the same moment, with cost. `sea:caustics` shows the light on sand as a storm comes and goes |
| `floating` | Lifepod, Seamoth, vehicle bay and the swimming player with Wave Motion at 0 and at 1: do they follow the waves, is the ride smooth, does who stands in the lifepod stay put |
| `switches` | Every effect switched off brings the game's own back: pictures of the original, everything new, everything off and each one by itself. Measures whether the caustics lie where the original has them |
| `main-menu` | The scene behind the main menu, before any save is loaded: what is in it, pictures in each lighting mode and in a storm |
| `main-menu:as-played` | Starts like it does for a player: the menu after a start and after coming back from a world, with F9, Esc, the Graphics button and real mouse clicks |
| `tone-mapping` | The four tone curves side by side, whether every frame goes through ours, and god rays at several strengths with their cost |
| `invalid-light` | Stands on the floating island for a while and looks for black patches, first without the guard against broken values, so that a source is not hidden by it. By chance, so it takes 2 minutes |
| `shimmer` | Camera still: how much points jump from frame to frame, original against ours. Also what the Fog Start slider takes from glowing things |
| `tanks` | Light bent by windows, containments and fish tanks: builds a room deep down, at the water line and above it, puts a ball behind the glass in 8 views each, and compares its place in the picture with the law of refraction. `tanks:deep`, `tanks:line` and `tanks:dry` build one room only. The deep room also saves `4-part1` to `5`: only the traced ray, only the picture, how surely the picture has it, traced without help from the picture, no mirror. At the water line a wave can stand higher than the eye; then the sea is seen from below, which is not a missing surface. The log says how high it stands |
| `sun-shadows` | Flies along and checks in every picture that none of the game's own lamps or shadow maps are left; how a new thing's shadow comes in; pictures with hard and soft edges |
| `main-thread` | What the mod costs the thread the game runs on, still and in flight, step by step. Limit: 1.5 ms on average, 4 ms in the slowest 1 % |
| `through-glass` | Kelp from a Prawn suit, a glass corridor towards the observatory, a base under water seen from above the waves, and the scanner room floor, with every way to make the bent view and its cost |
| `window-shapes` | Glass corridor, observatory, glass dome, hatch and scanner room in one base: how every pane was understood, and each view with straight and with bent light |
| `terrain-shadows` | Shadows of rock on the ground, with the game's shadows and path traced; sunlight bent and not; light thrown back by the surface; other water densities. `terrain-shadows:surface,shallows` does only those |
| `terrain-depth` | Ground with real depth, low over flat and steep ground in five biomes: the game's, ours without depth (must look the same), depth 1 and 2, with the time per frame |
| `glass` | Windows, Seamoth and pool: old reflections against new, shimmer still and moving, cost |
| `lamps` | Goes round the map and lists every lamp with what glows around it, in `lamps.csv`. Pictures with every lamp and without the doubled ones. `lamps:koosh,exoroom` does only those |
| `sky` | Our sky next to the game's in 15 views, with cost, and whether the game's comes back when it should. `sky:noon,dusk` does only those; `sky:clouds` checks that a cloud does not count as night, `weather` shows a storm building up and `lightning` a flash |
| `compare` | One setting at two values in the same view: `compare:key,from,to,view,view-night` |
| `fade-in` | Do new things dissolve in over the time set with Fade-In Time |
| `clear-water` | Clearer water around the player at several sizes, the hardest edge too, below and above the surface, and the presets before and now. `clear-water:mirror`: sunbeams mirrored by the surface, ours and the game's. `clear-water:window`: the surface of the shallows from below, bent as in reality, less, and the game's |
| `gas` | Gas of Gasopods: our cloud and the game's by day, at night and from the inside, whether it ends when it stops hurting, cost with up to six. `silt:burst` does the same for sand thrown up by animals |
| `biome-crossing` | Swims across five biome borders; fails when colours turn back |
| `view-distance` | View distance slider and full map terrain: pictures, frame time, memory |
| `scenes` | Standard pictures in many biomes and a base room with a window, lights on and off, day and night |
| `scout` | Tries many viewpoints per biome, to choose the standard ones |
| `load-with-mod`, `load` | Loading and frame time |
| `live`, `trip`, `trip-without` | The live scene, standing still and swimming |
| `far` | View distance |
