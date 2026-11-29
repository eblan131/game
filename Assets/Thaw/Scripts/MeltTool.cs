using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Инструмент "Выдох" — стартовый уровень.
/// Один клик ЛКМ = непрерывная струя пара изо рта с дымным следом.
/// Зажать нельзя: работает только нажатие, а не удержание.
/// Тает очень мало льда за выдох.
/// </summary>
public class MeltTool : MonoBehaviour
{
    [Header("Луч")]
    public Camera playerCamera;
    public float maxDistance = 300f;

    [Header("Выдох")]
    [Tooltip("Радиус таяния за один выдох, м")]
    public float exhaleRadius = 1.8f;

    [Tooltip("Сколько льда плавит один выдох (1.0 = насквозь)")]
    public float exhaleAmount = 0.0023f;

    [Tooltip("Пауза между выдохами, с")]
    public float exhaleCooldown = 0.5f;

    [Header("Пар изо рта")]
    [Tooltip("Смещение эмиттера вправо от центра глаз, м")]
    public float mouthRight = 0.28f;

    [Tooltip("Смещение эмиттера вниз, м")]
    public float mouthDown = 0.12f;

    [Tooltip("Смещение эмиттера вперёд, м")]
    public float mouthForward = 0.50f;

    [Tooltip("Сколько частиц пара в одном выдохе")]
    public int steamParticles = 500;

    [Tooltip("Как долго выходит пар изо рта (эмиссия растянута во времени), с")]
    public float steamDuration = 0.30f;

    private IceSurface ice;
    private float cooldown;
    private ParticleSystem steam;
    private Coroutine breathRoutine;

    void Start()
    {
        if (playerCamera == null) playerCamera = GetComponent<Camera>();
        if (playerCamera == null) playerCamera = Camera.main;

        ice = FindAnyObjectByType<IceSurface>();
        steam = CreateSteam();
    }

    void Update()
    {
        if (cooldown > 0f) cooldown -= Time.deltaTime;

        if (Mouse.current == null) return;

        // ВАЖНО: wasPressedThisFrame, а не isPressed — зажать нельзя
        if (!Mouse.current.leftButton.wasPressedThisFrame) return;
        if (cooldown > 0f) return;

        BreatheOut();
    }

    void BreatheOut()
    {
        if (ice == null) ice = FindAnyObjectByType<IceSurface>();
        if (ice == null || playerCamera == null) return;

        Ray ray = playerCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f));
        if (!Physics.Raycast(ray, out RaycastHit hit, maxDistance)) return;

        // дышим только на лёд
        if (hit.collider.GetComponent<IceSurface>() == null) return;

        cooldown = exhaleCooldown;

        float liters = ice.MeltAtWorld(hit.point, exhaleRadius, exhaleAmount);
        if (liters > 0f && WaterSystem.Instance != null)
            WaterSystem.Instance.GiveFromMelt(liters);

        PuffSteam();
    }

    /// <summary>
    /// Пар вылетает изо рта игрока непрерывной струёй с дымным следом.
    /// </summary>
    void PuffSteam()
    {
        if (steam == null || playerCamera == null) return;

        if (breathRoutine != null) StopCoroutine(breathRoutine);
        breathRoutine = StartCoroutine(BreathRoutine());
    }

    IEnumerator BreathRoutine()
    {
        if (!steam.isPlaying) steam.Play();

        float rate = steamParticles / Mathf.Max(0.01f, steamDuration);
        float remaining = steamParticles;
        float t = 0f;

        while (t < steamDuration && remaining > 0.5f)
        {
            t += Time.deltaTime;

            // эмиттер всегда у рта — струя гнётся вслед за взглядом
            Transform c = playerCamera.transform;
            steam.transform.SetPositionAndRotation(
                c.position
                + c.forward * mouthForward
                + c.right  * mouthRight
                - c.up     * mouthDown,
                c.rotation);

            float toEmit = rate * Time.deltaTime;
            int n = Mathf.FloorToInt(toEmit);
            if (n > 0)
            {
                if (n > remaining) n = Mathf.FloorToInt(remaining);
                steam.Emit(n);
                remaining -= n;
            }

            yield return null;
        }

        // добиваем остаток
        if (remaining > 0.5f)
            steam.Emit(Mathf.Max(1, Mathf.FloorToInt(remaining)));
    }

    // ------------------------------------------------------------- пар

    ParticleSystem CreateSteam()
    {
        var go = new GameObject("SteamPuff");
        go.transform.SetParent(transform, false);

        var ps = go.AddComponent<ParticleSystem>();

        // AddComponent сразу запускает систему, а duration менять на живой нельзя
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        // система играет постоянно (эмиссия выключена), частицы выпускаем вручную.
        // Если система остановлена, Emit() создаёт частицы, но они не рисуются.
        var main = ps.main;
        main.loop = true;
        main.duration = 5f;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        // Струя с дымным следом: время жизни дольше кулдауна,
        // чтобы хвост оставался в воздухе, пока вылетает новая струя.
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.15f, 1.45f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(3.2f, 6.2f);   // разброс = длина трубочки
        main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.18f);  // тонкая
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new Color(0.94f, 0.97f, 1f, 0.55f);
        // лёгкое всплывание: край следа растворяется, поднимаясь, как настоящий пар
        main.gravityModifier = -0.04f;
        main.maxParticles = 4000;

        var em = ps.emission;
        em.enabled = false;              // только по клику

        // ШИРОКАЯ ТРУБКА: конус достаточно широкий, чтобы сечение не сходилось
        // в одну точку на экране при виде от первого лица, но всё ещё узкая струя
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 8f;
        shape.radius = 0.04f;

        // плавное появление и медленное растворение — длинный хвост
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[]
            {
                new GradientColorKey(Color.white, 0f),
                new GradientColorKey(new Color(0.78f, 0.90f, 1f), 1f)
            },
            new[]
            {
                new GradientAlphaKey(0f, 0f),
                new GradientAlphaKey(0.90f, 0.06f),
                new GradientAlphaKey(0.55f, 0.40f),
                new GradientAlphaKey(0.28f, 0.75f),
                new GradientAlphaKey(0f, 1f)
            });
        col.color = grad;

        // держим трубочку тонкой, но к концу пухнет и растворяется, как настоящий пар
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f,
            new AnimationCurve(
                new Keyframe(0f, 0.45f),
                new Keyframe(0.30f, 0.70f),
                new Keyframe(0.65f, 1.30f),
                new Keyframe(1f, 2.60f)));

        // ВАЖНО: limitVelocityOverLifetime здесь нельзя — он уравнивает
        // скорости всех частиц, и струя превращается в плоский диск,
        // летящий вперёд. Нам нужен разброс скоростей, чтобы получилась
        // вытянутая трубочка.
        var limit = ps.limitVelocityOverLifetime;
        limit.enabled = false;

        ps.Play();

        var rend = go.GetComponent<ParticleSystemRenderer>();
        rend.renderMode = ParticleSystemRenderMode.Billboard;
        rend.material = CreateSteamMaterial();
        rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rend.receiveShadows = false;

        return ps;
    }

    Material CreateSteamMaterial()
    {
        Shader sh = Shader.Find("Particles/Standard Unlit");
        if (sh == null) sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");

        var mat = new Material(sh);
        mat.mainTexture = MakeSoftCircle(64);

        // прозрачность
        if (mat.HasProperty("_Mode"))
        {
            mat.SetFloat("_Mode", 2f); // Fade
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.renderQueue = 3000;
        }

        return mat;
    }

    Texture2D MakeSoftCircle(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        float c = (size - 1) * 0.5f;
        var px = new Color32[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x - c) / c;
                float dy = (y - c) / c;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - d);
                a *= a;                       // мягкий край
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        }

        tex.SetPixels32(px);
        tex.Apply(false);
        return tex;
    }
}
