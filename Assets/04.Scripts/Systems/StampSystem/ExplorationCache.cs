using System.Collections.Generic;
using UnityEngine;

public sealed class ExplorationCache : MonoBehaviour, IWorkTarget
{
    private static readonly ItemType[] IngotTypes =
    {
        ItemType.CopperIngot, ItemType.BronzeIngot, ItemType.IronIngot, ItemType.SilverIngot, ItemType.GoldIngot
    };

    private ExplorationSiteSaveData site;

    public bool CanDemolish => this != null && site != null && site.claimed && !site.demolished && IsExplored;
    internal Color DisplayColor => site != null && site.claimed ? new Color(0.55f, 0.55f, 0.55f) : Color.white;
    private bool IsExplored => FogOfWarManager.instance?.IsExplored(site.x, site.y) == true;

    internal void Initialize(ExplorationSiteSaveData state, Sprite sprite)
    {
        site = state;
        var renderer = GetComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.drawMode = SpriteDrawMode.Sliced;
        renderer.size = new Vector2(1.25f, 0.85f);
        renderer.sortingOrder = 6;
        renderer.color = DisplayColor;
        var collider = GetComponent<BoxCollider2D>();
        collider.size = renderer.size;
        var pivot = new Vector2(sprite.pivot.x / sprite.rect.width, sprite.pivot.y / sprite.rect.height);
        collider.offset = Vector2.Scale(new Vector2(0.5f, 0.5f) - pivot, collider.size);
        collider.isTrigger = true;
    }

    public Vector3 GetWorkPosition() => transform.position;
    public WorkType GetWorkType() => WorkType.None;
    public float GetWorkTime() => 1f;

    public bool IsWorkAvailable() => this != null && site != null && !site.claimed && !site.demolished && IsExplored;

    public void CompleteWork(Employee worker)
    {
        if (!IsWorkAvailable() || worker == null ||
            Mathf.Abs(worker.transform.position.y - site.y) > 1.1f ||
            Mathf.Abs(worker.transform.position.x - transform.position.x) > 2.1f) return;

        var db = GameDatabase.Instance;
        var drops = DroppedItemManager.instance;
        if (db == null || drops == null) return;
        var ingots = new List<ItemData>();
        foreach (var type in IngotTypes)
        {
            var item = db.GetItemData((int)type);
            if (item != null) ingots.Add(item);
        }
        if (ingots.Count == 0) return;

        int seed = unchecked((MapGenerator.instance.ActiveSeed * 397 ^ site.x) * 397 ^ site.y);
        var rng = new System.Random(seed);
        var reward = ingots[rng.Next(ingots.Count)];
        int count = rng.Next(1, 4);
        if (drops.SpawnItem(reward, count, transform.position + new Vector3(0f, 0.6f, 0f)) == null) return;

        site.claimed = true;
        GetComponent<SpriteRenderer>().color = DisplayColor;
        NotificationManager.instance?.PushLetter(new Letter
        {
            title = name,
            body = $"{reward.itemName} {count}개가 나왔습니다.",
            type = LetterType.Positive
        });
    }

    public void CancelWork(Employee worker) { }

    internal void Demolish()
    {
        if (!CanDemolish) return;
        site.demolished = true;
        gameObject.SetActive(false);
        Destroy(gameObject);
    }
}
