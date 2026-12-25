using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// 직원별 구역 배정 컴포넌트.
/// 플레이어가 직원 관리창에서 구역 하나를 배정합니다.
///
/// 동작 규칙:
///   - 배정된 구역이 있으면 <b>모든 활동</b>(작업·취침·오락·세척)을 그 구역 안에서 해결
///   - 구역 밖에 있는 동안은 제한을 풀어 두고, 무엇보다 먼저 구역으로 걸어 들어간다 (EmployeeAI.TickReturnToZone)
///   - 미배정(-1)은 '일반' 상태 — 맵 전체를 자유롭게 씀 (기본값, 해제 불가능한 기본 선택지)
///
/// 여러 직원에게 같은 구역을 배정해 함께 묶을 수 있습니다.
/// </summary>
public class EmployeeZoneAssignment : MonoBehaviour
{
    #region 상수

    /// <summary>미배정 = '일반'(맵 전체)을 뜻하는 구역 ID.</summary>
    public const int GENERAL_ZONE_ID = -1;

    /// <summary>'일반' 선택지의 표시 이름.</summary>
    public const string GENERAL_ZONE_NAME = "일반 (맵 전체)";

    #endregion

    #region 필드

    /// <summary>배정된 구역 ID (-1 = 일반/맵 전체)</summary>
    [SerializeField] private int assignedZoneId = GENERAL_ZONE_ID;

    private Employee employee;
    private int cachedPathZoneId = int.MinValue;
    private PathOptions cachedPathOptions;

    #endregion

    #region 이벤트

    /// <summary>구역 배정 변경 시 발생 (UI 갱신용)</summary>
    public event Action OnZoneAssignmentChanged;

    #endregion

    #region 초기화

    void Awake()
    {
        employee = GetComponent<Employee>();
    }

    #endregion

    #region 공개 API

    /// <summary>
    /// 배정된 구역 ID. -1이면 '일반'(맵 전체).
    /// 구역이 삭제됐으면 자동으로 '일반'으로 되돌아갑니다.
    /// </summary>
    public int AssignedZoneId
    {
        get
        {
            if (assignedZoneId >= 0 && ZoneManager.instance != null &&
                ZoneManager.instance.GetZone(assignedZoneId) == null)
            {
                assignedZoneId = GENERAL_ZONE_ID; // 삭제된 구역 → 일반으로 자동 복귀
            }
            return assignedZoneId;
        }
    }

    /// <summary>배정된 구역 밖에 있는지 — 이동 컴포넌트가 매 프레임 갱신. 이 동안 아래의 구역 제한은 걸리지 않는다</summary>
    public bool IsOutside { get; private set; }

    /// <summary>구역 밖인데 걸어 들어갈 길이 없는지 (상태 표시용)</summary>
    public bool HasNoWayIn { get; internal set; }

    /// <summary>지금 제한이 걸린 구역 ID (일반이거나 구역 밖이면 -1)</summary>
    public int ActiveZoneId => IsOutside ? GENERAL_ZONE_ID : AssignedZoneId;

    /// <summary>구역 제한이 걸려 있는지 (false = 맵 전체).</summary>
    public bool HasZoneAssigned => ActiveZoneId >= 0;

    /// <summary>제한이 걸린 구역 객체 (일반·구역 밖·삭제됐으면 null).</summary>
    public Zone AssignedZone => IsOutside ? null : HomeZone;

    /// <summary>배정된 구역 객체 — 구역 밖에 있어도 (일반이거나 삭제됐으면 null).</summary>
    public Zone HomeZone
    {
        get
        {
            int id = AssignedZoneId;
            if (id < 0 || ZoneManager.instance == null) return null;
            return ZoneManager.instance.GetZone(id);
        }
    }

    internal void UpdateOutside(Vector2Int foot)
    {
        var home = HomeZone;
        IsOutside = home != null && !home.ContainsTile(foot);
        if (!IsOutside) HasNoWayIn = false;
    }

    /// <summary>구역을 배정합니다. -1을 넘기면 '일반'(맵 전체)으로 되돌립니다.</summary>
    public void AssignZone(int zoneId)
    {
        int newId = zoneId < 0 ? GENERAL_ZONE_ID : zoneId;
        if (assignedZoneId == newId) return;

        assignedZoneId = newId;
        UpdateOutside(Vector2Int.FloorToInt(transform.position));
        employee?.CancelWork();
        employee?.GetComponent<EmployeeMovement>()?.StopMoving();
        if (employee != null && employee.State == EmployeeState.Moving && !employee.IsDrafted)
            employee.SetState(EmployeeState.Idle);
        OnZoneAssignmentChanged?.Invoke();
    }

    /// <summary>배정을 해제해 '일반'(맵 전체)으로 되돌립니다.</summary>
    public void ClearZone() => AssignZone(GENERAL_ZONE_ID);

    /// <summary>
    /// 배정 구역에 맞는 길찾기 옵션. 일반이면 제한 없음(Default).
    /// </summary>
    public PathOptions GetPathOptions()
    {
        int id = ActiveZoneId;
        if (cachedPathZoneId != id)
        {
            cachedPathZoneId = id;
            cachedPathOptions = id >= 0 ? PathOptions.ForZone(id) : PathOptions.Default;
        }
        return cachedPathOptions;
    }

    public bool Allows(Vector3 position) =>
        GetPathOptions().Allows(Vector2Int.FloorToInt(position));

    /// <summary>플레이어가 직접 가리킨 곳으로 보낼 수 있는지 — 구역 밖에 있어도 목적지는 배정 구역 안이어야 한다</summary>
    public bool AllowsOrderTo(Vector3 position) => HomeZone?.ContainsTile(Vector2Int.FloorToInt(position)) != false;

    /// <summary>
    /// 활동 수행을 위한 시설을 찾습니다.
    /// 구역에 배정된 직원은 그 안의 시설만 사용한다.
    /// </summary>
    public GameObject FindNearestFacility(string facilityTag, Vector3 myPosition) =>
        FacilityTag.FindAll(facilityTag)
            .Where(f => f != null && Allows(f.transform.position))
            .OrderBy(f => Vector2.Distance(myPosition, f.transform.position))
            .FirstOrDefault();

    public bool HasAnyFacility(string facilityTag) =>
        FacilityTag.FindAll(facilityTag).Any(f => f != null && Allows(f.transform.position));

    #endregion

    #region 저장/로드

    /// <summary>EmployeeSaveData에 구역 배정을 기록합니다.</summary>
    public void PopulateSaveData(EmployeeSaveData data)
    {
        data.assignedZoneId = assignedZoneId;
    }

    /// <summary>EmployeeSaveData에서 구역 배정을 복원합니다.</summary>
    public void RestoreFromSaveData(EmployeeSaveData data)
    {
        assignedZoneId = data.assignedZoneId;
    }

    #endregion
}
