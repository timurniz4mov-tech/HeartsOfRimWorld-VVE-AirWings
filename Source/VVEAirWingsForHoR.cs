using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace VVEAirWingsForHoR;

public sealed class VVEAirWingsMod : Mod
{
    private const string HarmonyId = "timurniz4mov.heartsofrimworld.vveairwings";
    private const BindingFlags AnyFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static Type roleType;
    private static VVEAirWingsSettings settings;
    [ThreadStatic] private static string activeVehicleAAShotKey;
    private static MethodInfo aircraftKeyOf;
    private static MethodInfo aircraftNameOf;
    private static MethodInfo aircraftIconOf;
    private static Vector2 airfieldScroll;
    [ThreadStatic] private static object currentWingCardIcon;
    [ThreadStatic] private static Queue<PlaneInfo> activeWorldMapIconQueue;
    [ThreadStatic] private static BombRunState activeBombState;
    [ThreadStatic] private static BombRunState previousBombState;
    private static readonly ConditionalWeakTable<object, BattlePlaneRuntime> BattlePlaneModels = new();
    private static readonly ConditionalWeakTable<object, object> AppliedBattleFlights = new();
    private static readonly ConditionalWeakTable<object, BattlePlaneRuntime> FlightBattleModels = new();
    private static readonly ConditionalWeakTable<object, BombRunState> BombRunModels = new();
    private static readonly ConditionalWeakTable<object, object> WarbirdGrantIssued = new();
    private static readonly ConditionalWeakTable<object, object> FactionResearchMigrated = new();
    private static readonly ConditionalWeakTable<object, VehicleAAShooterState> VehicleAAShooterTimers = new();

    private sealed class VehicleAAShooterState
    {
        public int NextAttemptTick;
    }
    // HoR.Air.Setup/Day seeds vanilla F-45/A-20/B-6 wings for every Industrial
    // faction. Normalize those wings against HoR + VVE research after each air tick.
    [ThreadStatic] private static bool suppressFactionDefaultPostfix;
    [ThreadStatic] private static PlaneInfo activeStepInfo;
    [ThreadStatic] private static PlaneInfo previousStepInfo;

    private sealed class PlaneInfo
    {
        public string Key;
        public string Name;
        public string RoleName;
        public string Texture;
        public int Role;
        public float Range;
        public float Power;
        public string Research;
        public string Job;
        public int CooldownTicks = 900;
        public float FlightSpeedFactor = 1f;
        public float BombPassSpeedFactor = 0.60f;
        public float BlastRadiusFactor = 1f;
        public float BlastDamageFactor = 1f;
    }

    // These are the real VVE vehicle ThingDef names. They are already listed by
    // Hearts of RimWorld's VehicleIntegration in Production > Vehicles.
    private static readonly PlaneInfo[] Planes =
    {
        new() { Key="VVE_Warbird", Name="Боевая птица", RoleName="Истребитель", Texture="Things/Vehicles/Tier2/Tier2_Warplane/Tier2_Warplane_north", Role=0, Range=18f, Power=0.70f, FlightSpeedFactor=0.93f, Research="VVE_CombatVehicles", Job="Истребитель; на 30% слабее F-45 и немного медленнее." },
        new() { Key="VVE_Smuggler", Name="Контрабандист", RoleName="Лёгкий штурмовик", Texture="Things/Vehicles/Tier2/Tier2_Airplane/Tier2_Airplane_north", Role=1, Range=13f, Power=0.72f, FlightSpeedFactor=0.93f, BombPassSpeedFactor=0.60f, BlastRadiusFactor=0.50f, BlastDamageFactor=0.575f, CooldownTicks=108, Research="VVE_AerialVehicles", Job="Бомбардировка: 1,8 секунды между взрывами; радиус −50%, сила −42,5%." },
        new() { Key="VVE_Mosquito", Name="Комар", RoleName="Штурмовик", Texture="Things/Vehicles/Tier2/Tier2_Helicopter/Tier2_Helicopter_north", Role=1, Range=15f, Power=0.98f, BombPassSpeedFactor=0.60f, BlastRadiusFactor=0.70f, BlastDamageFactor=0.675f, CooldownTicks=84, Research="VVE_AerialVehicles", Job="Бомбардировка: 1,4 секунды между взрывами; радиус −30%, сила −32,5%." },
        new() { Key="VVE_Louie", Name="Луи", RoleName="Тяжёлый штурмовик", Texture="Things/Vehicles/Tier3/Tier3_TransportHelicopter/Tier3_TransportHelicopter_north", Role=1, Range=17f, Power=1.24f, BombPassSpeedFactor=0.60f, BlastRadiusFactor=0.75f, BlastDamageFactor=0.775f, CooldownTicks=66, Research="VVE_Louie", Job="Бомбардировка: 1,1 секунды между взрывами; радиус −25%, сила −22,5%." },
        new() { Key="VVE_Cherokee", Name="Чероки", RoleName="Дальний бомбардировщик", Texture="Things/Vehicles/Tier3/Tier3_CargoHelicopter/Tier3_CargoHelicopter_north", Role=2, Range=22f, Power=1.05f, BombPassSpeedFactor=0.55f, BlastRadiusFactor=0.825f, BlastDamageFactor=0.875f, CooldownTicks=54, Research="VVE_Cherokee", Job="Бомбардировка: 0,9 секунды между взрывами; радиус −17,5%, сила −12,5%." }
    };

    public VVEAirWingsMod(ModContentPack content) : base(content)
    {
        settings = GetSettings<VVEAirWingsSettings>();
        LongEventHandler.ExecuteWhenFinished(Install);
    }

    public override string SettingsCategory() => "Hearts of RimWorld - VVE Air Wings";

    public override void DoSettingsWindowContents(Rect inRect)
    {
        if (settings == null) settings = GetSettings<VVEAirWingsSettings>();

        Listing_Standard listing = new Listing_Standard();
        listing.Begin(inRect);
        listing.Label("Настройки фракций и противовоздушной обороны.");
        listing.CheckboxLabeled(
            "Оригинальные стартовые технологии фракций",
            ref settings.useOriginalFactionStartingResearch,
            "Включает обычный стартовый набор исследований Hearts of RimWorld для компьютерных фракций. Выключено — действуют ограничения стартовых технологий VVE Air Wings версии 1.5.2.2.");
        listing.Gap(8f);
        listing.CheckboxLabeled(
            "ПВО машин «Удар» и «Буря»",
            ref settings.enableUdarBuryaAA,
            "Разрешает машинам VVE Tier 3 «Удар» и «Буря» стрелять по самолётам во время боя.");
        listing.End();
        settings.Write();
    }

    private static bool UseOriginalFactionStartingResearch =>
        settings != null && settings.useOriginalFactionStartingResearch;

    private static bool EnableVehicleAntiAir =>
        settings == null || settings.enableUdarBuryaAA;

    private static void Install()
    {
        try
        {
            var harmony = new Harmony(HarmonyId);
            var aircraft = FindType("HOR.Aircraft");
            var air = FindType("HOR.Air");
            var nationTab = FindType("HOR.MainTabWindow_Nation");

            if (aircraft == null || air == null || nationTab == null)
            {
                Log.Error("[VVE Air Wings] Hearts of RimWorld 1.7 types were not found. Check the mod load order.");
                return;
            }

            var roleMethod = FindMethod(aircraft, "Role", 1);
            roleType = roleMethod?.ReturnType;
            aircraftKeyOf = FindMethod(aircraft, "KeyOf", 1);
            aircraftNameOf = FindMethod(aircraft, "Name", 1);
            aircraftIconOf = FindMethod(aircraft, "Icon", 1);
            if (roleType == null || !roleType.IsEnum || aircraftKeyOf == null || aircraftIconOf == null)
            {
                Log.Error("[VVE Air Wings] Could not resolve the original HoR PlaneRole API.");
                return;
            }

            PatchPrefix(harmony, air, "Refill", nameof(RefillPrefix), 3);
            PatchPostfix(harmony, air, "Range", nameof(AirRangePostfix), 1, typeof(float));
            PatchPostfix(harmony, air, "Power", nameof(AirPowerPostfix), 1, typeof(float));
            // HoR seeds map aircraft independently of the faction research tree.
            // Filter these startup wings/stocks after Air.Day has completed Setup/Boost.
            // Gate native HoR planes at their source and also clean both fresh setup
            // and existing saves. The old Day-only cleanup allowed the stock planes
            // to be created by Setup and by the AI before the first tick completed.
            PatchPostfix(harmony, air, "Setup", nameof(AirSetupPostfix), 1, typeof(void));
            PatchPostfix(harmony, air, "Day", nameof(AirDayPostfix), 1, typeof(void));

            var airfieldView = FindMethod(nationTab, "AirfieldView", 4);
            if (airfieldView != null)
            {
                harmony.Patch(airfieldView,
                    postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(AirfieldViewPostfix), StaticFlags)),
                    transpiler: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(AirfieldViewTranspiler), StaticFlags)));
            }
            else
            {
                Log.Error("[VVE Air Wings] MainTabWindow_Nation.AirfieldView was not found.");
            }

            var wingCard = FindMethod(nationTab, "WingCard", 4);
            if (wingCard != null)
            {
                harmony.Patch(wingCard,
                    prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WingCardIconPrefix), StaticFlags)),
                    postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WingCardIconPostfix), StaticFlags)),
                    transpiler: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WingCardTranspiler), StaticFlags)));
            }
            else
            {
                Log.Warning("[VVE Air Wings] WingCard was not found; reducing a custom wing's size may return vehicles to the wrong stock key.");
            }

            // HoR builds every visual flight through AirShow.Make, then assigns the
            // real AirBattle.Plane in AirBattle.Sortie. Hook both points so the chosen
            // VVE aircraft supplies its actual native PlaneLook and its own rearm time.
            var airMap = FindType("HOR.AirMap");
            var mapWings = FindMethod(airMap, "Wings", 6);
            var mapPanel = FindMethod(airMap, "Panel", 2);
            if (mapWings != null)
            {
                harmony.Patch(mapWings,
                    prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WorldMapIconPrefix), StaticFlags)),
                    postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WorldMapIconPostfix), StaticFlags)),
                    transpiler: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WorldMapIconTranspiler), StaticFlags)));
            }
            else Log.Warning("[VVE Air Wings] AirMap.Wings was not found; world-map wing icons remain native.");
            if (mapPanel != null)
            {
                harmony.Patch(mapPanel,
                    prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WorldMapIconPrefix), StaticFlags)),
                    postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WorldMapIconPostfix), StaticFlags)),
                    transpiler: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WorldMapIconTranspiler), StaticFlags)));
            }
            else Log.Warning("[VVE Air Wings] AirMap.Panel was not found; selected-wing panel icons remain native.");

            // Country research in HoR is stored in Nation.known, not in the
            // player's local ResearchManager. Adjust each newly seeded nation
            // once, and detect when the AI actually completes Combat Vehicles.
            var horTech = FindType("HOR.Tech");
            var seedMethod = FindMethod(horTech, "Seed", 2);
            if (seedMethod != null)
            {
                harmony.Patch(seedMethod,
                    prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(TechSeedPrefix), StaticFlags)),
                    postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(TechSeedPostfix), StaticFlags)));
            }
            else Log.Warning("[VVE Air Wings] HOR.Tech.Seed was not found; starting vehicle research profile was not applied.");

            var catchUpMethod = FindMethod(horTech, "CatchUp", 2);
            if (catchUpMethod != null)
                harmony.Patch(catchUpMethod, postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(TechCatchUpPostfix), StaticFlags)));
            else Log.Warning("[VVE Air Wings] HOR.Tech.CatchUp was not found; later tech-age aircraft stock grants may be delayed.");

            var researchMethod = FindMethod(horTech, "Research", 2);
            if (researchMethod != null)
                harmony.Patch(researchMethod,
                    prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(TechResearchPrefix), StaticFlags)),
                    postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(TechResearchPostfix), StaticFlags)));
            else Log.Warning("[VVE Air Wings] HOR.Tech.Research was not found; Warbird stock will only seed for factions that start with Combat Vehicles.");

            // HoR builds the faction editor's "Known at the start" list in
            // FactionRules.Default/StartKnown. Patching Nation.known alone does not
            // change that editor or new-world faction templates.
            var factionRules = FindType("HOR.FactionRules");
            var defaultResearch = FindMethod(factionRules, "Default", 1);
            if (defaultResearch != null)
                harmony.Patch(defaultResearch, postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(FactionDefaultPostfix), StaticFlags)));
            else Log.Error("[VVE Air Wings] HOR.FactionRules.Default was not found; faction starting research will remain unchanged.");

            var startKnownResearch = FindMethod(factionRules, "StartKnown", 2);
            if (startKnownResearch != null)
                harmony.Patch(startKnownResearch, postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(FactionStartKnownPostfix), StaticFlags)));
            else Log.Error("[VVE Air Wings] HOR.FactionRules.StartKnown(string, TechLevel) was not found.");

            // HoR's native F-45/A-20/B-6 are admitted by faction tech-level rules,
            // not by Nation.known. Override that decision for aircraft keys so the
            // AI cannot regenerate modern planes until it has researched aviation.
            var factionAllows = factionRules?.GetMethods(AnyFlags).FirstOrDefault(m =>
            {
                var p = m.GetParameters();
                return m.Name == "Allows" && m.IsStatic && m.ReturnType == typeof(bool) &&
                       p.Length == 2 && p[0].ParameterType.Name == "Nation" &&
                       p[1].ParameterType == typeof(string);
            });
            if (factionAllows != null)
                harmony.Patch(factionAllows, prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(FactionAllowsPrefix), StaticFlags)));
            else Log.Warning("[VVE Air Wings] HOR.FactionRules.Allows(Nation, string) was not found; aircraft cleanup remains active, but HoR may try to regenerate native planes.");

            // Existing saves may already have seeded factions using the old defaults.
            // Migrate each live Nation once, then enforce the two aviation prerequisites
            // whenever HoR asks whether a faction knows a research project.
            var knownResearch = FindMethod(horTech, "Known", 2);
            if (knownResearch != null)
                harmony.Patch(knownResearch, prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(TechKnownPrefix), StaticFlags)));
            else Log.Warning("[VVE Air Wings] HOR.Tech.Known was not found; existing factions will only migrate on Seed/CatchUp.");

            var airBattle = FindType("HOR.AirBattle");
            var airShow = FindType("HOR.AirShow");
            PatchPrefixAny(harmony, air, "LosePlane", nameof(VehicleAALosePlanePrefix), 4, typeof(void));
            PatchPostfixAny(harmony, airShow, "Make", nameof(AirShowMakePostfix), 5);
            PatchPostfixAny(harmony, airShow, "Strike", nameof(AirShowStrikePostfix), 9);
            PatchPostfixAny(harmony, airBattle, "Sync", nameof(AirBattleSyncPostfix), 3);
            PatchPostfixAny(harmony, airBattle, "Sortie", nameof(AirBattleSortiePostfix), 2);
            PatchPrefixAny(harmony, airShow, "Guns", nameof(WarbirdGunsPrefix), 2, typeof(void));
            PatchPrefixAny(harmony, airShow, "Step", nameof(AirShowStepPrefix), 2, typeof(void));
            PatchPostfixAny(harmony, airShow, "Step", nameof(AirShowStepPostfix), 2);
            PatchPrefixAny(harmony, airShow, "Boom", nameof(AirShowBoomPrefix), 8, typeof(void));

            Log.Message("[VVE Air Wings] Installed. VVE aircraft use the native Vehicle production category; HoR's original F-45, A-20 and B-6 roles are unchanged.");
        }
        catch (Exception ex)
        {
            Log.Error("[VVE Air Wings] Initialization failed: " + ex);
        }
    }

    private static Type FindType(string name)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType(name, false);
            if (type != null) return type;
        }
        return null;
    }

    private static MethodInfo FindMethod(Type type, string name, int parameterCount)
    {
        if (type == null) return null;
        return type.GetMethods(AnyFlags).FirstOrDefault(m =>
            m.Name == name && m.GetParameters().Length == parameterCount);
    }

    private static void PatchPrefix(Harmony harmony, Type type, string name, string patchName, int parameterCount)
    {
        var target = FindMethod(type, name, parameterCount);
        if (target == null)
        {
            Log.Error("[VVE Air Wings] Required HoR method was not found: " + name);
            return;
        }
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(patchName, StaticFlags)));
    }

    private static void PatchPostfix(Harmony harmony, Type type, string name, string patchName, int parameterCount, Type returnType)
    {
        var target = type.GetMethods(AnyFlags).FirstOrDefault(m =>
            m.Name == name && m.GetParameters().Length == parameterCount && m.ReturnType == returnType);
        if (target == null)
        {
            Log.Error("[VVE Air Wings] Required HoR method was not found: " + name);
            return;
        }
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(patchName, StaticFlags)));
    }

    // The original Air.Refill normally asks for HOR_Plane_Fighter/CAS/Bomber.
    // Custom wings keep their actual VVE key in AirWing.planes, so refill that key.
    private static bool RefillPrefix(object[] __args)
    {
        try
        {
            if (UseOriginalFactionStartingResearch) return true;
            if (__args == null || __args.Length < 2) return true;
            object nation = __args[0];
            object wing = __args[1];
            var planes = Read(wing, "planes") as IDictionary;
            string key = FirstCustomKey(planes);
            if (key == null) return true;

            int most = (__args.Length > 2 && __args[2] != null) ? Convert.ToInt32(__args[2]) : 9999;
            int count = Convert.ToInt32(Read(wing, "Count"));
            int size = Convert.ToInt32(Read(wing, "size"));
            int amount = Math.Min(most, Math.Max(0, size - count));
            if (amount <= 0) return false;

            object world = GetStaticMember(FindType("HOR.HWorld"), "W");
            int baseId = Convert.ToInt32(Read(wing, "airbase"));
            object field = FindMethod(world?.GetType(), "P", 1)?.Invoke(world, new object[] { baseId });
            var air = FindType("HOR.Air");
            var capacityMethod = FindMethod(air, "Capacity", 1);
            var assignedMethod = FindMethod(air, "Assigned", 2);
            if (field != null && capacityMethod != null && assignedMethod != null)
            {
                int free = Convert.ToInt32(capacityMethod.Invoke(null, new[] { field })) -
                           Convert.ToInt32(assignedMethod.Invoke(null, new[] { world, field }));
                amount = Math.Min(amount, Math.Max(0, free));
            }
            if (amount <= 0) return false;

            int stock = Stock(nation, key);
            int take = Math.Min(amount, stock);
            if (take > 0)
            {
                AddStock(nation, key, -take);
                planes[key] = Convert.ToInt32(planes[key]) + take;
            }
            air.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("[VVE Air Wings] Refill for a VVE wing failed: " + ex);
            return false;
        }
    }

    private static void AirRangePostfix(object __0, ref float __result)
    {
        var info = Info(FirstCustomKey(Read(__0, "planes") as IDictionary));
        if (info != null) __result = info.Range;
    }

    private static void AirPowerPostfix(object __0, ref float __result)
    {
        try
        {
            var planes = Read(__0, "planes") as IDictionary;
            if (planes == null) return;

            float weighted = 0f;
            int total = 0;
            foreach (DictionaryEntry item in planes)
            {
                var info = Info(Convert.ToString(item.Key));
                int count = Convert.ToInt32(item.Value);
                if (info == null || count <= 0) continue;
                weighted += info.Power * count;
                total += count;
            }
            if (total > 0) __result *= weighted / total;
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Air power balance skipped: " + ex.Message);
        }
    }

    // Keep the base F-45/A-20/B-6 row untouched. The new VVE selector is a second,
    // horizontally scrollable row beneath it. The transpiler moves the Wings header
    // down by the same 68 px so it never overlaps the new selector.
    private static void AirfieldViewPostfix(object __instance, object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 4) return;
            var rect = (Rect)__args[0];
            object world = __args[1];
            object nation = __args[2];
            var fields = ((__args[3] as IEnumerable) ?? Array.Empty<object>()).Cast<object>().ToList();
            if (fields.Count == 0) return;

            int selectedId = Convert.ToInt32(Read(__instance, "airField") ?? -1);
            if (selectedId < 0) return; // Only show new aircraft for a selected airfield.
            object field = fields.FirstOrDefault(f => Convert.ToInt32(Read(f, "id")) == selectedId);
            if (field == null) return;

            var area = new Rect(rect.x + 12f, rect.y + 140f, rect.width - 24f, 70f);
            DrawVveAircraftRow(area, nation, world, field);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Airfield aircraft selector failed: " + ex);
        }
    }

    private static IEnumerable<CodeInstruction> AirfieldViewTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        int changed = 0;
        for (int i = 0; i < codes.Count - 1; i++)
        {
            if (codes[i].opcode == OpCodes.Ldc_R4 &&
                codes[i].operand is float value && Math.Abs(value - 60f) < 0.01f &&
                codes[i + 1].opcode == OpCodes.Add)
            {
                codes[i].operand = 128f;
                changed++;
            }
        }
        if (changed != 1)
            Log.Warning("[VVE Air Wings] AirfieldView layout pattern changed; expected one 60px post-button spacing, found " + changed + ".");
        return codes;
    }

    // The native WingCard reduces a wing by returning surplus to Aircraft.KeyOf(role).
    // Replace that lookup with the actual model key for custom VVE wings.
    private static IEnumerable<CodeInstruction> WingCardTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var stockReplacement = typeof(VVEAirWingsMod).GetMethod(nameof(StockKeyForWing), StaticFlags);
        var nameReplacement = typeof(VVEAirWingsMod).GetMethod(nameof(AircraftNameForWing), StaticFlags);
        var iconReplacement = typeof(VVEAirWingsMod).GetMethod(nameof(WingAircraftIcon), StaticFlags);
        int stockChanged = 0;
        int nameChanged = 0;
        int iconChanged = 0;

        for (int i = 0; i < codes.Count; i++)
        {
            if (!((codes[i].opcode == OpCodes.Call || codes[i].opcode == OpCodes.Callvirt) &&
                  codes[i].operand is MethodInfo method))
                continue;

            if (method == aircraftKeyOf)
            {
                codes.Insert(i, new CodeInstruction(OpCodes.Pop));
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_S, (byte)4));
                codes[i + 2] = new CodeInstruction(OpCodes.Call, stockReplacement);
                i += 2;
                stockChanged++;
            }
            else if (aircraftNameOf != null && method == aircraftNameOf)
            {
                codes.Insert(i, new CodeInstruction(OpCodes.Pop));
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_S, (byte)4));
                codes[i + 2] = new CodeInstruction(OpCodes.Call, nameReplacement);
                i += 2;
                nameChanged++;
            }
            else if (aircraftIconOf != null && method == aircraftIconOf)
            {
                codes[i].operand = iconReplacement;
                iconChanged++;
            }
        }

        if (stockChanged == 0)
            Log.Warning("[VVE Air Wings] Could not redirect the WingCard stock-key lookup.");
        if (nameChanged == 0)
            Log.Warning("[VVE Air Wings] Could not replace the WingCard aircraft name.");
        if (iconChanged == 0)
            Log.Warning("[VVE Air Wings] Could not replace the original WingCard aircraft icon.");
        return codes;
    }

    private static string StockKeyForWing(object wing)
    {
        string customKey = FirstCustomKey(Read(wing, "planes") as IDictionary);
        if (customKey != null) return customKey;
        object role = Read(wing, "role");
        return aircraftKeyOf?.Invoke(null, new[] { role }) as string;
    }

    private static string AircraftNameForWing(object wing)
    {
        string customKey = FirstCustomKey(Read(wing, "planes") as IDictionary);
        var info = Info(customKey);
        if (info != null) return info.Name;
        object role = Read(wing, "role");
        return aircraftNameOf?.Invoke(null, new[] { role }) as string ?? "Aircraft";
    }

    private static void WingCardIconPrefix(object[] __args, out object __state)
    {
        __state = currentWingCardIcon;
        currentWingCardIcon = (__args != null && __args.Length > 3) ? __args[3] : null;
    }

    private static void WingCardIconPostfix(object __state)
    {
        currentWingCardIcon = __state;
    }

    private static Texture2D WingAircraftIcon(int role)
    {
        try
        {
            var info = Info(FirstCustomKey(Read(currentWingCardIcon, "planes") as IDictionary));
            if (info != null)
            {
                Texture2D selected = LoadVehicleIcon(info);
                if (selected != null && selected != BaseContent.BadTex)
                    return selected;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] WingCard icon substitution failed: " + ex.Message);
        }
        return OriginalAircraftIcon(role);
    }

    private static Texture2D OriginalAircraftIcon(int role)
    {
        try
        {
            object enumRole = Enum.ToObject(roleType, role);
            return aircraftIconOf?.Invoke(null, new[] { enumRole }) as Texture2D ?? BaseContent.BadTex;
        }
        catch
        {
            return BaseContent.BadTex;
        }
    }

    private static IEnumerable<CodeInstruction> WorldMapIconTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var replacement = typeof(VVEAirWingsMod).GetMethod(nameof(WorldWingAircraftIcon), StaticFlags);
        int changed = 0;
        foreach (var code in codes)
        {
            if ((code.opcode == OpCodes.Call || code.opcode == OpCodes.Callvirt) &&
                code.operand is MethodInfo method && method == aircraftIconOf)
            {
                code.operand = replacement;
                changed++;
            }
        }
        if (changed == 0)
            Log.Warning("[VVE Air Wings] Could not replace Aircraft.Icon calls in an AirMap method.");
        return codes;
    }

    private static void WorldMapIconPrefix(object[] __args, MethodBase __originalMethod, out object __state)
    {
        __state = activeWorldMapIconQueue;
        try
        {
            if (__originalMethod?.Name == "Wings")
                activeWorldMapIconQueue = BuildWorldMapWingIconQueue(__args);
            else if (__originalMethod?.Name == "Panel")
                activeWorldMapIconQueue = BuildWorldMapPanelIconQueue(__args);
            else
                activeWorldMapIconQueue = new Queue<PlaneInfo>();
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Preparing world-map aircraft icons failed: " + ex.Message);
            activeWorldMapIconQueue = new Queue<PlaneInfo>();
        }
    }

    private static void WorldMapIconPostfix(object __state)
    {
        activeWorldMapIconQueue = __state as Queue<PlaneInfo>;
    }

    private static Texture2D WorldWingAircraftIcon(int role)
    {
        try
        {
            if (activeWorldMapIconQueue != null && activeWorldMapIconQueue.Count > 0)
            {
                PlaneInfo info = activeWorldMapIconQueue.Dequeue();
                if (info != null)
                {
                    Texture2D selected = LoadVehicleIcon(info);
                    if (selected != null && selected != BaseContent.BadTex)
                        return selected;
                }
                return OriginalAircraftIcon(role);
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] World-map aircraft icon substitution failed: " + ex.Message);
        }
        return OriginalAircraftIcon(role);
    }

    private static Queue<PlaneInfo> BuildWorldMapPanelIconQueue(object[] args)
    {
        var queue = new Queue<PlaneInfo>();
        if (args == null || args.Length == 0 || args[0] == null) return queue;
        object world = args[0];
        var mapType = FindType("HOR.AirMap");
        var selectedIds = (GetStaticMember(mapType, "selectedWings") as IEnumerable)
            ?.Cast<object>().Select(x => Convert.ToInt32(x)).ToList() ?? new List<int>();
        var wingMethod = FindMethod(world.GetType(), "Wing", 1);
        if (wingMethod == null) return queue;

        foreach (int id in selectedIds.Take(6))
        {
            object wing = wingMethod.Invoke(world, new object[] { id });
            if (wing != null)
                queue.Enqueue(Info(FirstCustomKey(Read(wing, "planes") as IDictionary)));
        }
        return queue;
    }

    private static Queue<PlaneInfo> BuildWorldMapWingIconQueue(object[] args)
    {
        var queue = new Queue<PlaneInfo>();
        if (args == null || args.Length < 6 || args[0] == null) return queue;

        object world = args[0];
        Vector3 facing = (Vector3)args[1];
        float alt = Convert.ToSingle(args[2]);
        if (alt > 0.7f) return queue;

        var wings = (Read(world, "airWings") as IEnumerable)?.Cast<object>().ToList();
        if (wings == null || wings.Count == 0) return queue;

        object player = Read(world, "Player");
        int me = Convert.ToInt32(Read(player, "Id"));
        var selectedIds = (GetStaticMember(FindType("HOR.AirMap"), "selectedWings") as IEnumerable)
            ?.Cast<object>().Select(Convert.ToInt32).ToHashSet() ?? new HashSet<int>();

        Type mapUi = FindType("HOR.MapUI");
        MethodInfo visibleMethod = FindMethod(mapUi, "Visible", 2);
        MethodInfo onScreenMethod = FindMethod(mapUi, "OnScreen", 1);
        Type genWorldUi = FindType("RimWorld.Planet.GenWorldUI");
        MethodInfo worldToUi = FindMethod(genWorldUi, "WorldToUIPosition", 1);
        MethodInfo positionMethod = FindMethod(world.GetType(), "Position", 1);
        MethodInfo atWarMethod = FindMethod(world.GetType(), "AtWar", 2);
        MethodInfo worldRegionOf = FindMethod(world.GetType(), "RegionOf", 1);
        MethodInfo regionMethod = FindMethod(world.GetType(), "Region", 1);
        Type airType = FindType("HOR.Air");
        MethodInfo flyingMethod = FindMethod(airType, "Flying", 2);
        MethodInfo regionOfMethod = FindMethod(airType, "RegionOf", 2);

        if (visibleMethod == null || onScreenMethod == null || worldToUi == null ||
            positionMethod == null || atWarMethod == null || worldRegionOf == null ||
            regionMethod == null || flyingMethod == null || regionOfMethod == null)
        {
            Log.Warning("[VVE Air Wings] Could not resolve all AirMap drawing helpers; preserving native map icons.");
            return queue;
        }

        float scale = alt < 0.3f ? 1f : (alt < 0.55f ? 0.85f : 0.72f);
        float cardWidth = 64f * scale;
        float cardHeight = 34f * scale;
        float offset = alt < 0.25f ? 26f : 20f;
        var usedRects = args[4] as IEnumerable;
        var visibleCounts = new Dictionary<int, int>();

        var eligible = wings.Where(g =>
        {
            int nation = Convert.ToInt32(Read(g, "nation"));
            int count = Convert.ToInt32(Read(g, "Count"));
            return (count > 0 || nation == me) &&
                   (nation == me || (Convert.ToBoolean(atWarMethod.Invoke(world, new object[] { me, nation })) && alt < 0.5f));
        }).ToList();

        var groups = eligible.GroupBy(g => new
        {
            airbase = Convert.ToInt32(Read(g, "airbase")),
            nation = Convert.ToInt32(Read(g, "nation")),
            role = Convert.ToInt32(Read(g, "role"))
        }).OrderBy(g => g.Key.role);

        foreach (var group in groups)
        {
            var list = group.ToList();
            object wing = list.OrderByDescending(g => selectedIds.Contains(Convert.ToInt32(Read(g, "id"))))
                .ThenByDescending(g => Convert.ToInt32(Read(g, "Count"))).First();

            int airbase = group.Key.airbase;
            object position = positionMethod.Invoke(world, new object[] { airbase });
            if (!(position is Vector3 worldPos) ||
                !Convert.ToBoolean(visibleMethod.Invoke(null, new object[] { worldPos, facing })))
                continue;

            Vector2 screenPos = (Vector2)worldToUi.Invoke(null, new object[] { worldPos });
            if (!Convert.ToBoolean(onScreenMethod.Invoke(null, new object[] { screenPos })))
                continue;

            int stacked = visibleCounts.TryGetValue(airbase, out var previous) ? previous : 0;
            visibleCounts[airbase] = stacked + 1;

            Rect rect = new Rect(screenPos.x + 10f + offset + 8f,
                screenPos.y - offset - 8f + stacked * (cardHeight + 3f),
                cardWidth, cardHeight);

            for (int i = 0; i < 6; i++)
            {
                bool overlap = usedRects != null && usedRects.Cast<object>().OfType<Rect>().Any(existing => existing.Overlaps(rect));
                if (!overlap) break;
                rect.y += cardHeight + 3f;
            }

            queue.Enqueue(Info(FirstCustomKey(Read(wing, "planes") as IDictionary)));

            bool selectedGroup = list.Any(g => selectedIds.Contains(Convert.ToInt32(Read(g, "id"))));
            if (!selectedGroup) continue;

            foreach (var item in list)
            {
                if (!Convert.ToBoolean(flyingMethod.Invoke(null, new[] { world, item })))
                    continue;

                int regionId = Convert.ToInt32(regionOfMethod.Invoke(null, new[] { world, item }));
                int baseRegion = Convert.ToInt32(worldRegionOf.Invoke(world, new object[] { airbase }));
                if (regionId == baseRegion) continue;

                object region = regionMethod.Invoke(world, new object[] { regionId });
                object centerObj = Read(region, "center");
                if (!(centerObj is Vector3 center) ||
                    !Convert.ToBoolean(visibleMethod.Invoke(null, new object[] { center, facing })))
                    continue;

                queue.Enqueue(Info(FirstCustomKey(Read(item, "planes") as IDictionary)));
            }
        }

        return queue;
    }

    private static void DrawVveAircraftRow(Rect area, object nation, object world, object field)
    {
        if (Event.current != null && Event.current.type == EventType.ScrollWheel && Mouse.IsOver(area))
        {
            float totalWidth = Planes.Length * 223f + 4f;
            airfieldScroll.x = Mathf.Clamp(
                airfieldScroll.x + Event.current.delta.y * 34f,
                0f,
                Mathf.Max(0f, totalWidth - area.width + 8f));
            Event.current.Use();
        }

        Widgets.DrawBoxSolid(area, new Color(0.055f, 0.075f, 0.10f, 0.98f));
        Rect viewport = new Rect(area.x + 2f, area.y + 2f, area.width - 4f, area.height - 4f);
        Rect view = new Rect(0f, 0f, Planes.Length * 223f + 4f, viewport.height - 16f);
        Widgets.BeginScrollView(viewport, ref airfieldScroll, view, true);

        for (int i = 0; i < Planes.Length; i++)
        {
            var info = Planes[i];
            float x = i * 223f + 2f;
            Rect card = new Rect(x, 1f, 215f, view.height - 2f);
            bool researched = ResearchFinished(info);
            int stock = Stock(nation, info.Key);
            int inWings = CountInWings(world, nation, info.Key);

            Widgets.DrawBoxSolid(card, researched
                ? new Color(0.12f, 0.15f, 0.19f, 1f)
                : new Color(0.09f, 0.10f, 0.12f, 1f));

            Texture2D icon = LoadVehicleIcon(info);
            GUI.color = researched ? Color.white : new Color(1f, 1f, 1f, 0.38f);
            Widgets.DrawTextureFitted(new Rect(card.x + 4f, card.y + 3f, 42f, 38f), icon, 1f);
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(card.x + 49f, card.y + 2f, card.width - 52f, 17f), info.Name);
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(card.x + 49f, card.y + 18f, card.width - 52f, 14f),
                info.RoleName + " · " + info.Range.ToString("0") + " плиток · сила " + info.Power.ToString("P0"));
            Widgets.Label(new Rect(card.x + 49f, card.y + 32f, card.width - 52f, 14f),
                researched ? "Запас: " + stock + " · в крыльях: " + inWings : "Нужно исследование");

            GUI.color = Color.white;
            TooltipHandler.TipRegion(card,
                info.Job + "\nДальность: " + info.Range.ToString("0") + " плиток." +
                "\nСила относительно штатного самолёта роли: " + info.Power.ToString("P0") +
                (info.CooldownTicks < 900 ? "\nПерезарядка между вылетами: " + (info.CooldownTicks / 60f).ToString("0.0") + " с." : "") +
                (researched ? "\nВ запасе: " + stock + "." : "\nИсследование: " + info.Research + "."));

            if (researched && Widgets.ButtonInvisible(card, true))
                CreateWing(world, nation, field, info);
        }

        Widgets.EndScrollView();
        Text.Font = GameFont.Small;
        GUI.color = Color.white;
    }

    private static Texture2D LoadVehicleIcon(PlaneInfo info)
    {
        var look = GetVvePlaneLook(info);
        string path = Convert.ToString(Read(look, "tex"));
        if (!string.IsNullOrEmpty(path))
        {
            var nativeTexture = ContentFinder<Texture2D>.Get(path, false);
            if (nativeTexture != null) return nativeTexture;
        }

        var def = DefDatabase<ThingDef>.GetNamedSilentFail(info.Key);
        string fallbackPath = def?.graphicData?.texPath;
        if (!string.IsNullOrEmpty(fallbackPath))
        {
            var texture = ContentFinder<Texture2D>.Get(fallbackPath + "_north", false);
            if (texture == null) texture = ContentFinder<Texture2D>.Get(fallbackPath, false);
            if (texture != null) return texture;
        }
        return BaseContent.BadTex;
    }

    private static void CreateWing(object world, object nation, object field, PlaneInfo info)
    {
        try
        {
            if (!ResearchFinished(info))
            {
                Messages.Message("Сначала завершите исследование " + info.Research + ".", MessageTypeDefOf.RejectInput, false);
                return;
            }

            var air = FindType("HOR.Air");
            var aircraft = FindType("HOR.Aircraft");
            var wingType = FindType("HOR.AirWing");
            var capacityMethod = FindMethod(air, "Capacity", 1);
            var assignedMethod = FindMethod(air, "Assigned", 2);
            int free = Convert.ToInt32(capacityMethod.Invoke(null, new[] { field })) -
                       Convert.ToInt32(assignedMethod.Invoke(null, new[] { world, field }));
            if (free <= 0)
            {
                Messages.Message("Аэродром заполнен. Расширьте его или освободите место.", MessageTypeDefOf.RejectInput, false);
                return;
            }

            object role = Enum.ToObject(roleType, info.Role);
            var missionMethod = FindMethod(aircraft, "Mission", 1);
            object wing = Activator.CreateInstance(wingType);

            int nextId = Convert.ToInt32(Read(world, "nextId"));
            Write(world, "nextId", nextId + 1);
            Write(wing, "id", nextId);
            Write(wing, "nation", Convert.ToInt32(Read(nation, "Id")));
            Write(wing, "airbase", Convert.ToInt32(Read(field, "id")));
            Write(wing, "region", -1);
            Write(wing, "size", Math.Min(24, free));
            Write(wing, "role", role);
            Write(wing, "mission", missionMethod.Invoke(null, new[] { role }));
            Write(wing, "name", info.Name + " Wing");

            int take = Math.Min(Math.Min(24, free), Stock(nation, info.Key));
            var planes = new Dictionary<string, int> { [info.Key] = take };
            Write(wing, "planes", planes);
            if (take > 0) AddStock(nation, info.Key, -take);

            var list = Read(world, "airWings") as IList;
            list?.Add(wing);
            air.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);

            Messages.Message(take > 0
                ? "Создано авиакрыло " + info.Name + ": " + take + " машин."
                : "Создано авиакрыло " + info.Name + ". Оно пополнится после производства машины.",
                MessageTypeDefOf.PositiveEvent, false);
        }
        catch (Exception ex)
        {
            Log.Error("[VVE Air Wings] Could not create " + info.Name + " wing: " + ex);
            Messages.Message("Не удалось сформировать авиакрыло " + info.Name + ". Проверьте Player.log.", MessageTypeDefOf.RejectInput, false);
        }
    }

    private static bool ResearchFinished(PlaneInfo info)
    {
        var research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(info.Research);
        return research != null && research.IsFinished;
    }

    private static int CountInWings(object world, object nation, string key)
    {
        try
        {
            int nationId = Convert.ToInt32(Read(nation, "Id"));
            var wings = Read(world, "airWings") as IEnumerable;
            int count = 0;
            if (wings == null) return 0;
            foreach (var wing in wings)
            {
                if (Convert.ToInt32(Read(wing, "nation")) != nationId) continue;
                var planes = Read(wing, "planes") as IDictionary;
                if (planes != null && planes.Contains(key)) count += Convert.ToInt32(planes[key]);
            }
            return count;
        }
        catch { return 0; }
    }

    private static int Stock(object nation, string key)
    {
        try
        {
            var method = nation.GetType().GetMethod("Stock", AnyFlags, null, new[] { typeof(string) }, null);
            return Convert.ToInt32(method.Invoke(nation, new object[] { key }));
        }
        catch { return 0; }
    }

    private static void AddStock(object nation, string key, int amount)
    {
        var method = nation.GetType().GetMethod("Add", AnyFlags, null, new[] { typeof(string), typeof(int) }, null);
        method.Invoke(nation, new object[] { key, amount });
    }

    private static PlaneInfo Info(string key) => Planes.FirstOrDefault(p => p.Key == key);

    private static string FirstCustomKey(IDictionary values)
    {
        if (values == null) return null;
        return values.Keys.Cast<object>().Select(Convert.ToString).FirstOrDefault(k => Info(k) != null);
    }

    private static object Read(object instance, string name)
    {
        if (instance == null) return null;
        var type = instance.GetType();
        var field = type.GetField(name, AnyFlags);
        if (field != null) return field.GetValue(instance);
        return type.GetProperty(name, AnyFlags)?.GetValue(instance);
    }

    private static object GetStaticMember(Type type, string name)
    {
        if (type == null) return null;
        return type.GetProperty(name, StaticFlags)?.GetValue(null) ??
               type.GetField(name, StaticFlags)?.GetValue(null);
    }

    private static void Write(object instance, string name, object value)
    {
        if (instance == null) return;
        var field = instance.GetType().GetField(name, AnyFlags);
        if (field != null) { field.SetValue(instance, value); return; }
        var property = instance.GetType().GetProperty(name, AnyFlags);
        if (property?.CanWrite == true) property.SetValue(instance, value);
    }

    private sealed class BattlePlaneRuntime
    {
        public PlaneInfo Info;
        public int CooldownTicks;
    }

    private sealed class BombRunState
    {
        public PlaneInfo Info;
        public int CooldownTicks;
        public float CruiseSpeed;
        public int LastDropIndex;
        public bool BombingStarted;
    }

    private static void TechSeedPrefix(object[] __args, out bool __state)
    {
        __state = true;
        try
        {
            object nation = __args != null && __args.Length > 1 ? __args[1] : null;
            __state = nation == null || Convert.ToBoolean(Read(nation, "techSeeded") ?? false);
        }
        catch { __state = true; }
    }

    private static void TechSeedPostfix(object[] __args, bool __state)
    {
        if (__state || __args == null || __args.Length < 2) return;
        try
        {
            object nation = __args[1];
            if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false) ||
                !Convert.ToBoolean(Read(nation, "techSeeded") ?? false))
                return;

            if (UseOriginalFactionStartingResearch)
                RestoreOriginalStartingResearch(nation);
            else
                ApplyStartingResearchProfile(nation);
            EnforceFactionResearchRequirements(nation, __args[0]);
            SynchronizeNationAircraftCore(nation, __args[0]);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Initial nation research profile failed: " + ex);
        }
    }

    private static void TechCatchUpPostfix(object[] __args)
    {
        try
        {
            object nation = __args != null && __args.Length > 1 ? __args[1] : null;
            if (nation != null && !Convert.ToBoolean(Read(nation, "Player") ?? false))
                SynchronizeNationAircraft(nation, __args[0]);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Warbird grant after nation tech catch-up failed: " + ex.Message);
        }
    }

    private static void TechResearchPrefix(object[] __args, out string __state)
    {
        __state = null;
        try
        {
            object nation = __args != null && __args.Length > 1 ? __args[1] : null;
            __state = Convert.ToString(Read(nation, "researching"));
        }
        catch { __state = null; }
    }

    private static void TechResearchPostfix(object[] __args, string __state)
    {
        try
        {
            if (__args == null || __args.Length < 2 || string.IsNullOrEmpty(__state)) return;
            object nation = __args[1];
            if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false)) return;
            EnforceFactionResearchRequirements(nation, __args[0]);
            SynchronizeNationAircraftCore(nation, __args[0]);
            if (__state == "VVE_CombatVehicles" && NationKnows(nation, "VVE_CombatVehicles"))
                GrantInitialWarbirdsIfReady(nation, __args[0]);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Warbird grant after completed research failed: " + ex.Message);
        }
    }

    // HoR treats factions with an unspecified FactionDef.techLevel as Industrial.
    // Mirror that rule: Industrial factions start with only Basic Vehicles; Spacer+
    // factions start with Basic and Combat Vehicles. All other VVE/HoR aviation
    // projects remain unknown and are researched through their normal prerequisites.
    // HoR TechLevel values: Industrial=4, Spacer=5, Ultra=6.
    // Ultra (and higher values normalized by HoR to Ultra) deliberately uses
    // the same starting research profile as Industrial, not the old Ultra anchors.
    private static int StartingResearchTier(int rawLevel)
    {
        if (rawLevel <= 0) return 4; // unspecified FactionDef.techLevel => Industrial
        if (rawLevel >= 6) return 4; // Ultra => Industrial starting set
        if (rawLevel >= 5) return 5; // Spacer => Basic + Combat Vehicles
        return rawLevel;
    }

    private static void FactionDefaultPostfix(object[] __args, HashSet<ResearchProjectDef> __result)
    {
        if (__result == null || suppressFactionDefaultPostfix || UseOriginalFactionStartingResearch) return;
        try
        {
            int rawLevel = (__args != null && __args.Length > 0) ? Convert.ToInt32(__args[0]) : 4;

            if (rawLevel >= 6)
            {
                // Reuse HoR's actual Industrial set rather than trying to guess
                // every non-vehicle research anchor in the much larger Ultra set.
                var type = FindType("HOR.FactionRules");
                var method = FindMethod(type, "Default", 1);
                if (method != null)
                {
                    HashSet<ResearchProjectDef> industrial = null;
                    try
                    {
                        suppressFactionDefaultPostfix = true;
                        object industrialLevel = Enum.ToObject(method.GetParameters()[0].ParameterType, 4);
                        industrial = method.Invoke(null, new[] { industrialLevel }) as HashSet<ResearchProjectDef>;
                    }
                    finally { suppressFactionDefaultPostfix = false; }

                    if (industrial != null)
                    {
                        __result.Clear();
                        __result.UnionWith(industrial);
                    }
                }
            }

            ApplyResearchProfileToSet(__result, rawLevel);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not adjust HoR default faction research: " + ex);
        }
    }

    private static void FactionStartKnownPostfix(object[] __args, HashSet<ResearchProjectDef> __result)
    {
        if (__result == null || __args == null || __args.Length < 2 ||
            UseOriginalFactionStartingResearch ||
            string.Equals(Convert.ToString(__args[0]), "player", StringComparison.Ordinal))
            return;
        try
        {
            ApplyResearchProfileToSet(__result, Convert.ToInt32(__args[1]));
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not adjust HoR faction starting research: " + ex.Message);
        }
    }

    private static void ApplyResearchProfileToSet(HashSet<ResearchProjectDef> projects, int rawLevel)
    {
        if (projects == null) return;
        int tier = StartingResearchTier(rawLevel);
        if (tier < 4) return;

        projects.RemoveWhere(r => r == null ||
            r.defName == "VVE_ComplexVehicles" ||
            r.defName == "VVE_AerialVehicles");

        EnsureResearchProject(projects, "VVE_BasicVehicles");
        if (tier == 4)
            projects.RemoveWhere(r => r != null && r.defName == "VVE_CombatVehicles");
        else
            EnsureResearchProject(projects, "VVE_CombatVehicles");

        // Military Aviation must be researched, never granted as starting knowledge.
        // Remove only its dependent aviation upgrades as well; unrelated research
        // branches remain exactly as HoR defines them.
        var aviationNames = AviationResearchBranchNames();
        projects.RemoveWhere(r => r != null && aviationNames.Contains(r.defName));
    }

    private static void EnsureResearchProject(HashSet<ResearchProjectDef> projects, string defName)
    {
        if (projects == null || projects.Any(r => r != null && r.defName == defName)) return;
        var research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(defName);
        if (research != null) projects.Add(research);
    }

    private static HashSet<string> AviationResearchBranchNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "HOR_MilitaryAviation",
            "HOR_StrategicBombing"
        };
        var all = DefDatabase<ResearchProjectDef>.AllDefsListForReading;
        bool changed;
        do
        {
            changed = false;
            foreach (var project in all)
            {
                if (project == null || names.Contains(project.defName)) continue;
                bool dependsOnAviation =
                    (project.prerequisites != null && project.prerequisites.Any(p => p != null && names.Contains(p.defName))) ||
                    (project.hiddenPrerequisites != null && project.hiddenPrerequisites.Any(p => p != null && names.Contains(p.defName)));
                if (dependsOnAviation)
                    changed |= names.Add(project.defName);
            }
        } while (changed);
        return names;
    }

    private static void RestoreOriginalStartingResearch(object nation)
    {
        if (nation == null) return;
        try
        {
            var rules = FindType("HOR.FactionRules");
            var method = rules?.GetMethods(AnyFlags).FirstOrDefault(m =>
            {
                var p = m.GetParameters();
                return m.Name == "StartKnown" && m.IsStatic && p.Length == 1 &&
                       p[0].ParameterType.Name == "Nation";
            });
            if (method == null)
            {
                Log.Warning("[VVE Air Wings] Could not find HoR FactionRules.StartKnown(Nation); original faction starting research was not restored.");
                return;
            }

            var projects = method.Invoke(null, new[] { nation }) as IEnumerable;
            var known = Read(nation, "known") as IList;
            if (projects == null || known == null) return;

            foreach (object project in projects)
            {
                string defName = Convert.ToString(Read(project, "defName"));
                if (!string.IsNullOrEmpty(defName) && !known.Contains(defName))
                    known.Add(defName);
            }

            Write(nation, "knownSet", null);
            Log.Message("[VVE Air Wings] Restored original Hearts of RimWorld starting research for " +
                        Convert.ToString(Read(nation, "Name")) + ".");
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Restoring original faction starting research failed: " + ex);
        }
    }

    private static void ApplyStartingResearchProfile(object nation)
    {
        if (nation == null) return;
        int rawLevel = NationTechLevel(nation);
        int tier = StartingResearchTier(rawLevel);
        if (tier < 4) return;

        var known = Read(nation, "known") as IList;
        if (known == null) return;

        RemoveNationResearch(known, "VVE_ComplexVehicles");
        RemoveNationResearch(known, "VVE_AerialVehicles");
        SetNationKnown(nation, "VVE_BasicVehicles", true);

        if (tier == 4)
            SetNationKnown(nation, "VVE_CombatVehicles", false);
        else
            SetNationKnown(nation, "VVE_CombatVehicles", true);

        RemoveAviationResearchFromNation(nation);
        Write(nation, "knownSet", null);
    }

    private static void RemoveNationResearch(IList known, string defName)
    {
        if (known == null) return;
        for (int i = known.Count - 1; i >= 0; i--)
            if (string.Equals(Convert.ToString(known[i]), defName, StringComparison.Ordinal))
                known.RemoveAt(i);
    }

    private static void RemoveAviationResearchFromNation(object nation)
    {
        var known = Read(nation, "known") as IList;
        if (known == null) return;
        var blocked = AviationResearchBranchNames();
        for (int i = known.Count - 1; i >= 0; i--)
        {
            string name = Convert.ToString(known[i]);
            if (name != null && blocked.Contains(name))
                known.RemoveAt(i);
        }
    }

    private static void MigrateExistingNationResearch(object nation)
    {
        if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false)) return;
        if (FactionResearchMigrated.TryGetValue(nation, out _)) return;

        // Mark before editing, so an exception cannot cause repeated list edits
        // every time HoR checks a technology during a battle or map redraw.
        FactionResearchMigrated.Add(nation, new object());
        if (UseOriginalFactionStartingResearch)
            RestoreOriginalStartingResearch(nation);
        else
            ApplyStartingResearchProfile(nation);
        object world = GetStaticMember(FindType("HOR.HWorld"), "W");
        EnforceFactionResearchRequirements(nation, world);
        SynchronizeNationAircraftCore(nation, world);
    }

    private static bool TechKnownPrefix(object[] __args, ref bool __result)
    {
        try
        {
            if (__args == null || __args.Length < 2) return true;
            object nation = __args[0];
            object project = __args[1];
            if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false) || project == null)
                return true;

            MigrateExistingNationResearch(nation);
            if (UseOriginalFactionStartingResearch) return true;
            string name = Convert.ToString(Read(project, "defName"));

            if (name == "HOR_MilitaryAviation")
            {
                bool ready = NationKnows(nation, "TransportPod") &&
                             NationKnows(nation, "VVE_CombatVehicles");
                if (!ready) { __result = false; return false; }
            }
            else if (name == "HOR_StrategicBombing")
            {
                bool ready = NationKnows(nation, "HOR_MilitaryAviation") &&
                             NationKnows(nation, "VVE_AerialVehicles");
                if (!ready) { __result = false; return false; }
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Faction research migration/check failed: " + ex.Message);
        }
        return true;
    }

    // HoR's Air.Setup gives default Fighter/CAS/Bomber wings to AI factions based
    // on faction tech level. In the previous version we only removed them after
    // Air.Day, so they could already appear on a fresh world-map screen and could
    // be re-created every day by AiDay. Filter immediately after Setup and Day.
    private static void AirSetupPostfix(object[] __args)
    {
        SynchronizeAllFactionAircraft(__args, "initial setup");
    }

    private static void AirDayPostfix(object[] __args)
    {
        SynchronizeAllFactionAircraft(__args, "daily air update");
    }

    private static void SynchronizeAllFactionAircraft(object[] __args, string reason)
    {
        try
        {
            object world = __args != null && __args.Length > 0 ? __args[0] : null;
            var nations = Read(world, "nations") as IEnumerable;
            if (world == null || nations == null) return;

            foreach (object nation in nations.Cast<object>().ToList())
            {
                if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false) ||
                    Convert.ToBoolean(Read(nation, "fallen") ?? false) ||
                    Convert.ToBoolean(Read(nation, "outlaw") ?? false))
                    continue;

                MigrateExistingNationResearch(nation);
                EnforceFactionResearchRequirements(nation, world);
                SynchronizeNationAircraftCore(nation, world);
            }
            Log.Message("[VVE Air Wings] Synchronized AI aircraft after " + reason + ".");
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not synchronize faction air forces after " + reason + ": " + ex);
        }
    }

    // This is the decisive prevention hook: HoR calls FactionRules.Allows while
    // seeding and replenishing its native planes. Research eligibility must be
    // checked here, not only by deleting planes after they have already spawned.
    private static bool FactionAllowsPrefix(object[] __args, ref bool __result)
    {
        try
        {
            if (__args == null || __args.Length < 2) return true;
            object nation = __args[0];
            string key = Convert.ToString(__args[1]);
            if (nation == null || string.IsNullOrEmpty(key) ||
                Convert.ToBoolean(Read(nation, "Player") ?? false))
                return true;

            string requiredResearch = AircraftResearch(key);
            if (string.IsNullOrEmpty(requiredResearch)) return true;

            bool researched;
            if (requiredResearch == "HOR_MilitaryAviation")
            {
                researched = NationKnows(nation, "TransportPod") &&
                             NationKnows(nation, "VVE_CombatVehicles") &&
                             NationKnows(nation, "HOR_MilitaryAviation");
            }
            else if (requiredResearch == "HOR_StrategicBombing")
            {
                researched = NationKnows(nation, "HOR_MilitaryAviation") &&
                             NationKnows(nation, "VVE_AerialVehicles") &&
                             NationKnows(nation, "HOR_StrategicBombing");
            }
            else
            {
                researched = NationKnows(nation, requiredResearch);
            }

            if (!researched)
            {
                __result = false;
                return false;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not check aircraft research for a faction: " + ex.Message);
        }
        return true;
    }

    private static void SynchronizeNationAircraft(object nation, object world)
    {
        if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false)) return;
        MigrateExistingNationResearch(nation);
        EnforceFactionResearchRequirements(nation, world);
        SynchronizeNationAircraftCore(nation, world);
    }

    private static Dictionary<string, string> NativeAircraftResearch()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var aircraft = FindType("HOR.Aircraft");
            var roles = GetStaticMember(aircraft, "Roles") as IEnumerable;
            if (roles != null)
            {
                foreach (object role in roles)
                {
                    if (role == null || aircraftKeyOf == null) continue;
                    int roleIndex = Convert.ToInt32(role);
                    string key = Convert.ToString(aircraftKeyOf.Invoke(null, new[] { role }));
                    if (string.IsNullOrEmpty(key)) continue;
                    result[key] = roleIndex >= 2 ? "HOR_StrategicBombing" : "HOR_MilitaryAviation";
                }
            }
            else
            {
                // HoR 1.7 PlaneRole order: Fighter, CAS, Bomber.
                for (int roleIndex = 0; roleIndex < 3; roleIndex++)
                {
                    object role = Enum.ToObject(roleType, roleIndex);
                    string key = Convert.ToString(aircraftKeyOf.Invoke(null, new[] { role }));
                    if (!string.IsNullOrEmpty(key))
                        result[key] = roleIndex >= 2 ? "HOR_StrategicBombing" : "HOR_MilitaryAviation";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not read HoR native aircraft keys: " + ex.Message);
        }
        return result;
    }

    private static string AircraftResearch(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;

        // These are the exact native HoR 1.7 stock keys from HOR.Aircraft.KeyOf.
        // Explicit matching avoids relying on enum reflection for the three
        // vanilla aircraft that were still appearing on faction world-map wings.
        if (key == "HOR_Plane_Fighter" || key == "HOR_Plane_CAS")
            return "HOR_MilitaryAviation";
        if (key == "HOR_Plane_Bomber")
            return "HOR_StrategicBombing";

        PlaneInfo custom = Info(key);
        if (custom != null) return custom.Research;
        var native = NativeAircraftResearch();
        return native.TryGetValue(key, out string research) ? research : null;
    }

    private static void SynchronizeNationAircraftCore(object nation, object world)
    {
        if (nation == null || world == null) return;

        try
        {
            if (UseOriginalFactionStartingResearch)
            {
                if (NationKnows(nation, "VVE_CombatVehicles"))
                {
                    GrantInitialWarbirdsIfReady(nation, world);
                    EnsureInitialWarbirdWing(world, nation);
                }
                var originalAir = FindType("HOR.Air");
                originalAir?.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
                return;
            }

            int nationId = Convert.ToInt32(Read(nation, "Id"));
            var stock = Read(nation, "stock") as IDictionary;
            if (stock != null)
            {
                foreach (string key in stock.Keys.Cast<object>().Select(x => Convert.ToString(x)).Where(x => !string.IsNullOrEmpty(x)).ToList())
                {
                    string research = AircraftResearch(key);
                    if (research != null && !NationKnows(nation, research))
                        stock.Remove(key);
                }
            }

            var wings = Read(world, "airWings") as IList;
            if (wings != null)
            {
                foreach (object wing in wings.Cast<object>().ToList())
                {
                    if (Convert.ToInt32(Read(wing, "nation")) != nationId) continue;
                    var planes = Read(wing, "planes") as IDictionary;
                    if (planes == null) continue;

                    foreach (string key in planes.Keys.Cast<object>().Select(x => Convert.ToString(x)).Where(x => !string.IsNullOrEmpty(x)).ToList())
                    {
                        string research = AircraftResearch(key);
                        if (research != null && !NationKnows(nation, research))
                            planes.Remove(key);
                    }

                    if (planes.Count == 0)
                        wings.Remove(wing);
                }
            }

            if (NationKnows(nation, "VVE_CombatVehicles"))
            {
                GrantInitialWarbirdsIfReady(nation, world);
                EnsureInitialWarbirdWing(world, nation);
            }

            var air = FindType("HOR.Air");
            air?.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not filter aircraft for " + Convert.ToString(Read(nation, "Name")) + ": " + ex);
        }
    }

    private static void EnsureInitialWarbirdWing(object world, object nation)
    {
        if (world == null || nation == null ||
            !NationKnows(nation, "VVE_CombatVehicles") ||
            CountInWings(world, nation, "VVE_Warbird") > 0)
            return;

        int stock = Stock(nation, "VVE_Warbird");
        if (stock <= 0) return;

        var provinces = Read(world, "provinces") as IEnumerable;
        int nationId = Convert.ToInt32(Read(nation, "Id"));
        object field = provinces?.Cast<object>().FirstOrDefault(p =>
            Convert.ToInt32(Read(p, "controller") ?? -1) == nationId &&
            Convert.ToInt32(Read(p, "air") ?? 0) > 0);

        if (field == null)
        {
            var pMethod = FindMethod(world.GetType(), "P", 1);
            object capital = pMethod?.Invoke(world, new[] { Read(nation, "capital") });
            if (capital != null && Convert.ToInt32(Read(capital, "controller") ?? -1) == nationId)
            {
                if (Convert.ToInt32(Read(capital, "air") ?? 0) <= 0)
                    Write(capital, "air", 1);
                field = capital;
            }
        }
        if (field == null) return;

        var air = FindType("HOR.Air");
        var aircraft = FindType("HOR.Aircraft");
        var wingType = FindType("HOR.AirWing");
        var capacityMethod = FindMethod(air, "Capacity", 1);
        var assignedMethod = FindMethod(air, "Assigned", 2);
        var missionMethod = FindMethod(aircraft, "Mission", 1);
        if (wingType == null || capacityMethod == null || assignedMethod == null || missionMethod == null)
            return;

        int assigned = Convert.ToInt32(assignedMethod.Invoke(null, new[] { world, field }));
        int free = Convert.ToInt32(capacityMethod.Invoke(null, new[] { field })) - assigned;
        int take = Math.Min(Math.Min(stock, 5), Math.Max(0, free));
        if (take <= 0) return;

        object role = Enum.ToObject(roleType, 0); // Warbird is a fighter.
        object wing = Activator.CreateInstance(wingType);
        int nextId = Convert.ToInt32(Read(world, "nextId"));
        Write(world, "nextId", nextId + 1);
        Write(wing, "id", nextId);
        Write(wing, "nation", nationId);
        Write(wing, "airbase", Convert.ToInt32(Read(field, "id")));
        Write(wing, "region", -1);
        Write(wing, "size", 24);
        Write(wing, "role", role);
        Write(wing, "mission", missionMethod.Invoke(null, new[] { role }));
        Write(wing, "name", "Боевая птица авиакрыло");
        Write(wing, "planes", new Dictionary<string, int> { ["VVE_Warbird"] = take });

        var list = Read(world, "airWings") as IList;
        list?.Add(wing);
        AddStock(nation, "VVE_Warbird", -take);
        air?.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
        Log.Message("[VVE Air Wings] Added " + take + " starting Warbird(s) to " + Convert.ToString(Read(nation, "Name")) + ".");
    }

    private static void EnforceFactionResearchRequirements(object nation, object world)
    {
        if (nation == null) return;
        if (UseOriginalFactionStartingResearch)
        {
            Write(nation, "knownSet", null);
            GrantInitialWarbirdsIfReady(nation, world);
            return;
        }

        bool militaryReady = NationKnows(nation, "TransportPod") &&
                             NationKnows(nation, "VVE_CombatVehicles");
        if (!militaryReady)
            RemoveAviationResearchFromNation(nation);
        else if (!NationKnows(nation, "VVE_AerialVehicles"))
            RemoveNationResearch(Read(nation, "known") as IList, "HOR_StrategicBombing");

        Write(nation, "knownSet", null);
        GrantInitialWarbirdsIfReady(nation, world);
    }

    private static int NationTechLevel(object nation)
    {
        try
        {
            var army = FindType("HOR.Army");
            var method = FindMethod(army, "Tech", 1);
            if (method != null)
                return Convert.ToInt32(method.Invoke(null, new[] { nation }));
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not read HoR faction tech level; defaulting to Industrial: " + ex.Message);
        }
        return 4;
    }

    private static bool NationKnows(object nation, string researchDefName)
    {
        var known = Read(nation, "known") as IList;
        return known != null && known.Contains(researchDefName);
    }

    private static void SetNationKnown(object nation, string researchDefName, bool knownValue)
    {
        var known = Read(nation, "known") as IList;
        if (known == null) return;

        bool contains = known.Contains(researchDefName);
        if (knownValue && !contains)
            known.Add(researchDefName);
        else if (!knownValue && contains)
            known.Remove(researchDefName);
    }

    // The first country in a strategy campaign to unlock Combat Vehicles receives
    // a small initial VVE fighter force. It is granted once per live nation and is
    // skipped if the country already has Warbirds in stock or in an air wing.
    private static void GrantInitialWarbirdsIfReady(object nation, object world)
    {
        if (nation == null || Convert.ToBoolean(Read(nation, "Player") ?? false) ||
            !NationKnows(nation, "VVE_CombatVehicles"))
            return;

        if (WarbirdGrantIssued.TryGetValue(nation, out _)) return;

        int existing = Stock(nation, "VVE_Warbird");
        if (world != null)
            existing += CountInWings(world, nation, "VVE_Warbird");
        if (existing > 0)
        {
            WarbirdGrantIssued.Add(nation, new object());
            return;
        }

        int count = Rand.RangeInclusive(1, 5);
        AddStock(nation, "VVE_Warbird", count);
        WarbirdGrantIssued.Add(nation, new object());
        Log.Message("[VVE Air Wings] " + Convert.ToString(Read(nation, "Name")) +
            " unlocked VVE Combat Vehicles and received " + count + " Warbirds.");
    }

    private static void PatchPostfixAny(Harmony harmony, Type type, string name, string patchName, int parameterCount)
    {
        if (type == null) { Log.Warning("[VVE Air Wings] HoR battle type missing for " + name); return; }
        var target = FindMethod(type, name, parameterCount);
        if (target == null) { Log.Warning("[VVE Air Wings] HoR battle method not found: " + name); return; }
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(patchName, StaticFlags)));
    }

    private static void PatchPrefixAny(Harmony harmony, Type type, string name, string patchName, int parameterCount, Type returnType)
    {
        if (type == null) return;
        var target = type.GetMethods(AnyFlags).FirstOrDefault(m =>
            m.Name == name && m.GetParameters().Length == parameterCount && m.ReturnType == returnType);
        if (target == null) { Log.Warning("[VVE Air Wings] HoR timing method not found: " + name); return; }
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(patchName, StaticFlags)));
    }

    // Use HoR's own Vve(name) factory. It finds the VVE VehicleDef/BuildDef,
    // north-facing texture and paint mask; constructing PlaneLook from ThingDef
    // directly fails for Vehicle Framework's custom Def types.
    private static object GetVvePlaneLook(PlaneInfo info)
    {
        if (info == null) return null;
        try
        {
            var lookType = FindType("HOR.PlaneLook");
            var factory = FindMethod(lookType, "Vve", 2);
            if (factory == null)
            {
                Log.Error("[VVE Air Wings] HoR PlaneLook.Vve(string,bool) was not found.");
                return null;
            }

            string modelName = info.Key.StartsWith("VVE_", StringComparison.Ordinal)
                ? info.Key.Substring(4)
                : info.Key;
            object look = factory.Invoke(null, new object[] { modelName, true });
            if (look == null)
            {
                Log.Error("[VVE Air Wings] HoR could not resolve the native VVE sprite for " + modelName + ".");
                return null;
            }

            // HoR's Vve factory finds the exact VVE texture and paint mask, but
            // leaves w/h unset. Use the actual vehicle graphic drawSize so each
            // aircraft keeps the proportions authored by VVE/Tier 3.
            object def = Read(look, "def");
            object graphic = Read(def, "graphicData");
            object rawSize = Read(graphic, "drawSize");
            float width = 1f;
            float height = 1f;
            if (rawSize is Vector2 drawSize && drawSize.x > 0f && drawSize.y > 0f)
            {
                float largest = Math.Max(drawSize.x, drawSize.y);
                float target = info.Role == 0 ? 17f : info.Role == 2 ? 22f : 16f;
                width = target * drawSize.x / largest;
                height = target * drawSize.y / largest;
            }
            else
            {
                object textureName = Read(look, "tex");
                var texture = ContentFinder<Texture2D>.Get(Convert.ToString(textureName), false);
                if (texture != null && texture.height > 0)
                {
                    float aspect = (float)texture.width / texture.height;
                    width = aspect >= 1f ? 16f : 16f * aspect;
                    height = aspect >= 1f ? 16f / aspect : 16f;
                }
            }

            Write(look, "w", width);
            Write(look, "h", height);
            bool helicopter = info.Key == "VVE_Mosquito" ||
                              info.Key == "VVE_Louie" ||
                              info.Key == "VVE_Cherokee";
            Write(look, "chopper", helicopter);
            return look;
        }
        catch (Exception ex)
        {
            Log.Error("[VVE Air Wings] HoR native VVE look creation failed for " + info.Key + ": " + ex);
            return null;
        }
    }

    private static void AirShowMakePostfix(object __instance, object[] __args, object __result)
    {
        try
        {
            if (__result == null || __args == null || __args.Length < 5) return;

            // Ordinary attack flights get their exact model after HoR assigns the
            // concrete AirBattle.Plane. Here only resolve dogfight passes, which
            // have no AirBattle.Plane reference at all.
            int kind = Convert.ToInt32(__args[4]);
            if (kind != 3) return; // HOR.AirShow.Kind.Pass

            object world = __args[0];
            int nation = Convert.ToInt32(__args[1]);
            int role = Convert.ToInt32(__args[2]);
            int region = Convert.ToInt32(Read(__instance, "skyRegion") ?? -1);

            string key = PickBattleAircraft(world, nation, region, role);
            PlaneInfo info = Info(key);
            if (info == null) return;

            object look = GetVvePlaneLook(info);
            if (look == null) return;
            Write(__result, "look", look);

            // Warbird is also 7% slower during a dogfight pass, not just
            // during a ground-strike sortie.
            if (info.FlightSpeedFactor < 0.999f)
                Write(__result, "speed", Convert.ToSingle(Read(__result, "speed")) * info.FlightSpeedFactor);

            FlightBattleModels.Remove(__result);
            FlightBattleModels.Add(__result, new BattlePlaneRuntime
            {
                Info = info,
                CooldownTicks = info.CooldownTicks
            });
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Dogfight aircraft visual mapping failed: " + ex);
        }
    }

    private static void AirShowStrikePostfix(object[] __args, object __result)
    {
        try
        {
            if (__result == null || !FlightBattleModels.TryGetValue(__result, out var runtime)) return;
            if (runtime.Info?.Key == "VVE_Warbird")
                ReduceWarbirdStrafe(__result);
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Warbird ground-fire balance skipped: " + ex.Message);
        }
    }

    private static void AirBattleSyncPostfix(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 3) return;
            object world = __args[0];
            object side = __args[1];
            int now = Convert.ToInt32(__args[2]);
            int nation = Convert.ToInt32(Read(side, "nation"));
            int region = Convert.ToInt32(Read(side, "region"));
            var planes = Read(side, "planes") as IEnumerable;
            if (planes == null) return;

            foreach (var plane in planes)
            {
                if (plane == null || BattlePlaneModels.TryGetValue(plane, out _)) continue;
                int role = Convert.ToInt32(Read(plane, "role"));
                string key = PickBattleAircraft(world, nation, region, role);
                var info = Info(key);
                int cooldown = info?.CooldownTicks ?? 900;
                BattlePlaneModels.Add(plane, new BattlePlaneRuntime { Info = info, CooldownTicks = cooldown });
                if (info != null) Write(plane, "ready", now + cooldown);
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] AirBattle.Sync mapping skipped: " + ex.Message);
        }
    }

    private static string PickBattleAircraft(object world, int nation, int region, int role)
    {
        var weights = new List<(string key, int count)>();
        var wings = Read(world, "airWings") as IEnumerable;
        if (wings != null)
        {
            var inRange = FindMethod(FindType("HOR.Air"), "InRange", 3);
            foreach (var wing in wings)
            {
                if (wing == null || Convert.ToInt32(Read(wing, "nation")) != nation ||
                    Convert.ToInt32(Read(wing, "role")) != role) continue;

                if (inRange != null && region >= 0)
                {
                    try
                    {
                        if (!Convert.ToBoolean(inRange.Invoke(null, new object[] { world, wing, region }))) continue;
                    }
                    catch { }
                }

                var dictionary = Read(wing, "planes") as IDictionary;
                if (dictionary == null) continue;
                foreach (DictionaryEntry item in dictionary)
                {
                    string key = Convert.ToString(item.Key);
                    int count = Math.Max(0, Convert.ToInt32(item.Value));
                    if (count == 0 || (NativeRole(key) != role && Info(key)?.Role != role)) continue;
                    weights.Add((key, count));
                }
            }
        }

        int total = weights.Sum(x => x.count);
        if (total <= 0) return NativeKey(role);
        int choice = Rand.Range(0, total);
        foreach (var item in weights)
        {
            choice -= item.count;
            if (choice < 0) return item.key;
        }
        return weights[weights.Count - 1].key;
    }

    private static int NativeRole(string key)
    {
        return key switch
        {
            "HOR_Plane_Fighter" => 0,
            "HOR_Plane_CAS" => 1,
            "HOR_Plane_Bomber" => 2,
            _ => -1
        };
    }

    private static string NativeKey(int role)
    {
        return role switch
        {
            0 => "HOR_Plane_Fighter",
            1 => "HOR_Plane_CAS",
            _ => "HOR_Plane_Bomber"
        };
    }

    private static void AirBattleSortiePostfix(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 2) return;
            object show = __args[0];
            int now = Convert.ToInt32(__args[1]);
            var flights = Read(show, "flights") as IEnumerable;
            if (flights == null) return;

            // Bind the exact VVE airframe after HoR attaches its strategic Plane.
            // The native HoR side.next (7–12 sec) remains untouched.
            foreach (var flight in flights)
            {
                if (flight == null || AppliedBattleFlights.TryGetValue(flight, out _)) continue;
                object plane = Read(flight, "plane");
                if (plane == null || !BattlePlaneModels.TryGetValue(plane, out var runtime) ||
                    runtime?.Info == null) continue;

                PlaneInfo info = runtime.Info;
                object look = GetVvePlaneLook(info);
                if (look != null) Write(flight, "look", look);

                FlightBattleModels.Remove(flight);
                FlightBattleModels.Add(flight, runtime);

                float speed = Convert.ToSingle(Read(flight, "speed"));
                if (info.FlightSpeedFactor < 0.999f)
                    speed *= info.FlightSpeedFactor;
                Write(flight, "speed", speed);

                if (info.Key == "VVE_Warbird")
                    ReduceWarbirdStrafe(flight);

                // Individual plane re-arm timing remains distinct from the native
                // side queue. The native F-45/A-20/B-6 are not patched here.
                Write(plane, "ready", now + runtime.CooldownTicks);

                int kind = Convert.ToInt32(Read(flight, "kind"));
                if ((kind == 1 || kind == 2) && info.CooldownTicks < 900)
                {
                    BombRunModels.Remove(flight);
                    BombRunModels.Add(flight, new BombRunState
                    {
                        Info = info,
                        CooldownTicks = info.CooldownTicks,
                        CruiseSpeed = speed,
                        LastDropIndex = Convert.ToInt32(Read(flight, "next"))
                    });
                }

                AppliedBattleFlights.Add(flight, new object());
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Assigning VVE model and bombing profile failed: " + ex);
        }
    }

    // AirShow.Guns is the dogfight-only gun loop. Skip three of every ten
    // gun ticks for Warbird flights to reduce cannon output by about 30%.
    private static bool WarbirdGunsPrefix(object __0, int __1)
    {
        try
        {
            if (__0 != null &&
                FlightBattleModels.TryGetValue(__0, out var runtime) &&
                runtime.Info?.Key == "VVE_Warbird")
            {
                return (__1 % 10) >= 3;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Warbird dogfight gun balance skipped: " + ex.Message);
        }
        return true;
    }

    // Udar and Burya fire once per second at each aircraft passing over their side.
    // The configured percentages are per shot; a miss leaves the flight untouched.
    private static bool TryVehicleAntiAirShot(object show, object flight, int now, PlaneInfo customInfo)
    {
        if (!EnableVehicleAntiAir || show == null || flight == null)
            return false;

        try
        {
            int kind = Convert.ToInt32(Read(flight, "kind"));
            if (kind == 4) return false; // Already crashing.

            // AirShow also creates dogfight/pass flights without a Battlefield
            // object. They still fly over the same battle map and must be targetable.
            bool mineSide = Convert.ToBoolean(Read(flight, "mineSide") ?? false);
            var sideMethod = FindMethod(show.GetType(), "Side", 1);
            if (sideMethod == null) return false;

            var defenders = sideMethod.Invoke(show, new object[] { !mineSide }) as IEnumerable;
            if (defenders == null) return false;

            string aircraftKey = customInfo?.Key;
            if (string.IsNullOrEmpty(aircraftKey))
            {
                int role = Convert.ToInt32(Read(flight, "role"));
                aircraftKey = role switch
                {
                    0 => "HOR_Plane_Fighter", // F-45
                    1 => "HOR_Plane_CAS",     // A-20
                    2 => "HOR_Plane_Bomber",  // B-6
                    _ => null
                };
            }
            if (string.IsNullOrEmpty(aircraftKey)) return false;

            bool b6DroppingBombs = IsB6BombingNow(flight, aircraftKey);
            foreach (object shooter in defenders)
            {
                if (shooter == null) continue;
                object def = Read(shooter, "def");
                string vehicleDefName = Convert.ToString(Read(def, "defName"));
                bool udar = vehicleDefName == "VVE_Udar";
                bool burya = vehicleDefName == "VVE_Burya";
                if (!udar && !burya) continue;

                VehicleAAShooterState timer = VehicleAAShooterTimers.GetValue(
                    shooter, _ => new VehicleAAShooterState());
                if (now < timer.NextAttemptTick) continue;
                timer.NextAttemptTick = now + 60; // One shot attempt per vehicle per second.

                if (!VehicleAAChance(udar ? "VVE_Udar" : "VVE_Burya",
                                    aircraftKey, out float minChance, out float maxChance))
                    continue;

                float chance = Rand.Range(minChance, maxChance) / 100f;
                // Only Burya gets the requested +7 percentage points while
                // the native B-6 is making its bombing run: base 2–5% => 9–12%.
                // Udar remains at its original 1–5% against B-6.
                if (burya && b6DroppingBombs)
                    chance = Mathf.Min(0.95f, chance + 0.07f);

                PlayVehicleAAShot(show, shooter, udar, flight, now);
                if (!Rand.Chance(chance)) continue;

                string previousKey = activeVehicleAAShotKey;
                try
                {
                    activeVehicleAAShotKey = aircraftKey;
                    var crashMethod = FindMethod(show.GetType(), "StartCrash", 1);
                    if (crashMethod == null)
                    {
                        Log.Warning("[VVE Air Wings] HoR AirShow.StartCrash(Flight) was not found; anti-air hit could not crash the aircraft.");
                        continue;
                    }

                    // This is HoR's own shot-down path: it creates the crash,
                    // updates the kill feed, records the wing loss and calls
                    // AirBattle.ShotDown. Guns() is only the aircraft's forward
                    // machine-gun attack and does not shoot down the aircraft.
                    crashMethod.Invoke(show, new[] { flight });
                }
                finally
                {
                    activeVehicleAAShotKey = previousKey;
                }

                Log.Message("[VVE Air Wings] " + (udar ? "Udar" : "Burya") +
                            " hit " + aircraftKey + " with a " +
                            (chance * 100f).ToString("0") + "% chance; HoR crash sequence started.");
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Udar/Burya anti-air attempt failed: " + ex);
        }

        return false;
    }

    private static bool VehicleAAChance(string vehicle, string aircraft, out float min, out float max)
    {
        min = max = 0f;
        bool udar = vehicle == "VVE_Udar";

        if (udar)
        {
            switch (aircraft)
            {
                case "VVE_Warbird": min = 15f; max = 20f; return true;
                case "VVE_Smuggler": min = 15f; max = 25f; return true;
                case "VVE_Mosquito": min = 15f; max = 20f; return true;
                case "VVE_Louie": min = 10f; max = 20f; return true;
                case "VVE_Cherokee": min = 15f; max = 30f; return true;
                case "HOR_Plane_Fighter":
                case "HOR_Plane_CAS": min = 5f; max = 10f; return true;
                case "HOR_Plane_Bomber": min = 1f; max = 5f; return true;
            }
        }
        else if (vehicle == "VVE_Burya")
        {
            switch (aircraft)
            {
                case "VVE_Warbird": min = 30f; max = 50f; return true;
                case "VVE_Smuggler": min = 35f; max = 60f; return true;
                case "VVE_Mosquito": min = 30f; max = 55f; return true;
                case "VVE_Louie": min = 25f; max = 55f; return true;
                case "VVE_Cherokee": min = 35f; max = 65f; return true;
                case "HOR_Plane_Fighter":
                case "HOR_Plane_CAS": min = 10f; max = 15f; return true;
                case "HOR_Plane_Bomber": min = 2f; max = 5f; return true;
            }
        }

        return false;
    }

    private static bool IsB6BombingNow(object flight, string aircraftKey)
    {
        if (aircraftKey != "HOR_Plane_Bomber" ||
            Convert.ToInt32(Read(flight, "kind")) != 2)
            return false;

        var drops = Read(flight, "drops") as IList;
        int next = Convert.ToInt32(Read(flight, "next") ?? 0);
        if (drops == null || next < 0 || next >= drops.Count) return false;

        try
        {
            Vector3 pos = (Vector3)Read(flight, "pos");
            Vector3 dir = (Vector3)Read(flight, "dir");
            Vector3 nextDrop = (Vector3)drops[next];
            return Vector3.Dot(nextDrop - pos, dir) <= 45f;
        }
        catch
        {
            return false;
        }
    }

    private static void PlayVehicleAAShot(object show, object shooter, bool udar, object flight, int now)
    {
        try
        {
            string soundName = udar ? "VVE_Shot_MortarCannonSound" : "RocketswarmLauncher_Fire";
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(soundName);
            if (sound == null)
                sound = GetStaticMember(show.GetType(), "FlakBang") as SoundDef;

            object position = Read(shooter, "Position");
            var play = FindMethod(show.GetType(), "Play", 3);
            if (sound != null && position is IntVec3 cell && play != null)
                play.Invoke(show, new object[] { sound, cell, 0.75f });
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not play Udar/Burya anti-air sound: " + ex.Message);
        }

        // Use AirShow's native tracer renderer so the AA shot is visible on the
        // battle map, not just audible. HoR keeps tracers for four ticks.
        try
        {
            var tracers = Read(show, "tracers") as IList;
            if (tracers != null && flight != null)
            {
                Vector3 from;
                object drawPos = Read(shooter, "DrawPos");
                if (drawPos is Vector3 positionVector)
                    from = positionVector;
                else
                    from = ((Thing)shooter).Position.ToVector3Shifted();

                Vector3 to = (Vector3)Read(flight, "pos");
                tracers.Add(new ValueTuple<Vector3, Vector3, int>(from, to, now));
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not draw Udar/Burya anti-air tracer: " + ex.Message);
        }
    }

    // HoR normally removes a random plane from the first wing with the same role.
    // For a VVE aircraft, remove the exact model that was actually shot down.
    private static bool VehicleAALosePlanePrefix(object[] __args)
    {
        string exactAircraft = activeVehicleAAShotKey;
        if (string.IsNullOrEmpty(exactAircraft) ||
            !exactAircraft.StartsWith("VVE_", StringComparison.Ordinal))
            return true;

        try
        {
            if (__args == null || __args.Length < 4) return true;
            object world = __args[0];
            int nation = Convert.ToInt32(__args[1]);
            int region = Convert.ToInt32(__args[2]);
            int role = Convert.ToInt32(__args[3]);

            var airType = FindType("HOR.Air");
            var overMethod = FindMethod(airType, "Over", 2);
            var friendsMethod = FindMethod(airType, "Friends", 3);
            if (world == null || overMethod == null || friendsMethod == null) return true;

            var wings = overMethod.Invoke(null, new object[] { world, region }) as IEnumerable;
            if (wings == null) return false;

            var candidates = new List<object>();
            foreach (object wing in wings)
            {
                if (wing == null ||
                    Convert.ToInt32(Read(wing, "role")) != role ||
                    Convert.ToInt32(Read(wing, "Count") ?? 0) <= 0)
                    continue;

                int wingNation = Convert.ToInt32(Read(wing, "nation"));
                bool friends = Convert.ToBoolean(friendsMethod.Invoke(null,
                    new object[] { world, wingNation, nation }));
                if (!friends) continue;

                var planes = Read(wing, "planes") as IDictionary;
                if (planes != null && planes.Contains(exactAircraft) &&
                    Convert.ToInt32(planes[exactAircraft]) > 0)
                    candidates.Add(wing);
            }

            object selected = candidates
                .OrderByDescending(w => Convert.ToInt32(Read(w, "nation")) == nation)
                .ThenByDescending(w => Convert.ToInt32(Read(w, "Count") ?? 0))
                .FirstOrDefault();

            if (selected == null) return false;

            var selectedPlanes = Read(selected, "planes") as IDictionary;
            int remaining = Convert.ToInt32(selectedPlanes[exactAircraft]) - 1;
            if (remaining <= 0) selectedPlanes.Remove(exactAircraft);
            else selectedPlanes[exactAircraft] = remaining;

            Write(selected, "losses", Convert.ToInt32(Read(selected, "losses") ?? 0) + 1);

            object player = Read(world, "Player");
            if (player != null)
            {
                int playerId = Convert.ToInt32(Read(player, "Id"));
                int wingNation = Convert.ToInt32(Read(selected, "nation"));
                if (wingNation == playerId)
                    IncrementStaticInt(airType, "lostToday");
                else
                {
                    var atWar = FindMethod(world.GetType(), "AtWar", 2);
                    if (atWar != null && Convert.ToBoolean(atWar.Invoke(world, new object[] { wingNation, playerId })))
                        IncrementStaticInt(airType, "killedToday");
                }
            }

            airType?.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
            return false;
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Exact VVE aircraft loss handling failed: " + ex);
            return true;
        }
    }

    private static void IncrementStaticInt(Type type, string fieldName)
    {
        var field = type?.GetField(fieldName, StaticFlags);
        if (field == null) return;
        field.SetValue(null, Convert.ToInt32(field.GetValue(null)) + 1);
    }

    // Bombing drops in native HoR are emitted in a while-loop as soon as the
    // plane crosses all drop points. Pause the aircraft after each single drop
    // so the next bomb is released only after that model's configured interval.
    // The original HoR Step releases all crossed bombs in the same tick.
    // Queue each VVE impact at its model-specific interval while the aircraft
    // continues moving at 60% speed (55% for Cherokee) during the bomb pass.
    private static bool AirShowStepPrefix(object __instance, object __0, int __1)
    {
        previousStepInfo = activeStepInfo;
        previousBombState = activeBombState;
        activeStepInfo = null;
        activeBombState = null;

        if (__0 == null) return true;

        if (FlightBattleModels.TryGetValue(__0, out var flightModel))
            activeStepInfo = flightModel.Info;

        if (TryVehicleAntiAirShot(__instance, __0, __1, activeStepInfo))
            return false;

        if (!BombRunModels.TryGetValue(__0, out var state) || state?.Info == null)
            return true;

        activeBombState = state;

        int kind = Convert.ToInt32(Read(__0, "kind"));
        var drops = Read(__0, "drops") as IList;
        if ((kind != 1 && kind != 2) || drops == null)
        {
            Write(__0, "speed", state.CruiseSpeed);
            return true;
        }

        int next = Convert.ToInt32(Read(__0, "next"));
        if (!state.BombingStarted && next < drops.Count)
        {
            Vector3 pos = (Vector3)Read(__0, "pos");
            Vector3 dir = (Vector3)Read(__0, "dir");
            Vector3 nextDrop = (Vector3)drops[next];
            if (Vector3.Dot(nextDrop - pos, dir) <= 45f)
                state.BombingStarted = true;
        }

        bool onBombPass = state.BombingStarted && next < drops.Count;
        Write(__0, "speed", onBombPass
            ? state.CruiseSpeed * state.Info.BombPassSpeedFactor
            : state.CruiseSpeed);
        return true;
    }

    private static void AirShowStepPostfix(object __instance, object __0, int __1)
    {
        try
        {
            if (__0 != null && BombRunModels.TryGetValue(__0, out var state))
            {
                int currentNext = Convert.ToInt32(Read(__0, "next"));
                state.LastDropIndex = currentNext;
                var drops = Read(__0, "drops") as IList;
                if (drops != null && currentNext >= drops.Count)
                    Write(__0, "speed", state.CruiseSpeed);
                else if (state.BombingStarted)
                    Write(__0, "speed", state.CruiseSpeed * state.Info.BombPassSpeedFactor);
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Bombing-pass speed update skipped: " + ex.Message);
        }
        finally
        {
            activeStepInfo = previousStepInfo;
            previousStepInfo = null;
            activeBombState = previousBombState;
            previousBombState = null;
        }
    }

    private static void AirShowBoomPrefix(
        object __instance,
        IntVec3 __0,
        ref float __1,
        ref int __2,
        ref float __3,
        object __4,
        ref string __5,
        ref string __6,
        int __7)
    {
        try
        {
            // Explode immediately at the actual drop cell while the plane is
            // crossing the target. Never save a delayed impact to detonate after
            // the aircraft has left the map.
            PlaneInfo info = activeBombState?.Info ?? activeStepInfo;
            if (info == null || info.CooldownTicks >= 900) return;

            __1 *= info.BlastRadiusFactor;
            __2 = Math.Max(1, Mathf.RoundToInt(__2 * info.BlastDamageFactor));
            __5 = info.Name;
            __6 = "Bombs";
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Immediate VVE bomb blast scaling skipped: " + ex.Message);
        }
    }

    private static void ReduceWarbirdStrafe(object flight)
    {
        var drops = Read(flight, "drops") as IList;
        if (drops == null || drops.Count < 10) return;
        int targetCount = Math.Max(1, Mathf.RoundToInt(drops.Count * 0.70f));
        while (drops.Count > targetCount) drops.RemoveAt(drops.Count - 1);
    }

}
