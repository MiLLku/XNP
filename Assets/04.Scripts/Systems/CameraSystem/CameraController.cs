using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

/// <summary>
/// 메인 카메라 컨트롤러.
/// WASD 이동, 마우스 휠 줌, 맵 경계 제한을 담당합니다.
/// </summary>
public class CameraController : MonoBehaviour
{
    #region 상수

    private const float DEFAULT_START_X = 100f;
    private const float DEFAULT_START_Y = 150f;

    #endregion

    #region 필드

    [Header("이동 설정")]
    [Tooltip("카메라의 이동 속도")]
    [SerializeField] private float moveSpeed = 20f;

    [Header("줌 설정")]
    [Tooltip("마우스 휠 줌 속도")]
    [SerializeField] private float zoomSpeed = 10f;

    [Tooltip("최대 확대 (값이 작을수록 가까움)")]
    [SerializeField] private float minOrthographicSize = 3f;

    [Tooltip("최대 축소 (값이 클수록 멀어짐)")]
    [SerializeField] private float maxOrthographicSize = 25f;

    private Camera _cam;
    private float _minX, _maxX, _minY, _maxY;

    /// <summary>외부에서 카메라 포커스를 요청하기 위한 인스턴스 참조.</summary>
    public static CameraController Instance { get; private set; }

    #endregion

    #region 생명주기

    void Awake()
    {
        Instance = this;
    }

    void Start()
    {
        _cam = Camera.main;
        if (_cam == null)
        {
            Debug.LogError("[CameraController] Camera.main이 null입니다! MainCamera 태그를 확인하세요.");
            enabled = false;
            return;
        }

        // 맵이 이미 만들어졌으면 시작 방에서 시작한다. 아직이면 MapGenerator가 생성 직후 FocusOn으로 옮겨 준다.
        Vector3 startPos = new Vector3(DEFAULT_START_X, DEFAULT_START_Y, transform.position.z);
        var generator = MapGenerator.instance;
        if (generator != null && generator.StartingRoomY > 0)
            startPos = new Vector3(generator.StartingRoomX + 0.5f, generator.StartingRoomY + 4f, transform.position.z);

        CalculateBounds();
        ClampPosition(ref startPos);
        transform.position = startPos;
    }

    void Update()
    {
        if (_cam == null) return;

        var eventSystem = EventSystem.current;
        var focused = eventSystem != null ? eventSystem.currentSelectedGameObject : null;
        if (focused == null || !focused.TryGetComponent(out TMP_InputField field) || !field.isFocused)
        {
            // 글자를 넣지 않을 때는 한글 조합을 끈다 — 입력칸은 포커스를 얻을 때 TMP가 스스로 On으로 켠다
            if (Application.isFocused && Input.imeCompositionMode != IMECompositionMode.Off)
                Input.imeCompositionMode = IMECompositionMode.Off;
            MoveCamera(ReadMoveKeys());
        }

        // 마우스 휠 줌 — UI 위에서는 패널 스크롤에 양보한다
        float scrollInput = Input.GetAxis("Mouse ScrollWheel");
        if (scrollInput != 0f && !UIManager.PointerOverUI)
        {
            float currentZoom = _cam.orthographicSize;
            currentZoom -= scrollInput * zoomSpeed;
            currentZoom = Mathf.Clamp(currentZoom, minOrthographicSize, maxOrthographicSize);
            _cam.orthographicSize = currentZoom;
        }
    }

    // 편집기 글자 칸까지 막지 않게 게임이 끝나면 되돌린다
    void OnDisable() => Input.imeCompositionMode = IMECompositionMode.Auto;

    /// <summary>
    /// WASD·화살표. 키를 막 누르면 뗀 뒤에도 한쪽으로 계속 가는 증상이 있어 옛 입력 대신 새 입력으로 읽는다.
    /// </summary>
    private static Vector2 ReadMoveKeys()
    {
        var keys = Keyboard.current;
        if (keys == null || !Application.isFocused) return Vector2.zero;

        float x = 0f, y = 0f;
        if (keys.aKey.isPressed || keys.leftArrowKey.isPressed) x -= 1f;
        if (keys.dKey.isPressed || keys.rightArrowKey.isPressed) x += 1f;
        if (keys.sKey.isPressed || keys.downArrowKey.isPressed) y -= 1f;
        if (keys.wKey.isPressed || keys.upArrowKey.isPressed) y += 1f;
        return new Vector2(x, y);
    }

    private void MoveCamera(Vector2 direction)
    {
        // 게임 진행을 멈추거나 배속을 바꿔도 카메라는 같은 속도로 움직인다.
        transform.Translate((Vector3)direction.normalized * (moveSpeed * Time.unscaledDeltaTime));
    }

    void LateUpdate()
    {
        if (_cam == null) return;

        CalculateBounds();
        Vector3 pos = transform.position;
        ClampPosition(ref pos);
        transform.position = pos;
    }

    #endregion

    #region 경계 제한

    /// <summary>
    /// 현재 줌 레벨에 맞는 카메라 이동 범위를 계산합니다.
    /// </summary>
    private void CalculateBounds()
    {
        float camHeight = _cam.orthographicSize;
        float camWidth = _cam.orthographicSize * _cam.aspect;

        _minX = camWidth;
        _maxX = GameMap.MAP_WIDTH - camWidth;
        _minY = camHeight;
        _maxY = GameMap.MAP_HEIGHT - camHeight;
    }

    private void ClampPosition(ref Vector3 pos)
    {
        pos.x = Mathf.Clamp(pos.x, _minX, _maxX);
        pos.y = Mathf.Clamp(pos.y, _minY, _maxY);
    }

    #endregion

    #region 공개 API

    /// <summary>
    /// 현재 마우스 위치를 월드 좌표로 반환합니다.
    /// </summary>
    public Vector3 GetMouseWorldPosition()
    {
        Vector3 mousePos = Input.mousePosition;
        mousePos.z = -_cam.transform.position.z;
        return _cam.ScreenToWorldPoint(mousePos);
    }

    /// <summary>
    /// 지정한 월드 좌표로 카메라를 즉시 이동합니다(맵 경계 제한 적용).
    /// 알림 배너 클릭 시 대상 직원으로 점프하는 데 사용합니다.
    /// </summary>
    /// <param name="worldPos">바라볼 월드 좌표</param>
    public void FocusOn(Vector3 worldPos)
    {
        if (_cam == null) _cam = Camera.main;
        if (_cam == null) return;

        Vector3 pos = new Vector3(worldPos.x, worldPos.y, transform.position.z);
        CalculateBounds();
        ClampPosition(ref pos);
        transform.position = pos;
    }

    #endregion
}
