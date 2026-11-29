using UnityEngine;

/// <summary>
/// HUD прототипа: литры, вода, FPS, прицел.
/// Полоса температуры убрана — первый инструмент работает на выдохах.
/// </summary>
public class ThawGameManager : MonoBehaviour
{
    private IceSurface ice;

    [Header("FPS")]
    public bool showFPS = true;
    private float fpsTimer;
    private float fpsDisplay;
    private int frameCount;

    [Header("Подсказка")]
    public bool showHint = true;

    private static Texture2D whiteTex;
    static Texture2D White
    {
        get
        {
            if (whiteTex == null)
            {
                whiteTex = new Texture2D(1, 1);
                whiteTex.SetPixel(0, 0, Color.white);
                whiteTex.Apply();
            }
            return whiteTex;
        }
    }

    void Start()
    {
        ice = FindAnyObjectByType<IceSurface>();
    }

    void Update()
    {
        frameCount++;
        fpsTimer += Time.unscaledDeltaTime;
        if (fpsTimer >= 0.5f)
        {
            fpsDisplay = frameCount / fpsTimer;
            frameCount = 0;
            fpsTimer = 0f;
        }
    }

    void OnGUI()
    {
        var label = new GUIStyle(GUI.skin.label) { fontSize = 20 };
        label.normal.textColor = Color.white;

        // --- левый верх ---
        GUI.Label(new Rect(14, 8, 460, 28), "THAW PROTOTYPE", label);

        float liters = ice != null ? ice.GetMeltedLiters() : 0f;
        GUI.Label(new Rect(14, 34, 460, 28), "Растоплено: " + liters.ToString("F0") + " л", label);

        if (WaterSystem.Instance != null)
        {
            var ws = new GUIStyle(label) { fontSize = 24 };
            ws.normal.textColor = new Color(0.45f, 0.85f, 1f);
            GUI.Label(new Rect(14, 62, 460, 32),
                "ВОДА: " + WaterSystem.Instance.Water.ToString("F0"), ws);
        }

        // --- правый верх ---
        if (showFPS)
        {
            var fs = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                alignment = TextAnchor.UpperRight
            };
            fs.normal.textColor = Color.white;
            float ms = 1000f / Mathf.Max(fpsDisplay, 0.001f);
            GUI.Label(new Rect(Screen.width - 240, 8, 226, 28),
                fpsDisplay.ToString("F0") + " FPS  (" + ms.ToString("F1") + " ms)", fs);
        }

        DrawCrosshair();

        if (showHint)
        {
            var hs = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                alignment = TextAnchor.MiddleCenter
            };
            hs.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            GUI.Label(new Rect(0, Screen.height - 46, Screen.width, 24),
                "ЛКМ — выдох (один клик = одно облако пара)", hs);
        }
    }

    void DrawCrosshair()
    {
        float cx = Screen.width * 0.5f;
        float cy = Screen.height * 0.5f;
        Color c = new Color(1f, 1f, 1f, 0.7f);

        DrawRect(new Rect(cx - 1f, cy - 9f, 2f, 18f), c);
        DrawRect(new Rect(cx - 9f, cy - 1f, 18f, 2f), c);
    }

    void DrawRect(Rect r, Color c)
    {
        Color old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, White);
        GUI.color = old;
    }
}
