using System;
using System.Collections.Generic;
using RimWorld;
using TorannMagic.AetherFlow;
using UnityEngine;
using Verse;

namespace TorannMagic.AetherTrade
{
    public class CompProperties_AetherCanister : CompProperties
    {
        public int impuritySlot = -1; // -1=Pure
        public float densityBoost = 0.85f;
        public float impurityAmount = 0.70f;
        public CompProperties_AetherCanister() => compClass = typeof(CompAetherCanister);
    }

    public class CompAetherCanister : ThingComp
    {
        public CompProperties_AetherCanister Props => (CompProperties_AetherCanister)props;

        public bool ReleaseIntoAir(Map map, IntVec3 pos)
        {
            if (map == null || !pos.InBounds(map)) return false;
            var solver = MapComponent_AetherFlow.For(map)?.Solver;
            if (solver == null || !solver.InBounds(pos.x, pos.z)) return false;

            int idx = solver.CellToIndex(pos.x, pos.z);
            solver.AddDensityImmediate(idx, Props.densityBoost);
            if (Props.impuritySlot >= 0)
                solver.AddImpurityImmediate(idx, Props.impuritySlot, Props.impurityAmount);
            FleckMaker.ThrowDustPuffThick(pos.ToVector3Shifted(), map, 2.2f, parent.def.graphicData?.color ?? Color.cyan);
            parent.SplitOff(1).Destroy(DestroyMode.Vanish);
            return true;
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (var g in base.CompGetGizmosExtra()) yield return g;
            if (parent.Spawned && parent.Map != null)
            {
                yield return new Command_Action
                {
                    defaultLabel = "TM_AT_ReleaseLabel".Translate(),
                    defaultDesc = "TM_AT_ReleaseDesc".Translate(),
                    icon = TexCommand.DesirePower,
                    action = () => ReleaseIntoAir(parent.Map, parent.Position)
                };
            }
        }
    }

    /// <summary>
    /// 2x1 compression bench that siphons ambient Aether &amp; dominant impurity into a tradable canister.
    /// </summary>
    public class Building_AetherBottlingPress : Building
    {
        private int progressTicks;
        private bool overcharge;
        private const int CycleTicks = 15000; // ~4 in-game hours per canister
        public int ProgressTicks => progressTicks;
        public bool Overcharge => overcharge;

        public void SetOvercharge(bool active) => overcharge = active;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref progressTicks, "progressTicks", 0);
            Scribe_Values.Look(ref overcharge, "overcharge", false);
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned || Map == null) return;
            if ((Find.TickManager.TicksGame + thingIDNumber) % 250 != 0) return;

            var flow = MapComponent_AetherFlow.For(Map);
            var solver = flow?.Solver;
            if (solver == null || !solver.InBounds(Position.x, Position.z)) return;

            LocalAetherCellSample s = flow.SampleCell(Position);
            if (s.Density < 0.35f) return;

            progressTicks += overcharge ? 500 : 250;
            if (progressTicks >= CycleTicks)
            {
                progressTicks = 0;
                ProduceCanister(solver, s, overcharge);
            }
        }

        public Thing ProduceCanisterNow()
        {
            if (!Spawned || Map == null) return null;
            var flow = MapComponent_AetherFlow.For(Map);
            var solver = flow?.Solver;
            if (solver == null || !solver.InBounds(Position.x, Position.z)) return null;
            return ProduceCanister(solver, flow.SampleCell(Position), overcharge);
        }

        private Thing ProduceCanister(ViscousAetherSolver solver, LocalAetherCellSample s, bool isOvercharged, float? forcedRoll = null)
        {
            int idx = solver.CellToIndex(Position.x, Position.z);
            int domSlot = s.DominantImpurity(out float domStr);
            string defName = (domSlot >= 0 && domStr >= 0.15f) ? domSlot switch
            {
                TMAetherImpurityRegistry.SlotNecrotic => "TM_AT_Canister_Necrotic",
                TMAetherImpurityRegistry.SlotWildSurge => "TM_AT_Canister_Wild",
                TMAetherImpurityRegistry.SlotAnimaGrace => "TM_AT_Canister_Anima",
                TMAetherImpurityRegistry.SlotVoidHaze => "TM_AT_Canister_Void",
                _ => "TM_AT_Canister_Pure"
            } : "TM_AT_Canister_Pure";

            solver.AddDensityImmediate(idx, -Mathf.Min(0.35f, s.Density * 0.4f));
            if (domSlot >= 0 && domStr >= 0.15f)
                solver.ConsumeImpurityImmediate(idx, domSlot, 0.25f);

            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null) return null;
            IntVec3 dropCell = InteractionCell.InBounds(Map) ? InteractionCell : Position;
            Thing can = ThingMaker.MakeThing(d);
            GenPlace.TryPlaceThing(can, dropCell, Map, ThingPlaceMode.Near);

            if (isOvercharged)
            {
                float r = forcedRoll ?? Rand.Value;
                if (r < 0.30f)
                {
                    Thing bonus = ThingMaker.MakeThing(d);
                    GenPlace.TryPlaceThing(bonus, dropCell, Map, ThingPlaceMode.Near);
                }
                else if (r >= 0.80f)
                {
                    int leakSlot = domSlot >= 0 ? domSlot : TMAetherImpurityRegistry.SlotWildSurge;
                    solver.AddImpurityImmediate(idx, leakSlot, 0.25f);
                    FleckMaker.ThrowDustPuffThick(Position.ToVector3Shifted(), Map, 1.8f, new Color(0.85f, 0.35f, 0.95f, 0.7f));
                    Messages.Message("TM_AT_OverchargeLeak".Translate(), this, MessageTypeDefOf.NegativeEvent, false);
                }
            }
            return can;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos()) yield return g;
            yield return new Command_Toggle
            {
                defaultLabel = "TM_AT_OverchargeLabel".Translate(),
                defaultDesc = "TM_AT_OverchargeDesc".Translate(),
                icon = TexCommand.DesirePower,
                isActive = () => overcharge,
                toggleAction = () => overcharge = !overcharge
            };
        }

        public override string GetInspectString()
        {
            string baseStr = base.GetInspectString();
            int pct = Mathf.Clamp(Mathf.RoundToInt(100f * progressTicks / CycleTicks), 0, 100);
            float hoursLeft = Mathf.Max(0f, (CycleTicks - progressTicks) / 2500f);

            string line;
            if (Spawned && Map != null)
            {
                LocalAetherCellSample s = MapComponent_AetherFlow.For(Map)?.SampleCell(Position) ?? default;
                int domSlot = s.DominantImpurity(out float domStr);
                string nextDef = (domSlot >= 0 && domStr >= 0.15f) ? domSlot switch
                {
                    TMAetherImpurityRegistry.SlotNecrotic => "TM_AT_Canister_Necrotic",
                    TMAetherImpurityRegistry.SlotWildSurge => "TM_AT_Canister_Wild",
                    TMAetherImpurityRegistry.SlotAnimaGrace => "TM_AT_Canister_Anima",
                    TMAetherImpurityRegistry.SlotVoidHaze => "TM_AT_Canister_Void",
                    _ => "TM_AT_Canister_Pure"
                } : "TM_AT_Canister_Pure";
                string nextLabel = DefDatabase<ThingDef>.GetNamedSilentFail(nextDef)?.label ?? nextDef;
                line = s.Density < 0.35f
                    ? "TM_AT_PressLowDensity".Translate(pct, (s.Density * 100f).ToString("F0"))
                    : "TM_AT_PressProgressSoClose".Translate(pct, nextLabel, hoursLeft.ToString("F1"));
            }
            else
            {
                line = "TM_AT_PressProgress".Translate(pct);
            }
            if (overcharge)
                line += "\n" + "TM_AT_OverchargeActive".Translate();
            return string.IsNullOrEmpty(baseStr) ? line : baseStr + "\n" + line;
        }
    }

    /// <summary>
    /// 2x1 Guild Contract Board linking local canisters to active WorldComponent_AetherCurrents fronts.
    /// Turning in matching canisters rewards silver, mana crystals, and (with Metamagic) Unknown Aspects.
    /// </summary>
    public class Building_GuildContractBoard : Building
    {
        private string requestedDefName = "TM_AT_Canister_Pure";
        private int requestedCount = 2;
        private int silverReward = 260;
        private int lastRefreshTick = -99999;

        public string RequestedDefName => requestedDefName;
        public int RequestedCount => requestedCount;
        public int SilverReward => silverReward;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref requestedDefName, "requestedDefName", "TM_AT_Canister_Pure");
            Scribe_Values.Look(ref requestedCount, "requestedCount", 2);
            Scribe_Values.Look(ref silverReward, "silverReward", 260);
            Scribe_Values.Look(ref lastRefreshTick, "lastRefreshTick", -99999);
        }

        private static readonly (string defName, int minCount, int maxCount, int unitSilver)[] CrossAddonOrders =
        {
            ("TM_AE_QuicksilverDew", 1, 2, 155),
            ("TM_AE_SolventResin", 2, 4, 90),
            ("TM_AR_SealedRelic", 1, 1, 380),
            ("TM_AM_AmberStabilizer", 1, 2, 165),
            ("TM_EA_Crystal_Fire", 1, 2, 155),
            ("TM_EA_Crystal_Frost", 1, 2, 155),
            ("TM_EA_Crystal_Lightning", 1, 2, 155),
            ("TM_EA_Crystal_Gale", 1, 2, 155)
        };

        public void RefreshContract()
        {
            lastRefreshTick = Find.TickManager?.TicksGame ?? 0;

            // Optional ~30% chance to roll a cross-addon guild order when compatible addons are active.
            if (Rand.Chance(0.30f))
            {
                var available = new List<(string defName, int minCount, int maxCount, int unitSilver)>();
                for (int i = 0; i < CrossAddonOrders.Length; i++)
                {
                    if (DefDatabase<ThingDef>.GetNamedSilentFail(CrossAddonOrders[i].defName) != null)
                        available.Add(CrossAddonOrders[i]);
                }
                if (available.Count > 0)
                {
                    var pick = available[Rand.Range(0, available.Count)];
                    requestedDefName = pick.defName;
                    requestedCount = Rand.RangeInclusive(pick.minCount, pick.maxCount);
                    silverReward = requestedCount * pick.unitSilver;
                    return;
                }
            }

            var wc = Find.World?.GetComponent<WorldComponent_AetherCurrents>();
            bool frontMatched = false;
            if (wc?.ActiveFronts != null && wc.ActiveFronts.Count > 0)
            {
                var front = wc.ActiveFronts[Rand.Range(0, wc.ActiveFronts.Count)];
                requestedDefName = front.Kind switch
                {
                    AetherFrontKind.Storm => "TM_AT_Canister_Wild",
                    AetherFrontKind.Drain => "TM_AT_Canister_Void",
                    AetherFrontKind.ImpurityPlume => Rand.Bool ? "TM_AT_Canister_Necrotic" : "TM_AT_Canister_Anima",
                    _ => "TM_AT_Canister_Pure"
                };
                frontMatched = true;
            }
            else
            {
                string[] pool = { "TM_AT_Canister_Pure", "TM_AT_Canister_Anima", "TM_AT_Canister_Wild", "TM_AT_Canister_Necrotic", "TM_AT_Canister_Void" };
                requestedDefName = pool[Rand.Range(0, pool.Length)];
            }
            requestedCount = Rand.RangeInclusive(1, 3);
            int baseReward = requestedCount * (requestedDefName == "TM_AT_Canister_Pure" ? 130 : 165);
            silverReward = frontMatched ? Mathf.RoundToInt(baseReward * 1.25f) : baseReward;
        }

        public bool TryFulfillContract()
        {
            if (!Spawned || Map == null) return false;
            ThingDef reqDef = DefDatabase<ThingDef>.GetNamedSilentFail(requestedDefName);
            if (reqDef == null) return false;

            var matching = Map.listerThings.ThingsOfDef(reqDef);
            int total = 0;
            for (int i = 0; i < matching.Count; i++) total += matching[i].stackCount;
            if (total < requestedCount)
            {
                Messages.Message("TM_AT_ContractMissing".Translate(requestedCount, reqDef.label), MessageTypeDefOf.RejectInput, false);
                return false;
            }

            int remain = requestedCount;
            for (int i = matching.Count - 1; i >= 0 && remain > 0; i--)
            {
                Thing t = matching[i];
                int take = Math.Min(remain, t.stackCount);
                t.SplitOff(take).Destroy(DestroyMode.Vanish);
                remain -= take;
            }

            IntVec3 dropCell = InteractionCell.InBounds(Map) ? InteractionCell : Position;
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = silverReward;
            GenPlace.TryPlaceThing(silver, dropCell, Map, ThingPlaceMode.Near);

            // Optional Metamagic synergy: 25% chance to award an Unknown Aspect relic.
            ThingDef unknownAspect = DefDatabase<ThingDef>.GetNamedSilentFail("TM_MM_UnknownAspect");
            if (unknownAspect != null && Rand.Chance(0.25f))
            {
                GenPlace.TryPlaceThing(ThingMaker.MakeThing(unknownAspect), dropCell, Map, ThingPlaceMode.Near);
                Messages.Message("TM_AT_ContractBonusAspect".Translate(), MessageTypeDefOf.PositiveEvent, false);
            }
            else
            {
                Messages.Message("TM_AT_ContractDone".Translate(silverReward), MessageTypeDefOf.PositiveEvent, false);
            }
            RefreshContract();
            return true;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos()) yield return g;
            yield return new Command_Action
            {
                defaultLabel = "TM_AT_FulfillLabel".Translate(),
                defaultDesc = "TM_AT_FulfillDesc".Translate(requestedCount, DefDatabase<ThingDef>.GetNamedSilentFail(requestedDefName)?.label ?? requestedDefName, silverReward),
                icon = TexCommand.DesirePower,
                action = () => TryFulfillContract()
            };
            yield return new Command_Action
            {
                defaultLabel = "TM_AT_RefreshLabel".Translate(),
                defaultDesc = "TM_AT_RefreshDesc".Translate(),
                icon = TexCommand.Install,
                action = RefreshContract
            };
        }

        public override string GetInspectString()
        {
            string baseStr = base.GetInspectString();
            string reqLabel = DefDatabase<ThingDef>.GetNamedSilentFail(requestedDefName)?.label ?? requestedDefName;
            string line = "TM_AT_ContractInspect".Translate(requestedCount, reqLabel, silverReward);
            return string.IsNullOrEmpty(baseStr) ? line : baseStr + "\n" + line;
        }
    }
}
