using UnityEngine;


public class MatchManager : MonoBehaviour
{
    public static MatchManager Instance { get; private set; }

    [SerializeField] Transform flag;
    [SerializeField] Actioning attacker;        
    [SerializeField] float matchLength = 120f;   
    [SerializeField] float captureTime = 10f;   
    [SerializeField] float captureRadius = 6f;    
    [SerializeField] bool drainWhenOffFlag = true;

    public float TimeLeft { get; private set; }
    public float CaptureProgress { get; private set; }
    public float CaptureTime => captureTime;
    public float CaptureRadius => captureRadius;
    public Vector3 FlagPosition => flag.position;
    public bool IsOver { get; private set; }
    public string Result { get; private set; } = "";

    GUIStyle style;
    GUIStyle shadow;

    void Awake()
    {
        Instance = this;
        TimeLeft = matchLength;
    }

    void Update()
    {
        if (IsOver) return;

        TimeLeft -= Time.deltaTime;

        if (attacker == null)                           
        {
            End("BLUE WINS - attacker eliminated");
            return;
        }

        if (IsOnFlag(attacker.transform.position))
            CaptureProgress += Time.deltaTime;
        else if (drainWhenOffFlag)
            CaptureProgress = Mathf.Max(0f, CaptureProgress - Time.deltaTime);

        if (CaptureProgress >= captureTime)
        {
            CaptureProgress = captureTime;
            End("RED WINS - flag captured");
            return;
        }

        if (TimeLeft <= 0f)
        {
            TimeLeft = 0f;
            End("BLUE WINS - time ran out");
        }
    }

    public bool IsOnFlag(Vector3 position) => DistanceToFlag(position) <= captureRadius;

    public float DistanceToFlag(Vector3 position)
    {
        Vector3 a = position, b = flag.position;
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    void End(string result)
    {
        IsOver = true;
        Result = result;
        Debug.Log("MATCH OVER: " + result);
    }

    void OnGUI()
    {
        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label) { fontSize = 28, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter };
            style.normal.textColor = Color.white;
            shadow = new GUIStyle(style);
            shadow.normal.textColor = Color.black;
        }

        string text = $"{Mathf.CeilToInt(TimeLeft) / 60}:{Mathf.CeilToInt(TimeLeft) % 60:00}\n"
                    + $"Capture {CaptureProgress:0.0} / {captureTime:0}s";
        if (IsOver)
            text += "\n\n" + Result;

        Rect rect = new Rect(Screen.width / 2f - 300f, 20f, 600f, 220f);
        GUI.Label(new Rect(rect.x + 2, rect.y + 2, rect.width, rect.height), text, shadow);
        GUI.Label(rect, text, style);
    }
}
