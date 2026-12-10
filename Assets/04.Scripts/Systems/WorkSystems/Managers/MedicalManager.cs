using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// '치료' 작업물 관리 — 쓰러진 직원마다 소생 작업물(<see cref="RescueOrder"/>),
/// 요양 중인 직원마다 돌보기 작업물(<see cref="TreatOrder"/>)을 걸고, 끝나면 치운다.
/// 작업물은 저장하지 않으므로 불러온 뒤에도 여기서 다시 건다.
///
/// 씬 배선 없이 스스로 생긴다 (RunStatsManager와 같은 방식, 게임 씬에서만).
/// </summary>
public class MedicalManager : MonoBehaviour
{
    private const float POLL_INTERVAL = 1f;
    private const int PRIORITY = 1;

    private readonly Dictionary<Employee, WorkOrder> rescueOrders = new Dictionary<Employee, WorkOrder>();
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
            if (e == null) continue;

            if (e.IsDowned)
                Ensure(rescueOrders, e, wsm, () => new RescueOrder(e), "소생");
            else if (e.State != EmployeeState.Dead)
            {
                var ai = e.GetComponent<EmployeeAI>();
                if (ai != null && ai.IsRecuperating && e.Stats.health < e.Stats.maxHealth)
                    Ensure(treatOrders, e, wsm, () => new TreatOrder(e), "치료");
            }
        }

        Prune(rescueOrders, wsm);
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

    /// <summary>이 환자의 소생 대상 (없으면 null)</summary>
    internal static RescueOrder FindRescue(Employee patient)
    {
        var mm = FindAnyObjectByType<MedicalManager>();
        if (mm == null || patient == null || !mm.rescueOrders.TryGetValue(patient, out var order) || order == null) return null;
        foreach (var t in order.targets) if (t is RescueOrder r && r.patient == patient) return r;
        return null;
    }

    /// <summary>
    /// 플레이어가 고른 소생 방식으로 직접 시킨다 — floor면 그 자리 바닥(즉시 소생), 아니면 침대로 옮겨서.
    /// 소집 직원이면 강제 작업으로, 아니면 일반 배정으로.
    /// </summary>
    internal bool OrderRescue(Employee patient, Employee rescuer, bool floor, bool resuming = false)
    {
        var wsm = WorkSystemManager.instance;
        if (wsm == null || patient == null || rescuer == null || !patient.IsDowned) return false;
        Ensure(rescueOrders, patient, wsm, () => new RescueOrder(patient), "소생");
        var order = rescueOrders[patient];
        var rescue = FindRescue(patient);
        if (rescue == null) return false;
        rescue.ForceFloor = floor;
        if (rescuer.IsDrafted)
        {
            foreach (var task in order.taskQueue.PendingTasks)
                if (ReferenceEquals(task.target, rescue))
                    return resuming ? wsm.ResumeForcedTask(rescuer, order, task) : wsm.TryAssignForcedWork(rescuer, order, task);
            return false;
        }
        return wsm.AssignEmployeeToOrder(rescuer, order);
    }

    /// <summary>불러온 뒤 바닥 소생을 이어 한다 — 진행량은 그대로, 하던 직원이 다시 맡는다(없거나 못 하면 다른 직원이 이어 받음)</summary>
    internal void ResumeFloorRescue(Employee patient, Employee rescuer, float progress)
    {
        var wsm = WorkSystemManager.instance;
        if (wsm == null || patient == null || !patient.IsDowned) return;
        Ensure(rescueOrders, patient, wsm, () => new RescueOrder(patient), "소생");
        var rescue = FindRescue(patient);
        if (rescue == null) return;
        rescue.ForceFloor = true;
        rescue.FloorProgress = progress;
        if (rescuer == null || rescuer == patient || rescuer.IsIncapacitated || !rescuer.CanPerformWork(WorkType.Treatment)) return;
        OrderRescue(patient, rescuer, floor: true, resuming: true);
    }

    internal void ResumeRescue(Employee patient, Employee carrier)
    {
        var wsm = WorkSystemManager.instance;
        if (patient == null || carrier == null || carrier == patient || wsm == null ||
            carrier.IsIncapacitated || carrier.IsDrafted || !carrier.CanPerformWork(WorkType.Treatment) ||
            !patient.TryGetComponent(out EmployeeDowned downed) || !downed.IsDowned ||
            !carrier.TryGetComponent<EmployeeMovement>(out var movement) ||
            !RescueOrder.FindBed(patient, carrier, out _, out _, out _, movement.GetFootTile())) return;

        Ensure(rescueOrders, patient, wsm, () => new RescueOrder(patient), "소생");
        downed.PickUp(carrier);
        if (!wsm.AssignEmployeeToOrder(carrier, rescueOrders[patient])) downed.PutDown();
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
