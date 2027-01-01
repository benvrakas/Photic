using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Photic
{
    /// One thing the player can change: a slider, a whole number, a switch or a choice.
    public class Setting
    {
        public string Key, Tab, Part, Group, Name, Help, Unit = "";
        public float Min, Max = 1, Default;
        public float Curve = 1;            // above 1 the slider is finer at the low end
        public bool Whole, Switch; public string[] Choices;
        public bool Local;                 // depends on the player's own graphics card, so presets neither hold nor change it
        public bool IsSpeed => Part == Settings.Speed && !Local; // costs time and hardly changes the look: set by the quality levels, and left alone when the menu loads a look
        public bool Leading;               // always in the menu; the others are behind "More"
        public string Later; public System.Func<int> Waits; // when a change takes effect, if not at once ("needs restart"); 0 = at once after all, 1 = would have to wait, 2 = a change is waiting
        internal float Base;               // what the preset in use says
        public System.Func<string> Cannot;  // says why this has no effect on this PC, or null
        public Setting Needs;              // the switch that has to be on for this one to do anything
        public bool NeedsRays;             // does nothing in the Lighting Mode Voxel
        public System.Func<int, bool> Barred; // choices this PC can't have
        public System.Func<string> Rests;   // says why something else that is on takes its place at the moment, or null
        public bool Idle => Rests?.Invoke() != null || NeedsRays && Settings.ModeHere == 2 || Needs != null && (Needs._value <= 0.5f || Needs.Idle);
        public string WhyIdle => Rests?.Invoke() is string rests ? rests : NeedsRays && Settings.ModeHere == 2 ? NativeRays.Rays ? "Not in Lighting Mode Voxel." : "This graphics card has no ray tracing." : Needs._value > 0.5f ? Needs.WhyIdle : $"Needs {Needs.Name}, which is off.";
        private float _value;
        internal float WhenOff;            // what the effects get while the whole mod is switched off
        private float Used => Settings.Off ? WhenOff : _value;
        public float Means = 1;            // what 1 on the slider stands for, so that the tuned strength is shown as 1; effects get the product
        /// The player's choice, which the menu shows and files keep. Effects read the setting itself (On, Int, or as a number), so that they follow Settings.Off.
        public float Value
        {
            get => _value;
            set
            {
                if (float.IsNaN(value)) return;
                value = Mathf.Clamp(value, Min, Max); if (Whole || Switch || Choices != null) value = Mathf.Round(value);
                if (value == _value) return;
                bool clean = (Local || IsSpeed) && !Settings.Changed; _value = value; Settings.Version++; if (clean) Settings.StillAsLoaded(); // speed and what depends on this PC do not make a preset "modified"
            }
        }
        internal void Start(float v) { Default = Base = _value = v; }
        public bool On => Used > 0.5f;
        public int Int => Mathf.RoundToInt(Used);
        public int Here => this == Settings.Mode ? Settings.Runs(Mathf.RoundToInt(_value)) : Mathf.RoundToInt(_value); // the choice that is really in use on this PC
        public float Slide { get => Mathf.Pow(Mathf.InverseLerp(Min, Max, _value), 1 / Curve); set => Value = Mathf.Lerp(Min, Max, Mathf.Pow(Mathf.Clamp01(value), Curve)); }
        public static implicit operator float(Setting s) => s.Used * s.Means;
        private static readonly string[] Hues = { "Red", "Orange", "Yellow", "Lime", "Green", "Mint", "Cyan", "Azure", "Blue", "Violet", "Magenta", "Pink" };
        /// For sliders that go round the color wheel: the name of the color.
        public string Color => Key.EndsWith(".hue") ? Hues[Mathf.RoundToInt(_value / 30) % 12] : null;
        public float AutoBelow; public System.Func<string> Now; // below this value the mod chooses by itself; and what comes out of it, shown next to the name
        public string Text => AutoBelow > 0 && _value < AutoBelow ? "Auto" : Switch ? (_value > 0.5f ? "On" : "Off") : Choices != null ? Choices[Here] : Written(Shown) + Unit;

        // ---- What the player sees and types: the value in its unit. Files, presets and effects keep the value itself. ----
        public float Per = 1;              // how many of the unit a value of 1 is
        public System.Func<float, float> Out, In; // for a unit that a factor can't give: from the value to the number shown, and back
        public float Least;                // the number shown only changes in steps of this size
        public float Shown => Show(_value);
        /// How the menu would write another value.
        public string TextOf(float v) { float was = _value; _value = v; string text = Text; _value = was; return text; }
        private float Show(float v) => Out != null ? Out(v) : v * Per;
        private float Back(float n) => In != null ? In(n) : n / Per;
        private string Written(float n)
        {
            float size = Mathf.Abs(n); bool plain = Unit == "" || Unit == "x"; // a strength always has two places, a quantity only those it needs
            return n.ToString(Whole ? "0" : size < 0.0995f && size > 0 ? plain ? "0.000" : "0.###" : plain ? "0.00" : size < 9.995f ? "0.##" : size < 99.95f ? "0.#" : "0", CultureInfo.InvariantCulture);
        }
        private static readonly Regex Number = new Regex(@"^[+-]?(\d+([.,]\d*)?|[.,]\d+)");
        /// The number at the start of what was typed, with or without a unit behind it and with a point or a comma.
        public static bool Read(string text, out float number)
        {
            var m = Number.Match(text.Trim()); number = 0; return m.Success && float.TryParse(m.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }
        /// Takes over what the player typed; a number outside the range becomes the nearest end. False when there is no number in it: then nothing changes.
        public bool Type(string text)
        {
            text = text.Trim(); if (AutoBelow > 0 && text.StartsWith("auto", StringComparison.OrdinalIgnoreCase)) { Value = Min; return true; }
            if (!Read(text, out float n)) return false; float usual = Settings.Normal(this);
            Value = Out != null && text.EndsWith("x", StringComparison.OrdinalIgnoreCase) ? n : Written(n) == Written(Show(usual)) ? usual : Back(n); return true; // the usual value may have more places than one sees
        }
        private float At(float slide) => Show(Mathf.Lerp(Min, Max, Mathf.Pow(Mathf.Clamp01(slide), Curve)));
        // 1, 2 or 5 with zeros: the next such number up or down from a size.
        private float Round(float size, bool up)
        {
            float least = Mathf.Max(Whole ? 1 : (Max - Min) * Per >= 1 ? 0.01f : 0.001f, size), ten = Mathf.Pow(10, Mathf.Floor(Mathf.Log10(least) + 1e-4f)), n = least / ten;
            return ten * (up ? n <= 1.001f ? 1 : n <= 2.001f ? 2 : n <= 5.001f ? 5 : 10 : n >= 4.999f ? 5 : n >= 1.999f ? 2 : 1);
        }
        /// From the mouse: round numbers, about as close together as the slider can tell apart. Goes the same way as typing, so the number one sees always stands for the same value.
        public void Drag(float slide)
        {
            if (slide <= 0 || slide >= 1) { Slide = slide; return; }
            float n = At(slide), step = Round(Mathf.Abs(At(slide + 0.004f) - At(slide - 0.004f)) / 2, true); Type(Written(Mathf.Round(n / step) * step));
        }
        /// One step up (1) or down (-1), for the arrow keys and the controller.
        public void Step(int by)
        {
            float n = Shown, step = Round(Mathf.Abs(At(Slide + 0.01f) - At(Slide - 0.01f)), false);
            n = Least >= step ? n + by * Least : (by > 0 ? Mathf.Floor(n / step + 1.001f) : Mathf.Ceil(n / step - 1.001f)) * step; if (AutoBelow > 0 && n < AutoBelow) n = by > 0 ? AutoBelow : Min;
            Value = Back(n);
        }
    }

    /// Everything that can be tuned, with the values it is tuned to now as defaults. Read directly each frame, so a slider works at once.
    public static class Settings
    {
        public static readonly List<Setting> All = new List<Setting>();
        /// The Lighting Mode that runs on this PC. Without ray tracing Path Traced becomes Voxel; the player's choice and presets keep their value.
        public static int ModeHere => Runs(Mode.Int); internal static int Runs(int mode) => !NativeRays.Rays && mode == 1 ? 2 : mode;
        /// The whole mod off, to compare (F10): the game's own light and effects, no upscaling and no generated frames. The player's choices stay as they are, in the menu and in the files, and come back with it.
        /// Still at work: DirectX 12, smoother loading and an HDR screen, which can't change while playing, and the view distance, whose change would load all terrain again.
        public static bool Off
        {
            get => _off;
            set
            {
                if (value == _off) return; bool clean = !Changed; var game = Own[OriginalEffects];
                foreach (var s in All) s.WhenOff = s == View || s == FullMap ? s.Value : s == Mode || s == Upscaling || s == FrameGeneration || s == Rebuild ? 0 : s == DitherOn ? 2 : s.Local ? s.Value : game.TryGetValue(s.Key, out float v) ? v : s.Default;
                _off = value; Version++; if (clean) StillAsLoaded();
            }
        }
        private static bool _off;
        public static int Version; // goes up with every change
        private static string _tab, _group, _part; // _part: the part of a preset it belongs to, when that is not its page

        private static Setting Add(string key, string name, float value, float min, float max, string help, float curve = 1, bool whole = false, string unit = "")
        {
            var s = new Setting { Key = key, Tab = _tab, Part = _part ?? _tab, Group = _group, Name = name, Help = help, Min = min, Max = max, Curve = curve, Whole = whole, Unit = unit };
            s.Start(value); All.Add(s); return s;
        }
        // Strengths compared with how it is tuned now: 1 sits in the middle of the slider, 0 is off.
        private static Setting Times(string key, string name, string help, float max = 10) => Add(key, name, 1, 0, max, help, Mathf.Log(max, 2), unit: "x");
        /// A strength tuned to another number than 1: the slider shows that number as 1.
        private static Setting Tuned(string key, string name, float means, float min, float max, string help) { var s = Add(key, name, 1, min, max, help, Mathf.Log((1 - min) / (max - min), 0.5f), unit: "x"); s.Means = means; return s; }
        private static Setting Flip(string key, string name, bool on, string help) { var s = Add(key, name, on ? 1 : 0, 0, 1, help); s.Switch = true; return s; }
        public const int EyesPupil = 2; // of EyesOn
        private static Setting Pick(string key, string name, int at, string help, params string[] choices) { var s = Add(key, name, at, 0, choices.Length - 1, help); s.Choices = choices; return s; }

        // ---- Light sources ----
        public static readonly Setting Mode, Sun, Night, OpenWater, Least, LampsAll, LampsVehicle, LampsHand, LampsOther, LampsFill, GlowInner, Glow, BaseInside, BaseOutside, GlowVehicle, GlowInside, GlowPlant, GlowPainted, GlowCreature, GlowHologram, GlowOther, EyesOn, Eyes, EyesColor, EyesSpread, ScalesOn, Scales, ScalesColor, ScalesFar;
        // ---- Light behaviour ----
        public static readonly Setting Bounced, Direct, Leaves, Skin, SkinDeep, Reflections, WaterLoss, SunDepth, WaterClear;
        // ---- Water ----
        public static readonly Setting SplashOn, PoolsOn, PoolRipples, PoolNet, WetOn, WetStrength, WetTime, WetSway, MaskSway, WetGround, CausticsOn, RaysOn, LowRays, DustOn, FloatOn, FloatBack, GlowOn, GlassOn, BendOn, BaseOut, BaseIn, CraftOut, CraftIn, TankBend, BendRate, BendFar, BendPlants, BendNet, CausticsRange, CausticsDepth, CausticsDeep, BendBase, BendBaseIn, BendCraft, BendCraftIn, BendTankOut, BendTankIn, BendAbove, BendSea, CurveOn, MirrorSea, MirrorBaseOut, MirrorBaseIn, MirrorCraftOut, MirrorCraftIn, MirrorTankOut, MirrorTankIn, MirrorPodOut, MirrorPodIn, MirrorWreckOut, MirrorWreckIn, MirrorAlien, MirrorThing, MirrorFilm, Worn, WornWave, WornRough, WornSmudge, WornScratch, WornMarks, WornDust, SunBends, Thrown, RayShine, Sparkle, Matte, FogFine, Pooled, ReliefOn, VaryOn, ReliefDepth, ReliefDark, ReliefFine, FogOn, Density, OtherWater, WarmWater, ClearSize, ClearInside, ClearEdge, Scatter, OwnGlow, FogSun, FogLight, FogLamps, FogBare, LavaAir, FogGlow, SunShadows, RoomsOn, RoomHaze, RoomMurk, SunSoft, SeeThrough, Dust, DustLight, DustDark, Kick, KickTime, Silt, SiltThick, SiltGround, SiltWisps, SiltBillows, SiltFine, SiltSwirl, SiltRise, SiltJets, SiltCreatures, SiltSight, EffectsOn, EffectsBright, FlatOn, FlatWater, FlatSmoke, FlatBits, MaskOn, FlatMask, MaskTime, MaskRain, Plumes, GasOn, GasGlow, Bubbles, BubbleLight, SeaOn, WaveHeight, Float, RefractOn, WindowOn, CrestsOn, FoamOn, Whitecaps, SeaFoam, FoamThick, FoamOld, FoamBubbles, FoamShade, ShoreFoam, Streaks, HullFoam, Trail, Wake, LensEdge, Spray, Rain, SeaGlitter, Caustics, GodRays;
        // ---- Sky ----
        public static readonly Setting SkyOn, Lightning, BoltBright, RainClouds, Storms, StormPower, SkyBright, SkyAir, SkyHaze, SunsetColor, SunSize, CloudCover, CloudChange, CloudDense, CloudBase, CloudHeight, CloudSize, CloudSpeed, CloudBright, CloudThin, CloudShadows, Stars, Galaxy, PlanetPath, PlanetDays, PlanetSize, PlanetBright, MoonSize, AirOn, AirAmount, AirHeight, AirBeams, AirMist, AirMistHeight, RainVeil, AirOften, AirVary, AirChange, AirLamps, BankOn, BankMist;
        // ---- Picture ----
        public static readonly Setting Hdr, HdrShine, HdrPeak, HdrPaper, HdrDark, HdrHud, Brightness, ToneMapping, Highlights, CurveToe, CurveStart, CurveWhite, CurveColor, Shadows, Warmth, Tint, Vibrance, DarkHue, DarkTint, LightHue, LightTint, Grain, Sharpen, Adapt, Contrast, Gamma, Black, Saturation, Red, Green, Blue, Edges, Bloom, LensDirt, DitherOn, FlareAbove, FlareStrength, FlareLength, FlareColor, FlareFrom, FlareBelow, FlareStrengthBelow, FlareLengthBelow, FlareColorBelow, FlareFromBelow, DirtAbove, DirtBelow, DirtPicture;
        // ---- Quality ----
        public static readonly Setting Bounces, Rays, Brightest, MemoryLight, MemoryDirect, FarHaze, FarHazeFrom, Detail, Regions, DeepColor, MemoryShine, MemoryCache, Smoothing, MemoryFog, MemoryGrid, QuickLight, RayDistance, BounceDistance, View, FadeIn, FullMap, FarThings, Upscaling, TargetRate, UpscalingMethod, Rebuild, RebuildNetwork, RaySize, WaterRate, DirectX12, FrameGeneration;

        static Settings()
        {
            _tab = "Lighting"; _group = "Lighting Mode";
            Mode = Pick("light.mode", "Lighting Mode", 1, "Path Traced: every bounce of the light is followed. Voxel: bounced light comes from coarse blocks around you, and the game's own lamps, shadows and reflections stay. Traces no rays, so it is the fast choice, and works on graphics cards without ray tracing. Original: the game's own lighting.", "Original", "Path Traced", "Voxel");
            Mode.Barred = i => !NativeRays.Rays && i == 1; Mode.Cannot = () => NativeRays.Rays ? null : "This graphics card has no ray tracing, so Path Traced can't run here.";
            _group = "Environment";
            Sun = Times("sun", "Sunlight Intensity", "Brightness of the sun, on surfaces and in the water.");
            Night = Times("night", "Night Light Intensity", "Brightness of moonlight and the water at night. Lower for darker nights.");
            OpenWater = Times("openwater", "Ambient Light", "Soft light from the surrounding water. Lower for a darker, moodier look.");
            Least = Times("least", "Minimum Ambient Light", "A faint hint of the walls where no light gets at all, such as in closed caves. Bases and lit places stay as they are. 0: pitch black.");
            _group = "Lights";
            LampsAll = Times("lamps", "Overall Light Intensity", "Brightness of every lamp. The sliders below are applied on top. Full effect only with traced shadows.");
            LampsVehicle = Times("lamps.vehicle", "Vehicle Headlights", "Seamoth, Prawn Suit and Cyclops. Full effect only with traced shadows.");
            LampsHand = Times("lamps.hand", "Handheld Lights", "Flashlight and Seaglide. Full effect only with traced shadows.");
            LampsOther = Times("lamps.other", "Other Lights", "Flares, wrecks, alien structures and creatures. Full effect only with traced shadows.");
            LampsFill = Add("lamps.fill", "Hidden Lamps of Plants", 1, 0, 1, "The game hides lamps in and around glowing plants and in caves. 100%: they give what the glow beside them does not, in brightness and colour. 0%: they are off wherever something glows nearby.");
            _group = "Light from Glowing Things";
            GlowOn = Flip("glow.on", "Light from Glowing Things", true, "Glowing textures light up what is around them. Off: they only glow themselves, as in the original game, and its hidden lamps next to them come back.");
            Glow = Times("glow.all", "Overall Glow Strength", "How strongly glowing objects light up their surroundings. The sliders below are applied on top.");
            BaseInside = Times("base.inside", "Base Lights Inside", "The lamps in the rooms of your bases and the light they give: light strips, panels and light sticks. 0: they are dark.");
            BaseOutside = Times("base.outside", "Base Lights Outside", "The lamps on the outside of your bases and the light they give: lamps on the hull, floodlights and spotlights. 0: they are dark.");
            GlowVehicle = Times("glow.vehicle", "Vehicles", "Cockpit screens and other glowing parts of vehicles.");
            GlowInside = Times("glow.inside", "Vehicle Interiors", "Screens and lights inside the Seamoth, the Prawn Suit and the Cyclops, on top of Vehicles. Lower keeps cabins darker at night.");
            GlowPlant = Times("glow.plant", "Plants and Coral", "Creepvine seeds, gel sacks and glowing coral.");
            GlowPainted = Add("glow.painted", "Painted Glow", 0, 0, 1, "Light from things that only look as if they glow. In the original game they make no halo and light up nothing, such as the undersides of shelf mushrooms. 0: as little as looks right, chosen for each thing. 1: as strong as the game's own values, and mushroom forests turn orange.", 2);
            GlowCreature = Times("glow.creature", "Creatures", "Glowing fish and other creatures.");
            GlowHologram = Times("glow.hologram", "Holograms", "The glowing maps of the scanner room and the Seaglide, and the Cyclops' picture of itself.");
            GlowInner = Add("glow.inner", "See-Through Giants", 1, 0, 3, "How far the glow of very large creatures spares their own body, so that you can see into a Ghost Leviathan. 0: its skin lights its insides like everything else.");
            GlowOther = Times("glow.other", "Other", "Lava, alien structures, wrecks, items, and screens and machines in bases.");
            _group = "Global Illumination";
            Bounced = Times("bounced", "Indirect Lighting", "Strength of bounced light and light from glowing objects. Lower for deeper shadows.", 5);
            Direct = Times("direct", "Direct Lighting", "Strength of light straight from lamps and the sun. Only with traced shadows.", 5);
            SunSoft = Add("sun.soft", "Sun Shadow Softness", 1, 0, 4, "How soft the edges of sun shadows are. They get softer with distance from what casts them, and in rough seas. 0: hard edges. Only with traced shadows.");
            Leaves = Add("leaves", "Foliage Translucency", 0, 0, 3, "How much light shines through leaves and other thin plants, most visible against the sun. Path Traced only.");
            Skin = Add("skin", "Skin Translucency", 0, 0, 3, "How much light shines through fins and thin parts of creatures, and softly through the edges of thicker ones. Path Traced only.");
            SkinDeep = Add("skin.depth", "Skin Depth", 5, 0.5f, 30, "How deep light gets into skin and soft plants. Higher: thicker parts glow too.", 2, unit: " cm"); SkinDeep.Means = 0.01f; // effects count in metres
            _group = "Reflections";
            Reflections = Times("reflect", "Reflection Intensity", "Strength of ray traced reflections and highlights.", 5);
            RayShine = Add("reflect.rayshine", "Light from Metal", 1, 0, 2, "How much light shiny surfaces pass on to their surroundings, and how bright they look in mirrors and through glass. Metal throws back most of its light this way. 0: only their dull colour counts there.", 2);
            Sparkle = Add("reflect.sparkle", "Sparkle Filter", 1, 0, 4, "Shiny things with fine bumps, like metal gratings, glitter in single points. This turns that into a soft shine. 0: off.", 2);
            Matte = Add("reflect.matte", "Reflection Dullness Limit", 0.06f, 0.02f, 0.5f, "Surfaces duller than this get no reflection rays of their own. Higher: faster, but more things look dull.", 2);

            _tab = "Water"; _group = "Color of the Water";
            OtherWater = Add("fog.other", "Water of Other Regions", 1, 0, 1, "How much of the water of other regions can be seen from here. 100%: all of it, as in reality, such as open blue water next to a green kelp forest. 0%: all the water in view looks like the water around you, as in the original game, and changes as you swim.");
            WarmWater = Add("fog.warm", "Sunset Colors in Water", 1, 0, 1, "How far a low sun colors the water. Lower: the water keeps its own blue and teal at sunset.");
            DeepColor = Add("fog.deep", "Depth Color", 1, 0, 2, "How strongly the water overhead colors the sunlight in it, whatever the turbidity. 1: as in the original game, with deep blues and greens. 0: thin water stays pale and gray. Higher: stronger and darker.", unit: "x");
            OwnGlow = Times("fog.own", "Water Glow", "Brightness of the glow that some biomes have in the water itself.", 10);
            _group = "Volumetric Lighting";
            FogSun = Times("fog.sun", "Sunlight in Water", "How strongly the sun lights up cloudy water.");
            FogLight = Times("fog.even", "Ambient Light in Water", "How strongly the soft light from all around lights up cloudy water. Lower for darker water.");
            FogLamps = Times("fog.lamps", "Headlight and Lamp Beams", "How strongly headlights, flashlights and other lamps light up the water around their beams. Sunbeams are God Rays.");
            FogBare = Times("fog.bare", "Beams Without a Lamp", "The game also hangs lights in the open water where no lamp is, such as over the Sea Emperor. This is how strong their beams are; what they light stays as bright. 0: no such beams.", 5);
            FogGlow = Times("fog.glow", "Water Lit by Glow", "How strongly glowing objects light up the water around them.");
            LavaAir = Add("fog.lava", "Glow Above Lava", 0.05f, 0, 1, "How much the water and the smoke in the lava zones glow from the lava below. Low: a hot shimmer above the lava, and darkness around it. 100%: the light fills the whole cave.", 2.322f);
            SunShadows = Flip("fog.shadows", "Volumetric Shadows", true, "Terrain, bases and vehicles cast shadows in the water itself, not only on the ground.");
            SeeThrough = Flip("fog.seethrough", "Turbidity on Glass and Bubbles", true, "Cloudy water also dims glass, bubbles and the sea surface behind it.");
            _group = "Sea Surface";
            SeaOn = Flip("sea", "Realistic Ocean", true, "Waves simulated from a real ocean spectrum that never visibly repeat, with foam and ray traced reflections. Off: the game's own sea.");
            WaveHeight = Times("sea.height", "Wave Height", "Height of the waves on a calm day. Wind makes them up to 1.3 times as high, a storm 2.4 times.", 4);
            FloatOn = Flip("sea.float.on", "Floating on Waves", true, "Boats, the lifepod, loose items and swimmers move with the waves. Off: they stay level, as in the original game.");
            Float = Add("sea.float", "Wave Motion", 1, 0, 1, "How much they move.");
            FloatBack = Flip("sea.float.back", "Stay Up Swimming Backwards", false, "Swimming backwards while looking up keeps you at the surface. Off: you dive, as in the original game.");
            PoolsOn = Flip("pools", "Calm Enclosed Water", true, "Moonpools, flooded rooms and the sea inside caves lie calm, with small ripples instead of waves, white caps and surf, and clear water that bends the view. Off: the original surface in pools, and the waves of the sea go on in caves.");
            PoolNet = Times("pools.caustics", "Caustics of Enclosed Water", "Light that the ripples gather on the ground below, and faintly on walls and ceilings above. Only where there is light.", 4);
            PoolRipples = Times("pools.ripples", "Ripples of Enclosed Water", "How strong the small ripples of calm, enclosed water are.", 4);
            RefractOn = Flip("sea.refract", "Realistic Refraction", true, "Seen from above, everything under water is bent and looks shallower, as in real water. Off: the picture is only shifted by the waves, as in the original game.");
            WindowOn = Flip("sea.window", "Precise View from Below", true, "Traces both what the surface mirrors and what is seen through it. Off: only the stronger of the two.");
            CrestsOn = Flip("sea.crests", "Waves Reflect Waves", true, "Tall waves mirror each other. Off: they only mirror the sky and what stands around.");
            FoamOn = Flip("sea.foam.on", "Realistic Foam", true, "Foam made of bubbles that never repeats and wears away to lace. Off: the pattern of the original game's foam.");
            Whitecaps = Times("sea.caps", "Whitecaps", "How easily tall waves break and turn white. The taller the waves, the more of them do.", 4);
            SeaFoam = Times("sea.foam", "Foam", "Strength of all foam on the water.", 5);
            FoamThick = Times("sea.foam.thick", "Foam Thickness", "How thick and lumpy fresh foam looks, with a lit and a dark side. 0: flat.", 3);
            FoamOld = Times("sea.foam.old", "Old Foam", "How much of the water old, worn foam may cover. Low: a dark sea with bright crests, high: a sea covered with lace.", 2);
            FoamBubbles = Times("sea.bubbles", "Bubbles Below the Foam", "Pale water full of fine bubbles below breaking waves and behind hulls.", 4);
            FoamShade = Times("sea.foam.shade", "Foam Shade", "How much sunlight foam and wakes keep from the ground and the sunbeams below them. 0: none.", 1.4f);
            Streaks = Times("sea.streaks", "Foam Streaks", "Old foam that drifts with the wind and gathers in long lines.", 5);
            ShoreFoam = Times("sea.shore", "Shore Foam", "Foam and spray where waves wash against rocks, beaches, bases and wrecks.", 4);
            HullFoam = Times("sea.hull", "Hull Foam", "White water at the bow, along the hull and behind the screws of everything that moves through the surface.", 2);
            Trail = Times("sea.trail", "Ship Trails", "How long the white trail behind a Cyclops stays on the water. 0 for none.", 4);
            Wake = Times("sea.wake", "Wakes and Rings", "Height of the waves made by vehicles, swimmers, creatures and falling things.", 1.5f);
            Spray = Times("sea.spray", "Sea Spray", "Drops torn off breaking waves and thrown up by fast hulls.", 3);
            LensEdge = Times("sea.edge", "Waterline Thickness", "Thickness of the water's edge on the screen when your eyes are half above water.", 4);
            SeaGlitter = Times("sea.glitter", "Sun Glitter", "Brightness of the sun's reflection on the sea.", 5);
            Thrown = Flip("sea.total", "Surface Throws Light Back", true, "Total reflection: light that reaches the surface from below at a flat angle can't get out and lights what is under water once more. What you see in the surface always works this way; this is about the light itself. Off: it escapes.");
            _group = "Sunlight in the Water";
            CausticsOn = Flip("sea.caustics.on", "Realistic Caustics", true, "The moving net of sunlight on everything below, cast by the real waves above. Off: the game's own pattern. Only with traced shadows.");
            Caustics = Times("sea.caustics", "Caustics Intensity", "Strength of the realistic caustics.", 6);
            CausticsRange = Tuned("sea.caustics.range", "Caustics Range", 2, 0.5f, 2, "How far away the net of light and the beams still show. Higher: the net gets coarser in the distance, near you it stays the same.");
            CausticsDepth = Times("sea.caustics.depth", "Caustics Depth", "The depth at which a third of the caustics is left. Down to 20 m they keep their full strength.", 4);
            CausticsDeep = Times("sea.caustics.deep", "Deep Caustics", "Soft, slow patches of sunlight that the long waves throw on deep ground, where the fine net has faded, so that it doesn't look still. 0: none, as deep water would really be.", 4);
            SunBends = Flip("sea.sunbend", "Sunlight Bends in Water", true, "Beams, shadows and caustics get steeper where sunlight enters the sea, as in real water, and line up with the sun you see through the surface. How much follows from the densities on the Glass page. Off: they keep the angle they have in the air.");
            RaysOn = Flip("sea.rays.on", "God Rays", true, "Beams of sunlight in the water, shaped by the waves above and cut off by whatever is in their way. Off: the game's own sun shafts. For no beams at all, leave this on and set the intensity to 0.");
            GodRays = Add("sea.rays", "God Rays Intensity", 2, 0, 12, "Strength of the beams. 1: near the original. 0: none at all, also not the game's.", Mathf.Log(6, 2), unit: "x"); // 2: chosen by the user; becomes 1.0x when everything is tuned
            LowRays = Times("sea.rays.low", "God Rays at Low Sun", "How strong the beams are in the morning and evening, against those at noon. 1: calm, near the original. 2: the full strength of a low sun.", 3);

            _tab = "Effects"; _group = "Creatures";
            EyesOn = Pick("eyes", "Eyeshine", 1, "The eyes of hunters shine back when your lamp hits them in the dark, like a cat's. Whole Eye: as with pupils wide open. Pupil: only the pupil as it is painted. Off: as in the original game.", "Off", "Whole Eye", "Pupil"); // 1 was "on" in older presets
            Eyes = Times("eyes.strength", "Eyeshine Strength", "How brightly eyes shine back. They light up nothing around them.", 5);
            EyesColor = Add("eyes.color", "Eyeshine Color", 1, 0, 1.5f, "Every kind of creature has its own color. 0: white.");
            EyesSpread = Add("eyes.spread", "Eyeshine Angle", 7, 2, 20, "How far beside the lamp you still see it. Real eyes send the light back almost only to where it came from.", unit: "°");
            ScalesOn = Flip("scales", "Glittering Scales", true, "Single scales catch the light as a creature moves. For some fish and a few large creatures. Off: as in the original game.");
            Scales = Times("scales.strength", "Glitter Strength", "How bright the glints on scales are.", 5);
            ScalesColor = Add("scales.color", "Color Shimmer", 1, 0, 2, "How much the glints shimmer in the colors of the rainbow. 0: they have the color of the light.");
            ScalesFar = Add("scales.far", "Glitter Distance", 1, 0.3f, 3, "How far away single scales still sparkle. Higher values may look like noise.", 1.5f, unit: "x");
            _group = "Marine Snow";
            DustOn = Flip("dust.on", "Realistic Marine Snow", true, "Fine bits of dead plants and animals that drift in the water, lit by every light around them. Off: the game's own particles.");
            Dust = Times("dust", "Marine Snow Density", "How many of these bits drift in the water.", 5);
            DustLight = Times("dust.light", "Marine Snow Brightness", "How brightly the drifting bits catch the light.", 10);
            DustDark = Add("dust.dark", "Marine Snow in the Dark", 0, 0, 1, "How bright the drifting bits stay where little light arrives. 0: marine snow fades with the light, so dark water is black. 1: it always sparkles.");
            _group = "Silt";
            Kick = Times("kick", "Stirred-Up Silt", "Fine ground from the seabed that hangs in the water in clouds, raised by vehicles, large creatures and by swimming fast close to the bottom. 0: none.", 5);
            KickTime = Add("kick.time", "Silt Settling Time", 25, 5, 180, "The time in which half of the stirred-up silt settles in open water. In caves it takes about six times as long.", 2.5f, unit: " s"); KickTime.Per = 1.6f * 0.6931f; // Silt.cs: a share of 1/e is left after 1.6 times the value
            Silt = Flip("silt", "Swirling Silt", true, "Silt moves with the water: it swirls in your wake, is dragged along and fills a cave when you stir it up. Off: simple clouds that stay where they were raised.");
            SiltThick = Tuned("silt.thick", "Silt Thickness", 1.2f, 0.1f, 4, "How much light the same silt swallows. Higher: you get lost sooner. How it rises, spreads and settles stays the same.");
            SiltSight = Add("silt.sight", "Sight in the Thickest Silt", 4.2f, 0.5f, 20, "How far you can still see when everything is stirred up. Low: you are as good as blind. High: silt never gets in the way much.", 2.4f, unit: " m");
            SiltGround = Add("silt.ground", "Ground Color in Silt", 1, 0, 1, "How much silt takes on the color of the ground it came from. 0%: always sandy brown.");
            SiltWisps = Times("silt.wisps", "Silt Wisps", "How uneven silt looks: thinner and denser wisps, and slow, large banks that show in a lamp's beam. 0: an even cloud.", 2);
            SiltBillows = Tuned("silt.billows", "Silt Billows", 1.35f, 0, 2, "How sharp and lumpy silt looks in the first seconds, while it still shoots up. The side towards the sun is bright, the other one in shade. 0: soft from the start, and evenly lit.");
            SiltFine = Times("silt.fine", "Fine Silt Detail", "Fine grain in silt close to your eyes. 0: smooth.", 2);
            SiltSwirl = Times("silt.swirl", "Silt Swirl", "How much the water whirls and spreads the silt. 0: it only follows whatever swims by.", 3);
            SiltRise = Times("silt.rise", "Silt Spread", "How far silt climbs and spreads by itself through a cave, in slow, large eddies. 0: it stays near where it was stirred up. High: it soon fills tall caves up to the roof.", 3);
            SiltJets = Times("silt.jets", "Prawn Suit Jets on Silt", "How hard the Prawn Suit's jets blast the ground below and throw up silt. 0: they leave it alone.", 3);
            SiltCreatures = Times("silt.creatures", "Creatures Stir Silt", "How much silt animals raise close to the ground. Large ones and those that dart, thrash or dig raise more than those that glide; small fish and schools raise none. 0: no animal does.", 3);
            _group = "Smoke, Bubbles and Splashes";
            EffectsOn = Flip("effects.light", "Lit Splashes and Trails", true, "Splashes, foam, spray and the trails of swimmers and creatures take the light around them. Off: the game's fixed brightness.");
            EffectsBright = Times("effects.bright", "Splash and Trail Brightness", "Brightness of splashes, foam, spray and trails.", 4);
            FlatOn = Flip("flat", "New Flat Effects", true, "Leaks, blood, smoke, fire and sparks are drawn anew where that looks better. Off: the game's own small pictures."); FlatOn.Cannot = () => ExtraFiles.EffectsNote;
            FlatWater = Times("flat.water", "Splash Strength", "How much water flies about in splashes, spray and drips.", 2);
            FlatSmoke = Times("flat.smoke", "Smoke, Fire and Blood Strength", "How dense the newly drawn smoke, fire and blood are.", 2);
            FlatBits = Times("flat.bits", "Spark and Debris Strength", "How clearly the newly drawn sparks, ashes, sand and shards show.", 2);
            SplashOn = Flip("splash.fall", "Splash of Falling Vehicles", true, "A Seamoth or Prawn Suit that falls back into the sea throws up water, more the harder it hits. Off: only the sound, as in the original game.");
            MaskOn = Flip("flat.mask.on", "Water on the Mask", true, "Drops run off your mask after you come up, and air streams past it when you go under. Off: the game's own short blur.");
            FlatMask = Times("flat.mask", "Mask Water Strength", "How much water is on your mask.", 2);
            MaskTime = Add("flat.mask.clear", "Drops Fade After", 5, 0.5f, 20, "How long drops stay on your mask after you come up or after rain. 5 seconds: by the same rule as on the windows of vehicles, which are larger and take longer.", unit: " s"); // "flat.mask.time" until the drops of mask and windows got one physics: that stood at 2 s in every file
            MaskRain = Times("flat.mask.rain", "Rain on the Mask", "How many drops land on your mask while you stand in the rain. 0: none.", 3);
            Plumes = Flip("plumes", "Volumetric Smoke", true, "Smoke, blood, ink and gas in the water get a real body that catches light and hides what is behind. Off: only the game's flat pictures.");
            GasOn = Flip("gas", "Glowing Gas", true, "The yellow gas of Gasopods, thrown gas pods and gas torpedoes is a real cloud that glows. It hurts where and as long as in the original game. Off: the game's flat pictures.");
            GasGlow = Times("gas.glow", "Gas Glow", "How strongly that gas glows and lights up what is around it. 0: it only catches the light of others.", 5);
            Bubbles = Flip("bubbles", "Enhanced Bubbles", true, "Bubbles with refraction and reflections. Off: the game's own bubbles.");
            BubbleLight = Times("bubbles.light", "Bubble Brightness", "Brightness of highlights on bubbles.", 10);
            _group = "Wet Surfaces";
            // TRIAL(T-89): on by default, by choice of 2026-12-31
            WetOn = Flip("wet", "Wet Surfaces", true, "Waves leave a wet, shiny band on bases, rocks and beaches, vehicles come up dripping and dry slowly, and rain wets what lies under the open sky: walls, glass, rock and sand, with puddles in hollows. Off: everything looks dry, as in the original game.");
            WetStrength = Times("wet.strength", "Wetness", "How dark and shiny wet surfaces get.", 2);
            WetTime = Times("wet.time", "Drying Time", "How long things stay wet. 1.00x: the hulls of vehicles are dry about 30 seconds after they came up, windows sooner, the larger the later: a Seamoth's after about 13 seconds.", 5);
            WetSway = Times("wet.sway", "Drops Follow Movement", "How strongly turning and speed push the drops on the window of the vehicle you steer. 0: they stay where they are.", 3);
            MaskSway = Times("flat.mask.sway", "Mask Drops Follow Movement", "How strongly turning your head, and the vehicle you steer, push the drops on your mask. 0: they only run down.", 3);
            WetGround = Flip("wet.ground", "Shiny Wet Ground", true, "Wet rock, sand and plants mirror the sky, with puddles and running water. Off: they only get darker, which is faster while it rains on land.");
            _group = "Ground";
            ReliefOn = Flip("relief", "Terrain Depth", true, "Cracks, stones and bumps in the ground near you become real shape instead of paint. Off: the game's flat ground.");
            VaryOn = Flip("ground.vary", "Break Up Repeating Ground", true, "Rock faces, cliffs and sand no longer show the same patch over and over: pieces of the game's own textures are shifted at random and blended together. Off: as in the game.");
            ReliefDepth = Add("relief.depth", "Depth Amount", 1, 0, 2, "How deep the deepest cracks go and how far stones stand out. 16 cm: as the ground textures say.");
            ReliefDark = Tuned("relief.dark", "Crack Darkness", 0.6f, 0, 4, "How little light gets into cracks and between stones. 0: as bright as the ground around them.");
            ReliefFine = Add("relief.fine", "Triangle Size", 8, 3, 24, "How wide the smallest triangles of the ground are, in pixels. Smaller: finer shapes, but slower.", 2, true, " px");

            _tab = "Glass"; _group = "Reflections";
            GlassOn = Flip("reflect.glass", "Ray Traced Glass", true, "Windows and pool water with real reflections. Off: the game's own glass.");
            Setting Mirror(string key, string name, string help) => Times(key, name, help + " 0: no reflections there, and no rays for them.", 3);
            MirrorBaseOut = Mirror("glass.mirror.base.out", "Mirror, Looking Out of Bases", "How strongly base windows, glass corridors and domes mirror the room while you are inside.");
            MirrorBaseIn = Mirror("glass.mirror.base.in", "Mirror, Looking Into Bases", "The same, seen from the water.");
            MirrorCraftOut = Mirror("glass.mirror.craft.out", "Mirror, Looking Out of Vehicles", "How strongly the windows of the Seamoth, the Prawn Suit and the Cyclops mirror the cabin while you are inside.");
            MirrorCraftIn = Mirror("glass.mirror.craft.in", "Mirror, Looking Into Vehicles", "The same, seen from the water.");
            MirrorTankOut = Mirror("glass.mirror.tank.out", "Mirror, Looking Out of Tanks", "The glass of an alien containment while you swim in it.");
            MirrorTankIn = Mirror("glass.mirror.tank.in", "Mirror, Looking Into Tanks", "Alien containments and aquariums, seen from the room or from the water.");
            MirrorPodOut = Mirror("glass.mirror.pod.out", "Mirror, Looking Out of Lifepods", "How strongly the windows of lifepod and rocket mirror the cabin while you are inside.");
            MirrorPodIn = Mirror("glass.mirror.pod.in", "Mirror, Looking Into Lifepods", "The same, seen from outside.");
            MirrorWreckOut = Mirror("glass.mirror.wreck.out", "Mirror, Looking Out of Wrecks", "Windows of wrecks, the Aurora and abandoned bases, seen from inside.");
            MirrorWreckIn = Mirror("glass.mirror.wreck.in", "Mirror, Looking Into Wrecks", "The same, seen from outside.");
            MirrorAlien = Mirror("glass.mirror.alien", "Mirror, Alien Glass", "Display cases, tubes and containers in alien buildings.");
            MirrorThing = Mirror("glass.mirror.thing", "Mirror, Machines and Lockers", "Glass of reactors, fabricators, lockers and laboratory glass, and other see-through things.");
            MirrorSea = Times("glass.mirror.sea", "Mirror, Sea from Below", "How clearly the sea's surface mirrors what lies below it when you look up from the water, around the round window to the sky. Lower: the plain color of the water in its place.", 3);
            MirrorFilm = Mirror("glass.mirror.film", "Mirror, Cutscenes", "All glass during the fall in the lifepod and the flight of the rocket, in place of the sliders above."); MirrorFilm.Means = 0.004f; // TRIAL(T-158): a bright cabin before black space covered the stars
            _group = "Surface";
            Worn = Times("glass.worn", "Used Glass", "How far glass is from perfect: slightly wavy, a little rough, with smudges, scratches, water marks and dust. Shows most in reflections and at flat angles, hardly at all looking straight through. The sliders below are applied on top. 0: perfectly smooth and clean.", 4);
            WornWave = Times("glass.wave", "Waviness", "Straight lines in reflections come out slightly bent, as in every large pane.", 5);
            WornRough = Times("glass.rough", "Roughness", "Reflections get softer, the more the farther away the reflected thing is from the glass.", 5);
            WornSmudge = Times("glass.smudge", "Smudges", "Greasy film and the arcs that wiping leaves. They make reflections milky in places.", 5);
            WornScratch = Times("glass.scratch", "Scratches", "Fine scratches that catch the light.", 5);
            WornMarks = Times("glass.marks", "Water Marks", "Rims of dried drops, and runs.", 5);
            WornDust = Times("glass.dust", "Dust", "Specks on the glass.", 5);
            _group = "Refraction";
            BendOn = Flip("reflect.bend", "Refraction in Glass", true, "Glass between air and water bends the view like real glass. Off: everything is seen straight, the cheapest.");
            BendBase = Add("glass.bend.base", "Bend, Looking Out of Bases", 0.25f, 0, 1, "How strongly base windows, glass corridors, domes and observatories bend the view while you are inside. 100%: as in reality, where things look a third larger and shift when you turn. Lower: calmer. 0%: seen straight, and no rays for it. Where two panes meet at an angle the view jumps, and the more the glass bends, the farther.");
            BendBaseIn = Add("glass.bend.base.in", "Bend, Looking Into Bases", 1, 0, 1, "The same, seen from the water.");
            BendCraft = Add("glass.bend.craft", "Bend, Looking Out of Vehicles", 0.25f, 0, 1, "How strongly the windows of the Seamoth, the Prawn Suit and the Cyclops bend the view for whoever sits inside. Lower: calmer, and easier to steer by.");
            BendCraftIn = Add("glass.bend.craft.in", "Bend, Looking Into Vehicles", 1, 0, 1, "The same, seen from the water.");
            BendTankOut = Add("glass.bend.tank.out", "Bend, Looking Out of Tanks", 1, 0, 1, "The glass of an alien containment while you swim in it.");
            BendTankIn = Add("glass.bend.tank.in", "Bend, Looking Into Tanks", 1, 0, 1, "Alien containments and aquariums, seen from the room or from the water.");
            BendAbove = Add("sea.refract.bend", "Bend, Sea from Above", 1, 0, 1, "How strongly the sea's surface bends the view when you look down into the water from above. 100%: as in reality, where everything below looks shallower. 0%: seen straight. Needs Realistic Refraction. Sunlight on its way into the water has a switch of its own, Sunlight Bends in Water.");
            BendSea = Add("sea.window.bend", "Bend, Sea from Below", 1, 0, 1, "How strongly the sea's surface bends the view when you look up from the water. 100%: as in reality, where the sky fits into a round window overhead and the surface around it mirrors the water. Lower: the window gets wider, and from below the surface looks brighter. 30%: as wide as in the original game. 0%: the sky everywhere.");
            CurveOn = Add("reflect.curve", "Bend, Domes from Outside", 0.25f, 0, 1, "How much of its bend curved glass keeps when you look in from the water: domes, glass tunnels, observatories and the bubbles of vehicles. Works together with Looking Into Bases and Looking Into Vehicles: those set how strongly all their glass bends, this takes from it for curved glass only. 100%: as in reality, where the outer part turns into a mirror. Lower: you can see in almost up to the edge.");
            _group = "Refraction Quality";
            const string ways = " Full: a ray for every pixel, no seams. Half: a quarter of the rays, softer. Mixed: the game's picture, which has all grass and far plants, and rays only for what something hides in it. Fast: only the picture, guesses the rest. Off: not bent.";
            Setting Bend(string key, string name, string help, int at = 4) => Pick(key, name, at, help + ways, "Off", "Fast", "Mixed", "Half", "Full");
            BaseOut = Bend("glass.base.out", "Bases, Looking Out", "Base windows, glass corridors and domes, seen from inside. The most expensive of these with Half and Full, because the glass fills the screen.", 2);
            BaseIn = Bend("glass.base.in", "Bases, Looking In", "The same, seen from the water.");
            CraftOut = Bend("glass.craft.out", "Vehicles, Looking Out", "The windows of the Seamoth, the Prawn Suit and the Cyclops, seen from inside.", 2);
            CraftIn = Bend("glass.craft.in", "Vehicles, Looking In", "The same, seen from the water.");
            TankBend = Bend("glass.tank", "Fish Tanks and Containments", "Aquariums and alien containments, from every side.");
            BendRate = Pick("glass.rate", "Rays per Frame for Full", 1, "How many pixels of a Full pane get a new ray in every frame. The others are filled from their neighbours and the last frames. Fewer: faster, but softer in motion.", "Quarter", "Half", "All");
            BendFar = Add("glass.far", "Traced Glass Distance", 80, 5, 200, "Panes farther away than this use Fast.", 1.5f, true, " m");
            BendPlants = Flip("glass.plants", "Swaying Plants Through Glass", true, "Plants behind bending glass are taken from the picture, where they sway, and only from rays where the picture has none. Off: always from rays. They stand still then, and may show twice.");
            BendNet = Flip("glass.net", "Caustics Through Glass", true, "The moving net of sunlight on what you see through bending glass. Off: average sunlight there, a little faster.");
            _tab = "Sky"; _group = "Atmosphere";
            SkyOn = Flip("sky", "Realistic Sky", true, "Sunlight scattered in real air, volumetric clouds, and a planet and a moon with phases. Off: the game's own sky.");
            SkyBright = Times("sky.bright", "Sky Brightness", "Brightness of the whole sky by day, with its clouds.", 4);
            SkyAir = Times("sky.air", "Atmosphere Density", "How thick the air is that colors the sky. Higher: paler horizon and redder sunsets. Lower: a darker, thinner sky, like high mountains.", 6);
            SkyHaze = Times("sky.haze", "Sky Haze", "Fine drops and dust high up in the air. Higher: a milky sky with a wide glow around the sun.", 15);
            SunsetColor = Tuned("sky.sunset", "Sunset Color", 0.35f, -3, 6, "How colorful the sky and the clouds are while the sun is low. 0: as in nature. Below 0: paler.");
            SunSize = Times("sky.sun", "Sun Size", "Width of the sun in the sky. The real sun is 0.5° wide.", 6);
            _group = "Light in Haze and Mist";
            AirBeams = Times("air.beams", "Sunbeams in Air", "How clearly sunbeams and shadows show in the air, between clouds and past islands and wrecks.", 3);
            AirLamps = Times("air.lamps", "Light Around Lamps", "Glow in the air around lamps and headlights above the water.", 5);
            _group = "Clouds";
            CloudCover = Add("cloud.cover", "Cloud Cover", 0.45f, 0, 1, "0: clear sky. 1: completely overcast.");
            CloudChange = Add("cloud.change", "Changing Weather", 0.5f, 0, 1, "How much the clouds and the waves change over an ordinary day. 0: always the same.");
            CloudDense = Times("cloud.density", "Cloud Density", "Lower: thin and misty. Higher: thick and dark below.", 5);
            CloudBase = Add("cloud.base", "Cloud Altitude", 1300, 300, 4000, "Height of the underside of the clouds.", 1.5f, true, " m");
            CloudHeight = Times("cloud.height", "Cloud Thickness", "How far the clouds reach up from their underside, at most. In a storm a third more.", 3);
            CloudSize = Times("cloud.size", "Cloud Size", "Width of the pattern of clouds.", 4);
            CloudSpeed = Times("cloud.speed", "Wind Speed", "How fast the clouds move.", 20);
            CloudBright = Times("cloud.bright", "Cloud Brightness", "Brightness of the clouds alone.", 4);
            CloudThin = Add("cloud.thin", "High Clouds", 0.5f, 0, 1, "Thin veils of ice clouds high above the others.");
            CloudShadows = Add("cloud.shadows", "Cloud Shadows", 0.8f, 0, 1, "How much the sun dims when a cloud passes in front of it, above and below the water.");
            Rain = Add("sky.rain", "Rain", 0, 0, 1, "Rain above the water, with rings on the sea. Goes well with a high cloud cover.");
            Lightning = Add("sky.lightning", "Lightning", 0.5f, 0, 1, "How often lightning strikes far out while it rains. Warning: flashing lights. 0: never.");
            BoltBright = Times("sky.lightning.bolt", "Lightning Bolt Brightness", "How bright the bolt itself stays behind rain. The light around it stays the same. 0: rain hides most of it.", 3);
            Storms = Add("weather.storms", "Storms", 0.35f, 0, 1, "How likely a storm is in every quarter of an hour, three quarters of a day in the game: dark clouds, high waves, rain and lightning, then it clears again. 0%: never.");
            StormPower = Times("weather.power", "Storm Strength", "How rough storms get.", 1.5f);
            _group = "Night Sky";
            Stars = Times("sky.stars", "Stars", "Brightness of the stars.", 5);
            Galaxy = Times("sky.galaxy", "Galaxy", "Brightness of the galaxy's band across the sky.", 5);
            PlanetPath = Flip("sky.planet.path", "Planet Rises and Sets", true, "The large planet crosses the sky, goes through phases and sometimes covers the sun. Off: it circles above the horizon at a fixed height, as in the original game.");
            PlanetDays = Add("sky.planet.days", "Planet Orbit Time", 2.7f, 1.5f, 30, "Days from one full planet to the next.", 2.5f, unit: " days");
            PlanetSize = Times("sky.planet", "Planet Size", "Size of the large planet.", 3);
            PlanetBright = Times("sky.planet.bright", "Planet Brightness", "Brightness of the large planet.", 5);
            MoonSize = Times("sky.moon", "Moon Size", "Width of the small moon in the sky. 0: no moon.", 6);

            _tab = "View Distance"; _part = Speed; _group = "World";
            View = Add("view.distance", "View Distance", 1.2f, 0.7f, 3, "How far the ground, plants and creatures load in detail. Under water, Distance Fade closes the view there. Higher: less pop-in, but slower. The highest values are for screenshots: a third of the frame rate, and loading takes over a minute. Reloads the terrain.", 1.585f, unit: " m"); // times the game's own; shown as the distance that comes out of it
            View.Out = ViewDistance.Metres; View.In = ViewDistance.Times; View.Least = ViewDistance.Block;
            FarThings = Add("view.far", "Far Objects", 500, 0, 1500, "How far away plants, corals and wrecks are shown as simple models, beyond the distance where the game loads the real ones. Shows above water only: under water, Distance Fade closes the view before them. 0: off.", 1.585f, true, " m");
            FullMap = Flip("view.map", "Full Map Terrain", false, "Shows very simple terrain for the whole map in the distance. Under water it needs Distance Fade at 0 and clear water. Reloads the terrain.");
            _part = "Water";
            FarHaze = Times("fog.edge", "Distance Fade", "Under water, the water gets thicker right before the end of the loaded world, so that nothing pops into view. Follows View Distance. The view above water stays as it is. 0: none.", 3);
            FarHazeFrom = Add("fog.edge.before", "Distance Fade Length", 10, 1, 300, "How many meters before the end of the loaded world the water starts to get thicker. Short: you see as far as possible, but in clear water the end can look like a wall. Long: softer.", 2, true, " m");
            _part = Speed;
            Detail = Add("view.detail", "Distant Detail", 1, 1, 3, "How detailed faraway things look. Higher: slower. Reloads the terrain.", 2, unit: "x");
            FadeIn = Add("view.fade", "Fade-In Time", 1.5f, 0.2f, 5, "How long plants, props, creatures and terrain take to appear. Longer: they dissolve in slowly instead of popping up. The original game takes half a second.", 1.5f, unit: " s");
            // What dims the view, all in one place: under water, by region, and in the air. The part of a preset each belongs to is the one it always had.
            _part = "Water"; _group = "Underwater";
            FogOn = Flip("fog", "Volumetric Water", true, "The water has a body: it swallows and scatters the light of every lamp and of the sun, cloudier in one place than in another. Off: the game's own fog.");
            Density = Times("fog.amount", "Turbidity", "How cloudy the water is. Higher: you see less far. 1: things vanish about a fifth farther away than in the original game, which is about 1.25.", 10);
            ClearSize = Add("fog.near", "Clearer Water Nearby", 0, 0, 100, "How many meters around you the water is clearer than usual. Behind that it gets cloudy little by little. 0: nowhere. The original game has clear water for the first 25 m in many places.", 2, true, " m");
            ClearInside = Add("fog.near.inside", "Turbidity Nearby", 0.5f, 0, 1, "How cloudy that clearer water is, compared with the usual. 0: perfectly clear.");
            ClearEdge = Add("fog.near.edge", "Edge of Clearer Water", 30, 5, 100, "Over how many meters the clearer water turns into the usual. Wide: nobody sees where it ends.", 2, true, " m");
            Scatter = Times("fog.scatter", "Scattering", "How much light the water throws around instead of letting it pass. Low with a high turbidity: dark water. High: milky water.", 10);
            _part = "Lighting";
            WaterLoss = Times("loss", "Water Absorption", "How quickly water absorbs light. Higher: lights reach less far.", 5);
            WaterClear = Times("clear", "Absorption Start Distance", "How far light travels before the water starts to absorb it, in most regions. Where the original game has another distance, it changes in proportion.", 5);
            SunDepth = Times("sundepth", "Depth Darkening", "How quickly sunlight fades as you go deeper.", 10);
            _part = "Water";
            _group = "Turbidity by Region";
            Regions = Add("fog.regions", "Differences Between Regions", 1, 0, 2, "How much the turbidity differs from region to region, such as clear shallows and murky creepvine forests. 0: the same everywhere. Higher: more than usual. Each region has its own slider under More.", unit: "x");
            RegionFog.Make((key, name, level, help) => Tuned(key, name, level, 0.05f, 5, help));
            _part = "Sky"; _group = "Above Water";
            AirOn = Flip("air", "Realistic Haze and Mist", true, "A thin veil in the air and low mist on the sea that follow the time of day and the weather, with sunbeams and shadows in them. Needs Realistic Sky, Realistic Ocean and Volumetric Water. Off: the original game's even haze.");
            AirAmount = Times("air.amount", "Haze Density", "The thin veil in the air on every day: how quickly things in the distance fade above water. 1 on a fair day: as in the original game.");
            AirHeight = Add("air.height", "Haze Height", 300, 50, 1500, "How high the haze reaches. Low: it lies on the sea and mountains stand out of it.", 2, true, " m");
            AirChange = Times("air.change", "Haze Changes With Weather", "How much the hour and the clouds change the haze. 0: always the same. Rain has its own setting, Rain Veil.", 2);
            AirMist = Times("air.mist", "Sea Mist", "A low layer that lies on the water on some mornings until the sun burns it off, sometimes at dusk or in a calm night, and after rain. Higher: thicker.", 5);
            AirMistHeight = Times("air.mist.height", "Sea Mist Height", "The height at which a third of the sea mist is left. Banks of mist grow in proportion.", 3);
            AirOften = Add("air.mist.often", "Misty Days", 0.4f, 0, 1, "How often there is sea mist. It needs calm weather, best after a clear night, and never comes in wind. 0: never. 1: on most calm days.");
            AirVary = Add("air.vary", "Sea Mist Variation", 1, 0, 1.5f, "How uneven sea mist is: thicker and thinner areas, open spots, wisps close to the water. 0: a perfectly even layer.");
            RainClouds = Times("air.rain.clouds", "Clouds Through Rain", "How well dark clouds show through the Rain Veil high in the sky. 0: an even grey. At the horizon rain hides them always.", 3);
            RainVeil = Times("air.rain", "Rain Veil", "How much rain hides the distance: a soft horizon in light rain, only a few hundred metres of sight in a storm. The veil of many drops lies over sea, sky and everything between them. 0: rain is only drops.", 3);
            BankOn = Flip("air.bank", "Realistic Fog Banks", true, "A bank of cloud lies on the sea around the islands and hides them from afar, lit by sun, moon and sky like the clouds above. They come out of it slowly as you get closer. Off: the original game's domes of cloud.");
            BankMist = Times("air.bank.amount", "Fog Bank Density", "How thick the fog around the islands is. 0: the islands can be seen from far away.", 3);
            _part = "Water"; _group = "Indoors";
            RoomsOn = Flip("air.rooms", "Realistic Indoor Air", true, "Bases, the Cyclops and the lifepod hold air with a faint haze, and through a window the water begins at the pane. Flooded rooms hold the water outside, a little murkier, and pockets of air under water are as clear as the air at the surface. Off: as in the original game, no haze indoors, and the water seen through a window begins at your eyes.");
            RoomMurk = Times("air.rooms.murk", "Flooded Room Murk", "How much murkier flooded rooms are than the water outside, in its color. 0: the same as outside.", 5);
            RoomHaze = Times("air.rooms.haze", "Indoor Haze", "How thick the haze is in rooms with air. It shows most around lamps and in sunlight, and is always far thinner than any water. 0: perfectly clear air.");
            _part = null;

            _tab = "Image"; _group = "Exposure";
            Brightness = Times("brightness", "Exposure", "Overall brightness of the image.", 5);
            ToneMapping = Pick("tonemap", "Tone Mapping", 1, "How bright light is fitted to the screen. Natural: keeps colors in bright light. ACES: the film look, with strong contrast. AgX: soft, with pale highlights. Original: the game's own, which turns bright colors white. Custom: shape it yourself below. The Original lighting mode always uses the game's own.", "Original", "Natural", "ACES", "AgX", "Custom");
            Highlights = Add("highlights", "Highlight Compression", 1, 0, 2, "Higher: bright areas are toned down more. Natural tone mapping only.");
            Adapt = Add("adapt", "Depth Exposure Compensation", 1, 0, 2, "The game brightens the image as you go deeper. 0: the deep stays truly dark.");
            Contrast = Add("contrast", "Contrast", 1, 0.5f, 2, "Difference between the dark and bright parts of the image.", 1.585f);
            Gamma = Add("gamma", "Gamma", 1, 0.5f, 3, "Higher: darker midtones, while bright parts stay the same.", 2.322f);
            Black = Add("black", "Black Level", 0, 0, 0.3f, "Everything darker than this share of full brightness becomes black.", 1.5f);
            Shadows = Add("shadows", "Shadow Brightness", 0, -1, 1, "Brightens or darkens only the dark parts of the image.");
            _group = "Custom Tone Curve";
            CurveStart = Add("curve.start", "Highlight Start", 0.5f, 0, 0.95f, "Where bright light starts to be toned down. Lower: softer. Higher: punchier. Custom tone mapping only.");
            CurveWhite = Add("curve.white", "White Point", 8, 1, 30, "How bright light must be to become pure white. Custom tone mapping only.", 2);
            CurveColor = Add("curve.color", "Highlight Color", 0.7f, 0, 1, "1: bright light keeps its color. 0: it turns white, like film. Custom tone mapping only.");
            CurveToe = Add("curve.toe", "Black Depth", 0, -1, 1, "Higher: deeper blacks. Lower: faded blacks, like old film. Custom tone mapping only.");
            _group = "Color";
            Saturation = Add("saturation", "Saturation", 1, 0, 2, "0: black and white.");
            Red = Add("red", "Red", 1, 0, 2, "Strength of red."); Green = Add("green", "Green", 1, 0, 2, "Strength of green."); Blue = Add("blue", "Blue", 1, 0, 2, "Strength of blue.");
            Vibrance = Add("vibrance", "Vibrance", 0, -1, 1, "Like saturation, but changes weak colors more than strong ones.");
            Warmth = Add("temperature", "Temperature", 0, -1, 1, "Lower: colder and bluer. Higher: warmer.");
            Tint = Add("tint", "Tint", 0, -1, 1, "Lower: more green. Higher: more magenta.");
            _group = "Color Grading";
            DarkTint = Add("split.dark", "Shadow Tint", 0, 0, 1, "How strongly the dark parts are tinted.");
            DarkHue = Add("split.dark.hue", "Shadow Tint Color", 210, 0, 360, "0: red, 60: yellow, 120: green, 180: cyan, 240: blue, 300: magenta.", whole: true);
            LightTint = Add("split.light", "Highlight Tint", 0, 0, 1, "How strongly the bright parts are tinted.");
            LightHue = Add("split.light.hue", "Highlight Tint Color", 35, 0, 360, "0: red, 60: yellow, 120: green, 180: cyan, 240: blue, 300: magenta.", whole: true);
            _group = "Effects";
            Bloom = Times("bloom", "Bloom", "Glow around bright objects. Needs Bloom in the game's own graphics options.", 5);
            Edges = Add("edges", "Vignette", 0, 0, 1, "Darkens the corners of the image.");
            Grain = Add("grain", "Film Grain", 0, 0, 1, "Fine moving grain, like film.", 1.5f);
            Sharpen = Add("sharpen", "Sharpening", 0, 0, 1, "Brings out fine detail.");
            DitherOn = Pick("dither", "Dithering", 1, "Very fine noise that hides color bands in smooth water and sky. Original: the game's own, coarser in the dark.", "Off", "On", "Original");
            _group = "Lens";
            FlareAbove = Pick("flare", "Lens Flares Above Water", 0 /* TRIAL: 1 (Natural) once lens-1 has shown it in the game */, "What the sun, lamps and strong glows do in a lens. Hidden sources give none. Natural: small and restrained. Anamorphic: long blue streaks, as in science fiction films. Science Fiction: streaks, many ghosts and a ring. Vintage: warm ghosts. Star: long rays. Not in Tone Mapping Original.", Flares.Names);
            FlareStrength = Times("flare.strength", "Flare Strength, Above", "Strength of the flares above water.", 4); FlareLength = Times("flare.length", "Flare Length, Above", "Length of streaks and rays above water.", 4); FlareColor = Add("flare.color", "Flare Color, Above", 1, 0, 1.5f, "0: flares have the color of their light. Higher: more of the style's own colors."); FlareFrom = Add("flare.from", "Flare Threshold, Above", 1.5f, 0.3f, 8, "How bright something has to be to give a flare. Lower: more things do.", 2);
            FlareBelow = Pick("flare.below", "Lens Flares Under Water", 0, "The same styles, for when you are under water.", Flares.Names);
            FlareStrengthBelow = Times("flare.below.strength", "Flare Strength, Under Water", "Strength of the flares under water.", 4); FlareLengthBelow = Times("flare.below.length", "Flare Length, Under Water", "Length of streaks and rays under water.", 4); FlareColorBelow = Add("flare.below.color", "Flare Color, Under Water", 1, 0, 1.5f, "0: flares have the color of their light. Higher: more of the style's own colors."); FlareFromBelow = Add("flare.below.from", "Flare Threshold, Under Water", 1.5f, 0.3f, 8, "How bright something has to be to give a flare. Lower: more things do.", 2);
            LensDirt = Times("dirt", "Lens Dirt", "How strongly dirt on the lens lights up in front of bright things. Needs Lens Dirt in the game's own graphics options.", 5);
            DirtAbove = Pick("dirt.kind", "Kind of Dirt Above Water", 0, "Original: the game's own picture. Your Own: a picture from the folder \"lens dirt\" in Photic's settings folder.", Flares.Dirts); DirtBelow = Pick("dirt.kind.below", "Kind of Dirt Under Water", 0, "The same kinds, for when you are under water.", Flares.Dirts);
            DirtPicture = Add("dirt.picture", "Your Own Dirt Picture", 1, 1, 20, "Which picture of the folder \"lens dirt\" is used, in the order of their names. PNG or JPG, black where the lens is clean.", whole: true);
            // How the picture gets onto this screen. Belongs to the player's screen and not to a look, so nothing of it is in presets.
            _tab = "HDR"; _group = "Output";
            Hdr = Pick("hdr", "HDR Output", 0, "On: an HDR screen gets a true HDR picture. Sun, lamps and lightning are brighter than white, and dark water has no color bands. While Windows has HDR switched off, the game shows an ordinary picture by itself. Off: always an ordinary picture.", "Off", "On"); Hdr.Cannot = () => HdrOutput.State;
            _group = "Your Screen";
            HdrPeak = Add("hdr.peak", "Peak Brightness", 0, 0, 4000, "The brightest your screen can get. Auto: what the screen reports. To find it yourself, pull the slider up until the inner square just disappears. Too high: bright parts lose their detail. Too low: they look dull.", 2, true, " nits"); HdrPeak.AutoBelow = 80; HdrPeak.Now = () => $"{HdrOutput.Peak:0} nits";
            HdrPaper = Add("hdr.paper", "White Brightness", 0, 0, 600, "How bright ordinary white is, and with it the whole picture. Auto: as bright as Windows shows white, but at most half the peak. Higher: a brighter picture, but less room for highlights.", 1, true, " nits"); HdrPaper.AutoBelow = 40; HdrPaper.Now = () => $"{HdrOutput.Paper:0} nits";
            HdrDark = Add("hdr.dark", "Dark Detail", 0, 0, 1, "Raises only the darkest parts, for screens or rooms where they can't be told from black. Pull it up until the inner square can just be seen.", 2, unit: " nits"); HdrDark.Now = () => HdrDark > 0 ? $"+{HdrDark.Value:0.00} nits" : "Unchanged";
            _group = "Highlights and HUD";
            HdrShine = Add("hdr.shine", "Highlights", 1, 0, 1, "How far bright light rises above white. 1: up to the peak of the screen. 0: not at all, as on an ordinary screen."); HdrShine.Now = () => $"up to {HdrOutput.Paper * Mathf.Pow(Mathf.Max(1, HdrOutput.Peak / HdrOutput.Paper), HdrShine):0} nits";
            HdrHud = Add("hdr.hud", "HUD Brightness", 1, 0.25f, 3, "Brightness of the HUD and the game's menus, compared with white. Lower it if they glare in dark places.", 1.585f, unit: "x"); HdrHud.Now = () => $"{HdrOutput.HudWhite:0} nits";
            foreach (var own in All) if (own.Tab == "HDR") { own.Local = true; if (own != Hdr) { own.Needs = Hdr; own.Cannot = () => HdrOutput.On ? null : "(Takes effect once HDR is running, see above.)"; } }
            Hdr.Later = "needs restart"; Hdr.Waits = () => HdrOutput.On || HdrOutput.Get().Taken > 0 ? 0 : Hdr.Int == 1 ? 2 : 1;
            _tab = Speed; _group = "Upscaling";
            Upscaling = Pick("upscaling", "Upscaling", 0, "Draws the 3D world at a lower resolution and enlarges it with DLSS or FSR. Quality, Balanced and Performance are faster, in that order. Native: full resolution, with better edges. Auto: picks among these by itself to hold the target frame rate below.", "Off", "Native", "Quality", "Balanced", "Perform.", "Auto");
            Upscaling.Local = true;
            TargetRate = Add("upscaling.target", "Target Frame Rate", 60, 30, 240, "For Auto: real frames per second to aim for, without generated ones. It goes to a lower resolution when this is not reached, and back up when there is room.", 1.5f, true, " fps"); TargetRate.Local = true;
            UpscalingMethod = Pick("upscaler", "Upscaling Method", 0, "DLSS looks best and needs an NVIDIA RTX card. FSR 3 is built in, works on every card with DirectX 12, and takes over where DLSS can't run. The page Extra Files helps you to get DLSS, or FSR 4 for a Radeon RX 6000 or newer.", "NVIDIA DLSS", "AMD FSR"); UpscalingMethod.Local = true; UpscalingMethod.Cannot = () => UpscalingMethod.Int == 0 && !Dlss.Works ? "DLSS " + Dlss.Why + ", so FSR is used." : null;
            Rebuild = Flip("rebuild", "Ray Reconstruction", false, "NVIDIA RTX cards, with DLSS upscaling on. A neural network cleans up the traced light instead of our own denoiser: finer lighting and reflections. Heavy on RTX 20 and 30 cards."); Rebuild.Local = true; Rebuild.Cannot = () => !Dlss.Works ? "No effect here: DLSS " + Dlss.Why + ". Our own denoiser is used." : !ExtraFiles.HasDetailed && !ExtraFiles.HasLight ? "No effect here: its file is missing (see the page Extra Files)." : !Dlss.CanRebuild ? "No effect here: this driver has no ray reconstruction." : Upscaling.Int == 0 || UpscalingMethod.Int == 1 ? "Needs DLSS upscaling to be on." : null;
            RebuildNetwork = Pick("rebuild.network", "Reconstruction Network", 0, "Which of NVIDIA's two networks ray reconstruction uses. Detailed: the newer one, with the finest picture. Light: an older one that takes half the time. Auto: Light on RTX 20 and 30 cards if its file is there, otherwise Detailed. The change takes about three seconds.", "Auto", "Detailed", "Light"); RebuildNetwork.Local = true; RebuildNetwork.Needs = Rebuild;
            RebuildNetwork.Barred = i => i == 1 && !ExtraFiles.HasDetailed || i == 2 && !ExtraFiles.HasLight; RebuildNetwork.Cannot = () => ExtraFiles.LightWrong is string old ? "Light: " + old + "." : !ExtraFiles.HasLight ? "The file for Light is missing (see the page Extra Files)." : !ExtraFiles.HasDetailed ? "The file for Detailed is missing (see the page Extra Files)." : null; RebuildNetwork.Now = () => RebuildNetwork.Int > 0 || !Dlss.CanRebuild ? null : Dlss.Light ? "Light" : "Detailed";
            FrameGeneration = Pick("framegen", "Frame Generation", 0, "Shows calculated frames between the real ones: smoother, but the game reacts a little later. FSR works on every card. 2x, 3x and 4x are the most it makes; never more than your screen can show. DLSS 2x needs an RTX 40 series card or newer, 3x and 4x an RTX 50; all three are untested so far. Best above 60 real frames per second, usable from about 30. The numbers at the top of this window are counted at the screen.", "Off", "FSR 2x", "FSR 3x", "FSR 4x", "FSR Auto", "DLSS 2x", "DLSS 3x", "DLSS 4x"); FrameGeneration.Local = true; FrameGeneration.Barred = i => i > 5 && FrameGen.TooMany(i - 4); FrameGeneration.Cannot = () => FrameGeneration.Int == 0 ? null : FrameGen.Works ? FrameGeneration.Int > 5 && FrameGen.CanNvidia && FrameGen.TooMany(FrameGeneration.Int - 4) ? $"This card or its driver allows DLSS {FrameGen.MostNvidia + 1}x at most, so that is used." : FrameGeneration.Int >= 5 && !FrameGen.CanNvidia ? (ExtraFiles.NvidiaCard && !(ExtraFiles.Has("nvngx_dlssg.dll") && ExtraFiles.HasDlss) ? "The files for DLSS frame generation are missing (see the page Extra Files), so FSR 2x is used." : "This card has no DLSS frame generation, so FSR 2x is used.") : null : "Frame generation " + FrameGen.Why + ".";
            _group = "Graphics API";
            Pooled = Flip("memory.pool", "Smoother Loading", true, "Fewer short stops while new parts of the world load: small meshes share large blocks of graphics memory instead of each asking the driver for its own. Changes nothing in the picture."); Pooled.Local = true;
            DirectX12 = Flip("dx12", "DirectX 12", true, "Needed for everything in this mod. Off: the next start of the game uses DirectX 11 and the original graphics. Press F9 in the main menu to come back.");
            DirectX12.Local = true;
            FrameGeneration.Later = DirectX12.Later = "needs restart"; FrameGeneration.Waits = () => FrameGen.Works ? 0 : FrameGeneration.Int == 0 ? 1 : FrameGen.Why.StartsWith("starts with") ? 2 : 0; DirectX12.Waits = () => DirectX12.On == (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D12) ? 1 : 2;
            foreach (var s in new[] { View, FullMap }) { s.Later = "on closing"; s.Waits = () => Player.main != null && ViewDistance.Changed ? 2 : 1; } // the terrain loads again once the window is closed
            _group = "Ray Tracing";
            Bounces = Add("bounces", "Max Light Bounces", 4, 1, 12, "How often a ray of light is followed on. Below 4 the rest comes from a coarser memory of the light around you: faster, but less exact. Path Traced only.", whole: true);
            RaySize = Pick("rays.grid", "Ray Resolution", 1, "Third: one traced point for nine pixels, smoothed out over them. At fewer than 1080 lines, for example with upscaling, it is the same as Half. Half: one for four pixels. Full: one for every pixel, sharper but about three times as slow as Half." + (Upscaler.HalfSize ? "" : " With Ray Reconstruction on, every pixel gets one."), "Third", "Half", "Full"); RaySize.Rests = () => Upscaler.Rebuilding && !Upscaler.OnlyLight ? "Rests while Ray Reconstruction is on, which needs a ray for every pixel." : null;
            Rays = Add("rays", "Rays per Pixel", 1, 1, 8, "Higher: less noise, but much slower.", whole: true);
            RayDistance = Add("ray.distance", "Ray Distance", 300, 10, 600, "How far rays look for light, shadows from bounced light and reflections. Lower: faster, but distant things give no light.", 1.0f, true, " m");
            BounceDistance = Add("ray.bounce", "Bounce Distance", 300, 5, 600, "The same for every further bounce of the light.", 1.0f, true, " m");
            Brightest = Add("brightest", "Bright Speck Limit", 60, 1, 500, "Limits single very bright rays. Lower: fewer sparkles, but less light from small bright objects.", 3);
            FogFine = Pick("fog.fine", "Volumetric Water Detail", 1, "How fine the grid is that cloudy water, light beams and silt are worked out in. High: sharper beams and shadows in the water, at about three times the cost.", "Low", "Medium", "High");
            WaterRate = Pick("water.rate", "Water Updates", 0, "How often moving silt and the indirect light in the water are worked out anew. Every second frame costs half as much.", "Every Frame", "Every 2nd Frame");
            _group = "Noise";
            Smoothing = Add("smoothing", "Noise Smoothing", 5, 0, 7, "Higher: smoother, but less detail in the lighting. 0: off.", whole: true); Smoothing.Rests = () => Upscaler.Rebuilding ? "Rests while Ray Reconstruction is on, which does the smoothing." : null;
            _group = "Smoothing Over Time";
            MemoryLight = Add("memory.light", "Indirect Lighting Frames", 48, 1, 250, "Higher: less noise, but light changes take longer to show.", 2.4f, true);
            MemoryDirect = Add("memory.direct", "Direct Lighting Frames", 16, 1, 128, "Higher: less noise, but moving lights leave trails.", 2.5f, true);
            MemoryShine = Add("memory.shine", "Reflections", 32, 1, 128, "Higher: less noise, but reflections lag behind.", 2, true); MemoryLight.Rests = MemoryDirect.Rests = MemoryShine.Rests = Smoothing.Rests;
            MemoryCache = Add("memory.cache", "Light Cache", 200, 10, 250, "Lower: light outside the view updates faster, but may flicker.", whole: true);
            MemoryFog = Add("memory.fog", "Volumetric Lights", 8, 1, 64, "Higher: steadier light beams, but they trail behind moving lights.", 2.5f, true);
            MemoryGrid = Add("memory.grid", "Volumetric Indirect Light", 20, 2, 100, "Higher: steadier light in the water, but slower to update.", 2, true);
            QuickLight = Add("memory.quick", "Fast Light Changes", 1, 0, 3, "When lamps go out or night falls quickly, the averages above become short for a moment, so that the light keeps up. Higher: even shorter, with more noise. 0: off.");
            foreach (var s in new[] { Mode, Matte, BaseOut, BaseIn, CraftOut, CraftIn, TankBend, BendRate, BendNet, WetGround }) s.Part = Speed; FarThings.Part = FadeIn.Part = "Effects"; // shown on other pages; the last two are looks, which Original Effects changes
            foreach (var s in new[] { GlowInner, SunSoft, RayShine, Sparkle, EyesColor, ScalesColor, ReliefDepth, AirVary, Highlights, Adapt, Contrast, Gamma, Saturation, Red, Green, Blue, QuickLight }) s.Unit = "x"; // strengths with a scale of their own
            // Shares, and quantities whose size is known. The factors are those of the code that uses them.
            foreach (var s in new[] { LampsFill, LavaAir, OtherWater, WarmWater, Float, SiltGround, BendBase, BendBaseIn, BendCraft, BendCraftIn, BendTankOut, BendTankIn, BendAbove, BendSea, CurveOn, CloudShadows, Storms, Black }) { s.Unit = "%"; s.Per = 100; }
            foreach (var s in new[] { MemoryLight, MemoryDirect, MemoryShine, MemoryFog, MemoryGrid }) s.Unit = " frames"; MemoryCache.Unit = " samples"; DarkHue.Unit = LightHue.Unit = "°";
            void In(Setting s, string unit, float per) { s.Unit = unit; s.Per = per; }
            In(WaveHeight, " m", 0.6f); In(WaterClear, " m", 25); In(CloudSize, " km", 5); In(AirMistHeight, " m", 9); In(ReliefDepth, " cm", 16); // Sea.NormalHeight; the game's most common distance; Heavens.cs; AirFog.cs; Relief.cs
            CausticsDepth.Unit = " m"; CausticsDepth.Out = v => 20 + 25 * v; CausticsDepth.In = n => (n - 20) / 25; // Sea.hlsl: exp(-(depth - 20) / 25)
            In(ClearInside, " %", 100); Under(ClearSize, ClearInside, ClearEdge);
            In(CausticsRange, " m", 64); In(SunSize, "°", 1.6f); In(MoonSize, "°", 8); In(PlanetSize, "°", 41); In(CloudHeight, " m", 2400); In(CloudSpeed, " m/s", 12.56f); // Sea.cs: half the width of the far net; Heavens.cs: twice the radius of sun, moon and the game's planet, 2.4 km, and 12 m/s along one side with 0.31 of it across
            // The few sliders each page shows at once. Everything else waits behind "More".
            foreach (var s in new[] {
                RoomsOn, RoomHaze, RoomMurk, View, FarThings, FullMap, FarHaze, FarHazeFrom, Detail, Density, ClearSize, Regions, AirAmount, RainVeil,
                Mode, Sun, Night, OpenWater, Least, LampsAll, GlowOn, Glow, BaseInside, BaseOutside, Bounced, Direct, Reflections, WaterLoss,
                FogOn, Scatter, OwnGlow, FogSun, FogLight, FogLamps, SeaOn, WaveHeight, FloatOn, FloatBack, PoolsOn, FoamOn, SeaFoam, Whitecaps, Wake, Spray, CausticsOn, Caustics, RaysOn, GodRays,
                EyesOn, Eyes, ScalesOn, Scales, DustOn, Dust, DustLight, Kick, Silt, SiltSight, EffectsOn, FlatOn, MaskOn, Plumes, GasOn, Bubbles, WetOn, WetStrength, ReliefOn, VaryOn,
                GlassOn, MirrorBaseOut, MirrorBaseIn, MirrorCraftOut, MirrorCraftIn, MirrorTankOut, MirrorTankIn, MirrorSea, MirrorFilm, Worn, BendOn, BendBase, BendBaseIn, BendCraft, BendCraftIn, BendTankOut, BendTankIn, BendAbove, BendSea, BaseOut, BaseIn, CraftOut, CraftIn, TankBend,
                SkyOn, SkyBright, SunsetColor, SunSize, AirOn, AirMist, AirOften, AirBeams, BankOn, CloudCover, CloudChange, Rain, Storms, Lightning, Stars, Galaxy, PlanetSize, MoonSize,
                Brightness, ToneMapping, Contrast, Gamma, Shadows, Adapt, Saturation, Vibrance, Warmth, Tint, Bloom, Edges, Grain, Sharpen, FlareAbove, FlareBelow, LensDirt, DirtAbove, DirtBelow,
                Upscaling, TargetRate, UpscalingMethod, Rebuild, RebuildNetwork, FrameGeneration, Pooled, DirectX12, RaySize, Rays, Bounces, FogFine, Smoothing }) s.Leading = true;
            foreach (var s in All) if (s.Tab == "HDR") s.Leading = true;
            // A slider whose switch is off is shown dimmed.
            void Under(Setting on, params Setting[] all) { foreach (var s in all) s.Needs = on; }
            foreach (var s in new[] { Reflections, RayShine, Sparkle, Matte, GlassOn, Bounces, Rays, Rebuild }) s.NeedsRays = true;
            Under(GlowOn, LampsFill, GlowInner, Glow, GlowVehicle, GlowInside, GlowPlant, GlowPainted, GlowCreature, GlowHologram, GlowOther);
            Under(EyesOn, Eyes, EyesColor, EyesSpread); Under(ScalesOn, Scales, ScalesColor, ScalesFar);
            Under(RoomsOn, RoomHaze, RoomMurk); Under(FogOn, RoomsOn, Regions, DeepColor, Density, ClearSize, ClearInside, ClearEdge, FarHaze, FarHazeFrom, Scatter, OwnGlow, FogSun, FogLight, FogLamps, FogBare, FogGlow, LavaAir, SunShadows, SeeThrough, FogFine, DustOn, RaysOn, Kick, KickTime, Silt, EffectsOn, Plumes, GasOn, Bubbles); Under(GasOn, GasGlow); Under(Silt, SiltThick, SiltGround, SiltWisps, SiltBillows, SiltFine, SiltSight, SiltSwirl, SiltRise, SiltJets, SiltCreatures); Under(EffectsOn, EffectsBright, FlatOn); Under(FlatOn, FlatWater, FlatSmoke, FlatBits, MaskOn); Under(MaskOn, FlatMask, MaskTime, MaskRain, MaskSway);
            Under(GlassOn, MirrorBaseOut, MirrorBaseIn, MirrorCraftOut, MirrorCraftIn, MirrorTankOut, MirrorTankIn, MirrorPodOut, MirrorPodIn, MirrorWreckOut, MirrorWreckIn, MirrorAlien, MirrorThing, MirrorFilm, BendOn, Worn); Under(Worn, WornWave, WornRough, WornSmudge, WornScratch, WornMarks, WornDust); Under(BendOn, BaseOut, BaseIn, CraftOut, CraftIn, TankBend, BendRate, BendFar, BendPlants, BendNet, BendBase, BendBaseIn, BendCraft, BendCraftIn, BendTankOut, BendTankIn, CurveOn); Under(SeaOn, WaveHeight, FloatOn, RefractOn, WindowOn, BendSea, MirrorSea, BendAbove, CrestsOn, FoamOn, Whitecaps, SeaFoam, FoamThick, FoamOld, FoamBubbles, FoamShade, ShoreFoam, Streaks, HullFoam, Trail, Wake, Spray, LensEdge, SeaGlitter, CausticsOn, RaysOn);
            Under(FlareAbove, FlareStrength, FlareLength, FlareColor, FlareFrom); Under(FlareBelow, FlareStrengthBelow, FlareLengthBelow, FlareColorBelow, FlareFromBelow);
            Under(FloatOn, Float, FloatBack); Under(WetOn, WetStrength, WetTime, WetSway, WetGround); Under(PoolsOn, PoolRipples, PoolNet); Under(ReliefOn, ReliefDepth, ReliefDark, ReliefFine);
            Under(CausticsOn, Caustics, CausticsRange, CausticsDepth, CausticsDeep);
            Under(RaysOn, GodRays, LowRays);
            Under(DustOn, Dust, DustLight, DustDark);
            Under(Bubbles, BubbleLight);
            Under(AirOn, AirAmount, AirHeight, AirBeams, RainVeil, RainClouds, AirMist, AirMistHeight, AirOften, AirVary, AirChange, AirLamps, BankOn); Under(BankOn, BankMist);
            Under(PlanetPath, PlanetDays); Under(SkyOn, AirOn, PlanetPath, SkyBright, SkyAir, SkyHaze, SunsetColor, SunSize, CloudCover, CloudDense, CloudBase, CloudHeight, CloudSize, CloudSpeed, CloudBright, CloudThin, CloudShadows, Stars, Galaxy, PlanetSize, PlanetBright, MoonSize, Lightning, BoltBright);
        }
        /// How much denser water is than air, for light.
        public const float Dense = 1.333f;
        /// How much denser the water seems to be for a view through a surface: Dense, weakened by the player's slider for this way of looking. Sunlight always uses Dense.
        public static float Pane(float strength) => 1 + (Dense - 1) * strength;
        public static Setting StrengthOf(Setting way) => way == BaseOut ? BendBase : way == BaseIn ? BendBaseIn : way == CraftOut ? BendCraft : way == CraftIn ? BendCraftIn : BendTankIn.Value >= BendTankOut.Value ? BendTankIn : BendTankOut;
        public static bool Bends(Setting way) => Bends(way, StrengthOf(way));
        public static bool Bends(Setting way, Setting strength) => BendOn.On && way.Int > 0 && strength > 0.005f;
        /// How strongly each sort of glass mirrors. The order of Panes, with containments told apart by where the player is.
        public static Setting[] Mirrors => new[] { MirrorBaseOut, MirrorBaseIn, MirrorCraftOut, MirrorCraftIn, MirrorTankOut, MirrorTankIn, MirrorPodOut, MirrorPodIn, MirrorWreckOut, MirrorWreckIn, MirrorAlien, MirrorThing, MirrorFilm };
        /// How strongly each sort of glass bends. Lifepods, wrecks, alien glass, machines and the films have no slider: there is air, or water, on both sides of the glass, and nothing bends.
        public static Setting[] Bendings => new[] { BendBase, BendBaseIn, BendCraft, BendCraftIn, BendTankOut, BendTankIn };
        public static Setting[] Panes => new[] { BaseOut, BaseIn, CraftOut, CraftIn, TankBend };
        /// Eight tenths of the game's thickness, with its clear zone: one sees about a fifth farther. The slider shows this as 1.
        public const float NormalThickness = 0.8f;
        public const float NormalBeams = 0.2f; // of the strength the beams were first tuned with. The slider shows this as 1: at noon about as strong as the original's, up to twice in green water
        public const float NormalNet = 0.6f; // likewise for the net of sunlight: its spread on sand is then about 0.8 of the original's at noon, up to 1.4 at a low sun
        public const float NormalGlow = 25; // likewise for glowing things
        public const float NormalLeast = 0.003f; // likewise for the hint of light in caves: a third of what open water in the Safe Shallows has at night
        public static float Now(Setting s, float night) => Mathf.Lerp(1, Night, night) * s;

        // ---- Presets ----
        private static readonly Dictionary<string, Dictionary<string, float>> Own = new Dictionary<string, Dictionary<string, float>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Standard"] = new Dictionary<string, float>(),
            ["Dark and Spooky"] = new Dictionary<string, float> { ["least"] = 0, ["fog.lava"] = 0.01f, ["sea.caustics"] = 1 / NormalNet, ["fog.edge"] = 0, ["fog.regions"] = 0, ["openwater"] = 0.25f, ["night"] = 0.6f, ["sundepth"] = 2.5f, ["fog.amount"] = 1.24125f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["fog.scatter"] = 0.7f, ["fog.even"] = 0.25f, ["adapt"] = 0.3f, ["contrast"] = 1.1f, ["gamma"] = 1.15f, ["edges"] = 0.35f, ["saturation"] = 0.85f },
            ["Black Water"] = new Dictionary<string, float> { ["least"] = 0, ["fog.lava"] = 0.01f, ["glass.worn"] = 1.6f, ["fog.own"] = 0.15f, ["openwater"] = 0.03f, ["night"] = 0.05f, ["sun"] = 0.5f, ["sundepth"] = 6, ["loss"] = 1.5f, ["fog.amount"] = 4.3692f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["fog.scatter"] = 0.4f, ["fog.even"] = 0.04f, ["fog.lamps"] = 3, ["adapt"] = 0, ["gamma"] = 1.25f, ["black"] = 0.015f, ["edges"] = 0.6f, ["saturation"] = 0.7f },
            ["Clear Water"] = new Dictionary<string, float> { ["glass.worn"] = 0.6f, ["fog.amount"] = 0.124125f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["loss"] = 0.6f, ["sundepth"] = 0.6f, ["brightness"] = 1.1f, ["saturation"] = 1.1f },
            [OriginalFog] = new Dictionary<string, float> { ["sea.rays"] = 1, ["air.rooms"] = 0, ["fog.edge"] = 0, ["fog.regions"] = 0, ["fog.other"] = 0, ["fog.amount"] = 1.25f, ["fog.near"] = 20, ["fog.near.inside"] = 0, ["fog.near.edge"] = 10 },
            // Made for the trailer. Working names.
            ["Golden Hour"] = new Dictionary<string, float> { ["tonemap"] = 2, ["brightness"] = 1.2f, ["sky.sunset"] = 2.285714f, ["sky.haze"] = 1.6f, ["sea.rays"] = 8, ["sea.rays.low"] = 2, ["split.dark"] = 0.25f, ["split.dark.hue"] = 215, ["split.light"] = 0.4f, ["split.light.hue"] = 35, ["temperature"] = 0.1f, ["bloom"] = 1.2f, ["fog.amount"] = 0.322725f, ["fog.deep"] = 0 },
            ["Lagoon"] = new Dictionary<string, float> { ["fog.amount"] = 0.124125f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["loss"] = 0.6f, ["sundepth"] = 0.6f, ["brightness"] = 1.1f, ["saturation"] = 1.05f, ["vibrance"] = 0.2f, ["sea.caustics"] = 1.5f, ["sharpen"] = 0.15f },
            ["Moonlit"] = new Dictionary<string, float> { ["sea.rays"] = 1, ["night"] = 1.8f, ["sky.stars"] = 1.6f, ["glow.all"] = 1.4f, ["split.dark"] = 0.3f, ["split.dark.hue"] = 215 },
            ["Midnight Zone"] = new Dictionary<string, float> { ["least"] = 0, ["fog.own"] = 0.3f, ["openwater"] = 0.05f, ["night"] = 0.08f, ["sundepth"] = 4, ["fog.amount"] = 0.2979f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["fog.scatter"] = 0.6f, ["fog.even"] = 0.1f, ["fog.lamps"] = 0.6f, ["glow.all"] = 1.6f, ["adapt"] = 0.3f, ["gamma"] = 1.1f, ["black"] = 0.005f, ["edges"] = 0.4f, ["split.dark"] = 0.25f, ["split.dark.hue"] = 220 },
            ["Silt Out"] = new Dictionary<string, float> { ["least"] = 0, ["openwater"] = 0.25f, ["night"] = 0.3f, ["sundepth"] = 2.5f, ["fog.amount"] = 1.24125f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["fog.scatter"] = 0.8f, ["fog.even"] = 0.25f, ["fog.lamps"] = 2.5f, ["adapt"] = 0.3f, ["contrast"] = 1.05f, ["edges"] = 0.35f, ["saturation"] = 0.85f, ["kick"] = 3, ["kick.time"] = 60, ["silt.thick"] = 1.25f, ["silt.sight"] = 2 },
            // Different styles, as starting points for the player's own.
            ["Cinematic"] = new Dictionary<string, float> { ["tonemap"] = 2, ["brightness"] = 1.25f, ["split.dark"] = 0.35f, ["split.dark.hue"] = 200, ["split.light"] = 0.3f, ["split.light.hue"] = 35, ["grain"] = 0.12f, ["edges"] = 0.3f, ["bloom"] = 1.2f, ["fog.amount"] = 0.3972f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["fog.lamps"] = 1.3f },
            ["Vibrant"] = new Dictionary<string, float> { ["vibrance"] = 0.45f, ["saturation"] = 1.08f, ["contrast"] = 1.06f, ["brightness"] = 1.1f, ["fog.amount"] = 0.173775f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["loss"] = 0.8f, ["sea.caustics"] = 1.3f, ["sharpen"] = 0.2f },
            ["Dreamy"] = new Dictionary<string, float> { ["tonemap"] = 3, ["bloom"] = 2.2f, ["temperature"] = 0.2f, ["shadows"] = 0.35f, ["contrast"] = 0.94f, ["split.dark"] = 0.3f, ["split.dark.hue"] = 265, ["split.light"] = 0.25f, ["split.light.hue"] = 45, ["fog.amount"] = 0.4965f, ["fog.deep"] = 0, ["sea.rays"] = 8, ["sea.rays.low"] = 2, ["dust"] = 1.5f },
            ["Documentary"] = new Dictionary<string, float> { ["glass.worn"] = 1.5f, ["tonemap"] = 3, ["saturation"] = 0.85f, ["vibrance"] = -0.15f, ["loss"] = 1.3f, ["sundepth"] = 1.4f, ["glow.all"] = 0.6f, ["bloom"] = 0.5f, ["dust"] = 1.6f, ["fog.amount"] = 0.620625f, ["fog.deep"] = 0, ["sea.rays"] = 5, ["sea.rays.low"] = 2, ["sharpen"] = 0.25f },
            ["Storm"] = new Dictionary<string, float> { ["sea.rays"] = 1, ["sky.rain"] = 0.7f, ["weather.storms"] = 0, ["sea.spray"] = 1.5f, ["cloud.cover"] = 0.95f, ["cloud.change"] = 0.1f, ["cloud.density"] = 2.2f, ["cloud.base"] = 700, ["cloud.height"] = 1.4f, ["cloud.speed"] = 4, ["cloud.shadows"] = 1, ["sky.haze"] = 3, ["sea.height"] = 2.4f, ["sea.foam"] = 1.8f, ["saturation"] = 0.85f, ["temperature"] = -0.1f },
            ["Neon"] = new Dictionary<string, float> { ["sea.rays"] = 1, ["least"] = 0, ["glow.all"] = 2.2f, ["night"] = 0.5f, ["openwater"] = 0.5f, ["bloom"] = 1.8f, ["vibrance"] = 0.5f, ["contrast"] = 1.12f, ["split.dark"] = 0.4f, ["split.dark.hue"] = 255, ["fog.glow"] = 1.6f },
            ["Old Film"] = new Dictionary<string, float> { ["sea.rays"] = 1, ["tonemap"] = 4, ["curve.toe"] = -0.5f, ["curve.start"] = 0.3f, ["curve.color"] = 0, ["saturation"] = 0, ["split.dark"] = 0.35f, ["split.dark.hue"] = 30, ["split.light"] = 0.3f, ["split.light.hue"] = 42, ["grain"] = 0.55f, ["edges"] = 0.55f, ["contrast"] = 1.1f },
            // Only the lighting is new. Everything that has a switch goes back to the game's own.
            [OriginalEffects] = new Dictionary<string, float> { ["fog.near"] = 20, ["fog.near.inside"] = 0, ["fog.near.edge"] = 10, ["least"] = 0, ["eyes"] = 0, ["scales"] = 0, ["sea.sunbend"] = 0, ["sea.total"] = 0, ["view.far"] = 0, ["view.distance"] = 1, ["relief"] = 0, ["ground.vary"] = 0, ["reflect.glass"] = 0, ["reflect.bend"] = 0, ["reflect.sparkle"] = 0, ["glow.on"] = 0, ["fog"] = 0, ["air.rooms"] = 0, ["fog.seethrough"] = 0, ["sea"] = 0, ["sea.float.on"] = 0, ["sea.foam.on"] = 0, ["sea.refract"] = 0, ["sea.window"] = 0, ["sea.crests"] = 0, ["sea.caustics.on"] = 0, ["sea.rays.on"] = 0, ["dust.on"] = 0, ["kick"] = 0, ["silt"] = 0, ["effects.light"] = 0, ["flat"] = 0, ["splash.fall"] = 0, ["plumes"] = 0, ["gas"] = 0, ["bubbles"] = 0, ["pools"] = 0, ["wet"] = 0, ["sky"] = 0, ["air"] = 0, ["air.bank"] = 0, ["weather.storms"] = 0, ["tonemap"] = 0, ["view.fade"] = 0.5f, ["flare"] = 0, ["flare.below"] = 0, ["dirt.kind"] = 0, ["dirt.kind.below"] = 0 },
        };
        // ---- Speed levels: what costs time without being a matter of taste. High is what everything is tuned with. ----
        public const string Speed = "Quality"; public static readonly string[] Levels = { "Low", "Medium", "High", "Highest" };
        private static readonly Dictionary<string, float>[] LevelValues =
        {
            new Dictionary<string, float> { ["wet.ground"] = 0, ["glass.base.out"] = 0, ["glass.base.in"] = 0, ["glass.craft.out"] = 0, ["glass.craft.in"] = 0, ["glass.tank"] = 0, ["glass.net"] = 0, ["fog.fine"] = 0, ["bounces"] = 1, ["memory.light"] = 80, ["rays.grid"] = 0, ["water.rate"] = 1 },
            new Dictionary<string, float> { ["glass.base.out"] = 2, ["glass.base.in"] = 2, ["glass.craft.out"] = 2, ["glass.craft.in"] = 2, ["glass.tank"] = 2, ["glass.net"] = 0, ["fog.fine"] = 0, ["bounces"] = 1, ["memory.light"] = 80, ["water.rate"] = 1 },
            new Dictionary<string, float>(),
            new Dictionary<string, float> { ["rays.grid"] = 2, ["fog.fine"] = 2, ["bounces"] = 6, ["glass.rate"] = 2, ["reflect.matte"] = 0.03f },
        };
        /// The upscaling that goes with each level: only a suggestion in the menu, the player decides.
        public static readonly int[] LevelUpscaling = { 4, 3, 2, 2 };
        private static IEnumerable<Setting> Levelled => All.Where(s => s.IsSpeed && s.Tab != "View Distance"); // a new view distance loads all terrain again, so no level touches it
        private static float InLevel(Setting s, int level) => LevelValues[level].TryGetValue(s.Key, out float v) ? v : s.Default;
        /// The quality level in use, or -1 when single settings differ.
        public static int Level
        {
            get { Compare(); return _off0 == 0 ? _near : -1; }
            set { foreach (var s in Levelled) s.Value = InLevel(s, value); }
        }
        /// The one that differs least from what is set.
        public static int Nearest { get { Compare(); return _near; } }
        private static int _near, _off0, _compared = -1; // the level with the fewest differences, and how many those are
        private static void Compare()
        {
            if (_compared == Version) return; _compared = Version; _off0 = int.MaxValue;
            foreach (int i in new[] { 2, 1, 0, 3 }) { int n = Levelled.Count(s => Differs(s, InLevel(s, i))); if (n < _off0) { _off0 = n; _near = i; } }
        }
        private static bool Differs(Setting s, float v) => Mathf.Abs(s.Value - v) > 1e-4f * (s.Max - s.Min);
        /// What the preset or the nearest quality level says for a setting. "Reset" goes back to this.
        public static float Normal(Setting s) { if (s.Local) return s.Default; if (s.Tab == "View Distance" && s.IsSpeed) return Own.TryGetValue(Current, out var own) && own.TryGetValue(s.Key, out float v) ? v : s.Default; if (!s.IsSpeed) return s.Base; Compare(); return InLevel(s, _near); }
        /// Whether the player moved it away from there.
        public static bool Moved(Setting s) => Differs(s, Normal(s));
        public const string OriginalFog = "Original Fog", OriginalEffects = "Original Effects";
        public static IEnumerable<string> OwnPresets => Own.Keys;
        public static string Folder => Path.Combine(Elsewhere ?? Application.persistentDataPath, "Photic");
        private static readonly string Elsewhere = Environment.GetCommandLineArgs().Where(a => a.StartsWith("photic-settings=")).Select(a => a.Substring(16)).FirstOrDefault(); // tools/play.ps1 -FirstStart: as on a first start, and the player's own files stay as they are
        private static string PresetFolder => Path.Combine(Folder, "presets");
        public static string Current { get; private set; } = "Standard"; public static bool Changed => _presetVersion != Version; internal static void StillAsLoaded() { _presetVersion = Version; }
        private static int _presetVersion, _savedVersion; private static float _saveAt; private static bool _keep; internal static bool Kept => _keep; // tests leave the player's files alone

        public static List<string> SavedPresets()
        {
            try { return Directory.Exists(PresetFolder) ? Directory.GetFiles(PresetFolder, "*.txt").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList() : new List<string>(); }
            catch (IOException) { return new List<string>(); }
        }
        /// The numbers in a preset, without loading it, for its little picture. What it doesn't name is at its default.
        public static Func<Setting, float> ValuesOf(string preset)
        {
            if (!Own.TryGetValue(preset, out var all))
            {
                all = new Dictionary<string, float>();
                try { foreach (var l in File.ReadAllLines(Path.Combine(PresetFolder, preset + ".txt"))) { int at = l.LastIndexOf('='); if (at > 0 && float.TryParse(l.Substring(at + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) all[l.Substring(0, at).Trim()] = v; } }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); }
            }
            return s => (all.TryGetValue(s.Key, out float v) ? v : s.Default) * s.Means;
        }
        public static string CleanName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
            name = name.Trim().TrimEnd('.'); return name.Length > 40 ? name.Substring(0, 40).Trim() : name;
        }
        public static void Reset() { foreach (var s in All) if (!s.Local) s.Value = s.Default; GlowStrengths.ClearOwn(); }
        /// The parts of a preset, which can be loaded one by one.
        public static readonly string[] Parts = { "Lighting", "Water", "Effects", "Glass", "Sky", "Image", Speed };
        /// All of a preset but its speed: what the menu does with a look. The view distance counts as speed, but while the player hasn't chosen one it goes along, because Original Effects has the game's.
        public static void LoadLook(string preset) { bool along = !Moved(View); Load(preset, Parts.Where(p => p != Speed).ToArray()); if (along) View.Value = Normal(View); }
        /// Takes only some parts from a preset and leaves the others as they are, so that presets can be mixed.
        public static void Load(string preset, ICollection<string> parts)
        {
            if (Parts.All(parts.Contains)) { Load(preset); return; } if (parts.Count == 0) return;
            string was = Current; bool look = Parts.All(p => p == Speed || parts.Contains(p)); var bases = All.Select(s => s.Base).ToArray(); var kept = All.Where(s => !s.Local && !parts.Contains(s.Part)).Select(s => (s, s.Value)).ToArray(); var glow = parts.Contains("Lighting") ? null : GlowStrengths.Own.ToArray();
            Load(preset); foreach (var (s, v) in kept) s.Value = v; if (glow != null) { GlowStrengths.ClearOwn(); foreach (var g in glow) GlowStrengths.SetOwn(g.Key, g.Value); }
            if (look) { StillAsLoaded(); return; } Current = was; for (int i = 0; i < bases.Length; i++) All[i].Base = bases[i]; _presetVersion = Version - 1;
        }
        public static void Load(string preset)
        {
            if (Own.TryGetValue(preset, out var values)) { Reset(); foreach (var s in All) if (!s.Local && values.TryGetValue(s.Key, out float v)) s.Value = v; }
            else if (!Read(Path.Combine(PresetFolder, preset + ".txt"))) return;
            Current = preset; Settle();
        }
        /// Everything the menu can change at one moment, for Undo.
        public sealed class Moment { internal float[] Values, Bases; internal string Name; internal bool Changed; internal KeyValuePair<string, float>[] Glow; }
        public static Moment Now() => new Moment { Values = All.Select(s => s.Value).ToArray(), Bases = All.Select(s => s.Base).ToArray(), Name = Current, Changed = Changed, Glow = GlowStrengths.Own.ToArray() };
        public static void Back(Moment m)
        {
            for (int i = 0; i < m.Values.Length; i++) { All[i].Value = m.Values[i]; All[i].Base = m.Bases[i]; }
            GlowStrengths.ClearOwn(); foreach (var g in m.Glow) GlowStrengths.SetOwn(g.Key, g.Value); Current = m.Name; _presetVersion = m.Changed ? Version - 1 : Version;
        }
        private static void Settle() { foreach (var s in All) s.Base = s.Value; _presetVersion = Version; }
        /// Returns an error to show, or null.
        public static string Save(string preset)
        {
            preset = CleanName(preset);
            if (preset.Length == 0) return "Enter a name first.";
            if (Own.Keys.Any(k => k.Equals(preset, StringComparison.OrdinalIgnoreCase))) return "That name is used by a built-in preset.";
            string error = Write(Path.Combine(PresetFolder, preset + ".txt"), preset);
            if (error == null) { Current = preset; Settle(); }
            return error;
        }
        public static void Delete(string preset) { try { File.Delete(Path.Combine(PresetFolder, CleanName(preset) + ".txt")); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); } }

        private static string Write(string file, string preset, bool local = false)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllLines(file, Lines(preset, local)); return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); return e.Message; }
        }
        /// Goes up when a saved number gets another meaning. Files say which one they were written in; those without a line for it are 1.
        private static List<string> Lines(string preset, bool local = false)
        {
            var lines = new List<string> { "# Photic settings. Each line: name = value.", "preset = " + preset };
            foreach (var s in All) if (local || !s.Local) lines.Add(s.Key + " = " + s.Value.ToString("R", CultureInfo.InvariantCulture));
            foreach (var t in GlowStrengths.Own) lines.Add("thing " + t.Key + " = " + t.Value.ToString("R", CultureInfo.InvariantCulture));
            return lines;
        }

        // ---- Share codes: a preset as one line of text, to paste in a chat. A mark, then in base64: a check number, so that half a code is noticed, and the preset's lines, packed. ----
        private const string CodeMark = "PHOTIC1:"; private const int LongestCode = 32768, LongestText = 65536;
        /// The code for a saved preset, or for the settings as they are now when preset is null. Null if the file can't be read.
        public static string Export(string preset)
        {
            string[] lines;
            if (preset == null) lines = Lines(Current).ToArray();
            else try { lines = File.ReadAllLines(Path.Combine(PresetFolder, CleanName(preset) + ".txt")); lines = lines.Select(l => l.StartsWith("preset =") ? "preset = " + preset : l).ToArray(); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); return null; }
            var bytes = Encoding.UTF8.GetBytes(string.Join("\n", lines.Where(l => !l.StartsWith("#"))));
            using (var to = new MemoryStream()) { to.Write(BitConverter.GetBytes(Sum(bytes, bytes.Length)), 0, 4); using (var pack = new DeflateStream(to, CompressionMode.Compress, true)) pack.Write(bytes, 0, bytes.Length); return CodeMark + Convert.ToBase64String(to.ToArray()); }
        }
        private static uint Sum(byte[] b, int n) { uint h = 2166136261; for (int i = 0; i < n; i++) h = unchecked((h ^ b[i]) * 16777619); return h; }
        /// Saves the preset in a code from someone else and loads it. Returns an error to show, or null. The code is only ever read as names and numbers:
        /// unknown names are skipped, numbers are kept within each slider's range, and the file name is cleaned.
        public static string Import(string code, out string name)
        {
            name = null; const string wrong = "The clipboard does not contain a valid preset code.";
            code = new string((code ?? "").Take(LongestCode + 1).Where(c => !char.IsWhiteSpace(c) && c != '`').ToArray());
            if (code.Length > LongestCode || !code.StartsWith(CodeMark, StringComparison.OrdinalIgnoreCase)) return wrong;
            string text;
            try
            {
                var data = Convert.FromBase64String(code.Substring(CodeMark.Length)); if (data.Length < 8) return wrong;
                using (var from = new DeflateStream(new MemoryStream(data, 4, data.Length - 4), CompressionMode.Decompress))
                {
                    var into = new byte[LongestText + 1]; int n = 0, got;
                    while (n < into.Length && (got = from.Read(into, n, into.Length - n)) > 0) n += got;
                    if (n > LongestText || Sum(into, n) != BitConverter.ToUInt32(data, 0)) return wrong;
                    text = new UTF8Encoding(false, true).GetString(into, 0, n);
                }
            }
            catch (Exception e) when (e is FormatException || e is InvalidDataException || e is IOException || e is ArgumentException) { return wrong; }
            var lines = text.Split('\n'); var title = lines.FirstOrDefault(l => l.StartsWith("preset = "));
            if (title == null || !lines.Any(l => l.StartsWith(Mode.Key + " = "))) return wrong;
            string wanted = CleanName(title.Substring(9)); if (wanted.Length == 0) wanted = "Imported";
            var taken = new HashSet<string>(Own.Keys.Concat(SavedPresets()), StringComparer.OrdinalIgnoreCase);
            name = wanted; for (int i = 2; taken.Contains(name); i++) name = $"{(wanted.Length > 34 ? wanted.Substring(0, 34).Trim() : wanted)} ({i})";
            Take(lines); return Save(name);
        }
        private static bool Read(string file, bool local = false)
        {
            string[] lines;
            try { if (!File.Exists(file)) return false; lines = File.ReadAllLines(file); } catch (IOException e) { Plugin.Log.LogWarning(e.Message); return false; }
            Take(lines, local); return true;
        }
        private static void Take(string[] lines, bool local = false)
        {
            Reset(); var byKey = All.ToDictionary(s => s.Key);
            foreach (var line in lines)
            {
                int at = line.LastIndexOf('='); if (at < 0 || line.StartsWith("#")) continue;
                string key = line.Substring(0, at).Trim(), value = line.Substring(at + 1).Trim();
                if (key == "glass.bend.in" && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float once)) { foreach (var s in new[] { BendBaseIn, BendCraftIn, BendTankOut, BendTankIn }) s.Value = once; continue; } // files from before each of these had its own
                if (key == "preset") { Current = value; continue; }
                if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) continue;
                if (key.StartsWith("thing ")) { if (key.Length < 126 && GlowStrengths.Own.Count < 1000) GlowStrengths.SetOwn(key.Substring(6), v); } else if (byKey.TryGetValue(key, out var s) && (local || !s.Local)) s.Value = v;
            }
        }
        /// Last time's settings. After this, every change is written down a second later.
        public static void Begin()
        {
            _keep = Array.IndexOf(Environment.GetCommandLineArgs(), "-photic-test") < 0; if (_keep) Read(Path.Combine(Folder, "last-used.txt"), true) /* tests start from the standard and leave the user's settings alone */; _savedVersion = Version;
            // Compare with the preset it says it was, to know whether something had been changed since.
            var now = All.Select(s => s.Value).ToArray(); var things = GlowStrengths.Own.ToDictionary(k => k.Key, k => k.Value); string name = Current;
            Load(name); bool same = !All.Where((s, i) => !s.Local && !s.IsSpeed && Differs(s, now[i])).Any() && things.Count == GlowStrengths.Own.Count && things.All(t => GlowStrengths.Own.TryGetValue(t.Key, out float v) && v == t.Value);
            for (int i = 0; i < now.Length; i++) All[i].Value = now[i];
            GlowStrengths.ClearOwn(); foreach (var t in things) GlowStrengths.SetOwn(t.Key, t.Value);
            _savedVersion = Version; Current = name; _presetVersion = same ? Version : -1;
        }
        internal static void Tick(bool atOnce = false)
        {
            if (!_keep || _savedVersion == Version) return;
            if (_saveAt == 0) _saveAt = Time.unscaledTime + 1;
            if (!atOnce && Time.unscaledTime < _saveAt) return;
            _saveAt = 0; _savedVersion = Version; Write(Path.Combine(Folder, "last-used.txt"), Current, true);
        }
    }
}
