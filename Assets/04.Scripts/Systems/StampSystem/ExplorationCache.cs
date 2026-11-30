using System.Collections.Generic;
using UnityEngine;

public sealed class ExplorationCache : MonoBehaviour, IWorkTarget
{
    // 보상은 낮은 등급부터. 깊은 지층일수록 앞에서부터 더 많이 나올 수 있다 — shortcut: 임시 구성
    private static readonly ItemType[] Rewards =
    {
        ItemType.TinOre, ItemType.CopperIngot, ItemType.BronzeIngot, ItemType.IronIngot, ItemType.SilverIngot, ItemType.GoldIngot
    };
    private const int SurfaceRewards = 2;  // 주석 광석·구리 주괴
    private const int CaveRewards = 4;     // + 청동·철 주괴
    // shortcut: 임시 수치 — 진행도(위협 점수)가 이 값이면 아래 보너스가 최대
    private const float ProgressFull = 5000f;
    private const float ProgressTierBonus = 0.5f;  // 가장 높은 등급의 가중치 +50%
    private const float ProgressCountBonus = 0.3f; // 1개 더 나올 확률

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
        var rewards = new List<ItemData>();
        int allowed = AllowedRewards();
        for (int i = 0; i < allowed; i++)
        {
            var item = db.GetItemData((int)Rewards[i]);
            if (item != null) rewards.Add(item);
        }
        if (rewards.Count == 0) return;

        int seed = unchecked((MapGenerator.instance.ActiveSeed * 397 ^ site.x) * 397 ^ site.y);
        var rng = new System.Random(seed);
        float progress = Mathf.Clamp01(ThreatScore.TotalValue() / ProgressFull);
        var reward = PickReward(rewards, rng, progress);
        int count = rng.Next(1, 4) + (rng.NextDouble() < progress * ProgressCountBonus ? 1 : 0);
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

    /// <summary>상자가 있는 지층에서 나올 수 있는 보상 수 (지표 · 바위 동굴 · 그보다 깊은 층)</summary>
    private int AllowedRewards()
    {
        string stratum = MapGenerator.instance.StrataAt(site.x, site.y)?.codeName;
        if (stratum == "Surface" || stratum == "Sky") return SurfaceRewards;
        if (stratum == "RockCave" || stratum == "RockCaveErosion") return CaveRewards;
        return Rewards.Length;
    }

    /// <summary>고르게 뽑되, 진행도가 높을수록 높은 등급이 조금 더 잘 나온다</summary>
    private static ItemData PickReward(List<ItemData> rewards, System.Random rng, float progress)
    {
        int last = Mathf.Max(1, rewards.Count - 1);
        float total = 0f;
        for (int i = 0; i < rewards.Count; i++) total += 1f + progress * ProgressTierBonus * i / last;
        float roll = (float)rng.NextDouble() * total;
        for (int i = 0; i < rewards.Count; i++)
        {
            roll -= 1f + progress * ProgressTierBonus * i / last;
            if (roll < 0f) return rewards[i];
        }
        return rewards[rewards.Count - 1];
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
