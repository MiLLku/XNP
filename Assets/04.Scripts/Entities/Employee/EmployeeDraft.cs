using System;
using UnityEngine;

/// <summary>
/// 소집(Draft) 시스템.
/// 소집 중에는 직접 명령과 선택한 전투 태세를 수행합니다.
/// 직접 시킨 일은 휴식 일정이 와도 끝까지 하고, 피로가 바닥나면 (휴식보다 앞에 둔 일이 아닌 한) 소집을 풀고 쉬러 갑니다.
///
/// 우선순위: Dead > MentalBreak > Drafted > 스케줄/AI
///   - Dead, MentalBreak 상태에서는 소집 불가
///   - 소집 해제 시 Idle로 복귀 → AI가 스케줄에 따라 행동 재개
/// </summary>
public class EmployeeDraft : MonoBehaviour
{
    #region 필드

    [Header("상태")]
    [SerializeField] private bool isDrafted = false;

    // 컴포넌트 참조
    private Employee employee;
    private EmployeeWork work;
    private EmployeeMovement movement;
    private EmployeeAI ai;
    private Action playerMoveCompletion;

    #endregion

    #region 이벤트

    /// <summary>소집 상태 변경 시 발생 (새 상태 전달)</summary>
    public event Action<bool> OnDraftChanged;

    #endregion

    #region 프로퍼티

    /// <summary>현재 소집 상태 여부</summary>
    public bool IsDrafted => isDrafted;
    public bool IsWaitingAfterForcedWork { get; private set; }
    internal WorkType? ForcedWorkType { get; private set; }
    internal bool BlocksAutonomousCombat => ForcedWorkType.HasValue || IsWaitingAfterForcedWork;
    internal EmployeeMovement PlayerMove => isDrafted && movement != null &&
        movement.IsFollowingMove(playerMoveCompletion) ? movement : null;

    internal bool CanStartForcedWork => isDrafted && !BlocksAutonomousCombat && employee != null &&
        !employee.IsIncapacitated && employee.State != EmployeeState.MentalBreak;

    #endregion

    #region 초기화

    void Awake()
    {
        employee = GetComponent<Employee>();
        work = GetComponent<EmployeeWork>();
        movement = GetComponent<EmployeeMovement>();
        ai = GetComponent<EmployeeAI>();
    }

    #endregion

    #region 공개 API

    /// <summary>
    /// 소집 상태를 토글합니다 (단축키에서 호출).
    /// </summary>
    public void ToggleDraft()
    {
        SetDrafted(!isDrafted);
    }

    /// <summary>
    /// 소집 상태를 설정합니다.
    /// </summary>
    public void SetDrafted(bool drafted)
    {
        // Dead, MentalBreak 상태에서는 소집 불가
        if (drafted && employee != null &&
            (employee.IsIncapacitated ||
             employee.State == EmployeeState.MentalBreak))
        {
            Debug.LogWarning($"[Draft] {employee.DisplayName}: {employee.State} 상태에서는 소집 불가");
            return;
        }

        if (isDrafted == drafted) return;
        isDrafted = drafted;

        if (drafted)
        {
            EnterDraft();
        }
        else
        {
            ExitDraft();
        }

        OnDraftChanged?.Invoke(drafted);
    }

    /// <summary>
    /// 플레이어가 지정한 위치로 직접 이동합니다.
    /// 소집 중에만 동작합니다.
    /// </summary>
    public void CommandMoveTo(Vector3 worldPosition) => CommandMoveTo(worldPosition, null);

    internal void CommandMoveTo(Vector3 worldPosition, Action onFailed)
    {
        if (!isDrafted || employee == null || employee.IsIncapacitated || IsWaitingAfterForcedWork) return;
        if (employee.ZoneAssignment?.AllowsOrderTo(worldPosition) == false)
        {
            onFailed?.Invoke();
            return;
        }
        if (ForcedWorkType.HasValue) work?.CancelWork();
        employee.Combat?.ClearOrders();

        // Drafted 상태 유지하면서 이동
        if (movement != null)
        {
            movement.StopMoving();
            playerMoveCompletion = () =>
            {
                if (isDrafted)
                    employee.SetState(EmployeeState.Drafted);
            };
            movement.MoveToExactTile(worldPosition, onComplete: playerMoveCompletion,
                onFailed: () =>
                {
                    if (isDrafted)
                        employee.SetState(EmployeeState.Drafted);
                    onFailed?.Invoke();
                }
            );
        }
    }

    #endregion

    internal void CancelPlayerMove()
    {
        movement?.StopMoving();
        playerMoveCompletion = null;
    }

    internal void BeginForcedWork(WorkType type)
    {
        employee.Combat?.ClearOrders();
        CancelPlayerMove();
        ForcedWorkType = type;
    }

    internal void EndForcedWork(bool completed)
    {
        ForcedWorkType = null;
        IsWaitingAfterForcedWork = completed && isDrafted;
        if (isDrafted && employee.State != EmployeeState.MentalBreak)
            employee.SetState(EmployeeState.Drafted);
    }

    #region 내부 로직

    private void EnterDraft()
    {
        // 소집 전에 진행하던 자율 행동과 작업을 중단한다.
        if (ai != null) ai.InterruptForDraft();
        else work?.CancelWork();

        // 이동 즉시 중지
        movement?.StopMoving();

        // 소집 상태로 전환
        employee?.SetState(EmployeeState.Drafted);

        Debug.Log($"[Draft] {employee?.DisplayName} 소집됨");
    }

    private void ExitDraft()
    {
        if (ForcedWorkType.HasValue) work?.CancelWork();
        ForcedWorkType = null;
        IsWaitingAfterForcedWork = false;
        // 이동 중지
        movement?.StopMoving();

        // Idle로 복귀 → EmployeeAI가 스케줄에 따라 행동 재개
        employee?.SetState(EmployeeState.Idle);

        Debug.Log($"[Draft] {employee?.DisplayName} 소집 해제");
    }

    #endregion

    #region 저장/로드

    /// <summary>EmployeeSaveData에 소집 상태를 기록합니다.</summary>
    public void PopulateSaveData(EmployeeSaveData data)
    {
        data.isDrafted = isDrafted;
        data.waitingAfterForcedWork = IsWaitingAfterForcedWork;
        data.forcedWorkInProgress = ForcedWorkType.HasValue;
    }

    /// <summary>EmployeeSaveData에서 소집 상태를 복원합니다.</summary>
    public void RestoreFromSaveData(EmployeeSaveData data)
    {
        IsWaitingAfterForcedWork = data.waitingAfterForcedWork;
        isDrafted = !employee.IsIncapacitated && employee.State != EmployeeState.MentalBreak &&
            (data.isDrafted || IsWaitingAfterForcedWork || data.forcedWorkInProgress);
        if (isDrafted && !employee.IsIncapacitated && employee.State != EmployeeState.MentalBreak)
            employee.ForceState(EmployeeState.Drafted);
    }

    #endregion
}
