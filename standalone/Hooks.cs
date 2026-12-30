using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HardcoreWater;
using HardcoreWater.ModBlock;
using HardcoreWater.ModBlockEntity;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.MathTools;
using Vintagestory.API.Datastructures;
namespace AqueductNetworkPatch {
public class PatchSystem : ModSystem {
 Harmony harmony;
 public override void StartServerSide(ICoreServerAPI api) {
 Hooks.Manager = new AqueductNetworkManager(api);
 harmony = new Harmony("aqueductnetworkpatch");
 harmony.Patch(AccessTools.Method(typeof(BlockEntityAqueduct),"Initialize"), postfix:new HarmonyMethod(typeof(Hooks),"Initialized"));
 harmony.Patch(AccessTools.Method(typeof(BlockEntityAqueduct),"onServerTick1s"), prefix:new HarmonyMethod(typeof(Hooks),"SkipTick"));
 foreach(var t in new[]{typeof(BlockAqueduct),typeof(BlockAqueductSluice),typeof(BlockEnclosedAqueduct)}) {
 foreach(var name in new[]{"OnNeighbourBlockChange","OnBlockRemoved"}) {
 var m=AccessTools.DeclaredMethod(t,name);
 if(m!=null) harmony.Patch(m,postfix:new HarmonyMethod(typeof(Hooks),"Changed"));
 }}
 harmony.Patch(AccessTools.Method(typeof(BlockEntityAqueduct),"ToTreeAttributes"),postfix:new HarmonyMethod(typeof(Hooks),"Save"));
 harmony.Patch(AccessTools.Method(typeof(BlockEntityAqueduct),"FromTreeAttributes"),postfix:new HarmonyMethod(typeof(Hooks),"Load"));
 foreach(var m in AccessTools.GetDeclaredMethods(typeof(BlockEntityAqueductSluice))) {
 if(m.Name=="OnBlockInteract" || m.Name=="Open" || m.Name=="Close" || m.Name=="Toggle") harmony.Patch(m,postfix:new HarmonyMethod(typeof(Hooks),"Gate"));
 }
 }
 public override void Dispose(){harmony?.UnpatchAll("aqueductnetworkpatch");Hooks.Manager=null;}
}
public static class Hooks {
 public static AqueductNetworkManager Manager;
 class Entry {public long Value;}
 static ConditionalWeakTable<BlockEntityAqueduct,Entry> ids=new();
 public static long Id(BlockEntityAqueduct e)=>ids.GetOrCreateValue(e).Value;
 public static void SetId(BlockEntityAqueduct e,long id){if(Id(e)!=id){ids.GetOrCreateValue(e).Value=id;e.MarkDirty(true);}}
 public static void Save(BlockEntityAqueduct __instance,ITreeAttribute tree)=>tree.SetLong("AqueductNetworkId",Id(__instance));
 public static void Load(BlockEntityAqueduct __instance,ITreeAttribute tree)=>ids.GetOrCreateValue(__instance).Value=tree.GetLong("AqueductNetworkId",0);
 public static void Initialized(BlockEntityAqueduct __instance,ICoreAPI api){if(api.Side.IsServer())Manager?.Register(__instance);}
 public static bool SkipTick()=>false;
 public static void Changed(object[] __args){foreach(var arg in __args)if(arg is BlockPos p){Manager?.Refresh(p);break;}}
 public static void Gate(BlockEntityAqueductSluice __instance)=>Manager?.Refresh(__instance.Pos);
 static bool Rapids(BlockEntityAqueduct e)=>e.CarriesRapids;
 static void SetRapids(BlockEntityAqueduct e,bool v)=>AccessTools.PropertySetter(typeof(BlockEntityAqueduct),"CarriesRapids").Invoke(e,new object[]{v});
        public static void Apply(BlockEntityAqueduct e, ICoreAPI Api, BlockPos parent, Block inputFluid, int level, bool rapids)
        {
            if (Api == null || !Api.Side.IsServer()) return;

            bool wasSupplied = e.HasWaterSource;
            int previousLevel = e.WaterLevel;
            bool previousRapids = Rapids(e);
            BlockPos previousParent = e.WaterSourcePos;

            e.HasWaterSource = parent != null && level > 0;
            e.WaterSourcePos = e.HasWaterSource ? parent.Copy() : null;
            e.WaterLevel = e.HasWaterSource ? level : 0;
            SetRapids(e, e.HasWaterSource && rapids);
            

            var world = Api.World;
            Block oldFluid = world.BlockAccessor.GetBlock(e.Pos, BlockLayersAccess.Fluid);
            bool fluidChanged = false;

            if (e.HasWaterSource)
            {
                string kind = "water";
                string sourcePath = inputFluid?.Code?.Path ?? "";
                if (sourcePath.StartsWith("salt")) kind = "saltwater";
                else if (sourcePath.StartsWith("boiling")) kind = "boilingwater";
                else if (Rapids(e)) kind = "rapidwater";
                else if (HardcoreWaterModSystem.IsRealisticWaterActive) kind = "realisticwater";

                char direction = e.ResolveFlowLetter(parent);
                string name = "game:" + kind + "-" + direction + "-" + level;
                if (kind == "realisticwater") name += "-19";
                Block target = world.GetBlock(new AssetLocation(name));

                // Some game versions do not provide every rapid-water variant.
                if (target == null || target.BlockId == 0)
                {
                    SetRapids(e, false);
                    string fallback = HardcoreWaterModSystem.IsRealisticWaterActive
                        ? "game:realisticwater-" + direction + "-" + level + "-19"
                        : "game:water-" + direction + "-" + level;
                    target = world.GetBlock(new AssetLocation(fallback));
                }

                if (target != null && target.BlockId != 0
                    && (oldFluid == null || oldFluid.BlockId != target.BlockId))
                {
                    // Preserve ice; it should not be overwritten by the network.
                    if (oldFluid?.Code?.Path?.Contains("ice") != true)
                    {
                        world.BlockAccessor.SetBlock(target.BlockId, e.Pos, BlockLayersAccess.Fluid);
                        fluidChanged = true;
                    }
                }
            }
            else if (wasSupplied && oldFluid != null && oldFluid.BlockId != 0)
            {
                // A former transport cell is drained when its branch loses supply.
                // Do not remove naturally placed level-7 source cells.
                if (oldFluid.LiquidLevel < 7)
                {
                    world.BlockAccessor.SetBlock(0, e.Pos, BlockLayersAccess.Fluid);
                    fluidChanged = true;
                }
            }

            bool parentChanged = (previousParent == null) != (e.WaterSourcePos == null)
                || (previousParent != null && !previousParent.Equals(e.WaterSourcePos));
            if (wasSupplied != e.HasWaterSource || previousLevel != e.WaterLevel
                || previousRapids != Rapids(e) || parentChanged || fluidChanged)
            {
                e.MarkDirty(true);
            }
            if (fluidChanged) world.BlockAccessor.TriggerNeighbourBlockUpdate(e.Pos);
        }

}}
