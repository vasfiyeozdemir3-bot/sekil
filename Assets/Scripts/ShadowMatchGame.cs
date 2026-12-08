using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

// Çocuklar için 3D gölge eşleştirme oyunu.
// Play'e basınca sahneyi kendisi kurar: şekilleri gölgelerine sürükle!
public class ShadowMatchGame : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void AutoStart()
    {
        if (FindAnyObjectByType<ShadowMatchGame>() == null)
            new GameObject("ShadowMatchGame").AddComponent<ShadowMatchGame>();
    }

    class Part { public List<Vector2> o; public Color col; public float h; public bool smooth; public Mesh mesh, shadow; }
    class ItemDef { public string name; public List<Part> parts = new List<Part>(); public Color main => parts[0].col; }

    List<ItemDef> shapeItems, objectItems, numberItems;
    bool inMenu = true;
    bool soundOn = true;

    class Piece { public ItemDef type; public GameObject go; public Vector3 home; public bool done; public bool busy; public float bob; }
    class Slot { public ItemDef type; public GameObject go; public Renderer[] rends; public bool filled; public float hover; }

    const float LiftY = 1.2f;
    const float PieceHeight = 0.5f;

    Camera cam;
    Material baseMat;
    AudioSource audioSrc;
    AudioClip pickClip, wrongClip, missClip;
    AudioClip[] dingClips;

    readonly List<Piece> pieces = new List<Piece>();
    readonly List<Slot> slots = new List<Slot>();
    readonly Dictionary<GameObject, Piece> pieceByGo = new Dictionary<GameObject, Piece>();

    Piece dragging;
    int level = 1;
    int matchedCount;
    bool levelDone;
    bool allDone; // 3 bölüm bitince
    const int MaxLevel = 3;
    float messageTimer;

    void Start()
    {
        SetupCamera();
        SetupLight();
        baseMat = GetDefaultMaterial();
        audioSrc = gameObject.AddComponent<AudioSource>();
        audioSrc.playOnAwake = false;
        CreateSounds();

        BuildItems();

        CreateBoard();
        // Oyun ana menüde (BAŞLA + ses düğmesi) bekler
    }

    // ---------------- Sahne kurulumu ----------------

    void SetupCamera()
    {
        cam = Camera.main;
        if (cam == null)
        {
            var c = new GameObject("Main Camera");
            c.tag = "MainCamera";
            cam = c.AddComponent<Camera>();
            c.AddComponent<AudioListener>();
        }
        cam.transform.position = new Vector3(0f, 10.5f, -8.5f);
        cam.transform.LookAt(new Vector3(0f, 0f, -0.4f));
        cam.fieldOfView = 50f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.62f, 0.85f, 1f);
    }

    void SetupLight()
    {
        Light sun = null;
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (l.type == LightType.Directional) { sun = l; break; }
        if (sun == null)
        {
            sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
        }
        sun.transform.rotation = Quaternion.Euler(60f, -25f, 0f);
        sun.intensity = 1.1f;
        sun.shadows = LightShadows.Soft;
        RenderSettings.ambientLight = new Color(0.55f, 0.55f, 0.6f);
    }

    Material GetDefaultMaterial()
    {
        // Web sürümünde CreatePrimitive eski (Standard) malzemeyi verir; URP'de mor görünür.
        // Bu yüzden önce URP Lit shader'ını kullan.
        var urp = Shader.Find("Universal Render Pipeline/Lit");
        if (urp != null) return new Material(urp);
        var std = Shader.Find("Standard");
        if (std != null && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null) return new Material(std);
        var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var m = tmp.GetComponent<Renderer>().sharedMaterial;
        Destroy(tmp);
        return m;
    }

    Material MakeMat(Color c, float smooth = 0.35f)
    {
        var m = new Material(baseMat) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        return m;
    }

    void CreateBoard()
    {
        var board = GameObject.CreatePrimitive(PrimitiveType.Cube);
        board.name = "Masa";
        board.transform.position = new Vector3(0f, -0.15f, -0.4f);
        board.transform.localScale = new Vector3(14f, 0.3f, 9.5f);
        board.GetComponent<Renderer>().material = MakeMat(new Color(0.55f, 0.85f, 0.5f), 0.1f);

        // Gölge bölgesi için açık renk halı
        var rug = GameObject.CreatePrimitive(PrimitiveType.Cube);
        rug.name = "GolgeAlani";
        rug.transform.position = new Vector3(0f, 0.005f, 1.8f);
        rug.transform.localScale = new Vector3(11.5f, 0.01f, 3f);
        rug.GetComponent<Renderer>().material = MakeMat(new Color(0.98f, 0.95f, 0.85f), 0.05f);
        Destroy(rug.GetComponent<Collider>());
    }

    // ---------------- Bölümler ----------------

    void StartLevel()
    {
        levelDone = false;
        matchedCount = 0;
        messageTimer = 2.5f;

        // 1. bölüm: şekiller, 2. bölüm: eşyalar, 3. bölüm: sayılar, sonra tekrar (daha çok parça ile)
        int count = Mathf.Min(3 + (level - 1) / 3, 4);
        int kind = (level - 1) % 3;
        var types = new List<ItemDef>(kind == 0 ? shapeItems : kind == 1 ? objectItems : numberItems);
        Shuffle(types);
        types = types.GetRange(0, count);

        var slotOrder = new List<ItemDef>(types);
        if (count > 1)
        {
            int guard = 0;
            do { Shuffle(slotOrder); guard++; } while (SameOrder(slotOrder, types) && guard < 20);
        }

        float spacing = 2.6f;
        for (int i = 0; i < count; i++)
        {
            float x = (i - (count - 1) / 2f) * spacing;
            CreateSlot(slotOrder[i], new Vector3(x, 0.01f, 1.8f));
            CreatePiece(types[i], new Vector3(x, 0f, -2.8f));
        }
    }

    void ClearLevel()
    {
        foreach (var p in pieces) Destroy(p.go);
        foreach (var s in slots) Destroy(s.go);
        pieces.Clear(); slots.Clear(); pieceByGo.Clear();
    }

    void CreatePiece(ItemDef t, Vector3 pos)
    {
        var go = new GameObject("Parca_" + t.name);
        go.transform.position = pos;
        var p = new Piece { type = t, go = go, home = pos, bob = Random.value * 6f };
        foreach (var part in t.parts)
        {
            var child = new GameObject(t.name + "_parca");
            child.transform.SetParent(go.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = part.mesh;
            child.AddComponent<MeshRenderer>().material = MakeMat(part.col);
            child.AddComponent<MeshCollider>().sharedMesh = part.mesh;
            pieceByGo[child] = p;
        }
        pieces.Add(p);
        StartCoroutine(PopIn(go.transform, Random.Range(0f, 0.3f)));
    }

    void CreateSlot(ItemDef t, Vector3 pos)
    {
        var go = new GameObject("Golge_" + t.name);
        go.transform.position = pos;
        go.transform.localScale = Vector3.one * 1.08f;
        var rends = new List<Renderer>();
        var dark = MakeMat(new Color(0.22f, 0.24f, 0.32f), 0f);
        foreach (var part in t.parts)
        {
            var child = new GameObject(t.name + "_golge");
            child.transform.SetParent(go.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = part.shadow;
            var r = child.AddComponent<MeshRenderer>();
            r.sharedMaterial = dark;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rends.Add(r);
        }
        slots.Add(new Slot { type = t, go = go, rends = rends.ToArray() });
    }

    // ---------------- Oyun döngüsü ----------------

    void Update()
    {
        if (messageTimer > 0f) messageTimer -= Time.deltaTime;

        // Boştaki şekiller hafifçe zıplasın
        foreach (var p in pieces)
        {
            if (p.done || p.busy || p == dragging) continue;
            var pos = p.home;
            pos.y += 0.06f + Mathf.Sin(Time.time * 2.5f + p.bob) * 0.06f;
            p.go.transform.position = pos;
        }

        foreach (var s in slots)
        {
            float target = (!s.filled && s.hover > 0f) ? 1.2f : 1.08f;
            s.go.transform.localScale = Vector3.Lerp(s.go.transform.localScale, Vector3.one * target, Time.deltaTime * 12f);
            s.hover = 0f;
        }

        if (levelDone || inMenu) return;
        HandleInput();
    }

    void HandleInput()
    {
        if (!ReadPointer(out Vector2 screen, out bool down, out bool held, out bool up)) return;

        if (down && dragging == null)
        {
            var ray = cam.ScreenPointToRay(screen);
            if (Physics.Raycast(ray, out RaycastHit hit, 100f) && pieceByGo.TryGetValue(hit.collider.gameObject, out Piece p) && !p.done && !p.busy)
            {
                dragging = p;
                p.go.transform.localScale = Vector3.one * 1.15f;
                audioSrc.PlayOneShot(pickClip, 0.6f);
            }
        }

        if (dragging != null && held)
        {
            var ray = cam.ScreenPointToRay(screen);
            var plane = new Plane(Vector3.up, new Vector3(0f, LiftY, 0f));
            if (plane.Raycast(ray, out float enter))
            {
                var target = ray.GetPoint(enter);
                target.x = Mathf.Clamp(target.x, -6.5f, 6.5f);
                target.z = Mathf.Clamp(target.z, -4.8f, 3.6f);
                var t = dragging.go.transform;
                t.position = Vector3.Lerp(t.position, target, Time.deltaTime * 20f);
            }
            var hover = SlotUnder(dragging);
            if (hover != null) hover.hover = 1f;
        }

        if (dragging != null && (up || !held))
        {
            var p = dragging;
            dragging = null;
            p.go.transform.localScale = Vector3.one;
            var slot = SlotUnder(p);
            if (slot != null && slot.type == p.type)
            {
                StartCoroutine(MatchRoutine(p, slot));
            }
            else
            {
                if (slot != null)
                {
                    audioSrc.PlayOneShot(wrongClip, 0.8f); // dı-dı-dıt!
                    StartCoroutine(Shake(slot.go.transform));
                }
                else audioSrc.PlayOneShot(missClip, 0.4f);
                StartCoroutine(ReturnHome(p));
            }
        }
    }

    // Şeklin yere düşen izdüşümüne en yakın boş gölge
    Slot SlotUnder(Piece p)
    {
        Vector3 from = cam.transform.position;
        Vector3 dir = p.go.transform.position - from;
        if (Mathf.Abs(dir.y) < 0.001f) return null;
        float k = -from.y / dir.y;
        Vector3 ground = from + dir * k;

        Slot best = null; float bestD = 1.3f;
        foreach (var s in slots)
        {
            if (s.filled) continue;
            var d = Vector2.Distance(new Vector2(ground.x, ground.z), new Vector2(s.go.transform.position.x, s.go.transform.position.z));
            if (d < bestD) { bestD = d; best = s; }
        }
        return best;
    }

    bool ReadPointer(out Vector2 pos, out bool down, out bool held, out bool up)
    {
#if ENABLE_INPUT_SYSTEM
        var ptr = Pointer.current;
        if (ptr == null) { pos = default; down = held = up = false; return false; }
        pos = ptr.position.ReadValue();
        down = ptr.press.wasPressedThisFrame;
        held = ptr.press.isPressed;
        up = ptr.press.wasReleasedThisFrame;
        return true;
#else
        pos = Input.mousePosition;
        down = Input.GetMouseButtonDown(0);
        held = Input.GetMouseButton(0);
        up = Input.GetMouseButtonUp(0);
        return true;
#endif
    }

    // ---------------- Animasyonlar ----------------

    IEnumerator MatchRoutine(Piece p, Slot s)
    {
        p.busy = true; p.done = true; s.filled = true;
        var t = p.go.transform;
        Vector3 start = t.position;
        Vector3 end = new Vector3(s.go.transform.position.x, 0.02f, s.go.transform.position.z);
        for (float a = 0; a < 1f; a += Time.deltaTime / 0.25f)
        {
            t.position = Vector3.Lerp(start, end, a * a);
            yield return null;
        }
        t.position = end;
        foreach (var r in s.rends) r.material.color = p.type.main * 0.6f;
        audioSrc.PlayOneShot(dingClips[Mathf.Min(matchedCount, dingClips.Length - 1)], 0.8f);
        matchedCount++;
        Confetti(end + Vector3.up * 0.5f, 18);

        // Sevinç zıplaması
        for (float a = 0; a < 1f; a += Time.deltaTime / 0.45f)
        {
            float sq = Mathf.Sin(a * Mathf.PI * 2f) * (1f - a) * 0.3f;
            t.localScale = new Vector3(1f + sq, 1f - sq, 1f + sq);
            t.position = end + Vector3.up * Mathf.Sin(a * Mathf.PI) * 0.6f;
            yield return null;
        }
        t.localScale = Vector3.one;
        t.position = end;
        p.busy = false;

        if (matchedCount >= pieces.Count) StartCoroutine(LevelComplete());
    }

    IEnumerator ReturnHome(Piece p)
    {
        p.busy = true;
        var t = p.go.transform;
        Vector3 start = t.position;
        for (float a = 0; a < 1f; a += Time.deltaTime / 0.35f)
        {
            var pos = Vector3.Lerp(start, p.home, Mathf.SmoothStep(0, 1, a));
            pos.y += Mathf.Sin(a * Mathf.PI) * 0.8f;
            t.position = pos;
            yield return null;
        }
        t.position = p.home;
        p.busy = false;
    }

    IEnumerator Shake(Transform t)
    {
        Vector3 basePos = t.position;
        for (float a = 0; a < 1f; a += Time.deltaTime / 0.4f)
        {
            t.position = basePos + Vector3.right * Mathf.Sin(a * 50f) * 0.15f * (1f - a);
            yield return null;
        }
        t.position = basePos;
    }

    IEnumerator PopIn(Transform t, float delay)
    {
        t.localScale = Vector3.zero;
        yield return new WaitForSeconds(delay);
        for (float a = 0; a < 1f; a += Time.deltaTime / 0.35f)
        {
            float s = 1f + Mathf.Sin(a * Mathf.PI) * 0.25f;
            t.localScale = Vector3.one * Mathf.Min(a * 1.5f, 1f) * s;
            yield return null;
        }
        if (t != null) t.localScale = Vector3.one;
    }

    IEnumerator LevelComplete()
    {
        levelDone = true;
        yield return new WaitForSeconds(0.3f);
        for (int i = 0; i < dingClips.Length; i++)
        {
            audioSrc.PlayOneShot(dingClips[i], 0.7f);
            Confetti(new Vector3(Random.Range(-4f, 4f), 1f, Random.Range(-2f, 2f)), 15);
            yield return new WaitForSeconds(0.15f);
        }
        yield return new WaitForSeconds(2.2f);
        ClearLevel();
        if (level >= MaxLevel)
        {
            // Sadece 3 bölüm var: tebrik et, sonra ana menüye dön
            allDone = true;
            levelDone = false;
            for (int i = 0; i < 3; i++)
            {
                foreach (var c in dingClips) { audioSrc.PlayOneShot(c, 0.6f); Confetti(new Vector3(Random.Range(-5f, 5f), 1f, Random.Range(-3f, 2f)), 12); yield return new WaitForSeconds(0.12f); }
                yield return new WaitForSeconds(0.4f);
            }
            yield return new WaitForSeconds(2.5f);
            allDone = false;
            level = 1;
            inMenu = true;
            yield break;
        }
        level++;
        StartLevel();
    }

    void Confetti(Vector3 pos, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var c = GameObject.CreatePrimitive(PrimitiveType.Cube);
            c.layer = 2; // Ignore Raycast: sürüklemeyi engellemesin
            c.transform.position = pos;
            c.transform.localScale = Vector3.one * 0.12f;
            c.transform.rotation = Random.rotation;
            c.GetComponent<Renderer>().material = MakeMat(Color.HSVToRGB(Random.value, 0.7f, 1f));
            var rb = c.AddComponent<Rigidbody>();
            rb.linearVelocity = new Vector3(Random.Range(-2.5f, 2.5f), Random.Range(4f, 7f), Random.Range(-2.5f, 2.5f));
            rb.angularVelocity = Random.insideUnitSphere * 10f;
            Destroy(c, 2.5f);
        }
    }

    // ---------------- Arayüz ----------------

    void OnGUI()
    {
        float h = Screen.height;
        var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };

        if (inMenu)
        {
            // Ana menü: sadece BAŞLA ve ses düğmesi
            var big = new GUIStyle(GUI.skin.button) { fontSize = Mathf.RoundToInt(h / 10f), fontStyle = FontStyle.Bold };
            big.normal.textColor = big.hover.textColor = big.active.textColor = Color.white;
            float bw = h * 0.6f, bh = h * 0.2f;
            var old = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.2f, 0.85f, 0.3f);
            if (GUI.Button(new Rect((Screen.width - bw) / 2f, h * 0.38f, bw, bh), "BAŞLA", big))
            {
                inMenu = false;
                level = 1;
                StartLevel();
            }
            var snd = new GUIStyle(big) { fontSize = Mathf.RoundToInt(h / 22f) };
            float sw = h * 0.36f, sh = h * 0.1f;
            GUI.backgroundColor = soundOn ? new Color(1f, 0.75f, 0.2f) : new Color(0.6f, 0.6f, 0.6f);
            if (GUI.Button(new Rect((Screen.width - sw) / 2f, h * 0.64f, sw, sh), soundOn ? "SES: AÇIK" : "SES: KAPALI", snd))
            {
                soundOn = !soundOn;
                AudioListener.volume = soundOn ? 1f : 0f;
            }
            GUI.backgroundColor = old;
            return;
        }

        if (allDone)
        {
            style.fontSize = Mathf.RoundToInt(h / 9f);
            DrawOutlined(new Rect(0, h * 0.28f, Screen.width, h * 0.2f), "TEBRİKLER!", style, new Color(1f, 0.85f, 0.2f));
            style.fontSize = Mathf.RoundToInt(h / 20f);
            DrawOutlined(new Rect(0, h * 0.48f, Screen.width, h * 0.1f), "3 bölümün hepsini bitirdin!", style, Color.white);
            return;
        }

        style.fontSize = Mathf.RoundToInt(h / 22f);
        DrawOutlined(new Rect(0, h * 0.02f, Screen.width, h * 0.08f), "Bölüm " + level + " / " + MaxLevel, style, Color.white);

        if (messageTimer > 0f && !levelDone)
        {
            style.fontSize = Mathf.RoundToInt(h / 28f);
            DrawOutlined(new Rect(0, h * 0.10f, Screen.width, h * 0.07f), "Şekilleri gölgelerine sürükle!", style, new Color(1f, 1f, 0.7f));
        }

        if (levelDone)
        {
            style.fontSize = Mathf.RoundToInt(h / 7f);
            float pulse = 1f + Mathf.Sin(Time.time * 6f) * 0.05f;
            var m = GUI.matrix;
            GUIUtility.ScaleAroundPivot(Vector2.one * pulse, new Vector2(Screen.width / 2f, h * 0.4f));
            DrawOutlined(new Rect(0, h * 0.3f, Screen.width, h * 0.2f), "AFERİN!", style, new Color(1f, 0.85f, 0.2f));
            GUI.matrix = m;
        }
    }

    void DrawOutlined(Rect r, string text, GUIStyle style, Color color)
    {
        style.normal.textColor = new Color(0.1f, 0.15f, 0.35f);
        float o = Mathf.Max(2f, style.fontSize / 18f);
        GUI.Label(new Rect(r.x - o, r.y, r.width, r.height), text, style);
        GUI.Label(new Rect(r.x + o, r.y, r.width, r.height), text, style);
        GUI.Label(new Rect(r.x, r.y - o, r.width, r.height), text, style);
        GUI.Label(new Rect(r.x, r.y + o, r.width, r.height), text, style);
        style.normal.textColor = color;
        GUI.Label(r, text, style);
    }

    // ---------------- Sesler (kodla üretilir) ----------------

    void CreateSounds()
    {
        const int sr = 44100;
        pickClip = MakeClip("pick", 0.08f, sr, (t, d) => Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(500, 900, t / d) * t) * (1 - t / d));
        missClip = MakeClip("miss", 0.2f, sr, (t, d) => Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(400, 250, t / d) * t) * (1 - t / d));

        // "dı-dı-dıt": üç kısa, kalın, vızıltılı bip
        wrongClip = MakeClip("wrong", 0.5f, sr, (t, d) =>
        {
            float beat = 0.15f;
            int idx = Mathf.FloorToInt(t / beat);
            float lt = t - idx * beat;
            float len = idx < 2 ? 0.09f : 0.14f;
            if (idx > 2 || lt > len) return 0f;
            float f = idx < 2 ? 220f : 165f;
            float sq = Mathf.Sign(Mathf.Sin(2 * Mathf.PI * f * t)); // kare dalga
            float env = Mathf.Min(1f, lt * 200f) * Mathf.Min(1f, (len - lt) * 80f);
            return sq * 0.35f * env;
        });

        float[] notes = { 523.25f, 659.25f, 783.99f, 1046.5f }; // Do Mi Sol Do
        dingClips = new AudioClip[notes.Length];
        for (int i = 0; i < notes.Length; i++)
        {
            float f = notes[i];
            dingClips[i] = MakeClip("ding" + i, 0.6f, sr, (t, d) =>
                (Mathf.Sin(2 * Mathf.PI * f * t) + 0.4f * Mathf.Sin(2 * Mathf.PI * f * 2 * t)) * Mathf.Exp(-t * 6f) * 0.6f);
        }
    }

    AudioClip MakeClip(string name, float dur, int sr, System.Func<float, float, float> fn)
    {
        int n = Mathf.CeilToInt(dur * sr);
        var data = new float[n];
        for (int i = 0; i < n; i++) data[i] = Mathf.Clamp(fn(i / (float)sr, dur), -1f, 1f);
        var clip = AudioClip.Create(name, n, 1, sr, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ---------------- Şekil üretimi ----------------

    void BuildItems()
    {
        Color red = new Color(1f, 0.35f, 0.35f), yellow = new Color(1f, 0.82f, 0.25f), blue = new Color(0.3f, 0.6f, 1f),
              purple = new Color(0.7f, 0.4f, 1f), brown = new Color(0.55f, 0.33f, 0.18f), green = new Color(0.3f, 0.8f, 0.3f),
              sky = new Color(0.7f, 0.9f, 1f), dark = new Color(0.15f, 0.15f, 0.18f), pink = new Color(1f, 0.6f, 0.8f),
              tan = new Color(0.9f, 0.7f, 0.4f), orange = new Color(1f, 0.55f, 0.15f);

        shapeItems = new List<ItemDef>
        {
            Item("Ucgen",    P(Ngon(0.9f, 3, 90f), red)),
            Item("Yuvarlak", P(Circle(0.72f, 0, 0), yellow, smooth: true)),
            Item("Kare",     P(Box(1.24f, 1.24f, 0, 0), blue)),
            Item("Yildiz",   P(Star(0.92f, 0.4f), purple)),
        };

        objectItems = new List<ItemDef>
        {
            Item("Ev",
                P(Box(1.2f, 0.9f, 0, -0.35f), yellow),
                P(Poly(-0.85f, 0.1f, 0.85f, 0.1f, 0f, 0.85f), red),
                P(Box(0.3f, 0.5f, -0.25f, -0.55f), brown, 0.56f),
                P(Box(0.26f, 0.26f, 0.3f, -0.3f), sky, 0.56f)),
            Item("Elma",
                P(Circle(0.65f, 0, -0.1f), red, smooth: true),
                P(Box(0.1f, 0.35f, 0, 0.65f), brown),
                P(Ellipse(0.24f, 0.11f, 0.25f, 0.68f, 25f), green)),
            Item("Araba",
                P(Box(1.8f, 0.5f, 0, -0.1f), red),
                P(Poly(-0.55f, 0.1f, 0.45f, 0.1f, 0.3f, 0.55f, -0.4f, 0.55f), red),
                P(Poly(-0.42f, 0.18f, 0.35f, 0.18f, 0.24f, 0.47f, -0.32f, 0.47f), sky, 0.56f),
                P(Circle(0.26f, -0.55f, -0.38f), dark, 0.6f, true),
                P(Circle(0.26f, 0.55f, -0.38f), dark, 0.6f, true)),
            Item("Agac",
                P(Box(0.3f, 0.8f, 0, -0.55f), brown),
                P(Circle(0.42f, -0.3f, 0.15f), green, smooth: true),
                P(Circle(0.42f, 0.3f, 0.15f), green, smooth: true),
                P(Circle(0.45f, 0f, 0.5f), green, smooth: true)),
            Item("Dondurma",
                P(Poly(-0.38f, 0.05f, 0.38f, 0.05f, 0f, -0.95f), tan),
                P(Circle(0.45f, 0, 0.32f), pink, smooth: true),
                P(Circle(0.13f, 0, 0.82f), red, smooth: true)),
            Item("Balik",
                P(Ellipse(0.65f, 0.42f, 0.2f, 0f, 0f), orange, smooth: true),
                P(Poly(-0.35f, 0f, -0.9f, 0.42f, -0.9f, -0.42f), orange),
                P(Circle(0.08f, 0.55f, 0.1f), dark, 0.56f, true)),
        };

        // Sayılar: kalın çubuklardan yapılmış rakamlar
        Color[] numCols = { red, orange, yellow, green, blue, purple, pink, new Color(0.2f, 0.8f, 0.8f), new Color(0.95f, 0.45f, 0.6f) };
        string[] segs = { "bc", "abged", "abgcd", "fgbc", "afgcd", "afgedc", "abc", "abcdefg", "abfgcd" };
        numberItems = new List<ItemDef>();
        for (int d = 0; d < 5; d++) // sadece 1-5
        {
            var it = new ItemDef { name = "Sayi" + (d + 1) };
            foreach (char sg in segs[d]) it.parts.Add(P(Segment(sg), numCols[d]));
            numberItems.Add(it);
        }

        foreach (var list in new[] { shapeItems, objectItems, numberItems })
            foreach (var it in list)
                foreach (var part in it.parts)
                {
                    part.mesh = Extrude(part.o, part.h, part.smooth);
                    part.shadow = Extrude(part.o, 0.03f, part.smooth);
                }
    }

    static List<Vector2> Segment(char sg)
    {
        const float W = 0.95f, t = 0.3f, x = 0.475f, top = 0.8f;
        switch (sg)
        {
            case 'a': return Box(W, t, 0, top - t / 2);
            case 'd': return Box(W, t, 0, -top + t / 2);
            case 'g': return Box(W, t, 0, 0);
            case 'f': return Box(t, top + t / 2, -x + t / 2, top / 2);
            case 'b': return Box(t, top + t / 2, x - t / 2, top / 2);
            case 'e': return Box(t, top + t / 2, -x + t / 2, -top / 2);
            default:  return Box(t, top + t / 2, x - t / 2, -top / 2); // c
        }
    }

    static ItemDef Item(string name, params Part[] parts) { var d = new ItemDef { name = name }; d.parts.AddRange(parts); return d; }
    static Part P(List<Vector2> o, Color c, float h = PieceHeight, bool smooth = false) => new Part { o = CCW(o), col = c, h = h, smooth = smooth };

    static List<Vector2> Ngon(float r, int n, float start) { var l = new List<Vector2>(); for (int i = 0; i < n; i++) l.Add(Polar(r, start + i * 360f / n)); return l; }
    static List<Vector2> Circle(float r, float x, float y) { var l = Ngon(r, 36, 0); for (int i = 0; i < l.Count; i++) l[i] += new Vector2(x, y); return l; }
    static List<Vector2> Star(float ro, float ri) { var l = new List<Vector2>(); for (int i = 0; i < 10; i++) l.Add(Polar(i % 2 == 0 ? ro : ri, 90f + i * 36f)); return l; }
    static List<Vector2> Box(float w, float h, float x, float y) => Poly(x - w / 2, y - h / 2, x + w / 2, y - h / 2, x + w / 2, y + h / 2, x - w / 2, y + h / 2);
    static List<Vector2> Ellipse(float rx, float ry, float x, float y, float rot)
    {
        var l = new List<Vector2>(); var q = Quaternion.Euler(0, 0, rot);
        for (int i = 0; i < 32; i++) { float a = i * Mathf.PI * 2 / 32; Vector2 v = q * new Vector3(Mathf.Cos(a) * rx, Mathf.Sin(a) * ry); l.Add(v + new Vector2(x, y)); }
        return l;
    }
    static List<Vector2> Poly(params float[] xy) { var l = new List<Vector2>(); for (int i = 0; i < xy.Length; i += 2) l.Add(new Vector2(xy[i], xy[i + 1])); return l; }

    static List<Vector2> CCW(List<Vector2> pts)
    {
        float area = 0;
        for (int i = 0; i < pts.Count; i++) { var a = pts[i]; var b = pts[(i + 1) % pts.Count]; area += a.x * b.y - b.x * a.y; }
        if (area < 0) pts.Reverse();
        return pts;
    }

    static Vector2 Polar(float r, float deg) => new Vector2(Mathf.Cos(deg * Mathf.Deg2Rad), Mathf.Sin(deg * Mathf.Deg2Rad)) * r;

    // 2D dış hattı (x,z) kalınlık vererek 3D'ye çevirir
    static Mesh Extrude(List<Vector2> o, float h, bool smooth)
    {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var tri = new List<int>();
        int c = o.Count;

        void Tri(int a, int b, int d, Vector3 want)
        {
            var cr = Vector3.Cross(v[b] - v[a], v[d] - v[a]);
            if (Vector3.Dot(cr, want) >= 0) { tri.Add(a); tri.Add(b); tri.Add(d); }
            else { tri.Add(a); tri.Add(d); tri.Add(b); }
        }

        // Üst ve alt yüz (merkezden yelpaze)
        foreach (var (y, nrm) in new[] { (h, Vector3.up), (0f, Vector3.down) })
        {
            int center = v.Count;
            Vector2 avg = Vector2.zero; foreach (var q in o) avg += q; avg /= c;
            v.Add(new Vector3(avg.x, y, avg.y)); n.Add(nrm);
            for (int i = 0; i < c; i++) { v.Add(new Vector3(o[i].x, y, o[i].y)); n.Add(nrm); }
            for (int i = 0; i < c; i++) Tri(center, center + 1 + i, center + 1 + (i + 1) % c, nrm);
        }

        // Yan yüzler
        Vector3 EdgeN(int i) { var a = o[i]; var b = o[(i + 1) % c]; var d = b - a; return new Vector3(d.y, 0, -d.x).normalized; }
        for (int i = 0; i < c; i++)
        {
            var a = o[i]; var b = o[(i + 1) % c];
            Vector3 en = EdgeN(i);
            Vector3 na = smooth ? (EdgeN((i - 1 + c) % c) + en).normalized : en;
            Vector3 nb = smooth ? (en + EdgeN((i + 1) % c)).normalized : en;
            int s = v.Count;
            v.Add(new Vector3(a.x, 0, a.y)); n.Add(na);
            v.Add(new Vector3(b.x, 0, b.y)); n.Add(nb);
            v.Add(new Vector3(a.x, h, a.y)); n.Add(na);
            v.Add(new Vector3(b.x, h, b.y)); n.Add(nb);
            Tri(s, s + 1, s + 2, en);
            Tri(s + 1, s + 3, s + 2, en);
        }

        var m = new Mesh();
        m.SetVertices(v); m.SetNormals(n); m.SetTriangles(tri, 0);
        m.RecalculateBounds();
        return m;
    }

    static void Shuffle<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--) { int j = Random.Range(0, i + 1); (list[i], list[j]) = (list[j], list[i]); }
    }

    static bool SameOrder<T>(List<T> a, List<T> b)
    {
        for (int i = 0; i < a.Count; i++) if (!EqualityComparer<T>.Default.Equals(a[i], b[i])) return false;
        return true;
    }
}
