#!/usr/bin/env python3
"""Apply the event-driven aqueduct network patch to InfiniteRain source commit 0b06a711."""
from pathlib import Path
import sys
import shutil
import json

root = Path(sys.argv[1]).resolve()
source = root / "HardcoreWater"

def edit(rel, old, new, count=1):
    path = source / rel
    text = path.read_text()
    actual = text.count(old)
    if actual != count:
        raise RuntimeError(f"{rel}: expected {count} instances of {old[:80]!r}, found {actual}")
    path.write_text(text.replace(old, new, count))

shutil.copyfile(Path(__file__).parent.parent / "network_patch" / "AqueductNetworkManager.cs",
                source / "AqueductNetworkManager.cs")

# No per-aqueduct tick, no source-reacquisition timer. The server manager is authoritative.
edit("ModBlockEntity/BlockEntityAqueduct.cs",
     "            this.RegisterGameTickListener(new Action<float>(this.onServerTick1s), (int)Math.Round(this.tickIntervalSeconds * 1000), 0);",
     "            HardcoreWaterModSystem.Networks?.Register(this);")

# Both normal aqueducts and sluices inherit a persistent network id and state applicator.
edit("ModBlockEntity/BlockEntityAqueduct.cs",
     'tree.SetBool("CarriesRapids", this.CarriesRapids);',
     'tree.SetBool("CarriesRapids", this.CarriesRapids);\n            tree.SetLong("AqueductNetworkId", NetworkId);')
edit("ModBlockEntity/BlockEntityAqueduct.cs",
     'this.CarriesRapids = tree.GetBool("CarriesRapids", false);',
     'this.CarriesRapids = tree.GetBool("CarriesRapids", false);\n            NetworkId = tree.GetLong("AqueductNetworkId", 0);')

insert = """
        private long networkId;
        public long NetworkId
        {
            get => networkId;
            set
            {
                if (networkId == value) return;
                networkId = value;
                if (Api != null && Api.Side.IsServer()) MarkDirty();
            }
        }

        /// <summary>
        /// Apply one already-resolved network-tree result. Does not select a source,
        /// consult neighbour aqueduct state, or run its own timer.
        /// </summary>
        public void ApplyNetworkState(BlockPos parent, Block inputFluid, int level, bool rapids)
        {
            if (Api == null || !Api.Side.IsServer()) return;

            bool wasSupplied = HasWaterSource;
            int previousLevel = WaterLevel;
            bool previousRapids = CarriesRapids;
            BlockPos previousParent = WaterSourcePos;

            HasWaterSource = parent != null && level > 0;
            WaterSourcePos = HasWaterSource ? parent.Copy() : null;
            WaterLevel = HasWaterSource ? level : 0;
            CarriesRapids = HasWaterSource && rapids;
            WaterSourceReacquireTimeout = 0;

            var world = Api.World;
            Block oldFluid = world.BlockAccessor.GetBlock(Pos, BlockLayersAccess.Fluid);
            bool fluidChanged = false;

            if (HasWaterSource)
            {
                string kind = "water";
                string sourcePath = inputFluid?.Code?.Path ?? "";
                if (sourcePath.StartsWith("salt")) kind = "saltwater";
                else if (sourcePath.StartsWith("boiling")) kind = "boilingwater";
                else if (CarriesRapids) kind = "rapidwater";
                else if (HardcoreWaterModSystem.IsRealisticWaterActive) kind = "realisticwater";

                char direction = ResolveFlowLetter(parent);
                string name = "game:" + kind + "-" + direction + "-" + level;
                if (kind == "realisticwater") name += "-19";
                Block target = world.GetBlock(new AssetLocation(name));

                // Some game versions do not provide every rapid-water variant.
                if (target == null || target.BlockId == 0)
                {
                    CarriesRapids = false;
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
                        world.BlockAccessor.SetBlock(target.BlockId, Pos, BlockLayersAccess.Fluid);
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
                    world.BlockAccessor.SetBlock(0, Pos, BlockLayersAccess.Fluid);
                    fluidChanged = true;
                }
            }

            bool parentChanged = (previousParent == null) != (WaterSourcePos == null)
                || (previousParent != null && !previousParent.Equals(WaterSourcePos));
            if (wasSupplied != HasWaterSource || previousLevel != WaterLevel
                || previousRapids != CarriesRapids || parentChanged || fluidChanged)
            {
                MarkDirty(true);
            }
            if (fluidChanged) world.BlockAccessor.TriggerNeighbourBlockUpdate(Pos);
        }

"""
edit("ModBlockEntity/BlockEntityAqueduct.cs",
     "\t\tprivate IAqueduct blockAqueduct;", insert + "\t\tprivate IAqueduct blockAqueduct;")

edit("ModBlock/AqueductDebugInfo.cs",
     "            if (world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid) is Block fluidBlock)",
     "            dsc.AppendLine(\"Aqueduct Network #\" + blockEntityAqueduct.NetworkId);\\n            if (world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid) is Block fluidBlock)")

# Events that can change network geometry or external liquid inputs.
edit("ModBlock/BlockAqueduct.cs",
     "            base.OnBlockRemoved(world, pos);",
     "            base.OnBlockRemoved(world, pos);\n            HardcoreWaterModSystem.Networks?.Refresh(pos);")
edit("ModBlock/BlockAqueduct.cs",
     "                world.BlockAccessor.SetBlock(block.BlockId, blockSel.Position, BlockLayersAccess.Solid);",
     "                world.BlockAccessor.SetBlock(block.BlockId, blockSel.Position, BlockLayersAccess.Solid);\n                HardcoreWaterModSystem.Networks?.Refresh(blockSel.Position);")
edit("ModBlock/BlockAqueduct.cs",
     "        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)\n        {",
     "        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)\n        {\n            HardcoreWaterModSystem.Networks?.Refresh(pos);")
edit("ModBlock/BlockAqueductSluice.cs",
     "                world.BlockAccessor.SetBlock(block.BlockId, blockSel.Position);",
     "                world.BlockAccessor.SetBlock(block.BlockId, blockSel.Position);\n                HardcoreWaterModSystem.Networks?.Refresh(blockSel.Position);")
edit("ModBlock/BlockAqueductSluice.cs",
     "    public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)\n    {",
     "    public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)\n    {\n        HardcoreWaterModSystem.Networks?.Refresh(pos);")

edit("ModBlock/BlockAqueductSluice.cs",
     "        HardcoreWaterModSystem.Networks?.Refresh(pos);\n        world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);",
     "        HardcoreWaterModSystem.Networks?.Refresh(pos);")

# Opening/closing a sluice only changes hydraulic reachability; the block stays
# in the same physically connected network.
edit("ModBlockEntity/BlockEntityAqueductSluice.cs",
     "            isOpen=true;",
     "            isOpen=true;\n            HardcoreWaterModSystem.Networks?.Refresh(Pos);")
edit("ModBlockEntity/BlockEntityAqueductSluice.cs",
     "            isOpen=false;",
     "            isOpen=false;\n            HardcoreWaterModSystem.Networks?.Refresh(Pos);")

edit("HardcoreWaterModSystem.cs",
     "        private IServerNetworkChannel serverChannel;",
     "        public static AqueductNetworkManager Networks { get; private set; }\n        private IServerNetworkChannel serverChannel;")
edit("HardcoreWaterModSystem.cs",
     "        public override void StartServerSide(ICoreServerAPI sapi)\n        {",
     "        public override void StartServerSide(ICoreServerAPI sapi)\n        {\n            Networks = new AqueductNetworkManager(sapi);")
edit("HardcoreWaterModSystem.cs",
     "            harmonyInst?.UnpatchAll(Mod.Info.ModID);",
     "            Networks = null;\n            harmonyInst?.UnpatchAll(Mod.Info.ModID);")

# Keep the original mod identity, recipes and save data. Only bump the version.
info = source / "modinfo.json"
data = json.loads(info.read_text())
data["modid"] = "hardcorewaterforkedforked"
data["version"] = "1.4.8"
data["name"] = "Hardcore Water: Aqueduct Networks Patch"
info.write_text(json.dumps(data, indent=2) + "\n")

print("Applied network architecture patch to", root)
