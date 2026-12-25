using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 받침(발밑 땅) 감시 — 받침이 사라진 건물은 '사용 불가', 땅이 돌아오면 복구 (사용자 결정 2026-11-24).
/// 물에 잠긴 건물도 같은 '사용 불가'로 둔다 (사용자 결정 2026-12-25) — 게임 시간 1초마다 전부 잰다.
/// 짓는 중인 현장도 같은 규칙으로 멈췄다가 이어 간다.
///
/// 규칙은 짓는 조건(ConstructionManager.CanPlaceAt)과 같다:
///   requiresFloorSupport 건물만, 맨 아래 줄 모든 칸의 gridY-1이 GameMap.IsSolidGround여야 한다.
///   차단 건물(FloorSupportGrid)이나 바닥 타일이 받쳐 줘도 된다 — 받쳐 주는 건물이 사용 불가가 돼도
///   발판은 그대로라 연쇄로 꺼지지 않는다.
///
/// 언제 다시 보나:
///   - GameMap.OnCellChanged (채굴·건설·철거·발판 점유 변화) → 그 열만
///   - GameMap.OnBulkChanged (맵 생성·세이브 복원) · 불러오기가 끝난 직후 → 전부
///   - 바닥 타일 등록/해제 (FloorTile 레지스트리는 칸 통지를 내지 않는다) → 그 열만
/// 불러오는 중에는 건너뛰고, 끝난 다음 프레임에 전부 다시 계산한다.
/// ConstructionManager.Update가 매 프레임 <see cref="Tick"/>을 부른다.
/// </summary>
public static class FoundationSupport
{
    private static GameMap _subscribed;
    private static bool _dirtyAll = true;
    private static bool _wasLoading;
    private const float FLOOD_INTERVAL = 1f;
    private static float _nextFlood;
    private static readonly HashSet<int> _dirtyColumns = new HashSet<int>();
    private static readonly HashSet<Building> _scratch = new HashSet<Building>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        _subscribed = null;
        _dirtyAll = true;
        _wasLoading = false;
        _nextFlood = 0f;
        _dirtyColumns.Clear();
        _scratch.Clear();
    }

    /// <summary>이 열의 받침이 바뀌었을 수 있다 (바닥 타일 등록/해제 등)</summary>
    public static void MarkColumn(int x) => _dirtyColumns.Add(x);

    /// <summary>모든 건물을 다시 본다</summary>
    public static void MarkAllDirty() => _dirtyAll = true;

    public static void Tick()
    {
        var map = MapGenerator.instance != null ? MapGenerator.instance.GameMapInstance : null;
        if (map == null) return;

        if (_subscribed != map)
        {
            if (_subscribed != null)
            {
                _subscribed.OnCellChanged -= HandleCellChanged;
                _subscribed.OnBulkChanged -= MarkAllDirty;
            }
            map.OnCellChanged += HandleCellChanged;
            map.OnBulkChanged += MarkAllDirty;
            _subscribed = map;
            _wasLoading = true;
            return; // 바닥 타일은 Start에서 등록된다 — 같은 프레임에 보면 멀쩡한 시작 건물이 받침을 잃은 것으로 나온다
        }

        bool loading = (SaveManager.instance != null && SaveManager.instance.IsLoading) || map.IsBulkChanging;
        if (loading) { _wasLoading = true; return; }
        if (_wasLoading) { _wasLoading = false; _dirtyAll = true; }

        TickFlood();

        if (!_dirtyAll && _dirtyColumns.Count == 0) return;

        _scratch.Clear();
        Building.CollectAll(_scratch);
        foreach (var b in _scratch)
        {
            if (b == null || !b.NeedsFloorSupport) continue;
            if (!_dirtyAll && !TouchesDirtyColumn(b.transform.position, b.buildingData)) continue;

            bool supported = b.HasFloorSupport(map);
            if (!supported && !b.IsFoundationLost) b.OnFoundationDestroyed();
            else if (supported && b.IsFoundationLost) b.RestoreFoundation();
        }
        _scratch.Clear();

        if (ConstructionManager.instance != null)
            foreach (var site in ConstructionManager.instance.ActiveConstructionSites)
            {
                if (site == null || site.BuildingData == null || !site.BuildingData.requiresFloorSupport || site.BuildingData.allowOverlap) continue;
                if (_dirtyAll || TouchesDirtyColumn(site.GridPosition, site.BuildingData))
                    site.SetFoundationLost(!Building.HasFloorSupport(map, site.BuildingData, site.GridPosition));
            }

        _dirtyAll = false;
        _dirtyColumns.Clear();
    }

    private static void TickFlood()
    {
        var fluid = FluidManager.instance;
        if (fluid == null || Time.time < _nextFlood) return;
        _nextFlood = Time.time + FLOOD_INTERVAL;

        _scratch.Clear();
        Building.CollectAll(_scratch);
        int count = 0;
        Building first = null;
        foreach (var b in _scratch)
            if (b.TickFlood(fluid) && count++ == 0) first = b;
        _scratch.Clear();
        if (count == 0) return;

        Vector3 at = first.transform.position;
        NotificationManager.instance?.PushLetter(new Letter
        {
            title = $"{first.DisplayName}{(count > 1 ? $" 외 {count - 1}채" : "")} 물에 잠겨 사용 불가",
            body = "물에 잠긴 시설은 쓸 수 없습니다. 물을 빼면 되살아납니다.",
            type = LetterType.Neutral,
            onClick = () => CameraController.Instance?.FocusOn(at)
        });
    }

    private static void HandleCellChanged(int x, int y) => _dirtyColumns.Add(x);

    private static bool TouchesDirtyColumn(Vector3 origin, BuildingData data)
    {
        int bx = Mathf.FloorToInt(origin.x);
        for (int x = 0; x < data.size.x; x++)
            if (_dirtyColumns.Contains(bx + x)) return true;
        return false;
    }
}
