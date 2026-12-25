using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public partial class InteractionManager
{
    private const float GrenadeRange = 6f;
    private const float SerumRange = 2f;
    private const float FailedMoveMarkerDuration = 0.8f;
    private static readonly Color DraftMoveColor = new Color(0.27f, 1f, 0.44f);
    private static readonly Color FailedMoveColor = new Color(1f, 0.29f, 0.29f);
    private GameObject _draftMenu;
    private Material _draftMoveMaterial;
    private LineRenderer _draftMovePath;
    private LineRenderer _failedMoveSlash;
    private LineRenderer _failedMoveBackslash;
    private float _failedMoveMarkerUntil;
    private int _draftMoveRequest;

    private void HandleDraftRightClick(Vector3 world, Vector2 screen)
    {
        var employee = _selectedEmployee;
        if (employee == null || !employee.IsDrafted || employee.IsIncapacitated ||
            employee.Draft.IsWaitingAfterForcedWork || RunStatsManager.instance?.HasEnded == true ||
            SaveManager.instance?.IsLoading == true) return;

        var actions = new List<(string label, Action execute)>();
        var cell = Vector3Int.FloorToInt(world);
        var hits = Physics2D.OverlapPointAll(world);
        var enemy = FindHit<Xenops>(hits, e => employee.Combat?.CanOrderAttack(e) == true);
        if (enemy != null)
            AddReachable(actions, "공격", employee.Combat.CanReachToAttack(enemy), () => employee.Combat.OrderAttack(enemy));

        if (employee.Draft.CanStartForcedWork && _workSystemManager != null &&
            employee.ZoneAssignment?.AllowsOrderTo(world) != false &&
            FogOfWarManager.instance?.IsExplored(cell.x, cell.y) == true)
        {
            AddQueuedWorkActions(actions, employee, cell, hits);

            var cache = FindHit<ExplorationCache>(hits);
            if (cache != null)
                AddCacheActions(actions, employee, cache);

            var plant = FindHit<PlantBase>(hits);
            if (plant != null)
            {
                AddPlantWork(actions, employee, plant, weed: false);
                AddPlantWork(actions, employee, plant, weed: true);
            }

            if (CanMineTile(cell.x, cell.y) && MiningSkillGate.CanMine(employee, _gameMap.TileGrid[cell.x, cell.y]))
                AddNewWork(actions, employee, "채광", new MiningOrder { position = cell, tileID = _gameMap.TileGrid[cell.x, cell.y] });

            AddToolActions(actions, employee, world, hits);
        }

        if (actions.Count == 0)
        {
            IssueDraftMove(employee, world);
            return;
        }

        actions.Add(("이곳으로 이동", () => IssueDraftMove(employee, world)));
        ShowDraftMenu(actions, screen);
    }

    /// <summary>갈 수 없는 대상이면 눌러지지 않는 '(갈 수 없음)' 항목으로 넣는다</summary>
    private static void AddReachable(List<(string label, Action execute)> actions, string label, bool reachable, Action execute) =>
        actions.Add(reachable ? (label, execute) : ($"{label} (갈 수 없음)", null));

    private static bool CanReach(Employee employee, IWorkTarget target) =>
        employee.GetComponent<EmployeeWork>().CanReachTarget(target);

    private void IssueDraftMove(Employee employee, Vector3 destination)
    {
        int request = ++_draftMoveRequest;
        _failedMoveMarkerUntil = 0f;
        employee.Draft.CommandMoveTo(destination, () =>
        {
            if (request == _draftMoveRequest && _selectedEmployee == employee)
                ShowFailedMoveMarker(destination);
        });
    }

    private void LateUpdate()
    {
        bool showFeedback = SaveManager.instance?.IsLoading != true &&
            RunStatsManager.instance?.HasEnded != true;
        var employee = _selectedEmployee;
        var movement = showFeedback && employee != null ? employee.Draft?.PlayerMove : null;
        var path = movement != null ? movement.CurrentPath : null;
        if (path != null && movement.CurrentPathIndex < path.Count)
        {
            if (_draftMovePath == null)
                _draftMovePath = CreateDraftMoveLine("DraftMovePath", DraftMoveColor, 0.075f);
            int start = movement.CurrentPathIndex;
            _draftMovePath.positionCount = path.Count - start + 1;
            _draftMovePath.SetPosition(0, employee.transform.position + Vector3.up * 0.1f);
            for (int i = start; i < path.Count; i++)
                _draftMovePath.SetPosition(i - start + 1, new Vector3(path[i].x + 0.5f, path[i].y + 0.1f, 0f));
            _draftMovePath.enabled = true;
        }
        else if (_draftMovePath != null)
        {
            _draftMovePath.enabled = false;
        }

        if (_failedMoveSlash != null)
        {
            bool showMarker = showFeedback && Time.unscaledTime < _failedMoveMarkerUntil;
            _failedMoveSlash.enabled = showMarker;
            _failedMoveBackslash.enabled = showMarker;
        }
    }

    private void ShowFailedMoveMarker(Vector3 position)
    {
        if (_failedMoveSlash == null)
        {
            _failedMoveSlash = CreateDraftMoveLine("DraftMoveFailedSlash", FailedMoveColor, 0.095f);
            _failedMoveBackslash = CreateDraftMoveLine("DraftMoveFailedBackslash", FailedMoveColor, 0.095f);
            _failedMoveSlash.positionCount = _failedMoveBackslash.positionCount = 2;
        }

        var slash = new Vector3(0.24f, 0.24f, 0f);
        var backslash = new Vector3(0.24f, -0.24f, 0f);
        _failedMoveSlash.SetPosition(0, position - slash);
        _failedMoveSlash.SetPosition(1, position + slash);
        _failedMoveBackslash.SetPosition(0, position - backslash);
        _failedMoveBackslash.SetPosition(1, position + backslash);
        _failedMoveMarkerUntil = Time.unscaledTime + FailedMoveMarkerDuration;
    }

    private LineRenderer CreateDraftMoveLine(string objectName, Color color, float width)
    {
        if (_draftMoveMaterial == null)
            _draftMoveMaterial = new Material(Shader.Find("Sprites/Default"));

        var line = new GameObject(objectName).AddComponent<LineRenderer>();
        line.transform.SetParent(transform, false);
        line.sharedMaterial = _draftMoveMaterial;
        line.sortingOrder = 300;
        line.useWorldSpace = true;
        line.startColor = line.endColor = color;
        line.startWidth = line.endWidth = width;
        line.numCapVertices = 3;
        line.numCornerVertices = 2;
        line.enabled = false;
        return line;
    }

    private void AddQueuedWorkActions(List<(string label, Action execute)> actions,
        Employee employee, Vector3Int cell, Collider2D[] hits)
    {
        var plant = FindHit<PlantBase>(hits);
        var building = FindHit<Building>(hits);
        var construction = FindHit<ConstructionSite>(hits);
        var patient = FindHit<Employee>(hits, e => e.IsDowned) ?? FindHit<Employee>(hits);
        Employee rescuer = null, hauler = null;
        var cache = FindHit<ExplorationCache>(hits);
        var labels = new HashSet<string>();
        foreach (var order in _workSystemManager.AllOrders)
        {
            if (patient != null && patient.IsDowned && order.workType == WorkType.Treatment)
                foreach (var task in order.taskQueue.AssignedTasks)
                    if (task.target is RescueOrder assignedRescue && assignedRescue.patient == patient)
                        rescuer = task.assignedWorker;
            if (building != null && order.workType == WorkType.Hauling)
                foreach (var task in order.taskQueue.AssignedTasks)
                    if (task.target is BuildingHaulOrder assignedHaul && BuildingOf(assignedHaul.source) == building)
                        hauler = task.assignedWorker;

            if (order.IsForcedOnly || !order.CanAssignWorker() || !_workSystemManager.CanForceWork(employee, order.workType))
                continue;
            foreach (var task in order.taskQueue.PendingTasks)
            {
                var target = task.target;
                bool matches = target switch
                {
                    HarvestOrder harvest => plant != null && ReferenceEquals(harvest.target, plant),
                    BuildOrder build => construction != null && build.constructionSite == construction,
                    BuildingRepairOrder repair => building != null && repair.TargetBuilding == building,
                    DemolishOrder demolish => (building != null && demolish.building == building) ||
                        (cache != null && demolish.cache == cache),
                    RescueOrder rescue => patient != null && rescue.patient == patient,
                    TreatOrder treat => patient != null && treat.patient == patient,
                    BuildingHaulOrder output => building != null && BuildingOf(output.source) == building,
                    WithdrawOrder supply when building != null && BuildingOf(supply.request?.receiver) == building => true,
                    CookOrder cook => building != null && BuildingOf(cook.station) == building,
                    IncinerateOrder burn => building != null && BuildingOf(burn.Incinerator) == building,
                    _ => Vector3Int.FloorToInt(task.GetPosition()) == cell
                };
                if (!matches || !task.CanBeAssignedTo(employee)) continue;
                if (target is RescueOrder rescueTarget)
                {
                    AddRescueActions(actions, labels, employee, rescueTarget.patient);
                    continue;
                }
                string label = target switch
                {
                    MiningOrder => "채광",
                    BuildingRepairOrder => "수리",
                    BuildOrder => "건설",
                    HaulOrder => "운반",
                    BuildingHaulOrder output => output.source is WashStation ? "세척대 운반" : "산출물 운반",
                    WithdrawOrder supply when BuildingOf(supply.request?.receiver) != null => $"재료 보급 ({supply.request.itemData.itemName})",
                    DemolishOrder demolition => demolition.cache != null ? "보물상자 철거" : "철거",
                    HarvestOrder harvest => harvest.weed ? "제초" : (plant is ChoppableTree ? "벌목" : "수확"),
                    _ => order.orderName
                };

                if (labels.Add(label))
                    AddReachable(actions, label, CanReach(employee, target),
                        () => _workSystemManager.TryAssignForcedWork(employee, order, task));
            }
        }

        if (rescuer != null)
            actions.Add(($"구조 중 · {rescuer.DisplayName}", null));
        if (hauler != null)
            actions.Add(($"운반 중 · {hauler.DisplayName}", null));
    }

    /// <summary>작업의 산출물·재료 주인이 속한 건물 (건설 예정지처럼 건물이 아니면 null)</summary>
    private static Building BuildingOf(object host)
    {
        var component = host is ItemSupply supply ? supply.Owner : host as Component;
        return component != null ? component.GetComponentInParent<Building>() : null;
    }

    /// <summary>
    /// 쓰러진 직원 소생 — '즉시 소생 진행'(그 자리 바닥, 3배 시간)과 '이송해 소생 진행'(침대로 옮겨서).
    /// 이송할 수 있는 침대가 없으면 즉시 소생과 안내를 표시한다.
    /// </summary>
    private void AddRescueActions(List<(string label, Action execute)> actions, HashSet<string> labels,
        Employee employee, Employee patient)
    {
        var medical = FindAnyObjectByType<MedicalManager>();
        if (medical == null || patient == null) return;
        bool reachable = CanReach(employee, new RescueOrder(patient));
        if (labels.Add("즉시 소생 진행"))
            AddReachable(actions, "즉시 소생 진행", reachable, () => medical.OrderRescue(patient, employee, floor: true));
        if (!reachable)
        {
            if (labels.Add("이송해 소생 진행")) AddReachable(actions, "이송해 소생 진행", false, null);
        }
        else if (RescueOrder.FindBed(patient, employee, out _, out _, out _))
        {
            if (labels.Add("이송해 소생 진행"))
                actions.Add(("이송해 소생 진행", () => medical.OrderRescue(patient, employee, floor: false)));
        }
        else if (labels.Add("사용 가능한 침대 없음"))
            actions.Add(("사용 가능한 침대 없음", null));
    }

    private void AddCacheActions(List<(string label, Action execute)> actions, Employee employee, ExplorationCache cache)
    {
        if (cache.IsWorkAvailable())
        {
            var opener = _workSystemManager.GetAssignedWorker(cache);
            if (opener == null) AddNewWork(actions, employee, "보물상자 개봉", cache);
            else actions.Add(($"개봉 중 · {opener.DisplayName}", null));
            return;
        }

        if (!cache.CanDemolish) return;
        var queued = _workSystemManager.FindCacheDemolition(cache);
        if (queued == null)
        {
            AddNewWork(actions, employee, "보물상자 철거",
                new DemolishOrder { cache = cache, position = cache.transform.position });
        }
        else if (!actions.Exists(action => action.label.StartsWith("보물상자 철거")))
        {
            var tasks = queued.taskQueue.AssignedTasks;
            var worker = tasks.Count > 0 ? tasks[0].assignedWorker : null;
            actions.Add((worker != null ? $"철거 중 · {worker.DisplayName}" : "철거 예정", null));
        }
    }

    private void AddPlantWork(List<(string label, Action execute)> actions, Employee employee, PlantBase plant, bool weed)
    {
        string label = weed ? "제초" : (plant is ChoppableTree ? "벌목" : "수확");
        foreach (var order in _workSystemManager.AllOrders)
        foreach (var target in order.targets)
            if (target is HarvestOrder harvest && ReferenceEquals(harvest.target, plant) && harvest.weed == weed)
                return;
        AddNewWork(actions, employee, label, new HarvestOrder { target = plant, position = plant.transform.position, weed = weed });
    }

    private void AddNewWork(List<(string label, Action execute)> actions, Employee employee, string label, IWorkTarget target)
    {
        if (_workSystemManager.CanForceWork(employee, target.GetWorkType()) && target.IsWorkAvailable())
            AddReachable(actions, label, CanReach(employee, target), () =>
            {
                // 메뉴를 열어둔 사이 다른 직원에게 같은 일이 배정될 수 있다.
                if (target is MiningOrder mine && !CanMineTile(mine.position.x, mine.position.y)) return;
                if (target is DemolishOrder demolition && demolition.cache != null &&
                    _workSystemManager.FindCacheDemolition(demolition.cache) != null) return;
                if (target is HarvestOrder plant && _workSystemManager.AllOrders.Exists(order =>
                    order.targets.Exists(t => t is HarvestOrder existing && ReferenceEquals(existing.target, plant.target) &&
                        (existing.weed == plant.weed || order.IsForcedOnly)))) return;
                _workSystemManager.TryStartForcedWork(employee, label, target);
            });
    }

    private static T FindHit<T>(Collider2D[] hits, Func<T, bool> matches = null) where T : Component
    {
        foreach (var hit in hits)
        {
            var component = hit.GetComponentInParent<T>();
            if (component != null && (matches == null || matches(component))) return component;
        }
        return null;
    }

    private void ShowDraftMenu(List<(string label, Action execute)> actions, Vector2 screen)
    {
        CloseDraftMenu();
        _draftMenu = new GameObject("DraftActionMenu", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = _draftMenu.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 900;
        var scaler = canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        var panel = new GameObject("Actions", typeof(RectTransform)).GetComponent<RectTransform>();
        panel.SetParent(canvas.transform, false);
        panel.anchorMin = panel.anchorMax = Vector2.zero;
        panel.pivot = new Vector2(0f, 1f);
        const float width = 230f;
        RuntimeUI.SetupPanel(panel, width);
        foreach (var action in actions)
        {
            var button = RuntimeUI.Btn(panel, action.label, 0f, () =>
            {
                CloseDraftMenu();
                action.execute?.Invoke();
            }, action.execute == null ? RuntimeUI.BTN_DIM : action.label == "이곳으로 이동" ? RuntimeUI.BTN_ON : RuntimeUI.BTN);
            button.interactable = action.execute != null;
        }

        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(panel);
        float scale = canvas.scaleFactor;
        var cursor = screen / scale;
        panel.anchoredPosition = new Vector2(
            Mathf.Clamp(cursor.x + 6f, 0f, Mathf.Max(0f, Screen.width / scale - width)),
            Mathf.Clamp(cursor.y, Mathf.Min(panel.rect.height, Screen.height / scale), Screen.height / scale));
    }

    private void CloseDraftMenu()
    {
        if (_draftMenu == null) return;
        _draftMenu.SetActive(false);
        Destroy(_draftMenu);
        _draftMenu = null;
    }

    private void AddToolActions(List<(string label, Action execute)> actions, Employee employee, Vector3 world, Collider2D[] hits)
    {
        IPurifyTarget structure = null;
        foreach (var hit in hits)
            if ((structure = hit.GetComponentInParent<IPurifyTarget>()) != null) break;
        if (structure is Component target)
            AddToolAction(actions, employee, "정화 수류탄 던지기", ItemType.PurifyGrenade, target.transform.position,
                GrenadeRange, () => target != null, structure.HitByPurifyGrenade);

        var human = FindHit<ErodedHuman>(hits);
        if (human != null)
            AddToolAction(actions, employee, "정화 혈청 사용", ItemType.PurificationSerum, human.transform.position,
                SerumRange, () => human != null && human.IsDowned, () => human.Purify());

        if (!HasCommandTool(employee, ItemType.SpawnerCoreLure) || !HasLureTarget(world)) return;
        AddToolAction(actions, employee, "증식 핵 미끼 던지기", ItemType.SpawnerCoreLure, world,
            GrenadeRange, () => HasLureTarget(world), () =>
            {
                foreach (var x in XenopsManager.instance.GetXenopsByType(XenopsType.Hostile))
                    if (x != null && Vector2.Distance(x.transform.position, world) <= LURE_RADIUS &&
                        x.TryGetComponent(out EnemyNavigator navigator))
                        navigator.Lure(world, LURE_SECONDS);
                ShowLureMarker(world);
            });
    }

    private static bool HasLureTarget(Vector3 world)
    {
        if (XenopsManager.instance == null) return false;
        foreach (var x in XenopsManager.instance.GetXenopsByType(XenopsType.Hostile))
            if (x != null && Vector2.Distance(x.transform.position, world) <= LURE_RADIUS &&
                x.GetComponent<EnemyNavigator>() != null) return true;
        return false;
    }

    private void AddToolAction(List<(string label, Action execute)> actions, Employee employee,
        string label, ItemType item, Vector3 position, float range, Func<bool> valid, Action execute)
    {
        AddNewWork(actions, employee, label, new DraftToolWork(employee, position, range,
            () => HasCommandTool(employee, item) && valid(),
            worker =>
            {
                if (worker.Equipment.UseCommandConsumable(EquipmentSlot.MultiTool)) execute();
            }));
    }

    internal sealed class DraftToolWork : IWorkTarget
    {
        private readonly Employee worker;
        private readonly Vector3 position;
        private readonly float range;
        private readonly Func<bool> valid;
        private readonly Action<Employee> execute;

        internal DraftToolWork(Employee worker, Vector3 position, float range, Func<bool> valid, Action<Employee> execute)
        {
            this.worker = worker;
            this.position = position;
            this.range = range;
            this.valid = valid;
            this.execute = execute;
        }

        internal bool IsInRange => worker != null && Vector2.Distance(worker.transform.position, position) <= range;
        public Vector3 GetWorkPosition() => IsInRange ? worker.transform.position : position;
        public WorkType GetWorkType() => WorkType.None;
        public float GetWorkTime() => 0.25f;
        public bool IsWorkAvailable() => valid();
        public void CompleteWork(Employee worker) { if (IsInRange && valid()) execute(worker); }
        public void CancelWork(Employee worker) { }
    }
}
