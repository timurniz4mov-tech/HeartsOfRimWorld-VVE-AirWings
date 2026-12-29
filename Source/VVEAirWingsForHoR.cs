using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using RimWorld;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace VVEAirWingsForHoR;

public sealed class VVEAirWingsMod : Mod
{
    private const string HarmonyId = "timurniz4mov.heartsofrimworld.vveairwings";
    private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AnyFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static Type roleType;
    private static int prefixId;
    private static Vector2 topStripScroll;
    private static Vector2 airfieldStripScroll;

    private sealed class PlaneInfo
    {
        public string Key;
        public string Name;
        public string RoleName;
        public string Texture;
        public int Role;
        public float Range;
        public float Cost;
        public float Power;
        public string BuildableDef;
        public string Job;
    }

    private static readonly PlaneInfo[] Planes =
    {
        new() { Key="HOR_Plane_Warbird", Name="Боевая птица", RoleName="Истребитель", Texture="Things/Vehicles/Tier2/Tier2_Warplane/Tier2_Warplane_north", Role=0, Range=20f, Cost=8.5f, Power=0.92f, BuildableDef="VVE_Warbird_Blueprint", Job="Воздушное превосходство; бой с вражескими самолётами." },
        new() { Key="HOR_Plane_Smuggler", Name="Контрабандист", RoleName="Лёгкий штурмовик", Texture="Things/Vehicles/Tier2/Tier2_Airplane/Tier2_Airplane_north", Role=1, Range=13f, Cost=7.5f, Power=0.72f, BuildableDef="VVE_Smuggler_Blueprint", Job="Лёгкая бомбовая поддержка; нагрузка меньше A-20." },
        new() { Key="HOR_Plane_Mosquito", Name="Комар", RoleName="Штурмовик", Texture="Things/Vehicles/Tier2/Tier2_Helicopter/Tier2_Helicopter_north", Role=1, Range=15f, Cost=10.5f, Power=0.98f, BuildableDef="VVE_Mosquito_Blueprint", Job="Усиленная бомбовая поддержка." },
        new() { Key="HOR_Plane_Louie", Name="Луи", RoleName="Тяжёлый штурмовик", Texture="Things/Vehicles/Tier3/Tier3_TransportHelicopter/Tier3_TransportHelicopter_north", Role=1, Range=17f, Cost=13.5f, Power=1.24f, BuildableDef="VVE_Louie_Blueprint", Job="Тяжёлые бомбовые удары по войскам." },
        new() { Key="HOR_Plane_Cherokee", Name="Чероки", RoleName="Дальний бомбардировщик", Texture="Things/Vehicles/Tier3/Tier3_CargoHelicopter/Tier3_CargoHelicopter_north", Role=2, Range=22f, Cost=19f, Power=1.05f, BuildableDef="VVE_Cherokee_Blueprint", Job="Дальняя бомбардировка; дальность немного больше F-45." }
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
            var productionDialog = FindType("HOR.Dialog_ProductionMenu");
            if (aircraft == null || air == null || nationTab == null)
            {
                Log.Error("[VVE Air Wings] Hearts of RimWorld 1.7 API was not found. Check the load order.");
                return;
            }

            var roleMethod = FindMethod(aircraft, "Role", 1);
            roleType = roleMethod?.ReturnType;
            if (roleType == null || !roleType.IsEnum)
            {
                Log.Error("[VVE Air Wings] HoR PlaneRole enum could not be read.");
                return;
            }

            PatchCatalog(harmony, aircraft);
            PatchDynamicPrefix(harmony, aircraft, "Role", "Role");
            PatchDynamicPrefix(harmony, aircraft, "Cost", "Cost");
            PatchDynamicPrefix(harmony, aircraft, "Quality", "Quality");
            PatchDynamicPrefix(harmony, aircraft, "Researched", "Researched");

            PatchPrefix(harmony, air, "Refill", nameof(RefillPrefix), 3);
            PatchPostfix(harmony, air, "Range", nameof(AirRangePostfix), 1, typeof(float));
            PatchPostfix(harmony, air, "Power", nameof(AirPowerPostfix), 1, typeof(float));

            PatchPrefix(harmony, nationTab, "ItemIcon", nameof(ItemIconPrefix), 2);
            PatchPostfix(harmony, nationTab, "AirTabUI", nameof(AirTabUiPostfix), 3);
            PatchPostfix(harmony, nationTab, "AirfieldView", nameof(AirfieldViewPostfix), 4);

            if (productionDialog != null)
                PatchPostfix(harmony, productionDialog, "Stats", nameof(ProductionStatsPostfix), 1, typeof(float[]));

            Log.Message("[VVE Air Wings] Installed: five aircraft in production, five horizontally scrollable airfield choices. The original three HoR combat roles remain unchanged.");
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

    private static MethodInfo FindMethod(Type type, string name, int count)
    {
        if (type == null) return null;
        return type.GetMethods(AnyFlags).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
    }

    private static void PatchCatalog(Harmony harmony, Type aircraft)
    {
        var property = aircraft.GetProperty("Catalog", StaticFlags);
        var getter = property?.GetGetMethod(true);
        if (getter == null)
        {
            Log.Error("[VVE Air Wings] Aircraft.Catalog getter not found.");
            return;
        }
        var postfix = typeof(VVEAirWingsMod).GetMethod(nameof(CatalogPostfix), StaticFlags);
        harmony.Patch(getter, postfix: new HarmonyMethod(postfix));
    }

    private static void CatalogPostfix(ref List<ThingDef> __result)
    {
        var result = new List<ThingDef>(Planes.Length);
        foreach (var plane in Planes)
        {
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(plane.Key);
            if (def != null) result.Add(def);
            else Log.Error("[VVE Air Wings] Production ThingDef missing: " + plane.Key);
        }
        __result = result;
    }

    private static void PatchDynamicPrefix(Harmony harmony, Type type, string methodName, string bridgeKey)
    {
        var target = FindMethod(type, methodName, 1);
        if (target == null || !target.IsStatic || target.ReturnType == typeof(void))
        {
            Log.Warning("[VVE Air Wings] HoR method not found: " + methodName);
            return;
        }
        harmony.Patch(target, prefix: new HarmonyMethod(CreatePrefix(target, bridgeKey)));
    }

    private static DynamicMethod CreatePrefix(MethodInfo target, string key)
    {
        var parameters = target.GetParameters();
        var signature = parameters.Select(p => p.ParameterType).Concat(new[] { target.ReturnType.MakeByRefType() }).ToArray();
        var method = new DynamicMethod("VVEAirWings_" + key + "_" + (++prefixId), typeof(bool), signature, typeof(VVEAirWingsMod).Module, true);
        var il = method.GetILGenerator();
        var args = il.DeclareLocal(typeof(object[]));
        var result = il.DeclareLocal(typeof(object));

        il.Emit(OpCodes.Ldc_I4, parameters.Length);
        il.Emit(OpCodes.Newarr, typeof(object));
        il.Emit(OpCodes.Stloc, args);

        for (int i = 0; i < parameters.Length; i++)
        {
            il.Emit(OpCodes.Ldloc, args);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldarg, i);
            if (parameters[i].ParameterType.IsValueType) il.Emit(OpCodes.Box, parameters[i].ParameterType);
            il.Emit(OpCodes.Stelem_Ref);
        }

        il.Emit(OpCodes.Ldstr, key);
        il.Emit(OpCodes.Ldloc, args);
        il.Emit(OpCodes.Ldloca, result);
        il.Emit(OpCodes.Call, typeof(VVEAirWingsMod).GetMethod(nameof(BridgePrefix), StaticFlags));

        var original = il.DefineLabel();
        il.Emit(OpCodes.Brfalse, original);
        il.Emit(OpCodes.Ldarg, parameters.Length);
        il.Emit(OpCodes.Ldloc, result);
        if (target.ReturnType.IsValueType)
        {
            il.Emit(OpCodes.Unbox_Any, target.ReturnType);
            il.Emit(OpCodes.Stobj, target.ReturnType);
        }
        else
        {
            il.Emit(OpCodes.Castclass, target.ReturnType);
            il.Emit(OpCodes.Stind_Ref);
        }
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(original);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        return method;
    }

    private static bool BridgePrefix(string key, object[] args, ref object result)
    {
        try
        {
            string planeKey = Convert.ToString(args[0]);
            var info = Info(planeKey);
            if (info == null) return false;

            switch (key)
            {
                case "Role":
                    result = Enum.ToObject(roleType, info.Role);
                    return true;
                case "Cost":
                    result = info.Cost;
                    return true;
                case "Quality":
                    result = info.Power;
                    return true;
                case "Researched":
                    result = VveResearchFinished(info);
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] " + key + " patch skipped: " + ex.Message);
            return false;
        }
    }

    private static bool VveResearchFinished(PlaneInfo info)
    {
        var buildable = DefDatabase<ThingDef>.GetNamedSilentFail(info.BuildableDef);
        var requirements = buildable?.researchPrerequisites;
        if (requirements == null || requirements.Count == 0) return true;
        return requirements.Where(r => r != null).All(r => r.IsFinished);
    }

    private static void PatchPrefix(Harmony harmony, Type type, string name, string patch, int count)
    {
        var target = FindMethod(type, name, count);
        if (target == null) { Log.Warning("[VVE Air Wings] Prefix target not found: " + type.FullName + "." + name); return; }
        var method = typeof(VVEAirWingsMod).GetMethod(patch, StaticFlags);
        harmony.Patch(target, prefix: new HarmonyMethod(method));
    }

    private static void PatchPostfix(Harmony harmony, Type type, string name, string patch, int count, Type returnType = null)
    {
        if (type == null) return;
        var target = type.GetMethods(AnyFlags).FirstOrDefault(m =>
            m.Name == name && m.GetParameters().Length == count &&
            (returnType == null || m.ReturnType == returnType));
        if (target == null) { Log.Warning("[VVE Air Wings] Postfix target not found: " + type.FullName + "." + name); return; }
        var method = typeof(VVEAirWingsMod).GetMethod(patch, StaticFlags);
        harmony.Patch(target, postfix: new HarmonyMethod(method));
    }

    private static void PatchPostfix(Harmony harmony, Type type, string name, string patch, int count)
    {
        PatchPostfix(harmony, type, name, patch, count, null);
    }

    private static bool RefillPrefix(object[] __args)
    {
        try
        {
            object nation = __args[0];
            object wing = __args[1];
            var planes = Read(wing, "planes") as IDictionary;
            if (planes == null) return true;
            var key = planes.Keys.Cast<object>().Select(Convert.ToString).FirstOrDefault(IsCustomKey);
            if (key == null) return true;

            int most = (__args.Length > 2) ? Convert.ToInt32(__args[2]) : 9999;
            int count = Convert.ToInt32(Read(wing, "Count"));
            int size = Convert.ToInt32(Read(wing, "size"));
            int amount = Math.Min(most, size - count);
            if (amount <= 0) return false;

            object world = GetStaticMember(FindType("HOR.HWorld"), "W");
            int baseId = Convert.ToInt32(Read(wing, "airbase"));
            object field = FindMethod(world.GetType(), "P", 1)?.Invoke(world, new object[] { baseId });
            var air = FindType("HOR.Air");
            var capacity = FindMethod(air, "Capacity", 1)?.Invoke(null, new[] { field });
            var assigned = FindMethod(air, "Assigned", 2)?.Invoke(null, new[] { world, field });
            if (capacity != null && assigned != null)
                amount = Math.Min(amount, Convert.ToInt32(capacity) - Convert.ToInt32(assigned));
            if (amount <= 0) return false;

            int stock = Convert.ToInt32(nation.GetType().GetMethod("Stock", AnyFlags, null, new[] { typeof(string) }, null).Invoke(nation, new object[] { key }));
            int take = Math.Min(amount, stock);
            if (take > 0)
            {
                nation.GetType().GetMethod("Add", AnyFlags, null, new[] { typeof(string), typeof(int) }, null).Invoke(nation, new object[] { key, -take });
                planes[key] = Convert.ToInt32(planes[key]) + take;
            }
            air.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
            return false;
        }
        catch (Exception ex)
        {
            Log.Warning("[VVE Air Wings] Custom aircraft refill failed; original refill will run. " + ex.Message);
            return true;
        }
    }

    private static void AirRangePostfix(object __0, ref float __result)
    {
        var key = FirstCustomKey(Read(__0, "planes"));
        var info = Info(key);
        if (info != null) __result = info.Range;
    }

    private static void AirPowerPostfix(object __0, ref float __result)
    {
        try
        {
            var planes = Read(__0, "planes") as IDictionary;
            if (planes == null || planes.Count == 0) return;
            float weighted = 0f;
            float total = 0f;
            foreach (DictionaryEntry item in planes)
            {
                var info = Info(Convert.ToString(item.Key));
                int count = Convert.ToInt32(item.Value);
                if (info == null || count <= 0) continue;
                weighted += info.Power * count;
                total += count;
            }
            if (total > 0f) __result *= weighted / total;
        }
        catch (Exception ex) { Log.Warning("[VVE Air Wings] Aircraft power balance skipped: " + ex.Message); }
    }

    private static void ProductionStatsPostfix(object[] __args, ref float[] __result)
    {
        if (__result == null || __args.Length == 0) return;
        var info = Info(Convert.ToString(__args[0]));
        if (info != null && __result.Length > 3) __result[3] = info.Range;
    }

    private static bool ItemIconPrefix(Rect __0, string __1)
    {
        var info = Info(__1);
        if (info == null) return true;
        var texture = ContentFinder<Texture2D>.Get(info.Texture, false);
        if (texture == null) texture = ContentFinder<Texture2D>.Get(info.Texture.Replace("_north", ""), false);
        Widgets.DrawTextureFitted(__0, texture ?? BaseContent.BadTex, 1f);
        return false;
    }

    private static void AirTabUiPostfix(Rect __0, object __1, object __2)
    {
        try
        {
            var nation = __2;
            var world = __1;
            var area = new Rect(__0.x, __0.y, __0.width, 66f);
            DrawAircraftStrip(area, nation, world, ref topStripScroll, false, null, null);
        }
        catch (Exception ex) { Log.Warning("[VVE Air Wings] Aviation strip UI skipped: " + ex.Message); }
    }

    private static void AirfieldViewPostfix(object __instance, object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 4) return;
            var r = (Rect)__args[0];
            object world = __args[1];
            object nation = __args[2];
            var fields = ((__args[3] as IEnumerable) ?? Array.Empty<object>()).Cast<object>().ToList();
            if (fields.Count == 0) return;

            int selectedId = Read(__instance, "airField") is int value ? value : -1;
            object field = fields.FirstOrDefault(x => Convert.ToInt32(Read(x, "id")) == selectedId) ?? fields.First();
            if (field == null) return;

            var area = new Rect(r.x + 12f, r.y + 82f, r.width - 24f, 70f);
            DrawAircraftStrip(area, nation, world, ref airfieldStripScroll, true, field, null);
        }
        catch (Exception ex) { Log.Warning("[VVE Air Wings] Airfield picker UI skipped: " + ex.Message); }
    }

    private static void DrawAircraftStrip(Rect area, object nation, object world, ref Vector2 scroll, bool makeWing, object field, object unused)
    {
        if (Event.current != null && Event.current.type == EventType.ScrollWheel && Mouse.IsOver(area))
        {
            float total = Planes.Length * 258f + 8f;
            scroll.x = Mathf.Clamp(scroll.x + Event.current.delta.y * 32f, 0f, Mathf.Max(0f, total - area.width));
            Event.current.Use();
        }

        Widgets.DrawBoxSolid(area, new Color(0.055f, 0.075f, 0.10f, 0.98f));
        Rect viewport = new Rect(area.x + 3f, area.y + 3f, area.width - 6f, area.height - 6f);
        Rect view = new Rect(0f, 0f, Planes.Length * 258f + 4f, viewport.height - 16f);
        Widgets.BeginScrollView(viewport, ref scroll, view, true);

        for (int i = 0; i < Planes.Length; i++)
        {
            var info = Planes[i];
            Rect card = new Rect(i * 258f + 2f, 1f, 250f, view.height - 3f);
            Widgets.DrawBoxSolid(card, new Color(0.12f, 0.15f, 0.19f, 1f));
            var icon = ContentFinder<Texture2D>.Get(info.Texture, false) ?? BaseContent.BadTex;
            Widgets.DrawTextureFitted(new Rect(card.x + 5f, card.y + 4f, 48f, 44f), icon, 1f);
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(card.x + 58f, card.y + 3f, card.width - 62f, 22f), info.Name);
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(card.x + 58f, card.y + 23f, card.width - 62f, 18f), info.RoleName + " · " + info.Range.ToString("0") + " плиток");
            if (makeWing)
            {
                int stock = Stock(nation, info.Key);
                Widgets.Label(new Rect(card.x + 58f, card.y + 40f, card.width - 62f, 17f), "В запасе: " + stock);
                TooltipHandler.TipRegion(card, info.Job + "\nДальность: " + info.Range.ToString("0") + " плиток.\nНажмите, чтобы сформировать отдельное авиакрыло.");
                if (Widgets.ButtonInvisible(card, true))
                    CreateWing(world, nation, field, info);
            }
            else
            {
                int stock = Stock(nation, info.Key);
                int inWings = CountInWings(world, nation, info.Key);
                Widgets.Label(new Rect(card.x + 58f, card.y + 40f, card.width - 62f, 17f), "Запас: " + stock + " · в авиакрыльях: " + inWings);
                TooltipHandler.TipRegion(card, info.Job + "\nДальность: " + info.Range.ToString("0") + " плиток.");
            }
            Text.Font = GameFont.Small;
        }

        Widgets.EndScrollView();
    }

    private static void CreateWing(object world, object nation, object field, PlaneInfo info)
    {
        try
        {
            var air = FindType("HOR.Air");
            int free = Convert.ToInt32(FindMethod(air, "Capacity", 1).Invoke(null, new[] { field })) -
                       Convert.ToInt32(FindMethod(air, "Assigned", 2).Invoke(null, new[] { world, field }));
            if (free <= 0)
            {
                Messages.Message("Аэродром заполнен. Расширьте его или освободите место.", MessageTypeDefOf.RejectInput, false);
                return;
            }

            var aircraft = FindType("HOR.Aircraft");
            var wingType = FindType("HOR.AirWing");
            var roleMethod = FindMethod(aircraft, "Role", 1);
            var missionMethod = FindMethod(aircraft, "Mission", 1);
            var role = Enum.ToObject(roleMethod.ReturnType, info.Role);
            var wing = Activator.CreateInstance(wingType);

            int nextId = Convert.ToInt32(Read(world, "nextId"));
            Write(world, "nextId", nextId + 1);
            Write(wing, "id", nextId);
            Write(wing, "nation", Convert.ToInt32(Read(nation, "Id")));
            Write(wing, "airbase", Convert.ToInt32(Read(field, "id")));
            Write(wing, "region", -1);
            int capacity = Math.Min(24, free);
            Write(wing, "size", capacity);
            Write(wing, "role", role);
            Write(wing, "mission", missionMethod.Invoke(null, new[] { role }));
            Write(wing, "name", info.Name + " Wing");

            var planes = new Dictionary<string, int>();
            int stock = Stock(nation, info.Key);
            int take = Math.Min(capacity, stock);
            planes[info.Key] = take; // Keep the selected model even when the stock is empty; Refill uses this key later.
            Write(wing, "planes", planes);
            if (take > 0)
                nation.GetType().GetMethod("Add", AnyFlags, null, new[] { typeof(string), typeof(int) }, null).Invoke(nation, new object[] { info.Key, -take });

            var list = Read(world, "airWings") as IList;
            list?.Add(wing);
            air.GetMethod("Invalidate", StaticFlags)?.Invoke(null, null);
            Messages.Message(take > 0
                ? "Создано авиакрыло " + info.Name + ": " + take + " самолётов."
                : "Создано авиакрыло " + info.Name + ". Оно пополнится после производства самолётов.",
                MessageTypeDefOf.PositiveEvent, false);
        }
        catch (Exception ex)
        {
            Log.Error("[VVE Air Wings] Could not create " + info.Name + " wing: " + ex);
            Messages.Message("Не удалось сформировать авиакрыло " + info.Name + ". Проверьте Player.log.", MessageTypeDefOf.RejectInput, false);
        }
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
            return Convert.ToInt32(nation.GetType().GetMethod("Stock", AnyFlags, null, new[] { typeof(string) }, null).Invoke(nation, new object[] { key }));
        }
        catch { return 0; }
    }

    private static PlaneInfo Info(string key) => Planes.FirstOrDefault(p => p.Key == key);
    private static bool IsCustomKey(string key) => Info(key) != null;

    private static string FirstCustomKey(object dictionary)
    {
        if (dictionary is IDictionary values)
            return values.Keys.Cast<object>().Select(Convert.ToString).FirstOrDefault(IsCustomKey);
        return null;
    }

    private static object Read(object instance, string name)
    {
        if (instance == null) return null;
        var type = instance.GetType();
        var field = type.GetField(name, AnyFlags);
        if (field != null) return field.GetValue(instance);
        var property = type.GetProperty(name, AnyFlags);
        return property?.GetValue(instance);
    }

    private static object GetStaticMember(Type type, string name)
    {
        if (type == null) return null;
        return type.GetProperty(name, StaticFlags)?.GetValue(null) ?? type.GetField(name, StaticFlags)?.GetValue(null);
    }

    private static void Write(object instance, string name, object value)
    {
        if (instance == null) return;
        var field = instance.GetType().GetField(name, AnyFlags);
        if (field != null) { field.SetValue(instance, value); return; }
        var property = instance.GetType().GetProperty(name, AnyFlags);
        if (property?.CanWrite == true) property.SetValue(instance, value);
    }
}
