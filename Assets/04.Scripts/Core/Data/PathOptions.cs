using System.Collections.Generic;

/// <summary>
/// 길찾기 옵션. TilePathfinder.FindPath에 전달하여 구역 제한을 적용합니다.
///
/// 구역이 지정된 경우 해당 구역 안의 타일만 허용한다.
/// </summary>
public class PathOptions
{
    /// <summary>
    /// 허용된 구역 ID 집합.
    /// null이면 전체 탐색 허용.
    /// </summary>
    public HashSet<int> allowedZoneIds;
    public int? allowedRoomId;
    public int? requiredPatientZoneId;

    public bool Allows(UnityEngine.Vector2Int tile) =>
        (allowedZoneIds == null || ZoneManager.instance?.IsTileAllowed(tile, allowedZoneIds) == true) &&
        (!requiredPatientZoneId.HasValue ||
            ZoneManager.instance?.GetZone(requiredPatientZoneId.Value)?.ContainsTile(tile) != false) &&
        (!allowedRoomId.HasValue || RoomManager.instance?.GetRoomId(tile) == allowedRoomId.Value);

    // ── 프리셋 ──

    /// <summary>
    /// 기본 이동 정책 — 제한 없음 (맵 전체).
    /// 구역을 배정받지 않은 직원이 쓰는 정책입니다.
    ///
    /// 공유 인스턴스입니다. <b>필드를 변경하지 마세요</b> — 모든 직원의 이동에 영향을 줍니다.
    /// 변형이 필요하면 new PathOptions { ... } 로 새로 만드세요.
    /// </summary>
    public static readonly PathOptions Default = new PathOptions();

    /// <summary>
    /// 특정 구역 안에서만 이동하는 옵션.
    /// </summary>
    public static PathOptions ForZone(int zoneId)
    {
        return new PathOptions
        {
            allowedZoneIds = new HashSet<int> { zoneId }
        };
    }

    /// <summary>여러 구역 안에서만 이동하는 옵션.</summary>
    public static PathOptions ForZones(HashSet<int> zoneIds)
    {
        return new PathOptions
        {
            allowedZoneIds = zoneIds
        };
    }
}
