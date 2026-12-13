using System;
using System.Collections.Generic;

namespace ArisStudio.ScreenEffect
{
    /// <summary>
    /// Routes 73 background effects to the bundle manifest and 22 transitions
    /// to the transition controller.
    ///
    /// Every entry also carries the short names the scenario scripts actually use, so
    /// `fx show underfire`, `fx show BG_UnderFire` and `fx show UI_FX_BG_UnderFire` all resolve
    /// to the same effect.
    /// </summary>
    public static class OfficialFxCatalog
    {
        public enum Route
        {
            /// <summary>Instantiate the official prefab straight out of its AssetBundle.</summary>
            Bundle,
            /// <summary>Bridge to ScreenFilterEffect (full-screen tint / distortion / noise).</summary>
            Filter,
            /// <summary>Bridge to TransitionController's _Mode 0../100..103 curtain modes.</summary>
            Transition
        }

        public sealed class Entry
        {
            public string officialName;
            public Route route;
            public OfficialFxBundleLoader.OfficialFxLayer layer;
            public bool oneShot;
            public string[] aliases = Array.Empty<string>();

            /// <summary>Filter bridge arguments: tint color, plus the ScreenFilterEffect verb.</summary>
            public string filterVerb;
            public string filterColor;
            public bool filterOnBackground;

            /// <summary>Optional screen filter applied alongside the bundle effect.</summary>
            public string companionFilterVerb;
            public float companionFilterIntensity = 1f;

            /// <summary>Transition bridge: shader mode for TransitionCommand / BgFxFactory.</summary>
            public float transitionMode;

            public Entry(
                string officialName,
                Route route,
                OfficialFxBundleLoader.OfficialFxLayer layer,
                string[] aliases = null,
                bool oneShot = false,
                string filterVerb = null,
                string filterColor = null,
                bool filterOnBackground = false,
                float transitionMode = -1f,
                string companionFilterVerb = null,
                float companionFilterIntensity = 1f)
            {
                this.officialName = officialName;
                this.route = route;
                this.layer = layer;
                this.aliases = aliases ?? Array.Empty<string>();
                this.oneShot = oneShot;
                this.filterVerb = filterVerb;
                this.filterColor = filterColor;
                this.filterOnBackground = filterOnBackground;
                this.transitionMode = transitionMode;
                this.companionFilterVerb = companionFilterVerb;
                this.companionFilterIntensity = companionFilterIntensity;
            }
        }

        private static readonly Dictionary<string, Entry> ByOfficial =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, string> Aliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly List<Entry> AllEntries = new List<Entry>();

        public static IReadOnlyList<Entry> Entries => AllEntries;

        static OfficialFxCatalog()
        {
            Build();
        }

        // ------------------------------------------------------------------ layer assignment
        // Default is Background: over the backdrop, under the character.
        private const OfficialFxBundleLoader.OfficialFxLayer BG = OfficialFxBundleLoader.OfficialFxLayer.Background;
        private const OfficialFxBundleLoader.OfficialFxLayer FG = OfficialFxBundleLoader.OfficialFxLayer.Front;

        private static void Add(Entry entry)
        {
            if (entry == null) return;
            if (!ByOfficial.ContainsKey(entry.officialName))
            {
                ByOfficial[entry.officialName] = entry;
                AllEntries.Add(entry);
            }

            Register(entry.officialName, entry.officialName);
            if (entry.officialName.StartsWith("UI_FX_BG_", StringComparison.OrdinalIgnoreCase))
            {
                // Official BG_<Name> form and short <Name> form.
                Register(entry.officialName.Substring("UI_FX_".Length), entry.officialName);
                Register(entry.officialName.Substring("UI_FX_BG_".Length), entry.officialName);
            }
            else if (entry.officialName.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase))
            {
                // Short <Name> form for UI_FX_<Transition>.
                Register(entry.officialName.Substring("UI_FX_".Length), entry.officialName);
            }
            foreach (var alias in entry.aliases)
            {
                Register(alias, entry.officialName);
            }
        }

        private static void Register(string alias, string officialName)
        {
            if (string.IsNullOrEmpty(alias)) return;
            var key = alias.Trim();
            if (key.Length == 0) return;
            if (!Aliases.ContainsKey(key)) Aliases[key] = officialName;
        }

        private static string StripPrefixes(string name)
        {
            var key = name;
            if (key.StartsWith("UI_FX_BG_", StringComparison.OrdinalIgnoreCase))
            {
                return key.Substring("UI_FX_BG_".Length);
            }
            if (key.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase))
            {
                return key.Substring("UI_FX_".Length);
            }
            return key;
        }

        // ------------------------------------------------------------------ the catalogue
        private static void Build()
        {
            // ---- ash / dust / smoke: atmospheric layers behind the character ----------------
            Add(new Entry("UI_FX_BG_Ash_Black", Route.Bundle, BG,
                aliases: new[] { "ash", "ashblack" }));
            Add(new Entry("UI_FX_BG_Ash_Black_2", Route.Bundle, BG,
                aliases: new[] { "ash2", "ashblack2" }));
            Add(new Entry("UI_FX_BG_Ash_Gray", Route.Bundle, BG,
                aliases: new[] { "ashgray" }));
            Add(new Entry("UI_FX_BG_Ash_Gray_2", Route.Bundle, BG,
                aliases: new[] { "ashgray2" }));
            Add(new Entry("UI_FX_BG_Ash_Red", Route.Bundle, BG,
                aliases: new[] { "ashred", "embers" }));
            Add(new Entry("UI_FX_BG_Dust_L", Route.Bundle, BG,
                aliases: new[] { "dust" }));
            Add(new Entry("UI_FX_BG_BigDust_L", Route.Bundle, BG,
                aliases: new[] { "bigdust", "big_dust" }));
            Add(new Entry("UI_FX_BG_Mist_L", Route.Bundle, FG,
                aliases: new[] { "mist" }));
            Add(new Entry("UI_FX_BG_SandStorm_L", Route.Bundle, BG,
                aliases: new[] { "sandstorm", "sand_storm" }));

            // ---- screen masks: in front of the character, behind the dialogue ---------------
            Add(new Entry("UI_FX_BG_Binocular", Route.Bundle, FG,
                aliases: new[] { "binoculars" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Telescope", Route.Bundle, FG, oneShot: true));
            Add(new Entry("UI_FX_BG_Telescopic_Sight", Route.Bundle, FG,
                aliases: new[] { "telescopicsight", "scope", "sniper" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Telescopic_Sight_Night", Route.Bundle, FG,
                aliases: new[] { "telescopicsightnight" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Telescopic_Sight_Night_Vision", Route.Bundle, FG,
                aliases: new[] { "telescopicsightnightvision", "nightvision" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Periscopic_Sight", Route.Bundle, FG,
                aliases: new[] { "periscopicsight", "periscope" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Periscopic_Sight_Night", Route.Bundle, FG,
                aliases: new[] { "periscopicsightnight" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Periscopic_Sight_Night_Vision", Route.Bundle, FG,
                aliases: new[] { "periscopicsightnightvision" }, oneShot: true));

            Add(new Entry("UI_FX_BG_EyeClose", Route.Bundle, FG,
                aliases: new[] { "eye_close" }, oneShot: true));
            Add(new Entry("UI_FX_BG_EyeOpen", Route.Bundle, FG,
                aliases: new[] { "eye_open" }, oneShot: true));
            Add(new Entry("UI_FX_BG_TvTurnOff", Route.Bundle, FG,
                aliases: new[] { "tv_turn_off", "tvoff" }, oneShot: true));
            Add(new Entry("UI_FX_BG_TvTurnOff_Sound", Route.Bundle, FG,
                aliases: new[] { "tvoff_sound" }, oneShot: true));
            Add(new Entry("UI_FX_BG_FocusLine", Route.Bundle, FG,
                aliases: new[] { "focus_line", "focus" }, oneShot: true));

            // ---- film grain -----------------------------------------------------------------
            Add(new Entry("UI_FX_BG_Film_Grain", Route.Bundle, FG,
                aliases: new[] { "filmgrain", "grain", "film" }));
            Add(new Entry("UI_FX_BG_Film_Grain_BG", Route.Bundle, BG,
                aliases: new[] { "filmgrain_bg" }));
            Add(new Entry("UI_FX_BG_Film_Grain_notone", Route.Bundle, FG,
                aliases: new[] { "filmgrain_notone" }));
            Add(new Entry("UI_FX_BG_Film_Grain_notone_BG", Route.Bundle, FG,
                aliases: new[] { "filmgrain_notone_bg" }));

            // ---- bundle effects with independent filter fallbacks ---------------------------
            Add(new Entry("UI_FX_BG_Filter_Flashback", Route.Bundle, FG,
                aliases: new[] { "flashback", "sepia" },
                filterVerb: "sepia", filterColor: null,
                companionFilterVerb: "sepia", companionFilterIntensity: 1f));
            Add(new Entry("UI_FX_BG_Filter_Flashback_BG", Route.Bundle, BG,
                aliases: new[] { "flashback_bg", "sepia_bg" },
                filterVerb: "bg sepia", filterOnBackground: true,
                companionFilterVerb: "bg sepia", companionFilterIntensity: 1f));

            Add(new Entry("UI_FX_BG_Filter_Red", Route.Bundle, FG,
                aliases: new[] { "red" },
                filterVerb: "red"));
            Add(new Entry("UI_FX_BG_Filter_Red_BG", Route.Bundle, BG,
                aliases: new[] { "red_bg" },
                filterVerb: "bg red", filterOnBackground: true));

            Add(new Entry("UI_FX_BG_Wave_F", Route.Bundle, FG,
                aliases: new[] { "wave" },
                filterVerb: "wave"));
            Add(new Entry("UI_FX_BG_WaveShort_F", Route.Bundle, FG,
                aliases: new[] { "waveshort", "wave_short" },
                filterVerb: "waveshort", oneShot: true));
            Add(new Entry("UI_FX_BG_TvNoise", Route.Bundle, FG,
                aliases: new[] { "tv_noise", "tv" },
                filterVerb: "tvnoise"));
            Add(new Entry("UI_FX_BG_TvNoise_Sound", Route.Bundle, FG,
                aliases: new[] { "tv_noise_sound" },
                filterVerb: "tvnoise"));

            Add(new Entry("UI_FX_BG_Filter_Gray", Route.Bundle, FG,
                aliases: new[] { "gray", "grey", "filter_grey" },
                filterVerb: "gray",
                companionFilterVerb: "gray", companionFilterIntensity: 0.9f));
            Add(new Entry("UI_FX_BG_Flash", Route.Bundle, BG,
                oneShot: true, filterVerb: "flash"));
            Add(new Entry("UI_FX_BG_Flash_Sound", Route.Bundle, BG,
                oneShot: true, filterVerb: "flash"));

            // ---- fire / combat -------------------------------------------------------------
            Add(new Entry("UI_FX_BG_Fire", Route.Bundle, BG));
            Add(new Entry("UI_FX_BG_ScatterFire_1", Route.Bundle, FG,
                aliases: new[] { "scatterfire", "scatter_fire", "scatterfire1" }));
            Add(new Entry("UI_FX_BG_ScatterFire_2", Route.Bundle, FG,
                aliases: new[] { "scatterfire2" }));
            Add(new Entry("UI_FX_BG_UnderFire", Route.Bundle, FG,
                aliases: new[] { "under_fire" }));
            Add(new Entry("UI_FX_BG_UnderFire_R", Route.Bundle, FG,
                aliases: new[] { "underfireR", "under_fire_r" }));
            Add(new Entry("UI_FX_BG_Ricochet", Route.Bundle, FG, oneShot: true));
            Add(new Entry("UI_FX_BG_Ricochet_2", Route.Bundle, FG,
                aliases: new[] { "ricochet2" }, oneShot: true));
            Add(new Entry("UI_FX_BG_Fireworks_L_BGOff_01", Route.Bundle, BG,
                aliases: new[] { "fireworks", "fireworks_01", "fireworks1" }));
            Add(new Entry("UI_FX_BG_Fireworks_L_BGOff_02", Route.Bundle, BG,
                aliases: new[] { "fireworks_02", "fireworks2" }));

            // ---- weather -------------------------------------------------------------------
            Add(new Entry("UI_FX_BG_SnowStorm_Sound", Route.Bundle, FG,
                aliases: new[] { "snowstorm", "snow_storm", "blizzard" }));
            Add(new Entry("UI_FX_BG_SnowStorm2_Sound", Route.Bundle, FG,
                aliases: new[] { "snowstorm2", "snow_storm_2" }));
            Add(new Entry("UI_FX_BG_Snow_L", Route.Bundle, FG,
                aliases: new[] { "snow" }));
            Add(new Entry("UI_FX_BG_Rain_L", Route.Bundle, FG,
                aliases: new[] { "rain" }));
            Add(new Entry("UI_FX_BG_Sweetrain_L", Route.Bundle, FG,
                aliases: new[] { "sweetrain", "sweet_rain" }));
            Add(new Entry("UI_FX_BG_Sweetrain_L_Sound", Route.Bundle, FG,
                aliases: new[] { "sweetrain_sound" }));

            // ---- sparkle / blossom / heart --------------------------------------------------
            Add(new Entry("UI_FX_BG_Cherryblossom_Fly", Route.Bundle, FG,
                aliases: new[] { "cherry", "sakura", "cherryblossom" }));
            Add(new Entry("UI_FX_BG_Cherryblossom_Fly_Sound", Route.Bundle, FG,
                aliases: new[] { "cherry_sound", "sakura_sound", "cherryblossom_sound" }));
            Add(new Entry("UI_FX_BG_Love_L", Route.Bundle, BG,
                aliases: new[] { "love", "heart" }));
            Add(new Entry("UI_FX_BG_Love_L_BGOff", Route.Bundle, BG,
                aliases: new[] { "love_bgoff" }));
            Add(new Entry("UI_FX_BG_Shining_L", Route.Bundle, BG,
                aliases: new[] { "shining", "star", "sparkle" }));
            Add(new Entry("UI_FX_BG_Shining_L_BGOff", Route.Bundle, BG,
                aliases: new[] { "shining_bgoff" }));
            Add(new Entry("UI_FX_BG_GrowupLight", Route.Bundle, FG,
                aliases: new[] { "growup_light", "growup" }));
            Add(new Entry("UI_FX_BG_GrowupLight_Sound_L", Route.Bundle, FG,
                aliases: new[] { "growuplight_sound", "growup_sound" }));
            Add(new Entry("UI_FX_BG_Teleport", Route.Bundle, BG, oneShot: true));

            // ---- scroll streaks (the _0.5/_1.0/_1.5 suffix is a speed multiplier) -----------
            AddScroll("ScrollL");
            AddScroll("ScrollR");
            AddScroll("ScrollT");
            AddScroll("ScrollB");

            // ---- NGUI transitions: bridged onto ArisStudioTransition _Mode 0..5 / 100..103 ---
            AddTransition("UI_FX_CircleTransition", 0f);
            AddTransition("UI_FX_CircleTransition_In", 0f);
            AddTransition("UI_FX_CircleTransition_Out", 0f);
            AddTransition("UI_FX_HorSwipe_LtoR", 1f);
            AddTransition("UI_FX_HorSwipe_LtoR_In", 1f);
            AddTransition("UI_FX_HorSwipe_LtoR_Out", 1f);
            AddTransition("UI_FX_HorSwipe_RtoL", 2f);
            AddTransition("UI_FX_HorSwipe_RtoL_In", 2f);
            AddTransition("UI_FX_HorSwipe_RtoL_Out", 2f);
            AddTransition("UI_FX_HorSwipe_M_In", 100f);
            AddTransition("UI_FX_HorSwipe_M_Out", 101f);
            AddTransition("UI_FX_VerSwipe_BtoT", 4f);
            AddTransition("UI_FX_VerSwipe_BtoT_In", 4f);
            AddTransition("UI_FX_VerSwipe_BtoT_Out", 4f);
            AddTransition("UI_FX_VerSwipe_TtoB", 3f);
            AddTransition("UI_FX_VerSwipe_TtoB_In", 3f);
            AddTransition("UI_FX_VerSwipe_TtoB_Out", 3f);
            AddTransition("UI_FX_NoiseTransition", 5f);
            AddTransition("UI_FX_NoiseTransition_In", 5f);
            AddTransition("UI_FX_NoiseTransition_Out", 5f);
            AddTransition("UI_FX_TimePass_In", 102f);
            AddTransition("UI_FX_TimePass_Out", 103f);
        }

        private static void AddScroll(string direction)
        {
            foreach (var speed in new[] { "1.0", "0.5", "1.5" })
            {
                string[] aliases = null;
                if (speed == "1.0" && direction.StartsWith("Scroll", StringComparison.OrdinalIgnoreCase) && direction.Length > 6)
                {
                    aliases = new[] { direction, "Scroll_" + direction.Substring(6) };
                }
                Add(new Entry($"UI_FX_BG_{direction}_{speed}", Route.Bundle, BG, aliases: aliases));
            }
        }

        private static void AddTransition(string officialName, float mode)
        {
            Add(new Entry(officialName, Route.Transition, FG, transitionMode: mode));
        }

        // ------------------------------------------------------------------ lookup

        public static bool TryGet(string requested, out Entry entry)
        {
            entry = null;
            if (string.IsNullOrEmpty(requested)) return false;

            var key = requested.Trim();
            if (key.Length == 0) return false;

            if (ByOfficial.TryGetValue(key, out entry)) return true;

            if (Aliases.TryGetValue(key, out var official) && ByOfficial.TryGetValue(official, out entry))
            {
                return true;
            }

            entry = null;
            return false;
        }

        /// <summary>True when the scroll name carries a speed suffix; also returns that speed.</summary>
        public static bool TryParseScrollSpeed(string requested, out float speed)
        {
            speed = 1f;
            if (string.IsNullOrEmpty(requested)) return false;

            var key = StripPrefixes(requested.Trim());
            var under = key.LastIndexOf('_');
            if (under <= 0) return false;
            if (!key.StartsWith("Scroll", StringComparison.OrdinalIgnoreCase)) return false;

            return float.TryParse(key.Substring(under + 1),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out speed);
        }
    }
}
