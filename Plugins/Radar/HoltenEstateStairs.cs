namespace Radar
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Numerics;

    internal sealed class HoltenEstateStairs
    {
        internal const string AreaId = "P1_6";
        internal const string Name = "Boss stairs";
        internal const string CacheKey = "holten-estate|boss-stairs";

        private const string Up = "Metadata/Terrain/Maps/Derelict/Tiles/StairsUp_01.tdtx:2-y:3";
        private const string Down = "Metadata/Terrain/Maps/Derelict/Tiles/HoltenBossStairsDown_01.tdtx:";
        private Dictionary<string, List<Vector2>>? terrain;
        private Vector2[] approaches = [];

        // The campaign's boss_entrance_upstairs room uses the multi-cell Down tile.
        // Its 0:0 anchor is a corner of the model, not the stair approach.
        internal static bool IsStairTile(string key) =>
            key.Equals(Up, StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith(Down, StringComparison.OrdinalIgnoreCase);

        internal Vector2[] GetApproaches(Dictionary<string, List<Vector2>> tiles)
        {
            if (this.terrain != tiles)
            {
                this.terrain = tiles;
                this.approaches = tiles.Where(tile => IsStairTile(tile.Key)).SelectMany(tile => tile.Value).Distinct().ToArray();
            }

            return this.approaches;
        }
    }
}
