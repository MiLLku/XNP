using System;
using System.Collections.Generic;
using UnityEngine;

internal static class ExplorationStampPlacement
{
    private const int MinimumSeparation = 22;

    internal sealed class Rule
    {
        public readonly string Name;
        public readonly StampData Stamp;
        public readonly int Count;
        public readonly Vector2Int Depth;
        public readonly Vector2Int Offset;
        public readonly string Stratum;

        public Rule(string key, string name, int count, Vector2Int depth, Vector2Int offset,
            Vector2Int size, string stratum = null)
        {
            Name = name;
            Count = count;
            Depth = depth;
            Offset = offset;
            Stratum = stratum;
            Stamp = new StampData { key = key, size = size };
            for (int x = 0; x < size.x; x++)
            for (int y = 0; y < size.y; y++)
                Stamp.elements.Add(new StampElement { position = new Vector2Int(x, y), type = TypeObjectTile.Tile, id = (int)TileType.Air });
        }
    }

    private static readonly Rule[] rules =
    {
        new Rule("EXP_FIELD_SUPPLIES", "현장 구급 보급함", 2, new Vector2Int(18, 48),
            new Vector2Int(-80, 80), new Vector2Int(3, 3)),
        new Rule("EXP_WEST_HUNTER", "서쪽 사냥꾼의 은닉처", 2, new Vector2Int(35, 78),
            new Vector2Int(-150, -66), new Vector2Int(4, 3)),
        new Rule("EXP_EAST_OUTPOST", "동쪽 관측소 보급함", 2, new Vector2Int(52, 94),
            new Vector2Int(70, 160), new Vector2Int(5, 3)),
        new Rule("EXP_CAVE_CACHE", "동굴 정찰대 보급함", 2, new Vector2Int(82, 120),
            new Vector2Int(-110, 110), new Vector2Int(5, 3)),
        new Rule("EXP_DEEP_VAULT", "심부 공구 보관함", 1, new Vector2Int(115, 159),
            new Vector2Int(-160, 160), new Vector2Int(5, 4), stratum: "Deep"),
        new Rule("EXP_EDGE_RELIC", "침식 경계의 봉인함", 1, new Vector2Int(100, 155),
            new Vector2Int(148, 205), new Vector2Int(4, 4)),
    };

    internal static bool TryGetRule(string key, out Rule rule)
    {
        rule = Array.Find(rules, entry => entry.Stamp.key == key);
        return rule != null;
    }

    internal static void Place(MapGenerator generator, MapStamper stamper, int[] surface,
        List<ExplorationSiteSaveData> sites)
    {
        var rng = new System.Random(generator.ActiveSeed ^ 424693);
        var choices = new List<(Rule rule, List<(Vector2Int origin, int cut)> cells)>();
        foreach (var rule in rules)
            choices.Add((rule, FindCandidates(generator, surface, rule)));

        // 후보가 적은 조건부터 선택해 넓은 조건이 자리를 먼저 가져가지 않게 한다.
        choices.Sort((a, b) =>
        {
            int byCount = a.cells.Count.CompareTo(b.cells.Count);
            return byCount != 0 ? byCount : string.CompareOrdinal(a.rule.Stamp.key, b.rule.Stamp.key);
        });

        foreach (var choice in choices)
        {
            var rule = choice.rule;
            for (int placed = 0; placed < rule.Count; placed++)
            {
                int leastCut = int.MaxValue;
                var best = new List<Vector2Int>();
                foreach (var cell in choice.cells)
                {
                    if (cell.cut > leastCut) continue;
                    var center = cell.origin + new Vector2Int(rule.Stamp.size.x / 2, 0);
                    if (sites.Exists(site => (center - new Vector2Int(site.x, site.y)).sqrMagnitude < MinimumSeparation * MinimumSeparation))
                        continue;
                    if (cell.cut < leastCut)
                    {
                        leastCut = cell.cut;
                        best.Clear();
                    }
                    best.Add(cell.origin);
                }

                if (best.Count == 0) break;
                var origin = best[rng.Next(best.Count)];
                stamper.PlaceStamp(rule.Stamp, origin);
                sites.Add(new ExplorationSiteSaveData
                {
                    stampKey = rule.Stamp.key,
                    x = origin.x + rule.Stamp.size.x / 2,
                    y = origin.y
                });
            }
        }
    }

    private static List<(Vector2Int origin, int cut)> FindCandidates(MapGenerator generator, int[] surface, Rule rule)
    {
        var map = generator.GameMapInstance;
        var fluids = FluidManager.instance;
        var size = rule.Stamp.size;
        var result = new List<(Vector2Int origin, int cut)>();
        int center = generator.StartingRoomX;
        int first = Mathf.Max(2, center + rule.Offset.x - size.x / 2);
        int last = Mathf.Min(GameMap.MAP_WIDTH - size.x - 2, center + rule.Offset.y - size.x / 2);
        for (int x = first; x <= last; x += 2)
        {
            int middle = x + size.x / 2;
            for (int depth = rule.Depth.x; depth <= rule.Depth.y; depth += 2)
            {
                int y = surface[middle] - depth;
                if (y < 2 || y + size.y >= GameMap.MAP_HEIGHT) continue;
                if (rule.Stratum != null && generator.StrataAt(middle, y)?.codeName != rule.Stratum) continue;
                int cut = CountRockToClear(map, fluids, new Vector2Int(x, y), size);
                if (cut >= 0) result.Add((new Vector2Int(x, y), cut));
            }
        }
        return result;
    }

    private static int CountRockToClear(GameMap map, FluidManager fluids, Vector2Int origin, Vector2Int size)
    {
        int cut = 0;
        for (int x = origin.x; x < origin.x + size.x; x++)
        {
            if (map.IsPassableTile(x, origin.y - 1)) return -1;
            for (int y = origin.y; y < origin.y + size.y; y++)
            {
                if (map.IsTileOccupied(x, y) || (fluids != null && fluids.GetFluid(x, y) != FluidType.None))
                    return -1;
                switch ((TileType)map.TileGrid[x, y])
                {
                    case TileType.Air:
                        break;
                    case TileType.Dirt:
                    case TileType.Stone:
                    case TileType.CaveStone:
                    case TileType.DeepStone:
                        cut++;
                        break;
                    default:
                        return -1;
                }
            }
        }
        return cut;
    }
}
