using System.Numerics;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Unity's Trilight ambient (RenderSettings.ambientMode): the sky colour lights what faces up, the equator
/// colour what faces sideways and the ground colour what faces down. Bards' Atmosphere sets it every frame; at night
/// its equator (the horizon) is the brightest of the three, so walls depend on it.</summary>
static class AmbientChecks
{
    const int W = 320, H = 180;

    [Check("render-trilight-ambient", Order = 43)]
    static void Trilight()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        scene.Entities.First(e => e.name == "Sun").GetComponent<Light>().enabled = false;   // ambient only
        var lighting = SceneLighting.Of(scene);
        lighting.ambientMode = AmbientMode.Trilight;
        lighting.ambientSkyColor = new Color(1, 0, 0);
        lighting.ambientEquatorColor = new Color(0, 1, 0);
        lighting.ambientGroundColor = new Color(0, 0, 1);
        var bare = rr.RenderAndRead(scene);

        // a white cube below the eye, turned so two sides and its top show
        var cube = scene.Spawn("Cube");
        cube.transform.position = new Vector3(0, 0.9f, -7);
        cube.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        cube.AddComponent<Shape>().color = Color.white;

        (int top, int sides, int cube) Faces(byte[] px, byte[] bare)
        {
            int top = 0, sides = 0, all = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                if (Math.Abs(px[i] - bare[i]) + Math.Abs(px[i + 1] - bare[i + 1]) + Math.Abs(px[i + 2] - bare[i + 2]) < 30) continue;
                all++;
                int red = px[i], green = px[i + 1], blue = px[i + 2];
                if (red > 60 && red > green * 2 && red > blue * 2) top++;
                if (green > 60 && green > red * 2 && green > blue * 2) sides++;
            }
            return (top, sides, all);
        }

        var trilight = Faces(rr.RenderAndRead(scene), bare);
        Expect.That(trilight.cube > 800, $"the cube shows: {trilight.cube} px");
        Expect.That(trilight.sides > trilight.cube / 3, $"its sides in the equator's green: {trilight.sides} of {trilight.cube} px");
        Expect.That(trilight.top > 50, $"its top in the sky's red: {trilight.top} px");

        // Flat: one colour (the sky's) all round, no equator
        lighting.ambientMode = AmbientMode.Flat;
        cube.SetActive(false);
        var flatBare = rr.RenderAndRead(scene);
        cube.SetActive(true);
        var flat = Faces(rr.RenderAndRead(scene), flatBare);
        Expect.That(flat.sides == 0 && flat.top > trilight.cube / 2, $"Flat lights it all in the sky colour: {flat.top} red, {flat.sides} green");
        Note.Add($"Trilight: {trilight.top} px red on top, {trilight.sides} px green at the sides of {trilight.cube}; Flat: {flat.top} red, {flat.sides} green");
    }
}
