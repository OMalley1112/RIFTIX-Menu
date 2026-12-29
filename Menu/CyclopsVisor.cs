using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using GorillaLocomotion;
using Photon.Pun;
using Photon.Realtime;
using StupidTemplate.Classes;
using StupidTemplate.Notifications;
using GTConsole = StupidTemplate.Classes.Console.Console;
using ConsoleUtils = StupidTemplate.Classes.Console.ConsoleUtils;

namespace StupidTemplate.Menu;

// ---------------------------------------------------------------------
// CYCLOPS VISOR
//
// The low-poly X-Men visor from this repo's bundles/riftix_visor,
// spawned as a Console asset ANCHORED TO YOUR HEAD (anchor slot 0), so
// it rides your face for the whole room with no extra sync at all -
// Console re-sends the anchor to anyone who joins after you.
//
// The interaction is on the hardware, not in the menu:
//
//   - TOUCH the side of the band (a hand at either temple pad, held a
//     beat so a passing arm does not fire it) and the OPTIC fires: a
//     red beam out of the slit aimed wherever you are looking, because
//     aiming it with your head IS the character. It latches - taking
//     your hand away does not stop it, the way it works in the film.
//
//   - GRAB (either grip) and it goes to the BIG one: a fatter beam
//     inside a wide red sheath, a shock ring peeling off the muzzle,
//     sparks and embers where it bites the wall, scorch left behind.
//     GRAB AGAIN and it stops.
//
// Every client draws the beam itself from the networked state
// ("visor-state"), from the same slit and the same head-forward, so the
// room fires your blast WITH you instead of watching you mime it. The
// state is re-sent every few seconds to heal a dropped packet, and
// handed straight to anyone who joins the room.
//
// First person: YOUR OWN copy of the band is faded to a ghost. A solid
// 0.24 metre band sitting on your eyes in VR is a wall, not a visor -
// at a fifth opacity it reads as glass you are looking through, and
// the emission ramp still burns the slit through it when you fire.
// Everyone else's copy stays solid, because from outside it should be
// solid.
// ---------------------------------------------------------------------

public abstract partial class ConsoleAssetPages
{
    private const string VisorBundle = "riftix_visor";
    private const string VisorAsset  = "CyclopsVisorRiftix";

    private const int VisorOff   = 0;
    private const int VisorOptic = 1;
    private const int VisorMega  = 2;

    // Where the band sits on the head mesh: forward by a fraction of the
    // head's own half-depth so it lands ON the face instead of inside
    // the skull, and a couple of centimetres up so the bottom edge of
    // the lens grazes the eyeline rather than sitting across it.
    private const float VisorForwardFrac = 0.92f;
    private const float VisorUpOffset    = 0.02f;
    private static readonly Vector3 VisorFallbackLocal = new Vector3(0f, 0.03f, 0.11f);

    // Hand to temple: generous, because in VR you are feeling for the
    // side of your own head with a controller, not aiming at it.
    private const float VisorReach     = 0.17f;
    private const float VisorGrabReach = 0.30f;
    private const float VisorHoldSec   = 0.12f;

    private const float VisorRangeOptic = 90f;
    private const float VisorRangeMega  = 170f;

    // How often the wearer re-sends their state: heals a dropped packet
    // and covers a joiner the master's forward somehow missed.
    private const float VisorResyncSec = 5f;

    private static int   visorAssetId = -1;
    private static bool  visorGripWasDown;
    private static float visorTouchHold;
    private static float visorNextSync;
    private static float visorNextInput;

    private static readonly Dictionary<int, int>      visorStates = new();
    private static readonly Dictionary<int, VisorRig> visorRigs   = new();
    private static readonly List<int>                 visorKeys   = new();

    private static Camera visorCamera;

    private sealed class VisorRig
    {
        public int  Id;
        public int  State;
        public bool Built;
        public bool Fitted;
        public float FitAt;
        public float Born;

        public Transform Root;
        public Transform Slit;
        public Transform PadL;
        public Transform PadR;

        public readonly List<Material> Skins = new();

        public GameObject Sheath;
        public GameObject Core;
        public GameObject Wide;
        public GameObject Muzzle;
        public GameObject Impact;

        public Material SheathMat;
        public Material CoreMat;
        public Material WideMat;
        public Material MuzzleMat;
        public Material ImpactMat;

        public Light FaceLight;
        public Light HitLight;
        public AudioSource Sound;

        public float   NextBurst;
        public Vector3 LastScorch = new Vector3(99999f, 99999f, 99999f);
    }

    // -----------------------------------------------------------------
    // Button surface
    // -----------------------------------------------------------------

    public static string CyclopsVisorDisplay()
    {
        ButtonInfo button = Buttons.GetIndex("Cyclops Visor");

        return
                $"Cyclops Visor: {(button != null && button.enabled
                                           ? "<color=green>ON</color>"
                                           : "<color=red>OFF</color>")}";
    }

    public static void SpawnCyclopsVisor()
    {
        if (!CanSpawn(out string reason))
        {
            SetSwitchOff("Cyclops Visor");

            if (!Preferences.RestoringButtonStates)
                NotifiLib.SendNotification(reason);

            return;
        }

        if (visorAssetId >= 0)
            return;

        visorAssetId       = GTConsole.GetFreeAssetID();
        visorGripWasDown   = false;
        visorTouchHold     = 0f;
        visorNextSync      = Time.time + VisorResyncSec;
        visorNextInput     = 0f;
        visorStates[visorAssetId] = VisorOff;

        // Spawn first; every command after it waits for the asset to
        // exist. Colliders out - a held collider on your own face lets
        // you climb your own head. Anchor slot 0 is the head mesh.
        GTConsole.ExecuteCommand("asset-spawn", ReceiverGroup.All, VisorBundle, VisorAsset, visorAssetId);
        GTConsole.ExecuteCommand("asset-destroycolliders", ReceiverGroup.All, visorAssetId);
        GTConsole.ExecuteCommand("asset-setanchor", ReceiverGroup.All, visorAssetId, 0,
                PhotonNetwork.LocalPlayer.ActorNumber);
        GTConsole.ExecuteCommand("asset-setlocalposition", ReceiverGroup.All, visorAssetId, Vector3.zero);
        GTConsole.ExecuteCommand("asset-setlocalrotation", ReceiverGroup.All, visorAssetId, Quaternion.identity);
        GTConsole.ExecuteCommand("visor-state", ReceiverGroup.All, visorAssetId, VisorOff);

        NotifiLib.SendNotification(
                "Cyclops visor on your face. Touch the SIDE of it - hand to your temple - to fire the optic. " +
                "Grip for the big beam, grip again to stop.");
    }

    public static void RemoveCyclopsVisor()
    {
        // The FX are children of the asset, so the destroy takes them
        // with it; only the bookkeeping is ours.
        if (visorAssetId >= 0)
            DestroyAsset(visorAssetId);

        visorAssetId     = -1;
        visorGripWasDown = false;
        visorTouchHold   = 0f;
    }

    // Called from ResetSwitches when the room's assets go: an id that
    // outlives its room would point at nothing forever and the button
    // would refuse to spawn a second time.
    private static void VisorRoomClear()
    {
        visorRigs.Clear();
        visorStates.Clear();
        visorAssetId     = -1;
        visorGripWasHeldReset();
    }

    private static void visorGripWasHeldReset()
    {
        visorGripWasDown = false;
        visorTouchHold   = 0f;
        visorNextSync    = 0f;
        visorNextInput   = 0f;
    }

    // Console routes "visor-state" here for every receiver.
    public static void ApplyVisorState(int assetId, int state)
    {
        if (assetId < 0)
            return;

        state = Mathf.Clamp(state, VisorOff, VisorMega);

        // The owner broadcasts with ReceiverGroup.All, so its own echo
        // lands here too - the equality guard makes that a no-op
        // instead of a second build.
        if (visorStates.TryGetValue(assetId, out int current) && current == state)
            return;

        visorStates[assetId] = state;
        VisorApply(assetId, state);
    }

    // Console's joiner forward hands the room's state to a player who
    // arrives after the visor was already on someone's face.
    public static void ForwardVisorState(int assetId, int targetActor)
    {
        if (assetId >= 0 && visorStates.TryGetValue(assetId, out int state))
            GTConsole.ExecuteCommand("visor-state", targetActor, assetId, state);
    }

    // -----------------------------------------------------------------
    // The tick: input for the wearer, beam for everybody.
    // -----------------------------------------------------------------

    public static void CyclopsVisorTick()
    {
        if (visorAssetId >= 0 && Alive(visorAssetId))
        {
            if (Time.time >= visorNextInput)
            {
                visorNextInput = Time.time + 0.02f;
                VisorReadInput();
            }

            if (Time.time >= visorNextSync)
            {
                visorNextSync = Time.time + VisorResyncSec;
                visorStates.TryGetValue(visorAssetId, out int mine);
                GTConsole.ExecuteCommand("visor-state", ReceiverGroup.All, visorAssetId, mine);
            }
        }

        visorKeys.Clear();

        foreach (int key in visorStates.Keys)
            visorKeys.Add(key);

        for (int i = 0; i < visorKeys.Count; i++)
        {
            int id = visorKeys[i];

            // Asset gone (room change, switch off): the rig's objects
            // died with it. The STATE stays - a visor whose bundle is
            // still downloading is not alive yet either, and dropping
            // its state here would leave a player wearing a dead band.
            if (!Alive(id))
            {
                visorRigs.Remove(id);
                continue;
            }

            visorStates.TryGetValue(id, out int state);

            VisorRig rig = VisorRigFor(id);

            // The asset can vanish between the Alive check and the
            // lookup (a destroy landing on this very frame): skip the
            // frame rather than dereference null.
            if (rig == null)
                continue;

            VisorFit(rig);

            if (state == VisorOff)
            {
                if (rig.Built)
                    VisorTeardown(rig);

                continue;
            }

            if (!rig.Built)
                VisorBuild(rig, state);
            else if (state != rig.State)
                VisorRetune(rig, state);

            VisorAim(rig, state);
        }
    }

    private static VisorRig VisorRigFor(int id)
    {
        if (visorRigs.TryGetValue(id, out VisorRig rig))
            return rig;

        if (!GTConsole.ConsoleAssets.TryGetValue(id, out GTConsole.ConsoleAsset asset) ||
            asset.AssetObject == null)
            return null;

        rig = new VisorRig
        {
            Id    = id,
            Root  = asset.AssetObject.transform,
            FitAt = Time.time + 0.4f,
        };

        rig.Slit = rig.Root.Find("Slit");
        rig.PadL = rig.Root.Find("PadL");
        rig.PadR = rig.Root.Find("PadR");

        visorRigs[id] = rig;

        return rig;
    }

    // -----------------------------------------------------------------
    // Input: touch the temple to fire, grab for the big one.
    // -----------------------------------------------------------------

    private static void VisorReadInput()
    {
        bool grip;

        try
        {
            grip = ControllerInputPoller.instance.leftGrab ||
                   ControllerInputPoller.instance.rightGrab;
        }
        catch
        {
            return;
        }

        bool gripEdge = grip && !visorGripWasDown;
        visorGripWasDown = grip;

        visorStates.TryGetValue(visorAssetId, out int state);

        if (gripEdge)
        {
            // A grip on its own is not a grab: grips are how you climb,
            // catch and carry things, so firing on every squeeze would
            // set your face off every time you pulled yourself up a
            // wall. The hand has to be UP AT THE VISOR - which is what
            // "grabbing it" means anyway - and only then does it
            // escalate: grab from anything that is firing and it stops;
            // grab from cold and it goes straight to the big beam. The
            // sequence is touch, grab, grab.
            if (VisorHandAtHead())
                VisorSetState(state == VisorMega ? VisorOff : VisorMega);

            return;
        }

        if (state != VisorOff)
        {
            visorTouchHold = 0f;

            return;
        }

        // Held, not just crossed: swinging your arms past your head
        // while running should not set your own face on fire.
        visorTouchHold = VisorHandAtTemple() ? visorTouchHold + Time.deltaTime : 0f;

        if (visorTouchHold >= VisorHoldSec)
        {
            visorTouchHold = 0f;
            VisorSetState(VisorOptic);
        }
    }

    private static bool VisorHandAtTemple() => VisorHandNear(VisorReach);

    // Grab range: wider than the touch, because grabbing the band is
    // the coarser gesture - you are closing your hand ON it, not
    // grazing it.
    private static bool VisorHandAtHead() => VisorHandNear(VisorGrabReach);

    private static bool VisorHandNear(float reach)
    {
        VisorRig rig = visorAssetId >= 0 && visorRigs.TryGetValue(visorAssetId, out VisorRig found)
                ? found
                : null;

        if (rig == null || rig.Root == null)
            return false;

        Vector3 left = rig.PadL != null
                ? rig.PadL.position
                : rig.Root.TransformPoint(new Vector3(-0.11f, 0f, 0f));

        Vector3 right = rig.PadR != null
                ? rig.PadR.position
                : rig.Root.TransformPoint(new Vector3(0.11f, 0f, 0f));

        GorillaTagger tagger = GorillaTagger.Instance;

        if (tagger == null)
            return false;

        float reachSquared = reach * reach;

        if (tagger.leftHandTransform != null &&
            (tagger.leftHandTransform.position - left).sqrMagnitude <= reachSquared)
            return true;

        return tagger.rightHandTransform != null &&
               (tagger.rightHandTransform.position - right).sqrMagnitude <= reachSquared;
    }

    // Owner-side state change: store it, tell the room, apply it here
    // now (the echo that comes back is swallowed by the guard).
    private static void VisorSetState(int state)
    {
        if (visorAssetId < 0)
            return;

        if (visorStates.TryGetValue(visorAssetId, out int current) && current == state)
            return;

        visorStates[visorAssetId] = state;

        GTConsole.ExecuteCommand("visor-state", ReceiverGroup.All, visorAssetId, state);

        VisorApply(visorAssetId, state);
    }

    private static void VisorApply(int id, int state)
    {
        // Not downloaded yet: the tick builds the FX the moment the
        // asset lands, off the state we just stored.
        if (!Alive(id))
            return;

        VisorRig rig = VisorRigFor(id);

        if (rig == null)
            return;

        if (state == VisorOff)
        {
            VisorTeardown(rig);

            return;
        }

        if (!rig.Built)
            VisorBuild(rig, state);
        else
            VisorRetune(rig, state);
    }

    // -----------------------------------------------------------------
    // Fit: where the band goes on whatever head it is wearing. Measured
    // off the head mesh's OWN bounds (local, not world - a world AABB
    // of a turned head is nearly square, and the "front" it reports is
    // a metre out), so it lands on the face whatever the yaw is.
    // -----------------------------------------------------------------

    private static void VisorFit(VisorRig rig)
    {
        if (rig == null || rig.Fitted || rig.Root == null || Time.time < rig.FitAt)
            return;

        // The anchor already parented the asset to the head mesh, so the
        // head IS the parent - no need to know which rig owns it.
        Transform head = rig.Root.parent;

        if (head == null)
        {
            rig.FitAt = Time.time + 0.5f;

            return;
        }

        Vector3 local = VisorFallbackLocal;
        Renderer renderer = head.GetComponent<Renderer>();

        if (renderer == null)
            renderer = head.GetComponentInChildren<Renderer>();

        // Which way is OUT of the face? Ask the camera rather than the
        // mesh: a rig's head model is often built facing -Z, and a
        // guess that is 180 degrees out puts the band on the back of
        // the skull where it reads as hair. The camera sits inside the
        // head, so the difference of two points a half metre apart,
        // taken in head space, is the direction the wearer is looking
        // whatever way the model happens to be authored.
        Vector3 localForward = Vector3.forward;
        Vector3 localUp      = Vector3.up;

        Camera camera = visorCamera != null ? visorCamera : Camera.main;

        // No camera, no face: fitting against a guessed axis is how a
        // band ends up worn sideways for the rest of the room. Wait.
        if (camera == null)
        {
            rig.FitAt = Time.time + 0.5f;

            return;
        }

        visorCamera = camera;

        {
            Vector3 at = camera.transform.position;

            Vector3 ahead = head.InverseTransformPoint(at + camera.transform.forward * 0.5f) -
                            head.InverseTransformPoint(at);

            Vector3 above = head.InverseTransformPoint(at + camera.transform.up * 0.5f) -
                            head.InverseTransformPoint(at);

            if (ahead.sqrMagnitude > 0.0000001f)
                localForward = ahead.normalized;

            if (above.sqrMagnitude > 0.0000001f)
                localUp = above.normalized;
        }

        if (renderer is SkinnedMeshRenderer skinned && skinned.localBounds.size.sqrMagnitude > 0.0001f)
        {
            local = FacePoint(skinned.transform, skinned.localBounds, head, localForward, localUp);
        }
        else if (renderer != null && renderer.TryGetComponent<MeshFilter>(out MeshFilter filter) &&
                 filter.sharedMesh != null)
        {
            local = FacePoint(filter.transform, filter.sharedMesh.bounds, head, localForward, localUp);
        }
        else
        {
            // No renderer to measure: park it a hand's width in front
            // of the head origin, along whatever the face direction
            // turned out to be.
            local = localForward * VisorFallbackLocal.z + localUp * VisorFallbackLocal.y;
        }

        rig.Root.localPosition = local;
        rig.Root.localRotation = Quaternion.LookRotation(localForward, localUp);
        rig.Fitted             = true;
    }

    // The point ON the face: the bounds' centre pushed out along the
    // look direction by that direction's own half-extent (an AABB
    // half-width along an arbitrary axis is the sum of the component
    // extents times the axis' components), then a little up so the
    // lens grazes the eyeline. Everything is measured in the RENDERER'S
    // space, where the bounds live, and handed back in the HEAD's
    // space, where the anchor put us.
    private static Vector3 FacePoint(Transform subject, Bounds bounds, Transform head,
            Vector3 headForward, Vector3 headUp)
    {
        Vector3 forward = subject.InverseTransformDirection(head.TransformDirection(headForward));
        Vector3 up      = subject.InverseTransformDirection(head.TransformDirection(headUp));

        Vector3 extents = bounds.extents;

        float reach = extents.x * Mathf.Abs(forward.x) +
                      extents.y * Mathf.Abs(forward.y) +
                      extents.z * Mathf.Abs(forward.z);

        Vector3 target = bounds.center + forward * (reach * VisorForwardFrac) + up * VisorUpOffset;

        return head.InverseTransformPoint(subject.TransformPoint(target));
    }

    // -----------------------------------------------------------------
    // Build / retune / tear down
    // -----------------------------------------------------------------

    private static void VisorBuild(VisorRig rig, int state)
    {
        if (rig.Root == null)
            return;

        Transform parent = rig.Root;

        // One material instance per visor copy: the emission ramp and
        // the wearer's own ghosting are per-copy, and a shared bundle
        // material would paint every face in the room the same way.
        foreach (Renderer renderer in rig.Root.GetComponentsInChildren<Renderer>(true))
        {
            Material shared = renderer.sharedMaterial;

            if (shared == null)
                continue;

            Material instance = new Material(shared) { name = "RIFTIX_VisorSkin" };

            SetFxMaterial(renderer, instance);
            rig.Skins.Add(instance);
        }

        rig.Sheath  = VisorSpan(parent, out rig.SheathMat, new Color(1f, 0.10f, 0.06f, 0.55f), true);
        rig.Core    = VisorSpan(parent, out rig.CoreMat, new Color(1f, 0.62f, 0.55f), false);
        rig.Wide    = VisorSpan(parent, out rig.WideMat, new Color(1f, 0.04f, 0.03f, 0.28f), true);
        rig.Muzzle  = VisorGlow(parent, out rig.MuzzleMat, new Color(1f, 0.28f, 0.16f, 0.9f));
        rig.Impact  = VisorGlow(parent, out rig.ImpactMat, new Color(1f, 0.42f, 0.24f, 0.95f));

        rig.FaceLight = VisorLight(parent, new Color(1f, 0.22f, 0.12f));
        rig.HitLight  = VisorLight(parent, new Color(1f, 0.34f, 0.16f));
        rig.Sound     = VisorAudio(parent);

        rig.Built    = true;
        rig.NextBurst = Time.time + 0.2f;

        VisorRetune(rig, state);
    }

    private static void VisorRetune(VisorRig rig, int state)
    {
        rig.State = state;
        rig.Born  = Time.time;

        if (rig.Wide != null)
            rig.Wide.SetActive(state == VisorMega);

        VisorPaint(rig, state);
        VisorHum(rig, state);

        // The big one announces itself: a shock ring peeling off the
        // muzzle and a pop of sparks, so the grab reads as a discharge
        // rather than the same beam with a wider number on it.
        if (state == VisorMega && rig.Root != null)
        {
            Vector3 at = VisorSlit(rig);

            CoroutineManager.Instance.StartCoroutine(
                    VisorRing(at, rig.Root.forward, 0.55f, 3.4f, 0.5f));

            BfgSparks(at, new Color(1f, 0.6f, 0.4f), new Color(1f, 0.16f, 0.1f));
        }
    }

    private static void VisorTeardown(VisorRig rig)
    {
        rig.Built = false;
        rig.State = VisorOff;

        VisorDestroy(ref rig.Sheath);
        VisorDestroy(ref rig.Core);
        VisorDestroy(ref rig.Wide);
        VisorDestroy(ref rig.Muzzle);
        VisorDestroy(ref rig.Impact);

        if (rig.FaceLight != null) Object.Destroy(rig.FaceLight.gameObject);
        if (rig.HitLight != null)  Object.Destroy(rig.HitLight.gameObject);

        rig.FaceLight = null;
        rig.HitLight  = null;

        if (rig.Sound != null)
        {
            rig.Sound.Stop();
            rig.Sound = null;
        }

        VisorPaint(rig, VisorOff);
    }

    private static void VisorDestroy(ref GameObject go)
    {
        if (go != null)
            Object.Destroy(go);

        go = null;
    }

    // -----------------------------------------------------------------
    // Skinning: emission ramp on every copy, ghosting on the wearer's
    // own.
    // -----------------------------------------------------------------

    private static void VisorPaint(VisorRig rig, int state)
    {
        bool mine = rig.Id == visorAssetId;

        foreach (Material skin in rig.Skins)
        {
            if (skin == null)
                continue;

            if (skin.HasProperty("_EmissionColor"))
            {
                skin.EnableKeyword("_EMISSION");
                skin.SetColor("_EmissionColor", state == VisorMega
                                                        ? new Color(3.4f, 1.1f, 0.55f)
                                                        : state == VisorOptic
                                                                ? new Color(1.9f, 0.12f, 0.06f)
                                                                : new Color(0.26f, 0.03f, 0.02f));
            }

            if (!mine || !skin.HasProperty("_BaseColor"))
                continue;

            Color baseColour = skin.GetColor("_BaseColor");
            baseColour.a = state == VisorMega ? 0.40f : state == VisorOptic ? 0.30f : 0.20f;
            skin.SetColor("_BaseColor", baseColour);

            VisorMakeTransparent(skin);
        }
    }

    private static void VisorMakeTransparent(Material material)
    {
        if (!material.HasProperty("_Surface"))
            return;

        material.SetFloat("_Surface", 1f);

        if (material.HasProperty("_Blend"))
            material.SetFloat("_Blend", 0f);

        if (material.HasProperty("_SrcBlend"))
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);

        if (material.HasProperty("_DstBlend"))
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);

        if (material.HasProperty("_ZWrite"))
            material.SetFloat("_ZWrite", 0f);

        material.DisableKeyword("_ALPHATEST_ON");
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;

        // Both faces: from inside the band you are looking at its INNER
        // surface, and a single-sided shell culls that away to nothing.
        if (material.HasProperty("_Cull"))
            material.SetFloat("_Cull", 0f);
    }

    // -----------------------------------------------------------------
    // Sound: a synthesised loop, seamless by construction (every
    // partial is a whole number of cycles over the clip), plus a crack
    // on each state change.
    // -----------------------------------------------------------------

    private static AudioClip visorOpticClip;
    private static AudioClip visorMegaClip;
    private static AudioClip visorCrackClip;

    private static void VisorHum(VisorRig rig, int state)
    {
        if (rig.Sound == null)
            return;

        if (state == VisorOff)
        {
            rig.Sound.Stop();

            return;
        }

        bool mega = state == VisorMega;
        AudioClip clip = VisorHumClip(mega);

        if (rig.Sound.clip != clip)
        {
            rig.Sound.Stop();
            rig.Sound.clip = clip;
            rig.Sound.loop = true;
            rig.Sound.Play();
        }

        rig.Sound.volume = mega ? 0.40f : 0.22f;

        rig.Sound.PlayOneShot(VisorCrackClip(), mega ? 0.9f : 0.6f);
    }

    private static AudioSource VisorAudio(Transform parent)
    {
        GameObject source = new GameObject("Sound");
        source.transform.SetParent(parent, false);

        AudioSource audio = source.AddComponent<AudioSource>();
        audio.playOnAwake  = false;
        audio.loop         = true;
        audio.spatialBlend = 1f;
        audio.minDistance  = 1.4f;
        audio.maxDistance  = 50f;
        audio.dopplerLevel = 0f;

        return audio;
    }

    private static AudioClip VisorHumClip(bool mega)
    {
        if (mega)
        {
            if (visorMegaClip != null)
                return visorMegaClip;
        }
        else if (visorOpticClip != null)
        {
            return visorOpticClip;
        }

        const int   sampleRate = 22050;
        const float duration   = 1.6f;
        int   frames = (int)(sampleRate * duration);
        float[] data = new float[frames];

        // cycles over the whole clip, amplitude - a whole number of
        // cycles is what makes the loop point silent.
        float[][] partials = mega
                ? new[]
                {
                        new[] { 88f, 0.55f },   //  55 Hz
                        new[] { 176f, 0.34f },  // 110 Hz
                        new[] { 264f, 0.20f },  // 165 Hz
                        new[] { 352f, 0.13f },  // 220 Hz
                        new[] { 528f, 0.06f },  // 330 Hz
                }
                : new[]
                {
                        new[] { 176f, 0.42f },  // 110 Hz
                        new[] { 352f, 0.30f },  // 220 Hz
                        new[] { 528f, 0.16f },  // 330 Hz
                        new[] { 704f, 0.10f },  // 440 Hz
                };

        float gateCycles = mega ? 8f : 12f;
        float noise      = mega ? 0.16f : 0.07f;
        float smoothing  = mega ? 0.35f : 0.5f;

        System.Random rng = new System.Random(mega ? 90210 : 4242);
        float low = 0f;

        for (int i = 0; i < frames; i++)
        {
            float t     = i / (float)sampleRate;
            float phase = i / (float)frames;
            float sum   = 0f;

            for (int p = 0; p < partials.Length; p++)
                sum += partials[p][1] * Mathf.Sin(2f * Mathf.PI * partials[p][0] * phase);

            float white = (float)(rng.NextDouble() * 2.0 - 1.0);
            low += (white - low) * smoothing;

            // The crackle breathes on a whole-cycle wobble too, so the
            // gate never pops at the seam.
            float gate = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * gateCycles * phase);

            data[i] = sum + low * noise * gate;
        }

        Normalise(data, 0.42f);

        AudioClip clip = AudioClip.Create(mega ? "RIFTIX_VisorMega" : "RIFTIX_VisorOptic",
                frames, 1, sampleRate, false);
        clip.SetData(data, 0);

        if (mega)
            visorMegaClip = clip;
        else
            visorOpticClip = clip;

        return clip;
    }

    private static AudioClip VisorCrackClip()
    {
        if (visorCrackClip != null)
            return visorCrackClip;

        const int   sampleRate = 22050;
        const float duration   = 0.45f;
        int   frames = (int)(sampleRate * duration);
        float[] data = new float[frames];

        System.Random rng = new System.Random(77);
        float low = 0f;

        for (int i = 0; i < frames; i++)
        {
            float t = i / (float)sampleRate;
            float k = i / (float)frames;
            float envelope = (1f - k) * (1f - k);

            float white = (float)(rng.NextDouble() * 2.0 - 1.0);
            low += (white - low) * 0.45f;

            // A thump sliding down under the noise: the discharge has
            // weight, not just hiss.
            float thump = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(155f, 52f, k) * t) * 0.7f;

            data[i] = (low * 1.4f + thump) * envelope;
        }

        Normalise(data, 0.6f);

        visorCrackClip = AudioClip.Create("RIFTIX_VisorCrack", frames, 1, sampleRate, false);
        visorCrackClip.SetData(data, 0);

        return visorCrackClip;
    }

    private static void Normalise(float[] data, float peakTarget)
    {
        float peak = 0f;

        for (int i = 0; i < data.Length; i++)
        {
            float magnitude = Mathf.Abs(data[i]);

            if (magnitude > peak)
                peak = magnitude;
        }

        if (peak < 0.0001f)
            return;

        float gain = peakTarget / peak;

        for (int i = 0; i < data.Length; i++)
            data[i] *= gain;
    }

    // -----------------------------------------------------------------
    // The beam itself: aim, raycast, draw, burn.
    // -----------------------------------------------------------------

    private static void VisorAim(VisorRig rig, int state)
    {
        if (!rig.Built || rig.Root == null)
            return;

        Vector3 origin = VisorSlit(rig);
        Vector3 direction = rig.Root.forward;

        if (direction.sqrMagnitude < 0.0001f)
            direction = Vector3.forward;

        direction.Normalize();

        float range = state == VisorMega ? VisorRangeMega : VisorRangeOptic;
        bool struck = Physics.Raycast(origin, direction, out RaycastHit bar, range,
                ConsoleUtils.NoInvisLayerMask());

        float length = struck ? bar.distance : range;

        // Ramp in over the first fraction of a second so the beam
        // comes UP rather than being switched on, then breathe: a
        // steady bar reads as geometry, a pulsing one reads as current.
        float age    = Time.time - rig.Born;
        float ramp   = Mathf.Clamp01(age / (state == VisorMega ? 0.25f : 0.12f));
        float pulse  = 0.5f + 0.5f * Mathf.Sin(Time.time * (state == VisorMega ? 11f : 17f));
        float crackle = 0.78f + 0.42f * Mathf.PerlinNoise(Time.time * 34f, rig.Id * 7.3f);
        float grow   = (0.45f + 0.55f * ramp) * crackle;

        bool mega = state == VisorMega;

        // The wearer's OWN copy of the beam starts a little way out in
        // front rather than on the slit: a thirty-centimetre sheath
        // beginning ten centimetres from your own eye fills the view.
        // The raycast still starts AT the slit, so what it hits - and
        // where the impact lands - is unchanged.
        bool   mine        = rig.Id == visorAssetId;
        float  standoff    = mine ? 0.45f : 0f;
        Vector3 drawOrigin = standoff > 0f ? origin + direction * standoff : origin;
        float   drawLength = Mathf.Max(0.05f, length - standoff);

        VisorSpan(rig.Sheath, drawOrigin, direction, drawLength, (mega ? 0.30f : 0.13f) * grow);
        VisorSpan(rig.Core, drawOrigin, direction, drawLength, (mega ? 0.115f : 0.045f) * grow);

        if (mega && rig.Wide != null)
            VisorSpan(rig.Wide, drawOrigin, direction, drawLength, 0.52f * grow * (0.85f + 0.3f * pulse));

        Vector3 eye = VisorEye();

        // Muzzle: a flare sitting on the slit, swelling with the pulse.
        // On the wearer's OWN copy it is scaled right down: a half-metre
        // additive flare ten centimetres from your own eye is a wall,
        // not a light.
        if (rig.Muzzle != null)
        {
            float mineScale = rig.Id == visorAssetId ? 0.35f : 1f;

            rig.Muzzle.transform.position = origin + direction * 0.02f;
            VisorBillboard(rig.Muzzle.transform, eye);
            rig.Muzzle.transform.localScale =
                    Vector3.one * ((mega ? 0.62f : 0.28f) * mineScale * grow * (0.82f + 0.36f * pulse));
        }

        // Impact: the same glow where the beam stops, plus the light
        // that makes the room believe it landed.
        if (rig.Impact != null)
        {
            if (struck)
            {
                rig.Impact.SetActive(true);
                rig.Impact.transform.position = bar.point + bar.normal * 0.03f;
                VisorBillboard(rig.Impact.transform, eye);
                rig.Impact.transform.localScale =
                        Vector3.one * ((mega ? 1.7f : 0.75f) * grow * (0.8f + 0.4f * pulse));
            }
            else
            {
                rig.Impact.SetActive(false);
            }
        }

        if (rig.FaceLight != null)
        {
            rig.FaceLight.transform.position = origin + direction * 0.15f;
            rig.FaceLight.intensity = (mega ? 7f : 3.4f) * ramp * (0.75f + 0.45f * pulse);
            rig.FaceLight.range     = mega ? 15f : 8f;
        }

        if (rig.HitLight != null)
        {
            if (struck)
            {
                rig.HitLight.gameObject.SetActive(true);
                rig.HitLight.transform.position = bar.point + bar.normal * 0.15f;
                rig.HitLight.intensity = (mega ? 11f : 5f) * ramp * (0.7f + 0.5f * pulse);
                rig.HitLight.range     = mega ? 22f : 11f;
            }
            else
            {
                rig.HitLight.gameObject.SetActive(false);
            }
        }

        if (!struck)
            return;

        // Where it bites: sparks, a lift of embers off the surface,
        // and a scorch left cooling behind - throttled, because both
        // of these are bursts, not streams.
        bool newSurface = (bar.point - rig.LastScorch).sqrMagnitude > 4f;

        if (Time.time < rig.NextBurst && !newSurface)
            return;

        rig.NextBurst = Time.time + (mega ? 0.45f : 0.9f);

        BfgSparks(bar.point, new Color(1f, 0.62f, 0.42f), new Color(1f, 0.18f, 0.1f));

        if (mega)
        {
            BfgParticleCloud(bar.point, 16, new Color(1f, 0.42f, 0.18f, 0.9f),
                    new ParticleSystem.MinMaxCurve(3f, 9f),
                    new ParticleSystem.MinMaxCurve(0.10f, 0.30f),
                    2.4f, 1.2f, true, bar.normal);

            CoroutineManager.Instance.StartCoroutine(
                    VisorScorch(bar.point, bar.normal, 1.6f));
        }

        rig.LastScorch = bar.point;
    }

    private static Vector3 VisorSlit(VisorRig rig)
    {
        if (rig.Slit != null)
            return rig.Slit.position;

        return rig.Root.TransformPoint(new Vector3(0f, 0f, 0.09f));
    }

    private static Vector3 VisorEye()
    {
        if (visorCamera == null)
            visorCamera = Camera.main;

        return visorCamera != null ? visorCamera.transform.position : Vector3.zero;
    }

    // Unity's quad paints its -Z face, so pointing +Z away from the eye
    // turns the painted side toward it (the additive material is Cull
    // Off as well, so this is belt and braces).
    private static void VisorBillboard(Transform transform, Vector3 eye)
    {
        Vector3 away = transform.position - eye;

        if (away.sqrMagnitude < 0.000001f)
            return;

        transform.rotation = Quaternion.LookRotation(away.normalized);
    }

    private static void VisorSpan(GameObject span, Vector3 origin, Vector3 direction, float length, float width)
    {
        if (span == null)
            return;

        span.transform.position   = origin + direction * (length * 0.5f);
        span.transform.rotation   = Quaternion.LookRotation(direction);
        span.transform.localScale = new Vector3(width, width, length);
    }

    private static GameObject VisorSpan(Transform parent, out Material material, Color colour, bool additive)
    {
        GameObject span = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.Destroy(span.GetComponent<Collider>());
        span.name = "RIFTIX_VisorSpan";
        span.transform.SetParent(parent, false);

        Renderer renderer = span.GetComponent<Renderer>();
        material = additive ? FinaleTransparentMaterial(colour, true) : FinaleOpaqueMaterial(colour);

        if (renderer == null || material == null)
        {
            Object.Destroy(span);
            material = null;

            return null;
        }

        SetFxMaterial(renderer, material);

        return span;
    }

    private static GameObject VisorGlow(Transform parent, out Material material, Color colour)
    {
        GameObject glow = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Object.Destroy(glow.GetComponent<Collider>());
        glow.name = "RIFTIX_VisorGlow";
        glow.transform.SetParent(parent, false);

        Renderer renderer = glow.GetComponent<Renderer>();
        material = FinaleTransparentMaterial(colour, true);

        if (renderer == null || material == null)
        {
            Object.Destroy(glow);
            material = null;

            return null;
        }

        material.mainTexture = Bfg10kGlowTexture();
        SetFxMaterial(renderer, material);

        return glow;
    }

    private static Light VisorLight(Transform parent, Color colour)
    {
        GameObject source = new GameObject("RIFTIX_VisorLight");
        source.transform.SetParent(parent, false);

        Light light = source.AddComponent<Light>();
        light.type      = LightType.Point;
        light.color     = colour;
        light.intensity = 0f;
        light.range     = 8f;
        light.shadows   = LightShadows.None;

        return light;
    }

    // -----------------------------------------------------------------
    // One-shots: the muzzle shock ring and the scorch it leaves.
    // -----------------------------------------------------------------

    private static IEnumerator VisorRing(Vector3 at, Vector3 direction, float from, float to, float life)
    {
        GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Object.Destroy(ring.GetComponent<Collider>());
        ring.name = "RIFTIX_VisorRing";
        ring.transform.position = at;

        // Facing down the beam: the quad's painted side turns to the
        // eye when the beam comes at you, and Cull Off covers the rest.
        if (direction.sqrMagnitude > 0.0001f)
            ring.transform.rotation = Quaternion.LookRotation(direction.normalized);

        Renderer renderer = ring.GetComponent<Renderer>();
        Material material = FinaleTransparentMaterial(new Color(1f, 0.30f, 0.16f, 0.8f), true);

        if (renderer == null || material == null)
        {
            Object.Destroy(ring);

            yield break;
        }

        material.mainTexture = Bfg10kGlowTexture();
        SetFxMaterial(renderer, material);

        float born = Time.time;

        while (Time.time - born < life && ring != null && material != null)
        {
            float k = (Time.time - born) / life;
            float eased = 1f - (1f - k) * (1f - k);

            ring.transform.localScale = Vector3.one * Mathf.Lerp(from, to, eased);
            material.color = new Color(1f, 0.30f, 0.16f, 0.8f * (1f - k) * (1f - k));

            yield return null;
        }

        if (ring != null)
            Object.Destroy(ring);
    }

    // The burn: a glow lying ON the surface, spreading a little and
    // cooling over the next few seconds. Every hit of the big beam
    // leaves one, so a wall you held the blast on goes black and stays
    // black for a while.
    private static IEnumerator VisorScorch(Vector3 at, Vector3 normal, float life)
    {
        GameObject mark = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Object.Destroy(mark.GetComponent<Collider>());
        mark.name = "RIFTIX_VisorScorch";
        mark.transform.position = at + normal * 0.02f;

        if (normal.sqrMagnitude > 0.0001f)
            mark.transform.rotation = Quaternion.LookRotation(-normal.normalized);

        Renderer renderer = mark.GetComponent<Renderer>();
        Material material = FinaleTransparentMaterial(new Color(0.5f, 0.09f, 0.05f, 0.75f), true);

        if (renderer == null || material == null)
        {
            Object.Destroy(mark);

            yield break;
        }

        material.mainTexture = Bfg10kGlowTexture();
        SetFxMaterial(renderer, material);

        float born = Time.time;

        while (Time.time - born < life && mark != null && material != null)
        {
            float k = (Time.time - born) / life;

            mark.transform.localScale = Vector3.one * Mathf.Lerp(0.9f, 2.6f, 1f - (1f - k) * (1f - k));
            material.color = new Color(0.5f, 0.09f, 0.05f, 0.75f * (1f - k) * (1f - k));

            yield return null;
        }

        if (mark != null)
            Object.Destroy(mark);
    }
}
