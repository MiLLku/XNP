using System;
using System.Collections.Generic;
using UnityEngine;
using MessagePipe;

/// <summary>
/// 메시지 로그(HUD). 레터 추가/제거 메시지를 구독해
/// 레터 버튼을 쌓는다. 우측 스트립 하단(명령 바 위)에 배치 — 새 레터가 아래로 쌓인다.
/// 많이 쌓이면 오래된 것은 '알림 n개'로 접고, 보이는 것을 지우면 접힌 것이 내려온다.
///
/// 계층:
///   MessageLog [VerticalLayoutGroup, ContentSizeFitter]
///   └── ItemTemplate (MessageLogItem, 비활성 상태로 둘 것)
/// </summary>
public class MessageLogUI : MonoBehaviour
{
    [Header("레터 템플릿")]
    [Tooltip("레터 1개 오브젝트. MessageLogItem 부착, 비활성으로 두면 런타임에 복제·풀링된다.")]
    [SerializeField] private MessageLogItem itemTemplate;

    [Header("LetterType별 강조색")]
    [SerializeField] private Color neutralColor  = new Color(0.60f, 0.60f, 0.60f, 1f);
    [SerializeField] private Color positiveColor = new Color(0.30f, 0.70f, 0.30f, 1f);
    [SerializeField] private Color threatColor   = new Color(0.80f, 0.20f, 0.20f, 1f);

    [Header("접기")]
    [Tooltip("펼쳐 보여 줄 최근 레터 수. 나머지는 맨 위에 '알림 n개' 한 줄로 접는다.")]
    [SerializeField, Min(1)] private int maxVisible = 5;

    /// <summary>위에서 아래 순서 — 접힌 줄(있으면), 그다음 오래된 레터부터</summary>
    private readonly List<MessageLogItem> _items = new List<MessageLogItem>();

    /// <summary>레터 추가/제거 메시지 구독 핸들</summary>
    private IDisposable _subscriptions;

    private void OnEnable()
    {
        _subscriptions = DisposableBag.Create(
            GameMessageBus.Subscribe<LetterAddedMessage>(_ => Refresh()),
            GameMessageBus.Subscribe<LetterRemovedMessage>(_ => Refresh()));

        Refresh();
    }

    private void OnDisable()
    {
        _subscriptions?.Dispose();
        _subscriptions = null;
    }

    private void Refresh()
    {
        if (itemTemplate == null) return;
        IReadOnlyList<Letter> letters = NotificationManager.instance != null
            ? NotificationManager.instance.Letters : Array.Empty<Letter>();

        int hidden = Mathf.Max(0, letters.Count - maxVisible);
        int row = 0;
        if (hidden > 0)
        {
            var type = LetterType.Neutral;
            for (int i = 0; i < hidden; i++)
                if (letters[i].type == LetterType.Threat) type = LetterType.Threat;
            ItemAt(row++).Bind(new Letter { title = $"알림 {hidden}개" }, ColorFor(type), null, null);
        }
        for (int i = hidden; i < letters.Count; i++)
            ItemAt(row++).Bind(letters[i], ColorFor(letters[i].type), OnLetterClicked, OnLetterRightClicked);

        for (; row < _items.Count; row++) _items[row].gameObject.SetActive(false);
    }

    private MessageLogItem ItemAt(int row)
    {
        if (row == _items.Count) _items.Add(Instantiate(itemTemplate, itemTemplate.transform.parent));
        return _items[row];
    }

    /// <summary>열어 보지 않고 확인한 것으로 처리 — 팝업의 확인과 같다</summary>
    private void OnLetterRightClicked(Letter letter) => NotificationManager.instance?.DismissLetter(letter);

    private void OnLetterClicked(Letter letter)
    {
        letter.onClick?.Invoke();   // 부가 동작(카메라 이동 등)

        var popup = UIManager.instance?.GetPanel<LetterDetailPopup>(UIPanelType.LetterDetail);
        if (popup != null) popup.Show(letter);
    }

    private Color ColorFor(LetterType t)
    {
        switch (t)
        {
            case LetterType.Threat:   return threatColor;
            case LetterType.Positive: return positiveColor;
            default:                  return neutralColor;
        }
    }
}
