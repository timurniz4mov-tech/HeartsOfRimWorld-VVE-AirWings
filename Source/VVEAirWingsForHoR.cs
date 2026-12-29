using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace VVEAirWingsForHoR;

public sealed class VVEAirWingsMod : Mod
{
    private const string HarmonyId = "timurniz4mov.heartsofrimworld.vveairwings";
    private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AnyFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type roleType;
    private static int prefixId;

    public VVEAirWingsMod(ModContentPack content) : base(content)
    {
        var harmony = new Harmony(HarmonyId);
        LongEventHandler.ExecuteWhenFinished(() => Install(harmony));
    }

    private static void Install(Harmony harmony)
    {
        try
        {
            var aircraft = FindType("HOR.Aircraft");
            var air = FindType("HOR.Air");
            if (aircraft == null || air == null)
            {
                Log.Error("[VVE Air Wings] Hearts of RimWorld types not found. Enable Hearts of RimWorld 1.7 before this add-on.");
                return;
            }

            var roleMethod = FindMethod(aircraft, "Role", 1, typeof(string));
            roleType = roleMethod?.ReturnType;
            if (roleType == null || !roleType.IsEnum)
            {
                Log.Error("[VVE Air Wings] Could not identify the HoR PlaneRole enum.");
                return;
            }

            ExpandRoleCatalog(aircraft);
            PopulateVehicleLookCache();

            foreach (var name in new[] { "Role", "KeyOf", "Cost", "Quality", "Range", "Name", "Kind", "RoleLabel", "Job", "Mission", "JobTip" })
                PatchPrefix(harmony, aircraft, name);

            PatchTranspiler(harmony, air, "Counts", 0, nameof(CountsTranspiler));
            PatchPostfix(harmony, air, "Power", 1, nameof(AirPowerPostfix));
            PatchPostfix(harmony, air, "BattleBonus", -1, nameof(BattleBonusPostfix));
            PatchTranspiler(harmony, FindType("HOR.AirMap"), "RegionPanel", -1, nameof(EnemyOffsetTranspiler));
            PatchTranspiler(harmony, FindType("HOR.MainTabWindow_Nation"), "Skies", -1, nameof(EnemyOffsetTranspiler));
            Log.Message("[VVE Air Wings] Five aircraft patches installed.");
        }
        catch (Exception ex)
        {
            Log.Error("[VVE Air Wings] Initialization failed: " + ex);
        }
    }

    private static Type FindType(string name)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = asm.GetType(name, false);
            if (type != null) return type;
        }
        return null;
    }

    private static MethodInfo FindMethod(Type type, string name, int count, Type first = null)
    {
        if (type == null) return null;
        return type.GetMethods(StaticFlags).FirstOrDefault(m =>
            m.Name == name && m.GetParameters().Length == count &&
            (first == null || m.GetParameters()[0].ParameterType == first));
    }

    private static void ExpandRoleCatalog(Type aircraft)
    {
        var field = aircraft.GetField("roles", StaticFlags);
        if (field == null) { Log.Warning("[VVE Air Wings] HoR Aircraft.roles field not found."); return; }

        var values = Enumerable.Range(0, 5).Select(i => Enum.ToObject(roleType, i)).ToArray();
        object replacement = null;
        if (field.FieldType.IsArray)
        {
            var array = Array.CreateInstance(roleType, 5);
            for (int i = 0; i < 5; i++) array.SetValue(values[i], i);
            replacement = array;
        }
        else if (typeof(IList).IsAssignableFrom(field.FieldType))
        {
            var list = (IList)Activator.CreateInstance(field.FieldType);
            foreach (var value in values) list.Add(value);
            replacement = list;
        }
        if (replacement != null && !field.IsInitOnly) field.SetValue(null, replacement);
        else Log.Warning("[VVE Air Wings] Could not replace mutable HoR roles cache.");

        var catalog = aircraft.GetField("catalog", StaticFlags);
        if (catalog != null && !catalog.IsInitOnly) catalog.SetValue(null, null);

        var needs = aircraft.GetField("needs", StaticFlags)?.GetValue(null) as IDictionary;
        var needsMethod = FindMethod(aircraft, "Needs", 1);
        if (needs != null && needsMethod != null)
        {
            var fighter = needsMethod.Invoke(null, new[] { Enum.ToObject(roleType, 0) });
            var bomber = needsMethod.Invoke(null, new[] { Enum.ToObject(roleType, 2) });
            needs[Enum.ToObject(roleType, 1)] = fighter;
            needs[Enum.ToObject(roleType, 3)] = fighter;
            needs[Enum.ToObject(roleType, 4)] = fighter;
            needs[Enum.ToObject(roleType, 2)] = bomber;
        }
    }

    private static void PopulateVehicleLookCache()
    {
        var look = FindType("HOR.PlaneLook");
        if (look == null) return;
        var map = look.GetField("vveDefs", StaticFlags)?.GetValue(null) as IDictionary;
        if (map == null) { Log.Warning("[VVE Air Wings] HOR.PlaneLook.vveDefs not found."); return; }
        map.Clear();
        AddVehicle(map, 0, "VVE_Warbird");
        AddVehicle(map, 1, "VVE_Smuggler");
        AddVehicle(map, 2, "VVE_Cherokee");
        AddVehicle(map, 3, "VVE_Mosquito");
        AddVehicle(map, 4, "VVE_Louie");
        (look.GetField("cache", StaticFlags)?.GetValue(null) as IDictionary)?.Clear();
    }

    private static void AddVehicle(IDictionary map, int role, string defName)
    {
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
        if (def == null) { Log.Warning("[VVE Air Wings] VVE vehicle not found: " + defName); return; }
        map[Enum.ToObject(roleType, role)] = def;
    }

    private static void PatchPrefix(Harmony harmony, Type type, string name)
    {
        var target = type.GetMethods(StaticFlags).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 1);
        if (target == null || !target.IsStatic || target.ReturnType == typeof(void))
        {
            Log.Warning("[VVE Air Wings] HoR method not found: " + name);
            return;
        }
        var prefix = CreatePrefix(target, name);
        harmony.Patch(target, prefix: new HarmonyMethod(prefix));
    }

    private static DynamicMethod CreatePrefix(MethodInfo target, string key)
    {
        var parameters = target.GetParameters();
        var signature = parameters.Select(p => p.ParameterType).Concat(new[] { target.ReturnType.MakeByRefType() }).ToArray();
        var dm = new DynamicMethod("VVEAirWings_" + key + "_" + (++prefixId), typeof(bool), signature, typeof(VVEAirWingsMod).Module, true);
        for (int i = 0; i < parameters.Length; i++) dm.DefineParameter(i + 1, ParameterAttributes.None, "__" + i);
        dm.DefineParameter(parameters.Length + 1, ParameterAttributes.None, "__result");
        var il = dm.GetILGenerator();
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
        il.Emit(OpCodes.Call, typeof(VVEAirWingsMod).GetMethod(nameof(BridgePrefix), BindingFlags.Static | BindingFlags.NonPublic));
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
        return dm;
    }

    private static bool BridgePrefix(string key, object[] args, ref object result)
    {
        try
        {
            int role = -1;
            if (args.Length > 0 && args[0] != null)
            {
                if (roleType.IsInstanceOfType(args[0])) role = Convert.ToInt32(args[0]);
                else int.TryParse(Convert.ToString(args[0]), out role);
            }

            switch (key)
            {
                case "Role":
                    int parsed = Convert.ToString(args[0]) switch {
                        "HOR_Plane_Warbird" => 0, "HOR_Plane_Smuggler" => 1, "HOR_Plane_Cherokee" => 2,
                        "HOR_Plane_Mosquito" => 3, "HOR_Plane_Louie" => 4, _ => -1 };
                    if (parsed < 0) return false;
                    result = Enum.ToObject(roleType, parsed); return true;
                case "KeyOf":
                    result = role switch { 0 => "HOR_Plane_Warbird", 1 => "HOR_Plane_Smuggler", 2 => "HOR_Plane_Cherokee", 3 => "HOR_Plane_Mosquito", 4 => "HOR_Plane_Louie", _ => null };
                    return result != null;
                case "Cost":
                    result = Convert.ToString(args[0]) switch { "HOR_Plane_Warbird" => 8.5f, "HOR_Plane_Smuggler" => 7.5f, "HOR_Plane_Cherokee" => 19f, "HOR_Plane_Mosquito" => 10.5f, "HOR_Plane_Louie" => 13.5f, _ => null };
                    return result != null;
                case "Quality":
                    result = Convert.ToString(args[0]) switch { "HOR_Plane_Warbird" => 0.88f, "HOR_Plane_Smuggler" => 0.72f, "HOR_Plane_Cherokee" => 1.00f, "HOR_Plane_Mosquito" => 1.08f, "HOR_Plane_Louie" => 1.22f, _ => null };
                    return result != null;
                case "Range":
                    result = role switch { 0 => 18f, 1 => 13f, 2 => 22f, 3 => 15f, 4 => 17f, _ => null };
                    return result != null;
                case "Name":
                    result = role switch { 0 => "Боевая птица", 1 => "Контрабандист", 2 => "Чероки", 3 => "Комар", 4 => "Луи", _ => null };
                    return result != null;
                case "Kind":
                    result = role switch { 0 => "fighter", 1 => "cas", 2 => "bomber", 3 or 4 => "rotor", _ => null };
                    return result != null;
                case "RoleLabel":
                    result = role switch { 0 => "Истребители", 1 or 3 or 4 => "Штурмовики", 2 => "Бомбардировщики", _ => null };
                    return result != null;
                case "Job":
                    result = role switch { 0 => "превосходство в воздухе", 1 or 3 or 4 => "непосредственная авиационная поддержка", 2 => "дальняя бомбардировка", _ => null };
                    return result != null;
                case "Mission":
                    int mission = role switch { 0 => 0, 1 or 3 or 4 => 1, 2 => 2, _ => -1 };
                    if (mission < 0) return false;
                    result = Enum.ToObject(FindType("HOR.AirMission") ?? throw new InvalidOperationException("AirMission not found"), mission);
                    return true;
                case "JobTip":
                    result = role switch {
                        0 => "Warbird: воздушные бои; немного слабее F-45.",
                        1 => "Smuggler: лёгкий бомбовый удар; слабее A-20.",
                        2 => "Cherokee: дальняя стратегическая бомбардировка.",
                        3 => "Mosquito: удар сильнее Smuggler.",
                        4 => "Louie: самый мощный ударный вертолёт.",
                        _ => null };
                    return result != null;
                default: return false;
            }
        }
        catch (Exception ex) { Log.Warning("[VVE Air Wings] " + key + " patch skipped: " + ex.Message); return false; }
    }

    private static void PatchTranspiler(Harmony h, Type type, string name, int count, string patchName)
    {
        if (type == null) return;
        var target = type.GetMethods(AnyFlags).FirstOrDefault(m => m.Name == name && (count < 0 || m.GetParameters().Length == count));
        if (target == null) { Log.Warning("[VVE Air Wings] Method not found: " + type.FullName + "." + name); return; }
        h.Patch(target, transpiler: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(patchName, StaticFlags)));
    }

    private static void PatchPostfix(Harmony h, Type type, string name, int count, string patchName)
    {
        if (type == null) return;
        var target = type.GetMethods(AnyFlags).FirstOrDefault(m => m.Name == name && (count < 0 || m.GetParameters().Length == count) && m.ReturnType == typeof(float));
        if (target == null) { Log.Warning("[VVE Air Wings] Method not found: " + type.FullName + "." + name); return; }
        h.Patch(target, postfix: new HarmonyMethod(typeof(VVEAirWingsMod).GetMethod(patchName, StaticFlags)));
    }

    private static void AirPowerPostfix(object[] __args, ref float __result)
    {
        try
        {
            if (__args == null || __args.Length == 0) return;
            var role = ReadMember(__args[0], "role");
            if (role == null) return;
            __result *= Convert.ToInt32(role) switch {
                0 => 0.88f, 1 => 0.72f, 2 => 1.00f, 3 => 1.08f, 4 => 1.22f, _ => 1.00f };
        }
        catch (Exception ex) { Log.Warning("[VVE Air Wings] Power balance skipped: " + ex.Message); }
    }

    private static void BattleBonusPostfix(object[] __args, ref float __result)
    {
        try
        {
            if (__args == null || __args.Length < 3 || __args[0] == null || __args[1] == null) return;
            var world = __args[0];
            var battle = __args[1];
            bool attacker = Convert.ToBoolean(__args[2]);
            var province = ReadMember(battle, "province");
            var nationValue = ReadMember(battle, attacker ? "attacker" : "defender");
            if (province == null || nationValue == null) return;
            int nation = Convert.ToInt32(nationValue);
            var air = FindType("HOR.Air");
            var regionOf = FindStaticMethod(air, "RegionOf", 2);
            var superiority = FindStaticMethod(air, "Superiority", 3);
            var strike = FindStaticMethod(air, "Strike", 4);
            if (regionOf == null || superiority == null || strike == null) return;
            var region = regionOf.Invoke(null, new[] { world, province });
            if (region == null) return;
            var shareData = superiority.Invoke(null, new object[] { world, region, nation });
            var share = ReadMember(shareData, "share");
            if (share == null || Convert.ToSingle(share) < .6f) return;
            float mosquito = Convert.ToSingle(strike.Invoke(null, new[] { world, region, (object)nation, Enum.ToObject(roleType, 3) }));
            float louie = Convert.ToSingle(strike.Invoke(null, new[] { world, region, (object)nation, Enum.ToObject(roleType, 4) }));
            __result = Math.Min(1f, __result + (mosquito + louie) / 20f);
        }
        catch (Exception ex) { Log.Warning("[VVE Air Wings] Additional tactical support skipped: " + ex.Message); }
    }

    private static MethodInfo FindStaticMethod(Type type, string name, int count) =>
        type?.GetMethods(StaticFlags).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);

    private static object ReadMember(object instance, string name)
    {
        if (instance == null) return null;
        var type = instance.GetType();
        return type.GetField(name, AnyFlags)?.GetValue(instance) ?? type.GetProperty(name, AnyFlags)?.GetValue(instance);
    }

    private static IEnumerable<CodeInstruction> CountsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        bool length = false, offset = false;
        foreach (var i in instructions)
        {
            if (!length && ReadInt(i, out int n) && n == 6) { WriteInt(i, 10); length = true; }
            else if (!offset && ReadInt(i, out n) && n == 3) { WriteInt(i, 5); offset = true; }
            yield return i;
        }
        if (!length || !offset) Log.Warning("[VVE Air Wings] Air.Counts IL layout differs from expected HoR 1.7.");
    }

    private static IEnumerable<CodeInstruction> EnemyOffsetTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        bool changed = false;
        foreach (var i in instructions)
        {
            if (!changed && ReadInt(i, out int n) && n == 3) { WriteInt(i, 5); changed = true; }
            yield return i;
        }
        if (!changed) Log.Warning("[VVE Air Wings] UI enemy-count offset differs from expected HoR 1.7.");
    }

    private static bool ReadInt(CodeInstruction i, out int n)
    {
        if (i.opcode == OpCodes.Ldc_I4_M1) { n = -1; return true; }
        if (i.opcode == OpCodes.Ldc_I4_0) { n = 0; return true; }
        if (i.opcode == OpCodes.Ldc_I4_1) { n = 1; return true; }
        if (i.opcode == OpCodes.Ldc_I4_2) { n = 2; return true; }
        if (i.opcode == OpCodes.Ldc_I4_3) { n = 3; return true; }
        if (i.opcode == OpCodes.Ldc_I4_4) { n = 4; return true; }
        if (i.opcode == OpCodes.Ldc_I4_5) { n = 5; return true; }
        if (i.opcode == OpCodes.Ldc_I4_6) { n = 6; return true; }
        if (i.opcode == OpCodes.Ldc_I4_7) { n = 7; return true; }
        if (i.opcode == OpCodes.Ldc_I4_8) { n = 8; return true; }
        if (i.opcode == OpCodes.Ldc_I4_S && i.operand is sbyte s) { n = s; return true; }
        if (i.opcode == OpCodes.Ldc_I4 && i.operand is int x) { n = x; return true; }
        n = 0; return false;
    }

    private static void WriteInt(CodeInstruction i, int n) { i.opcode = OpCodes.Ldc_I4; i.operand = n; }
}