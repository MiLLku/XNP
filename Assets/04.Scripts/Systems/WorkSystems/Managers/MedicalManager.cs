using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// '치료' 관리 — 요양 중인 직원마다 돌보기 작업물(<see cref="TreatOrder"/>)을 걸고, 끝나면 치운다.
/// 쓰러진 직원의 소생(<see cref="RescueOrder"/>)은 저절로 걸지 않는다 — 플레이어가 소집 직원에게 직접 시킬 때만 (사용자 결정).
/// 작업물은 저장하지 않으므로 불러온 뒤에도 여기서 다시 건다.
///
/// 씬 배선 없이 스스로 생긴다 (RunStatsManager와 같은 방식, 게임 씬에서만).
/// </summary>
public class MedicalManager : MonoBehaviour
{
    private const float POLL_INTERVAL = 1f;
    private const int PRIORITY = 1;

    /// <summary>한 번이라도 구조를 시킨 환자 — 끊겨도 진행량이 남아 다시 시키면 이어 한다</summary>
    private readonly Dictionary<Employee, RescueOrder> rescues = new Dictionary<Employee, RescueOrder>();
    private readonly Dictionary<Employee, WorkOrder> treatOrders = new Dictionary<Employee, WorkOrder>();
    private float timer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        Ensure();
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Ensure();

    private static void Ensure()
    {
        if (FindAnyObjectByType<MapGenerator>() == null) return;
        if (FindAnyObjectByType<MedicalManager>() == null)
            new GameObject("MedicalManager").AddComponent<MedicalManager>();
    }

    private void Update()
    {
        timer -= Time.unscaledDeltaTime;
        if (timer > 0f) return;
        timer = POLL_INTERVAL;

        var wsm = WorkSystemManager.instance;
        var em = EmployeeManager.instance;
        if (wsm == null || em == null) return;
        if (SaveManager.instance != null && SaveManager.instance.IsLoading) return;

        foreach (var e in em.AllEmployees)
        {
            if (e == null || e.IsDowned || e.State == EmployeeState.Dead) continue;
            var ai = e.GetComponent<EmployeeAI>();
            if (ai != null && ai.IsRecuperating && e.Stats.health < e.Stats.maxHealth)
                Ensure(treatOrders, e, wsm, () => new TreatOrder(e), "치료");
        }

        Prune(treatOrders, wsm);
    }

    private static void Ensure(Dictionary<Employee, WorkOrder> map, Employee patient, WorkSystemManager wsm,
        System.Func<IWorkTarget> make, string verb)
    {
        if (map.TryGetValue(patient, out var existing) && existing != null && wsm.HasWorkOrder(existing)) return;
        var order = wsm.CreateWorkOrder($"{verb}: {patient.DisplayName}", WorkType.Treatment, 1, PRIORITY);
        order.AddTarget(make());
        map[patient] = order;
    }

    /// <summary>이 환자의 소생 대상 (시킨 적 없으면 null)</summary>
    internal static RescueOrder FindRescue(Employee patient)
    {
        var mm = FindAnyObjectByType<MedicalManager>();
        return mm != null && patient != null && mm.rescues.TryGetValue(patient, out var rescue) && !rescue.IsExpired
            ? rescue : null;
    }

    private RescueOrder GetOrMakeRescue(Employee patient) =>
        FindRescue(patient) ?? (rescues[patient] = new RescueOrder(patient));

    /// <summary>
    /// 플레이어가 고른 소생 방식으로 소집 직원에게 직접 시킨다 — floor면 그 자리 바닥(즉시 소생), 아니면 침대로 옮겨서.
    /// 시킨 직원만 한다. 끊기면 멈추고, 다시 시키면 남은 만큼 이어 한다.
    /// </summary>
    internal bool OrderRescue(Employee patient, Employee rescuer, bool floor, bool resuming = false)
    {
        var wsm = WorkSystemManager.instance;
        if (wsm == null || patient == null || rescuer == null || rescuer == patient || !patient.IsDowned) return false;
        var rescue = GetOrMakeRescue(patient);
        if (wsm.GetAssignedWorker(rescue) != null) return false;
        rescue.ForceFloor = floor;
        return wsm.TryStartForcedWork(rescuer, $"소생: {patient.DisplayName}", rescue, resuming);
    }

    /// <summary>불러온 뒤 바닥 소생을 이어 한다 — 진행량은 그대로, 하던 직원이 다시 맡는다 (못 하면 다시 시킬 때까지 멈춘다)</summary>
    internal void ResumeFloorRescue(Employee patient, Employee rescuer, float progress)
    {
        if (patient == null || !patient.IsDowned) return;
        GetOrMakeRescue(patient).FloorProgress = progress;
        OrderRescue(patient, rescuer, floor: true, resuming: true);
    }

    /// <summary>불러온 뒤 침대로 옮기던 것을 이어 한다</summary>
    internal void ResumeRescue(Employee patient, Employee carrier)
    {
        if (patient == null || carrier == null || carrier == patient || carrier.Draft?.CanStartForcedWork != true ||
            !patient.TryGetComponent(out EmployeeDowned downed) || !downed.IsDowned ||
            !carrier.TryGetComponent<EmployeeMovement>(out var movement) ||
            !RescueOrder.FindBed(patient, carrier, out _, out _, out _, movement.GetFootTile())) return;

        downed.PickUp(carrier);
        if (!OrderRescue(patient, carrier, floor: false, resuming: true)) downed.PutDown();
    }

    /// <summary>끝났거나 필요 없어진 작업물을 치운다 (맡은 사람이 없을 때만 — 진행 중이면 끝나기를 기다린다)</summary>
    private static void Prune(Dictionary<Employee, WorkOrder> map, WorkSystemManager wsm)
    {
        List<Employee> drop = null;
        foreach (var kv in map)
        {
            var order = kv.Value;
            bool gone = order == null || !wsm.HasWorkOrder(order);
            bool expired = !gone && order.targets.TrueForAll(t => t is IExpiringWorkTarget x && x.IsExpired);
            if (gone || (expired && order.assignedWorkers.Count == 0))
            {
                if (!gone) wsm.RemoveWorkOrder(order, isCancellation: true);
                (drop ??= new List<Employee>()).Add(kv.Key);
            }
        }
        if (drop != null) foreach (var k in drop) map.Remove(k);
    }
}
