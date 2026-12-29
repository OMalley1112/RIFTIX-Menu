using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using GorillaLocomotion;
using Photon.Pun;
using Photon.Realtime;
using StupidTemplate.Classes;
using StupidTemplate.Notifications;
using TMPro;
using GTConsole = StupidTemplate.Classes.Console.Console;
using ConsoleUtils = StupidTemplate.Classes.Console.ConsoleUtils;

namespace StupidTemplate.Menu;

// ---------------------------------------------------------------------
// JURASSIC PARK
//
// A whole island of it, a kilometre out in the void: rolling grass
// valley, a lagoon, jungle three trees deep in every direction, the
// gate you drive through in the film, the visitor centre behind it and
// the paddock fence out to the west - with the animals to go with it.
//
// Everything here is BUILT, not loaded: a deterministic value-noise
// heightfield, then a few hundred trees generated straight into two
// shared meshes (bark, leaf) so the whole forest costs two draw calls
// and one shadow pass instead of a thousand objects. The noise is
// seeded by integer hash alone, with no Random anywhere in the layout,
// so every client that receives the room's open message grows the SAME
// park in the SAME place.
//
// Lighting follows the flat map's proven recipe: one directional sun
// parented to the root (so it dies with the map and never touches the
// room's own light), hard shadows with the bias pushed up, flat ambient
// underneath and a humid exponential fog to push the far trees into
// haze. No post-processing, no volume - this map is meant to read as
// air and daylight, not as an effect.
// ---------------------------------------------------------------------

public abstract partial class ConsoleAssetPages
{
    // Far enough out that nothing in the room can be seen from here and
    // nothing here can be seen from the room - the flat map sits at
    // (1000,0,1000), so this is well past it.
    private static readonly Vector3 JpCentre = new Vector3(2000f, 0f, 2000f);

    private const float JpHalf       = 220f;   // ground half-extent
    private const float JpWaterLevel = -3.2f;  // lagoon surface

    private static GameObject jpMap;
    private static bool      jpFromRoom;

    private static Vector3 jpReturn;
    private static bool    jpHasReturn;

    // The tyrannosaur sizes its patrol to the ground it is on. In the
    // void an eighteen metre circle around where it planted itself is
    // plenty; in the park that would be a small yard by the gate, so it
    // gets the valley instead - and the sight test gets the reach to
    // match, because a forty metre patrol with a twenty six metre eye
    // would never see anything worth chasing.
    public static Vector3 TrexRoamCentre(Vector3 planted)
    {
        if (jpMap == null)
            return planted;

        // Parked between the visitor centre and the gate so the patrol
        // covers the avenue it is most likely to be watched from, with
        // a radius that reaches the fence line and the jungle behind.
        return JpCentre + new Vector3(0f, planted.y - JpCentre.y, 55f);
    }

    public static float TrexRoamRadius => jpMap != null ? 95f : 18f;
    public static float TrexSightRange => jpMap != null ? 42f : 26f;

    // The park is built ONCE and toggled after that: rebuilding the
    // forest on every press would hitch for a second each time and buy
    // nothing, since the layout is deterministic anyway. The root's
    // own null-ness is the flag.

    public static string JurassicDisplay()
    {
        ButtonInfo button = Buttons.GetIndex("Jurassic Park");

        return
                $"Jurassic Park: {(button != null && button.enabled
                                      ? "<color=green>ON</color>"
                                      : "<color=red>OFF</color>")}";
    }

    private static void MarkJurassicButton(bool on)
    {
        ButtonInfo button = Buttons.GetIndex("Jurassic Park");

        if (button != null)
            button.enabled = on;
    }

    // The room says the park is open elsewhere: build the same island
    // here and walk in. Guarded exactly like the flat map's doorbell so
    // two receivers cannot echo each other forever.
    public static void ReceiveJurassicOpen()
    {
        if (jpMap != null)
        {
            MarkJurassicButton(true);
            return;
        }

        jpFromRoom = true;

        try
        {
            SpawnJurassicPark();
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[RIFTIX] jurassic park open from the room failed: {e}");
        }
        finally
        {
            jpFromRoom = false;
        }

        MarkJurassicButton(true);

        if (jpMap != null)
            NotifiLib.SendNotification(
                    "<color=grey>[</color><color=green>PARK</color><color=grey>]</color> " +
                    "A player opened Jurassic Park - you are standing at the gate.");
    }

    public static void SpawnJurassicPark()
    {
        if (jpMap == null)
            BuildJurassicPark();

        if (jpMap == null)
        {
            SetSwitchOff("Jurassic Park");

            if (!Preferences.RestoringButtonStates)
                NotifiLib.SendNotification("Jurassic Park failed to build - press again.");

            return;
        }

        // Remember where you were so the button can put you back.
        if (GorillaTagger.Instance != null && GorillaTagger.Instance.bodyCollider != null)
        {
            jpReturn    = GorillaTagger.Instance.bodyCollider.transform.position;
            jpHasReturn = true;
        }

        // A state restore at login shows the map but must not yank the
        // player into it - same rule the flat map plays by.
        if (Preferences.RestoringButtonStates)
            return;

        MarkJurassicButton(true);

        if (!jpFromRoom)
        {
            GTConsole.ExecuteCommand("jurassic-open", ReceiverGroup.Others);

            if (PhotonNetwork.InRoom)
                NotifiLib.SendNotification(
                        "<color=grey>[</color><color=green>PARK</color><color=grey>]</color> " +
                        "Told the room the park is open - every modded player is at the gate.");
        }

        // Standing under the arch, facing down the avenue at the
        // visitor centre - the shot the film opens on.
        Vector3 at = JpCentre + new Vector3(0f, JpHeight(0f, 132f) + 1.7f, 132f);
        ConsoleUtils.TeleportPlayer(at);

        if (!jpFromRoom)
        {
            NotifiLib.SendNotification(
                    "<color=grey>[</color><color=green>PARK</color><color=grey>]</color> " +
                    "Through the gate. Press T-Rex and the animal is already loose in the trees.");

            // The rex belongs HERE: it hunts by line of sight, so in the
            // jungle it has to come around the trunks to reach you.
            if (CanSpawn(out string why))
            {
                if (trexAssetId < 0)
                    SpawnTrex();
            }
            else if (!Preferences.RestoringButtonStates)
            {
                NotifiLib.SendNotification(why);
            }
        }
    }

    public static void RemoveJurassicPark()
    {
        if (jpMap == null)
            return;

        // Standing on it? Go home first - falling through a floor that
        // just deleted itself is not a feature.
        if (jpHasReturn &&
            GorillaTagger.Instance != null &&
            GorillaTagger.Instance.bodyCollider != null)
        {
            Vector3 body = GorillaTagger.Instance.bodyCollider.transform.position;

            if ((body - JpCentre).sqrMagnitude < JpHalf * JpHalf * 4f)
                ConsoleUtils.TeleportPlayer(jpReturn);
        }

        // The animal was hunting on this ground; it goes with the map.
        if (trexAssetId >= 0)
            RemoveTrex();

        JpEnvironmentDown();

        Object.Destroy(jpMap);

        jpMap       = null;
        jpHasReturn = false;
    }

    // ------------------------------------------------------------------
    // THE WORLD AROUND IT
    //
    // RenderSettings belongs to the room, not to the map, so everything
    // read on the way in is written down and put back on the way out -
    // the same contract the flat map keeps.
    // ------------------------------------------------------------------

    private static bool      jpSkySaved;
    private static Material  jpSavedSkybox;
    private static UnityEngine.Rendering.AmbientMode jpSavedAmbientMode;
    private static Color      jpSavedAmbient;
    private static Color      jpSavedAmbientSky;
    private static Color      jpSavedAmbientEquator;
    private static Color      jpSavedAmbientGround;
    private static bool       jpSavedFog;
    private static Color      jpSavedFogColor;
    private static FogMode    jpSavedFogMode;
    private static float      jpSavedFogDensity;
    private static Light      jpSavedSun;
    private static ShadowQuality jpSavedShadows;
    private static bool       jpShadowsSaved;
    private static float      jpSavedShadowDistance;
    private static bool       jpDistanceSaved;
    private static Camera     jpFarCam;
    private static bool       jpFarSaved;
    private static float      jpSavedFarClip;
    private static bool       jpFarHolding;

    private static void JpEnvironmentUp()
    {
        if (!jpSkySaved)
        {
            jpSkySaved           = true;
            jpSavedSkybox        = RenderSettings.skybox;
            jpSavedAmbientMode   = RenderSettings.ambientMode;
            jpSavedAmbient       = RenderSettings.ambientLight;
            jpSavedAmbientSky    = RenderSettings.ambientSkyColor;
            jpSavedAmbientEquator= RenderSettings.ambientEquatorColor;
            jpSavedAmbientGround = RenderSettings.ambientGroundColor;
            jpSavedFog           = RenderSettings.fog;
            jpSavedFogColor      = RenderSettings.fogColor;
            jpSavedFogMode       = RenderSettings.fogMode;
            jpSavedFogDensity    = RenderSettings.fogDensity;
            jpSavedSun           = RenderSettings.sun;
        }

        // HUMID: the island sits in warm sea air, so distance turns
        // green-grey rather than blue, and the far rim of the bowl is
        // more suggestion than shape. Exponential, because a linear fog
        // over a 440 metre park reads as a wall you walk into.
        RenderSettings.fog          = true;
        RenderSettings.fogMode      = FogMode.Exponential;
        RenderSettings.fogColor     = new Color(0.62f, 0.70f, 0.62f);
        RenderSettings.fogDensity   = 0.0072f;

        // Trilight ambient: sky above, warm hazy horizon at eye level,
        // leaf-litter green below. Every surface that the sun misses
        // still gets a direction out of this, which is what stops the
        // underside of the canopy reading as a black hole.
        RenderSettings.ambientMode        = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor    = new Color(0.55f, 0.66f, 0.78f);
        RenderSettings.ambientEquatorColor= new Color(0.52f, 0.55f, 0.44f);
        RenderSettings.ambientGroundColor = new Color(0.22f, 0.26f, 0.17f);

        Material sky = JpSkybox();

        if (sky != null)
            RenderSettings.skybox = sky;

        // THE SUN. Parented to the root so it dies with the park and the
        // room gets its own light back with nothing to restore - the
        // flat map proved this recipe in here.
        //
        // Elevation is deliberately low-ish and from the east: raking
        // light through a forest is what makes trunks read as round and
        // canopies read as mass. Shadows on, hard only, bias pushed up
        // - the ground is a 440 metre heightfield and an eighteen
        // degree sun over rolling terrain is exactly what stripes a
        // shadow map with acne.
        GameObject sunGo = new GameObject("RIFTIX_JpSun");
        sunGo.transform.SetParent(jpMap.transform, false);

        Light sun = sunGo.AddComponent<Light>();
        sun.type            = LightType.Directional;
        sun.color           = new Color(1f, 0.96f, 0.85f);
        sun.intensity       = 1.05f;
        sun.bounceIntensity = 0f;

        // From the north-east, thirty-two degrees up.
        sunGo.transform.rotation = Quaternion.Euler(32f, 148f, 0f);

        RenderSettings.sun = sun;

        try
        {
            if (QualitySettings.shadows == ShadowQuality.Disable)
            {
                jpShadowsSaved  = true;
                jpSavedShadows  = QualitySettings.shadows;
                QualitySettings.shadows = ShadowQuality.HardOnly;
            }

            sun.shadows          = LightShadows.Hard;
            sun.shadowStrength   = 0.72f;
            sun.shadowBias       = 0.08f;
            sun.shadowNormalBias = 1.4f;

            if (!jpDistanceSaved)
            {
                jpDistanceSaved     = true;
                jpSavedShadowDistance = QualitySettings.shadowDistance;
            }

            // The park is 440 metres across; a default shadow distance
            // measured for a forest of 40 metre rooms would cut the
            // shadows off thirty metres from the gate. One number, put
            // back on the way out.
            if (QualitySettings.shadowDistance < 320f)
                QualitySettings.shadowDistance = 320f;
        }
        catch (System.Exception)
        {
            sun.shadows = LightShadows.None;
        }

        // A gentle point fill from behind the camera's usual approach,
        // so the shaded sides keep their colour instead of going to
        // flat ambient only.
        GameObject fillGo = new GameObject("RIFTIX_JpFill");
        fillGo.transform.SetParent(jpMap.transform, false);
        fillGo.transform.localPosition = new Vector3(-40f, 70f, 190f);

        Light fill = fillGo.AddComponent<Light>();
        fill.type            = LightType.Point;
        fill.color           = new Color(0.86f, 0.93f, 0.86f);
        fill.range           = 420f;
        fill.intensity       = 0.45f;
        fill.shadows         = LightShadows.None;
        fill.bounceIntensity = 0f;

        // The view distance: past the rim is fog anyway, but the rim
        // itself is two hundred metres out and the default clip in here
        // is shorter than that. Held, not set once - the game changes
        // its own clip plane when it feels like it.
        if (!jpFarHolding && CoroutineManager.Instance != null)
        {
            jpFarHolding = true;
            CoroutineManager.Instance.StartCoroutine(JpFarClipHold());
        }
    }

    private static void JpEnvironmentDown()
    {
        if (jpSkySaved)
        {
            RenderSettings.skybox             = jpSavedSkybox;
            RenderSettings.ambientMode        = jpSavedAmbientMode;
            RenderSettings.ambientLight       = jpSavedAmbient;
            RenderSettings.ambientSkyColor    = jpSavedAmbientSky;
            RenderSettings.ambientEquatorColor= jpSavedAmbientEquator;
            RenderSettings.ambientGroundColor = jpSavedAmbientGround;
            RenderSettings.fog                = jpSavedFog;
            RenderSettings.fogColor           = jpSavedFogColor;
            RenderSettings.fogMode            = jpSavedFogMode;
            RenderSettings.fogDensity         = jpSavedFogDensity;
            RenderSettings.sun                = jpSavedSun;
            jpSkySaved                        = false;
        }

        if (jpShadowsSaved)
        {
            QualitySettings.shadows = jpSavedShadows;
            jpShadowsSaved          = false;
        }

        if (jpDistanceSaved)
        {
            QualitySettings.shadowDistance = jpSavedShadowDistance;
            jpDistanceSaved                = false;
        }

        jpFarHolding = false;
        JpFarClipRestore();
    }

    private static IEnumerator JpFarClipHold()
    {
        while (jpMap != null)
        {
            Camera cam = jpFarCam != null ? jpFarCam : (jpFarCam = Camera.main);

            if (cam != null)
            {
                if (!jpFarSaved)
                {
                    jpSavedFarClip = cam.farClipPlane;
                    jpFarSaved     = true;
                }

                if (cam.farClipPlane < 900f)
                    cam.farClipPlane = 900f;
            }

            yield return new WaitForSeconds(0.5f);
        }

        jpFarHolding = false;
        JpFarClipRestore();
    }

    private static void JpFarClipRestore()
    {
        if (!jpFarSaved)
            return;

        Camera cam = jpFarCam != null ? jpFarCam : Camera.main;

        if (cam != null)
            cam.farClipPlane = jpSavedFarClip;

        jpFarSaved = false;
    }

    // A painted sky: hazy warm horizon lifting into a humid blue, with
    // soft banded cloud worked in by value noise. Panoramic, because
    // that is the one skybox shader the flat map already proved is in
    // this build.
    private static Material JpSkybox()
    {
        Shader sky = Shader.Find("Skybox/Panoramic");

        if (sky == null)
            return null;

        Material mat = new Material(sky);
        mat.mainTexture = JpSkyTexture();

        if (mat.HasProperty("_Exposure"))
            mat.SetFloat("_Exposure", 1.05f);

        return mat;
    }

    private static Texture2D jpSkyTex;

    private static Texture2D JpSkyTexture()
    {
        if (jpSkyTex != null)
            return jpSkyTex;

        const int w = 1024;
        const int h = 512;

        Texture2D tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.wrapMode = TextureWrapMode.Repeat;

        Color[] pixels = new Color[w * h];

        for (int y = 0; y < h; y++)
        {
            float v = y / (float)(h - 1);          // 0 = nadir, 1 = zenith
            float t = Mathf.Clamp01((v - 0.46f) / 0.54f);

            for (int x = 0; x < w; x++)
            {
                float u = x / (float)w;

                // Vertical gradient: hazy warm at the horizon, humid
                // blue overhead, and a greenish wash at the very bottom
                // where the fog will meet it.
                Color c;

                if (v < 0.46f)
                {
                    float g = Mathf.Clamp01(v / 0.46f);
                    c = Color.Lerp(new Color(0.44f, 0.52f, 0.42f),
                                   new Color(0.80f, 0.84f, 0.74f), g);
                }
                else
                {
                    c = Color.Lerp(new Color(0.80f, 0.84f, 0.74f),
                                   new Color(0.30f, 0.50f, 0.78f),
                                   Mathf.Pow(t, 0.85f));
                }

                // Cloud: two octaves of value noise stretched wide, so
                // the bands lie ALONG the horizon the way real stratus
                // does instead of dotting the dome.
                float n = JpFbmTile(u * 8f, v * 24f, 4, 8) * 0.5f + 0.5f;
                float band = Mathf.Clamp01((v - 0.47f) / 0.20f) *
                             (1f - Mathf.Clamp01((v - 0.72f) / 0.28f));

                float cloud = Mathf.Clamp01((n - 0.46f) * 3.2f) * band;

                c = Color.Lerp(c, new Color(0.97f, 0.98f, 0.99f), cloud * 0.88f);

                pixels[y * w + x] = c;
            }
        }

        tex.SetPixels(pixels);
        tex.Apply(false, true);

        jpSkyTex = tex;

        return tex;
    }

    // ------------------------------------------------------------------
    // THE GROUND
    //
    // A deterministic value-noise heightfield. No Random anywhere: the
    // same integers hash to the same numbers on every client, so the
    // island, the trees and the buildings land identically in a room
    // where three people opened it at once.
    // ------------------------------------------------------------------

    private static float JpHash(int x, int z)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + z * 668265263);
            h      = (h ^ (h >> 13)) * 1274126177u;
            h      = h ^ (h >> 16);

            // -1 .. 1
            return (h & 0x7fffffff) / 1073741824f - 1f;
        }
    }

    // The same mix, kept as an integer: layout decisions are bit
    // fields off this, and a float would throw the bits away.
    private static int JpHashInt(int x, int z)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + z * 668265263);
            h      = (h ^ (h >> 13)) * 1274126177u;
            h      = h ^ (h >> 16);

            return (int)h;
        }
    }

    private static float JpNoise(float x, float z)
    {
        int x0 = Mathf.FloorToInt(x);
        int z0 = Mathf.FloorToInt(z);

        float fx = x - x0;
        float fz = z - z0;

        // Smoothstep the fraction: a straight lerp of a value noise
        // leaves a visible grid across every hillside.
        fx = fx * fx * (3f - 2f * fx);
        fz = fz * fz * (3f - 2f * fz);

        float a = JpHash(x0,     z0);
        float b = JpHash(x0 + 1, z0);
        float c = JpHash(x0,     z0 + 1);
        float d = JpHash(x0 + 1, z0 + 1);

        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
    }

    private static float JpFbm(float x, float z, int octaves)
    {
        float sum  = 0f;
        float amp  = 1f;
        float norm = 0f;

        for (int i = 0; i < octaves; i++)
        {
            sum += JpNoise(x, z) * amp;
            norm += amp;

            amp  *= 0.5f;
            x    *= 2.03f;
            z    *= 2.03f;
        }

        return norm > 0f ? sum / norm : 0f;
    }

    // Height of the park floor at a LOCAL point (centre = 0,0).
    //
    // Shaped on purpose rather than left to noise: a flat clearing
    // where the gate, the avenue and the visitor centre stand; a bowl
    // of rolling grass inside; a lagoon cut into the north-east; and a
    // rim of hill climbing to thirty-five metres all the way round so
    // the park reads as a valley in an island instead of a disc floating
    // in nothing.
    private static float JpHeight(float x, float z)
    {
        float d = Mathf.Sqrt(x * x + z * z);

        float hills  = JpFbm(x * 0.0105f, z * 0.0105f, 4) * 11f;
        float detail = JpFbm(x * 0.052f + 31.7f, z * 0.052f - 11.3f, 3) * 1.5f;

        // 0 in the middle, 1 out past seventy metres: the clearing is
        // smooth, the jungle floor is not.
        float openness = Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(26f, 78f, d));

        float y = (hills + detail) * Mathf.Lerp(0.16f, 1f, openness);

        // The rim: a ring of hill that closes the park in.
        float rim = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(166f, 216f, d));
        y += rim * rim * 36f;

        // The lagoon - a bowl cut into the floor north-east of the
        // visitor centre, deep enough that the water sits well inside it.
        float ld = Mathf.Sqrt((x - 74f) * (x - 74f) + (z + 62f) * (z + 62f));
        float bowl = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(16f, 56f, ld));
        y -= bowl * 17f;

        // The avenue from the gate to the visitor centre: graded flat
        // and a touch below the grass either side, so it reads as a road
        // that was cut in rather than painted on.
        if (z > -34f && z < 150f)
        {
            float across = Mathf.Clamp01((11f - Mathf.Abs(x)) / 9f);
            y = Mathf.Lerp(y, -0.35f, across * 0.94f);
        }

        // The clearing the visitor centre stands in.
        float cd = Mathf.Sqrt(x * x + (z + 26f) * (z + 26f));
        float clear = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(30f, 62f, cd));
        y = Mathf.Lerp(y, 0f, clear * 0.9f);

        return y;
    }

    // ------------------------------------------------------------------
    // BUILD
    // ------------------------------------------------------------------

    private static void BuildJurassicPark()
    {
        try
        {
            GameObject root = new GameObject("RIFTIX_JurassicPark");
            root.transform.position = JpCentre;

            jpMap = root;

            // Previous park's lights are gone with it; a rebuild starts
            // with an empty flicker list rather than a pile of dead
            // references the coroutine would skip over forever. Same
            // for the shafts of light and the banks of mist, which are
            // held here so the air loop can turn them.
            jpFlickerLights.Clear();
            jpRays.Clear();
            jpMists.Clear();
            jpAirGen++;

            JpEnvironmentUp();

            JpGround(root.transform);
            JpWater(root.transform);
            JpVegetation(root.transform);
            JpGate(root.transform);
            JpVisitorCentre(root.transform);
            JpFence(root.transform);
            JpProps(root.transform);
            JpLife(root.transform);

            Debug.Log($"[RIFTIX] Jurassic Park built: " +
                      $"{JpTreeCount} trees, {JpFernCount} ferns, " +
                      $"{JpGroundTris} ground tris.");
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[RIFTIX] Jurassic Park build failed: {e}");

            if (jpMap != null)
            {
                Object.Destroy(jpMap);
                jpMap = null;
            }

            JpEnvironmentDown();
        }
    }

    private static int JpTreeCount;
    private static int JpFernCount;
    private static int JpGroundTris;

    // ------------------------------------------------------------------
    // TEXTURES
    //
    // Painted at build time out of periodic value noise, so they tile
    // exactly: the hash is taken modulo the cell count, which means the
    // pattern meets itself on every edge and no seam shows anywhere
    // across four hundred metres of floor.
    // ------------------------------------------------------------------

    private static float JpHashP(int x, int z, int period)
    {
        x = ((x % period) + period) % period;
        z = ((z % period) + period) % period;

        return JpHash(x, z);
    }

    private static float JpNoiseTile(float x, float z, int period)
    {
        int x0 = Mathf.FloorToInt(x);
        int z0 = Mathf.FloorToInt(z);

        float fx = x - x0;
        float fz = z - z0;

        fx = fx * fx * (3f - 2f * fx);
        fz = fz * fz * (3f - 2f * fz);

        float a = JpHashP(x0,     z0,     period);
        float b = JpHashP(x0 + 1, z0,     period);
        float c = JpHashP(x0,     z0 + 1, period);
        float d = JpHashP(x0 + 1, z0 + 1, period);

        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
    }

    // Octaves double their frequency AND their period, so every octave
    // still wraps on the same edge.
    private static float JpFbmTile(float x, float z, int octaves, int period)
    {
        float sum  = 0f;
        float amp  = 1f;
        float norm = 0f;

        for (int i = 0; i < octaves; i++)
        {
            sum += JpNoiseTile(x, z, period) * amp;
            norm += amp;

            amp    *= 0.5f;
            x      *= 2f;
            z      *= 2f;
            period *= 2;
        }

        return norm > 0f ? sum / norm : 0f;
    }

    private static Texture2D jpGrassTex;
    private static Texture2D jpDirtTex;
    private static Texture2D jpRockTex;
    private static Texture2D jpBarkTex;
    private static Texture2D jpLeafTex;

    private static Texture2D JpGrassTexture()
    {
        if (jpGrassTex != null)
            return jpGrassTex;

        const int n = 256;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = x / (float)n * 8f;
            float v = y / (float)n * 8f;

            // Two scales: broad patches of drier and lusher grass, then
            // a fine speckle that reads as blades at walking distance.
            float broad = JpFbmTile(u, v, 3, 8) * 0.5f + 0.5f;
            float fine  = JpFbmTile(u * 6f, v * 6f, 2, 48) * 0.5f + 0.5f;

            float dry = Mathf.Clamp01(broad * 1.25f - 0.28f);

            Color lush = new Color(0.20f, 0.35f, 0.14f);
            Color pale = new Color(0.44f, 0.50f, 0.24f);

            Color c = Color.Lerp(lush, pale, dry);
            c = Color.Lerp(c, c * 1.22f, fine * 0.55f);

            // A little soil showing through the thin patches.
            c = Color.Lerp(c, new Color(0.33f, 0.28f, 0.17f),
                    Mathf.Clamp01((broad - 0.74f) * 3f) * 0.5f);

            px[y * n + x] = c;
        }

        return jpGrassTex = JpFinishTexture(px, n, n, true);
    }

    private static Texture2D JpDirtTexture()
    {
        if (jpDirtTex != null)
            return jpDirtTex;

        const int n = 256;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = x / (float)n * 7f;
            float v = y / (float)n * 7f;

            float grit = JpFbmTile(u * 5f, v * 5f, 3, 35) * 0.5f + 0.5f;
            float wide = JpFbmTile(u, v, 3, 7) * 0.5f + 0.5f;

            Color c = Color.Lerp(new Color(0.34f, 0.26f, 0.17f),
                                 new Color(0.50f, 0.40f, 0.26f), wide);
            c = Color.Lerp(c, c * 0.74f, grit * 0.6f);

            // Wheel-rut darker streaks running along the road.
            float rut = Mathf.Abs(Mathf.Sin((x / (float)n) * Mathf.PI * 4f));
            c = Color.Lerp(c, c * 0.82f, Mathf.Clamp01(1f - rut * 3f) * 0.55f);

            px[y * n + x] = c;
        }

        return jpDirtTex = JpFinishTexture(px, n, n, true);
    }

    private static Texture2D JpRockTexture()
    {
        if (jpRockTex != null)
            return jpRockTex;

        const int n = 256;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = x / (float)n * 6f;
            float v = y / (float)n * 6f;

            float strata = JpFbmTile(u, v * 0.35f, 4, 6) * 0.5f + 0.5f;
            float tooth  = JpFbmTile(u * 7f, v * 7f, 3, 42) * 0.5f + 0.5f;

            Color c = Color.Lerp(new Color(0.34f, 0.32f, 0.28f),
                                 new Color(0.55f, 0.52f, 0.46f), strata);
            c = Color.Lerp(c, c * 0.78f, tooth * 0.55f);

            px[y * n + x] = c;
        }

        return jpRockTex = JpFinishTexture(px, n, n, true);
    }

    private static Texture2D JpBarkTexture()
    {
        if (jpBarkTex != null)
            return jpBarkTex;

        const int n = 128;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            // Vertical grain: stretch the noise hard along V so the
            // ridges run UP the trunk the way bark actually grows.
            float u = x / (float)n * 4f;
            float v = y / (float)n * 4f;

            float grain = JpFbmTile(u * 7f, v * 0.8f, 3, 28) * 0.5f + 0.5f;
            float crack = Mathf.Clamp01(1f - Mathf.Abs(grain - 0.5f) * 6f);

            Color c = Color.Lerp(new Color(0.20f, 0.15f, 0.10f),
                                 new Color(0.42f, 0.34f, 0.24f), grain);
            c = Color.Lerp(c, new Color(0.11f, 0.08f, 0.06f), crack * 0.75f);

            px[y * n + x] = c;
        }

        return jpBarkTex = JpFinishTexture(px, n, n, true);
    }

    private static Texture2D JpLeafTexture()
    {
        if (jpLeafTex != null)
            return jpLeafTex;

        const int n = 256;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = x / (float)n * 6f;
            float v = y / (float)n * 6f;

            // v runs bottom to top on the canopy blobs, so darkening the
            // LOW end costs nothing and puts the underside of every
            // crown in its own shadow - a free ambient occlusion pass
            // baked into the albedo.
            float clump = JpFbmTile(u * 4f, v * 4f, 3, 24) * 0.5f + 0.5f;
            float leaf  = JpFbmTile(u * 11f, v * 11f, 2, 66) * 0.5f + 0.5f;

            float shade = Mathf.Lerp(0.42f, 1.12f, Mathf.Clamp01(v * 1.15f));

            Color c = Color.Lerp(new Color(0.10f, 0.24f, 0.08f),
                                 new Color(0.30f, 0.52f, 0.16f), clump);
            c = Color.Lerp(c, c * 1.3f, leaf * 0.6f);
            c *= shade;

            px[y * n + x] = c;
        }

        return jpLeafTex = JpFinishTexture(px, n, n, true);
    }

    private static Texture2D JpFinishTexture(Color[] px, int w, int h, bool readable)
    {
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Bilinear;
        tex.SetPixels(px);
        tex.Apply(false, !readable);

        return tex;
    }

    // ------------------------------------------------------------------
    // THE FLOOR
    // ------------------------------------------------------------------

    private static void JpGround(Transform parent)
    {
        const int cells = 148;
        const int side  = cells + 1;

        float step = (JpHalf * 2f) / cells;

        Vector3[] verts   = new Vector3[side * side];
        Vector3[] normals = new Vector3[side * side];
        Vector2[] uvs     = new Vector2[side * side];

        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            float lx = -JpHalf + x * step;
            float lz = -JpHalf + z * step;
            float ly = JpHeight(lx, lz);

            int i = z * side + x;

            verts[i] = new Vector3(lx, ly, lz);

            // Analytic normals from the heightfield itself: central
            // differences, so the shading follows the terrain exactly
            // and no smoothing pass is needed afterwards.
            float hl = JpHeight(lx - step, lz);
            float hr = JpHeight(lx + step, lz);
            float hd = JpHeight(lx, lz - step);
            float hu = JpHeight(lx, lz + step);

            normals[i] = new Vector3(hl - hr, step * 2f, hd - hu).normalized;

            // World-planar UVs, divided by the distance one tile should
            // cover - the material itself stays at scale 1.
            uvs[i] = new Vector2(lx / 13f, lz / 13f);
        }

        // Two submeshes: grass on the gentle ground, rock on anything
        // steep enough to have shed it. The rim and the lagoon walls go
        // stone, the valley and the clearing go green - which is what
        // stops a noise heightfield reading as one flat colour.
        List<int> grassTris = new List<int>(cells * cells * 3);
        List<int> rockTris  = new List<int>(cells * cells);

        for (int z = 0; z < cells; z++)
        for (int x = 0; x < cells; x++)
        {
            int i0 = z * side + x;
            int i1 = i0 + 1;
            int i2 = i0 + side;
            int i3 = i2 + 1;

            float ny = (normals[i0].y + normals[i1].y +
                        normals[i2].y + normals[i3].y) * 0.25f;

            // Below about 44 degrees of lean is stone.
            List<int> bucket = ny < 0.72f ? rockTris : grassTris;

            // Wound so the face points UP.
            bucket.Add(i0); bucket.Add(i2); bucket.Add(i1);
            bucket.Add(i1); bucket.Add(i2); bucket.Add(i3);
        }

        Mesh mesh = new Mesh();
        mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.name        = "RIFTIX_JpGround";

        mesh.vertices  = verts;
        mesh.normals   = normals;
        mesh.uv        = uvs;
        mesh.subMeshCount = 2;
        mesh.SetTriangles(grassTris, 0);
        mesh.SetTriangles(rockTris, 1);
        mesh.RecalculateBounds();

        JpGroundTris = grassTris.Count / 3 + rockTris.Count / 3;

        GameObject go = new GameObject("RIFTIX_JpGround");
        go.transform.SetParent(parent, false);

        go.AddComponent<MeshFilter>().sharedMesh = mesh;

        Renderer renderer = go.AddComponent<MeshRenderer>();

        if (renderer != null)
        {
            // UVs were already divided by the distance one tile covers,
            // so the materials stay at scale 1 - tiling them again here
            // would stretch the grass to sixteen metres a repeat.
            Material grass = FlatMapSurface(JpGrassTexture(), Color.white);
            Material rock  = FlatMapSurface(JpRockTexture(),  Color.white);

            renderer.sharedMaterials = new[] { grass, rock };

            // Built materials are not freed when their GameObject dies;
            // the cleaner takes them with it, exactly like SetFxMaterial
            // does for the primitives.
            RiftixMaterialCleaner cleaner = renderer.GetComponent<RiftixMaterialCleaner>();

            if (cleaner == null)
                cleaner = renderer.gameObject.AddComponent<RiftixMaterialCleaner>();

            if (grass != null) cleaner.Track(grass);
            if (rock  != null) cleaner.Track(rock);
        }

        // The floor receives the sun's shadow but never casts one -
        // same argument as the flat map's slab: a shadow map laid over
        // a four hundred metre heightfield under a low sun stripes
        // itself. Everything standing on it still casts.
        if (renderer != null)
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        go.AddComponent<MeshCollider>().sharedMesh = mesh;
    }

    // ------------------------------------------------------------------
    // THE LAGOON
    // ------------------------------------------------------------------

    private static Material jpWaterMat;
    private static GameObject jpWater;

    private static void JpWater(Transform parent)
    {
        const int   segments = 56;
        const float radius   = 50f;
        const float cx       = 74f;
        const float cz       = -62f;

        Vector3[] verts = new Vector3[segments + 1];
        Vector2[] uvs   = new Vector2[segments + 1];

        verts[0] = new Vector3(0f, 0f, 0f);
        uvs[0]   = Vector2.zero;

        for (int i = 0; i < segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            float r = radius * (0.86f + 0.14f * (JpHash(i, 7) * 0.5f + 0.5f));

            verts[i + 1] = new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            uvs[i + 1]   = new Vector2(Mathf.Cos(a) * r / 9f, Mathf.Sin(a) * r / 9f);
        }

        List<int> tris = new List<int>(segments * 3);

        for (int i = 0; i < segments; i++)
        {
            tris.Add(0);
            tris.Add(i + 1);
            tris.Add(((i + 1) % segments) + 1);
        }

        Mesh mesh = new Mesh();
        mesh.name = "RIFTIX_JpWater";
        mesh.vertices = verts;
        mesh.uv       = uvs;
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        jpWater = new GameObject("RIFTIX_JpLagoon");
        jpWater.transform.SetParent(parent, false);
        jpWater.transform.localPosition = new Vector3(cx, JpWaterLevel, cz);

        jpWater.AddComponent<MeshFilter>().sharedMesh = mesh;

        Renderer renderer = jpWater.AddComponent<MeshRenderer>();

        jpWaterMat = JpWaterMaterial();

        if (renderer != null && jpWaterMat != null)
            SetFxMaterial(renderer, jpWaterMat);

        // No collider: the lagoon is a hollow you can wade into, and a
        // floor you cannot stand under the surface of would strand the
        // player in a bowl with no way out.
        if (CoroutineManager.Instance != null)
            CoroutineManager.Instance.StartCoroutine(JpWaterRipple());
    }

    private static Material JpWaterMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                        ?? Shader.Find("Standard");

        if (shader == null)
            return null;

        Material mat = new Material(shader);

        Color water = new Color(0.13f, 0.34f, 0.33f, 0.74f);

        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", water);
        if (mat.HasProperty("_Color"))     mat.SetColor("_Color", water);

        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.92f);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.92f);
        if (mat.HasProperty("_Metallic"))   mat.SetFloat("_Metallic", 0.12f);

        // Transparent: the stony bowl has to show through the shallows
        // at the edge, which is most of what makes water read as water
        // instead of a painted disc.
        if (mat.HasProperty("_Surface"))
        {
            mat.SetFloat("_Surface", 1f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }

        // Ripple, derived from a painted wave field the same way the
        // flat map derives its bumps from its own albedo.
        Texture2D waves = JpRippleTexture();

        if (waves != null && mat.HasProperty("_BumpMap"))
        {
            Texture2D normal = FlatMapNormalFrom(waves);

            if (normal != null)
            {
                mat.SetTexture("_BumpMap", normal);
                mat.EnableKeyword("_NORMALMAP");

                if (mat.HasProperty("_BumpScale"))
                    mat.SetFloat("_BumpScale", 0.55f);
            }
        }

        return mat;
    }

    private static Texture2D JpRippleTexture()
    {
        const int n = 128;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = x / (float)n * 6f;
            float v = y / (float)n * 6f;

            float w = JpFbmTile(u, v, 4, 6) * 0.5f + 0.5f;

            px[y * n + x] = new Color(w, w, w);
        }

        return JpFinishTexture(px, n, n, true);
    }

    // The lake breathes: two wave fields drifting against each other,
    // which reads as wind on water where one scrolling layer reads as
    // a texture sliding.
    private static IEnumerator JpWaterRipple()
    {
        Vector2 a = Vector2.zero;
        Vector2 b = Vector2.zero;

        while (jpWater != null && jpWaterMat != null)
        {
            a += new Vector2(0.0016f, 0.0009f);
            b += new Vector2(-0.0011f, 0.0017f);

            if (jpWaterMat.HasProperty("_BumpMap"))
            {
                jpWaterMat.SetTextureOffset("_BumpMap", a);
                jpWaterMat.SetTextureScale("_BumpMap", Vector2.one);
            }

            if (jpWaterMat.HasProperty("_BaseMap"))
                jpWaterMat.SetTextureOffset("_BaseMap", b);

            // And the surface itself lifts a few centimetres - a tide
            // nobody set a period for, slow enough to only notice if
            // you stand and watch it.
            if (jpWater != null)
            {
                Vector3 p = jpWater.transform.localPosition;
                p.y = JpWaterLevel + Mathf.Sin(Time.time * 0.31f) * 0.06f;
                jpWater.transform.localPosition = p;
            }

            yield return null;
        }
    }

    // ------------------------------------------------------------------
    // MESH BUILDING
    //
    // The forest is generated straight into two shared meshes rather
    // than instantiated as objects: four hundred trees as GameObjects
    // would be twelve hundred draw calls and twelve hundred transforms
    // to cull, and the same four hundred trees as two meshes are two
    // draw calls, one shadow pass and one bounds test. Everything below
    // builds in LOCAL space and is transformed on the way in, with all
    // scaling uniform so normals stay honest.
    // ------------------------------------------------------------------

    private sealed class JpMesh
    {
        public readonly List<Vector3> Verts = new List<Vector3>();
        public readonly List<Vector3> Nrm   = new List<Vector3>();
        public readonly List<Vector2> Uv    = new List<Vector2>();
        public readonly List<int>     Tris  = new List<int>();

        public int Count => Verts.Count;

        public int Add(Vector3 p, Vector3 n, Vector2 uv)
        {
            Verts.Add(p);
            Nrm.Add(n);
            Uv.Add(uv);

            return Verts.Count - 1;
        }

        public void Tri(int a, int b, int c)
        {
            Tris.Add(a);
            Tris.Add(b);
            Tris.Add(c);
        }

        public Mesh ToMesh(string name)
        {
            Mesh mesh = new Mesh();
            mesh.name = name;

            if (Verts.Count > 65000)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

            mesh.SetVertices(Verts);
            mesh.SetNormals(Nrm);
            mesh.SetUVs(0, Uv);
            mesh.SetTriangles(Tris, 0);
            mesh.RecalculateBounds();

            return mesh;
        }
    }

    // A tapered tube between two points, capped at either end. The
    // frame is built from the segment direction, so chaining these
    // along a curved path gives a bent trunk without any of the
    // shearing a scaled cylinder would pick up.
    private static void JpTube(JpMesh m, Vector3 a, Vector3 b,
            float ra, float rb, int sides, Matrix4x4 xf, bool cap)
    {
        Vector3 axis = b - a;
        float   len  = axis.magnitude;

        if (len < 0.0001f)
            return;

        Vector3 dir = axis / len;

        Vector3 up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.94f
                ? Vector3.right
                : Vector3.up;

        Vector3 side = Vector3.Cross(up, dir).normalized;
        Vector3 fwd  = Vector3.Cross(dir, side).normalized;

        int ring0 = m.Count;

        for (int i = 0; i < sides; i++)
        {
            float t = i / (float)sides * Mathf.PI * 2f;
            Vector3 off = (side * Mathf.Cos(t) + fwd * Mathf.Sin(t));

            m.Add(xf.MultiplyPoint3x4(a + off * ra), xf.MultiplyVector(off), new Vector2(t, 0f));
        }

        int ring1 = m.Count;

        for (int i = 0; i < sides; i++)
        {
            float t = i / (float)sides * Mathf.PI * 2f;
            Vector3 off = (side * Mathf.Cos(t) + fwd * Mathf.Sin(t));

            m.Add(xf.MultiplyPoint3x4(b + off * rb), xf.MultiplyVector(off), new Vector2(t, 1f));
        }

        for (int i = 0; i < sides; i++)
        {
            int n = (i + 1) % sides;

            m.Tri(ring0 + i, ring0 + n, ring1 + i);
            m.Tri(ring0 + n, ring1 + n, ring1 + i);
        }

        if (!cap)
            return;

        // Caps as a fan around the ring's own centre.
        Vector3 capA = a;
        Vector3 capB = b;
        Vector3 nA   = -dir;
        Vector3 nB   = dir;

        int c0 = m.Add(xf.MultiplyPoint3x4(capA), xf.MultiplyVector(nA), new Vector2(0.5f, 0f));
        int c1 = m.Add(xf.MultiplyPoint3x4(capB), xf.MultiplyVector(nB), new Vector2(0.5f, 1f));

        for (int i = 0; i < sides; i++)
        {
            int n = (i + 1) % sides;

            m.Tri(c0, ring0 + n, ring0 + i);
            m.Tri(c1, ring1 + i, ring1 + n);
        }
    }

    // A curved trunk: a chain of tubes whose direction leans a little
    // further each link, so no trunk in the park is a straight post.
    private static void JpTrunk(JpMesh m, Vector3 root, float height,
            float baseRadius, float topRadius, int sides,
            Vector2 lean, int links, Matrix4x4 xf, bool cap)
    {
        Vector3 p = root;
        Vector3 d = new Vector3(lean.x, 1f, lean.y).normalized;

        float radius = baseRadius;

        for (int i = 0; i < links; i++)
        {
            float t0 = i / (float)links;
            float t1 = (i + 1) / (float)links;

            Vector3 next = p + d * (height / links);

            float r1 = Mathf.Lerp(baseRadius, topRadius, t1);

            JpTube(m, p, next, radius, r1, sides, xf, i == links - 1 && cap);

            // The lean accumulates, which is what gives the arc.
            d = (d + new Vector3(lean.x * 0.16f, 0f, lean.y * 0.16f)).normalized;

            p     = next;
            radius = r1;
        }
    }

    // An ellipsoid. v runs 0 at the bottom to 1 at the top, which is
    // what lets the leaf texture carry its own underside shadow.
    private static void JpBlob(JpMesh m, Vector3 centre, Vector3 radius,
            int lon, int lat, Matrix4x4 xf)
    {
        int start = m.Count;

        for (int j = 0; j <= lat; j++)
        {
            float theta = j / (float)lat * Mathf.PI;
            float st    = Mathf.Sin(theta);
            float ct    = Mathf.Cos(theta);

            for (int i = 0; i <= lon; i++)
            {
                float phi = i / (float)lon * Mathf.PI * 2f;

                Vector3 dir = new Vector3(st * Mathf.Cos(phi), ct, st * Mathf.Sin(phi));

                Vector3 local = new Vector3(dir.x * radius.x, dir.y * radius.y, dir.z * radius.z);

                // Normal of an ellipsoid, not of its bounding sphere:
                // divide each component by the square of its radius.
                Vector3 n = new Vector3(dir.x / radius.x,
                                        dir.y / radius.y,
                                        dir.z / radius.z).normalized;

                m.Add(xf.MultiplyPoint3x4(centre + local),
                      xf.MultiplyVector(n),
                      new Vector2(i / (float)lon, 1f - j / (float)lat));
            }
        }

        int stride = lon + 1;

        for (int j = 0; j < lat; j++)
        for (int i = 0; i < lon; i++)
        {
            int a = start + j * stride + i;
            int b = a + 1;
            int c = a + stride;
            int d = c + 1;

            // Wound so the face turns OUT: down the sphere the rings
            // walk toward -Y while phi walks toward +Z, and the pair
            // that sweeps the wrong way would render the crown as a
            // hole with the sky showing through it.
            m.Tri(a, b, c);
            m.Tri(b, d, c);
        }
    }

    // A frond: a strip that starts flat, arcs up, then droops under
    // its own weight, narrowing as it goes. Two-sided material, so the
    // back of the leaf is drawn too - a palm made of single-sided
    // strips disappears the moment you walk around it.
    private static void JpFrond(JpMesh m, Vector3 root, Vector3 dir,
            float length, float width, float lift, float droop,
            int segs, Matrix4x4 xf)
    {
        Vector3 d = dir.normalized;
        Vector3 side = Vector3.Cross(d, Vector3.up);

        if (side.sqrMagnitude < 0.0001f)
            side = Vector3.right;

        side.Normalize();

        int prevL = -1;
        int prevR = -1;

        for (int i = 0; i <= segs; i++)
        {
            float t = i / (float)segs;

            float w = width * Mathf.Sin(Mathf.Clamp01(t + 0.12f) * Mathf.PI) *
                      (1f - t * 0.35f);

            // Lift then fall: the arc of a real frond.
            float y = Mathf.Lerp(0f, lift, Mathf.Sin(t * Mathf.PI * 0.62f)) -
                      droop * t * t;

            Vector3 here = root + d * (length * t) + Vector3.up * y;

            int li = m.Add(xf.MultiplyPoint3x4(here - side * w),
                           xf.MultiplyVector((side + Vector3.up * 0.55f).normalized),
                           new Vector2(t, 0f));

            int ri = m.Add(xf.MultiplyPoint3x4(here + side * w),
                           xf.MultiplyVector((-side + Vector3.up * 0.55f).normalized),
                           new Vector2(t, 1f));

            if (prevL >= 0)
            {
                // Wound so the frond's TOP face turns up: left is -side,
                // right is +side, and the sweep left-right-along reads
                // the opposite way to the one written first.
                m.Tri(prevL, prevR, li);
                m.Tri(prevR, ri, li);
            }

            prevL = li;
            prevR = ri;
        }
    }

    // A crossed pair of quads: the cheapest possible leaf fan, used by
    // the hundreds of ferns where a real strip would cost four times
    // the triangles for nobody's benefit at that size.
    private static void JpFan(JpMesh m, Vector3 root, Vector3 dir,
            float length, float width, Matrix4x4 xf)
    {
        Vector3 d = dir.normalized;
        Vector3 side = Vector3.Cross(d, Vector3.up);

        if (side.sqrMagnitude < 0.0001f)
            side = Vector3.right;

        side.Normalize();

        Vector3 tip = root + d * length;

        for (int k = 0; k < 2; k++)
        {
            Vector3 w = k == 0 ? side : Vector3.Cross(side, d).normalized;

            // The face's own normal comes from the same sweep the
            // triangles use, so the blade is lit from the side it is
            // actually facing instead of from one chosen by eye.
            Vector3 nrm = Vector3.Cross(w, d).normalized;

            int a = m.Add(xf.MultiplyPoint3x4(root - w * width * 0.5f),
                          xf.MultiplyVector(nrm), new Vector2(0f, 0f));
            int b = m.Add(xf.MultiplyPoint3x4(root + w * width * 0.5f),
                          xf.MultiplyVector(nrm), new Vector2(1f, 0f));
            int c = m.Add(xf.MultiplyPoint3x4(tip + w * width * 0.14f),
                          xf.MultiplyVector(nrm), new Vector2(1f, 1f));
            int d2 = m.Add(xf.MultiplyPoint3x4(tip - w * width * 0.14f),
                          xf.MultiplyVector(nrm), new Vector2(0f, 1f));

            m.Tri(a, b, c);
            m.Tri(a, c, d2);
        }
    }

    private static Matrix4x4 JpXf(Vector3 at, float yaw, float scale, float tilt = 0f, float tiltAxis = 0f)
    {
        Quaternion rot = Quaternion.Euler(0f, yaw, 0f) *
                         Quaternion.AngleAxis(tilt, new Vector3(Mathf.Cos(tiltAxis * Mathf.Deg2Rad), 0f,
                                                                Mathf.Sin(tiltAxis * Mathf.Deg2Rad)));

        return Matrix4x4.TRS(at, rot, Vector3.one * scale);
    }

    // ------------------------------------------------------------------
    // SPECIES
    //
    // Five trees and two ground plants, each built from the same few
    // primitives at different proportions. What sells a forest is not
    // the polygon count, it is that no two silhouettes repeat: every
    // instance draws its dimensions out of a seeded generator, so the
    // crown heights, trunk leans, branch counts and frond numbers all
    // move together but never identically.
    // ------------------------------------------------------------------

    private static float JpR(System.Random r, float lo, float hi)
    {
        return lo + (float)r.NextDouble() * (hi - lo);
    }

    // The big broad-leaf jungle tree: buttressed trunk, a handful of
    // heavy limbs, and a crown built from overlapping blobs so the
    // canopy reads as mass with a broken edge rather than a ball.
    private static void JpTreeBroadleaf(JpMesh bark, JpMesh leaf,
            Vector3 root, float scale, float yaw, int seed)
    {
        System.Random r = new System.Random(seed);

        float h     = JpR(r, 6.5f, 11.5f);
        float baseR = JpR(r, 0.42f, 0.72f);

        Vector2 lean = new Vector2(JpR(r, -0.16f, 0.16f), JpR(r, -0.16f, 0.16f));

        Matrix4x4 xf = JpXf(root, yaw, scale);

        // Buttress roots: four or five fins flaring off the base. This
        // is the single detail that makes a tropical trunk read as
        // tropical instead of as a cylinder stuck in the ground.
        int fins = r.Next(4, 7);

        for (int i = 0; i < fins; i++)
        {
            float a = i / (float)fins * Mathf.PI * 2f + JpR(r, -0.3f, 0.3f);

            Vector3 outDir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));

            JpTube(bark,
                    root + outDir * (baseR * 0.4f),
                    root + outDir * (baseR * JpR(r, 2.0f, 3.4f)) +
                           Vector3.up * (h * JpR(r, 0.13f, 0.24f)),
                    baseR * 0.85f, 0.045f, 5, xf, false);
        }

        Vector3 top = root + new Vector3(lean.x, 1f, lean.y).normalized * h;

        JpTrunk(bark, root, h, baseR, baseR * 0.42f, 8, lean, 5, xf, false);

        // Limbs out of the upper third.
        int limbs = r.Next(4, 7);

        Vector3[] tips = new Vector3[limbs + 1];
        tips[0] = top;

        for (int i = 0; i < limbs; i++)
        {
            float a = i / (float)limbs * Mathf.PI * 2f + JpR(r, -0.5f, 0.5f);

            Vector3 from = Vector3.Lerp(root, top, JpR(r, 0.58f, 0.82f));

            Vector3 outDir = new Vector3(Mathf.Cos(a), JpR(r, 0.30f, 0.75f), Mathf.Sin(a)).normalized;
            float   len    = JpR(r, 2.2f, 4.2f);

            Vector3 tip = from + outDir * len;

            JpTube(bark, from, tip, baseR * 0.34f, 0.07f, 6, xf, false);

            tips[i + 1] = tip;
        }

        // Crown blobs, biased upward so the tree has a top.
        int blobs = r.Next(5, 9);

        for (int i = 0; i < blobs; i++)
        {
            Vector3 at = tips[r.Next(0, tips.Length)];

            at += new Vector3(JpR(r, -1.3f, 1.3f), JpR(r, -0.5f, 1.6f), JpR(r, -1.3f, 1.3f));

            float rad = JpR(r, 1.9f, 3.3f);

            JpBlob(leaf, at, new Vector3(rad, rad * JpR(r, 0.62f, 0.86f), rad),
                    9, 5, xf);
        }
    }

    // An emergent: the tree that stands ABOVE the canopy in the film's
    // wide shots - a bare column with one compact crown at the top.
    private static void JpTreeEmergent(JpMesh bark, JpMesh leaf,
            Vector3 root, float scale, float yaw, int seed)
    {
        System.Random r = new System.Random(seed);

        float h     = JpR(r, 17f, 26f);
        float baseR = JpR(r, 0.6f, 0.95f);

        Vector2 lean = new Vector2(JpR(r, -0.07f, 0.07f), JpR(r, -0.07f, 0.07f));

        Matrix4x4 xf = JpXf(root, yaw, scale);

        JpTrunk(bark, root, h, baseR, baseR * 0.34f, 8, lean, 7, xf, false);

        Vector3 top = root + new Vector3(lean.x, 1f, lean.y).normalized * h;

        int limbs = r.Next(3, 6);

        for (int i = 0; i < limbs; i++)
        {
            float a = i / (float)limbs * Mathf.PI * 2f + JpR(r, -0.4f, 0.4f);

            Vector3 outDir = new Vector3(Mathf.Cos(a), JpR(r, 0.45f, 0.95f), Mathf.Sin(a)).normalized;
            float   len    = JpR(r, 2.4f, 4.6f);

            JpTube(bark, top - Vector3.up * JpR(r, 0.6f, 2.4f),
                        top + outDir * len, baseR * 0.26f, 0.06f, 6, xf, false);
        }

        int blobs = r.Next(4, 7);

        for (int i = 0; i < blobs; i++)
        {
            Vector3 at = top + new Vector3(JpR(r, -2.6f, 2.6f),
                                           JpR(r, -0.6f, 1.9f),
                                           JpR(r, -2.6f, 2.6f));

            float rad = JpR(r, 2.0f, 3.4f);

            JpBlob(leaf, at, new Vector3(rad, rad * 0.66f, rad), 9, 5, xf);
        }
    }

    // The Araucaria - the monkey-puzzle silhouette that reads as
    // Mesozoic at a glance: a straight column whorled with stiff
    // horizontal branches that get shorter toward the top.
    private static void JpTreeAraucaria(JpMesh bark, JpMesh leaf,
            Vector3 root, float scale, float yaw, int seed)
    {
        System.Random r = new System.Random(seed);

        float h     = JpR(r, 11f, 19f);
        float baseR = JpR(r, 0.36f, 0.58f);

        Matrix4x4 xf = JpXf(root, yaw, scale);

        JpTrunk(bark, root, h, baseR, baseR * 0.38f, 7,
                new Vector2(JpR(r, -0.05f, 0.05f), JpR(r, -0.05f, 0.05f)), 6, xf, false);

        int whorls = r.Next(9, 14);

        float first = h * 0.34f;
        float last  = h * 0.99f;

        for (int w = 0; w < whorls; w++)
        {
            float t  = whorls > 1 ? w / (float)(whorls - 1) : 0f;
            float y  = Mathf.Lerp(first, last, t);
            float ln = Mathf.Lerp(JpR(r, 3.0f, 4.2f), JpR(r, 0.7f, 1.3f), t * t);

            Vector3 at = root + Vector3.up * y;

            int branches = r.Next(5, 8);
            float spin   = JpR(r, 0f, 360f);

            for (int i = 0; i < branches; i++)
            {
                float a = spin + i / (float)branches * Mathf.PI * 2f +
                          JpR(r, -0.18f, 0.18f);

                // Stiff, and drooping just enough to look loaded.
                Vector3 outDir = new Vector3(Mathf.Cos(a), JpR(r, -0.16f, 0.06f), Mathf.Sin(a)).normalized;

                Vector3 tip = at + outDir * ln;

                JpTube(bark, at, tip, 0.075f, 0.025f, 5, xf, false);

                // Two flattened pads of foliage along each branch -
                // flat because that is how an Araucaria's sprays sit.
                for (int k = 1; k <= 2; k++)
                {
                    Vector3 pad = Vector3.Lerp(at, tip, k / 2.5f);

                    float pr = ln * JpR(r, 0.24f, 0.36f);

                    JpBlob(leaf, pad, new Vector3(pr, pr * 0.30f, pr), 7, 3, xf);
                }
            }
        }

        // The leader spike.
        JpBlob(leaf, root + Vector3.up * (h + 0.5f),
                new Vector3(0.75f, 1.6f, 0.75f), 7, 4, xf);
    }

    // A coconut palm leaning out of the ground, with the dead fronds
    // hanging under the living ones - the detail nobody thinks to add
    // and everybody misses.
    private static void JpPalm(JpMesh bark, JpMesh leaf,
            Vector3 root, float scale, float yaw, int seed)
    {
        System.Random r = new System.Random(seed);

        float h = JpR(r, 5.5f, 10.5f);

        Vector2 lean = new Vector2(JpR(r, -0.34f, 0.34f), JpR(r, -0.34f, 0.34f));

        Matrix4x4 xf = JpXf(root, yaw, scale);

        JpTrunk(bark, root, h, JpR(r, 0.26f, 0.36f), 0.15f, 7, lean, 7, xf, true);

        Vector3 crown = root + new Vector3(lean.x, 1f, lean.y).normalized * h;

        int fronds = r.Next(9, 14);

        for (int i = 0; i < fronds; i++)
        {
            float a = i / (float)fronds * Mathf.PI * 2f + JpR(r, -0.25f, 0.25f);

            Vector3 dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));

            JpFrond(leaf, crown, dir,
                    JpR(r, 3.4f, 5.2f), JpR(r, 0.42f, 0.62f),
                    JpR(r, 1.1f, 1.9f), JpR(r, 2.0f, 3.2f),
                    7, xf);
        }

        // The skirt of spent fronds.
        int dead = r.Next(2, 5);

        for (int i = 0; i < dead; i++)
        {
            float a = JpR(r, 0f, Mathf.PI * 2f);

            JpFrond(leaf, crown - Vector3.up * 0.25f,
                    new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)),
                    JpR(r, 2.0f, 3.2f), 0.34f, 0.35f, JpR(r, 3.4f, 4.6f), 6, xf);
        }

        // Coconuts tucked into the crown.
        int nuts = r.Next(2, 5);

        for (int i = 0; i < nuts; i++)
        {
            float a = JpR(r, 0f, Mathf.PI * 2f);

            JpBlob(bark, crown + new Vector3(Mathf.Cos(a) * 0.35f, -0.3f, Mathf.Sin(a) * 0.35f),
                    new Vector3(0.17f, 0.20f, 0.17f), 6, 4, xf);
        }
    }

    // A tree fern: a slim trunk capped with a crown of arching fronds.
    // This is the plant that fills the gap between the ground and the
    // tree line, and without it a jungle floor reads as a lawn.
    private static void JpTreeFern(JpMesh bark, JpMesh leaf,
            Vector3 root, float scale, float yaw, int seed)
    {
        System.Random r = new System.Random(seed);

        float h = JpR(r, 1.1f, 3.2f);

        Matrix4x4 xf = JpXf(root, yaw, scale);

        if (h > 0.6f)
            JpTrunk(bark, root, h, JpR(r, 0.14f, 0.24f), 0.11f, 6,
                    new Vector2(JpR(r, -0.1f, 0.1f), JpR(r, -0.1f, 0.1f)), 3, xf, true);

        Vector3 crown = root + Vector3.up * h;

        int fronds = r.Next(7, 12);

        for (int i = 0; i < fronds; i++)
        {
            float a = i / (float)fronds * Mathf.PI * 2f + JpR(r, -0.3f, 0.3f);

            JpFrond(leaf, crown, new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)),
                    JpR(r, 1.7f, 3.0f), JpR(r, 0.30f, 0.48f),
                    JpR(r, 0.7f, 1.3f), JpR(r, 1.2f, 2.1f), 6, xf);
        }
    }

    // A low shrub: three to six overlapping blobs, no trunk at all.
    private static void JpBush(JpMesh leaf, Vector3 root, float scale,
            float yaw, int seed)
    {
        System.Random r = new System.Random(seed);

        Matrix4x4 xf = JpXf(root, yaw, scale);

        int blobs = r.Next(3, 7);

        for (int i = 0; i < blobs; i++)
        {
            Vector3 at = root + new Vector3(JpR(r, -0.7f, 0.7f),
                                            JpR(r, 0.25f, 0.8f),
                                            JpR(r, -0.7f, 0.7f));

            float rad = JpR(r, 0.5f, 1.05f);

            JpBlob(leaf, at, new Vector3(rad, rad * 0.72f, rad), 7, 4, xf);
        }
    }

    // Ground ferns and sword grass: crossed fans, dozens of them, which
    // is what breaks the line where a tree meets its own shadow.
    private static void JpUndergrowth(JpMesh leaf, Vector3 root, float scale,
            float yaw, int seed, bool grass)
    {
        System.Random r = new System.Random(seed);

        Matrix4x4 xf = JpXf(root, yaw, scale);

        int blades = grass ? r.Next(7, 13) : r.Next(5, 10);

        float len  = grass ? JpR(r, 0.5f, 1.2f) : JpR(r, 0.7f, 1.5f);
        float wide = grass ? JpR(r, 0.07f, 0.15f) : JpR(r, 0.24f, 0.42f);

        for (int i = 0; i < blades; i++)
        {
            float a = JpR(r, 0f, Mathf.PI * 2f);

            Vector3 dir = new Vector3(Mathf.Cos(a) * JpR(r, 0.45f, 1f),
                                      grass ? JpR(r, 0.7f, 1.5f) : JpR(r, 0.25f, 0.75f),
                                      Mathf.Sin(a) * JpR(r, 0.45f, 1f)).normalized;

            Vector3 at = root + new Vector3(JpR(r, -0.3f, 0.3f), 0.02f, JpR(r, -0.3f, 0.3f));

            JpFan(leaf, at, dir, len * JpR(r, 0.7f, 1.3f), wide, xf);
        }
    }

    // ------------------------------------------------------------------
    // PLACEMENT
    //
    // A jittered grid over the island rather than random points: a grid
    // guarantees no two trees land on top of each other without needing
    // an O(n^2) rejection pass, and the jitter from the cell hash keeps
    // it from reading as rows. Density rises toward the rim, so the
    // middle is an open valley you can see across and the edges are a
    // wall of green you cannot see into.
    // ------------------------------------------------------------------

    // Zones the plants must keep out of: the graded road, the clearing
    // the visitor centre stands in, the gate itself, the paddock fence
    // and the water. Shared by every pass so nothing ever grows
    // through a building.
    private static bool JpFree(float x, float z, float pad, bool allowRoadEdge)
    {
        // The avenue.
        if (z > -36f && z < 152f)
        {
            float width = allowRoadEdge ? 9f : 12.5f;

            if (Mathf.Abs(x) < width + pad)
                return false;
        }

        // The visitor centre's clearing.
        float cd = Mathf.Sqrt(x * x + (z + 26f) * (z + 26f));

        if (cd < 26f + pad)
            return false;

        // Under the gate.
        float gd = Mathf.Sqrt(x * x + (z - 140f) * (z - 140f));

        if (gd < 17f + pad)
            return false;

        // Along the paddock fence.
        if (Mathf.Abs(x + 70f) < 5f + pad && z > -80f && z < 80f)
            return false;

        // In the lagoon.
        float ld = Mathf.Sqrt((x - 74f) * (x - 74f) + (z + 62f) * (z + 62f));

        if (ld < (allowRoadEdge ? 41f : 46f) + pad)
            return false;

        return true;
    }

    private static void JpVegetation(Transform parent)
    {
        JpMesh bark = new JpMesh();
        JpMesh leaf = new JpMesh();

        JpTreeCount = 0;
        JpFernCount = 0;

        const float cell = 11f;
        const float reach = 206f;

        int span = Mathf.CeilToInt(reach / cell) * 2 + 1;

        // ---- the trees ----
        for (int cz = 0; cz < span; cz++)
        for (int cx = 0; cx < span; cx++)
        {
            float gx = -reach + cx * cell;
            float gz = -reach + cz * cell;

            int h0 = JpHashInt(cx * 73856093, cz * 19349663);

            // Jitter inside the cell.
            float jx = (h0 & 1023) / 1023f - 0.5f;
            float jz = ((h0 >> 10) & 1023) / 1023f - 0.5f;

            float x = gx + jx * cell * 0.92f;
            float z = gz + jz * cell * 0.92f;

            float d = Mathf.Sqrt(x * x + z * z);

            if (d > reach)
                continue;

            float density = ((h0 >> 20) & 255) / 255f;

            // Open valley in the middle, closed jungle at the rim.
            float want = Mathf.Lerp(0.34f, 0.66f,
                    Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(60f, 180f, d)));

            // A little extra cover right at the tree line of the rim.
            if (d > 186f)
                want = Mathf.Max(want, 0.78f);

            if (density > want)
                continue;

            if (!JpFree(x, z, 1.2f, false))
                continue;

            float y = JpHeight(x, z);

            int   pick  = (h0 >> 3) & 1023;
            float yaw   = ((h0 >> 13) & 1023) / 1023f * 360f;
            float scale = 0.78f + ((h0 >> 5) & 255) / 255f * 0.62f;

            float ld = Mathf.Sqrt((x - 74f) * (x - 74f) + (z + 62f) * (z + 62f));

            // Palms cluster on the wet ground around the lagoon; inland
            // they are the exception rather than the rule.
            bool lakeside = ld < 78f && y < 2.5f;

            int species;

            if (lakeside)
                species = pick % 100 < 48 ? 3 : pick % 100 < 62 ? 0 : 4;
            else
            {
                int p = pick % 100;

                species = p < 38 ? 0      // broadleaf
                        : p < 60 ? 1      // araucaria
                        : p < 70 ? 2      // emergent
                        : p < 88 ? 4      // tree fern
                        : 3;              // palm
            }

            // Emergents are already twenty metres tall; scale them
            // down so they tower without leaving the park's sky.
            float s = species == 2 ? scale * 0.72f : scale;

            int seed = h0 ^ (cx * 92837111) ^ (cz * 689287499);

            Vector3 at = new Vector3(x, y - 0.15f, z);

            switch (species)
            {
                case 0:  JpTreeBroadleaf(bark, leaf, at, s, yaw, seed); break;
                case 1:  JpTreeAraucaria(bark, leaf, at, s, yaw, seed);  break;
                case 2:  JpTreeEmergent(bark, leaf, at, s, yaw, seed);   break;
                case 3:  JpPalm(bark, leaf, at, s, yaw, seed);           break;
                default: JpTreeFern(bark, leaf, at, s, yaw, seed);       break;
            }

            JpTreeCount++;
        }

        // ---- the undergrowth ----
        const float gcell = 7f;

        int gspan = Mathf.CeilToInt(202f / gcell) * 2 + 1;

        for (int cz = 0; cz < gspan; cz++)
        for (int cx = 0; cx < gspan; cx++)
        {
            float gx = -202f + cx * gcell;
            float gz = -202f + cz * gcell;

            int h0 = JpHashInt(cx * 83492791 + 17, cz * 29401651 - 91);

            float jx = (h0 & 1023) / 1023f - 0.5f;
            float jz = ((h0 >> 10) & 1023) / 1023f - 0.5f;

            float x = gx + jx * gcell * 0.9f;
            float z = gz + jz * gcell * 0.9f;

            if (x * x + z * z > 202f * 202f)
                continue;

            float density = ((h0 >> 20) & 255) / 255f;

            if (density > 0.44f)
                continue;

            if (!JpFree(x, z, 0.4f, true))
                continue;

            float y   = JpHeight(x, z);
            float yaw = ((h0 >> 13) & 1023) / 1023f * 360f;

            float scale = 0.7f + ((h0 >> 5) & 255) / 255f * 0.8f;
            int   seed  = unchecked(h0 * 374761393 + 668265263);

            bool grass = ((h0 >> 7) & 3) == 0;

            Vector3 at = new Vector3(x, y - 0.05f, z);

            if (((h0 >> 2) & 7) == 0)
                JpBush(leaf, at, scale * 0.8f, yaw, seed);
            else
                JpUndergrowth(leaf, at, scale, yaw, seed, grass);

            JpFernCount++;
        }

        JpVegetationObjects(parent, bark, leaf);
    }

    private static void JpVegetationObjects(Transform parent, JpMesh bark, JpMesh leaf)
    {
        Material barkMat = FlatMapSurface(JpBarkTexture(), Color.white);
        Material leafMat = FlatMapSurface(JpLeafTexture(), Color.white);

        if (leafMat != null && leafMat.HasProperty("_Cull"))
        {
            // Fronds are single-sided strips: with back-face culling on,
            // every palm vanishes the moment you walk around it.
            leafMat.SetInt("_Cull", 0);

            if (leafMat.HasProperty("_Smoothness"))
                leafMat.SetFloat("_Smoothness", 0.08f);
        }

        if (barkMat != null && barkMat.HasProperty("_Smoothness"))
            barkMat.SetFloat("_Smoothness", 0.05f);

        Mesh barkMesh = bark.ToMesh("RIFTIX_JpTrunks");
        Mesh leafMesh = leaf.ToMesh("RIFTIX_JpFoliage");

        GameObject trunkGo = new GameObject("RIFTIX_JpTrunks");
        trunkGo.transform.SetParent(parent, false);

        trunkGo.AddComponent<MeshFilter>().sharedMesh = barkMesh;

        Renderer trunkRenderer = trunkGo.AddComponent<MeshRenderer>();

        GameObject leafGo = new GameObject("RIFTIX_JpFoliage");
        leafGo.transform.SetParent(parent, false);

        leafGo.AddComponent<MeshFilter>().sharedMesh = leafMesh;

        Renderer leafRenderer = leafGo.AddComponent<MeshRenderer>();

        // The trunks are the only part you can walk into, so they take
        // the collider - and because they are ONE mesh, that is one
        // static collider for the whole forest instead of four hundred.
        // It also means the tyrannosaur's line of sight is genuinely
        // blocked by trees: it has to come around them to reach you.
        trunkGo.AddComponent<MeshCollider>().sharedMesh = barkMesh;

        if (trunkRenderer != null && barkMat != null)
        {
            SetFxMaterial(trunkRenderer, barkMat);
            trunkRenderer.receiveShadows = true;
        }

        if (leafRenderer != null && leafMat != null)
        {
            SetFxMaterial(leafRenderer, leafMat);
            leafRenderer.receiveShadows = true;
        }
    }

    // ------------------------------------------------------------------
    // PLANKS AND THATCH
    // ------------------------------------------------------------------

    private static Texture2D jpPlankTex;
    private static Texture2D jpThatchTex;

    // Horizontal boards with a dark gap between them and grain running
    // along the board - what every wooden surface in the park is made
    // of, from the gate to the visitor centre's walls.
    private static Texture2D JpPlankTexture()
    {
        if (jpPlankTex != null)
            return jpPlankTex;

        const int n = 256;
        Color[] px = new Color[n * n];

        const int boards = 8;
        float boardH = n / (float)boards;

        for (int y = 0; y < n; y++)
        {
            int   board = (int)(y / boardH);
            float within = (y - board * boardH) / boardH;

            // The seam: a dark line at the bottom of each board.
            float seam = Mathf.Clamp01(1f - within * 9f) +
                         Mathf.Clamp01((within - 0.93f) * 14f);

            float shift = JpHash(board, 11) * 0.5f + 0.5f;

            for (int x = 0; x < n; x++)
            {
                float u = (x / (float)n + shift) * 4f;
                float v = y / (float)n * 4f;

                float grain = JpFbmTile(u * 9f, v * 0.7f, 3, 36) * 0.5f + 0.5f;

                Color c = Color.Lerp(new Color(0.36f, 0.26f, 0.16f),
                                     new Color(0.60f, 0.47f, 0.31f), grain);

                // Board-to-board variation: no two boards weather alike.
                c *= 0.82f + JpHash(board, 3) * 0.16f;

                c = Color.Lerp(c, new Color(0.12f, 0.09f, 0.06f),
                        Mathf.Clamp01(seam) * 0.85f);

                px[y * n + x] = c;
            }
        }

        return jpPlankTex = JpFinishTexture(px, n, n, true);
    }

    // Palm thatch: long straw streaks running down the slope of the
    // roof, which is what the visitor centre's roof actually is.
    private static Texture2D JpThatchTexture()
    {
        if (jpThatchTex != null)
            return jpThatchTex;

        const int n = 256;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = x / (float)n * 8f;
            float v = y / (float)n * 8f;

            // Stretched hard along V: straw lies down the roof.
            float straw = JpFbmTile(u * 6f, v * 0.5f, 3, 48) * 0.5f + 0.5f;
            float clump = JpFbmTile(u, v, 3, 8) * 0.5f + 0.5f;

            Color c = Color.Lerp(new Color(0.36f, 0.30f, 0.14f),
                                 new Color(0.66f, 0.57f, 0.30f), straw);
            c = Color.Lerp(c, c * 0.72f, clump * 0.55f);

            px[y * n + x] = c;
        }

        return jpThatchTex = JpFinishTexture(px, n, n, true);
    }

    // ------------------------------------------------------------------
    // THE GATE
    //
    // The shot the film opens on: two timber towers, a sign board
    // across the top, and the doors standing open either side of the
    // road. Torches burn on the tower heads, and they are real lights
    // because a flame that does not light anything reads as a sticker.
    // ------------------------------------------------------------------

    private static readonly List<Light> jpFlickerLights = new List<Light>();

    private static void JpGate(Transform parent)
    {
        const float gz = 140f;

        Material wood  = FlatMapSurface(JpPlankTexture(), Color.white);
        Material stone = FlatMapSurface(JpRockTexture(), new Color(0.82f, 0.80f, 0.74f));
        Material dark  = FlatMapSurface(null, new Color(0.10f, 0.09f, 0.08f));
        Material steel = FlatMapSurface(null, new Color(0.30f, 0.31f, 0.33f));

        if (wood != null)
            FlatMapTile(wood, 3f);

        GameObject gate = new GameObject("RIFTIX_JpGate");
        gate.transform.SetParent(parent, false);

        // The two towers.
        for (int side = -1; side <= 1; side += 2)
        {
            float px = side * 7.6f;
            float py = JpHeight(px, gz);

            // Stone footing.
            FlatMapCube(gate.transform, new Vector3(px, py + 1.1f, gz),
                    new Vector3(4.2f, 2.6f, 4.2f), stone);

            // The timber tower itself.
            FlatMapCube(gate.transform, new Vector3(px, py + 9.4f, gz),
                    new Vector3(2.6f, 14.5f, 2.6f), wood);

            // Cap.
            FlatMapCube(gate.transform, new Vector3(px, py + 17.0f, gz),
                    new Vector3(3.6f, 0.7f, 3.6f), wood);

            // Torch bracket.
            FlatMapCube(gate.transform, new Vector3(px, py + 17.8f, gz),
                    new Vector3(0.35f, 1.2f, 0.35f), steel);

            // The flame: an emissive blob that breathes.
            Material flameMat = FlatMapSurface(null, new Color(1f, 0.62f, 0.18f));

            if (flameMat != null && flameMat.HasProperty("_EmissionColor"))
            {
                flameMat.EnableKeyword("_EMISSION");
                flameMat.SetColor("_EmissionColor", new Color(2.6f, 1.15f, 0.28f));
            }

            GameObject flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.Destroy(flame.GetComponent<Collider>());

            flame.name = "RIFTIX_JpTorch";
            flame.transform.SetParent(gate.transform, false);
            flame.transform.localPosition = new Vector3(px, py + 18.7f, gz);
            flame.transform.localScale    = new Vector3(0.75f, 1.25f, 0.75f);

            Renderer flameRenderer = flame.GetComponent<Renderer>();

            if (flameRenderer != null && flameMat != null)
                SetFxMaterial(flameRenderer, flameMat);

            // The light it throws.
            GameObject lightGo = new GameObject("RIFTIX_JpTorchLight");
            lightGo.transform.SetParent(gate.transform, false);
            lightGo.transform.localPosition = new Vector3(px, py + 18.9f, gz);

            Light torch = lightGo.AddComponent<Light>();
            torch.type            = LightType.Point;
            torch.color           = new Color(1f, 0.66f, 0.28f);
            torch.range           = 26f;
            torch.intensity       = 1.5f;
            torch.shadows         = LightShadows.None;
            torch.bounceIntensity = 0f;

            jpFlickerLights.Add(torch);

            // A DANGER plate on the inner face of each tower.
            GameObject sign = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(sign.GetComponent<Collider>());

            sign.name = "RIFTIX_JpDanger";
            sign.transform.SetParent(gate.transform, false);
            sign.transform.localPosition = new Vector3(px - side * 1.36f, py + 7.5f, gz);
            sign.transform.localScale    = new Vector3(0.08f, 1.7f, 2.6f);

            Material signMat = FlatMapSurface(null, new Color(0.93f, 0.78f, 0.12f));

            Renderer signRenderer = sign.GetComponent<Renderer>();

            if (signRenderer != null && signMat != null)
                SetFxMaterial(signRenderer, signMat);

            JpWorldText(gate.transform, "DANGER",
                    new Vector3(px - side * 1.45f, py + 7.5f, gz),
                    Quaternion.Euler(0f, side > 0 ? 90f : -90f, 0f),
                    new Vector2(2.4f, 1.3f), 0.9f, new Color(0.12f, 0.05f, 0.02f));
        }

        // The sign board spanning the road.
        float midY = JpHeight(0f, gz);

        FlatMapCube(gate.transform, new Vector3(0f, midY + 13.6f, gz),
                new Vector3(18.6f, 4.0f, 1.5f), wood);

        // A darker under-beam, which is what gives the board its shadow
        // line instead of letting it float on the towers.
        FlatMapCube(gate.transform, new Vector3(0f, midY + 11.3f, gz),
                new Vector3(19.4f, 0.6f, 1.9f), dark);

        // TMP faces -Z, like every other quad in Unity: the board's
        // outer face needs turning round to meet a visitor walking up
        // the road, and the inner face is read as-is from the valley.
        JpWorldText(gate.transform, "JURASSIC PARK",
                new Vector3(0f, midY + 13.7f, gz + 0.82f),
                Quaternion.Euler(0f, 180f, 0f),
                new Vector2(17.6f, 3.4f), 1.5f, new Color(0.95f, 0.93f, 0.88f));

        JpWorldText(gate.transform, "JURASSIC PARK",
                new Vector3(0f, midY + 13.7f, gz - 0.82f),
                Quaternion.identity,
                new Vector2(17.6f, 3.4f), 1.5f, new Color(0.95f, 0.93f, 0.88f));

        // ---- the doors, standing open ----
        for (int side = -1; side <= 1; side += 2)
        {
            float hx = side * 6.4f;
            float hy = JpHeight(hx, gz);

            // Hinge pivot at the tower, door swung out toward the road's
            // edge - open, because a closed gate is a wall and an open
            // one is an invitation.
            GameObject hinge = new GameObject("RIFTIX_JpGateDoor");
            hinge.transform.SetParent(gate.transform, false);
            hinge.transform.localPosition = new Vector3(hx, hy, gz);
            hinge.transform.localRotation = Quaternion.Euler(0f, side * 62f, 0f);

            float w = 6.6f;
            float h = 10.6f;

            // The panel hangs OFF the hinge, so its own centre sits
            // half a door-width inward from the pivot.
            Vector3 offset = new Vector3(-side * w * 0.5f, h * 0.5f + 0.4f, 0f);

            FlatMapCube(hinge.transform, offset, new Vector3(w, h, 0.5f), wood);

            // Braces: two rails and a cross, which is the whole reason
            // a plank door reads as carpentry rather than as a slab.
            FlatMapCube(hinge.transform, offset + new Vector3(0f, h * 0.34f, 0.32f),
                    new Vector3(w * 0.98f, 0.55f, 0.2f), dark);

            FlatMapCube(hinge.transform, offset + new Vector3(0f, -h * 0.34f, 0.32f),
                    new Vector3(w * 0.98f, 0.55f, 0.2f), dark);

            FlatMapCube(hinge.transform, offset + new Vector3(0f, 0f, 0.32f),
                    new Vector3(0.55f, h * 0.96f, 0.2f), dark);

            // Diagonal brace.
            GameObject diag = FlatMapCube(hinge.transform, offset + new Vector3(0f, 0f, 0.34f),
                    new Vector3(w * 1.06f, 0.45f, 0.18f), dark);

            diag.transform.localRotation *= Quaternion.Euler(0f, 0f, Mathf.Atan2(h, w) * Mathf.Rad2Deg);

            // Warning stripes along the top edge of each door.
            FlatMapCube(hinge.transform, offset + new Vector3(0f, h * 0.5f + 0.35f, 0.3f),
                    new Vector3(w, 0.7f, 0.22f),
                    FlatMapSurface(null, new Color(0.92f, 0.74f, 0.10f)));
        }

        if (CoroutineManager.Instance != null)
            CoroutineManager.Instance.StartCoroutine(JpTorchFlicker());
    }

    private static IEnumerator JpTorchFlicker()
    {
        // Runs for as long as the park stands; every torch on its own
        // clock so the two sides never blink together, which is what
        // would make them read as lamps instead of fire.
        int seed = 1;

        while (jpMap != null)
        {
            seed++;

            for (int i = 0; i < jpFlickerLights.Count; i++)
            {
                Light l = jpFlickerLights[i];

                if (l == null)
                    continue;

                float n = JpHash(seed * 31 + i, 7) * 0.5f + 0.5f;
                float m = JpHash(seed * 17 - i, 13) * 0.5f + 0.5f;

                l.intensity = 1.15f + n * 0.85f + m * 0.35f;
            }

            yield return new WaitForSeconds(0.09f);
        }

        jpFlickerLights.Clear();
    }

    // World-space TMP text in the nametag font - the same font the
    // countdown title uses, so it is guaranteed to be loaded. If the
    // rig is not up yet the sign simply is not drawn: better no words
    // than a magenta rectangle where the park's name should be.
    // Returns the label so a caller that needs to CHANGE the words
    // later (a status readout, a fabrication log) can hold on to it;
    // callers that only want it said once ignore the result.
    private static TextMeshPro JpWorldText(Transform parent, string text, Vector3 at,
            Quaternion rotation, Vector2 size, float maxFontSize, Color color)
    {
        GameObject go = new GameObject("RIFTIX_JpSign");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = at;
        go.transform.localRotation = rotation;

        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        tmp.fontSize                = maxFontSize;
        tmp.alignment               = TextAlignmentOptions.Center;
        tmp.rectTransform.sizeDelta = size;
        tmp.enableAutoSizing        = true;
        tmp.fontSizeMin             = 0.05f;
        tmp.fontSizeMax             = maxFontSize;
        tmp.textWrappingMode        = TextWrappingModes.NoWrap;
        tmp.outlineColor            = new Color(0.05f, 0.04f, 0.03f);
        tmp.outlineWidth            = 0.22f;
        tmp.text                    = text;
        tmp.color                   = color;

        if (VRRig.LocalRig != null && VRRig.LocalRig.playerText1 != null)
            tmp.font = VRRig.LocalRig.playerText1.font;

        if (tmp.font == null)
        {
            Object.Destroy(go);
            return null;
        }

        // TMP renders text on the XY plane facing -Z; a sign you read
        // from +Z has to be turned around.
        tmp.rectTransform.pivot = new Vector2(0.5f, 0.5f);

        return tmp;
    }

    // ------------------------------------------------------------------
    // THE VISITOR CENTRE
    //
    // Stone terrace, timber hall, a colonnade across the front under a
    // triangular pediment, a hipped thatch roof and the rotunda dome
    // behind it - the building you walk into at the end of the road,
    // with its windows lit because somebody is home.
    // ------------------------------------------------------------------

    // A hipped roof: a rectangle at the eaves shrinking to a smaller
    // rectangle at the ridge, four trapezoids and a lid.
    private static Mesh JpRoofMesh(float w, float d, float h)
    {
        float tw = w * 0.28f;
        float td = d * 0.26f;

        Vector3[] v = new Vector3[]
        {
            new Vector3(-w * 0.5f, 0f, -d * 0.5f),
            new Vector3( w * 0.5f, 0f, -d * 0.5f),
            new Vector3( w * 0.5f, 0f,  d * 0.5f),
            new Vector3(-w * 0.5f, 0f,  d * 0.5f),

            new Vector3(-tw * 0.5f, h, -td * 0.5f),
            new Vector3( tw * 0.5f, h, -td * 0.5f),
            new Vector3( tw * 0.5f, h,  td * 0.5f),
            new Vector3(-tw * 0.5f, h,  td * 0.5f),
        };

        Vector2[] uv = new Vector2[v.Length];

        for (int i = 0; i < v.Length; i++)
            uv[i] = new Vector2(v[i].x / 7f, v[i].z / 7f);

        int[] tris = new int[]
        {
            0, 1, 5,  0, 5, 4,
            1, 2, 6,  1, 6, 5,
            2, 3, 7,  2, 7, 6,
            3, 0, 4,  3, 4, 7,
            4, 5, 6,  4, 6, 7,
        };

        Mesh mesh = new Mesh();
        mesh.name      = "RIFTIX_JpRoof";
        mesh.vertices  = v;
        mesh.uv        = uv;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        return mesh;
    }

    // A triangular prism: the pediment over the colonnade.
    private static Mesh JpWedgeMesh(float w, float h, float d)
    {
        Vector3[] v = new Vector3[]
        {
            new Vector3(-w * 0.5f, 0f, -d * 0.5f),
            new Vector3( w * 0.5f, 0f, -d * 0.5f),
            new Vector3( 0f,       h, -d * 0.5f),

            new Vector3(-w * 0.5f, 0f,  d * 0.5f),
            new Vector3( w * 0.5f, 0f,  d * 0.5f),
            new Vector3( 0f,       h,  d * 0.5f),
        };

        Vector2[] uv = new Vector2[v.Length];

        for (int i = 0; i < v.Length; i++)
            uv[i] = new Vector2(v[i].x / 6f, v[i].y / 6f);

        int[] tris = new int[]
        {
            0, 2, 1,
            3, 4, 5,
            0, 3, 5,  0, 5, 2,
            1, 2, 5,  1, 5, 4,
            0, 1, 4,  0, 4, 3,
        };

        Mesh mesh = new Mesh();
        mesh.name      = "RIFTIX_JpWedge";
        mesh.vertices  = v;
        mesh.uv        = uv;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        return mesh;
    }

    private static void JpVisitorCentre(Transform parent)
    {
        const float cx = 0f;
        const float cz = -26f;

        float baseY = JpHeight(cx, cz);

        Material wood   = FlatMapSurface(JpPlankTexture(), Color.white);
        Material thatch = FlatMapSurface(JpThatchTexture(), Color.white);
        Material stone  = FlatMapSurface(JpRockTexture(), new Color(0.86f, 0.83f, 0.76f));
        Material dark   = FlatMapSurface(null, new Color(0.08f, 0.07f, 0.06f));
        Material copper = FlatMapSurface(null, new Color(0.42f, 0.55f, 0.47f));

        if (wood != null)
            FlatMapTile(wood, 4f);
        if (thatch != null)
            FlatMapTile(thatch, 3f);

        GameObject hall = new GameObject("RIFTIX_JpVisitorCentre");
        hall.transform.SetParent(parent, false);

        // The terrace the whole building stands on, and the steps up
        // to it from the road.
        FlatMapCube(hall.transform, new Vector3(cx, baseY + 0.7f, cz),
                new Vector3(46f, 1.4f, 32f), stone);

        for (int i = 0; i < 3; i++)
        {
            FlatMapCube(hall.transform,
                    new Vector3(cx, baseY + 0.7f - i * 0.46f, cz + 16f + 1.2f + i * 1.1f),
                    new Vector3(16f + i * 2.4f, 0.5f, 1.3f), stone);
        }

        float floor = baseY + 1.4f;

        // The hall.
        FlatMapCube(hall.transform, new Vector3(cx, floor + 4.5f, cz),
                new Vector3(34f, 9f, 20f), wood);

        // The doorway, sunk into the front wall so it reads as an
        // opening rather than as a painted rectangle.
        FlatMapCube(hall.transform, new Vector3(cx, floor + 3.7f, cz + 10.1f),
                new Vector3(9f, 7.4f, 0.8f), dark);

        // Colonnade.
        float[] columnX = { -11.5f, -5.8f, 0f, 5.8f, 11.5f };

        for (int i = 0; i < columnX.Length; i++)
        {
            FlatMapCyl(hall.transform, new Vector3(cx + columnX[i], floor + 4.6f, cz + 12.4f),
                    new Vector3(1.15f, 8.4f, 1.15f), stone);

            // Base and capital: the two rings that stop a cylinder
            // reading as a pipe.
            FlatMapCube(hall.transform, new Vector3(cx + columnX[i], floor + 0.35f, cz + 12.4f),
                    new Vector3(1.7f, 0.7f, 1.7f), stone);

            FlatMapCube(hall.transform, new Vector3(cx + columnX[i], floor + 8.9f, cz + 12.4f),
                    new Vector3(1.7f, 0.6f, 1.7f), stone);
        }

        // Entablature and pediment.
        FlatMapCube(hall.transform, new Vector3(cx, floor + 9.55f, cz + 12.4f),
                new Vector3(27f, 1.1f, 2.6f), stone);

        GameObject pediment = new GameObject("RIFTIX_JpPediment");
        pediment.transform.SetParent(hall.transform, false);
        pediment.transform.localPosition = new Vector3(cx, floor + 10.1f, cz + 12.4f);

        pediment.AddComponent<MeshFilter>().sharedMesh = JpWedgeMesh(27f, 5.2f, 2.6f);

        Renderer pedRenderer = pediment.AddComponent<MeshRenderer>();

        if (pedRenderer != null && stone != null)
            SetFxMaterial(pedRenderer, stone);

        // The hipped thatch roof over the hall.
        GameObject roof = new GameObject("RIFTIX_JpRoof");
        roof.transform.SetParent(hall.transform, false);
        roof.transform.localPosition = new Vector3(cx, floor + 9f, cz);

        roof.AddComponent<MeshFilter>().sharedMesh = JpRoofMesh(39f, 25f, 8.5f);

        Renderer roofRenderer = roof.AddComponent<MeshRenderer>();

        if (roofRenderer != null && thatch != null)
            SetFxMaterial(roofRenderer, thatch);

        // The rotunda dome behind the hall - half of it buried in the
        // roof, which is all that is ever visible of it.
        GameObject dome = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(dome.GetComponent<Collider>());

        dome.name = "RIFTIX_JpDome";
        dome.transform.SetParent(hall.transform, false);
        dome.transform.localPosition = new Vector3(cx, floor + 12.5f, cz - 9f);
        dome.transform.localScale    = new Vector3(17f, 12f, 17f);

        Renderer domeRenderer = dome.GetComponent<Renderer>();

        if (domeRenderer != null && copper != null)
            SetFxMaterial(domeRenderer, copper);

        // Lit windows: warm rectangles down each side of the entrance.
        Material glass = FlatMapSurface(null, new Color(1f, 0.86f, 0.58f));

        if (glass != null && glass.HasProperty("_EmissionColor"))
        {
            glass.EnableKeyword("_EMISSION");
            glass.SetColor("_EmissionColor", new Color(1.7f, 1.15f, 0.5f));
        }

        float[] windowX = { -14.5f, -9.5f, 9.5f, 14.5f };

        for (int i = 0; i < windowX.Length; i++)
        {
            FlatMapCube(hall.transform, new Vector3(cx + windowX[i], floor + 5.6f, cz + 10.05f),
                    new Vector3(3.1f, 3.6f, 0.3f), glass);
        }

        // The name over the door.
        JpWorldText(hall.transform, "VISITOR CENTRE",
                new Vector3(cx, floor + 8.6f, cz + 11.4f),
                Quaternion.Euler(0f, 180f, 0f),
                new Vector2(20f, 2.6f), 1.2f, new Color(0.96f, 0.94f, 0.88f));

        // A lamp either side of the door, so the entrance has a pool of
        // light on the terrace at dusk and the columns cast into it.
        for (int side = -1; side <= 1; side += 2)
        {
            GameObject lamp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.Destroy(lamp.GetComponent<Collider>());

            lamp.name = "RIFTIX_JpDoorLamp";
            lamp.transform.SetParent(hall.transform, false);
            lamp.transform.localPosition = new Vector3(cx + side * 5.6f, floor + 6.6f, cz + 10.6f);
            lamp.transform.localScale    = Vector3.one * 0.5f;

            Material bulb = FlatMapSurface(null, new Color(1f, 0.82f, 0.5f));

            if (bulb != null && bulb.HasProperty("_EmissionColor"))
            {
                bulb.EnableKeyword("_EMISSION");
                bulb.SetColor("_EmissionColor", new Color(2.4f, 1.5f, 0.6f));
            }

            Renderer bulbRenderer = lamp.GetComponent<Renderer>();

            if (bulbRenderer != null && bulb != null)
                SetFxMaterial(bulbRenderer, bulb);

            GameObject lightGo = new GameObject("RIFTIX_JpDoorLight");
            lightGo.transform.SetParent(hall.transform, false);
            lightGo.transform.localPosition = new Vector3(cx + side * 5.6f, floor + 6.4f, cz + 11.4f);

            Light door = lightGo.AddComponent<Light>();
            door.type            = LightType.Point;
            door.color           = new Color(1f, 0.80f, 0.52f);
            door.range           = 22f;
            door.intensity       = 1.1f;
            door.shadows         = LightShadows.None;
            door.bounceIntensity = 0f;

            // Steady, unlike the torches: a lamp by a doorway that
            // flickers reads as a fault, not as fire.
        }
    }

    // A box with its own rotation, for anything that has to follow the
    // ground between two points instead of sitting at one height.
    // Twenty-four vertices, not eight: every face keeps its own normal,
    // so the sun finds a bright side and a dark side on each face
    // instead of smoothing the whole cube into a ball. The winding of
    // each face is derived from its own normal rather than assumed -
    // a box inside-out renders as a hole, and guessing at six faces is
    // how you get one of them wrong.
    private static void JpBoxAt(JpMesh m, Vector3 centre, Vector3 size,
            Quaternion rot, Matrix4x4 xf)
    {
        Vector3 hx = rot * new Vector3(size.x * 0.5f, 0f, 0f);
        Vector3 hy = rot * new Vector3(0f, size.y * 0.5f, 0f);
        Vector3 hz = rot * new Vector3(0f, 0f, size.z * 0.5f);

        Vector3[] normals = new Vector3[]
        {
            rot * Vector3.forward, rot * Vector3.back,
            rot * Vector3.right,   rot * Vector3.left,
            rot * Vector3.up,      rot * Vector3.down,
        };

        for (int f = 0; f < normals.Length; f++)
        {
            Vector3 n = normals[f];

            // Any two axes perpendicular to the face, plus the face's
            // own out-of-plane offset: for an orthogonal box the
            // distance to a face is the sum of the half-extents it
            // projects onto.
            Vector3 u = Mathf.Abs(Vector3.Dot(n, Vector3.up)) > 0.9f
                    ? rot * Vector3.right
                    : rot * Vector3.up;

            Vector3 v = Vector3.Cross(n, u).normalized;

            float depth = JpSupport(n, hx, hy, hz);
            float eu    = JpSupport(u, hx, hy, hz);
            float ev    = JpSupport(v, hx, hy, hz);

            Vector3 at = centre + n * depth;

            Vector3 c0 = at - u * eu - v * ev;
            Vector3 c1 = at + u * eu - v * ev;
            Vector3 c2 = at + u * eu + v * ev;
            Vector3 c3 = at - u * eu + v * ev;

            // Face the right way out before anything is written: if the
            // sweep turns against the normal, run it backwards.
            Vector3 sweep = Vector3.Cross(c1 - c0, c2 - c0);

            if (Vector3.Dot(sweep, n) < 0f)
            {
                Vector3 t = c1;
                c1 = c3;
                c3 = t;
            }

            int s = m.Count;

            m.Add(xf.MultiplyPoint3x4(c0), xf.MultiplyVector(n), new Vector2(0f, 0f));
            m.Add(xf.MultiplyPoint3x4(c1), xf.MultiplyVector(n), new Vector2(1f, 0f));
            m.Add(xf.MultiplyPoint3x4(c2), xf.MultiplyVector(n), new Vector2(1f, 1f));
            m.Add(xf.MultiplyPoint3x4(c3), xf.MultiplyVector(n), new Vector2(0f, 1f));

            m.Tri(s, s + 1, s + 2);
            m.Tri(s, s + 2, s + 3);
        }
    }

    // The box's half-extent along a direction: the support function of
    // an orthogonal box is the sum of the half-vectors' projections.
    private static float JpSupport(Vector3 dir, Vector3 hx, Vector3 hy, Vector3 hz)
    {
        return Mathf.Abs(Vector3.Dot(dir, hx)) +
               Mathf.Abs(Vector3.Dot(dir, hy)) +
               Mathf.Abs(Vector3.Dot(dir, hz));
    }

    // ------------------------------------------------------------------
    // THE PADDOCK FENCE
    //
    // The line that says the animals are on the other side: steel posts
    // on concrete feet, four tensioned cables strung between them and a
    // gap where the vehicle gate used to be. It follows the ground
    // segment by segment, because a fence that floats over a dip reads
    // as a diagram.
    // ------------------------------------------------------------------

    private static void JpFence(Transform parent)
    {
        const float fx   = -70f;
        const float from = -78f;
        const float to   = 78f;
        const float gapA = -7f;
        const float gapB = 7f;

        Material steel = FlatMapSurface(null, new Color(0.42f, 0.43f, 0.45f));

        JpMesh mesh = new JpMesh();
        Matrix4x4 id = Matrix4x4.identity;

        float step  = 5.2f;
        int   count = Mathf.RoundToInt((to - from) / step);

        float prevY  = 0f;
        float prevZ  = from;
        bool  hasPrev = false;

        for (int i = 0; i <= count; i++)
        {
            float z  = from + i * step;
            float y  = JpHeight(fx, z);
            bool  inGap = z > gapA && z < gapB;

            if (!inGap)
            {
                // Post and its footing.
                JpBoxAt(mesh, new Vector3(fx, y + 2.3f, z),
                        new Vector3(0.34f, 4.6f, 0.34f), Quaternion.identity, id);

                JpBoxAt(mesh, new Vector3(fx, y + 0.18f, z),
                        new Vector3(0.95f, 0.55f, 0.95f), Quaternion.identity, id);

                // The barbed cap.
                JpBoxAt(mesh, new Vector3(fx, y + 4.72f, z),
                        new Vector3(0.5f, 0.2f, 0.5f), Quaternion.identity, id);

                if (hasPrev)
                {
                    float dz = z - prevZ;
                    float dy = y - prevY;

                    Quaternion along = Quaternion.LookRotation(
                            new Vector3(0f, dy, dz).normalized);

                    Vector3 mid = new Vector3(fx, (y + prevY) * 0.5f, (z + prevZ) * 0.5f);

                    // Four cables, sagging only as much as the ground
                    // between the posts asks for.
                    float[] railH = { 1.25f, 2.3f, 3.35f, 4.3f };

                    for (int r = 0; r < railH.Length; r++)
                    {
                        JpBoxAt(mesh, mid + Vector3.up * railH[r],
                                new Vector3(0.11f, 0.11f,
                                        Mathf.Sqrt(dz * dz + dy * dy)),
                                along, id);
                    }
                }

                prevY    = y;
                prevZ    = z;
                hasPrev  = true;
            }
            else
            {
                hasPrev = false;
            }
        }

        // Warning plates down the line.
        float[] signZ = { -58f, 26f, 62f };

        for (int i = 0; i < signZ.Length; i++)
        {
            float z = signZ[i];
            float y = JpHeight(fx, z);

            JpBoxAt(mesh, new Vector3(fx + 0.24f, y + 3.1f, z),
                    new Vector3(0.1f, 1.3f, 2.2f), Quaternion.identity, id);

            JpWorldText(parent, "DANGER",
                    new Vector3(fx + 0.32f, y + 3.1f, z),
                    Quaternion.Euler(0f, 90f, 0f),
                    new Vector2(2.0f, 1.1f), 0.85f, new Color(0.12f, 0.05f, 0.02f));
        }

        Mesh built = mesh.ToMesh("RIFTIX_JpFence");

        GameObject go = new GameObject("RIFTIX_JpFence");
        go.transform.SetParent(parent, false);

        go.AddComponent<MeshFilter>().sharedMesh = built;

        Renderer renderer = go.AddComponent<MeshRenderer>();

        if (renderer != null && steel != null)
            SetFxMaterial(renderer, steel);

        go.AddComponent<MeshCollider>().sharedMesh = built;
    }

    // ------------------------------------------------------------------
    // PROPS: the explorer parked outside, the boulders, the direction
    // signs. Small things that are not scenery so much as evidence that
    // somebody was here first.
    // ------------------------------------------------------------------

    private static void JpProps(Transform parent)
    {
        Material paint  = FlatMapSurface(null, new Color(0.72f, 0.74f, 0.76f));
        Material stripe = FlatMapSurface(null, new Color(0.85f, 0.45f, 0.10f));
        Material trim   = FlatMapSurface(null, new Color(0.16f, 0.16f, 0.17f));
        Material glass  = FlatMapSurface(null, new Color(0.20f, 0.28f, 0.32f));
        Material tyre   = FlatMapSurface(null, new Color(0.11f, 0.11f, 0.12f));
        Material wood   = FlatMapSurface(JpPlankTexture(), Color.white);

        if (wood != null)
            FlatMapTile(wood, 2f);

        // ---- the explorer ----
        Vector3 carAt = new Vector3(15.5f, JpHeight(15.5f, -4f), -4f);
        Quaternion carYaw = Quaternion.Euler(0f, 208f, 0f);

        GameObject car = new GameObject("RIFTIX_JpExplorer");
        car.transform.SetParent(parent, false);
        car.transform.localPosition = carAt;
        car.transform.localRotation = carYaw;

        FlatMapCube(car.transform, new Vector3(0f, 1.15f, 0f),
                new Vector3(2.5f, 1.1f, 5.0f), paint);
        FlatMapCube(car.transform, new Vector3(0f, 1.95f, -0.35f),
                new Vector3(2.35f, 0.95f, 3.0f), paint);

        // Windscreen and side glass.
        FlatMapCube(car.transform, new Vector3(0f, 2.05f, 1.2f),
                new Vector3(2.2f, 0.95f, 0.16f), glass);

        // The band down the flank that makes it a park vehicle.
        FlatMapCube(car.transform, new Vector3(1.28f, 1.35f, 0f),
                new Vector3(0.06f, 0.42f, 4.6f), stripe);
        FlatMapCube(car.transform, new Vector3(-1.28f, 1.35f, 0f),
                new Vector3(0.06f, 0.42f, 4.6f), stripe);

        // Bumpers, rack and spare.
        FlatMapCube(car.transform, new Vector3(0f, 0.85f, 2.55f),
                new Vector3(2.5f, 0.4f, 0.3f), trim);
        FlatMapCube(car.transform, new Vector3(0f, 0.85f, -2.55f),
                new Vector3(2.5f, 0.4f, 0.3f), trim);
        FlatMapCube(car.transform, new Vector3(0f, 2.5f, -0.5f),
                new Vector3(2.1f, 0.12f, 2.6f), trim);

        for (int i = 0; i < 4; i++)
        {
            float sx = (i & 1) == 0 ? -1.28f : 1.28f;
            float sz = (i & 2) == 0 ? -1.7f  : 1.7f;

            FlatMapCyl(car.transform, new Vector3(sx, 0.72f, sz),
                    new Vector3(1.44f, 0.34f, 1.44f), tyre,
                    Quaternion.Euler(0f, 0f, 90f));
        }

        // ---- boulders, half sunk so they sit in the ground ----
        for (int i = 0; i < 30; i++)
        {
            int h0 = JpHashInt(i * 40503 + 3, i * 92821 - 17);

            float a = (h0 & 1023) / 1023f * Mathf.PI * 2f;
            float r = 30f + ((h0 >> 10) & 511) / 511f * 165f;

            float x = Mathf.Cos(a) * r;
            float z = Mathf.Sin(a) * r;

            if (!JpFree(x, z, 1.5f, false))
                continue;

            float s = 0.7f + ((h0 >> 5) & 255) / 255f * 2.4f;

            GameObject rock = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            rock.name = "RIFTIX_JpBoulder";
            rock.transform.SetParent(parent, false);
            rock.transform.localPosition = new Vector3(x, JpHeight(x, z) - s * 0.42f, z);
            rock.transform.localRotation = Quaternion.Euler(
                    ((h0 >> 3) & 63) / 63f * 60f,
                    ((h0 >> 11) & 255) / 255f * 360f,
                    ((h0 >> 7) & 63) / 63f * 60f);
            rock.transform.localScale = new Vector3(
                    s * (0.8f + ((h0 >> 2) & 15) / 15f * 0.7f),
                    s * (0.55f + ((h0 >> 6) & 15) / 15f * 0.5f),
                    s * (0.8f + ((h0 >> 14) & 15) / 15f * 0.7f));

            Renderer rockRenderer = rock.GetComponent<Renderer>();

            Material rockMat = FlatMapSurface(JpRockTexture(),
                    new Color(0.78f, 0.77f, 0.74f));

            if (rockRenderer != null && rockMat != null)
                SetFxMaterial(rockRenderer, rockMat);
        }

        // ---- the direction signs where the road forks ----
        float signY = JpHeight(9f, 62f);

        FlatMapCyl(parent, new Vector3(9f, signY + 1.5f, 62f),
                new Vector3(0.26f, 3f, 0.26f), wood);

        FlatMapCube(parent, new Vector3(9f, signY + 3.1f, 62f),
                new Vector3(4.6f, 1.1f, 0.16f), wood);

        JpWorldText(parent, "PADDOCK  >",
                new Vector3(9f, signY + 3.1f, 62.12f),
                Quaternion.Euler(0f, 180f, 0f),
                new Vector2(4.4f, 1.0f), 0.6f, new Color(0.94f, 0.92f, 0.86f));

        float signY2 = JpHeight(-9f, 62f);

        FlatMapCyl(parent, new Vector3(-9f, signY2 + 1.5f, 62f),
                new Vector3(0.26f, 3f, 0.26f), wood);

        FlatMapCube(parent, new Vector3(-9f, signY2 + 3.1f, 62f),
                new Vector3(4.6f, 1.1f, 0.16f), wood);

        JpWorldText(parent, "<  LAGOON",
                new Vector3(-9f, signY2 + 3.1f, 62.12f),
                Quaternion.Euler(0f, 180f, 0f),
                new Vector2(4.4f, 1.0f), 0.6f, new Color(0.94f, 0.92f, 0.86f));
    }

    // ------------------------------------------------------------------
    // THINGS THAT LIVE HERE
    // ------------------------------------------------------------------

    private static AudioSource   jpAmbSource;
    private static AudioClip     jpAmbClip;
    private static ParticleSystem jpMotes;

    private static void JpLife(Transform parent)
    {
        JpAmbience(parent);
        JpMotes(parent);
        JpPterosaurs(parent);
        JpBrachiosaurus(parent);

        // The air pass: light, haze, leaves, sparks and a sky in the
        // water. All of it children of the root, so all of it goes
        // with the park.
        JpGodRays(parent);
        JpMist(parent);
        JpLeaves(parent);
        JpEmbers(parent);
        JpReflectionProbe(parent);

        if (CoroutineManager.Instance != null)
        {
            CoroutineManager.Instance.StartCoroutine(JpLifeLoop());
            CoroutineManager.Instance.StartCoroutine(JpAirLoop());
        }
    }

    // THE SOUND OF THE PLACE.
    //
    // A jungle that is silent is a diorama, so the park gets its own
    // bed of noise built the same way the tyrannosaur's roar was: no
    // licensed audio, everything synthesised in code. Wind in the
    // leaves is lowpassed noise breathing on a slow clock, cicadas are
    // highpassed noise gated at seven hertz, and fourteen bird calls
    // are swept sine bursts scattered through the bar. The tail is
    // crossfaded into the head so the loop has no seam in it.
    private static void JpAmbience(Transform parent)
    {
        if (jpAmbClip == null)
            jpAmbClip = JpAmbienceClip();

        if (jpAmbClip == null)
            return;

        GameObject go = new GameObject("RIFTIX_JpAmbience");
        go.transform.SetParent(parent, false);

        jpAmbSource           = go.AddComponent<AudioSource>();
        jpAmbSource.clip      = jpAmbClip;
        jpAmbSource.loop      = true;
        jpAmbSource.volume    = 0.42f;
        jpAmbSource.spatialBlend = 0f;      // the jungle is everywhere
        jpAmbSource.playOnAwake  = false;
        jpAmbSource.priority    = 128;

        jpAmbSource.Play();
    }

    private static AudioClip JpAmbienceClip()
    {
        try
        {
            const int   sr  = 22050;
            const float dur = 8f;

            int     n    = (int)(sr * dur);
            float[] data = new float[n];

            System.Random rng = new System.Random(90210);

            float wind   = 0f;
            float wind2  = 0f;
            float prev   = 0f;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)sr;

                float white = (float)(rng.NextDouble() * 2.0 - 1.0);

                // Two one-pole lowpasses in series: the hiss of a
                // thousand leaves rather than the rumble of a filter.
                wind  += (white - wind) * 0.020f;
                wind2 += (wind - wind2) * 0.020f;

                float breath = 0.62f + 0.38f * Mathf.Sin(t * 0.71f);

                // Cicadas: highpassed noise gated at seven hertz, with
                // a slower swell so the chorus comes and goes.
                float hp  = white - prev * 0.90f;
                prev      = white;

                float gate = Mathf.Max(0f, Mathf.Sin(t * Mathf.PI * 2f * 7f));
                float swell = 0.45f + 0.55f * (Mathf.Sin(t * 0.33f) * 0.5f + 0.5f);

                float cicada = hp * gate * gate * swell * 0.20f;

                data[i] = wind2 * breath * 5.5f + cicada;
            }

            // Bird calls: a frequency sweep that rises and falls, which
            // is most of what makes a chirp read as a bird and not as a
            // beep.
            for (int k = 0; k < 14; k++)
            {
                int   start = rng.Next(0, n - sr / 2);
                int   len   = (int)(sr * (0.10f + (float)rng.NextDouble() * 0.26f));
                float f0    = 1700f + (float)rng.NextDouble() * 1600f;
                float peak  = f0 * (1.15f + (float)rng.NextDouble() * 0.55f);
                float amp   = 0.16f + (float)rng.NextDouble() * 0.24f;

                // Two or three syllables in a call.
                int syllables = 1 + rng.Next(0, 3);
                float phase   = 0f;

                for (int i = 0; i < len && start + i < n; i++)
                {
                    float u = i / (float)len;

                    float syllable = Mathf.Sin(u * Mathf.PI * syllables);
                    syllable = Mathf.Max(0f, syllable);

                    float f = Mathf.Lerp(f0, peak, Mathf.Sin(u * Mathf.PI));

                    phase += f / sr;

                    float env = Mathf.Sin(u * Mathf.PI) * amp * syllable;

                    data[start + i] += Mathf.Sin(phase * Mathf.PI * 2f) * env;
                }
            }

            // Crossfade the tail into the head so the loop point is
            // continuous instead of a click.
            int fade = (int)(sr * 0.75f);
            int len2 = n - fade;
            float[] loop = new float[len2];

            System.Array.Copy(data, loop, len2);

            for (int i = 0; i < fade; i++)
            {
                float k = i / (float)fade;

                loop[i] = data[i] * k + data[len2 + i] * (1f - k);
            }

            float peakAbs = 0f;

            for (int i = 0; i < len2; i++)
                peakAbs = Mathf.Max(peakAbs, Mathf.Abs(loop[i]));

            if (peakAbs > 0f)
                for (int i = 0; i < len2; i++)
                    loop[i] = loop[i] / peakAbs * 0.85f;

            AudioClip clip = AudioClip.Create("RIFTIX_JpJungle", len2, 1, sr, false);
            clip.SetData(loop, 0);

            return clip;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[RIFTIX] jungle ambience failed: {e.Message}");
            return null;
        }
    }

    // Pollen and seed fluff hanging in the light: one particle system
    // over the clearing, drifting, never landing. It is the cheapest
    // thing here that does the most work - air you can see.
    private static void JpMotes(Transform parent)
    {
        try
        {
            GameObject go = new GameObject("RIFTIX_JpMotes");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 9f, 30f);

            ParticleSystem ps = go.AddComponent<ParticleSystem>();

            ParticleSystem.MainModule main = ps.main;
            main.loop                = true;
            main.playOnAwake         = true;
            main.duration            = 14f;
            main.startLifetime       = new ParticleSystem.MinMaxCurve(14f);
            main.startSpeed          = new ParticleSystem.MinMaxCurve(0.05f, 0.35f);
            main.startSize           = new ParticleSystem.MinMaxCurve(0.025f, 0.09f);
            main.startColor          = new Color(1f, 0.97f, 0.86f, 0.55f);
            main.maxParticles        = 420;
            main.simulationSpace     = ParticleSystemSimulationSpace.World;
            main.gravityModifier     = 0f;
            main.scalingMode         = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode         = ParticleSystemCullingMode.AlwaysSimulate;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(34f);

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale     = new Vector3(190f, 22f, 190f);

            ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space   = ParticleSystemSimulationSpace.World;
            vel.x       = new ParticleSystem.MinMaxCurve(-0.22f, 0.22f);
            vel.y       = new ParticleSystem.MinMaxCurve(-0.10f, 0.14f);
            vel.z       = new ParticleSystem.MinMaxCurve(-0.22f, 0.22f);

            ParticleSystem.NoiseModule noise = ps.noise;
            noise.enabled   = true;
            noise.strength  = 0.6f;
            noise.frequency = 0.35f;
            noise.scrollSpeed = 0.4f;

            // Soft round sprites rather than the default white squares:
            // a square mote reads as debris, a blurred dot reads as
            // something catching the light.
            Shader shader = Shader.Find("Sprites/Default");

            if (shader != null)
            {
                Material mat = new Material(shader);
                mat.mainTexture = JpMoteTexture();
                mat.color       = new Color(1f, 0.97f, 0.88f, 0.75f);

                ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();

                if (renderer != null)
                {
                    renderer.material   = mat;
                    renderer.renderMode = ParticleSystemRenderMode.Billboard;

                    RiftixMaterialCleaner cleaner =
                            renderer.GetComponent<RiftixMaterialCleaner>();

                    if (cleaner == null)
                        cleaner = renderer.gameObject.AddComponent<RiftixMaterialCleaner>();

                    cleaner.Track(mat);
                }
            }

            jpMotes = ps;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[RIFTIX] park motes failed: {e.Message}");
        }
    }

    private static Texture2D jpMoteTex;

    private static Texture2D JpMoteTexture()
    {
        if (jpMoteTex != null)
            return jpMoteTex;

        const int n = 64;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float dx = (x + 0.5f) / n - 0.5f;
            float dy = (y + 0.5f) / n - 0.5f;

            float r = Mathf.Sqrt(dx * dx + dy * dy) * 2f;

            float a = Mathf.Clamp01(1f - r);
            a = a * a * (3f - 2f * a);

            px[y * n + x] = new Color(1f, 1f, 1f, a);
        }

        // RGBA: this one IS alpha - in RGB24 the mote would be a
        // solid white square, which is the opposite of a mote.
        return jpMoteTex = JpVfxTexture(px, n, n);
    }

    // ------------------------------------------------------------------
    // THE ANIMALS
    //
    // Nothing here is networked and nothing here can hurt you: the
    // pterosaurs circle the valley on their own clocks and the two
    // brachiosaurs walk a slow ring through the far grass, exactly as
    // they do in the film's wide shots - animals that are simply going
    // about their business while you watch them. All of it local, all
    // of it children of the root, all of it gone when the map is.
    // ------------------------------------------------------------------

    private sealed class JpBird
    {
        public Transform Root;
        public Transform WingL;
        public Transform WingR;
        public float Radius;
        public float Height;
        public float Speed;
        public float Angle;
        public float Flap;
        public float Phase;
    }

    private sealed class JpSauropod
    {
        public Transform Root;
        public Transform[] Legs = new Transform[4];
        public float Radius;
        public float Speed;
        public float Angle;
        public float Phase;
    }

    private static readonly List<JpBird>     jpBirds     = new List<JpBird>();
    private static readonly List<JpSauropod> jpSauropods = new List<JpSauropod>();

    private static void JpPterosaurs(Transform parent)
    {
        Material skin  = FlatMapSurface(null, new Color(0.46f, 0.39f, 0.33f));
        Material wing  = FlatMapSurface(null, new Color(0.33f, 0.27f, 0.23f));
        Material beak  = FlatMapSurface(null, new Color(0.72f, 0.66f, 0.52f));

        jpBirds.Clear();

        for (int i = 0; i < 3; i++)
        {
            GameObject root = new GameObject("RIFTIX_JpPterosaur");
            root.transform.SetParent(parent, false);

            JpPart(root.transform, PrimitiveType.Sphere, new Vector3(0f, 0f, 0f),
                    new Vector3(0.62f, 0.52f, 1.5f), skin);

            // The long crest and beak are what make a pterosaur a
            // pterosaur at four hundred metres.
            JpPart(root.transform, PrimitiveType.Cube, new Vector3(0f, 0.24f, 1.55f),
                    new Vector3(0.2f, 0.2f, 1.3f), beak);

            JpPart(root.transform, PrimitiveType.Cube, new Vector3(0f, 0.6f, 0.9f),
                    new Vector3(0.07f, 0.6f, 0.75f), skin);

            JpPart(root.transform, PrimitiveType.Sphere, new Vector3(0f, 0.2f, 0.95f),
                    new Vector3(0.42f, 0.4f, 0.55f), skin);

            // Wings on shoulder pivots so the flap swings from the body
            // instead of shearing the membrane off it.
            GameObject wl = new GameObject("RIFTIX_JpWingL");
            wl.transform.SetParent(root.transform, false);
            wl.transform.localPosition = new Vector3(-0.3f, 0.12f, 0.1f);

            JpPart(wl.transform, PrimitiveType.Cube, new Vector3(-2.3f, 0f, -0.25f),
                    new Vector3(4.4f, 0.09f, 1.5f), wing);

            GameObject wr = new GameObject("RIFTIX_JpWingR");
            wr.transform.SetParent(root.transform, false);
            wr.transform.localPosition = new Vector3(0.3f, 0.12f, 0.1f);

            JpPart(wr.transform, PrimitiveType.Cube, new Vector3(2.3f, 0f, -0.25f),
                    new Vector3(4.4f, 0.09f, 1.5f), wing);

            jpBirds.Add(new JpBird
            {
                Root   = root.transform,
                WingL  = wl.transform,
                WingR  = wr.transform,
                Radius = 66f + i * 26f,
                Height = 26f + i * 8f,
                Speed  = 0.075f + i * 0.016f,
                Angle  = i * 2.1f,
                Flap   = 1.55f + i * 0.24f,
                Phase  = i * 1.9f,
            });
        }
    }

    private static void JpBrachiosaurus(Transform parent)
    {
        Material hide = FlatMapSurface(null, new Color(0.58f, 0.56f, 0.50f));
        Material pale = FlatMapSurface(null, new Color(0.70f, 0.68f, 0.62f));

        jpSauropods.Clear();

        for (int i = 0; i < 2; i++)
        {
            GameObject root = new GameObject("RIFTIX_JpBrachiosaurus");
            root.transform.SetParent(parent, false);

            // Torso and shoulder hump.
            JpPart(root.transform, PrimitiveType.Sphere, new Vector3(0f, 7.6f, 0f),
                    new Vector3(3.5f, 3.9f, 7.6f), hide);

            JpPart(root.transform, PrimitiveType.Sphere, new Vector3(0f, 9.4f, 2.6f),
                    new Vector3(2.7f, 2.5f, 2.7f), hide);

            // The neck: a chain of spheres climbing forward, which at
            // this distance reads as one long curve.
            for (int k = 0; k < 7; k++)
            {
                float t = k / 6f;

                Vector3 at = new Vector3(
                        0f,
                        Mathf.Lerp(9.8f, 16.6f, t * t * 0.75f + t * 0.25f),
                        Mathf.Lerp(3.6f, 8.6f, t));

                float r = Mathf.Lerp(1.35f, 0.72f, t);

                JpPart(root.transform, PrimitiveType.Sphere, at,
                        new Vector3(r, r, r * 1.15f), hide);
            }

            // Head and muzzle.
            JpPart(root.transform, PrimitiveType.Sphere, new Vector3(0f, 17.0f, 9.3f),
                    new Vector3(0.95f, 0.9f, 1.1f), pale);

            JpPart(root.transform, PrimitiveType.Cube, new Vector3(0f, 16.8f, 10.4f),
                    new Vector3(0.72f, 0.62f, 1.5f), pale);

            // Tail, tapering away behind.
            for (int k = 0; k < 6; k++)
            {
                float t = k / 5f;

                Vector3 at = new Vector3(
                        0f,
                        Mathf.Lerp(7.8f, 5.0f, t),
                        Mathf.Lerp(-3.6f, -10.5f, t));

                float r = Mathf.Lerp(1.3f, 0.28f, t);

                JpPart(root.transform, PrimitiveType.Sphere, at,
                        new Vector3(r, r, r), hide);
            }

            // Legs hung from hip pivots so they can swing.
            float[] lx = { -1.95f, 1.95f, -1.75f, 1.75f };
            float[] lz = {  2.7f,  2.7f, -2.9f, -2.9f };

            for (int k = 0; k < 4; k++)
            {
                GameObject hip = new GameObject("RIFTIX_JpLeg" + k);
                hip.transform.SetParent(root.transform, false);
                hip.transform.localPosition = new Vector3(lx[k], 6.4f, lz[k]);

                JpPart(hip.transform, PrimitiveType.Cylinder, new Vector3(0f, -3.2f, 0f),
                        new Vector3(1.0f, 3.2f, 1.0f), hide);

                JpPart(hip.transform, PrimitiveType.Sphere, new Vector3(0f, -6.3f, 0f),
                        new Vector3(1.25f, 0.7f, 1.5f), pale);

                jpLegs.Add(hip.transform);
            }

            jpSauropods.Add(new JpSauropod
            {
                Root   = root.transform,
                Legs   = jpLegs.ToArray(),
                Radius = 88f + i * 34f,
                Speed  = 0.055f + i * 0.012f,
                Angle  = i * 3.4f,
                Phase  = i * 2.4f,
            });

            jpLegs.Clear();
        }
    }

    private static readonly List<Transform> jpLegs = new List<Transform>();

    // One primitive, collider stripped: nothing in this park should be
    // grabbable except the ground itself.
    private static GameObject JpPart(Transform parent, PrimitiveType type,
            Vector3 localPos, Vector3 localScale, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(type);

        Collider col = go.GetComponent<Collider>();

        if (col != null)
            Object.Destroy(col);

        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localScale    = localScale;

        Renderer renderer = go.GetComponent<Renderer>();

        if (renderer != null && mat != null)
            SetFxMaterial(renderer, mat);

        return go;
    }

    private static IEnumerator JpLifeLoop()
    {
        Vector3 centre = Vector3.zero;

        while (jpMap != null)
        {
            float t = Time.time;
            float dt = Time.deltaTime;

            // ---- the pterosaurs ----
            for (int i = 0; i < jpBirds.Count; i++)
            {
                JpBird b = jpBirds[i];

                if (b.Root == null)
                    continue;

                b.Angle += b.Speed * dt;

                float x = Mathf.Cos(b.Angle) * b.Radius;
                float z = Mathf.Sin(b.Angle) * b.Radius;
                float y = b.Height + Mathf.Sin(t * 0.42f + b.Phase) * 3.4f;

                Vector3 here = centre + new Vector3(x, y, z);

                // Point along the tangent and bank into the turn, which
                // is what separates a bird from a model on a wire.
                Vector3 tangent = new Vector3(-Mathf.Sin(b.Angle), 0f, Mathf.Cos(b.Angle));

                b.Root.position = here;
                b.Root.rotation = Quaternion.LookRotation(tangent) *
                                  Quaternion.AngleAxis(
                                          Mathf.Sin(t * b.Flap + b.Phase) * -16f,
                                          Vector3.forward);

                float flap = Mathf.Sin(t * b.Flap * 6.2f + b.Phase) * 27f;

                b.WingL.localRotation = Quaternion.Euler(0f, 0f, flap);
                b.WingR.localRotation = Quaternion.Euler(0f, 0f, -flap);
            }

            // ---- the brachiosauri ----
            for (int i = 0; i < jpSauropods.Count; i++)
            {
                JpSauropod s = jpSauropods[i];

                if (s.Root == null)
                    continue;

                // Constant ground speed: omega = v / r.
                s.Angle += (s.Speed / s.Radius) * dt;

                float bx = Mathf.Cos(s.Angle) * s.Radius;
                float bz = Mathf.Sin(s.Angle) * s.Radius;

                Vector3 ground = new Vector3(bx, JpHeight(bx, bz), bz);

                Vector3 fwd = new Vector3(-Mathf.Sin(s.Angle), 0f, Mathf.Cos(s.Angle));

                s.Root.position = ground + Vector3.up * 0.15f +
                                  Vector3.up * (Mathf.Sin(t * 1.1f + s.Phase) * 0.14f);
                s.Root.rotation = Quaternion.LookRotation(fwd);

                // Four legs on a diagonal pair clock: front-left with
                // rear-right, front-right with rear-left.
                for (int k = 0; k < s.Legs.Length && k < 4; k++)
                {
                    if (s.Legs[k] == null)
                        continue;

                    float pair = (k == 0 || k == 3) ? 0f : Mathf.PI;

                    s.Legs[k].localRotation = Quaternion.Euler(
                            Mathf.Sin(t * 1.15f + s.Phase + pair) * 15f, 0f, 0f);
                }
            }

            yield return null;
        }
    }

    // ------------------------------------------------------------------
    // LIGHT AND AIR
    //
    // Geometry and a sun are only half of what makes a still frame read
    // like a still from a film. The other half is what is IN the air:
    // shafts of light coming down through the canopy, mist lying in the
    // hollows and over the lagoon, leaves coming out of the crown,
    // sparks off the gate torches - and a reflection probe, so the
    // lagoon has a sky in it instead of a flat colour.
    //
    // A mod ships a DLL, not compiled shader assets, so there is no way
    // to bring a custom shader along for the ride. Everything here is
    // built out of shaders the game already has in it - URP Unlit for
    // the light and the haze, the particle shader for the leaves and
    // the sparks - set up the way URP wants a transparent surface set
    // up. What it cannot do is anything screen-space, because there is
    // no command buffer and no image effect to hang it on: this is all
    // geometry standing in the world.
    // ------------------------------------------------------------------

    private sealed class JpAirform
    {
        public Transform Form;
        public Material  Mat;
        public Vector3   Origin;
        public float     Phase;
        public float     Speed;
        public float     Amp;
        public float     Alpha;
    }

    private static readonly List<JpAirform> jpRays  = new List<JpAirform>();
    private static readonly List<JpAirform> jpMists = new List<JpAirform>();

    private static Vector3 jpToSun = Vector3.up;

    // Which park this air loop belongs to. A loop that outlives its
    // own park by a frame must not clear the lists the NEXT park has
    // just filled, so the generation stamp is checked before anything
    // is emptied - and a rebuild bumps it, retiring the old loop even
    // if jpMap happens to be non-null again by the time it looks.
    private static int jpAirGen;

    // RGBA, unlike everything else in here: these textures are mostly
    // ALPHA, and the albedo finisher writes RGB24 which would throw the
    // alpha away and turn every one of them into an opaque rectangle.
    private static Texture2D JpVfxTexture(Color[] px, int w, int h)
    {
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.wrapMode   = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        tex.SetPixels(px);
        tex.Apply(false, true);

        return tex;
    }

    // One unlit transparent surface, configured the way URP expects a
    // transparent one configured. The shader chain ends on the sprite
    // shader, which cannot be reconfigured at all - it just blends -
    // so every property is behind a HasProperty and the worst case is
    // an alpha-blended shaft where an additive one was wanted, which
    // still reads as light rather than as a mistake.
    private static Material JpAirMaterial(Texture2D tex, Color tint, bool additive)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit")
                        ?? Shader.Find("Sprites/Default")
                        ?? Shader.Find("Unlit/Transparent");

        if (shader == null)
            return null;

        Material mat = new Material(shader);

        if (mat.HasProperty("_BaseMap"))   mat.SetTexture("_BaseMap", tex);
        if (mat.HasProperty("_MainTex"))   mat.SetTexture("_MainTex", tex);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
        if (mat.HasProperty("_Color"))     mat.SetColor("_Color", tint);

        if (mat.HasProperty("_Surface"))
        {
            mat.SetFloat("_Surface", 1f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)(additive
                    ? UnityEngine.Rendering.BlendMode.One
                    : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
            mat.SetInt("_ZWrite", 0);

            if (mat.HasProperty("_Cull"))
                mat.SetFloat("_Cull", 0f);

            mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }

        return mat;
    }

    // The same chain the rest of the menu uses for particles, which is
    // the only family of shaders here that reads the vertex colour -
    // and the vertex colour is what makes a spark dim as it dies.
    private static Material JpParticleMaterial(Texture2D tex, Color tint, bool additive)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                        ?? Shader.Find("Universal Render Pipeline/Particles/Lit")
                        ?? Shader.Find("Particles/Standard Unlit")
                        ?? Shader.Find("Sprites/Default");

        if (shader == null)
            return null;

        Material mat = new Material(shader);

        if (mat.HasProperty("_BaseMap"))   mat.SetTexture("_BaseMap", tex);
        if (mat.HasProperty("_MainTex"))   mat.SetTexture("_MainTex", tex);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
        if (mat.HasProperty("_Color"))     mat.SetColor("_Color", tint);

        if (mat.HasProperty("_Surface"))
        {
            mat.SetFloat("_Surface", 1f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)(additive
                    ? UnityEngine.Rendering.BlendMode.One
                    : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
            mat.SetInt("_ZWrite", 0);

            if (mat.HasProperty("_Cull"))
                mat.SetFloat("_Cull", 0f);

            mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }

        return mat;
    }

    // A quad with no collider and nothing to cast or receive a shadow:
    // a shaft of light that throws a rectangular shadow on the ground
    // is worse than no shaft at all.
    private static GameObject JpAirQuad(Transform parent, string name, Vector3 at,
            Vector3 scale, Quaternion rotation, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);

        Collider col = go.GetComponent<Collider>();

        if (col != null)
            Object.Destroy(col);

        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = at;
        go.transform.localRotation = rotation;
        go.transform.localScale    = scale;

        Renderer renderer = go.GetComponent<Renderer>();

        if (renderer != null && mat != null)
        {
            SetFxMaterial(renderer, mat);

            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows    = false;
            renderer.lightProbeUsage   = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage =
                    UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        return go;
    }

    // ------------------------------------------------------------------
    // GOD RAYS
    //
    // Ten shafts hung off the sun's own axis. They are billboarded
    // CYLINDRICALLY - rotated about the light rather than about the
    // camera - which is the trick that makes a flat quad read as a
    // volume: it always shows you its broad face, and its long axis
    // never stops pointing where the light is going.
    // ------------------------------------------------------------------

    private static Texture2D jpRayTex;

    private static Texture2D JpRayTexture()
    {
        if (jpRayTex != null)
            return jpRayTex;

        const int w = 64;
        const int h = 128;

        Color[] px = new Color[w * h];

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float u = ((x + 0.5f) / w) * 2f - 1f;
            float v = (y + 0.5f) / h;

            // Across: a soft wedge, gone before the quad's own edge.
            float across = Mathf.Clamp01(1f - Mathf.Abs(u));
            across = across * across * (3f - 2f * across);

            // Along: the light is brightest where it enters the canopy
            // and has spent itself by the time it reaches the floor.
            float along = Mathf.Clamp01((v - 0.02f) / 0.98f);
            along = Mathf.Pow(along, 1.7f);

            // Streaks, so a shaft is several beams of light rather
            // than one clean wedge - which is the tell of the cheap
            // version of this effect.
            float streak = 0.62f + 0.38f *
                           (Mathf.Sin(u * 11f + 1.7f) * 0.5f + 0.5f);

            float a = across * along * streak;

            px[y * w + x] = new Color(1f, 0.96f, 0.84f, Mathf.Clamp01(a));
        }

        return jpRayTex = JpVfxTexture(px, w, h);
    }

    private static void JpGodRays(Transform parent)
    {
        Texture2D tex = JpRayTexture();

        // Where the light comes FROM: the sun's own axis, flipped.
        // The sun is a child of the root and the root does not rotate,
        // so this is a world direction as well as a local one.
        jpToSun = -(Quaternion.Euler(32f, 148f, 0f) * Vector3.forward);

        // x, z, length, width. The shaft is hung from where it LANDS:
        // the bottom of the beam sits just above the grass and the top
        // leans back along the sun's own axis, which at fifty metres
        // puts the bright end about thirty metres up - in the canopy,
        // which is where the light is actually coming through.
        float[,] rays =
        {
            { -16f,  12f, 54f, 13f },
            {   9f,  -6f, 58f, 17f },
            {  24f,  34f, 50f, 11f },
            { -30f,  46f, 56f, 15f },
            {   2f,  62f, 58f, 18f },
            {  17f,  88f, 52f, 12f },
            { -21f, 104f, 56f, 16f },
            {   7f, 126f, 50f, 12f },
            {  36f, -28f, 56f, 14f },
            { -44f, -52f, 54f, 13f },
        };

        for (int i = 0; i < rays.GetLength(0); i++)
        {
            float x   = rays[i, 0];
            float z   = rays[i, 1];
            float len = rays[i, 2];
            float wid = rays[i, 3];

            Material mat = JpAirMaterial(tex, new Color(1f, 0.96f, 0.84f, 0.5f), true);

            if (mat == null)
                return;

            // The bright end of the texture is its top, so the top has
            // to point at the sun - and the beam starts where it hits
            // the ground and leans back from there.
            Vector3 at = new Vector3(x, JpHeight(x, z) + 1.2f, z)
                         + jpToSun * (len * 0.5f);

            // A sane facing for the frame before the loop gets to it.
            Vector3 across = Vector3.Cross(jpToSun, Vector3.up);

            if (across.sqrMagnitude < 0.0001f)
                across = Vector3.right;

            GameObject go = JpAirQuad(parent, "RIFTIX_JpGodRay", at,
                    new Vector3(wid, len, 1f),
                    Quaternion.LookRotation(across.normalized, jpToSun), mat);

            jpRays.Add(new JpAirform
            {
                Form   = go.transform,
                Mat    = mat,
                Origin = at,
                Phase  = i * 1.73f,
                Speed  = 0.26f + (i % 3) * 0.07f,
                Amp    = 0f,
                Alpha  = 0.5f,
            });
        }
    }

    // ------------------------------------------------------------------
    // MIST
    //
    // Six banks standing in the low ground: over the lagoon where the
    // water is coldest, in the hollows, and one across the far end of
    // the avenue so the road disappears into haze the way it does in
    // every wide shot of the island. Each one faces you as you move,
    // which is the only way a flat quad survives being walked up to.
    // ------------------------------------------------------------------

    private static Texture2D jpMistTex;

    private static Texture2D JpMistTexture()
    {
        if (jpMistTex != null)
            return jpMistTex;

        const int w = 128;
        const int h = 64;

        Color[] px = new Color[w * h];

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float u = ((x + 0.5f) / w) * 2f - 1f;
            float v = ((y + 0.5f) / h) * 2f - 1f;

            // Elliptical, pushed well inside the quad so there is no
            // straight edge anywhere to find.
            float r = Mathf.Sqrt(u * u + v * v * 1.45f);
            float a = Mathf.Clamp01(1f - r);
            a = a * a * (3f - 2f * a);

            // Broken up, so it is weather and not a disc.
            float n = JpFbmTile(x / (float)w * 5f, y / (float)h * 3f, 3, 5) * 0.5f + 0.5f;
            a *= 0.5f + 0.7f * n;

            px[y * w + x] = new Color(0.94f, 0.98f, 0.95f, Mathf.Clamp01(a));
        }

        return jpMistTex = JpVfxTexture(px, w, h);
    }

    private static void JpMist(Transform parent)
    {
        Texture2D tex = JpMistTexture();

        // x, z, width, height, alpha
        float[,] banks =
        {
            {  74f, -62f, 76f, 15f, 0.30f },   // the lagoon
            {  44f, -38f, 46f, 11f, 0.24f },
            { 106f, -86f, 44f, 11f, 0.24f },
            { -92f,  22f, 54f, 13f, 0.22f },
            {   4f, 168f, 62f, 14f, 0.24f },   // the far end of the avenue
            { -34f, 108f, 44f, 10f, 0.20f },
        };

        for (int i = 0; i < banks.GetLength(0); i++)
        {
            float x     = banks[i, 0];
            float z     = banks[i, 1];
            float wide  = banks[i, 2];
            float tall  = banks[i, 3];
            float alpha = banks[i, 4];

            float ground = JpHeight(x, z);

            Material mat = JpAirMaterial(tex, new Color(0.94f, 0.98f, 0.95f, alpha), false);

            if (mat == null)
                return;

            Vector3 at = new Vector3(x, ground + tall * 0.42f, z);

            GameObject go = JpAirQuad(parent, "RIFTIX_JpMist", at,
                    new Vector3(wide, tall, 1f), Quaternion.identity, mat);

            jpMists.Add(new JpAirform
            {
                Form   = go.transform,
                Mat    = mat,
                Origin = at,
                Phase  = i * 2.4f,
                Speed  = 0.035f + (i % 3) * 0.012f,
                Amp    = 7f + (i % 4) * 3f,
                Alpha  = alpha,
            });
        }
    }

    // ------------------------------------------------------------------
    // LEAVES, SPARKS AND A SKY IN THE WATER
    // ------------------------------------------------------------------

    private static Texture2D jpLeafSprite;

    // A soft lozenge: at fifteen centimetres and forty metres a leaf
    // is a moving speck, and a speck with a hard edge reads as a pixel.
    private static Texture2D JpLeafSprite()
    {
        if (jpLeafSprite != null)
            return jpLeafSprite;

        const int n = 48;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = ((x + 0.5f) / n) * 2f - 1f;
            float v = ((y + 0.5f) / n) * 2f - 1f;

            // Pinched at both ends: a leaf, not a dot.
            float r = Mathf.Sqrt(u * u * 1.9f + v * v * 0.62f);
            float a = Mathf.Clamp01(1f - r);
            a = a * a * (3f - 2f * a);

            // The midrib, which is what makes it read as foliage.
            a *= 0.78f + 0.22f * Mathf.Clamp01(1f - Mathf.Abs(u) * 5f);

            px[y * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
        }

        return jpLeafSprite = JpVfxTexture(px, n, n);
    }

    private static void JpLeaves(Transform parent)
    {
        try
        {
            GameObject go = new GameObject("RIFTIX_JpLeaves");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 18f, 40f);

            ParticleSystem ps = go.AddComponent<ParticleSystem>();

            ParticleSystem.MainModule main = ps.main;
            main.loop                = true;
            main.playOnAwake         = true;
            main.duration            = 9f;
            main.startLifetime       = new ParticleSystem.MinMaxCurve(6f, 10f);
            main.startSpeed          = new ParticleSystem.MinMaxCurve(0.30f, 0.95f);
            main.startSize           = new ParticleSystem.MinMaxCurve(0.10f, 0.26f);
            main.startRotation       = new ParticleSystem.MinMaxCurve(0f, 360f);
            main.startColor          = new Color(0.55f, 0.62f, 0.28f, 0.92f);
            main.maxParticles        = 320;
            main.simulationSpace     = ParticleSystemSimulationSpace.World;
            // A real leaf takes eight seconds to come twenty metres:
            // heavier than a mote, far lighter than a stone. Anything
            // much above this and they are through the floor before
            // they have finished falling.
            main.gravityModifier     = 0.06f;
            main.scalingMode         = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode         = ParticleSystemCullingMode.AlwaysSimulate;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(26f);

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale     = new Vector3(170f, 12f, 170f);

            ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space   = ParticleSystemSimulationSpace.World;
            vel.x       = new ParticleSystem.MinMaxCurve(-0.55f, 0.55f);
            vel.y       = new ParticleSystem.MinMaxCurve(-0.30f, -0.08f);
            vel.z       = new ParticleSystem.MinMaxCurve(-0.55f, 0.55f);

            ParticleSystem.NoiseModule noise = ps.noise;
            noise.enabled    = true;
            noise.strength   = 1.5f;
            noise.frequency  = 0.55f;
            noise.scrollSpeed = 0.7f;

            // Tumbling. A leaf that falls without turning is a piece
            // of confetti; one that turns is foliage.
            ParticleSystem.RotationOverLifetimeModule spin = ps.rotationOverLifetime;
            spin.enabled = true;
            spin.z       = new ParticleSystem.MinMaxCurve(-170f, 170f);

            // Leaves go gold before they fall.
            ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
            col.enabled = true;

            Gradient leaves = new Gradient();
            leaves.SetKeys(
                    new GradientColorKey[]
                    {
                        new GradientColorKey(new Color(0.48f, 0.60f, 0.24f), 0f),
                        new GradientColorKey(new Color(0.72f, 0.66f, 0.26f), 0.55f),
                        new GradientColorKey(new Color(0.62f, 0.42f, 0.18f), 1f),
                    },
                    new GradientAlphaKey[]
                    {
                        new GradientAlphaKey(0f,   0f),
                        new GradientAlphaKey(0.95f, 0.14f),
                        new GradientAlphaKey(0.90f, 0.72f),
                        new GradientAlphaKey(0f,   1f),
                    });

            col.color = new ParticleSystem.MinMaxGradient(leaves);

            Material mat = JpParticleMaterial(JpLeafSprite(), Color.white, false);

            if (mat != null)
            {
                ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();

                if (renderer != null)
                {
                    renderer.material   = mat;
                    renderer.renderMode = ParticleSystemRenderMode.Billboard;

                    RiftixMaterialCleaner cleaner =
                            renderer.GetComponent<RiftixMaterialCleaner>();

                    if (cleaner == null)
                        cleaner = renderer.gameObject.AddComponent<RiftixMaterialCleaner>();

                    cleaner.Track(mat);
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[RIFTIX] falling leaves failed: {e.Message}");
        }
    }

    // Sparks coming off the two gate torches. They rise because the
    // air above a flame is hot, and they die before they have gone
    // three metres - which is the whole reason a fire at night reads
    // as a fire and not as a lamp.
    private static void JpEmbers(Transform parent)
    {
        const float gz = 140f;

        for (int side = -1; side <= 1; side += 2)
        {
            try
            {
                float px = side * 7.6f;
                float py = JpHeight(px, gz) + 19.4f;

                GameObject go = new GameObject("RIFTIX_JpEmbers");
                go.transform.SetParent(parent, false);
                go.transform.localPosition = new Vector3(px, py, gz);

                ParticleSystem ps = go.AddComponent<ParticleSystem>();

                ParticleSystem.MainModule main = ps.main;
                main.loop                = true;
                main.playOnAwake         = true;
                main.duration            = 2.4f;
                main.startLifetime       = new ParticleSystem.MinMaxCurve(0.6f, 1.5f);
                main.startSpeed          = new ParticleSystem.MinMaxCurve(0.7f, 1.9f);
                main.startSize           = new ParticleSystem.MinMaxCurve(0.05f, 0.15f);
                main.startColor          = new Color(1f, 0.72f, 0.30f, 0.95f);
                main.maxParticles        = 70;
                main.simulationSpace     = ParticleSystemSimulationSpace.World;
                main.gravityModifier     = -0.08f;
                main.scalingMode         = ParticleSystemScalingMode.Hierarchy;
                main.cullingMode         = ParticleSystemCullingMode.AlwaysSimulate;

                ParticleSystem.EmissionModule emission = ps.emission;
                emission.rateOverTime = new ParticleSystem.MinMaxCurve(16f);

                ParticleSystem.ShapeModule shape = ps.shape;
                shape.enabled   = true;
                shape.shapeType = ParticleSystemShapeType.Cone;
                shape.angle     = 22f;
                shape.radius    = 0.16f;

                ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
                vel.enabled = true;
                vel.space   = ParticleSystemSimulationSpace.World;
                vel.x       = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f);
                vel.y       = new ParticleSystem.MinMaxCurve(0.5f, 1.5f);
                vel.z       = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f);

                ParticleSystem.NoiseModule noise = ps.noise;
                noise.enabled    = true;
                noise.strength   = 0.6f;
                noise.frequency  = 1.4f;
                noise.scrollSpeed = 1.2f;

                ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
                col.enabled = true;

                Gradient ember = new Gradient();
                ember.SetKeys(
                        new GradientColorKey[]
                        {
                            new GradientColorKey(new Color(1f, 0.92f, 0.55f), 0f),
                            new GradientColorKey(new Color(1f, 0.50f, 0.14f), 0.5f),
                            new GradientColorKey(new Color(0.70f, 0.15f, 0.05f), 1f),
                        },
                        new GradientAlphaKey[]
                        {
                            new GradientAlphaKey(1f,   0f),
                            new GradientAlphaKey(0.85f, 0.45f),
                            new GradientAlphaKey(0f,   1f),
                        });

                col.color = new ParticleSystem.MinMaxGradient(ember);

                Material mat = JpParticleMaterial(JpLeafSprite(),
                        new Color(1f, 0.80f, 0.42f), true);

                if (mat != null)
                {
                    ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();

                    if (renderer != null)
                    {
                        renderer.material   = mat;
                        renderer.renderMode = ParticleSystemRenderMode.Billboard;

                        RiftixMaterialCleaner cleaner =
                                renderer.GetComponent<RiftixMaterialCleaner>();

                        if (cleaner == null)
                            cleaner = renderer.gameObject.AddComponent<RiftixMaterialCleaner>();

                        cleaner.Track(mat);
                    }
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[RIFTIX] torch embers failed: {e.Message}");
            }
        }
    }

    // The lagoon is the one surface in the park smooth enough to show
    // a reflection, and a smooth surface with no probe in range samples
    // a default cubemap - which is to say nothing at all. One realtime
    // probe over the water, rendered a couple of frames after the park
    // has finished standing up, and the lake gets a sky.
    private static void JpReflectionProbe(Transform parent)
    {
        try
        {
            GameObject go = new GameObject("RIFTIX_JpReflection");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(74f, 8f, -62f);

            ReflectionProbe probe = go.AddComponent<ReflectionProbe>();
            probe.mode            = UnityEngine.Rendering.ReflectionProbeMode.Realtime;
            probe.refreshMode     = UnityEngine.Rendering.ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode =
                    UnityEngine.Rendering.ReflectionProbeTimeSlicingMode.AllFacesAtOnce;
            probe.boxProjection   = true;
            probe.size            = new Vector3(460f, 140f, 460f);
            probe.center          = Vector3.zero;
            probe.resolution      = 128;
            probe.importance      = 1;
            probe.intensity       = 1f;
            probe.clearFlags      = UnityEngine.Rendering.ReflectionProbeClearFlags.Skybox;
            probe.backgroundColor = new Color(0.48f, 0.58f, 0.52f);

            if (CoroutineManager.Instance != null)
                CoroutineManager.Instance.StartCoroutine(JpRenderProbe(probe));
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[RIFTIX] reflection probe failed: {e.Message}");
        }
    }

    private static IEnumerator JpRenderProbe(ReflectionProbe probe)
    {
        // Two frames: one for the build to finish, one for the first
        // frame of the park to actually be drawn before it is baked.
        yield return null;
        yield return null;

        try
        {
            if (probe != null)
                probe.RenderProbe();
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[RIFTIX] reflection probe render failed: {e.Message}");
        }
    }

    // ------------------------------------------------------------------
    // THE AIR LOOP
    //
    // Rays turn about the light to keep their broad face to you; mist
    // drifts on its own slow clock and breathes in and out. Both are
    // children of the root, so this dies with the park - and the lists
    // are emptied on the way out so a rebuild does not start life
    // holding a hundred dead transforms.
    // ------------------------------------------------------------------

    private static IEnumerator JpAirLoop()
    {
        int gen = jpAirGen;

        while (jpMap != null && gen == jpAirGen)
        {
            float t = Time.time;
            Camera cam = Camera.main;

            for (int i = 0; i < jpRays.Count; i++)
            {
                JpAirform ray = jpRays[i];

                if (ray.Form == null)
                    continue;

                if (cam != null)
                {
                    Vector3 toCam = cam.transform.position - ray.Form.position;

                    // The component of the view direction across the
                    // light: rotate about the shaft, never about the
                    // camera, or the beam would swing off its own axis.
                    Vector3 across = toCam - jpToSun * Vector3.Dot(toCam, jpToSun);

                    if (across.sqrMagnitude > 0.0004f)
                        ray.Form.rotation =
                                Quaternion.LookRotation(across.normalized, jpToSun);
                }

                if (ray.Mat != null && ray.Mat.HasProperty("_BaseColor"))
                {
                    // The canopy moves, so the light through it has to
                    // move too - a shaft that never changes reads as a
                    // decal stuck to the world.
                    float breath = 0.58f
                                   + 0.30f * (Mathf.Sin(t * ray.Speed + ray.Phase) * 0.5f + 0.5f)
                                   + 0.12f * Mathf.Sin(t * (ray.Speed * 3.7f) + ray.Phase * 2.1f);

                    ray.Mat.SetColor("_BaseColor",
                            new Color(1f, 0.96f, 0.84f, Mathf.Clamp01(breath) * ray.Alpha));
                }
            }

            for (int i = 0; i < jpMists.Count; i++)
            {
                JpAirform bank = jpMists[i];

                if (bank.Form == null)
                    continue;

                if (cam != null)
                {
                    Vector3 toCam = cam.transform.position - bank.Origin;
                    toCam.y = 0f;

                    if (toCam.sqrMagnitude > 0.01f)
                        bank.Form.rotation =
                                Quaternion.LookRotation(toCam.normalized, Vector3.up);
                }

                // A bank of mist does not sit still: it crawls, and it
                // thickens and thins with the air moving through it.
                float drift = t * bank.Speed * 6.28f;

                bank.Form.localPosition = bank.Origin + new Vector3(
                        Mathf.Sin(drift + bank.Phase) * bank.Amp,
                        Mathf.Sin(t * 0.19f + bank.Phase) * 0.55f,
                        Mathf.Cos(drift * 0.77f + bank.Phase) * bank.Amp * 0.6f);

                if (bank.Mat != null && bank.Mat.HasProperty("_BaseColor"))
                {
                    float thick = 0.66f + 0.34f *
                                  (Mathf.Sin(t * 0.17f + bank.Phase) * 0.5f + 0.5f);

                    bank.Mat.SetColor("_BaseColor",
                            new Color(0.94f, 0.98f, 0.95f, bank.Alpha * thick));
                }
            }

            yield return null;
        }

        // Empty the lists only if they are still OURS: a loop that was
        // retired by a rebuild must not reach into the next park's
        // shafts and wipe them on its way out.
        if (gen == jpAirGen)
        {
            jpRays.Clear();
            jpMists.Clear();
        }
    }
}
