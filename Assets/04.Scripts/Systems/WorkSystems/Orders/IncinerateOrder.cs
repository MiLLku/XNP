using UnityEngine;

/// <summary>
/// 장비 한 벌 소각 — '제작' 작업. 진행도는 <see cref="Incinerator"/>에 쌓여 도중에 멈춰도 이어서 한다.
/// 저장하지 않는다: 체크 표시가 장비에 남아 있어 불러온 뒤 소각로가 새로 건다.
/// </summary>
public class IncinerateOrder : IWorkTarget, IProgressiveWork
{
    private readonly EquipmentInstance equipment;

    public Incinerator Incinerator { get; }

    public IncinerateOrder(Incinerator incinerator, EquipmentInstance equipment)
    {
        Incinerator = incinerator;
        this.equipment = equipment;
    }

    public Vector3 GetWorkPosition() => Incinerator != null ? Incinerator.WorkPosition : Vector3.zero;
    public WorkType GetWorkType() => WorkType.Crafting;
    public float GetWorkTime() => GetWorkAmount();
    public bool IsWorkAvailable() => Incinerator != null && Incinerator.CanBurn(equipment);

    public void CompleteWork(Employee worker)
    {
        if (Incinerator != null) Incinerator.FinishBurn(equipment);
    }

    public void CancelWork(Employee worker) { }

    public float GetWorkAmount() => Incinerator != null ? Incinerator.BurnSeconds : 1f;
    public float GetAccumulatedWork() => Incinerator != null ? Incinerator.Accumulated : 0f;
    public void AddWork(float amount) { if (Incinerator != null) Incinerator.Accumulated += amount; }
    public void ReduceWork(float amount) { if (Incinerator != null) Incinerator.Accumulated = Mathf.Max(0f, Incinerator.Accumulated - amount); }
}
