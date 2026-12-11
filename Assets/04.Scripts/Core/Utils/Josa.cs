/// <summary>
/// 한국어 조사를 앞말의 받침에 맞춰 붙입니다 — 알림에 '사수 호위대을(를)'처럼 두 형태가 같이 나오던 것을 대신한다.
/// 앞말이 한글이나 숫자로 끝나지 않으면 '이(가)' 같은 겸용 형태로 둔다.
/// </summary>
public static class Josa
{
    /// <summary>이/가</summary>
    public static string I(string word) => Attach(word, "이", "가");
    /// <summary>을/를</summary>
    public static string Eul(string word) => Attach(word, "을", "를");
    /// <summary>은/는</summary>
    public static string Eun(string word) => Attach(word, "은", "는");
    /// <summary>과/와</summary>
    public static string Gwa(string word) => Attach(word, "과", "와");

    private static string Attach(string word, string withFinal, string withoutFinal)
    {
        if (string.IsNullOrEmpty(word)) return word ?? "";
        bool? final = HasFinal(word[word.Length - 1]);
        if (final == null) return word + withFinal + "(" + withoutFinal + ")";
        return word + (final.Value ? withFinal : withoutFinal);
    }

    /// <summary>받침이 있는지 (판단할 수 없으면 null)</summary>
    private static bool? HasFinal(char c)
    {
        if (c >= '가' && c <= '힣') return (c - '가') % 28 != 0;
        if (c >= '0' && c <= '9') return "0136780".IndexOf(c) >= 0; // 영·일·삼·육·칠·팔 — 이·사·오·구는 받침 없음
        return null;
    }
}
