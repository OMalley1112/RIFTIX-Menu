using UnityEngine;
using UnityEngine.Rendering;

namespace StupidTemplate.Menu;

// ---------------------------------------------------------------------------
// PRESENTATION LAYER FOR THE TYRANNOSAUR
//
// Two things stand between a baked Sketchfab stride and an animal that
// looks alive, and neither of them can be fixed in the clip.
//
//   FOOT SLIDING. The clip has its own idea of how fast the legs travel
//   and the game has its own idea of how fast the body travels, and
//   nothing ties the two together - which is why the feet swim. The
//   layer measures ground speed off the root, measures STRIDE off where
//   each foot actually lands (one full cycle's worth of ground, read
//   straight off the animal's own feet), and then runs the clip at
//   whatever rate makes one cycle cover exactly that much ground. The
//   numbers come from the animal, not from taste.
//
//   THE CLIP CANNOT SEE YOU. It is the same 1.6 seconds whatever is
//   happening. The layer on top turns the head toward the quarry, lays
//   a lagging sway down the tail, drifts the head when nothing is
//   happening, and leans the body into a turn - all additive, all
//   applied AFTER the Animator has written its pose for the frame, so
//   the stride is dressed rather than fought.
//
// TrexVfx is the other half: dust off every footfall, and off the roar
// a ring, a breath and a burst of grit. Everything here is local,
// everything is a child of the animal, everything goes when it does.
// ---------------------------------------------------------------------------

public sealed class TrexProcedural : MonoBehaviour
{
    // Ground one full cycle covers before the animal has told us any
    // better. An eleven and a half metre tyrannosaur with two and a
    // half metre legs plants a footprint roughly two metres ahead of
    // the last one, so a cycle of two steps is a little under four.
    private const float SeedWalkStride = 3.8f;
    private const float SeedRunStride  = 6.5f;

    // Sanity bounds on what a foot can tell us. Below these and the
    // measurement is noise; above them and it measured something that
    // was not a stride at all (a teleport, a fall, a rebuild).
    private const float MinStride = 1.5f;
    private const float MaxStride = 24f;

    // The clips' own lengths, read off the bundle as it was built:
    // Trex_Loop 1.58 s, Trex_Run 0.87 s (the loop retimed by 0.55).
    private const float ClipWalk = 1.58f;
    private const float ClipRun  = 0.87f;

    // How far the head is allowed to swing away from where the body
    // is already pointing. Generous enough to look at you beside its
    // own flank, tight enough that a neck never reads as broken.
    private const float HuntYaw   = 44f;
    private const float HuntPitch = 22f;
    private const float ScanYaw   = 15f;
    private const float ScanPitch = 6f;

    // How far the body banks into a turn. Four and a half degrees is
    // the difference between an animal turning and a prop rotating.
    private const float MaxLean = 4.5f;

    private Animator    anim;
    private Transform   head;
    private Transform   neck;
    private Transform   muzzle;          // the jaw: marks where the face points
    private Transform[] feet = new Transform[2];
    private Transform[] tail = new Transform[6];

    private TrexVfx vfx;

    private bool ready;

    private Vector3 prevPos;
    private float   speed;
    private float   azimuth;
    private float   lean;
    private float   scan;

    private float walkStride = SeedWalkStride;
    private float runStride  = SeedRunStride;

    // Where the room says the animal is looking and whether it has
    // noticed anybody at all. Console.TrexAnimate pushes both: the
    // owner knows because it is chasing the local player, everyone
    // else reads the quarry off the sync packet.
    private Vector3 quarry;
    private bool    hunting;

    // Which of the three clips is up, -1 until the first frame.
    private int mode = -1;

    // One full cycle, as a fraction, walked at ground speed - which
    // is the same rate the clip is being run at, so the two never
    // drift apart and the dust lands on the footfalls.
    private float phase;
    private float clipWalk = ClipWalk;
    private float clipRun  = ClipRun;

    // Per-foot bookkeeping for the stride measurement.
    private struct FootTrack
    {
        public Vector3 Prev;         // where it was last frame
        public Vector3 Planted;      // where the BODY was at its last touchdown
        public float   Peak;         // fastest it has moved since then
        public float   TouchTime;    // when that touchdown happened
        public bool    Armed;        // has it had a real swing since?
        public bool    HasTouch;     // has it ever touched down?
    }

    private readonly FootTrack[] track = { new FootTrack(), new FootTrack() };

    private void LateUpdate()
    {
        if (!Ensure())
            return;

        float dt = Time.deltaTime;

        if (dt <= 0f)
            return;

        // --- how fast is it actually travelling? -----------------------
        Vector3 here = transform.position;
        Vector3 step = here - prevPos;
        step.y = 0f;

        speed = Mathf.Lerp(speed, step.magnitude / dt, 1f - Mathf.Exp(-9f * dt));
        prevPos = here;

        // --- which clip is up? ----------------------------------------
        AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
        int now = info.IsName("Roar") ? 1 : info.IsName("Run") ? 2 : 0;

        if (now != mode)
        {
            // Both the clip and the phase restart together, so a
            // footfall is a footfall the frame after a state change
            // and not half a cycle out of step with the leg.
            mode  = now;
            phase = 0f;

            if (mode == 1 && vfx != null)
                vfx.Roar(MuzzlePosition(), FaceDirection());
        }

        // --- run the clip at the rate the ground demands ---------------
        //
        // One cycle must cover exactly one stride of ground, so the
        // clip plays at (its own length) x (ground speed) / (stride).
        // Get the stride wrong and the feet slide; measure it off the
        // animal's own footfalls and they do not.
        if (mode == 1)
        {
            anim.speed = 1f;                // the roar is the roar
        }
        else
        {
            float stride = mode == 2 ? runStride : walkStride;
            float clip   = mode == 2 ? clipRun : clipWalk;

            anim.speed = Mathf.Clamp(clip * speed / Mathf.Max(stride, 0.5f), 0.2f, 3f);
        }

        // --- where does the foot land? --------------------------------
        if (mode != 1)
            MeasureFeet(dt);

        // --- the stride phase, which drives the dust ------------------
        float strideNow = mode == 2 ? runStride : walkStride;
        float previous  = phase;

        phase += (speed * dt) / Mathf.Max(strideNow, 0.5f);

        if (phase >= 1f)
            phase -= Mathf.Floor(phase);

        if (mode != 1 && vfx != null)
        {
            if (Crossed(previous, phase, 0.25f))
                vfx.Footfall(FootSpot(-1f), speed);

            if (Crossed(previous, phase, 0.75f))
                vfx.Footfall(FootSpot(1f), speed);
        }

        // --- then dress the pose the clip just wrote ------------------
        Look(dt);
        Sway();
        Bank(dt);
    }

    // Called by Console.TrexAnimate every frame: who the animal is
    // hunting and whether it knows it. Nothing else about the hunt is
    // pushed, because everything else can be read off the Animator.
    public void SetQuarry(Vector3 target, bool aware)
    {
        quarry  = target;
        hunting = aware;
    }

    // -------------------------------------------------------------------
    // SETUP
    // -------------------------------------------------------------------

    private bool Ensure()
    {
        if (ready)
            return true;

        if (anim == null)
        {
            anim = GetComponent<Animator>();

            if (anim == null)
                anim = GetComponentInChildren<Animator>(true);
        }

        if (anim == null)
            return false;                   // not our asset, try again later

        if (head == null)   head   = Bone("Head");
        if (neck == null)   neck   = Bone("Neck");
        if (muzzle == null) muzzle = Bone("jaw");

        if (feet[0] == null) feet[0] = Bone("Foot.L");
        if (feet[1] == null) feet[1] = Bone("Foot.R");

        for (int i = 0; i < tail.Length; i++)
            if (tail[i] == null)
                tail[i] = Bone("Tail" + (i + 2));

        vfx = GetComponent<TrexVfx>();

        prevPos = transform.position;
        azimuth = Azimuth();

        ready = true;

        return true;
    }

    private Transform Bone(string name) => Bone(transform, name);

    private static Transform Bone(Transform root, string name)
    {
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);

            if (child.name == name)
                return child;

            Transform found = Bone(child, name);

            if (found != null)
                return found;
        }

        return null;
    }

    // -------------------------------------------------------------------
    // THE STRIDE MEASUREMENT
    //
    // A foot is planted when it is not going anywhere: its WORLD
    // velocity collapses while the body carries on. Catch that moment,
    // remember where the body was, and the distance to where it was at
    // the PREVIOUS touchdown of the SAME foot is one whole cycle of
    // ground. Nothing about it is guessed - and if the bone turns out
    // to be an IK target that never moves, no touchdown is ever
    // armed and the seed number simply stands.
    // -------------------------------------------------------------------

    private void MeasureFeet(float dt)
    {
        for (int i = 0; i < 2; i++)
        {
            Transform foot = feet[i];

            if (foot == null)
                continue;

            FootTrack t = track[i];

            Vector3 now = foot.position;
            now.y = 0f;

            float moved = Vector3.Distance(now, t.Prev) / dt;
            t.Prev = now;

            // Slow enough to be standing on the ground...
            float trigger = Mathf.Max(0.35f, 0.45f * speed);

            if (moved > trigger)
            {
                t.Armed = true;
                t.Peak  = Mathf.Max(t.Peak, moved);
            }
            else if (t.Armed
                     && t.Peak > trigger * 1.6f
                     && Time.time - t.TouchTime > 0.35f
                     && speed > 0.6f)
            {
                // Touchdown - and only now is there anything to read.
                if (t.HasTouch)
                {
                    float cycle = Vector3.Distance(
                            Flat(t.Planted), Flat(transform.position));

                    if (cycle > MinStride && cycle < MaxStride)
                    {
                        if (mode == 2)
                            runStride  = Mathf.Lerp(runStride, cycle, 0.15f);
                        else
                            walkStride = Mathf.Lerp(walkStride, cycle, 0.15f);
                    }
                }

                t.Planted  = transform.position;
                t.HasTouch = true;
                t.TouchTime = Time.time;
                t.Peak     = 0f;
                t.Armed    = false;
            }

            track[i] = t;
        }
    }

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;

        return v;
    }

    // True when the phase has just stepped over a mark, including
    // across the wrap at one whole cycle.
    private static bool Crossed(float from, float to, float mark)
    {
        if (from == to)
            return false;

        if (from < to)
            return from < mark && to >= mark;

        return from < mark || to >= mark;
    }

    private Vector3 FootSpot(float side)
    {
        Transform foot = side < 0f ? feet[0] : feet[1];

        if (foot != null)
            return foot.position;

        // No bones worth trusting: stand the puff where the animal
        // is standing, one stride's worth of width either side.
        return transform.position + transform.right * (0.8f * side)
                                   + transform.forward * 1.2f;
    }

    // -------------------------------------------------------------------
    // THE LOOK
    //
    // The face direction is measured, not assumed: it is the line from
    // the head bone to the JAW bone, which is the snout no matter how
    // the rig happens to have oriented its axes. The correction is
    // then a single world-space swing, taken off the neck first and
    // whatever is left off the head, so the two together never exceed
    // the limit.
    // -------------------------------------------------------------------

    private Vector3 MuzzlePosition()
    {
        if (muzzle != null)
            return muzzle.position;

        if (head != null)
            return head.position + head.forward * 1.2f;

        return transform.position + transform.up * 4.5f + transform.forward * 3f;
    }

    private Vector3 FaceDirection()
    {
        if (muzzle != null && head != null)
        {
            Vector3 along = muzzle.position - head.position;

            if (along.sqrMagnitude > 0.0001f)
                return along.normalized;
        }

        return head != null ? head.forward : transform.forward;
    }

    private void Look(float dt)
    {
        if (head == null)
            return;

        float yaw;
        float pitch;
        float limit;

        if (hunting && mode != 1)
        {
            // Chasing: everything the head has, inside a sane arc.
            Vector3 local = Quaternion.Inverse(transform.rotation) * (quarry - head.position);
            float   flat  = Mathf.Sqrt(local.x * local.x + local.z * local.z);

            yaw   = Mathf.Clamp(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg,
                                -HuntYaw, HuntYaw);
            pitch = Mathf.Clamp(Mathf.Atan2(-local.y, flat) * Mathf.Rad2Deg,
                                -HuntPitch, HuntPitch);

            limit = HuntYaw;
        }
        else if (mode == 1)
        {
            // Roaring: the clip owns the head, and it has thrown it
            // back at the sky. Anything this layer adds would only
            // fight a pose that is already doing its job.
            return;
        }
        else
        {
            // Nothing to hunt: it looks around the way anything alive
            // does when it is walking somewhere with no reason to.
            scan += dt * 0.37f;

            yaw   = Mathf.Sin(scan) * ScanYaw
                    + Mathf.Sin(scan * 0.61f + 1.3f) * (ScanYaw * 0.4f);
            pitch = Mathf.Sin(scan * 0.77f + 0.4f) * ScanPitch;

            limit = ScanYaw * 1.6f;
        }

        Vector3 current = FaceDirection();
        Vector3 wanted  = Quaternion.Euler(pitch, yaw, 0f) * transform.forward;

        float angle = Vector3.Angle(current, wanted);

        if (angle < 0.05f)
            return;

        Vector3 axis = Vector3.Cross(current, wanted);

        if (axis.sqrMagnitude < 0.000001f)
            return;

        axis.Normalize();

        // The neck takes the first half of the swing and the head
        // finishes it, which is how a real one turns: the base of the
        // neck leads, the skull follows.
        float wanted_angle = Mathf.Min(angle, limit);

        if (neck != null)
        {
            neck.rotation = Quaternion.AngleAxis(wanted_angle * 0.45f, axis)
                            * neck.rotation;

            // The neck has moved, so the face has moved with it -
            // whatever it still needs is exactly what is left.
            Vector3 after  = FaceDirection();
            float   left   = Vector3.Angle(after, wanted);
            Vector3 axis2  = Vector3.Cross(after, wanted);

            if (axis2.sqrMagnitude > 0.000001f && left > 0.05f)
                head.rotation = Quaternion.AngleAxis(
                        Mathf.Min(left, limit), axis2.normalized) * head.rotation;
        }
        else
        {
            head.rotation = Quaternion.AngleAxis(wanted_angle, axis) * head.rotation;
        }
    }

    // -------------------------------------------------------------------
    // THE TAIL
    //
    // A sine laid down the chain with each bone a sixth of a beat
    // behind the one before it, so the wave travels tip-ward instead
    // of the whole tail swinging as one stiff plank. The offset is
    // composed in the BODY's frame rather than the bone's, because a
    // rig's tail bones are oriented along the bone and a yaw about
    // them would twist the tail like a rope instead of swaying it.
    // -------------------------------------------------------------------

    private void Sway()
    {
        if (tail.Length == 0)
            return;

        Quaternion bodyRot = transform.rotation;
        Quaternion back    = Quaternion.Inverse(bodyRot);

        float drive = Mathf.Clamp01(speed / 4.5f);

        for (int i = 0; i < tail.Length; i++)
        {
            Transform bone = tail[i];

            if (bone == null)
                continue;

            float depth = (i + 1) / (float)tail.Length;
            float beat  = Time.time * (1.5f + 1.6f * drive) - i * 0.55f;

            float swing = Mathf.Sin(beat) * (3.2f + 7.5f * drive) * depth;
            float lift  = Mathf.Sin(beat * 0.5f + 1.1f) * (1.4f + 2.2f * drive) * depth;

            // Turning whips the tail out to the outside of the turn.
            swing += lean * 2.4f * depth;

            Quaternion offset = bodyRot * Quaternion.Euler(lift, swing, 0f) * back;

            bone.rotation = offset * bone.rotation;
        }
    }

    // -------------------------------------------------------------------
    // THE BANK
    //
    // Lean into the turn. The rate is taken off the direction the
    // body is FACING rather than its euler yaw, because this layer
    // rolls the body itself and a euler read back after a roll is
    // contaminated by its own output.
    // -------------------------------------------------------------------

    private float Azimuth()
    {
        Vector3 forward = transform.forward;
        forward.y = 0f;

        if (forward.sqrMagnitude < 0.0001f)
            return 0f;

        forward.Normalize();

        return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
    }

    private void Bank(float dt)
    {
        float now  = Azimuth();
        float rate = Mathf.DeltaAngle(azimuth, now) / dt;

        azimuth = now;

        // Positive yaw is a turn to the right; a body leaning INTO
        // that tips its own top to the right, which is a NEGATIVE
        // roll about its forward axis.
        float wanted = Mathf.Clamp(-rate * 0.16f, -MaxLean, MaxLean);

        lean = Mathf.Lerp(lean, wanted, 1f - Mathf.Exp(-6f * dt));

        if (Mathf.Abs(lean) < 0.02f)
            return;

        transform.rotation = Quaternion.AngleAxis(lean, transform.forward)
                             * transform.rotation;
    }
}

// ---------------------------------------------------------------------------
// DUST, RING AND BREATH
//
// One particle system for all of it - dust and breath differ only in
// tint, speed and how long they live - plus a ring that only exists
// for the three quarters of a second after a roar. The ring is
// billboarded to whoever is looking, because a shockwave that is
// edge-on to the camera is a line, and a line is nothing.
// ---------------------------------------------------------------------------

public sealed class TrexVfx : MonoBehaviour
{
    private const float RingLife = 0.75f;

    private ParticleSystem air;
    private Material       airMat;
    private Material       ringMat;
    private GameObject     ring;

    private float  ringAge = RingLife;
    private float  breathIn;
    private int    breaths;
    private bool   ready;

    // Where the roar came out of and which way it was going, kept so
    // the breath leaves the MOUTH rather than the animal's centre.
    private Vector3 breathFrom;
    private Vector3 breathDir;
    private bool    hasBreath;

    private static Texture2D puffTex;
    private static Texture2D ringTex;

    private void LateUpdate()
    {
        if (!Ensure())
            return;

        float dt = Time.deltaTime;

        if (dt <= 0f)
            return;

        // The breath comes out in puffs over the first half second of
        // the roar, not all at once: a single burst is a ball, three
        // of them are an exhalation.
        if (breaths > 0)
        {
            breathIn -= dt;

            if (breathIn <= 0f)
            {
                breaths--;
                breathIn = 0.22f;
                EmitBreath();
            }
        }

        if (ringAge >= RingLife)
        {
            if (ring != null && ring.activeSelf)
                ring.SetActive(false);

            return;
        }

        ringAge += dt;

        if (ring == null)
            return;

        float t = Mathf.Clamp01(ringAge / RingLife);
        float e = 1f - Mathf.Pow(1f - t, 2.2f);         // ease out

        ring.transform.localScale = Vector3.one * Mathf.Lerp(0.7f, 11f, e);

        Camera cam = Camera.main;

        if (cam != null)
            ring.transform.rotation =
                    Quaternion.LookRotation(ring.transform.position - cam.transform.position);

        SetAlpha(ringMat, new Color(1f, 0.86f, 0.62f,
                                    Mathf.Pow(1f - t, 1.6f) * 0.85f));
    }

    // Called by TrexProcedural the moment the roar clip comes up.
    public void Roar(Vector3 mouth, Vector3 face)
    {
        if (!Ensure())
            return;

        ringAge  = 0f;
        breaths  = 3;
        breathIn = 0f;

        breathFrom  = mouth;
        breathDir   = face.sqrMagnitude > 0.0001f
                              ? face.normalized
                              : transform.forward;
        hasBreath   = true;

        if (ring != null)
        {
            ring.transform.position = mouth;
            ring.SetActive(true);
        }

        // The weight of an animal this size landing on its hind legs
        // throws its own dust out from under it.
        Vector3 ground = transform.position;

        for (int i = 0; i < 24; i++)
        {
            float angle = Random.Range(0f, 360f) * Mathf.Deg2Rad;
            float kick  = Random.Range(1.2f, 3.4f);

            Puff(ground + new Vector3(Mathf.Cos(angle) * 0.9f, 0.15f,
                                      Mathf.Sin(angle) * 0.9f),
                 new Vector3(Mathf.Cos(angle) * kick, Random.Range(0.3f, 1.1f),
                             Mathf.Sin(angle) * kick),
                 Random.Range(0.35f, 0.75f),
                 Random.Range(1.1f, 1.9f),
                 new Color(0.66f, 0.60f, 0.47f, 0.55f));
        }
    }

    // Called on the footfalls TrexProcedural works out from the stride.
    public void Footfall(Vector3 at, float force)
    {
        if (!Ensure())
            return;

        int   count = Mathf.Clamp(4 + (int)(force * 1.7f), 4, 12);
        float size  = 0.26f + Mathf.Clamp01(force / 5f) * 0.34f;

        for (int i = 0; i < count; i++)
        {
            float angle = Random.Range(0f, 360f) * Mathf.Deg2Rad;
            float kick  = Random.Range(0.35f, 1.1f) + force * 0.16f;

            Puff(at + new Vector3(Random.Range(-0.25f, 0.25f), 0.06f,
                                  Random.Range(-0.25f, 0.25f)),
                 new Vector3(Mathf.Cos(angle) * kick, Random.Range(0.15f, 0.7f),
                             Mathf.Sin(angle) * kick),
                 size * Random.Range(0.7f, 1.3f),
                 Random.Range(0.7f, 1.4f),
                 new Color(0.68f, 0.62f, 0.49f, Random.Range(0.34f, 0.58f)));
        }
    }

    private void EmitBreath()
    {
        if (air == null)
            return;

        Vector3 from = hasBreath
                       ? breathFrom
                       : transform.position + transform.up * 4.4f
                                             + transform.forward * 3.2f;

        Vector3 ahead = hasBreath ? breathDir : transform.forward;
        Vector3 up    = Vector3.up;
        Vector3 side  = Vector3.Cross(up, ahead).normalized;

        if (side.sqrMagnitude < 0.0001f)
            side = transform.right;

        for (int i = 0; i < 7; i++)
        {
            Vector3 burst = ahead * Random.Range(2.2f, 4.4f)
                            + up * Random.Range(-0.2f, 0.7f)
                            + side * Random.Range(-0.9f, 0.9f);

            Puff(from + side * Random.Range(-0.3f, 0.3f)
                       + up * Random.Range(-0.2f, 0.2f),
                 burst,
                 Random.Range(0.4f, 0.95f),
                 Random.Range(1.0f, 1.7f),
                 new Color(0.90f, 0.95f, 1f, Random.Range(0.30f, 0.50f)));
        }
    }

    private void Puff(Vector3 at, Vector3 velocity, float size, float life, Color tint)
    {
        if (air == null)
            return;

        ParticleSystem.EmitParams p = new ParticleSystem.EmitParams
        {
            position      = at,
            velocity      = velocity,
            startSize     = size,
            startLifetime = life,
            startColor    = tint,
            rotation      = Random.Range(0f, 360f),
        };

        air.Emit(p, 1);
    }

    // -------------------------------------------------------------------

    private bool Ensure()
    {
        if (ready)
            return true;

        air = GetComponentInChildren<ParticleSystem>(true);

        if (air == null)
        {
            GameObject go = new GameObject("RIFTIX_TrexAir");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;

            air = go.AddComponent<ParticleSystem>();

            ParticleSystem.MainModule main = air.main;
            main.loop            = true;
            main.playOnAwake     = true;
            main.duration        = 5f;
            main.startSpeed      = 0f;
            main.startSize       = 1f;
            main.startLifetime   = 1f;
            main.startRotation   = new ParticleSystem.MinMaxCurve(0f, 360f);
            main.startColor      = Color.white;
            main.maxParticles    = 320;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0f;
            main.scalingMode     = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode     = ParticleSystemCullingMode.AlwaysSimulate;

            ParticleSystem.EmissionModule emission = air.emission;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(0f);

            // Everything here is emitted by hand, so the shape module
            // is only used for its default cone angle - which never
            // applies, because every particle arrives with its own
            // position and velocity.
            ParticleSystem.ShapeModule shape = air.shape;
            shape.enabled = false;

            // Puffs that hang rather than fly off: the velocity bleeds
            // away, which is the whole difference between dust and
            // shrapnel.
            ParticleSystem.LimitVelocityOverLifetimeModule limit =
                    air.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.limit   = 8f;
            limit.drag    = 1.7f;

            ParticleSystem.SizeOverLifetimeModule grow = air.sizeOverLifetime;
            grow.enabled = true;
            grow.size = new ParticleSystem.MinMaxCurve(
                    1f, AnimationCurve.Linear(0f, 0.55f, 1f, 1.3f));

            ParticleSystem.ColorOverLifetimeModule fade = air.colorOverLifetime;
            fade.enabled = true;

            Gradient cloud = new Gradient();
            cloud.SetKeys(
                    new GradientColorKey[]
                    {
                            new GradientColorKey(Color.white, 0f),
                            new GradientColorKey(Color.white, 0.55f),
                            new GradientColorKey(Color.white, 1f),
                    },
                    new GradientAlphaKey[]
                    {
                            new GradientAlphaKey(0f,   0f),
                            new GradientAlphaKey(1f,   0.12f),
                            new GradientAlphaKey(0.75f, 0.6f),
                            new GradientAlphaKey(0f,   1f),
                    });

            fade.color = new ParticleSystem.MinMaxGradient(cloud);

            airMat = AirMaterial(PuffTexture(), false);

            if (airMat != null)
            {
                ParticleSystemRenderer renderer = air.GetComponent<ParticleSystemRenderer>();

                if (renderer != null)
                {
                    renderer.material   = airMat;
                    renderer.renderMode = ParticleSystemRenderMode.Billboard;

                    RiftixMaterialCleaner cleaner =
                            renderer.GetComponent<RiftixMaterialCleaner>();

                    if (cleaner == null)
                        cleaner = renderer.gameObject.AddComponent<RiftixMaterialCleaner>();

                    cleaner.Track(airMat);
                }
            }
        }

        // The ring only exists while it is expanding. A primitive so
        // there is a mesh to put the texture on - a bare GameObject
        // has no renderer and would expand quite happily while being
        // completely invisible.
        ring = GameObject.CreatePrimitive(PrimitiveType.Quad);
        ring.name = "RIFTIX_TrexRoar";
        ring.transform.SetParent(transform, false);
        ring.transform.localScale = Vector3.one * 0.7f;

        Collider ringCollider = ring.GetComponent<Collider>();

        if (ringCollider != null)
            Destroy(ringCollider);

        ringMat = AirMaterial(RingTexture(), true);

        if (ringMat != null)
        {
            Renderer renderer = ring.GetComponent<Renderer>();

            if (renderer != null)
            {
                renderer.material = ringMat;

                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows    = false;
                renderer.lightProbeUsage   = LightProbeUsage.Off;

                RiftixMaterialCleaner cleaner =
                        renderer.GetComponent<RiftixMaterialCleaner>();

                if (cleaner == null)
                    cleaner = renderer.gameObject.AddComponent<RiftixMaterialCleaner>();

                cleaner.Track(ringMat);
            }
        }

        ring.SetActive(false);
        ready = true;

        return true;
    }

    private static void SetAlpha(Material mat, Color tint)
    {
        if (mat == null)
            return;

        if (mat.HasProperty("_BaseColor"))
            mat.SetColor("_BaseColor", tint);

        if (mat.HasProperty("_Color"))
            mat.SetColor("_Color", tint);
    }

    // One transparent surface, set up the way URP wants one set up.
    // The chain can end on the sprite shader, which has no switches at
    // all, so every property is behind a HasProperty and the worst
    // case is an alpha-blended ring where an additive one was wanted.
    private static Material AirMaterial(Texture2D tex, bool additive)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                        ?? Shader.Find("Universal Render Pipeline/Unlit")
                        ?? Shader.Find("Particles/Standard Unlit")
                        ?? Shader.Find("Sprites/Default");

        if (shader == null)
            return null;

        Material mat = new Material(shader);

        if (mat.HasProperty("_BaseMap"))   mat.SetTexture("_BaseMap", tex);
        if (mat.HasProperty("_MainTex"))   mat.SetTexture("_MainTex", tex);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        if (mat.HasProperty("_Color"))     mat.SetColor("_Color", Color.white);

        if (mat.HasProperty("_Surface"))
        {
            mat.SetFloat("_Surface", 1f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)(additive ? BlendMode.One
                                                  : BlendMode.OneMinusSrcAlpha));
            mat.SetInt("_ZWrite", 0);

            if (mat.HasProperty("_Cull"))
                mat.SetFloat("_Cull", 0f);

            mat.renderQueue = (int)RenderQueue.Transparent;
        }

        return mat;
    }

    // -------------------------------------------------------------------
    // TEXTURES - both RGBA, because both of them ARE alpha. Written as
    // RGB the puff would be a white square and the ring a white plate.
    // -------------------------------------------------------------------

    private static Texture2D Tex(Color[] px, int n)
    {
        Texture2D tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
        tex.wrapMode   = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        tex.SetPixels(px);
        tex.Apply(false, true);

        return tex;
    }

    private static Texture2D PuffTexture()
    {
        if (puffTex != null)
            return puffTex;

        const int n = 64;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = (x + 0.5f) / n - 0.5f;
            float v = (y + 0.5f) / n - 0.5f;
            float r = Mathf.Sqrt(u * u + v * v) * 2f;

            float a = Mathf.Clamp01(1f - r);
            a = a * a * (3f - 2f * a);

            // Grain, so it is a cloud and not a disc: dust has lumps.
            float grain = 0.70f + 0.30f * Mathf.PerlinNoise(
                    u * 11f + 4.7f, v * 11f + 1.3f);

            px[y * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a * grain));
        }

        return puffTex = Tex(px, n);
    }

    private static Texture2D RingTexture()
    {
        if (ringTex != null)
            return ringTex;

        const int n = 128;
        Color[] px = new Color[n * n];

        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = (x + 0.5f) / n - 0.5f;
            float v = (y + 0.5f) / n - 0.5f;
            float d = Mathf.Sqrt(u * u + v * v) * 2f;

            // A band with a soft outside and a soft inside - the
            // outside matters most, because that is the edge the eye
            // reads as the front of the wave.
            float band = Mathf.Exp(-Mathf.Pow((d - 0.68f) / 0.14f, 2f));
            float wash = Mathf.Exp(-Mathf.Pow(d / 0.5f, 2f)) * 0.22f;

            px[y * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(band + wash));
        }

        return ringTex = Tex(px, n);
    }
}
