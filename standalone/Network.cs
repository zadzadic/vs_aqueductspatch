using System;
using System.Collections.Generic;
using System.Linq;
using HardcoreWater.ModBlock;
using HardcoreWater.ModBlockEntity;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace AqueductNetworkPatch
{
    // One directed, source-rooted tree for each physically connected loaded aqueduct component.
    // No update listener is registered by any individual aqueduct.
    public sealed class AqueductNetworkManager
    {
        private readonly ICoreAPI api;
        private long nextNetworkId = DateTime.UtcNow.Ticks;
        private bool applying;

        private static readonly BlockFacing[] Faces =
        {
            BlockFacing.NORTH, BlockFacing.SOUTH, BlockFacing.EAST, BlockFacing.WEST
        };

        private sealed class State
        {
            public BlockPos Parent;
            public BlockPos Input;
            public Block Fluid;
            public bool Rapids;
            public int Level;
        }

        public AqueductNetworkManager(ICoreAPI api)
        {
            this.api = api;
        }

        // A structural or external-water event is the only reason to solve a network.
        public void Refresh(BlockPos changedPosition)
        {
            if (applying || changedPosition == null) return;
            applying = true;
            try
            {
                var visited = new HashSet<BlockPos>();
                var candidates = new List<BlockPos> { changedPosition.Copy(), changedPosition.UpCopy(), changedPosition.DownCopy() };
                foreach (var face in Faces) candidates.Add(changedPosition.AddCopy(face));

                foreach (BlockPos candidate in candidates)
                {
                    if (visited.Contains(candidate) || !IsLoaded(candidate)) continue;
                    if (Entity(candidate)==null) continue;
                    var component = CollectComponent(candidate);
                    foreach (var pos in component) visited.Add(pos);
                    if (component.Count > 0) Recalculate(component);
                }
            }
            finally
            {
                applying = false;
            }
        }

        public void Register(BlockEntityAqueduct aqueduct)
        {
            if (aqueduct != null) Refresh(aqueduct.Pos);
        }

        private bool IsLoaded(BlockPos pos)
        {
            return api.World.BlockAccessor.GetChunkAtBlockPos(pos) != null;
        }

        private BlockEntityAqueduct Entity(BlockPos pos)
        {
            if (!IsLoaded(pos)) return null;
            return api.World.BlockAccessor.GetBlockEntity<BlockEntityAqueduct>(pos);
        }

        private static object Read(Block b,string name) {
 var i=b.GetType().GetInterfaces().FirstOrDefault(t=>t.Name=="IAqueduct");
 return i?.GetProperty(name)?.GetValue(b);
 }
 private static string Orientation(Block b)=>Read(b,"Orientation") as string;
 private static bool Enclosed(Block b)=>Read(b,"IsEnclosed") is bool v && v;
 private static bool AlongAxis(Block aqueduct, BlockFacing direction)
        {
            string orientation = Orientation(aqueduct);
            if (string.IsNullOrEmpty(orientation)) return false;
            bool ns = orientation[0] == 'n' || orientation[0] == 's';
            return ns ? (direction == BlockFacing.NORTH || direction == BlockFacing.SOUTH)
                      : (direction == BlockFacing.EAST || direction == BlockFacing.WEST);
        }

        private static bool CanConnect(Block a, Block b, BlockFacing towardB)
        {
            bool aAlong = AlongAxis(a, towardB);
            bool bAlong = AlongAxis(b, towardB.Opposite);
            // Ordinary open aqueducts can accept a perpendicular inlet/outlet at a T.
            // Sluices and enclosed aqueducts only connect on their long axis.
            bool aLateral = !Enclosed(a) && !(a is BlockAqueductSluice);
            bool bLateral = !Enclosed(b) && !(b is BlockAqueductSluice);
            return (aAlong || aLateral) && (bAlong || bLateral) && (aAlong || bAlong);
        }

        private IEnumerable<BlockPos> Connections(BlockPos pos)
        {
            if (!(api.World.BlockAccessor.GetBlock(pos) is Block current)) yield break;
            foreach (var facing in Faces)
            {
                BlockPos other = pos.AddCopy(facing);
                if (!IsLoaded(other)) continue;
                if (api.World.BlockAccessor.GetBlock(other) is Block adjacent
                    && CanConnect(current, adjacent, facing)
                    && Entity(other) != null)
                {
                    yield return other;
                }
            }

            // An aqueduct one block below another can receive a vertical feed.
            foreach (BlockPos other in new[] { pos.UpCopy(), pos.DownCopy() })
            {
                if (Entity(other) != null) yield return other;
            }
        }

        private bool GateBlocks(BlockPos from, BlockPos to)
        {
            int dx = to.X - from.X;
            int dz = to.Z - from.Z;
            foreach (BlockPos position in new[] { from, to })
            {
                if (!(Entity(position) is BlockEntityAqueductSluice sluice) || sluice.IsOpen) continue;
                if (!(api.World.BlockAccessor.GetBlock(position) is Block block)
                    || string.IsNullOrEmpty(Orientation(block))) continue;
                BlockFacing shutFace = BlockFacing.FromFirstLetter(Orientation(block)[0]);
                BlockPos neighbour = position.AddCopy(shutFace);
                BlockPos opposite = position.Equals(from) ? to : from;
                if (neighbour.Equals(opposite)) return true;
            }
            // Vertical flow is never uphill.
            return to.Y > from.Y;
        }

        private HashSet<BlockPos> CollectComponent(BlockPos start)
        {
            var members = new HashSet<BlockPos>();
            var queue = new Queue<BlockPos>();
            queue.Enqueue(start.Copy());
            while (queue.Count > 0)
            {
                var pos = queue.Dequeue();
                if (members.Contains(pos) || Entity(pos) == null) continue;
                members.Add(pos.Copy());
                foreach (var next in Connections(pos))
                    if (!members.Contains(next)) queue.Enqueue(next);
            }
            return members;
        }

        private static IEnumerable<BlockPos> Ordered(IEnumerable<BlockPos> points)
        {
            return points.OrderBy(p => p.Y).ThenBy(p => p.X).ThenBy(p => p.Z);
        }

        private bool ValidWater(BlockPos position, int minimum)
        {
            if (!IsLoaded(position)) return false;
            var fluid = api.World.BlockAccessor.GetBlock(position, BlockLayersAccess.Fluid);
            return (fluid is BlockWater || fluid is BlockWaterflowing)
                && fluid.LiquidLevel >= minimum;
        }

        private bool ValidWaterfall(BlockPos position)
        {
            if (!IsLoaded(position)) return false;
            var fluid = api.World.BlockAccessor.GetBlock(position, BlockLayersAccess.Fluid);
            return fluid is BlockWaterfall && fluid.LiquidLevel >= 6;
        }

        private State FindInput(BlockPos pos)
        {
            Block fluid = null;
            BlockPos input = null;
            BlockEntityAqueduct be = Entity(pos);

            // A supplying neighbour may be in an unloaded chunk. Preserve the
            // serialized supply and rapids state rather than treating an unloaded
            // boundary as a newly disconnected source.
            if (be != null && be.HasWaterSource && be.WaterSourcePos != null
                && !IsLoaded(be.WaterSourcePos))
            {
                return new State
                {
                    Input = be.WaterSourcePos.Copy(),
                    Parent = be.WaterSourcePos.Copy(),
                    Fluid = api.World.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid),
                    Rapids = be.CarriesRapids,
                    Level = be.WaterLevel
                };
            }

            // Source sitting inside the channel. A transported level-6 cell is not a source.
            if (ValidWater(pos, 7) && (be == null || !be.HasWaterSource
                || be.WaterSourcePos == null || be.WaterSourcePos.Equals(pos)))
            {
                input = pos.Copy();
            }
            else if (ValidWater(pos.UpCopy(), 7) || ValidWaterfall(pos.UpCopy()))
            {
                input = pos.UpCopy();
            }
            else
            {
                foreach (var face in Faces)
                {
                    var other = pos.AddCopy(face);
                    if (!(api.World.BlockAccessor.GetBlock(pos) is Block aqueduct)
                        || !AlongAxis(aqueduct, face)) continue;
                    if (Entity(other)!=null) continue;
                    if (ValidWater(other, 7) || ValidWaterfall(other))
                    {
                        input = other;
                        break;
                    }
                }
            }

            if (input == null) return null;
            fluid = api.World.BlockAccessor.GetBlock(input, BlockLayersAccess.Fluid);
            bool rapids = fluid?.Code?.Path?.StartsWith("rapidwater") == true;
            return new State { Input = input, Parent = input, Fluid = fluid,
                Rapids = rapids, Level = input.Equals(pos) ? 7 : 6 };
        }

        private void Recalculate(HashSet<BlockPos> component)
        {
            long networkId = component.Select(Entity).Where(e => e != null && Hooks.Id(e) > 0)
                .Select(e => Hooks.Id(e)).DefaultIfEmpty(0).Min();
            if (networkId == 0) networkId = ++nextNetworkId;
            var states = new Dictionary<BlockPos, State>();
            var queue = new Queue<BlockPos>();

            // All genuine external inputs are roots. Multiple inputs resolve by
            // deterministic breadth-first reachability, not neighbour tick order.
            foreach (var pos in Ordered(component))
            {
                var source = FindInput(pos);
                if (source == null) continue;
                states[pos] = source;
                queue.Enqueue(pos);
            }
            while (queue.Count > 0)
            {
                var parent = queue.Dequeue();
                var upstream = states[parent];
                foreach (var child in Ordered(Connections(parent)))
                {
                    if (!component.Contains(child) || states.ContainsKey(child) || GateBlocks(parent, child)) continue;
                    states[child] = new State
                    {
                        Parent = parent.Copy(), Input = upstream.Input,
                        Fluid = upstream.Fluid, Rapids = upstream.Rapids, Level = 6
                    };
                    queue.Enqueue(child);
                }
            }

            // Commit after evaluating the entire directed tree. No child reads the
            // transient state of another block during the computation.
            foreach (var pos in Ordered(component))
            {
                var entity = Entity(pos);
                if (entity == null) continue;
                Hooks.SetId(entity, networkId);
                states.TryGetValue(pos, out var state);
                Hooks.Apply(entity, api, state?.Parent, state?.Fluid,
                    state?.Level ?? 0, state?.Rapids ?? false);
            }
        }
    }
}
