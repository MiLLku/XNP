using UnityEngine;

/// <summary>
/// 원거리 공격 즉시 판정 — 발사 순간 사선을 따라 맞을 대상을 정하고 바로 피해를 준다 (투사체 오브젝트 없음).
///   - 직원(아군) 사격: 대상까지 지형·닫힌 문에 막히지 않고 명중 판정에 성공하면 명중
///   - 적 침식 사격: 사선 위 처음 닿는 직원·건물·지형에 기존 투사체와 같은 효과 (직원 침식·체력, 건물 피해, 지형 파괴)
/// 연출은 짧은 탄도선만 (TRACER_SECONDS).
/// </summary>
public static class RangedShot
{
    public const float TRACER_SECONDS = 0.1f;

    private static Material _tracerMaterial;

    /// <summary>
    /// from→to 사이를 지형(이동 차단 칸)·건설 바닥(돌·나무 바닥, 캣워크·다리)·닫힌 문이 막으면 처음 막힌 지점을 돌려준다.
    /// 선이 지나는 칸을 빠짐없이 따라간다 (모서리만 스치는 칸도). 쏜 자리 칸은 막지 않는다.
    /// </summary>
    public static bool IsBlocked(Vector2 from, Vector2 to, out Vector2 blockPoint)
    {
        blockPoint = to;
        var map = MapGenerator.instance != null ? MapGenerator.instance.GameMapInstance : null;
        if (map == null) return false;

        Vector2 d = to - from;
        float len = d.magnitude;
        if (len < 0.01f) return false;

        // 격자 순회 (Amanatides–Woo)
        var cell = Cell(from);
        var end = Cell(to);
        int stepX = d.x > 0 ? 1 : -1, stepY = d.y > 0 ? 1 : -1;
        float tDeltaX = Mathf.Abs(d.x) > 1e-6f ? Mathf.Abs(1f / d.x) : float.MaxValue;
        float tDeltaY = Mathf.Abs(d.y) > 1e-6f ? Mathf.Abs(1f / d.y) : float.MaxValue;
        float tMaxX = Mathf.Abs(d.x) > 1e-6f ? ((stepX > 0 ? cell.x + 1 - from.x : from.x - cell.x) * tDeltaX) : float.MaxValue;
        float tMaxY = Mathf.Abs(d.y) > 1e-6f ? ((stepY > 0 ? cell.y + 1 - from.y : from.y - cell.y) * tDeltaY) : float.MaxValue;

        for (int guard = 0; guard < 256 && cell != end; guard++)
        {
            float t;
            if (tMaxX < tMaxY) { t = tMaxX; cell.x += stepX; tMaxX += tDeltaX; }
            else               { t = tMaxY; cell.y += stepY; tMaxY += tDeltaY; }
            if (t > 1f) break;
            if (BlocksShot(map, cell)) { blockPoint = from + d * t; return true; }
        }
        return false;
    }

    private static Vector2Int Cell(Vector2 p) => new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y));

    private static bool BlocksShot(GameMap map, Vector2Int c)
    {
        if (c.x < 0 || c.y < 0 || c.x >= GameMap.MAP_WIDTH || c.y >= GameMap.MAP_HEIGHT) return true;
        if (!map.IsPassableTile(c.x, c.y)) return true;
        if (map.DoesTileBlockMovement(c.x, c.y)) return true;
        // 캣워크·다리처럼 지나다닐 수 있게 지은 바닥도 총알은 막는다 (사다리는 통과)
        var floor = FloorTile.GetFloorTileAt(c);
        if (floor != null && !floor.IsPassable()) return true;
        var b = Building.GetBuildingAt(c);
        var door = b != null ? b.GetComponent<Door>() : null;
        return door != null && !door.IsPassable;
    }

    /// <summary>빗나간 사격의 방향 — 대상 옆으로 missSpreadDegrees만큼 비껴 간다</summary>
    public static Vector2 MissDirection(Vector2 dir)
    {
        var cfg = EmployeeManager.instance != null ? EmployeeManager.instance.CombatConfig : null;
        float spread = (cfg != null ? cfg.missSpreadDegrees : 12f) * (Random.value < 0.5f ? -1f : 1f) * Random.Range(0.6f, 1f);
        return Quaternion.Euler(0f, 0f, spread) * dir;
    }

    /// <summary>짧게 보였다 사라지는 탄도선</summary>
    public static void DrawTracer(Vector2 from, Vector2 to, Color color)
    {
        if (_tracerMaterial == null)
        {
            var shader = Shader.Find("Sprites/Default");
            if (shader == null) return;
            _tracerMaterial = new Material(shader);
        }
        var go = new GameObject("ShotTracer");
        var line = go.AddComponent<LineRenderer>();
        line.sharedMaterial = _tracerMaterial;
        line.sortingOrder = 300;
        line.useWorldSpace = true;
        line.positionCount = 2;
        line.SetPosition(0, from);
        line.SetPosition(1, to);
        line.startColor = color;
        line.endColor = new Color(color.r, color.g, color.b, color.a * 0.4f);
        line.startWidth = line.endWidth = 0.05f;
        UnityEngine.Object.Destroy(go, TRACER_SECONDS);
    }

    // ─────────────────────────────────────────────
    #region 적 침식 사격

    /// <summary>
    /// 적 침식 사격 — origin에서 dir 방향 maxDistance까지 처음 닿는 직원·건물·지형에 효과를 준다.
    /// 다른 적과 트리거는 지나간다. 돌려주는 값은 사선이 끝난 지점(탄도선용).
    /// </summary>
    public static Vector2 FireErosionShot(Xenops owner, Vector2 origin, Vector2 dir, float maxDistance,
                                          float erosion, float healthDamage, float structureDamage,
                                          Building intendedBuilding = null)
    {
        dir = dir.normalized;
        var hits = Physics2D.RaycastAll(origin, dir, maxDistance);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        GameObject self = owner != null ? owner.gameObject : null;

        foreach (var hit in hits)
        {
            var col = hit.collider;
            if (col == null) continue;
            if (self != null && (col.gameObject == self || col.transform.IsChildOf(self.transform))) continue;

            var emp = col.GetComponentInParent<Employee>();
            if (emp != null)
            {
                if (emp.State == EmployeeState.Dead) continue;
                HitEmployee(emp, owner, erosion, healthDamage);
                return hit.point;
            }
            if (col.GetComponentInParent<Xenops>() != null) continue;

            var building = col.GetComponentInParent<Building>();
            if (building != null)
            {
                // 사다리 같은 통과형 건물도 직접 노린 탄은 맞힐 수 있다.
                if (col.isTrigger && building != intendedBuilding && building.GetComponent<Door>() == null) continue;
                HitBuilding(building, structureDamage);
                return hit.point;
            }

            if (col.isTrigger) continue;
            if (col.GetComponent<UnityEngine.Tilemaps.Tilemap>() != null || col.GetComponentInParent<UnityEngine.Tilemaps.Tilemap>() != null)
            {
                HitTile(hit.point + dir * 0.1f);
                return hit.point;
            }
        }
        return origin + dir * maxDistance;
    }

    public static void HitEmployee(Employee employee, Xenops owner, float erosion, float healthDamage)
    {
        if (employee == null || employee.State == EmployeeState.Dead) return;
        if (healthDamage > 0f) employee.ModifyHealth(-healthDamage);
        if (erosion > 0f)
            employee.ErosionController?.AddErosionFrom(owner, erosion, ErosionSource.PROJECTILE, "침식 사격 피격");
    }

    /// <summary>건설물(벽 등)에 구조물 피해. 체력이 0이 되면 Building이 스스로 파괴됨.</summary>
    public static void HitBuilding(Building building, float structureDamage)
    {
        if (building != null && structureDamage > 0f) building.TakeDamage(Mathf.CeilToInt(structureDamage));
    }

    /// <summary>맞은 지형 칸을 부순다 (채광과 달리 자원 드랍 없음)</summary>
    public static void HitTile(Vector2 worldPoint)
    {
        if (MapGenerator.instance == null) return;
        var gameMap = MapGenerator.instance.GameMapInstance;
        var mapRenderer = MapGenerator.instance.MapRendererInstance;
        if (gameMap == null || mapRenderer == null) return;

        int x = Mathf.FloorToInt(worldPoint.x), y = Mathf.FloorToInt(worldPoint.y);
        if (x < 0 || x >= GameMap.MAP_WIDTH || y < 0 || y >= GameMap.MAP_HEIGHT) return;

        int tileID = gameMap.TileGrid[x, y];
        if (tileID == 0 || tileID == 7) return; // 빈 칸·바닥 타일
        if (WorkSystemManager.instance != null && WorkSystemManager.instance.IsTileUnderWork(new Vector3Int(x, y, 0))) return;

        gameMap.SetTile(x, y, 0);
        gameMap.UnmarkTileOccupied(x, y);
        mapRenderer.UpdateTileVisual(x, y);
    }

    #endregion
}
