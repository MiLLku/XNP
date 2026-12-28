using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 직원 그림 — Poses.csv 표대로 파츠를 조립하고, 입은 옷과 하는 일에 따라 모습을 바꾼다.
/// 본체 SpriteRenderer는 그림 없이 색(상태·마우스 강조)만 들고, 그 색을 파츠에 곱한다.
/// EmployeeGenerationConfig에 자세 표가 없으면 아무것도 하지 않아 프리팹의 그림이 그대로 보인다.
/// </summary>
public class EmployeeLook : MonoBehaviour
{
    private struct Part
    {
        public string sprite;
        public Vector2 pos, size;
        public float degrees, brightness;
    }

    private const string IDLE = "Idle", WALK = "Walk", WALK_OTHER_LEG = "WalkOtherLeg", SLEEP = "Sleep";
    /// <summary>자세 표가 기준으로 삼은 머리 — 다른 머리는 Hair.csv의 차이만큼 옮긴다</summary>
    private const string TABLE_HAIR = "Hair1";
    private const string TABLE_OUTFIT = "uniform";
    /// <summary>한 칸 걸을 때의 위상 — 다리 길이 0.77, 벌림 21도에서 두 걸음이 약 1.1칸</summary>
    private const float WALK_RADIANS_PER_CELL = 2f * Mathf.PI / 1.1f;
    private const float WORK_RADIANS_PER_SECOND = 7f;

    private static TextAsset loadedTable;
    private static readonly Dictionary<string, Part[]> poses = new Dictionary<string, Part[]>();
    private static readonly Dictionary<string, Vector2> hairOffsets = new Dictionary<string, Vector2>();
    private static readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>();

    private Employee employee;
    private EmployeeMovement movement;
    private EmployeeWork work;
    private EmployeeAI ai;
    private SpriteRenderer root;
    private Transform body;
    private SpriteRenderer[] parts;

    private Sprite face, hair;
    private Color hairColor;
    private Vector2 hairShift;
    private string fixedOutfit;

    private Part[] drawnPose;
    private string drawnOutfit;
    private Color drawnColor;
    private Vector3 lastPosition;
    private float walkPhase;

    /// <summary>외형을 정하고 파츠를 만든다. 비어 있는 얼굴·머리는 직원 ID로 골라 불러와도 같은 모습이 나온다</summary>
    public void Setup(Employee owner, EmployeeAppearance appearance, EmployeeGenerationConfig config)
    {
        if (config == null || config.poseTable == null) return;
        LoadTables(config);
        if (!poses.ContainsKey(IDLE)) return;

        employee = owner;
        movement = GetComponent<EmployeeMovement>();
        work = GetComponent<EmployeeWork>();
        ai = GetComponent<EmployeeAI>();
        root = GetComponent<SpriteRenderer>();

        var rng = new System.Random(owner.InstanceId);
        Sprite anyFace = Pick(config.facePool, rng), anyHair = Pick(config.hairStylePool, rng);
        int anyColor = rng.Next(Mathf.Max(1, config.hairColorPool.Length));
        bool hasHair = appearance != null && appearance.hairSprite != null;
        face = appearance != null && appearance.faceSprite != null ? appearance.faceSprite : anyFace;
        SetHair(hasHair ? appearance.hairSprite : anyHair,
                hasHair || config.hairColorPool.Length == 0 ? appearance?.hairColor ?? Color.black : config.hairColorPool[anyColor]);

        if (body == null) CreateParts();
        root.sprite = null;
        lastPosition = transform.position;
        drawnPose = null;
    }

    /// <summary>위장체 — 원본의 얼굴·머리와 지금 입은 옷을 베낀다. 그 뒤 원본이 갈아입어도 그대로다</summary>
    public void CopyFrom(EmployeeLook source)
    {
        if (source == null || source.body == null || body == null) return;
        face = source.face;
        SetHair(source.hair, source.hairColor);
        fixedOutfit = source.fixedOutfit ?? OutfitOf(source.employee.Equipment);
        root.color = source.root.color;
        drawnPose = null;
    }

    private void LateUpdate()
    {
        if (body == null) return;

        walkPhase += Vector2.Distance(transform.position, lastPosition) * WALK_RADIANS_PER_CELL;
        lastPosition = transform.position;

        string from = IDLE, to = IDLE;
        float t = 0f;
        bool working = employee.State == EmployeeState.Working;
        if (employee.IsIncapacitated || employee.StatsController.IsSleeping)
        {
            from = to = SLEEP;
        }
        else if (movement != null && movement.IsMoving)
        {
            from = WALK;
            to = WALK_OTHER_LEG;
            t = Swing(walkPhase);
        }
        else if (working)
        {
            bool digging = employee.CurrentWork == WorkType.Mining || employee.CurrentWork == WorkType.Sowing;
            from = digging ? "Raise" : "WorkStart";
            to = digging ? "Strike" : "WorkEnd";
            t = Swing(Time.time * WORK_RADIANS_PER_SECOND + employee.InstanceId);
        }

        var bed = from == SLEEP && ai != null ? ai.SleepingIn : null;
        body.localPosition = new Vector3(0f, bed != null ? bed.LieHeight : 0f, 0f); // 매트리스 위에 눕는다
        bool flip = bed != null ? transform.localScale.x < 0f : working && IsTargetBehind(); // 침대에서는 늘 베개(왼쪽)에 머리를 둔다
        body.localScale = new Vector3(flip ? -1f : 1f, 1f, 1f);
        Draw(poses[from], poses[to], t);
    }

    /// <summary>그 지점에 누운 그림이 있는 직원 (없으면 null) — 콜라이더는 누워도 서 있는 모양이라 클릭은 이걸로 찾는다</summary>
    public static Employee LyingAt(Vector2 world)
    {
        foreach (var look in FindObjectsByType<EmployeeLook>())
        {
            if (look.body == null || look.drawnPose != poses[SLEEP]) continue;
            foreach (var part in look.parts)
            {
                if (part.sprite == null) continue;
                var local = part.transform.InverseTransformPoint(world);
                local.z = part.sprite.bounds.center.z;
                if (part.sprite.bounds.Contains(local)) return look.employee;
            }
        }
        return null;
    }

    private static float Swing(float phase) => 0.5f - 0.5f * Mathf.Cos(phase);

    /// <summary>작업할 칸이 등 뒤에 있는지 (바로 위·아래 칸이면 보던 쪽을 본다)</summary>
    private bool IsTargetBehind()
    {
        var target = work != null ? work.CurrentWorkTarget : null;
        if (target == null || target is UnityEngine.Object o && o == null) return false;
        int dx = Mathf.FloorToInt(target.GetWorkPosition().x) - Mathf.FloorToInt(transform.position.x);
        return dx * transform.localScale.x < 0f;
    }

    private void Draw(Part[] a, Part[] b, float t)
    {
        string outfit = fixedOutfit ?? OutfitOf(employee.Equipment);
        bool changed = a != drawnPose || outfit != drawnOutfit || root.color != drawnColor;
        if (!changed && a == b) return;

        for (int i = 0; i < parts.Length; i++)
        {
            if (changed) Dress(parts[i], i < a.Length ? a[i] : default, outfit);
            if (i >= a.Length) continue;

            var rotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(a[i].degrees, b[i].degrees, t));
            Vector3 position = Vector2.Lerp(a[i].pos, b[i].pos, t);
            if (a[i].sprite == TABLE_HAIR) position += rotation * hairShift;
            parts[i].transform.localPosition = position;
            parts[i].transform.localRotation = rotation;
        }
        drawnPose = a;
        drawnOutfit = outfit;
        drawnColor = root.color;
    }

    private void Dress(SpriteRenderer part, Part p, string outfit)
    {
        Sprite sprite = null;
        Color color = new Color(p.brightness, p.brightness, p.brightness);
        if (p.sprite == TABLE_HAIR) { sprite = hair; color = hairColor; }
        else if (p.sprite == "Face1") sprite = face;
        else if (p.sprite != null) sprites.TryGetValue(p.sprite.Replace(TABLE_OUTFIT, outfit), out sprite);

        part.sprite = sprite;
        if (sprite == null) return;
        part.color = color * root.color;
        Vector2 natural = sprite.bounds.size;
        part.transform.localScale = new Vector3(p.size.x / natural.x, p.size.y / natural.y, 1f);
    }

    /// <summary>입은 장비에 맞는 옷 그림 이름. 갑옷은 옷 위에 입으므로 먼저 본다</summary>
    private static string OutfitOf(EmployeeEquipment equipment)
    {
        if (equipment == null) return TABLE_OUTFIT;
        if (equipment.GetItemInSlot(EquipmentSlot.Protector) != null) return "armor";
        var suit = equipment.GetItemInSlot(EquipmentSlot.Suit);
        if (suit == null) return "inner";
        if (suit.erosionTolerance > 0) return "hazard";
        if (suit.heatTolerance > 0) return "thermal";
        return suit.coldProtectionLevel > 2 ? "winter" : TABLE_OUTFIT; // 기본 옷도 방한 2가 있다
    }

    private void SetHair(Sprite sprite, Color color)
    {
        hair = sprite;
        hairColor = color;
        hairShift = Vector2.zero;
        if (sprite != null && hairOffsets.TryGetValue(sprite.name, out var own) && hairOffsets.TryGetValue(TABLE_HAIR, out var table))
            hairShift = own - table;
    }

    private void CreateParts()
    {
        var group = new GameObject("Look").AddComponent<SortingGroup>(); // 겹쳐 선 직원끼리 파츠가 섞이지 않게
        group.sortingLayerID = root.sortingLayerID;
        group.sortingOrder = root.sortingOrder;
        body = group.transform;
        body.SetParent(transform, false);

        int count = 0;
        foreach (var pose in poses.Values) count = Mathf.Max(count, pose.Length);
        parts = new SpriteRenderer[count];
        for (int i = 0; i < count; i++)
        {
            var part = new GameObject("Part" + i).AddComponent<SpriteRenderer>();
            part.transform.SetParent(body, false);
            part.gameObject.layer = gameObject.layer;
            part.sharedMaterial = root.sharedMaterial;
            part.sortingLayerID = root.sortingLayerID;
            part.sortingOrder = i;
            parts[i] = part;
        }
    }

    private static Sprite Pick(List<Sprite> pool, System.Random rng)
        => pool != null && pool.Count > 0 ? pool[rng.Next(pool.Count)] : null;

    #region 표 읽기

    private static void LoadTables(EmployeeGenerationConfig config)
    {
        if (loadedTable == config.poseTable) return;
        loadedTable = config.poseTable;

        sprites.Clear();
        foreach (var sprite in config.partSprites)
            if (sprite != null) sprites[sprite.name] = sprite;

        hairOffsets.Clear();
        if (config.hairTable != null)
            foreach (var row in Rows(config.hairTable)) hairOffsets[row[0]] = new Vector2(Number(row[1]), Number(row[2]));

        // 표의 줄 순서가 그리는 순서(DrawIndex)다
        poses.Clear();
        var lists = new Dictionary<string, List<Part>>();
        foreach (var row in Rows(config.poseTable))
        {
            if (!lists.TryGetValue(row[0], out var list)) lists[row[0]] = list = new List<Part>();
            list.Add(new Part
            {
                sprite = row[2],
                pos = new Vector2(Number(row[3]), Number(row[4])),
                degrees = Number(row[5]),
                size = new Vector2(Number(row[6]), Number(row[7])),
                brightness = Number(row[8])
            });
        }
        foreach (var pair in lists) poses[pair.Key] = pair.Value.ToArray();
        if (poses.ContainsKey(IDLE) && poses.ContainsKey(WALK)) poses[WALK_OTHER_LEG] = SwapLimbs(poses[WALK], poses[IDLE]);
    }

    /// <summary>표에는 걷는 자세가 한쪽 걸음만 있다 — 앞뒤 팔다리를 서로 바꿔 반대쪽 걸음을 만든다</summary>
    private static Part[] SwapLimbs(Part[] walk, Part[] idle)
    {
        var other = (Part[])walk.Clone();
        for (int far = 0; far < walk.Length; far++)
        {
            int near = System.Array.FindLastIndex(walk, p => p.sprite == walk[far].sprite);
            if (near <= far) continue;
            Vector2 apart = idle[near].pos - idle[far].pos; // 관절 사이 거리
            other[far].pos = walk[near].pos - apart;
            other[far].degrees = walk[near].degrees;
            other[near].pos = walk[far].pos + apart;
            other[near].degrees = walk[far].degrees;
        }
        // 삽은 앞쪽 손을 따라간다
        int shovel = System.Array.FindIndex(walk, p => p.sprite == "Shovel");
        int hand = System.Array.FindLastIndex(walk, p => p.sprite == "Glove");
        if (shovel >= 0 && hand >= 0) other[shovel].pos += other[hand].pos - walk[hand].pos;
        return other;
    }

    private static IEnumerable<string[]> Rows(TextAsset table)
    {
        var lines = table.text.Split('\n');
        for (int i = 1; i < lines.Length; i++) // 첫 줄은 칸 이름
        {
            string line = lines[i].Trim();
            if (line.Length > 0) yield return line.Split(',');
        }
    }

    private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    #endregion
}
