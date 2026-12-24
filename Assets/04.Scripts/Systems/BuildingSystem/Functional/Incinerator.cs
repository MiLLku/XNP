using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 소각로 — 플레이어가 체크해 둔 보관소 장비를 직원이 '제작' 작업으로 한 벌씩 태워 없앤다.
///
/// 흐름: 소각로 창(<see cref="IncineratorUI"/>)에서 체크 → 장비에 표시(<see cref="EquipmentInstance.markedForBurn"/>, 세이브에 남음)
///       → 소각로가 표시된 장비 하나를 골라 작업을 건다 → 직원이 와서 태움 → 다음 장비.
/// 태우는 동안만 열을 낸다(제련소와 같은 규칙, Building.IsHeatActive). 재료는 돌려주지 않는다.
/// shortcut: 직원이 장비를 보관소에서 들고 오지 않고 소각로에서 바로 태운다 — 장비 운반이 생기면 거쳐 오게 할 것
/// </summary>
[RequireComponent(typeof(Building))]
public class Incinerator : MonoBehaviour, IBuildingFunction
{
    private const int PRIORITY = 3;
    private const float CHECK_INTERVAL = 0.5f;

    private static readonly List<Incinerator> All = new List<Incinerator>();

    [Tooltip("태울 때 설 위치 (건물 좌측 하단 기준)")]
    [SerializeField] private Vector2 workOffset = new Vector2(1f, 0f);
    [Tooltip("장비 한 벌을 태우는 작업량 (초 × 작업 속도)")]
    [Min(0.1f)] [SerializeField] private float burnSeconds = 20f;

    private Building building;
    private WorkOrder order;
    private EquipmentInstance current;
    private float timer;

    public Vector3 WorkPosition => transform.position + (Vector3)workOffset;
    public float BurnSeconds => burnSeconds;
    public float Accumulated { get; set; }
    public float Progress => Mathf.Clamp01(Accumulated / burnSeconds);

    /// <summary>지금 태울 차례인 장비 (없으면 null)</summary>
    public EquipmentInstance Current => current;

    /// <summary>직원이 지금 태우고 있는지 — 열도 이때만 난다</summary>
    public bool IsOperating
    {
        get
        {
            if (order == null) return false;
            foreach (var worker in order.assignedWorkers)
                if (worker != null && worker.State == EmployeeState.Working
                    && worker.GetComponent<EmployeeWork>().CurrentWorkTarget is IncinerateOrder o && o.Incinerator == this) return true;
            return false;
        }
    }

    public void OnBuildingDisabled() { }
    public void OnBuildingEnabled() { }

    private void Awake() => building = GetComponent<Building>();
    private void OnEnable() => All.Add(this);

    private void OnDisable()
    {
        All.Remove(this);
        if (SaveManager.instance != null && SaveManager.instance.IsLoading) return;
        DropOrder();
    }

    private void Update()
    {
        timer -= Time.deltaTime;
        if (timer > 0f || (SaveManager.instance != null && SaveManager.instance.IsLoading)) return;
        timer = CHECK_INTERVAL;

        var work = WorkSystemManager.instance;
        var storage = EquipmentStorageManager.instance;
        if (work == null || storage == null) return;

        // 체크가 풀렸거나(취소·장착 지시) 작업이 지워졌으면 접는다
        if (order != null && (!CanBurn(current) || !work.AllOrders.Contains(order))) DropOrder();
        if (order != null || !building.IsFunctional) return;

        foreach (var inst in storage.Pool)
        {
            if (!inst.markedForBurn || All.Exists(i => i.current == inst)) continue;
            current = inst;
            Accumulated = 0f;
            var item = GameDatabase.Instance.GetEquipmentData(inst.equipmentId)?.itemData;
            order = work.CreateWorkOrder($"소각: {(item != null ? item.itemName : "장비")}", WorkType.Crafting, 1, PRIORITY);
            order.AllowAutoPickup = true; // 제작은 원래 직원을 지정해야 하지만 소각은 아무나 와서 한다
            order.AddTarget(new IncinerateOrder(this, inst));
            return;
        }
    }

    /// <summary>이 장비를 지금 태울 수 있는지 — 체크돼 있고 보관소에 있어야 한다</summary>
    public bool CanBurn(EquipmentInstance inst) => inst != null && inst == current && building.IsFunctional && inst.markedForBurn
        && EquipmentStorageManager.instance != null && EquipmentStorageManager.instance.GetPoolInstance(inst.instanceId) == inst;

    /// <summary>다 태웠다 (IncinerateOrder가 호출)</summary>
    public void FinishBurn(EquipmentInstance inst)
    {
        if (!CanBurn(inst)) return;
        order = null; // 완료 처리 중인 작업물 — 큐가 비면 WorkSystemManager가 스스로 정리
        current = null;
        EquipmentStorageManager.instance.DestroyInstance(inst);
    }

    private void DropOrder()
    {
        var old = order;
        order = null;
        current = null;
        if (old != null && WorkSystemManager.instance != null) WorkSystemManager.instance.RemoveWorkOrder(old, isCancellation: true);
    }

    /// <summary>소각로를 클릭하면 장비 체크 창을 엽니다.</summary>
    private void OnMouseDown()
    {
        if (UIManager.PointerOverUI || UIManager.instance == null) return;
        if (InteractionManager.instance != null &&
            InteractionManager.instance.GetCurrentMode() != InteractionManager.InteractMode.Normal) return;

        IncineratorUI.Open(this);
    }
}
