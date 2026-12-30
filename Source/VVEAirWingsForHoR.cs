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
    private static MethodInfo aircraftKeyOf;
    private static Vector2 airfieldScroll;
    private static readonly ConditionalWeakTable<object, BattlePlaneRuntime> BattlePlaneModels = new();
    private static readonly ConditionalWeakTable<object, object> AppliedBattleFlights = new();
    private static readonly ConditionalWeakTable<object, BattlePlaneRuntime> FlightBattleModels = new();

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
    }

    // These are the real VVE vehicle ThingDef names. They are already listed by
    // Hearts of RimWorld's VehicleIntegration in Production > Vehicles.
    private static readonly PlaneInfo[] Planes =
    {
        new() { Key="VVE_Warbird", Name="Боевая птица", RoleName="Истребитель", Texture="Things/Vehicles/Tier2/Tier2_Warplane/Tier2_Warplane_north", Role=0, Range=18f, Power=0.90f, Research="VVE_CombatVehicles", Job="Воздушное превосходство; бой с вражескими самолётами." },
        new() { Key="VVE_Smuggler", Name="Контрабандист", RoleName="Лёгкий штурмовик", Texture="Things/Vehicles/Tier2/Tier2_Airplane/Tier2_Airplane_north", Role=1, Range=13f, Power=0.72f, CooldownTicks=120, Research="VVE_AerialVehicles", Job="Лёгкий бомбовый удар; нагрузка меньше A-20." },
        new() { Key="VVE_Mosquito", Name="Комар", RoleName="Штурмовик", Texture="Things/Vehicles/Tier2/Tier2_Helicopter/Tier2_Helicopter_north", Role=1, Range=15f, Power=0.98f, CooldownTicks=90, Research="VVE_AerialVehicles", Job="Удар сильнее, чем у Контрабандиста." },
        new() { Key="VVE_Louie", Name="Луи", RoleName="Тяжёлый штурмовик", Texture="Things/Vehicles/Tier3/Tier3_TransportHelicopter/Tier3_TransportHelicopter_north", Role=1, Range=17f, Power=1.24f, CooldownTicks=72, Research="VVE_Louie", Job="Тяжёлые бомбовые удары по наземным войскам." },
        new() { Key="VVE_Cherokee", Name="Чероки", RoleName="Дальний бомбардировщик", Texture="Things/Vehicles/Tier3/Tier3_CargoHelicopter/Tier3_CargoHelicopter_north", Role=2, Range=22f, Power=1.05f, CooldownTicks=60, Research="VVE_Cherokee", Job="Дальняя бомбардировка; дальность немного больше F-45." }
    };

    public VVEAirWingsMod(ModContentPack content) : base(content)
    {
        LongEventHandler.ExecuteWhenFinished(Install);
    }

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
            if (roleType == null || !roleType.IsEnum || aircraftKeyOf == null)
            {
                Log.Error("[VVE Air Wings] Could not resolve the original HoR PlaneRole API.");
                return;
            }

            PatchPrefix(harmony, air, "Refill", nameof(RefillPrefix), 3);
            PatchPostfix(harmony, air, "Range", nameof(AirRangePostfix), 1, typeof(float));
            PatchPostfix(harmony, air, "Power", nameof(AirPowerPostfix), 1, typeof(float));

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
                harmony.Patch(wingCard, transpiler: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(nameof(WingCardTranspiler), StaticFlags)));
            }
            else
            {
                Log.Warning("[VVE Air Wings] WingCard was not found; reducing a custom wing's size may return vehicles to the wrong stock key.");
            }

            // Link each role-only HoR battle slot to the actual VVE model stored in an air wing.
            var airBattle = FindType("HOR.AirBattle");
            PatchPostfixAny(harmony, airBattle, "Sync", nameof(AirBattleSyncPostfix), 3);
            PatchPostfixAny(harmony, airBattle, "Tick", nameof(AirBattleTickPostfix), 3);
            PatchPrefixAny(harmony, FindType("HOR.AirShow"), "Guns", nameof(WarbirdGunsPrefix), 2, typeof(void));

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
        var replacement = typeof(VVEAirWingsMod).GetMethod(nameof(StockKeyForWing), StaticFlags);
        int changed = 0;

        for (int i = 0; i < codes.Count; i++)
        {
            if ((codes[i].opcode == OpCodes.Call || codes[i].opcode == OpCodes.Callvirt) &&
                codes[i].operand is MethodInfo method && method == aircraftKeyOf)
            {
                codes.Insert(i, new CodeInstruction(OpCodes.Pop));
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_S, (byte)4));
                codes[i + 2] = new CodeInstruction(OpCodes.Call, replacement);
                i += 2;
                changed++;
            }
        }

        if (changed == 0)
            Log.Warning("[VVE Air Wings] Could not redirect the WingCard stock-key lookup.");
        return codes;
    }

    private static string StockKeyForWing(object wing)
    {
        string customKey = FirstCustomKey(Read(wing, "planes") as IDictionary);
        if (customKey != null) return customKey;
        object role = Read(wing, "role");
        return aircraftKeyOf?.Invoke(null, new[] { role }) as string;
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
                info.RoleName + " · " + info.Range.ToString("0") + " плиток");
            Widgets.Label(new Rect(card.x + 49f, card.y + 32f, card.width - 52f, 14f),
                researched ? "Запас: " + stock + " · в крыльях: " + inWings : "Нужно исследование");

            GUI.color = Color.white;
            TooltipHandler.TipRegion(card,
                info.Job + "\nДальность: " + info.Range.ToString("0") + " плиток." +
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
        var texture = ContentFinder<Texture2D>.Get(info.Texture, false);
        if (texture != null) return texture;

        var def = DefDatabase<ThingDef>.GetNamedSilentFail(info.Key);
        string path = def?.graphicData?.texPath;
        if (!string.IsNullOrEmpty(path))
        {
            texture = ContentFinder<Texture2D>.Get(path + "_north", false);
            if (texture == null) texture = ContentFinder<Texture2D>.Get(path, false);
        }
        return texture ?? BaseContent.BadTex;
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

    // A one-second shared gap lets each simulated aircraft's own rearm timer
    // determine the next strike. Native HoR planes retain their original 15 s timer.
    private static bool AirGapPrefix(ref int __result)
    {
        __result = 60;
        return false;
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

    private static void AirBattleTickPostfix(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 2) return;
            object battlefield = __args[1];
            object map = Read(battlefield, "Map");
            if (map == null) return;

            Type showType = FindType("HOR.AirShow");
            object show = GetMapComponent(map, showType);
            var flights = Read(show, "flights") as IEnumerable;
            if (flights == null) return;

            int now = Find.TickManager.TicksGame;
            foreach (var flight in flights)
            {
                if (flight == null || AppliedBattleFlights.TryGetValue(flight, out _)) continue;
                object plane = Read(flight, "plane");
                BattlePlaneRuntime runtime = null;

                if (plane != null)
                    BattlePlaneModels.TryGetValue(plane, out runtime);
                else
                {
                    // HoR's dogfight flights have no AirBattle.Plane link. Resolve the
                    // actual VVE fighter from the nation's fighter wings for this region.
                    object world = GetStaticMember(FindType("HOR.HWorld"), "W");
                    int nation = Convert.ToInt32(Read(flight, "nation"));
                    int region = Convert.ToInt32(Read(flight, "region"));
                    int role = Convert.ToInt32(Read(flight, "role"));
                    string key = PickBattleAircraft(world, nation, region, role);
                    var info = Info(key);
                    if (info != null)
                        runtime = new BattlePlaneRuntime { Info = info, CooldownTicks = info.CooldownTicks };
                }

                if (runtime != null && !FlightBattleModels.TryGetValue(flight, out _))
                    FlightBattleModels.Add(flight, runtime);

                if (runtime?.Info != null)
                {
                    object look = BuildVvePlaneLook(runtime.Info);
                    if (look != null) Write(flight, "look", look);

                    // Reduce the Warbird's ground strafe burst slightly; its strategic
                    // power factor is also 10% below a standard HoR fighter.
                    if (runtime.Info.Key == "VVE_Warbird")
                        ReduceWarbirdStrafe(flight);

                    if (plane != null)
                    {
                        Write(plane, "ready", now + runtime.CooldownTicks);
                        SetAirSideNext(show, Convert.ToInt32(Read(flight, "nation")),
                            Convert.ToBoolean(Read(flight, "mineSide")), now + runtime.CooldownTicks);
                    }
                }

                AppliedBattleFlights.Add(flight, new object());
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Battle visual/timing patch skipped: " + ex.Message);
        }
    }

    private static void SetAirSideNext(object show, int nation, bool mineSide, int nextTick)
    {
        var sides = Read(show, "sides") as IEnumerable;
        if (sides == null) return;
        foreach (var side in sides)
        {
            if (side == null) continue;
            if (Convert.ToInt32(Read(side, "nation")) != nation) continue;
            if (Convert.ToBoolean(Read(side, "mineSide")) != mineSide) continue;
            Write(side, "next", nextTick);
            return;
        }
    }

    private static object GetMapComponent(object map, Type componentType)
    {
        if (map == null || componentType == null) return null;
        try
        {
            var getter = map.GetType().GetMethods(AnyFlags).FirstOrDefault(m =>
                m.Name == "GetComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            if (getter != null) return getter.MakeGenericMethod(componentType).Invoke(map, null);
        }
        catch { }

        var components = Read(map, "components") as IEnumerable;
        return components?.Cast<object>().FirstOrDefault(x => componentType.IsInstanceOfType(x));
    }

    private static object BuildVvePlaneLook(PlaneInfo info)
    {
        try
        {
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(info.Key);
            if (def == null) return null;

            object graphic = Read(def, "graphicData");
            string basePath = Convert.ToString(Read(graphic, "texPath"));
            if (string.IsNullOrEmpty(basePath)) return null;

            string texturePath = new[] { basePath + "_north", basePath + "_North", basePath }
                .FirstOrDefault(path => ContentFinder<Texture2D>.Get(path, false) != null);
            if (texturePath == null) return null;

            var texture = ContentFinder<Texture2D>.Get(texturePath, false);
            if (texture == null || texture.height <= 0) return null;

            string maskPath = new[] { texturePath + "m", texturePath + "_m", basePath + "_m", basePath + "m" }
                .FirstOrDefault(path => ContentFinder<Texture2D>.Get(path, false) != null);

            float size = info.Role == 0 ? 17f : info.Role == 2 ? 22f : 16f;
            float aspect = (float)texture.width / texture.height;
            float width = aspect >= 1f ? size : size * aspect;
            float height = aspect >= 1f ? size / aspect : size;

            Type lookType = FindType("HOR.PlaneLook");
            if (lookType == null) return null;
            object look = Activator.CreateInstance(lookType);
            Write(look, "tex", texturePath);
            Write(look, "mask", maskPath);
            Write(look, "w", width);
            Write(look, "h", height);
            Write(look, "vve", true);
            Write(look, "plain", false);
            Write(look, "chopper", false); // The VVE north texture already represents the vehicle; avoid HoR generic rotor overlay.
            Write(look, "def", def);
            return look;
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Could not create VVE battle sprite for " + info.Key + ": " + ex.Message);
            return null;
        }
    }

    // AirShow.Guns is the dogfight-only gun loop. Skip one in ten calls
    // for Warbird flights to make its cannon fire about 10% lighter.
    private static bool WarbirdGunsPrefix(object __0, int __1)
    {
        try
        {
            if (__0 != null &&
                FlightBattleModels.TryGetValue(__0, out var runtime) &&
                runtime.Info?.Key == "VVE_Warbird")
            {
                return (__1 % 10) != 0;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Warbird dogfight gun balance skipped: " + ex.Message);
        }
        return true;
    }

    private static void ReduceWarbirdStrafe(object flight)
    {
        var drops = Read(flight, "drops") as IList;
        if (drops == null || drops.Count < 10) return;
        int targetCount = Math.Max(1, Mathf.RoundToInt(drops.Count * 0.90f));
        while (drops.Count > targetCount) drops.RemoveAt(drops.Count - 1);
    }

}
