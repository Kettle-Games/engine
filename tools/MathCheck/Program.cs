using System;
using UnityEngine;
using Random = UnityEngine.Random;

static class P
{
    static int fails, checks;
    static void Ok(bool c, string what)
    {
        checks++;
        if (!c) { fails++; Console.WriteLine("FAIL: " + what); }
    }
    static bool Near(float a, float b, float e = 1e-4f) => MathF.Abs(a - b) <= e;
    static bool Near(Vector3 a, Vector3 b, float e = 1e-4f) => Near(a.x, b.x, e) && Near(a.y, b.y, e) && Near(a.z, b.z, e);

    static int Main()
    {
        // Euler: Z, X, Y order
        Vector3 f = Quaternion.Euler(30, 45, 60) * Vector3.forward;
        Console.WriteLine("Euler(30,45,60)*forward = " + f.ToString("F4"));
        // independent reference: apply rotZ(60), rotX(30), rotY(45) sequentially via AngleAxis
        Vector3 r = Quaternion.AngleAxis(60, Vector3.forward) * Vector3.forward;
        r = Quaternion.AngleAxis(30, Vector3.right) * r;
        r = Quaternion.AngleAxis(45, Vector3.up) * r;
        Ok(Near(f, r), "Euler order vs sequential axis rotations");
        // forward rotated about Y by 90 -> right (left-handed)
        Ok(Near(Quaternion.Euler(0, 90, 0) * Vector3.forward, Vector3.right), "Euler(0,90,0)*forward = right");
        // known: rotating forward by X 90 -> down? Unity: Euler(90,0,0)*forward = (0,-1,0)
        Ok(Near(Quaternion.Euler(90, 0, 0) * Vector3.forward, Vector3.down), "Euler(90,0,0)*forward = down");
        Ok(Near(Quaternion.Euler(0, 0, 90) * Vector3.right, Vector3.up), "Euler(0,0,90)*right = up");

        // eulerAngles round trip
        var rng = new System.Random(1);
        for (int i = 0; i < 200; i++)
        {
            Vector3 e = new Vector3((float)rng.NextDouble() * 170 - 85, (float)rng.NextDouble() * 360, (float)rng.NextDouble() * 360);
            Quaternion q = Quaternion.Euler(e);
            Vector3 e2 = q.eulerAngles;
            Ok(MathF.Abs(Quaternion.Dot(Quaternion.Euler(e2), q)) > 0.99999f, "eulerAngles roundtrip " + e);
            Ok(e2.x >= 0 && e2.x <= 360.01f && e2.y >= 0 && e2.y <= 360.01f && e2.z >= 0 && e2.z <= 360.01f, "eulerAngles range " + e2);
            Ok(Near(e2.x, e.x < 0 ? e.x + 360 : e.x, 0.01f) && Near(e2.y, e.y, 0.01f) && Near(e2.z, e.z, 0.01f), "eulerAngles equals input " + e + " vs " + e2);
        }
        Console.WriteLine("Euler(0,0,-10).eulerAngles = " + Quaternion.Euler(0, 0, -10).eulerAngles);
        Console.WriteLine("Euler(90,0,0).eulerAngles = " + Quaternion.Euler(90, 20, 0).eulerAngles);

        // LookRotation round trips
        for (int i = 0; i < 200; i++)
        {
            Vector3 fw = new Vector3((float)rng.NextDouble() - .5f, (float)rng.NextDouble() - .5f, (float)rng.NextDouble() - .5f).normalized;
            Quaternion q = Quaternion.LookRotation(fw, Vector3.up);
            Ok(Near(q * Vector3.forward, fw), "LookRotation forward");
            Ok(Near(Vector3.Dot(q * Vector3.right, Vector3.up), 0f, 1e-4f), "LookRotation right horizontal");
            Ok(Vector3.Dot(q * Vector3.up, Vector3.up) >= -1e-4f, "LookRotation up-ish");
            Quaternion a = Quaternion.FromToRotation(Vector3.forward, fw);
            Ok(Near(a * Vector3.forward, fw), "FromToRotation");
        }
        Ok(Near(Quaternion.FromToRotation(Vector3.forward, Vector3.back) * Vector3.forward, Vector3.back), "FromTo opposite");
        Ok(Quaternion.LookRotation(Vector3.forward) == Quaternion.identity, "LookRotation(forward) identity");
        Ok(Near(Quaternion.LookRotation(Vector3.right) * Vector3.forward, Vector3.right), "LookRotation(right)");
        Ok(Near(Quaternion.LookRotation(Vector3.up) * Vector3.forward, Vector3.up), "LookRotation(up) degenerate up");

        // Angle / Slerp / RotateTowards
        Quaternion qa = Quaternion.identity, qb = Quaternion.Euler(0, 90, 0);
        Ok(Near(Quaternion.Angle(qa, qb), 90f, 1e-2f), "Quaternion.Angle");
        Ok(Near(Quaternion.Angle(qa, Quaternion.Slerp(qa, qb, 0.5f)), 45f, 1e-2f), "Slerp half");
        Ok(Near(Quaternion.Angle(qa, Quaternion.RotateTowards(qa, qb, 10f)), 10f, 1e-2f), "RotateTowards");
        Ok(Quaternion.RotateTowards(qa, qb, 100f) == qb, "RotateTowards past");
        Ok(Quaternion.Inverse(qb) * qb == Quaternion.identity, "Inverse");
        Ok(Near(Quaternion.AngleAxis(90, Vector3.up) * Vector3.forward, Vector3.right), "AngleAxis");

        // Matrix
        Matrix4x4 trs = Matrix4x4.TRS(new Vector3(1, 2, 3), Quaternion.Euler(10, 20, 30), new Vector3(2, 3, 4));
        Matrix4x4 prod = trs.inverse * trs;
        bool ident = true;
        for (int i = 0; i < 16; i++) ident &= Near(prod[i], (i % 5 == 0) ? 1f : 0f, 1e-4f);
        Ok(ident, "TRS.inverse * TRS = identity\n" + prod);
        Ok(Near(trs.MultiplyPoint3x4(Vector3.zero), new Vector3(1, 2, 3)), "TRS translation");
        Ok(Near(trs.GetPosition(), new Vector3(1, 2, 3)), "GetPosition");
        Ok(Near(trs.lossyScale, new Vector3(2, 3, 4)), "lossyScale " + trs.lossyScale);
        Ok(trs.rotation == Quaternion.Euler(10, 20, 30), "rotation " + trs.rotation);
        Ok(trs.ValidTRS(), "ValidTRS");
        Ok(Near(trs.MultiplyPoint3x4(new Vector3(1, 0, 0)), new Vector3(1, 2, 3) + Quaternion.Euler(10, 20, 30) * new Vector3(2, 0, 0)), "TRS point");
        Ok(Near(trs.determinant, 24f, 1e-3f), "determinant");
        Ok(trs.transpose.transpose == trs, "transpose");
        Ok(Near(trs[1, 3], 2f) && Near(trs[7], 0f) == Near(trs.m31, 0f) && Near(trs[12], 1f), "indexers");
        Matrix4x4 p = Matrix4x4.Perspective(60, 16f / 9f, 0.1f, 100f);
        Console.WriteLine("Perspective(60,16/9,.1,100):\n" + p);
        Ok(Near(p.m11, 1f / MathF.Tan(30 * Mathf.Deg2Rad)) && Near(p.m00, p.m11 / (16f / 9f)) && Near(p.m22, -100.1f / 99.9f) && Near(p.m23, -20f / 99.9f, 1e-4f) && p.m32 == -1f && p.m33 == 0f, "Perspective entries");
        Vector3 ndc = p.MultiplyPoint(new Vector3(0, 0, -0.1f));
        Ok(Near(ndc.z, -1f), "Perspective near plane -> -1");
        ndc = p.MultiplyPoint(new Vector3(0, 0, -100f));
        Ok(Near(ndc.z, 1f, 1e-3f), "Perspective far plane -> 1");
        Matrix4x4 o = Matrix4x4.Ortho(-2, 2, -1, 1, 0.1f, 10f);
        Ok(Near(o.MultiplyPoint(new Vector3(2, 1, -0.1f)).x, 1f), "Ortho");
        Ok((Matrix4x4.identity * trs) == trs, "identity multiply");
        Matrix4x4 la = Matrix4x4.LookAt(new Vector3(0, 0, -5), Vector3.zero, Vector3.up);
        Ok(Near(la.MultiplyPoint3x4(Vector3.zero), new Vector3(0, 0, -5)), "LookAt view");
        Ok(Matrix4x4.zero.inverse == Matrix4x4.zero, "singular inverse -> zero");

        // Vector3
        Ok(Vector3.Cross(Vector3.right, Vector3.up) == Vector3.forward, "Cross");
        Ok(Near(Vector3.Angle(Vector3.right, Vector3.up), 90f), "Angle");
        Ok(Near(Vector3.SignedAngle(Vector3.forward, Vector3.right, Vector3.up), 90f), "SignedAngle");
        Ok(Near(Vector3.SignedAngle(Vector3.forward, Vector3.left, Vector3.up), -90f), "SignedAngle neg");
        Ok(new Vector3(0, 0, 1e-6f).normalized == Vector3.zero, "normalized tiny -> zero");
        Ok(new Vector3(1, 0, 0) == new Vector3(1, 0, 0.000001f), "== epsilon");
        Ok(new Vector3(1, 0, 0) != new Vector3(1, 0, 0.0001f), "!= epsilon");
        Ok(Near(Vector3.ProjectOnPlane(new Vector3(1, 2, 3), Vector3.up), new Vector3(1, 0, 3)), "ProjectOnPlane");
        Ok(Near(Vector3.Project(new Vector3(1, 2, 3), Vector3.up), new Vector3(0, 2, 0)), "Project");
        Ok(Near(Vector3.Reflect(new Vector3(1, -1, 0), Vector3.up), new Vector3(1, 1, 0)), "Reflect");
        Ok(Near(Vector3.ClampMagnitude(new Vector3(3, 4, 0), 1f).magnitude, 1f), "ClampMagnitude");
        Ok(Near(Vector3.Slerp(Vector3.right, Vector3.forward, 0.5f), new Vector3(0.70710678f, 0, 0.70710678f)), "Slerp");
        Ok(Near(Vector3.Slerp(Vector3.right, Vector3.left, 0.5f).magnitude, 1f), "Slerp opposite");
        Ok(Near(Vector3.RotateTowards(Vector3.right, Vector3.forward, Mathf.PI / 4f, 0f), new Vector3(0.70710678f, 0, 0.70710678f)), "RotateTowards");
        Ok(Near(Vector3.MoveTowards(Vector3.zero, new Vector3(10, 0, 0), 3f), new Vector3(3, 0, 0)), "MoveTowards");
        Vector3 vel = Vector3.zero, pos = Vector3.zero;
        for (int i = 0; i < 300; i++) pos = Vector3.SmoothDamp(pos, new Vector3(5, 0, 0), ref vel, 0.3f, Mathf.Infinity, 0.02f);
        Ok(Near(pos, new Vector3(5, 0, 0), 1e-2f), "SmoothDamp converges");
        Console.WriteLine("ToString: " + new Vector3(1, 2, 3) + " " + new Vector2(1.234f, 5) + " " + new Vector4(1, 2, 3, 4) + " " + Color.red + " " + Quaternion.identity + " " + new Rect(1, 2, 3, 4) + " " + new Bounds(Vector3.zero, Vector3.one));
        Ok(new Vector3(1, 2, 3).ToString() == "(1.00, 2.00, 3.00)", "Vector3.ToString");
        Ok(new Vector3(1, 2, 3).ToString("F1") == "(1.0, 2.0, 3.0)", "Vector3.ToString(F1)");
        Vector3 vv = new Vector2(1, 2); Vector2 v2 = new Vector3(1, 2, 3); Vector4 v4 = vv; Vector3 v3 = v4;
        Color cc = (Vector4)Color.red; Vector4 cv = Color.blue; Color32 c32 = Color.white; Color back = c32;
        Vector2 vi = new Vector2Int(1, 2); Vector3 vi3 = new Vector3Int(1, 2, 3);
        Ok(vv.z == 0 && v2.y == 2 && v3.x == 1 && cc == Color.red && cv.z == 1 && back == Color.white && vi.y == 2 && vi3.z == 3, "implicit conversions");

        // Mathf
        Ok(Mathf.Approximately(0.1f + 0.2f, 0.3f), "Approximately");
        Ok(Near(Mathf.DeltaAngle(350, 10), 20f) && Near(Mathf.DeltaAngle(10, 350), -20f), "DeltaAngle");
        Ok(Near(Mathf.Repeat(-1, 3), 2f) && Near(Mathf.PingPong(4, 3), 2f), "Repeat/PingPong");
        Ok(Mathf.ClosestPowerOfTwo(100) == 128 && Mathf.ClosestPowerOfTwo(70) == 64 && Mathf.NextPowerOfTwo(65) == 128 && Mathf.NextPowerOfTwo(64) == 64, "pow2");
        Ok(Near(Mathf.GammaToLinearSpace(0.5f), 0.2140f, 1e-3f) && Near(Mathf.LinearToGammaSpace(Mathf.GammaToLinearSpace(0.7f)), 0.7f, 1e-3f), "gamma");
        Ok(Near(Mathf.InverseLerp(10, 20, 15), 0.5f) && Near(Mathf.LerpAngle(350, 10, 0.5f), 360f), "InverseLerp/LerpAngle");
        Ok(Near(Mathf.MoveTowardsAngle(350, 10, 5), 355f), "MoveTowardsAngle");
        Ok(Mathf.RoundToInt(2.5f) == 2 && Mathf.RoundToInt(3.5f) == 4 && Mathf.FloorToInt(-0.5f) == -1 && Mathf.CeilToInt(0.1f) == 1, "rounding");
        float v = 0, sv = 0;
        for (int i = 0; i < 300; i++) v = Mathf.SmoothDamp(v, 1f, ref sv, 0.3f, Mathf.Infinity, 0.02f);
        Ok(Near(v, 1f, 1e-3f), "Mathf.SmoothDamp converges");
        float mn = 1, mx = 0, sum = 0; int cnt = 0;
        for (float x = 0; x < 50; x += 0.37f) for (float y = 0; y < 50; y += 0.41f) { float n = Mathf.PerlinNoise(x, y); mn = Mathf.Min(mn, n); mx = Mathf.Max(mx, n); sum += n; cnt++; }
        Console.WriteLine($"Perlin min {mn:F3} max {mx:F3} mean {sum / cnt:F3}; at (3,4) = {Mathf.PerlinNoise(3, 4)}");
        Ok(mn >= 0 && mx <= 1 && mx - mn > 0.5f && Near(sum / cnt, 0.5f, 0.08f) && Near(Mathf.PerlinNoise(3, 4), 0.5f), "Perlin range");
        Ok(Near(Mathf.PerlinNoise(1.5f, 2.5f), Mathf.PerlinNoise(1.5f, 2.5f)) && Mathf.PerlinNoise(1.5f, 2.5f) != Mathf.PerlinNoise(1.6f, 2.5f), "Perlin deterministic");

        // Color
        Color.RGBToHSV(new Color(1, 0, 0), out float h, out float s, out float vl);
        Ok(h == 0 && s == 1 && vl == 1, "RGBToHSV red");
        Color hc = Color.HSVToRGB(1f / 3f, 1, 1);
        Ok(Near(hc.g, 1) && Near(hc.r, 0) && Near(hc.b, 0), "HSVToRGB green");
        Color.RGBToHSV(new Color(0.2f, 0.6f, 0.4f), out h, out s, out vl);
        Color rt = Color.HSVToRGB(h, s, vl);
        Ok(Near(rt.r, 0.2f) && Near(rt.g, 0.6f) && Near(rt.b, 0.4f), "HSV roundtrip");
        Ok(ColorUtility.ToHtmlStringRGB(new Color(1, 0.5f, 0)) == "FF8000" && ColorUtility.ToHtmlStringRGBA(Color.white) == "FFFFFFFF", "ToHtmlString");
        Ok(ColorUtility.TryParseHtmlString("#FF8000", out Color pc) && Near(pc.r, 1) && Near(pc.g, 128f / 255f) && pc.a == 1, "TryParse #RRGGBB");
        Ok(ColorUtility.TryParseHtmlString("#f80a", out pc) && Near(pc.a, 170f / 255f) && !ColorUtility.TryParseHtmlString("#12", out pc), "TryParse short/invalid");
        Ok(Near(Color.Lerp(Color.black, Color.white, 0.5f).r, 0.5f) && Near(new Color(1, 1, 1).grayscale, 1f), "Color lerp/gray");

        // Bounds / Plane / Rect / Ray
        Bounds b = new Bounds(Vector3.zero, new Vector3(2, 2, 2));
        b.Encapsulate(new Vector3(5, 0, 0));
        Ok(Near(b.max.x, 5f) && Near(b.min.x, -1f) && Near(b.center.x, 2f), "Encapsulate");
        Ok(b.Contains(new Vector3(0, 0, 0)) && !b.Contains(new Vector3(0, 3, 0)), "Contains");
        Ok(Near(b.SqrDistance(new Vector3(0, 4, 0)), 9f), "SqrDistance");
        Ok(b.IntersectRay(new Ray(new Vector3(0, 0, -10), Vector3.forward), out float dist) && Near(dist, 9f), "IntersectRay");
        Ok(!b.IntersectRay(new Ray(new Vector3(0, 5, -10), Vector3.forward)), "IntersectRay miss");
        Ok(Near(b.ClosestPoint(new Vector3(10, 0, 0)).x, 5f), "ClosestPoint");
        Plane pl = new Plane(Vector3.up, new Vector3(0, 2, 0));
        Ok(Near(pl.GetDistanceToPoint(new Vector3(0, 5, 0)), 3f) && pl.GetSide(new Vector3(0, 3, 0)) && !pl.SameSide(Vector3.zero, new Vector3(0, 3, 0)), "Plane");
        Ok(pl.Raycast(new Ray(new Vector3(0, 5, 0), Vector3.down), out float en) && Near(en, 3f), "Plane.Raycast");
        Ok(Near(pl.ClosestPointOnPlane(new Vector3(1, 7, 1)).y, 2f), "ClosestPointOnPlane");
        Plane p3 = new Plane(); p3.Set3Points(new Vector3(0, 1, 0), new Vector3(0, 1, 1), new Vector3(1, 1, 0));
        Ok(Near(p3.normal, Vector3.up) && Near(p3.distance, -1f), "Set3Points " + p3);
        Rect rc = new Rect(0, 0, 10, 10);
        rc.xMin = 2; rc.yMax = 5;
        Ok(rc.x == 2 && rc.width == 8 && rc.height == 5 && rc.center == new Vector2(6, 2.5f), "Rect setters");
        Ok(rc.Contains(new Vector2(3, 1)) && !rc.Contains(new Vector2(10, 1)) && rc.Overlaps(new Rect(9, 4, 5, 5)) && !rc.Overlaps(new Rect(11, 0, 1, 1)), "Rect contains/overlaps");
        Ok(Rect.MinMaxRect(1, 2, 4, 6).size == new Vector2(3, 4) && Rect.NormalizedToPoint(new Rect(0, 0, 10, 20), new Vector2(.5f, .5f)) == new Vector2(5, 10) && Rect.PointToNormalized(new Rect(0, 0, 10, 20), new Vector2(5, 10)) == new Vector2(.5f, .5f), "Rect misc");
        Ok(new RectInt(0, 0, 3, 2).Contains(new Vector2Int(2, 1)) && !new RectInt(0, 0, 3, 2).Contains(new Vector2Int(3, 1)), "RectInt");
        int cells = 0; foreach (var cell in new RectInt(1, 1, 3, 2).allPositionsWithin) cells++;
        Ok(cells == 6, "RectInt positions " + cells);
        Ok(Vector3Int.FloorToInt(new Vector3(1.7f, -0.2f, 2)) == new Vector3Int(1, -1, 2) && Vector2Int.RoundToInt(new Vector2(1.5f, 2.5f)) == new Vector2Int(2, 2) && Vector2Int.Distance(Vector2Int.zero, new Vector2Int(3, 4)) == 5f, "Int vectors");

        // Random
        Random.InitState(42);
        float a1 = Random.value, a2 = Random.value; int i1 = Random.Range(0, 100), i2 = Random.Range(-5, 5); float f1 = Random.Range(1f, 2f);
        Random.InitState(42);
        Ok(a1 == Random.value && a2 == Random.value && i1 == Random.Range(0, 100) && i2 == Random.Range(-5, 5) && f1 == Random.Range(1f, 2f), "Random deterministic");
        Console.WriteLine($"Random(42): {a1} {a2} {i1} {i2} {f1}");
        Random.InitState(7); var st = Random.state; float s1 = Random.value; Random.state = st; Ok(s1 == Random.value, "Random.state restore");
        for (int i = 0; i < 1000; i++)
        {
            Ok(Random.insideUnitSphere.sqrMagnitude <= 1.0001f && Random.insideUnitCircle.sqrMagnitude <= 1.0001f && Near(Random.onUnitSphere.magnitude, 1f, 1e-3f), "Random shapes");
            int ri = Random.Range(3, 6); Ok(ri >= 3 && ri < 6, "Range int");
            float rf = Random.Range(-1f, 1f); Ok(rf >= -1f && rf <= 1f, "Range float");
            Ok(Near(Random.rotation.x * Random.rotation.x * 0 + 1, 1f), "rot");
        }
        Quaternion rr = Random.rotation; Ok(Near(Quaternion.Dot(rr, rr), 1f, 1e-4f), "Random.rotation unit");
        Color rh = Random.ColorHSV(0, 1, 1, 1, 1, 1); Ok(rh.a == 1f, "ColorHSV");

        // Curves / gradient
        var curve = AnimationCurve.Linear(0, 0, 1, 10);
        Ok(Near(curve.Evaluate(0.5f), 5f) && Near(curve.Evaluate(-1), 0f) && Near(curve.Evaluate(2), 10f), "Linear curve");
        var ease = AnimationCurve.EaseInOut(0, 0, 1, 1);
        Ok(Near(ease.Evaluate(0.5f), 0.5f) && ease.Evaluate(0.1f) < 0.1f, "EaseInOut");
        var loop = new AnimationCurve(new Keyframe(0, 0, 1, 1), new Keyframe(1, 1, 1, 1)); loop.postWrapMode = WrapMode.Loop;
        Ok(Near(loop.Evaluate(1.25f), 0.25f), "Loop wrap");
        loop.postWrapMode = WrapMode.PingPong; Ok(Near(loop.Evaluate(1.25f), 0.75f), "PingPong wrap");
        var ac = new AnimationCurve(); ac.AddKey(1, 1); ac.AddKey(0, 0); Ok(ac.length == 2 && ac.keys[0].time == 0 && ac.AddKey(1, 5) == -1, "AddKey sorted");
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.red, 0), new GradientColorKey(Color.blue, 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
        Color gc = g.Evaluate(0.5f);
        Ok(Near(gc.r, 0.5f) && Near(gc.b, 0.5f) && Near(gc.a, 0.5f) && g.colorKeys.Length == 2, "Gradient");

        Console.WriteLine($"{checks} checks, {fails} failures");
        return fails == 0 ? 0 : 1;
    }
}
