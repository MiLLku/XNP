using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public partial class InteractionManager
{
    private const float GrenadeRange = 6f;
    private const float SerumRange = 2f;
    private GameObject _draftMenu;

    private void HandleDraftRightClick(Vector3 world, Vector2 screen)
    {
        var employee = _selectedEmployee;
        if (employee == null || !employee.IsDrafted || employee.IsIncapacitated ||
            employee.Draft.IsWaitingAfterForcedWork || RunStatsManager.instance?.HasEnded == true ||
            SaveManager.instance?.IsLoading == true) return;

        var actions = new List<(string label, Action execute)>();
        var cell = Vector3Int.FloorToInt(world);
        if (employee.Draft.CanStartForcedWork && _workSystemManager != null &&
            FogOfWarManager.instance?.IsExplored(cell.x, cell.y) == true)
        {
            var hits = Physics2D.OverlapPointAll(world);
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
            employee.CommandMoveTo(world);
            return;
        }

        actions.Add(("이곳으로 이동", () => employee.CommandMoveTo(world)));
        ShowDraftMenu(actions, screen);
    }

    private void AddQueuedWorkActions(List<(string label, Action execute)> actions,
        Employee employee, Vector3Int cell, Collider2D[] hits)
    {
        var plant = FindHit<PlantBase>(hits);
        var building = FindHit<Building>(hits);
        var construction = FindHit<ConstructionSite>(hits);
        var patient = FindHit<Employee>(hits);
        var cache = FindHit<ExplorationCache>(hits);
        var labels = new HashSet<string>();
        foreach (var order in _workSystemManager.AllOrders)
        {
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
                    _ => Vector3Int.FloorToInt(task.GetPosition()) == cell
                };
                if (!matches || !task.CanBeAssignedTo(employee)) continue;
                string label = target switch
                {
                    MiningOrder => "채광",
                    BuildingRepairOrder => "수리",
                    BuildOrder => "건설",
                    HaulOrder => "운반",
                    DemolishOrder demolition => demolition.cache != null ? "보물상자 철거" : "철거",
                    HarvestOrder harvest => harvest.weed ? "제초" : (plant is ChoppableTree ? "벌목" : "수확"),
                    _ => order.orderName
                };

                if (labels.Add(label))
                    actions.Add((label, () => _workSystemManager.TryAssignForcedWork(employee, order, task)));
            }
        }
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
        else if (!actions.Exists(action => action.label == "보물상자 철거"))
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
            actions.Add((label, () =>
            {
                // 메뉴를 열어둔 사이 다른 직원에게 같은 일이 배정될 수 있다.
                if (target is MiningOrder mine && !CanMineTile(mine.position.x, mine.position.y)) return;
                if (target is DemolishOrder demolition && demolition.cache != null &&
                    _workSystemManager.FindCacheDemolition(demolition.cache) != null) return;
                if (target is HarvestOrder plant && _workSystemManager.AllOrders.Exists(order =>
                    order.targets.Exists(t => t is HarvestOrder existing && ReferenceEquals(existing.target, plant.target) &&
                        (existing.weed == plant.weed || order.IsForcedOnly)))) return;
                _workSystemManager.TryStartForcedWork(employee, label, target);
            }));
    }

    private static T FindHit<T>(Collider2D[] hits) where T : Component
    {
        foreach (var hit in hits)
        {
            var component = hit.GetComponentInParent<T>();
            if (component != null) return component;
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
