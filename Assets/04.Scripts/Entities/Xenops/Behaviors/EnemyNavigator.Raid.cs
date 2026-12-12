using System;
using System.Collections.Generic;
using UnityEngine;

public partial class EnemyNavigator
{
    internal bool UsesLocalRaidTactics => PreferBuildings && !IsGuarding;
    internal Func<Vector2, Component, bool> CanRaidAttackFrom { private get; set; }
    internal bool UsesRangedAttacks { private get; set; }

    private class RaidSearch
    {
        public Component target;
        public List<Vector2Int> attackPath;
        public Building wall;
        public List<Vector2Int> wallPath;
        public float wallDistance = float.PositiveInfinity;
        public List<Vector2Int> approachPath;
        public float approachDistance;
    }

    private void PlanLocalRaid(Vector2Int foot, bool canBuild)
    {
        Vector2 here = transform.position;
        int radius = Mathf.Max(1, Mathf.CeilToInt(EngageRadius));
        var staff = new List<Employee>();
        var buildings = new List<Building>();
        var downedTiles = new HashSet<Vector2Int>();
        foreach (var employee in EmployeeManager.instance.AllEmployees)
        {
            if (CombatTargeting.IsTargetable(employee)) staff.Add(employee);
            else if (employee != null && employee.IsDowned) downedTiles.Add(FootOf(employee.transform.position));
        }
        staff.Sort((a, b) => CombatTargeting.EffectiveDistance(here, a)
            .CompareTo(CombatTargeting.EffectiveDistance(here, b)));

        foreach (var building in UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
            if (building != null && building.CanTakeDamage) buildings.Add(building);
        buildings.Sort((a, b) => DistanceToBuilding(here, a).CompareTo(DistanceToBuilding(here, b)));

        // 먼저 가장 가까운 건설물 쪽으로 전진한다.
        Vector2 approach = buildings.Count > 0 ? BuildingSurface(here, buildings[0])
            : staff.Count > 0 ? (Vector2)staff[0].transform.position : here;
        var farGoals = new List<Vector2Int>();   // 주변에서 더 다가갈 자리가 없을 때 돌아서라도 갈 곳
        for (int i = 0; i < Mathf.Min(buildings.Count, MAX_BREACH_TARGETS); i++) farGoals.Add(FootOf(buildings[i].transform.position));
        for (int i = 0; i < Mathf.Min(staff.Count, MAX_BREACH_TARGETS); i++) farGoals.Add(FootOf(staff[i].transform.position));
        staff.RemoveAll(e => !InRaidArea(foot, FootOf(e.transform.position), radius));
        buildings.RemoveAll(b => !InRaidArea(foot, Vector2Int.FloorToInt(BuildingSurface(here, b)), radius));

        var immediate = FindRaidAttack(here, staff, buildings, includeWalls: true);
        if (immediate != null) { SelectRaidAttack(immediate); return; }

        var walk = SearchRaidArea(_walkFinder, foot, radius, approach, staff, buildings, downedTiles);
        if (walk.target != null) { SelectRaidAttack(walk.target, walk.attackPath); return; }
        var build = canBuild ? SearchRaidArea(_buildFinder, foot, radius, approach, staff, buildings, downedTiles) : null;
        if (build?.target != null)
        {
            _routeFinder = _buildFinder;
            SelectRaidAttack(build.target, build.attackPath);
            return;
        }

        var wall = build != null && build.wallDistance < walk.wallDistance ? build : walk;
        if (wall.wall != null)
        {
            if (wall == build) _routeFinder = _buildFinder;
            SelectRaidAttack(wall.wall, wall.wallPath);
            return;
        }

        var advance = build != null && build.approachDistance < walk.approachDistance ? build : walk;
        if (advance.approachPath != null)
        {
            if (advance == build) _routeFinder = _buildFinder;
            _path.AddRange(advance.approachPath);
            return;
        }
        if (TryBackAwayFromFloor(foot)) return;

        // 자연 지형에 갇힌 땅굴 적은 건설물 쪽으로 굴을 낼 수 있다.
        if (_xenops != null && _xenops.Data != null && _xenops.Data.canDigTerrain)
        {
            var finder = _digFinder;
            var dig = SearchRaidArea(finder, foot, radius, approach, null, null, downedTiles);
            // 빈 굴 한가운데 발판 위라면 파기만으로도, 발판만으로도 다가갈 수 없다 — 둘을 함께 쓴다.
            if (dig.approachPath == null && canBuild)
            {
                finder = _digBuildFinder;
                dig = SearchRaidArea(finder, foot, radius, approach, null, null, downedTiles);
            }
            var digPath = dig.approachPath;
            // 부술 수 없는 바닥 바로 밑이면 어느 쪽으로 파도 건설물에서 멀어져 그 자리에 멈췄다 — 멀리 돌아가는 굴이라도 낸다.
            for (int i = 0; digPath == null && i < farGoals.Count; i++)
            {
                finder = _digFinder;
                digPath = FindForcedPath(finder, foot, farGoals[i]);
                if (digPath != null || !canBuild) continue;
                finder = _digBuildFinder;
                digPath = FindForcedPath(finder, foot, farGoals[i]);
            }
            if (digPath != null)
            {
                _routeFinder = finder;
                _path.AddRange(digPath);
                _digPath = true;
                TargetBuilding = FirstBlockingBuildingOnPath();
                if (TargetBuilding != null) TrimPathBefore(TargetBuilding);
            }
        }
    }

    private RaidSearch SearchRaidArea(TilePathfinder finder, Vector2Int foot, int radius, Vector2 approach,
        List<Employee> staff, List<Building> buildings, HashSet<Vector2Int> downedTiles)
    {
        Vector2 here = RaidStandingPosition(foot);
        var search = new RaidSearch { approachDistance = (here - approach).sqrMagnitude };
        var queue = new Queue<(Vector2Int tile, int steps)>();
        var parents = new Dictionary<Vector2Int, Vector2Int> { [foot] = foot };
        queue.Enqueue((foot, 0));
        while (queue.Count > 0)
        {
            var (cell, steps) = queue.Dequeue();
            Vector2 position = RaidStandingPosition(cell);
            if (steps > 0)
            {
                var target = staff != null ? FindRaidAttack(position, staff, buildings, includeWalls: false) : null;
                if (target != null)
                {
                    search.target = target;
                    search.attackPath = RaidPathTo(cell, foot, parents);
                    return search;
                }
                if (buildings != null && CanRaidAttackFrom != null)
                    foreach (var building in buildings)
                    {
                        float distance = DistanceToBuilding(here, building);
                        if (distance >= search.wallDistance || !IsWallTile(building) ||
                            !CanRaidAttackFrom(position, building)) continue;
                        search.wall = building;
                        search.wallDistance = distance;
                        search.wallPath = RaidPathTo(cell, foot, parents);
                    }

                float remaining = (position - approach).sqrMagnitude;
                if (remaining < search.approachDistance)
                {
                    search.approachDistance = remaining;
                    search.approachPath = RaidPathTo(cell, foot, parents);
                }
            }

            // 경유점도 범위에 들어야 하며 짧은 구간 안에서만 우회한다.
            if (steps >= radius * 2) continue;
            foreach (var next in finder.GetMovementNeighbors(cell))
            {
                if (!InRaidArea(foot, next, radius) || parents.ContainsKey(next) || downedTiles?.Contains(next) == true ||
                    !CanUseFloorStep(finder, next) ||
                    (!finder.DigMode && (IsClosedDoor(next) || IsClosedDoor(next + Vector2Int.up))))
                    continue;
                parents.Add(next, cell);
                queue.Enqueue((next, steps + 1));
            }
        }
        return search;
    }

    private Component FindRaidAttack(Vector2 position, List<Employee> staff, List<Building> buildings, bool includeWalls)
    {
        if (CanRaidAttackFrom == null) return null;
        foreach (var employee in staff)
            if (CanRaidAttackFrom(position, employee)) return employee;
        if (buildings == null) return null;
        foreach (var building in buildings)
            if ((includeWalls || !IsWallTile(building)) && CanRaidAttackFrom(position, building)) return building;
        return null;
    }

    private void CheckMovingEngagement()
    {
        if (IsLured || CanRaidAttackFrom == null || EmployeeManager.instance == null) return;
        Vector2 here = transform.position;
        float radius = EngageRadius;
        bool CanChase(Employee employee)
        {
            if (!CombatTargeting.IsTargetable(employee)) return false;
            if (IsGuarding && Vector2.Distance(employee.transform.position, GuardAnchor.Value) > GuardRadius)
                return false;
            return Vector2.Distance(here, employee.transform.position) <= radius;
        }

        Employee next = null;
        float closest = float.PositiveInfinity;
        if (!UsesRangedAttacks)
        {
            _chaseCandidates.RemoveWhere(employee => !CanChase(employee));
            if (CanChase(_targetEmployee)) _chaseCandidates.Add(_targetEmployee);
        }
        foreach (var employee in EmployeeManager.instance.AllEmployees)
        {
            if (!CombatTargeting.IsTargetable(employee) ||
                (IsGuarding && Vector2.Distance(employee.transform.position, GuardAnchor.Value) > GuardRadius)) continue;
            float distance = CombatTargeting.EffectiveDistance(here, employee);
            if (distance >= closest) continue;
            if (UsesRangedAttacks ? !CanRaidAttackFrom(here, employee) :
                employee == _targetEmployee || _chaseCandidates.Contains(employee) || !CanChase(employee)) continue;
            next = employee;
            closest = distance;
        }

        if (UsesRangedAttacks)
        {
            // 이동 경로를 남겨 둔 채 지금 자리에서 사격한다.
            _rangedEngagement = next;
            return;
        }
        if (next == null) return;
        _chaseCandidates.Add(next);
        if (CanRaidAttackFrom(here, next))
        {
            _path.Clear();
            SelectRaidAttack(next);
            _repathTimer = REPATH_INTERVAL;
            return;
        }
        var stand = StandCell();
        if (!stand.HasValue) return;
        var start = stand.Value;
        var pursuit = SearchRaidArea(_walkFinder, start, Mathf.Max(1, Mathf.CeilToInt(radius)),
            next.transform.position, new List<Employee> { next }, null, null);
        if (pursuit.target == null) return;
        _path.Clear();
        _routeFinder = _walkFinder;
        _lastPathCell = start;
        _pathNavVersion = _finderMap.NavVersion;
        _digPath = false;
        SelectRaidAttack(pursuit.target, pursuit.attackPath);
    }

    private void SelectRaidAttack(Component target, List<Vector2Int> path = null)
    {
        TargetEmployee = target as Employee;
        TargetBuilding = target as Building;
        if (path != null) _path.AddRange(path);
    }

    private static bool InRaidArea(Vector2Int origin, Vector2Int cell, int radius) =>
        Mathf.Abs(cell.x - origin.x) <= radius && Mathf.Abs(cell.y - origin.y) <= radius;

    private static Vector2 RaidStandingPosition(Vector2Int cell) => cell + new Vector2(0.5f, 0.27f);

    private static List<Vector2Int> RaidPathTo(Vector2Int cell, Vector2Int start,
        Dictionary<Vector2Int, Vector2Int> parents)
    {
        var path = new List<Vector2Int>();
        for (; cell != start; cell = parents[cell]) path.Add(cell);
        path.Reverse();
        return path;
    }

    private static bool IsWallTile(Building building) =>
        building.buildingData.category == BuildingCategory.Infrastructure &&
        (building.buildingData.blocksMovement || building.GetComponent<Door>() != null ||
         building.GetComponent<FloorTile>()?.IsPassable() == false);

    private static bool IsClosedDoor(Vector2Int cell)
    {
        var building = Building.GetBuildingAt(cell);
        return building != null && building.TryGetComponent<Door>(out var door) && !door.IsPassable;
    }

    internal static Vector2 BuildingSurface(Vector2 from, Building building, float inset = 0f)
    {
        Vector2 position = building.transform.position;
        Vector2 size = building.buildingData != null ? (Vector2)building.buildingData.size : Vector2.one;
        return new Vector2(Mathf.Clamp(from.x, position.x + inset, position.x + size.x - inset),
            Mathf.Clamp(from.y, position.y + inset, position.y + size.y - inset));
    }

    private bool CanUseFloorStep(TilePathfinder finder, Vector2Int tile)
    {
        if (_blockedFloors.Count == 0) return true;
        if (_blockedFloors.Exists(entry => entry.cell == tile)) return false;
        return !finder.BuildMode || !finder.NeedsBuiltFloor(tile) ||
            !_blockedFloors.Exists(entry => entry.cell == tile + Vector2Int.down);
    }

    private bool TryBackAwayFromFloor(Vector2Int foot)
    {
        if (!_floorToBackAwayFrom.HasValue) return false;
        var floor = _floorToBackAwayFrom.Value;
        if (_rb == null || !ErosionFloorField.HasBodyAt(floor, _rb))
        {
            _floorToBackAwayFrom = null;
            return false;
        }

        Vector2Int? retreat = null;
        int bestHeightChange = int.MaxValue;
        foreach (var next in _walkFinder.GetMovementNeighbors(foot))
        {
            if (Mathf.Abs(next.x - floor.x) <= Mathf.Abs(foot.x - floor.x)) continue;
            int heightChange = Mathf.Abs(next.y - foot.y);
            if (heightChange >= bestHeightChange) continue;
            retreat = next;
            bestHeightChange = heightChange;
        }
        if (!retreat.HasValue) return false;
        _path.Add(retreat.Value);
        return true;
    }
}
