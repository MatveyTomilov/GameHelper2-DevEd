namespace Radar
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Numerics;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameOffsets.Objects.States.InGameState;

    internal sealed class RedValeObelisks
    {
        internal const string Name = "Obelisk of Rust";
        private const string EntityPath = "Metadata/Terrain/Gallows/Act1/1_5/Objects/QuestChestBase";
        private const string RiverFeature = "Metadata/Terrain/Woods/Features_RedvaleRiver/";
        private const string Transition = "Metadata/Terrain/Woods/AreaTransitions/redvale_transition_02_redvale.tdtx:0-y:0";
        private const string ForcedBlank = "Metadata/Terrain/forced_blank.tdtx:0-y:0";
        private const float MatchRadiusSquared = 16f;

        // Room 17's forced cells after the flip/quarter-turn of the sampled redvale_e1 layout.
        private static readonly (int X, int Y)[] StreamRoomBlanks =
        [
            (1, 2), (1, 3), (1, 4), (1, 5), (2, 2), (2, 3), (2, 4),
            (2, 5), (3, 5), (6, 5), (7, 4), (7, 5), (8, 5),
        ];

        private readonly List<Vector2> terrainTargets = [];
        private readonly Dictionary<Vector2, bool> observedTargets = [];
        private readonly List<Vector2> targets = [];
        private Dictionary<string, List<Vector2>>? terrain;
        private IntPtr areaAddress;
        private string? areaHash;
        private long nextRefresh;

        internal IReadOnlyList<Vector2> Targets => this.targets;

        internal void Update(string areaId, AreaInstance area)
        {
            if (areaId != "G1_5")
            {
                if (this.areaAddress != IntPtr.Zero) this.Reset();
                return;
            }

            if (area.Address != this.areaAddress || area.AreaHash != this.areaHash)
            {
                this.Reset();
                this.areaAddress = area.Address;
                this.areaHash = area.AreaHash;
            }

            if (area.TgtTilesLocations != this.terrain)
            {
                this.terrain = area.TgtTilesLocations;
                this.ReadTerrainTargets(this.terrain);
                this.nextRefresh = 0;
            }

            long now = Environment.TickCount64;
            if (now < this.nextRefresh) return;
            this.nextRefresh = now + 250;
            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.IsValid || entity.Path != EntityPath || !entity.TryGetComponent<Render>(out var render))
                    continue;

                var point = new Vector2(render.GridPosition.X, render.GridPosition.Y);
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || point.X <= 0 || point.Y <= 0)
                    continue;

                bool finished = entity.TryGetComponent<MinimapIcon>(out var icon) && icon.IconName == "RustObeliskInactive";
                if (!finished && entity.TryGetComponent<StateMachine>(out var states))
                    finished = states.States.Any(state => state.Value > 0 && (state.Name is "activate" or "quest_drop"));
                this.observedTargets[point] = finished;
            }

            this.targets.Clear();
            foreach (var point in this.terrainTargets)
                if (!this.observedTargets.Keys.Any(observed => Vector2.DistanceSquared(observed, point) <= MatchRadiusSquared))
                    this.targets.Add(point);
            foreach (var (point, finished) in this.observedTargets)
                if (!finished) this.targets.Add(point);
        }

        private void Reset()
        {
            this.areaAddress = IntPtr.Zero;
            this.areaHash = null;
            this.terrain = null;
            this.nextRefresh = 0;
            this.terrainTargets.Clear();
            this.observedTargets.Clear();
            this.targets.Clear();
        }

        private void ReadTerrainTargets(Dictionary<string, List<Vector2>> tiles)
        {
            this.terrainTargets.Clear();
            // The e1 graph has a curve6 encounter, tagged entrance and curve5 in this arrangement.
            // Other graphs and room variants use live quest objects until their terrain is verified.
            int tile = TileStructure.TileToGridConversion;
            if (!tiles.TryGetValue(RiverFeature + "curve6.tdtx:0-y:0", out var center) ||
                center is not [var origin] ||
                !tiles.TryGetValue(Transition, out var entrance) ||
                entrance is not [var entrancePoint] || entrancePoint - origin != new Vector2(6, -24) * tile ||
                !tiles.TryGetValue(RiverFeature + "curve5.tdtx:0-y:0", out var river) ||
                river is not [var riverPoint] || riverPoint - origin != new Vector2(-9, -21) * tile)
                return;

            // Positions are relative to the recognised live tiles, using the room placements for
            // encounter_4, encounter_3 and encounter_17 from the Steam 0.5.5h terrain data.
            this.terrainTargets.Add(origin + new Vector2(94.5f, 9 * tile - 80.5f));
            if (!tiles.TryGetValue(ForcedBlank, out var blanks)) return;
            var blankTiles = blanks.ToHashSet();
            var rockRoom = origin + new Vector2(-12, -36) * tile;
            if (Enumerable.Range(3, 6).All(y => Enumerable.Range(0, 3)
                    .All(x => blankTiles.Contains(rockRoom + new Vector2(x, y) * tile))) &&
                !blankTiles.Contains(rockRoom + new Vector2(3, 4) * tile))
                this.terrainTargets.Add(rockRoom + new Vector2(9 * tile - 170.5f, 9 * tile - 103.5f));

            var streamRoom = origin + new Vector2(-19, -7) * tile;
            if (StreamRoomBlanks.All(cell => blankTiles.Contains(streamRoom + new Vector2(cell.X, cell.Y) * tile)) &&
                !blankTiles.Contains(streamRoom + new Vector2(4, 4) * tile))
                this.terrainTargets.Add(streamRoom + new Vector2(9 * tile - 157.5f, 6 * tile - 60.5f));
        }
    }
}
