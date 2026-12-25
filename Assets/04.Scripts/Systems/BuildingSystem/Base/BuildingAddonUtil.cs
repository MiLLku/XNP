using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 건물 부속 판정 — 본 건물과 <b>같은 방</b> 안에 있는 부속 건물만 센다.
/// 본 건물이 실외(방 없음)면 부속 효과는 없다. 방 판정은 온도 시스템과 같은 규칙(자기 칸 → 둘레 투표).
/// </summary>
public static class BuildingAddonUtil
{
    /// <summary>건물이 속한 방 번호 (실외면 RoomManager.OUTDOOR_ID)</summary>
    public static int GetRoomId(Building building)
    {
        if (building == null || TemperatureManager.instance == null) return RoomManager.OUTDOOR_ID;
        return TemperatureManager.instance.ResolveRoomOf(building.HeatTilePosition, building.HeatFootprint);
    }

    private static readonly List<BuildingData> addons = new List<BuildingData>();

    /// <summary>host를 돕는 같은 방의 부속 — 종류마다 maxPerRoom개까지. 방 종류를 가리는 부속은 그 용도의 방일 때만 센다.</summary>
    private static List<BuildingData> AddonsOf(Building host)
    {
        addons.Clear();
        if (host == null || host.buildingData == null || RoomManager.instance == null) return addons;
        var room = RoomManager.instance.GetProfile(GetRoomId(host));
        if (room == null) return addons;

        int hostId = host.buildingData.buildingID;
        foreach (var b in room.Buildings)
        {
            if (b == null || b == host) continue;
            var d = b.buildingData;
            if (d.addonForBuildingIds == null || System.Array.IndexOf(d.addonForBuildingIds, hostId) < 0) continue;
            if (d.addonRoomUse != RoomUse.None && d.addonRoomUse != room.Use) continue;

            int same = 0;
            foreach (var a in addons) if (a == d) same++;
            if (same < d.maxPerRoom) addons.Add(d);
        }
        return addons;
    }

    /// <summary>같은 방의 부속 건물이 주는 작업 속도 배율 (1 = 부속 없음). addonWorkSpeedBonus를 개수(최대까지)만큼 더한다.</summary>
    public static float GetWorkSpeedMultiplier(Building host)
    {
        float mult = 1f;
        foreach (var addon in AddonsOf(host)) mult += addon.addonWorkSpeedBonus;
        return mult;
    }

    /// <summary>host를 돕는 부속이 같은 방에 몇 종류 있는지</summary>
    public static int CountAddonKinds(Building host) => AddonsOf(host).Distinct().Count();

    /// <summary>host와 같은 방에 있는 buildingID 건물 수 (host 자신 제외)</summary>
    public static int CountInSameRoom(Building host, int addonBuildingId)
    {
        int room = GetRoomId(host);
        if (room == RoomManager.OUTDOOR_ID) return 0;

        int count = 0;
        // shortcut: 창을 열 때만 부르므로 전수 검색. 자주 부르게 되면 건물 목록 캐시로 바꿀 것
        foreach (var b in UnityEngine.Object.FindObjectsByType<Building>(FindObjectsSortMode.None))
        {
            if (b == null || b == host || b.buildingData == null || b.buildingData.buildingID != addonBuildingId) continue;
            if (GetRoomId(b) == room) count++;
        }
        return count;
    }
}
