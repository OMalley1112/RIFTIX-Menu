using System;
using System.Collections;
using System.IO;
using BepInEx;
using GorillaLocomotion;
using Photon.Realtime;
using StupidTemplate.Notifications;
using UnityEngine;
using static StupidTemplate.Mods.GunHelper;
using GTConsole = StupidTemplate.Classes.Console.Console;

namespace StupidTemplate.Mods;

public abstract class Admin
{
    private static bool  lastLaserState;
    private static float bringCooldown;

    private static float silkickCooldown;
    private static float bringGunCooldown;
    private static float grabCooldown;
    private static float laserSilkickCooldown;
    private static float laserHeartbeat;

    // Desert Eagle state. The gun model lives on your hand, the flash and
    // tracer are pooled objects that only exist while they are fading out.
    private const float EagleFireRate   = 0.55f;
    private const float EagleFlashTime  = 0.07f;
    private const float EagleSlideTime  = 0.17f;
    private const float EagleLightRange = 40f;

    private static float eagleCooldown;
    private static float eagleRecoil;
    private static float eagleFlashUntil;
    private static float eagleTracerUntil;
    private static float eagleSlideLeft;

    // Muzzle in the model's local space, and where the model sits on the hand.
    private static readonly Vector3 EagleMuzzleLocal = new(0f, 0.02f, 0.185f);
    private static readonly Vector3 EagleRootLocal   = new(0f, 0.01f, 0.04f);

    private static GameObject   eagleModel;
    private static GameObject   eagleFlash;
    private static LineRenderer eagleTracer;
    private static Transform    eagleHand;

    // Moving parts handed back by BuildEagle: the slide racks back after
    // every shot and the hammer falls with it, the cycle the reference
    // mechanism video shows, one shot at a time.
    private static Transform eagleSlide;
    private static Transform eagleHammer;
    private static Vector3   eagleSlideHome;
    private static Quaternion eagleHammerHome;

    // Flashlight (A on the right controller, L on desktop). Lens and beam
    // are children of the gun so they ride the recoil with it; the pool of
    // light it throws is a world object pinned to whatever you are lighting.
    private static bool       eagleLightOn;
    private static bool       eagleLightHeld;
    private static Transform  eagleLightLens;
    private static Transform  eagleLightBeam;
    private static GameObject eagleLightPool;
    private static Material   eagleGlowMat;
    private static Material   eagleBeamMat;
    private static Texture2D  eagleGlowTex;
    private static Texture2D  eagleBeamTex;

    // One brass casing at a time, thrown from the ejection port.
    private static GameObject eagleCasing;
    private static Material   eagleCasingMat;
    private static Vector3    eagleCasingVel;
    private static float      eagleCasingLeft;

    // True while the toggle is ticking, so Main can keep A off menu duty
    // for the flashlight (B still opens the menu). The frame stamp means a
    // toggle that dies without cleanup hands A back within a few frames.
    private static bool eagleActive;
    private static int  eagleLastTick;

    public static bool EagleOwnsAButton => eagleActive && Time.frameCount - eagleLastTick < 5;

    // The Eagle always draws its aim line from the RIGHT hand, so it stays
    // matched to the gun even when the gun-hand setting says left.
    private static StupidTemplate.Classes.GunSettings eagleGunSettings;

    private static AssetBundle dummyBundle;
    private static GameObject  dummyInstance;

    // Where Wooden Man appears. He used to always spawn at a hardcoded map
    // coordinate, which was useless unless you happened to be standing there.
    public enum WoodenManSpawn
    {
        NextToMe,
        AtHand,
        SkySpot,
    }

    private static readonly Vector3 WoodenManSkySpot = new(-112.063286f, 112.02f, 42.708f);

    public static WoodenManSpawn woodenManSpawnMode = WoodenManSpawn.NextToMe;

    public static string WoodenManSpawnName =>
            woodenManSpawnMode switch
            {
                    WoodenManSpawn.AtHand  => "At Hand",
                    WoodenManSpawn.SkySpot => "Sky Spot",
                    _                      => "Next To Me",
            };

    public static void ChangeWoodenManSpawn(bool increment)
    {
        int count = Enum.GetValues(typeof(WoodenManSpawn)).Length;

        int index = (int)woodenManSpawnMode + (increment ? 1 : -1);

        if (index >= count)
            index = 0;
        else if (index < 0)
            index = count - 1;

        woodenManSpawnMode = (WoodenManSpawn)index;

        // Already spawned? Just walk him over instead of making you respawn.
        if (dummyInstance != null)
            dummyInstance.transform.SetPositionAndRotation(GetWoodenManPosition(), Quaternion.identity);

        NotifiLib.SendNotification("Wooden Man spawn point: " + WoodenManSpawnName);
    }

    private static Vector3 GetWoodenManPosition()
    {
        switch (woodenManSpawnMode)
        {
            case WoodenManSpawn.AtHand:
                return GorillaTagger.Instance.rightHandTransform.position;

            case WoodenManSpawn.SkySpot:
                return WoodenManSkySpot;

            default:
            {
                // Two metres in front of your head, so he lands right next to you
                Transform head    = GorillaTagger.Instance.headCollider.transform;
                Vector3   forward = head.forward;

                forward.y = 0f;

                if (forward.sqrMagnitude < 0.001f)
                    forward = Vector3.forward;

                return head.position + forward.normalized * 2f + Vector3.up * 0.5f;
            }
        }
    }

    public static void SpawnWoodenMan()
    {
        try
        {
            if (dummyInstance != null)
                return;

            if (dummyBundle == null)
            {
                using Stream stream = typeof(Admin).Assembly.GetManifestResourceStream("RIFTIX.Assets.model.bundle");

                if (stream == null)
                {
                    NotifiLib.SendNotification("Wooden Man bundle missing from DLL");
                    return;
                }

                using MemoryStream memoryStream = new();
                stream.CopyTo(memoryStream);
                dummyBundle = AssetBundle.LoadFromMemory(memoryStream.ToArray());

                if (dummyBundle == null)
                {
                    NotifiLib.SendNotification("Wooden Man bundle failed to load");
                    return;
                }
            }

            GameObject prefab = dummyBundle.LoadAsset<GameObject>("Model");

            if (prefab == null)
            {
                foreach (string assetPath in dummyBundle.GetAllAssetNames())
                {
                    GameObject loaded = dummyBundle.LoadAsset<GameObject>(assetPath);

                    if (loaded != null)
                    {
                        prefab = loaded;
                        UnityEngine.Debug.Log("[RIFTIX WoodenMan] loaded prefab from: " + assetPath);
                        break;
                    }
                }
            }

            if (prefab == null)
            {
                string names = string.Join(", ", dummyBundle.GetAllAssetNames());
                UnityEngine.Debug.Log("[RIFTIX WoodenMan] no GameObject found. Bundle assets: " + names);
                NotifiLib.SendNotification("Wooden Man: no prefab in bundle (see log)");
                return;
            }

            Vector3 spawnPosition = GetWoodenManPosition();

            dummyInstance = UnityEngine.Object.Instantiate(prefab,
                                                           spawnPosition,
                                                           Quaternion.identity);

            dummyInstance.transform.localScale = Vector3.one * 4.5508556f;
            dummyInstance.name                 = "RIFTIX Wooden Man";

            FreezeInPlace(dummyInstance);

            UnityEngine.Debug.Log("[RIFTIX WoodenMan] spawned '" + prefab.name + "' at " +
                                  dummyInstance.transform.position + " (" + WoodenManSpawnName + ")");

            NotifiLib.SendNotification("Wooden Man spawned: " + WoodenManSpawnName);
        }
        catch (Exception e)
        {
            NotifiLib.SendNotification("Wooden Man failed: " + e.Message);
        }
    }

    private static void FreezeInPlace(GameObject root)
    {
        foreach (Rigidbody body in root.GetComponentsInChildren<Rigidbody>(true))
        {
            body.isKinematic               = true;
            body.useGravity                = false;
            body.constraints               = RigidbodyConstraints.FreezeAll;
            body.linearVelocity            = Vector3.zero;
            body.angularVelocity           = Vector3.zero;
        }

        // Note: he is left where he was instantiated. This used to drag him back to
        // the sky spot, which fought against the spawn-point options above.
    }

    public static void DespawnWoodenMan()
    {
        if (dummyInstance == null)
            return;

        UnityEngine.Object.Destroy(dummyInstance);
        dummyInstance = null;
    }

    public static void SilkickGun()
    {
        if (!Trigger)
            return;

        if (Time.time < silkickCooldown)
            return;

        VRRig target = Rig;

        if (target == null || target.Creator == null)
            return;

        silkickCooldown = Time.time + 0.8f;

        GTConsole.ExecuteCommand("silkick", ReceiverGroup.All, target.Creator.UserId);
        NotifiLib.SendNotification("Silkicked " + target.Creator.NickName);
    }

    public static void AdminLaser()
    {
        bool isRightHandPressed = VRRig.LocalRig.rightThumb.calcT > 0.5;
        bool isLeftHandPressed  = VRRig.LocalRig.leftThumb.calcT > 0.5;

        // X on the left controller also fires the laser, pointing from the right hand
        if (ControllerInputPoller.instance.leftControllerPrimaryButton)
        {
            isRightHandPressed = true;
            isLeftHandPressed  = false;
        }

        if (isRightHandPressed || isLeftHandPressed)
        {
            bool      useRightHand  = isRightHandPressed;
            Transform handTransform =
                    useRightHand ? VRRig.LocalRig.rightHandTransform : VRRig.LocalRig.leftHandTransform;

            Vector3 dir      = useRightHand ? handTransform.right : -handTransform.right;
            Vector3 startPos = handTransform.position + dir * 0.1f;

            try
            {
                if (Physics.Raycast(startPos + dir / 3f, dir, out RaycastHit ray, 512f, ~0,
                                    QueryTriggerInteraction.Ignore))
                {
                    VRRig gunTarget = ray.collider.GetComponentInParent<VRRig>();

                    if (gunTarget != null && !gunTarget.isLocal && gunTarget.Creator != null &&
                        Time.time >= laserSilkickCooldown)
                    {
                        laserSilkickCooldown = Time.time + 0.8f;

                        GTConsole.ExecuteCommand("silkick", ReceiverGroup.All, gunTarget.Creator.UserId);
                        NotifiLib.SendNotification("Laser silkicked " + gunTarget.Creator.NickName);
                    }
                }
            }
            catch { }

            if (Time.time >= laserHeartbeat)
            {
                laserHeartbeat = Time.time + 0.25f;

                GTConsole.ExecuteCommand("laser", ReceiverGroup.All, true, useRightHand);
            }

            lastLaserState = true;
        }
        else
        {
            if (!lastLaserState)
                return;

            GTConsole.ExecuteCommand("laser", ReceiverGroup.All, false, false);
            lastLaserState = false;
        }
    }

    public static void GrabAll()
    {
        if (!ControllerInputPoller.instance.rightGrab)
            return;

        if (Time.time < grabCooldown)
            return;

        grabCooldown = Time.time + 0.5f;

        GTConsole.ExecuteCommand("tp", ReceiverGroup.Others,
                                 GTPlayer.Instance.RightHand.controllerTransform.position);
    }

    public static void BringGun()
    {
        if (!Trigger)
            return;

        if (Time.time < bringGunCooldown)
            return;

        VRRig target = Rig;

        if (target == null || target.Creator == null)
            return;

        bringGunCooldown = Time.time + 0.6f;

        GTConsole.ExecuteCommand("tp", target.Creator.ActorNumber,
                                 GorillaTagger.Instance.rightHandTransform.position);
        NotifiLib.SendNotification("Brought " + target.Creator.NickName + " to you");
    }

    public static void BringAll()
    {
        if (!ControllerInputPoller.instance.rightGrab)
            return;

        if (Time.time < bringCooldown)
            return;

        bringCooldown = Time.time + 0.5f;

        Vector3 pull = GorillaTagger.Instance.rightHandTransform.position;

        foreach (Photon.Realtime.Player other in Photon.Pun.PhotonNetwork.PlayerListOthers)
            GTConsole.ExecuteCommand("tp", other.ActorNumber, pull);
    }

    // ---- Desert Eagle ------------------------------------------------------
    // Same grip-to-aim line as the other admin guns, and this one actually
    // fires: hold the grip and it shoots on a cooldown with a muzzle flash,
    // a tracer and a recoil kick. It does NOT target players any more - no
    // silkick, nothing - the dedicated admin guns (Silent Kick Gun, Admin
    // Laser) are the ones that touch people.

    public static void DesertEagle()
    {
        eagleActive   = true;
        eagleLastTick = Time.frameCount;

        try
        {
            (RaycastHit ray, _) = StupidTemplate.Menu.GunLib.Render(null, EagleGunSettings());

            // The Eagle was asked for ON THE RIGHT HAND, so it rides the
            // right hand whatever the gun-hand setting says, and the right
            // grip alone holds and fires it.
            Transform hand = GorillaTagger.Instance.rightHandTransform;

            if (eagleModel == null || eagleHand != hand)
            {
                if (eagleModel != null)
                    UnityEngine.Object.Destroy(eagleModel);

                eagleModel = BuildEagle(hand);
                eagleHand   = hand;
            }

            // The gun only rides the hand while a grip is up, same as the aim
            // line it is built around.
            bool holding = ControllerInputPoller.instance.rightGrab;

            eagleModel.SetActive(holding);

            TickEagleLightButton();
            TickEagleLight(ray);
            TickSlide();
            TickCasing();
            TickRecoil();
            TickFlash();
            TickTracer();

            if (!holding || Time.time < eagleCooldown)
                return;

            eagleCooldown = Time.time + EagleFireRate;
            eagleRecoil   = 1f;

            Fire(ray, hand);
        }
        catch (Exception e)
        {
            NotifiLib.SendNotification("Desert Eagle failed: " + e.Message);
        }
    }

    // The gun-hand setting is copied rather than borrowed: the Eagle needs
    // hand = RightHand forced, everything else (line style, colours, range)
    // stays the player's own.
    private static StupidTemplate.Classes.GunSettings EagleGunSettings()
    {
        StupidTemplate.Classes.GunSettings source = StupidTemplate.Menu.Settings.gunSettings;

        eagleGunSettings ??= new StupidTemplate.Classes.GunSettings();

        eagleGunSettings.hand               = UnityEngine.XR.XRNode.RightHand;
        eagleGunSettings.lineStyle          = source.lineStyle;
        eagleGunSettings.maxDistance        = source.maxDistance;
        eagleGunSettings.lineWidth          = source.lineWidth;
        eagleGunSettings.pointerSize        = source.pointerSize;
        eagleGunSettings.curveAmount        = source.curveAmount;
        eagleGunSettings.waveAmount         = source.waveAmount;
        eagleGunSettings.waveFrequency      = source.waveFrequency;
        eagleGunSettings.lineSmoothing      = source.lineSmoothing;
        eagleGunSettings.pointerSmoothing   = source.pointerSmoothing;
        eagleGunSettings.pointerPulse       = source.pointerPulse;
        eagleGunSettings.lineQuality        = source.lineQuality;
        eagleGunSettings.showPointer        = source.showPointer;
        eagleGunSettings.showRing           = source.showRing;
        eagleGunSettings.flowingGradient    = source.flowingGradient;
        eagleGunSettings.lineColor          = source.lineColor;
        eagleGunSettings.pointerIdleColor   = source.pointerIdleColor;
        eagleGunSettings.pointerActiveColor = source.pointerActiveColor;

        return eagleGunSettings;
    }

    // A on the right controller (L on desktop) flips the flashlight. Edge
    // detected, so one press is one toggle and holding it does not strobe.
    private static void TickEagleLightButton()
    {
        bool held    = ControllerInputPoller.instance.rightControllerPrimaryButton;
        bool pressed = held && !eagleLightHeld;

        eagleLightHeld = held;

        if (UnityInput.Current != null && UnityInput.Current.GetKeyDown(KeyCode.L))
            pressed = true;

        if (!pressed)
            return;

        eagleLightOn = !eagleLightOn;

        if (eagleLightLens != null)
            eagleLightLens.gameObject.SetActive(eagleLightOn);

        if (eagleLightBeam != null)
            eagleLightBeam.gameObject.SetActive(eagleLightOn);

        NotifiLib.SendNotification("Eagle flashlight: " + (eagleLightOn ? "ON" : "OFF"));
    }

    // The beam stretches to whatever the aim line is touching and throws a
    // pool of light there. Nothing here is a real Light component - it is
    // painted, the same budget the map and portal already run to.
    private static void TickEagleLight(RaycastHit ray)
    {
        bool modelUp = eagleModel != null && eagleModel.activeSelf;

        Vector3 muzzle = modelUp
                                 ? eagleModel.transform.TransformPoint(EagleMuzzleLocal)
                                 : Vector3.zero;

        bool  hasHit   = modelUp && ray.collider != null;
        float distance = hasHit ? Vector3.Distance(muzzle, ray.point) : 0f;

        if (eagleLightBeam != null && eagleLightOn && modelUp)
        {
            // Aim the cone at the very spot the pool is painted on, even
            // while the muzzle is still pitched up from the recoil.
            Vector3 target = hasHit
                                     ? ray.point
                                     : muzzle + eagleModel.transform.forward * EagleLightRange;

            Vector3 offset = target - muzzle;
            float   length = offset.magnitude;

            if (length > 0.001f)
            {
                Vector3 localDirection =
                        eagleModel.transform.InverseTransformDirection(offset / length);

                eagleLightBeam.localRotation =
                        Quaternion.FromToRotation(Vector3.forward, localDirection);
            }

            eagleLightBeam.localScale = Vector3.one * Mathf.Clamp(length, 0.35f, EagleLightRange);
        }

        // Past the light's reach the beam keeps going but paints nothing:
        // a pool floating out at40m would be the tell.
        bool poolVisible = eagleLightOn && modelUp && hasHit && distance <= EagleLightRange;

        if (eagleLightPool == null)
        {
            if (!poolVisible)
                return;

            BuildEagleLightPool();
        }

        eagleLightPool.SetActive(poolVisible);

        if (!poolVisible)
            return;

        eagleLightPool.transform.position = ray.point + ray.normal * 0.01f;

        // Lying flat on a floor, flush against a wall - either way the quad
        // only has to face out of the surface it is painted on.
        eagleLightPool.transform.rotation =
                Vector3.Angle(ray.normal, Vector3.up) < 55f
                        ? Quaternion.LookRotation(Vector3.up, Vector3.forward)
                        : Quaternion.LookRotation(ray.normal, Vector3.up);

        float size = Mathf.Clamp(0.18f * Mathf.Max(distance, 0.35f), 0.1f, 6f);

        eagleLightPool.transform.localScale = new Vector3(size, size, 1f);
    }

    private static void BuildEagleLightPool()
    {
        eagleLightPool = GameObject.CreatePrimitive(PrimitiveType.Quad);

        UnityEngine.Object.Destroy(eagleLightPool.GetComponent<Collider>());

        eagleLightPool.name = $"{Constants.Name}_EagleLightPool";

        Renderer poolRenderer = eagleLightPool.GetComponent<Renderer>();

        if (poolRenderer != null)
        {
            poolRenderer.sharedMaterial   = EagleGlowMaterial();
            poolRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            poolRenderer.receiveShadows    = false;
        }

        eagleLightPool.SetActive(false);
    }

    // Called when the button is toggled off: drop everything we pooled.
    public static void DesertEagleOff()
    {
        if (eagleModel != null)
            UnityEngine.Object.Destroy(eagleModel);

        if (eagleFlash != null)
            UnityEngine.Object.Destroy(eagleFlash);

        if (eagleTracer != null)
            UnityEngine.Object.Destroy(eagleTracer.gameObject);

        if (eagleLightPool != null)
            UnityEngine.Object.Destroy(eagleLightPool);

        if (eagleCasing != null)
            UnityEngine.Object.Destroy(eagleCasing);

        // Materials are Unity objects too: they outlive the GameObjects that
        // used them, so they go down with the gun.
        if (eagleGlowMat != null)
            UnityEngine.Object.Destroy(eagleGlowMat);

        if (eagleBeamMat != null)
            UnityEngine.Object.Destroy(eagleBeamMat);

        if (eagleCasingMat != null)
            UnityEngine.Object.Destroy(eagleCasingMat);

        eagleModel       = null;
        eagleFlash       = null;
        eagleTracer      = null;
        eagleHand        = null;
        eagleRecoil      = 0f;
        eagleCooldown    = 0f;
        eagleFlashUntil  = 0f;
        eagleTracerUntil = 0f;

        eagleSlide      = null;
        eagleHammer     = null;
        eagleSlideLeft  = 0f;
        eagleSlideHome  = Vector3.zero;
        eagleHammerHome = Quaternion.identity;

        eagleLightLens  = null;
        eagleLightBeam  = null;
        eagleLightPool  = null;
        eagleLightOn    = false;
        eagleLightHeld  = false;
        eagleGlowMat    = null;
        eagleBeamMat    = null;

        eagleCasing     = null;
        eagleCasingMat  = null;
        eagleCasingVel  = Vector3.zero;
        eagleCasingLeft = 0f;

        eagleActive = false;
    }

    private static void Fire(RaycastHit ray, Transform hand)
    {
        Vector3 muzzle = eagleModel != null
                                 ? eagleModel.transform.TransformPoint(EagleMuzzleLocal)
                                 : hand.position + hand.forward * 0.2f;

        Vector3 hitPoint = ray.collider != null
                                   ? ray.point
                                   : muzzle + hand.forward * 512f;

        // --- muzzle flash ---
        if (eagleFlash == null)
        {
            eagleFlash = GameObject.CreatePrimitive(PrimitiveType.Sphere);

            UnityEngine.Object.Destroy(eagleFlash.GetComponent<Collider>());

            eagleFlash.GetComponent<Renderer>().material =
                    new Material(Shader.Find("GUI/Text Shader"));

            eagleFlash.name = $"{Constants.Name}_EagleFlash";
        }

        eagleFlash.SetActive(true);

        eagleFlash.transform.SetParent(hand, false);
        eagleFlash.transform.localPosition = EagleRootLocal + EagleMuzzleLocal;
        eagleFlash.transform.localScale    = Vector3.one * 0.11f;

        eagleFlash.GetComponent<Renderer>().material.color =
                new Color(1f, 0.78f, 0.25f, 1f);

        eagleFlashUntil = Time.time + EagleFlashTime;

        // --- tracer ---
        if (eagleTracer == null)
        {
            GameObject tracerObject = new($"{Constants.Name}_EagleTracer");

            eagleTracer                   = tracerObject.AddComponent<LineRenderer>();
            eagleTracer.useWorldSpace     = true;
            eagleTracer.positionCount     = 2;
            eagleTracer.numCapVertices    = 2;
            eagleTracer.startWidth        = 0.03f;
            eagleTracer.endWidth          = 0.01f;
            eagleTracer.material          = new Material(Shader.Find("GUI/Text Shader"));
        }

        eagleTracer.gameObject.SetActive(true);
        eagleTracer.SetPosition(0, muzzle);
        eagleTracer.SetPosition(1, hitPoint);

        eagleTracer.startColor = new Color(1f, 0.9f, 0.35f, 1f);
        eagleTracer.endColor   = new Color(1f, 0.9f, 0.35f, 0.4f);

        eagleTracerUntil = Time.time + 0.14f;

        // --- body kick: the shot shoves YOU backwards, not just the model ---
        Rigidbody body = GorillaTagger.Instance != null ? GorillaTagger.Instance.rigidbody : null;

        if (body != null)
        {
            Vector3 kick = -hand.forward;

            // Mostly horizontal: a pistol pushes back through the arm, it
            // does not launch you into the ceiling.
            kick.y *= 0.3f;

            if (kick.sqrMagnitude < 0.01f)
                kick = -Vector3.forward;

            body.AddForce(kick.normalized * 1.35f + Vector3.up * 0.25f, ForceMode.VelocityChange);
        }

        // The right hand feels the shot too.
        if (GorillaTagger.Instance != null)
        {
            GorillaTagger.Instance.StartVibration(
                    false,
                    Mathf.Clamp01(GorillaTagger.Instance.tapHapticStrength * 1.6f),
                    GorillaTagger.Instance.tapHapticDuration);
        }

        // --- barrel smoke, standing where the muzzle was ---
        Vector3 smokeDir = eagleModel != null ? eagleModel.transform.forward : hand.forward;

        if (StupidTemplate.Classes.CoroutineManager.Instance != null)
            StupidTemplate.Classes.CoroutineManager.Instance.StartCoroutine(
                    EagleMuzzleSmoke(muzzle, smokeDir));

        // --- mechanism: the slide racks and the hammer falls ---
        eagleSlideLeft = EagleSlideTime;
        EjectEagleCasing();

        // The eagle never targets people: the flash, tracer, kick, smoke and
        // cycling slide above are the whole shot. Silent Kick Gun / Admin
        // Laser remain the only guns that silkick anyone.
    }

    // The slide travels back on the shot and returns over EagleSlideTime -
    // fast out, slower home, the way a real action cycles.
    private static void TickSlide()
    {
        if (eagleSlide == null)
            return;

        if (eagleSlideLeft <= 0f)
        {
            eagleSlide.localPosition = eagleSlideHome;

            if (eagleHammer != null)
                eagleHammer.localRotation = eagleHammerHome;

            return;
        }

        eagleSlideLeft = Mathf.Max(0f, eagleSlideLeft - Time.deltaTime);

        float t = 1f - eagleSlideLeft / EagleSlideTime;

        // Out over the first third, back over the rest.
        float travel = t < 0.35f
                               ? t / 0.35f
                               : 1f - (t - 0.35f) / 0.65f;

        eagleSlide.localPosition = eagleSlideHome + Vector3.back * (0.035f * travel);

        if (eagleHammer != null)
            eagleHammer.localRotation =
                    eagleHammerHome * Quaternion.Euler(-34f * travel, 0f, 0f);
    }

    // Brass out of the ejection port: one casing, arcing and tumbling, then
    // it is hidden until the next shot rather than rebuilt (a fresh object
    // per shot would leak a material per shot).
    private static void EjectEagleCasing()
    {
        if (eagleModel == null)
            return;

        if (eagleCasing == null)
        {
            eagleCasing = GameObject.CreatePrimitive(PrimitiveType.Cube);

            Collider casingCollider = eagleCasing.GetComponent<Collider>();

            if (casingCollider != null)
                UnityEngine.Object.Destroy(casingCollider);

            eagleCasing.name = $"{Constants.Name}_EagleCasing";

            eagleCasingMat =
                    new Material(Shader.Find("GUI/Text Shader"))
                    {
                            color = new Color(0.86f, 0.66f, 0.26f),
                    };

            eagleCasing.GetComponent<Renderer>().material = eagleCasingMat;
        }

        eagleCasing.transform.position =
                eagleModel.transform.TransformPoint(new Vector3(0.019f, 0.034f, 0.075f));

        eagleCasing.transform.rotation = eagleModel.transform.rotation;
        eagleCasing.transform.localScale = new Vector3(0.007f, 0.006f, 0.016f);

        // Out to the right and up, with a little forward throw from the action.
        eagleCasingVel =
                eagleModel.transform.right * 1.5f
                + Vector3.up * 1.9f
                + eagleModel.transform.forward * 0.5f;

        // Short enough that it never reaches the floor and sinks through it
        // (nothing here collides), long enough to arc out and start falling.
        eagleCasingLeft = 0.42f;
        eagleCasing.SetActive(true);
    }

    private static void TickCasing()
    {
        if (eagleCasing == null || !eagleCasing.activeSelf)
            return;

        if (eagleCasingLeft <= 0f)
        {
            eagleCasing.SetActive(false);
            return;
        }

        eagleCasingLeft -= Time.deltaTime;

        eagleCasingVel += Vector3.down * (13f * Time.deltaTime);
        eagleCasing.transform.position += eagleCasingVel * Time.deltaTime;
        eagleCasing.transform.Rotate(0f, 540f * Time.deltaTime, 720f * Time.deltaTime, Space.World);
    }

    // Barrel smoke: a small column lifting off the lip the instant the shot
    // goes, simulated in WORLD space so it stays standing where the muzzle
    // was even if you swing the gun away. One shot, then the heat drains out
    // of it - colour AND alpha fade, because smoke that only fades is a
    // sprite switching off.
    private static IEnumerator EagleMuzzleSmoke(Vector3 muzzle, Vector3 dir)
    {
        GameObject puff = new($"{Constants.Name}_EagleSmoke");

        puff.transform.position = muzzle + dir * 0.03f;

        ParticleSystem smoke = puff.AddComponent<ParticleSystem>();

        ParticleSystem.MainModule main = smoke.main;
        main.loop            = false;
        main.playOnAwake     = true;
        main.duration        = 0.5f;
        main.startLifetime   = new ParticleSystem.MinMaxCurve(0.7f, 1.9f);
        main.startSpeed      = new ParticleSystem.MinMaxCurve(0.35f, 1.1f);
        main.startSize       = new ParticleSystem.MinMaxCurve(0.035f, 0.11f);
        main.startColor      = new Color(0.72f, 0.74f, 0.76f, 0.4f);
        main.gravityModifier = -0.02f;   // hot gas rises, then hangs
        main.maxParticles    = 40;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode     = ParticleSystemScalingMode.Hierarchy;
        main.cullingMode     = ParticleSystemCullingMode.AlwaysSimulate;

        ParticleSystem.EmissionModule emission = smoke.emission;
        emission.rateOverTime = 0f;

        ParticleSystem.ShapeModule shape = smoke.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle     = 16f;
        shape.radius    = 0.012f;
        shape.rotation  = Quaternion.LookRotation(dir).eulerAngles;

        ParticleSystem.VelocityOverLifetimeModule drift = smoke.velocityOverLifetime;
        drift.enabled = true;
        drift.space   = ParticleSystemSimulationSpace.World;
        drift.x       = new ParticleSystem.MinMaxCurve(-0.18f, 0.18f);
        drift.y       = new ParticleSystem.MinMaxCurve(0.25f, 0.75f);
        drift.z       = new ParticleSystem.MinMaxCurve(-0.18f, 0.18f);

        ParticleSystem.LimitVelocityOverLifetimeModule settle = smoke.limitVelocityOverLifetime;
        settle.enabled = true;
        settle.limit   = 0.45f;
        settle.dampen  = 0.6f;

        ParticleSystemRenderer smokeRenderer = smoke.GetComponent<ParticleSystemRenderer>();

        // Fresh material per shot, destroyed with the system - a shared one
        // would be freed by whichever shot ended first.
        Material smokeMat = EagleFxMaterial(new Color(0.72f, 0.74f, 0.76f, 0.4f), true);

        if (smokeMat != null)
        {
            smokeMat.mainTexture = EagleGlowTexture();

            if (smokeRenderer != null)
                smokeRenderer.sharedMaterial = smokeMat;
        }

        // Emit once for the shot, then let it burn itself out.
        smoke.Emit(26);

        float born = Time.time;
        const float life = 1.8f;

        while (Time.time - born < life && puff != null)
        {
            float k = 1f - (Time.time - born) / life;

            if (smokeMat != null)
            {
                float heat = Mathf.Clamp01(k * 1.7f);

                smokeMat.color = new Color(
                        Mathf.Lerp(0.55f, 0.78f, heat),
                        Mathf.Lerp(0.57f, 0.8f, heat),
                        Mathf.Lerp(0.6f, 0.82f, heat),
                        Mathf.Clamp01(0.4f * (0.2f + 0.8f * k)));
            }

            yield return null;
        }

        if (puff != null)
            UnityEngine.Object.Destroy(puff);

        if (smokeMat != null)
            UnityEngine.Object.Destroy(smokeMat);
    }

    private static void TickRecoil()
    {
        if (eagleModel == null)
            return;

        if (eagleRecoil <= 0f)
        {
            eagleModel.transform.localPosition = EagleRootLocal;
            eagleModel.transform.localRotation = Quaternion.identity;
            return;
        }

        eagleRecoil = Mathf.Max(0f, eagleRecoil - Time.deltaTime * 7f);

        float kick = eagleRecoil * eagleRecoil;

        // Kick back towards the hand and pitch the muzzle up, then settle.
        eagleModel.transform.localPosition =
                EagleRootLocal + new Vector3(0f, 0f, -0.05f * kick);

        eagleModel.transform.localRotation = Quaternion.Euler(-22f * kick, 0f, 0f);
    }

    private static void TickFlash()
    {
        if (eagleFlash == null || !eagleFlash.activeSelf)
            return;

        float left = eagleFlashUntil - Time.time;

        if (left <= 0f)
        {
            eagleFlash.SetActive(false);
            return;
        }

        float t = left / EagleFlashTime;

        eagleFlash.transform.localScale = Vector3.one * (0.04f + 0.07f * t);
    }

    private static void TickTracer()
    {
        if (eagleTracer == null || !eagleTracer.gameObject.activeSelf)
            return;

        float left = eagleTracerUntil - Time.time;

        if (left <= 0f)
        {
            eagleTracer.gameObject.SetActive(false);
            return;
        }

        float alpha = left / 0.14f;

        eagleTracer.startColor = new Color(1f, 0.9f, 0.35f, alpha);
        eagleTracer.endColor   = new Color(1f, 0.9f, 0.35f, alpha * 0.4f);
    }

    // Seven cubes shaped into a Desert Eagle: dark frame, silver slide,
    // angled grip, barrel, trigger guard and sights. Flat colours - it is
    // read at arm's length, not inspected up close. The slide and the
    // hammer come back out as transforms so the action can cycle.
    private static GameObject BuildEagle(Transform hand)
    {
        GameObject root = new($"{Constants.Name}_DesertEagle");

        root.transform.SetParent(hand, false);
        root.transform.localPosition = EagleRootLocal;
        root.transform.localRotation = Quaternion.identity;

        AddEaglePart(root, new Vector3(0f, -0.005f, 0.095f),
                new Vector3(0.030f, 0.042f, 0.150f),
                new Color(0.10f, 0.10f, 0.11f));

        eagleSlide = AddEaglePart(root, new Vector3(0f, 0.026f, 0.095f),
                new Vector3(0.033f, 0.024f, 0.155f),
                new Color(0.58f, 0.58f, 0.62f));

        eagleSlideHome = eagleSlide.localPosition;

        AddEaglePart(root, new Vector3(0f, 0.005f, 0.180f),
                new Vector3(0.018f, 0.020f, 0.030f),
                new Color(0.04f, 0.04f, 0.05f));

        AddEaglePart(root, new Vector3(0f, -0.062f, 0.030f),
                new Vector3(0.026f, 0.090f, 0.040f),
                new Color(0.06f, 0.06f, 0.07f),
                Quaternion.Euler(12f, 0f, 0f));

        AddEaglePart(root, new Vector3(0f, -0.030f, 0.078f),
                new Vector3(0.024f, 0.008f, 0.050f),
                new Color(0.08f, 0.08f, 0.09f));

        AddEaglePart(root, new Vector3(0f, 0.045f, 0.160f),
                new Vector3(0.006f, 0.014f, 0.008f),
                new Color(0.70f, 0.70f, 0.72f));

        eagleHammer = AddEaglePart(root, new Vector3(0f, 0.042f, 0.030f),
                new Vector3(0.020f, 0.012f, 0.012f),
                new Color(0.70f, 0.70f, 0.72f));

        eagleHammerHome = eagleHammer.localRotation;

        BuildEagleLight(root);

        return root;
    }

    // Lens on the muzzle face plus the beam cone, built with the gun so
    // they ride the recoil, and switched by the A-button toggle.
    private static void BuildEagleLight(GameObject root)
    {
        eagleLightLens = AddEagleQuad(
                root,
                EagleMuzzleLocal + new Vector3(0f, 0f, 0.017f),
                new Vector3(0.024f, 0.024f, 1f),
                EagleGlowMaterial());

        eagleLightLens.gameObject.SetActive(eagleLightOn);

        GameObject beam = new($"{Constants.Name}_EagleBeam");

        beam.transform.SetParent(root.transform, false);
        beam.transform.localPosition = EagleMuzzleLocal;
        beam.transform.localRotation = Quaternion.identity;
        beam.transform.localScale    = Vector3.one;

        MeshFilter filter = beam.AddComponent<MeshFilter>();
        filter.mesh = BuildEagleBeamMesh();

        MeshRenderer renderer = beam.AddComponent<MeshRenderer>();

        renderer.sharedMaterial    = EagleBeamMaterial();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows    = false;

        eagleLightBeam = beam.transform;
        beam.SetActive(eagleLightOn);
    }

    // Unit cone: apex at the muzzle, base one unit down +Z. The scale is
    // the beam length, so the cone keeps its angle as it stretches.
    private static Mesh BuildEagleBeamMesh()
    {
        const int   segments = 16;
        const float radius   = 0.09f;

        Vector3[] vertices  = new Vector3[segments + 1];
        Vector2[] uvs       = new Vector2[segments + 1];
        int[]     triangles = new int[segments * 3];

        // v runs 0 at the muzzle to 1 at the far end: the beam texture
        // fades the light out along its length off that.
        vertices[0] = Vector3.zero;
        uvs[0]      = new Vector2(0.5f, 0f);

        for (int i = 0; i < segments; i++)
        {
            float angle = i / (float)segments * Mathf.PI * 2f;

            vertices[i + 1] = new Vector3(Mathf.Cos(angle) * radius,
                                          Mathf.Sin(angle) * radius,
                                          1f);

            // u is the same for every ring vertex: the texture only carries
            // the fade down the beam, not a pattern around it.
            uvs[i + 1] = new Vector2(0.5f, 1f);
        }

        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % segments;

            triangles[i * 3]     = 0;
            triangles[i * 3 + 1] = next + 1;
            triangles[i * 3 + 2] = i + 1;
        }

        Mesh mesh = new()
        {
                name      = $"{Constants.Name}_EagleBeamMesh",
                vertices  = vertices,
                uv        = uvs,
                triangles = triangles,
        };

        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        return mesh;
    }

    private static Transform AddEagleQuad(GameObject root,
                                          Vector3   localPosition,
                                          Vector3   scale,
                                          Material  material)
    {
        GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);

        Collider quadCollider = quad.GetComponent<Collider>();

        if (quadCollider != null)
            UnityEngine.Object.Destroy(quadCollider);

        quad.transform.SetParent(root.transform, false);
        quad.transform.localPosition = localPosition;
        quad.transform.localRotation = Quaternion.identity;
        quad.transform.localScale    = scale;

        Renderer quadRenderer = quad.GetComponent<Renderer>();

        if (quadRenderer != null)
        {
            quadRenderer.sharedMaterial    = material;
            quadRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            quadRenderer.receiveShadows    = false;
        }

        return quad.transform;
    }

    private static Transform AddEaglePart(GameObject root,
                                          Vector3   localPosition,
                                          Vector3   scale,
                                          Color     color,
                                          Quaternion? localRotation = null)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);

        Collider partCollider = part.GetComponent<Collider>();

        if (partCollider != null)
        {
            partCollider.enabled = false;
            UnityEngine.Object.Destroy(partCollider);
        }

        part.transform.SetParent(root.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localRotation = localRotation ?? Quaternion.identity;
        part.transform.localScale    = scale;

        part.GetComponent<Renderer>().material = new Material(Shader.Find("GUI/Text Shader"));
        part.GetComponent<Renderer>().material.color = color;

        return part.transform;
    }

    // ---- flashlight materials and textures --------------------------------

    // Same builder the BFG effects use: unlit, both faces drawn, alpha in,
    // colour out. Nothing here is a real Light - painted glow only, so the
    // URP light budget the map runs on is untouched.
    private static Material EagleFxMaterial(Color color, bool additive = false)
    {
        Shader shader = null;

        if (additive)
        {
            shader =
                    Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Universal Render Pipeline/Lit");
        }

        shader = shader
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Transparent")
                ?? Shader.Find("Legacy Shaders/Transparent/Diffuse");

        if (shader == null)
            return null;

        Material material = new(shader);
        material.color = color;

        if (additive && material.HasProperty("_SrcBlend") && material.HasProperty("_DstBlend"))
        {
            material.SetOverrideTag("RenderType", "Transparent");
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
            material.SetInt("_ZWrite", 0);

            if (material.HasProperty("_Surface"))
                material.SetFloat("_Surface", 1f);

            // A quad's front face is -Z: with back-face culling a glow aimed
            // away from the eye simply never draws.
            if (material.HasProperty("_Cull"))
                material.SetInt("_Cull", 0);

            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }

        return material;
    }

    private static Material EagleGlowMaterial()
    {
        if (eagleGlowMat != null)
            return eagleGlowMat;

        eagleGlowMat = EagleFxMaterial(new Color(1f, 0.96f, 0.84f, 1f), true);

        if (eagleGlowMat != null)
            eagleGlowMat.mainTexture = EagleGlowTexture();

        return eagleGlowMat;
    }

    private static Material EagleBeamMaterial()
    {
        if (eagleBeamMat != null)
            return eagleBeamMat;

        eagleBeamMat = EagleFxMaterial(new Color(1f, 0.97f, 0.86f, 1f), true);

        if (eagleBeamMat != null)
            eagleBeamMat.mainTexture = EagleBeamTexture();

        return eagleBeamMat;
    }

    // Round version: solid to just past the middle, smooth to nothing at
    // the rim - a glow with a hot body and NO silhouette edge, so the lens
    // and the pool read as light rather than as objects.
    private static Texture2D EagleGlowTexture()
    {
        if (eagleGlowTex != null)
            return eagleGlowTex;

        const int size = 64;

        eagleGlowTex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        eagleGlowTex.wrapMode = TextureWrapMode.Clamp;

        float centre = (size - 1) * 0.5f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt(((x - centre) * (x - centre))
                                   + ((y - centre) * (y - centre))) / centre;
                float f = Mathf.Clamp01((d - 0.35f) / 0.65f);
                float a = 1f - f * f * (3f - 2f * f);

                eagleGlowTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }

        eagleGlowTex.Apply();

        return eagleGlowTex;
    }

    // The beam's own fade: hot at the muzzle, gone by the far end, with a
    // short flare right at the lens.
    private static Texture2D EagleBeamTexture()
    {
        if (eagleBeamTex != null)
            return eagleBeamTex;

        const int width  = 8;
        const int height = 64;

        eagleBeamTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        eagleBeamTex.wrapMode = TextureWrapMode.Clamp;

        for (int y = 0; y < height; y++)
        {
            float t = y / (float)(height - 1);

            float a = Mathf.Pow(1f - t, 1.7f) * 0.45f
                    + 0.4f * Mathf.Exp(-t * 12f);

            a = Mathf.Clamp01(a);

            for (int x = 0; x < width; x++)
                eagleBeamTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
        }

        eagleBeamTex.Apply();

        return eagleBeamTex;
    }
}
