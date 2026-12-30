using Verse;

namespace VVEAirWingsForHoR;

public sealed class VVEAirWingsSettings : ModSettings
{
    public bool useOriginalFactionStartingResearch = false;
    public bool enableUdarBuryaAA = true;

    public override void ExposeData()
    {
        Scribe_Values.Look(ref useOriginalFactionStartingResearch,
            "useOriginalFactionStartingResearch", false);
        Scribe_Values.Look(ref enableUdarBuryaAA,
            "enableUdarBuryaAA", true);
        base.ExposeData();
    }
}
