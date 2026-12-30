# Hardcore Water: Aqueduct Networks Patch

Event-driven aqueduct network patch for **Vintage Story 1.22.7**, based on
[InfiniteRain/vs-hardcorewater-fork](https://github.com/InfiniteRain/vs-hardcorewater-fork)
commit `0b06a7111f8b5c86b80c24daa7697272ba706bdd` (mod version 1.4.7).

## Build

Every push to `main` launches [GitHub Actions](../../actions) to:

1. Download the exact upstream source revision.
2. Apply [the network patch](tools/apply_network_patch.py) and
   [network manager](network_patch/AqueductNetworkManager.cs).
3. Compile against the Vintage Story **1.22.7** dedicated server assemblies.
4. Publish `hardcorewaterforked_1.4.8-network.zip` as a workflow artifact.

The packaged mod retains the upstream mod ID and assets; **install it instead of**
the upstream 1.4.7 ZIP, never alongside it. **Back up your world before testing.**

## Network behavior

Each physically connected loaded aqueduct component receives a unique persistent
network ID. Water inputs seed a directed breadth-first tree. A T junction can
feed two downstream branches; visited nodes prevent cycles and opposite-direction
source acquisition. A closed sluice blocks its gated edge. All water states
are computed first, then applied together. There are **no per-aqueduct
recalculation timers**.

Network updates are initiated by placement, destruction, neighboring-block
changes and sluice interactions. Unloaded chunks are never traversed. A segment
whose recorded upstream position is unloaded retains its serialized supply
until the relevant chunk is loaded and the network can be resolved again.

## Implementation scope

The initial patch recomputes the **affected loaded network component** on each
relevant event. It does not yet perform a fully incremental subtree-only update
for every event. Flow-volume and pressure simulation are deliberately absent.

This is a development build. Compilation does **not** establish runtime
compatibility with every other water mod. Test bends, T-junctions, closed/open
sluices, water source loss, outlets and chunk reloads on a backed-up save.
