using UnityEngine;

[ExecuteAlways]
[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(MeshRenderer))]
public class IceSurface : MonoBehaviour
{
    [Header("Grid")]
    [Range(8, 160)]
    public int resolution = 120;
    public float planeSize = 600f;  // 10x bigger (was 60) - 6000 was too big

    [Header("Ice")]
    public float iceHeight = 8f;
    public float meltRateMultiplier = 1f;
    public float minThickness = 0.05f;

    [Header("Smooth melting")]
    [Tooltip("Сколько раз размывать поле таяния после выдоха. Больше = плавнее воронка")]
    [Range(0, 6)]
    public int smoothIterations = 5;

    [Header("Look")]
    [Tooltip("Мир: сколько метров приходится на один повтор текстуры")]
    public float textureWorldScale = 32f;  // 2x stretched (was 16)
    public int textureSize = 256;

    [Header("Performance")]
    public float colliderUpdateInterval = 0.5f;

    private Mesh mesh;
    private MeshCollider meshCol;
    private float[,] meltMap;
    private float[,] meltTmp;
    private bool vertsDirty = false;
    private bool colliderDirty = false;
    private float colliderTimer = 0f;

    // лёгкий коллайдер: только верхняя поверхность (2 тр-ка на ячейку вместо 20)
    private Mesh colMesh;
    private Vector3[] colVerts;

    // юбка — только 4 ВНЕШНИЕ стенки плиты
    private int[] skirtBase;
    private int[] skirtGridA;
    private int[] skirtGridB;
    private Vector3[] skirtNormal;

    // раскладка вершин: углы сетки [0..w*w) → центры ячеек → низ → юбка
    private int centerBase;
    private int botBase;

    // сюда кладётся ТОЛЬКО новая порция таяния — её и размываем,
    // чтобы старая яма не расползалась обратно
    private float[,] meltDelta;

    // собственные буферы — не читаем mesh.vertices каждый раз (это аллокация на мегабайты)
    private Vector3[] vBuf;
    private Vector2[] uvBuf;
    private Vector3[] nBuf;

    private float[] hGrid;      // (res+1)^2 высот
    private Vector3[] nGrid;    // (res+1)^2 нормалей

    private float meltedLiters;

    private Texture2D iceTex;
    private Texture2D iceNormalTex;
    private Texture2D iceDetailNormalTex;

    // грязный прямоугольник в координатах ЯЧЕЕК — обновляем только его
    private bool regionDirty;
    private int dirtyX0, dirtyX1, dirtyZ0, dirtyZ1;

    const int VPC = 8;   // не используется, оставлено для совместимости
    const int TPC = 4;

    const int TOP = 0, BOT = 4;

    // НЕ Start: с [ExecuteAlways] OnEnable вызывается и в редакторе,
    // поэтому лёд видно на сцене без запуска игры.
    void OnEnable()
    {
        BuildAll();
    }

    void OnDisable()
    {
        if (Application.isPlaying) return;
        DestroyRuntime();
    }

#if UNITY_EDITOR
    void OnValidate()
    {
        if (Application.isPlaying) return;
        UnityEditor.EditorApplication.delayCall -= DelayedRebuild;
        UnityEditor.EditorApplication.delayCall += DelayedRebuild;
    }

    void DelayedRebuild()
    {
        if (this == null || !isActiveAndEnabled || Application.isPlaying) return;
        BuildAll();
    }
#endif

    void BuildAll()
    {
        DestroyRuntime();

        var mf = GetComponent<MeshFilter>();
        var mr = GetComponent<MeshRenderer>();

        mesh = new Mesh { name = "ThickIce" };
        mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.hideFlags = HideFlags.DontSave;
        mf.sharedMesh = mesh;

        meshCol = GetComponent<MeshCollider>();
        if (meshCol == null) meshCol = gameObject.AddComponent<MeshCollider>();

        mr.sharedMaterial = BuildIceMaterial();
        // плита теперь закрытая (верх + низ + юбка), двусторонние тени не нужны
        // и только дают полосы на стыках
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        mr.receiveShadows = true;

        BuildMesh();          // создаёт буферы, meltMap и лёгкий коллайдер
        UpdateMeshCollider();
    }

    /// <summary>Убирает сгенерированные объекты, чтобы они не попали в файл сцены.</summary>
    void DestroyRuntime()
    {
        var mf = GetComponent<MeshFilter>();
        if (mf != null) mf.sharedMesh = null;

        var mr = GetComponent<MeshRenderer>();
        if (mr != null)
        {
            Material m = mr.sharedMaterial;
            mr.sharedMaterial = null;
            if (m != null) Kill(m);
        }

        if (iceTex != null) { Kill(iceTex); iceTex = null; }
        if (iceNormalTex != null) { Kill(iceNormalTex); iceNormalTex = null; }
        if (iceDetailNormalTex != null) { Kill(iceDetailNormalTex); iceDetailNormalTex = null; }
        if (meshCol != null) meshCol.sharedMesh = null;
        if (mesh != null) { Kill(mesh); mesh = null; }
        if (colMesh != null) { Kill(colMesh); colMesh = null; }

        vBuf = null; uvBuf = null; nBuf = null;
        hGrid = null; nGrid = null;
        meltMap = null; meltTmp = null;
        colVerts = null;
        vertsDirty = false; colliderDirty = false; regionDirty = false;
        meltedLiters = 0f;
    }

    static void Kill(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o);
        else DestroyImmediate(o);
    }

    void Update()
    {
        if (vertsDirty && meltMap != null)
        {
            UpdateDeformed();
            vertsDirty = false;
            regionDirty = false;
        }

        colliderTimer -= Time.deltaTime;

        // пересобираем коллайдер ТОЛЬКО когда меш реально менялся.
        // Иначе каждые полсекунды ловим hitch на 30 мс просто так.
        if (colliderDirty && colliderTimer <= 0f)
        {
            UpdateMeshCollider();
            colliderDirty = false;
            colliderTimer = colliderUpdateInterval;
        }
    }

    // ---------------------------------------------------------------- материал

    int textureVersion = 3; // Increment to force texture regeneration

    Material BuildIceMaterial()
    {
        var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        mat.hideFlags = HideFlags.DontSave;

        iceTex = MakeIceTexture(512);
        iceNormalTex = MakeIceNormalTexture(512);
        iceDetailNormalTex = MakeIceDetailNormalTexture(512);

        mat.SetTexture("_BaseMap", iceTex);
        mat.SetTexture("_BumpMap", iceNormalTex);
        mat.SetFloat("_BumpScale", 1.5f);
        mat.SetTexture("_DetailNormalMap", iceDetailNormalTex);
        mat.SetFloat("_DetailNormalMapScale", 2.0f);
        mat.SetColor("_BaseColor", Color.white);
        mat.SetFloat("_Smoothness", 0.85f);   // Higher for ice specular
        mat.SetFloat("_Metallic", 0.0f);
        mat.SetFloat("_OcclusionStrength", 0.5f);

        // === TRANSLUCENT ICE - mostly opaque, subtle edge transparency ===
        mat.SetFloat("_Surface", 1f);              // Transparent
        mat.SetFloat("_Blend", 0f);                // Alpha blend
        mat.SetFloat("_ZWrite", 0f);               // No depth write for transparency sorting
        mat.SetFloat("_Cull", 2f);                 // Backface culling (front only)
        mat.SetFloat("_SrcBlend", 1f);             // SrcAlpha
        mat.SetFloat("_DstBlend", 10f);            // OneMinusSrcAlpha
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.EnableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.renderQueue = 3000;                    // Transparent queue

        // Subsurface emission
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", new Color(0.02f, 0.05f, 0.12f));

        // 32x tiling (2x stretch)
        mat.mainTextureScale = Vector2.one * 32f;
        mat.mainTextureOffset = Vector2.zero;

        return mat;
    }

    Texture2D MakeIceTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
        tex.hideFlags = HideFlags.DontSave;
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Trilinear;
        tex.anisoLevel = 8;

        var px = new Color32[size * size];

        // === ICE PALETTE ===
        Color deepIce    = new Color(0.06f, 0.15f, 0.28f);
        Color midIce     = new Color(0.12f, 0.30f, 0.48f);
        Color clearIce   = new Color(0.25f, 0.50f, 0.72f);
        Color surfIce    = new Color(0.45f, 0.72f, 0.90f);
        Color brightSurf = new Color(0.65f, 0.88f, 1.00f);
        Color hoarFrost  = new Color(0.95f, 1.00f, 1.00f);
        Color crackWhite = new Color(0.90f, 0.97f, 1.00f);
        Color crackBlue  = new Color(0.30f, 0.60f, 0.90f);
        Color bubbleDark = new Color(0.04f, 0.10f, 0.18f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float v = (float)y / size;

                // SCALED DOWN 5x for LARGER features (was 2.0, 4.5, 9.0, 18.0, 36.0)
                float d1 = Mathf.PerlinNoise(u * 0.4f + 13.7f, v * 0.4f + 5.3f);
                float d2 = Mathf.PerlinNoise(u * 0.9f + 41.2f, v * 0.9f + 71.9f);
                float d3 = Mathf.PerlinNoise(u * 1.8f + 91.1f, v * 1.8f + 27.4f);
                float d4 = Mathf.PerlinNoise(u * 3.6f + 137.0f, v * 3.6f + 89.0f);
                float d5 = Mathf.PerlinNoise(u * 7.2f + 211.0f, v * 7.2f + 173.0f);
                float density = d1 * 0.40f + d2 * 0.25f + d3 * 0.15f + d4 * 0.12f + d5 * 0.08f;

                // DRAMATIC color gradient
                Color c = Color.Lerp(deepIce, midIce, Mathf.SmoothStep(0f, 0.8f, density));
                c = Color.Lerp(c, clearIce, Mathf.SmoothStep(0.2f, 0.6f, density));
                c = Color.Lerp(c, surfIce, Mathf.SmoothStep(0.5f, 0.85f, density));
                c = Color.Lerp(c, brightSurf, Mathf.SmoothStep(0.8f, 1.0f, density) * 0.8f);

                // CRACKS - SCALED 5x (was 10, 20, 40)
                float crack1 = RidgeNoise(u * 2f + 100f, v * 2f + 200f);
                float crack2 = RidgeNoise(u * 4f + 300f, v * 4f + 400f);
                float crack3 = RidgeNoise(u * 8f + 500f, v * 8f + 600f);
                float crackNet = crack1 * 0.55f + crack2 * 0.30f + crack3 * 0.15f;
                crackNet = Mathf.Pow(Mathf.Clamp01(crackNet * 3.0f), 1.6f);

                if (crackNet > 0.05f)
                {
                    float crackEdge = Mathf.Clamp01(crackNet * 3f);
                    c = Color.Lerp(c, crackBlue, crackNet * 0.7f);
                    c = Color.Lerp(c, crackWhite, crackEdge * 0.9f);
                }

                // MICRO CRACKS - SCALED 5x (was 80)
                float microCrack = RidgeNoise(u * 16f + 700f, v * 16f + 800f);
                microCrack = Mathf.Pow(Mathf.Clamp01(microCrack * 5f), 2.0f);
                c = Color.Lerp(c, new Color(0.55f, 0.80f, 0.95f), microCrack * 0.4f);

                // BUBBLES - SCALED 5x (was 28, 60)
                float bubble = VoronoiNoise(u * 5.6f + 800f, v * 5.6f + 900f);
                if (bubble < 0.12f)
                {
                    float bubbleIntensity = 1f - bubble / 0.12f;
                    c = Color.Lerp(c, bubbleDark, bubbleIntensity * 0.7f);
                }

                float microBubble = VoronoiNoise(u * 12f + 1000f, v * 12f + 1100f);
                if (microBubble < 0.05f)
                {
                    c = Color.Lerp(c, new Color(0.08f, 0.18f, 0.30f), (1f - microBubble/0.05f) * 0.5f);
                }

                // FROST - SCALED 5x (was 140, 280, 560)
                float frost1 = Mathf.PerlinNoise(u * 28f + 1100f, v * 28f + 1200f);
                float frost2 = Mathf.PerlinNoise(u * 56f + 1300f, v * 56f + 1400f);
                float frost3 = Mathf.PerlinNoise(u * 112f + 1500f, v * 112f + 1600f);
                float frostMask = Mathf.Abs(frost1 - 0.5f) * 0.5f + Mathf.Abs(frost2 - 0.5f) * 0.3f + Mathf.Abs(frost3 - 0.5f) * 0.2f;
                if (frostMask < 0.025f)
                {
                    float k = 1f - frostMask / 0.025f;
                    c = Color.Lerp(c, hoarFrost, k * 0.6f);
                }

                // SUBSURFACE
                float ssDepth = 1f - density;
                c.r += ssDepth * 0.04f;
                c.g += ssDepth * 0.08f;
                c.b += ssDepth * 0.14f;

                // SPECULAR - SCALED 5x (was 160)
                float specVar = Mathf.PerlinNoise(u * 32f + 1500f, v * 32f + 1600f);
                float gloss = 0.75f + specVar * 0.25f;
                c *= gloss;

                // FRESNEL - SCALED 5x (was 5) - bright edges for ice look
                float edgeDetect = Mathf.Abs(Mathf.PerlinNoise(u * 1f + 2000f, v * 1f + 2100f) - 0.5f) * 2f;
                if (edgeDetect > 0.7f) c *= 1.0f + (edgeDetect - 0.7f) * 2.0f;

                // MURKY ICE: desaturate deep areas
                float murk = 1f - density * 0.5f;
                float gray = (c.r + c.g + c.b) / 3f;
                c = Color.Lerp(c, new Color(gray, gray, gray), murk * 0.35f);
                
                // Darken dense ice slightly
                c *= 0.88f + density * 0.12f;

                c.r = Mathf.Clamp01(c.r);
                c.g = Mathf.Clamp01(c.g);
                c.b = Mathf.Clamp01(c.b);

                // === ALPHA: 95-99% opaque, only grazing angles slightly transparent ===
                // Base alpha: 0.95 (thin) to 0.99 (thick) - essentially opaque
                float alpha = Mathf.Lerp(0.95f, 0.99f, density);
                
                // Fresnel: edges catch light, slightly more transparent (simulate thin edges)
                if (edgeDetect > 0.75f)
                {
                    float fresnel = (edgeDetect - 0.75f) * 4f;  // 0 to 1 at max edge
                    alpha = Mathf.Lerp(alpha, 0.85f, fresnel);  // edges down to 85%
                }
                
                // Cracks: slightly more transparent
                alpha *= 1f - crackNet * 0.08f;
                
                // Frost: fully opaque
                if (frostMask < 0.025f) alpha = 0.99f;
                
                alpha = Mathf.Clamp01(alpha);

                px[y * size + x] = new Color32(
                    (byte)(c.r * 255), 
                    (byte)(c.g * 255), 
                    (byte)(c.b * 255), 
                    (byte)(alpha * 255)
                );
            }
        }

        tex.SetPixels32(px);
        tex.Apply(true);
        return tex;
    }

    // Ridge noise for crack-like patterns
    float RidgeNoise(float x, float y)
    {
        float n = Mathf.PerlinNoise(x, y);
        return 1f - Mathf.Abs(n - 0.5f) * 2f;
    }

    // Voronoi noise for bubble/cellular patterns
    float VoronoiNoise(float x, float y)
    {
        int ix = Mathf.FloorToInt(x);
        int iy = Mathf.FloorToInt(y);
        float minDist = 10f;
        
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                float hx = x - (ix + dx);
                float hy = y - (iy + dy);
                
                // Pseudo-random cell center
                uint hash = (uint)((ix + dx) * 73856093 ^ (iy + dy) * 19349663);
                hash = (hash ^ (hash >> 13)) * 1274126177;
                hash = (hash ^ (hash >> 16)) * 2695988057;
                float cx = (hash & 0xFFFF) / 65535f - 0.5f;
                hash = (hash >> 16) * 1274126177;
                float cy = (hash & 0xFFFF) / 65535f - 0.5f;
                
                float dist = Mathf.Sqrt((hx - cx) * (hx - cx) + (hy - cy) * (hy - cy));
                if (dist < minDist) minDist = dist;
            }
        }
        return minDist;
    }

    Texture2D MakeIceNormalTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
        tex.hideFlags = HideFlags.DontSave;
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Trilinear;

        // Height function with SAME 5x scaled frequencies as albedo
        System.Func<float, float, float> heightAt = (u, v) =>
        {
            float h = 0f;

            // Base undulations - SCALED 5x (was 4, 8)
            h += Mathf.PerlinNoise(u * 0.8f + 10f, v * 0.8f + 20f) * 0.5f;
            h += Mathf.PerlinNoise(u * 1.6f + 30f, v * 1.6f + 40f) * 0.25f;

            // CRACKS - SCALED 5x (was 12, 24, 48)
            float crack1 = RidgeNoise(u * 2.4f + 100f, v * 2.4f + 200f);
            float crack2 = RidgeNoise(u * 4.8f + 300f, v * 4.8f + 400f);
            float crack3 = RidgeNoise(u * 9.6f + 500f, v * 9.6f + 600f);
            float crackNet = crack1 * 0.5f + crack2 * 0.3f + crack3 * 0.2f;
            crackNet = Mathf.Pow(Mathf.Clamp01(crackNet * 2.5f), 1.8f);
            h -= crackNet * 0.85f;

            // Micro detail - SCALED 5x (was 40, 80, 160)
            h += Mathf.PerlinNoise(u * 8f + 500f, v * 8f + 600f) * 0.12f;
            h += Mathf.PerlinNoise(u * 16f + 700f, v * 16f + 800f) * 0.05f;
            h += Mathf.PerlinNoise(u * 32f + 900f, v * 32f + 1000f) * 0.02f;

            // Bubble dimples - SCALED 5x (was 40)
            float bubble = VoronoiNoise(u * 8f + 800f, v * 8f + 900f);
            if (bubble < 0.06f) h -= (1f - bubble / 0.06f) * 0.15f;

            return h;
        };

        float eps = 1f / size;
        var px = new Color32[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float v = (float)y / size;

                float hL = heightAt(u - eps, v);
                float hR = heightAt(u + eps, v);
                float hD = heightAt(u, v - eps);
                float hU = heightAt(u, v + eps);

                Vector3 n = new Vector3(hL - hR, 2.0f * eps * 12f, hD - hU).normalized;

                float nx = n.x * 0.5f + 0.5f;
                float ny = n.y * 0.5f + 0.5f;
                float nz = n.z * 0.5f + 0.5f;
                px[y * size + x] = new Color(nx, ny, nz, nx);
            }
        }

        tex.SetPixels32(px);
        tex.Apply(true);
        return tex;
    }

    Texture2D MakeIceDetailNormalTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
        tex.hideFlags = HideFlags.DontSave;
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Trilinear;

        // HIGH-FREQUENCY micro-detail for close-up view
        System.Func<float, float, float> detailHeight = (u, v) =>
        {
            float h = 0f;
            // Very fine surface scratches and crystal facets
            h += Mathf.PerlinNoise(u * 300f + 2000f, v * 300f + 2100f) * 0.08f;
            h += Mathf.PerlinNoise(u * 600f + 2200f, v * 600f + 2300f) * 0.04f;
            h += RidgeNoise(u * 500f + 2400f, v * 500f + 2500f) * 0.06f;
            return h;
        };

        float eps = 1f / size;
        var px = new Color32[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float v = (float)y / size;

                float hL = detailHeight(u - eps, v);
                float hR = detailHeight(u + eps, v);
                float hD = detailHeight(u, v - eps);
                float hU = detailHeight(u, v + eps);

                Vector3 n = new Vector3(hL - hR, 2.0f * eps * 25f, hD - hU).normalized;

                float nx = n.x * 0.5f + 0.5f;
                float ny = n.y * 0.5f + 0.5f;
                float nz = n.z * 0.5f + 0.5f;
                px[y * size + x] = new Color(nx, ny, nz, nx);
            }
        }

        tex.SetPixels32(px);
        tex.Apply(true);
        return tex;
    }

    float YAt(int x, int z)
    {
        float m = meltMap[x, z];
        float y = Mathf.Lerp(iceHeight, minThickness, m);
        return m >= 0.999f ? 0f : y;
    }

    void BuildMesh()
    {
        int res = resolution;
        int w = res + 1;
        int cells = res * res;
        int skQuads = 4 * res;

        // ОБЩИЕ вершины на всю плиту: верх — углы сетки + центр каждой ячейки,
        // низ — своя сетка, юбка — 4 внешние стенки. Никаких нахлёстов между
        // ячейками, поэтому стыков физически не существует.
        centerBase = w * w;
        botBase = centerBase + cells;
        int skirtVertBase = botBase + w * w;

        int vc = skirtVertBase + skQuads * 4;
        int tc = cells * 4 + cells * 2 + skQuads * 2;

        var v = new Vector3[vc];
        var uv = new Vector2[vc];
        var t = new int[tc * 3];

        float half = planeSize * 0.5f;
        float cs = planeSize / res;
        float uvS = 1f / Mathf.Max(0.01f, textureWorldScale);

        // ---- верх: углы сетки ----
        for (int z = 0; z < w; z++)
            for (int x = 0; x < w; x++)
            {
                int g = z * w + x;
                float wx = -half + x * cs, wz = -half + z * cs;
                v[g] = new Vector3(wx, iceHeight, wz);
                uv[g] = new Vector2((wx + half) * uvS, (wz + half) * uvS);
            }

        // ---- верх: центры ячеек ----
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                int c = centerBase + z * res + x;
                float wx = -half + (x + 0.5f) * cs, wz = -half + (z + 0.5f) * cs;
                v[c] = new Vector3(wx, iceHeight, wz);
                uv[c] = new Vector2((wx + half) * uvS, (wz + half) * uvS);
            }

        // ---- низ ----
        for (int z = 0; z < w; z++)
            for (int x = 0; x < w; x++)
            {
                int g = botBase + z * w + x;
                float wx = -half + x * cs, wz = -half + z * cs;
                v[g] = new Vector3(wx, 0f, wz);
                uv[g] = new Vector2((wx + half) * uvS, (wz + half) * uvS);
            }

        int ti = 0;

        // ---- верх: 4 треугольника вокруг центра ячейки ----
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                int c  = centerBase + z * res + x;
                int g00 = z * w + x;
                int g01 = (z + 1) * w + x;
                int g10 = z * w + (x + 1);
                int g11 = (z + 1) * w + (x + 1);

                t[ti++] = c; t[ti++] = g00; t[ti++] = g01;
                t[ti++] = c; t[ti++] = g01; t[ti++] = g11;
                t[ti++] = c; t[ti++] = g11; t[ti++] = g10;
                t[ti++] = c; t[ti++] = g10; t[ti++] = g00;
            }

        // ---- низ ----
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                int g00 = botBase + z * w + x;
                int g01 = botBase + (z + 1) * w + x;
                int g10 = botBase + z * w + (x + 1);
                int g11 = botBase + (z + 1) * w + (x + 1);

                t[ti++] = g00; t[ti++] = g10; t[ti++] = g01;
                t[ti++] = g10; t[ti++] = g11; t[ti++] = g01;
            }

        // ---- юбка: 4 внешние стенки ----
        skirtBase = new int[skQuads];
        skirtGridA = new int[skQuads];
        skirtGridB = new int[skQuads];
        skirtNormal = new Vector3[skQuads];
        int q = 0;
        int vi = skirtVertBase;

        void AddQuad(Vector3 tA, Vector3 tB, Vector3 bA, Vector3 bB,
                     float uA, float uB, int gA, int gB, Vector3 nrm)
        {
            int b = vi;
            v[b + 0] = tA; v[b + 1] = tB; v[b + 2] = bA; v[b + 3] = bB;
            uv[b + 0] = new Vector2(uA, iceHeight * uvS);
            uv[b + 1] = new Vector2(uB, iceHeight * uvS);
            uv[b + 2] = new Vector2(uA, 0f);
            uv[b + 3] = new Vector2(uB, 0f);
            t[ti++] = b + 0; t[ti++] = b + 1; t[ti++] = b + 2;
            t[ti++] = b + 1; t[ti++] = b + 3; t[ti++] = b + 2;

            skirtBase[q] = b;
            skirtGridA[q] = gA;
            skirtGridB[q] = gB;
            skirtNormal[q] = nrm;
            q++;
            vi += 4;
        }

        int rw = w;

        for (int i = 0; i < res; i++)
        {
            float a0 = -half + i * cs;
            float a1 = a0 + cs;

            // -Z: x растёт
            AddQuad(new Vector3(a0, iceHeight, -half), new Vector3(a1, iceHeight, -half),
                    new Vector3(a0, 0f, -half), new Vector3(a1, 0f, -half),
                    (a0 + half) * uvS, (a1 + half) * uvS,
                    i, i + 1, Vector3.back);

            // +Z: x убывает
            AddQuad(new Vector3(a1, iceHeight, half), new Vector3(a0, iceHeight, half),
                    new Vector3(a1, 0f, half), new Vector3(a0, 0f, half),
                    (a1 + half) * uvS, (a0 + half) * uvS,
                    res * rw + (i + 1), res * rw + i, Vector3.forward);

            // -X: z убывает
            AddQuad(new Vector3(-half, iceHeight, a1), new Vector3(-half, iceHeight, a0),
                    new Vector3(-half, 0f, a1), new Vector3(-half, 0f, a0),
                    (a1 + half) * uvS, (a0 + half) * uvS,
                    (i + 1) * rw, i * rw, Vector3.left);

            // +X: z растёт
            AddQuad(new Vector3(half, iceHeight, a0), new Vector3(half, iceHeight, a1),
                    new Vector3(half, 0f, a0), new Vector3(half, 0f, a1),
                    (a0 + half) * uvS, (a1 + half) * uvS,
                    i * rw + res, (i + 1) * rw + res, Vector3.right);
        }

        vBuf = v;
        uvBuf = uv;
        nBuf = new Vector3[vc];

        // низ смотрит вниз и не меняется
        for (int i = 0; i < w * w; i++) nBuf[botBase + i] = Vector3.down;

        mesh.Clear();
        mesh.vertices = vBuf;
        mesh.uv = uvBuf;
        mesh.triangles = t;

        meltMap = new float[w, w];
        meltTmp = new float[w, w];
        meltDelta = new float[w, w];

        if (hGrid == null || hGrid.Length != w * w)
        {
            hGrid = new float[w * w];
            nGrid = new Vector3[w * w];
        }

        regionDirty = false;
        UpdateDeformed();
        BuildColliderMesh();
    }

    // ------------------------------------------- гладкие нормали + деформация

    void UpdateDeformed()
    {
        if (vBuf == null || mesh == null || meltMap == null) return;

        int res = resolution;
        int w = res + 1;
        float cs = planeSize / res;
        float uvS = 1f / Mathf.Max(0.01f, textureWorldScale);

        if (hGrid == null || hGrid.Length != w * w)
        {
            hGrid = new float[w * w];
            nGrid = new Vector3[w * w];
        }

        // область ячеек, которую пересчитываем
        int cx0 = 0, cx1 = res - 1, cz0 = 0, cz1 = res - 1;
        if (regionDirty)
        {
            cx0 = Mathf.Clamp(dirtyX0, 0, res - 1);
            cx1 = Mathf.Clamp(dirtyX1, 0, res - 1);
            cz0 = Mathf.Clamp(dirtyZ0, 0, res - 1);
            cz1 = Mathf.Clamp(dirtyZ1, 0, res - 1);
        }

        // высоты с запасом 1 угол в каждую сторону (для градиента)
        int hx0 = Mathf.Max(0, cx0 - 1), hx1 = Mathf.Min(res, cx1 + 2);
        int hz0 = Mathf.Max(0, cz0 - 1), hz1 = Mathf.Min(res, cz1 + 2);

        for (int z = hz0; z <= hz1; z++)
            for (int x = hx0; x <= hx1; x++)
                hGrid[z * w + x] = YAt(x, z);

        // одна нормаль на угол сетки → соседние ячейки в общем углу совпадают
        for (int z = hz0; z <= hz1; z++)
        {
            int zm = z > 0 ? z - 1 : 0;
            int zp = z < res ? z + 1 : res;
            float dz = (zp - zm) * cs;
            for (int x = hx0; x <= hx1; x++)
            {
                int xm = x > 0 ? x - 1 : 0;
                int xp = x < res ? x + 1 : res;
                float dx = (xp - xm) * cs;

                float dhdx = (hGrid[z * w + xp] - hGrid[z * w + xm]) / dx;
                float dhdz = (hGrid[zp * w + x] - hGrid[zm * w + x]) / dz;

                nGrid[z * w + x] = new Vector3(-dhdx, 1f, -dhdz).normalized;
            }
        }

        // углы сетки — общие вершины на всю плиту
        for (int z = hz0; z <= hz1; z++)
        {
            for (int x = hx0; x <= hx1; x++)
            {
                int g = z * w + x;
                vBuf[g].y = hGrid[g];
                nBuf[g] = nGrid[g];
            }
        }

        // центры ячеек — убирают перегиб по диагонали внутри квадрата
        for (int z = cz0; z <= cz1; z++)
        {
            for (int x = cx0; x <= cx1; x++)
            {
                int g00 = z * w + x;
                int g01 = (z + 1) * w + x;
                int g10 = z * w + (x + 1);
                int g11 = (z + 1) * w + (x + 1);

                int c = centerBase + z * res + x;

                vBuf[c].y = (hGrid[g00] + hGrid[g01] + hGrid[g10] + hGrid[g11]) * 0.25f;

                Vector3 n = nGrid[g00] + nGrid[g01] + nGrid[g10] + nGrid[g11];
                nBuf[c] = n.sqrMagnitude > 1e-6f ? n.normalized : Vector3.up;
            }
        }

        // юбка следует за деформированной кромкой
        if (skirtBase != null)
        {
            for (int q = 0; q < skirtBase.Length; q++)
            {
                int b = skirtBase[q];
                float ya = hGrid[skirtGridA[q]];
                float yb = hGrid[skirtGridB[q]];

                vBuf[b + 0].y = ya;
                vBuf[b + 1].y = yb;
                uvBuf[b + 0].y = ya * uvS;
                uvBuf[b + 1].y = yb * uvS;

                Vector3 nn = skirtNormal[q];
                nBuf[b + 0] = nn; nBuf[b + 1] = nn; nBuf[b + 2] = nn; nBuf[b + 3] = nn;
            }
        }

        mesh.vertices = vBuf;
        mesh.normals = nBuf;
        mesh.uv = uvBuf;
        mesh.RecalculateBounds();
    }

    /// <summary>
    /// Коллайдер — отдельный лёгкий меш, только верхняя поверхность.
    /// 2 треугольника на ячейку вместо 20, поэтому пересборка в разы дешевле.
    /// </summary>
    void BuildColliderMesh()
    {
        int res = resolution;
        int w = res + 1;

        colVerts = new Vector3[w * w];
        var tris = new int[res * res * 6];

        int ti = 0;
        for (int z = 0; z < res; z++)
        {
            for (int x = 0; x < res; x++)
            {
                int v00 = z * w + x;
                int v01 = (z + 1) * w + x;
                int v10 = z * w + (x + 1);
                int v11 = (z + 1) * w + (x + 1);

                tris[ti++] = v00; tris[ti++] = v01; tris[ti++] = v10;
                tris[ti++] = v10; tris[ti++] = v01; tris[ti++] = v11;
            }
        }

        float half = planeSize * 0.5f;
        float cs = planeSize / res;
        for (int z = 0; z < w; z++)
            for (int x = 0; x < w; x++)
                colVerts[z * w + x] = new Vector3(-half + x * cs, iceHeight, -half + z * cs);

        if (colMesh == null)
        {
            colMesh = new Mesh { name = "IceCollider" };
            colMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            colMesh.hideFlags = HideFlags.DontSave;
        }

        colMesh.Clear();
        colMesh.vertices = colVerts;
        colMesh.triangles = tris;

        if (meshCol != null)
        {
            meshCol.sharedMesh = null;
            meshCol.sharedMesh = colMesh;
        }
    }

    void UpdateMeshCollider()
    {
        if (meshCol == null || colMesh == null || hGrid == null) return;

        for (int i = 0; i < colVerts.Length; i++)
            colVerts[i].y = hGrid[i];

        colMesh.vertices = colVerts;
        meshCol.sharedMesh = null;
        meshCol.sharedMesh = colMesh;
    }

    // ---------------------------------------------------------------- таяние

    void ExpandDirty(int x0, int x1, int z0, int z1)
    {
        if (!regionDirty)
        {
            regionDirty = true;
            dirtyX0 = x0; dirtyX1 = x1;
            dirtyZ0 = z0; dirtyZ1 = z1;
            return;
        }
        if (x0 < dirtyX0) dirtyX0 = x0;
        if (x1 > dirtyX1) dirtyX1 = x1;
        if (z0 < dirtyZ0) dirtyZ0 = z0;
        if (z1 > dirtyZ1) dirtyZ1 = z1;
    }

    /// <summary>
    /// Размывает ТОЛЬКО новую порцию таяния. Старое поле не трогаем,
    /// поэтому яма углубляется, а не расползается вширь.
    /// </summary>
    void SmoothDelta(int ax, int bx, int az, int bz, int iterations)
    {
        if (iterations <= 0 || meltDelta == null) return;

        int w = resolution + 1;
        int x0 = Mathf.Max(1, ax + 1), x1 = Mathf.Min(w - 2, bx - 1);
        int z0 = Mathf.Max(1, az + 1), z1 = Mathf.Min(w - 2, bz - 1);
        if (x1 < x0 || z1 < z0) return;

        for (int it = 0; it < iterations; it++)
        {
            System.Array.Copy(meltDelta, meltTmp, meltDelta.Length);

            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float sum =
                        meltTmp[x, z] * 4f +
                        (meltTmp[x - 1, z] + meltTmp[x + 1, z] +
                         meltTmp[x, z - 1] + meltTmp[x, z + 1]) * 2f +
                        (meltTmp[x - 1, z - 1] + meltTmp[x + 1, z - 1] +
                         meltTmp[x - 1, z + 1] + meltTmp[x + 1, z + 1]);

                    meltDelta[x, z] = sum / 16f;
                }
            }
        }
    }

    /// <summary>Тает лёд в точке. Возвращает объём растопленной воды в литрах.</summary>
    public float MeltAtWorld(Vector3 worldPos, float radius, float amount)
    {
        if (meltMap == null || meltDelta == null) return 0f;

        Vector3 local = transform.InverseTransformPoint(worldPos);
        float half = planeSize * 0.5f;
        int w = resolution + 1;

        int cx = Mathf.Clamp(Mathf.RoundToInt(((local.x + half) / planeSize) * resolution), 0, w - 1);
        int cz = Mathf.Clamp(Mathf.RoundToInt(((local.z + half) / planeSize) * resolution), 0, w - 1);
        int r = Mathf.Max(1, Mathf.CeilToInt((radius / planeSize) * resolution));

        int margin = r + smoothIterations + 2;
        int ax = Mathf.Max(0, cx - margin), bx = Mathf.Min(w - 1, cx + margin);
        int az = Mathf.Max(0, cz - margin), bz = Mathf.Min(w - 1, cz + margin);

        // 1) чистим область под новую порцию
        for (int z = az; z <= bz; z++)
            for (int x = ax; x <= bx; x++)
                meltDelta[x, z] = 0f;

        // 2) кладём порцию с плавным куполом
        for (int dz = -r; dz <= r; dz++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                int x = cx + dx, z = cz + dz;
                if (x < 0 || x >= w || z < 0 || z >= w) continue;

                float dist = Mathf.Sqrt(dx * dx + dz * dz) / (float)r;
                if (dist > 1f) continue;

                float falloff = 1f - dist;
                falloff = falloff * falloff * (3f - 2f * falloff);   // smoothstep

                meltDelta[x, z] += amount * falloff * meltRateMultiplier;
            }
        }

        // 3) размываем только эту порцию
        SmoothDelta(ax, bx, az, bz, smoothIterations);

        // 4) добавляем к существующему льду
        float cellArea = (planeSize / resolution) * (planeSize / resolution);
        float maxVol = cellArea * iceHeight;

        bool changed = false;
        float liters = 0f;

        for (int z = az; z <= bz; z++)
        {
            for (int x = ax; x <= bx; x++)
            {
                float d = meltDelta[x, z];
                if (d <= 1e-6f) continue;

                float prev = meltMap[x, z];
                float next = Mathf.Clamp01(prev + d);
                if (next == prev) continue;

                meltMap[x, z] = next;
                liters += (next - prev) * maxVol * 1000f;
                changed = true;
            }
        }

        if (!changed) return 0f;

        ExpandDirty(cx - margin, cx + margin, cz - margin, cz + margin);
        vertsDirty = true;
        colliderDirty = true;
        meltedLiters += liters;
        return liters;
    }

    public float GetMeltedLiters()
    {
        return meltedLiters;
    }
}
