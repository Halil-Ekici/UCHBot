// CharSim.cs - standalone simulator of the Ultimate Chicken Horse character movement.
// Pure C# (no UnityEngine). One call to CharSim.Step == one FixedUpdate (1/60 s).
//
// PORTED from decompiled Character.cs (line numbers of the decompiled file):
//   5073-5200  ReceiveEvent: left/right analog, response-time reset on a fresh press, jump press edge
//              (jumpDown) incl. the 0.1 s re-press lockout (lastJumpDownTimer), sprint.
//   2518-2541  left/right response timers.
//   2570-2636  justLanded, onGround, onWall decision (uses velocity of two frames ago, previousPreviousVX).
//   3093-3136  jump grace (coyote) timer, wall stick timer, movedFromWall, head bump cancels "jumping".
//   3145-3245  ground movement: accel, turn-around friction, stop friction, StopSpeed, speed cap, sprint.
//   3295-3389  air movement: response-time curve, AirInertia, wall-jump inertia modifiers, wall stick,
//              wall slide pressure, air speed cap.
//   3444-3646  jump start, pre-jump buffer, coyote jump, variable jump height (loGravity / VelocityPeak),
//              wall jump. (Branch 3396-3443 "forcedJump" is never entered: forcedJump is only set by
//              impulses/cannons.)
//   3647-3650  Fall() call;  4158-4207 Fall(): gravity curve, jump-cap transition, ground gravity,
//              wall slide terminal velocities (up/down input), fall terminal velocity.
//   3796-3810  VMax clamp.   3820-3832 feet: cancel downward speed + snap to ground.
//   3846-3885  wall contact: zero vx / snap to wall when not pushing away.
//   3889-3892  previousVX / previousPreviousVX bookkeeping.
//   Modifiers.cs: Gravity 64.8, JumpSpeed 19, DefaultSprintExtraSpeed 0.6, WallJumpHorizontalPush 1,
//              WallJumpVerticalPush 19 (all "no modifiers applied" values), MaxAirJumps 0.
//
// LEFT OUT (treated as absent): jetpack, zombie/ghost, death/agony motion, boost/cannon, impulses,
//   physics modifiers from blocks (conveyor base motion, ice/honey friction, wind, black hole, gravity
//   modifiers), crouch/look-up/dance (do not hold "down" on the ground: the game would crouch),
//   mirrored controls, player-player collisions, air jumps (MaxAirJumps = 0 without game modifiers),
//   the "gap lifter" (2591-2596, 3833-3845: while sprinting faster than 8.5 the character floats over
//   narrow gaps; ray geometry unknown), networking, animation, sound.
//
// APPROXIMATED (not game code):
//   * The Unity Rigidbody2D + capsule colliders are replaced by one AABB (half-width 0.43, feet y-0.44,
//     top y+1.19) moved X then Y with bisection against ISimWorld.Solid. A blocked axis zeroes that
//     velocity component (the game re-reads rigidbody velocity every frame, so collisions do the same).
//   * The raycast sensors (Feet/Left/Right, CharacterRaycaster.cs) and the Head trigger are replaced by
//     thin AABB probes just outside the body (sizes in CharParams: groundSense, wallSense, headSense,
//     wallProbeLo/Hi, headHalfWidth). Their real ray anchors/lengths are serialized in the prefab and
//     unknown. The feet probe is as wide as the body (the real feet rays are narrower, about +-0.33,
//     and the real capsule slides off corners).
//   * Every Solid counts as a wall you can slide on (the game distinguishes "NotWall" solids).
//   * Sensors are evaluated at the end of Step for the new position and cached in the state; the next
//     Step consumes them, which is the same order as the game (RaycastUpdate, then fullUpdate).
using System;

namespace UCHBot
{
    public struct SimInput
    {
        public float left, right;   // analog 0..1
        public float up, down;      // only used to slow down / speed up a wall slide
        public bool jump, sprint;
    }

    public struct SimState
    {
        // kinematics (x,y = character transform position; feet are 0.44 below y)
        public float x, y, vx, vy;

        // sensors for the CURRENT position (what the game's raycasters will report on the next update)
        public bool onGround;       // Feet.Colliding
        public bool onWallLeft;     // Left.Colliding  (solid directly to the left)
        public bool onWallRight;    // Right.Colliding (solid directly to the right)
        public bool headBump;       // Head.Colliding
        public bool dead;           // body overlapped a hazard

        // game logic flags as of the last executed update
        public bool wasOnGround;    // Character.onGround
        public bool onWall;         // Character.onWall (wall sliding / wall-jump allowed)
        public bool jumping;        // rising part of a held jump (low gravity phase)
        public bool canJump;
        public bool loGravity;
        public bool movedFromWall;
        public bool jumpHeld;       // previous jump button state

        // timers etc.
        public float leftInput, rightInput;             // previous analog values (press-edge detection)
        public float leftResponseTime, rightResponseTime;
        public float prevVX, prevPrevVX;                // commanded vx of the last two updates
        public float jumpGraceTimer;                    // time since leaving the ground (coyote)
        public float preJumpGraceTimer;                 // jump buffer
        public float wallStickTimer;
        public float timeSinceJump;
        public float gravityTransitionTime;
        public float airInertiaModifierL, airInertiaModifierR;
        public float lastJumpDownTimer;
        public float frozen;        // isinlanma: kalan donma suresi (oyun karakteri dondurur, hizini saklar)
        public float warpCool;      // isinlanmadan sonra portallarin yeniden hazir olmasina kalan sure
        public bool jet;            // Character.HasJetpack
        public int facing;          // Character.facing (-1 / 1); jetpack zorunlu yatay hizi bu yone
    }

    public interface ISimWorld
    {
        /// <summary>True if the open box (minx,miny)-(maxx,maxy) overlaps any solid.</summary>
        bool Solid(float minx, float miny, float maxx, float maxy);
        /// <summary>True if the open box overlaps any hazard.</summary>
        bool Hazard(float minx, float miny, float maxx, float maxy);
    }

    /// <summary>Optional: worlds with teleporters move the character when its body enters one.</summary>
    public interface ISimWarp
    {
        bool TryWarp(ref SimState s, CharParams p);
    }

    /// <summary>Optional: worlds with moving solids report the velocity of the ground under a box.</summary>
    public interface ISimCarrier
    {
        void Carry(float minx, float miny, float maxx, float maxy, out float vx, out float vy);
    }

    public class CharParams
    {
        public float dt = 1f / 60f;

        // --- Jetpack (Modifiers.cs "Basic Jetpack") ---
        public float JetThrust = 110f, JetJumpMod = 0.2f, JetWallJumpMod = 0.2f, JetForced = 0.9f;
        public Func<float, float> JetVelMod = v => 1f;   // jetpackVelocityModifier(vy)

        // --- Character fields (data/character.txt) ---
        public float RunSpeed = 8f;
        public float RunAccel = 3.6f;
        public float StopSpeed = 1f;
        public float AirInertia = 1.13f;
        public float GroundFrictionForce = 150f;
        public float WallFrictionForce = 140f;
        public float VelocityPeak = 7.73f;
        public float JumpGraceTime = 0.1f;
        public float PreJumpGraceTime = 0.3f;
        public float loGravityMod = 0.5f;
        public float GravityModOnGround = 3f;
        public float FallTerminalVelocity = 20f;
        public float SlideTerminalVelocity = 7f;
        public float FastSlideTerminalVelocity = 11f;
        public float SlowSlideTerminalVelocity = 2f;
        public float WallStickTime = 0.2f;
        public float WallJumpInertiaModifier = 0.5f;
        public float WallSlidePressure = 0.1f;
        public float VMaxX = 100f, VMaxY = 20f;
        public float minHorizontalWallStickSpeed = 0.1f;
        public float JumpDownLockout = 0.1f;            // lastJumpDownTimer > 0.1 (ReceiveEvent)

        // --- Modifiers.cs (values with no game modifiers applied) ---
        public float Gravity = 64.8f;
        public float JumpSpeed = 19f;
        public float DefaultSprintExtraSpeed = 0.6f;
        public float WallJumpHorizontalPush = 1f;
        public float WallJumpVerticalPush = 19f;

        // --- curves; inject the real AnimationCurve.Evaluate in game ---
        public Func<float, float> GravityCurve;             // input: vy
        public Func<float, float> JumpCapTransitionTime;    // input: timeSinceJump
        public Func<float, float> ResponseTimeModifier;     // input: max(left,right response time)
        public Func<float, float> analogueModifier;         // input: |right-left|

        // --- body box and probes (approximation, not game code) ---
        public float halfWidth = 0.43f;
        public float feetOffset = 0.44f;        // feet at y - feetOffset
        public float topOffset = 1.19f;         // top at y + topOffset
        public float skin = 0.005f;             // box is shrunk by this on the axis it is not moving along
        public float groundSense = 0.05f;       // feet probe depth below the feet
        public float wallSense = 0.05f;         // side probe width
        public float wallProbeLo = -0.24f;      // side probe vertical range relative to y
        public float wallProbeHi = 0.99f;
        public float headSense = 0.03f;
        public float headHalfWidth = 0.26f;

        /// <summary>Defaults: linear interpolation between the known curve keys (tangents unknown).</summary>
        public CharParams()
        {
            GravityCurve = Curve.Linear(new[] { 0f, 4.03f, 12.166f }, new[] { 1f, 1.288f, 3.359f });
            JumpCapTransitionTime = Curve.Linear(new[] { 0f, 0.57f }, new[] { 0.04f, 0.49f });
            ResponseTimeModifier = Curve.Linear(new[] { 0f, 0.36f }, new[] { 0.66f, 1f });
            analogueModifier = Curve.Linear(new[] { 0.146f, 0.147f, 0.571f, 0.902f }, new[] { 0f, 0f, 0.203f, 1f });
        }

        /// <summary>
        /// Same constants, but the three curves use cubic Hermite segments with tangents FITTED to
        /// data/calib.csv (not read from the game): JumpCapTransitionTime and ResponseTimeModifier with
        /// zero tangents at both keys (ease in/out), GravityCurve with tangents 0, 0.10, 0.045.
        /// </summary>
        public static CharParams Calibrated()
        {
            var p = new CharParams();
            p.GravityCurve = Curve.Hermite(new[] { 0f, 4.03f, 12.166f }, new[] { 1f, 1.288f, 3.359f }, new[] { 0f, 0.10f, 0.045f });
            p.JumpCapTransitionTime = Curve.Hermite(new[] { 0f, 0.57f }, new[] { 0.04f, 0.49f }, new[] { 0f, 0f });
            p.ResponseTimeModifier = Curve.Hermite(new[] { 0f, 0.36f }, new[] { 0.66f, 1f }, new[] { 0f, 0f });
            return p;
        }
    }

    /// <summary>Curve builders (clamped outside the key range, like AnimationCurve's default wrap mode).</summary>
    public static class Curve
    {
        public static Func<float, float> Linear(float[] t, float[] v)
        {
            return x =>
            {
                int n = t.Length;
                if (x <= t[0]) return v[0];
                if (x >= t[n - 1]) return v[n - 1];
                int i = 1;
                while (x > t[i]) i++;
                float u = (x - t[i - 1]) / (t[i] - t[i - 1]);
                return v[i - 1] + (v[i] - v[i - 1]) * u;
            };
        }

        /// <summary>Cubic Hermite through keys (t,v) with slopes m (same form Unity uses for unweighted keys).</summary>
        public static Func<float, float> Hermite(float[] t, float[] v, float[] m)
        {
            return x =>
            {
                int n = t.Length;
                if (x <= t[0]) return v[0];
                if (x >= t[n - 1]) return v[n - 1];
                int i = 1;
                while (x > t[i]) i++;
                float d = t[i] - t[i - 1];
                float u = (x - t[i - 1]) / d, u2 = u * u, u3 = u2 * u;
                return (2 * u3 - 3 * u2 + 1) * v[i - 1] + (u3 - 2 * u2 + u) * d * m[i - 1]
                     + (-2 * u3 + 3 * u2) * v[i] + (u3 - u2) * d * m[i];
            };
        }
    }

    public static class CharSim
    {
        /// <summary>A character at rest at (x,y) with sensors evaluated; use it to seed a search.</summary>
        public static SimState Init(float x, float y, ISimWorld w, CharParams p)
        {
            var s = new SimState();
            s.x = x; s.y = y;
            s.canJump = true;
            s.loGravity = true;
            s.movedFromWall = true;
            s.lastJumpDownTimer = 999f;
            s.wallStickTimer = 999f;
            Sense(ref s, w, p);
            s.wasOnGround = s.onGround;
            return s;
        }

        /// <summary>Re-evaluates onGround / onWallLeft / onWallRight / headBump / dead for the current position.</summary>
        public static void Sense(ref SimState s, ISimWorld w, CharParams p)
        {
            float hw = p.halfWidth, feet = s.y - p.feetOffset, top = s.y + p.topOffset;
            float gw = Feat.Feet ? 0.30f : hw - p.skin; // gercek ayak carpistiricisi govdeden dar: cikinti ucunda sim "yerde" saniyordu
            s.onGround = w.Solid(s.x - gw, feet - p.groundSense, s.x + gw, feet);
            s.onWallLeft = w.Solid(s.x - hw - p.wallSense, s.y + p.wallProbeLo, s.x - hw, s.y + p.wallProbeHi);
            s.onWallRight = w.Solid(s.x + hw, s.y + p.wallProbeLo, s.x + hw + p.wallSense, s.y + p.wallProbeHi);
            s.headBump = w.Solid(s.x - p.headHalfWidth, top, s.x + p.headHalfWidth, top + p.headSense);
            if (w.Hazard(s.x - hw, feet, s.x + hw, top)) s.dead = true;
        }

        /// <summary>Advances the character by exactly one fixed step (p.dt, 1/60 s).</summary>
        public static void Step(ref SimState s, in SimInput inp, ISimWorld w, CharParams p)
        {
            if (s.dead) return;
            float dt = p.dt;
            if (s.warpCool > 0f) s.warpCool -= dt;
            if (s.frozen > 0f)
            {
                // Teleporter.cs: Freeze (hiz saklanir, carpistiricilar kapali), TimeToTeleport sonra Unfreeze.
                s.frozen -= dt;
                if (s.frozen <= 0f) { s.frozen = 0f; Sense(ref s, w, p); }
                return;
            }
            float left = inp.left, right = inp.right;
            bool jump = inp.jump, sprint = inp.sprint;

            // ---- ReceiveEvent (5073+) ----
            if (left > 0.1f && s.leftInput < 0.1f) s.leftResponseTime = 0f;
            if (right > 0.1f && s.rightInput < 0.1f) s.rightResponseTime = 0f;
            s.leftInput = left; s.rightInput = right;
            s.lastJumpDownTimer += dt;                       // game: Update(), Time.deltaTime
            bool jumpDown = false;
            if (jump && !s.jumpHeld && s.lastJumpDownTimer > p.JumpDownLockout)
            {
                s.lastJumpDownTimer = 0f;
                jumpDown = true;
            }
            s.jumpHeld = jump;

            // ---- response timers (2518-2541), still using last update's onWall ----
            if (left > 0.1f && !s.onWall) s.leftResponseTime += dt;
            else if (s.onWall) s.leftResponseTime = 1f;
            else if (right > 0.1f) s.leftResponseTime = 0f;
            if (right > 0.1f && !s.onWall) s.rightResponseTime += dt;
            else if (s.onWall) s.rightResponseTime = 1f;
            else if (left > 0.1f) s.rightResponseTime = 0f;

            float vx = s.vx, vy = s.vy;                       // num, num2
            bool feet = s.onGround, wl = s.onWallLeft, wr = s.onWallRight;

            // ---- ground / wall state (2570-2636) ----
            bool jetUp = s.jet && s.jumping;                // jetpackle yukselirken yerde sayilmaz (2570, 2602)
            bool justLanded = !s.wasOnGround && feet && !jetUp;
            bool onGround = feet && !jetUp;
            bool onWall;
            if (s.onWall) onWall = !onGround && (wl || wr);
            else if (Math.Abs(s.prevPrevVX) > p.minHorizontalWallStickSpeed) onWall = !onGround && (wl || wr);
            else onWall = !onGround && ((wl && left > 0f) || (wr && right > 0f));
            if (s.jet && jump) onWall = false;            // 2621
            s.onWall = onWall;
            s.wasOnGround = onGround;

            // ---- timers (3093-3136) ----
            if (onGround)
            {
                if (s.canJump) s.jumpGraceTimer = 0f;
                s.airInertiaModifierL = 0f;
                s.airInertiaModifierR = 0f;
                s.movedFromWall = true;
            }
            else
            {
                if (onWall)
                {
                    s.airInertiaModifierL = 0f;
                    s.airInertiaModifierR = 0f;
                    if ((wr && (right != 0f || left == 0f)) || (wl && (left != 0f || right == 0f)))
                    {
                        s.wallStickTimer = 0f;
                        s.movedFromWall = false;
                    }
                }
                else s.movedFromWall = true;
                if (!s.jumping) s.jumpGraceTimer += dt;
                else s.jumpGraceTimer = p.JumpGraceTime;
            }
            if (s.movedFromWall) s.wallStickTimer += dt;
            if (s.headBump && !s.jet) s.jumping = false;

            // ---- horizontal (3145-3389) ----
            float analog = p.analogueModifier(Math.Abs(right - left));
            float sprintF = sprint ? 1f : 0f;
            if (onGround)
            {
                float maxSpeed = p.RunSpeed * (1f + sprintF * p.DefaultSprintExtraSpeed);
                float accel = analog * p.RunAccel * maxSpeed * dt;
                float fric = p.GroundFrictionForce * dt;
                if (left > 0f && right == 0f)
                {
                    if (vx > 0f) vx = MoveTowards(vx, 0f, fric);
                    vx -= accel;
                }
                else if (right > 0f && left == 0f)
                {
                    if (vx < 0f) vx = MoveTowards(vx, 0f, fric);
                    vx += accel;
                }
                else
                {
                    vx = MoveTowards(vx, 0f, fric);
                    if (Math.Abs(vx) < p.StopSpeed) vx = 0f;
                }
                if (vx > maxSpeed) vx = maxSpeed;
                if (vx < -maxSpeed) vx = -maxSpeed;
            }
            else
            {
                float resp = p.ResponseTimeModifier(Math.Max(s.leftResponseTime, s.rightResponseTime));
                float maxSpeed = p.RunSpeed * (1f + sprintF * p.DefaultSprintExtraSpeed) * resp;
                float accel = analog * p.RunAccel * maxSpeed * dt;
                float inertia = p.AirInertia;
                if (left > 0f)
                {
                    s.airInertiaModifierR = 0f;
                    inertia += s.airInertiaModifierL;
                    if (onWall && wr)
                    {
                        s.movedFromWall = true;
                        if (s.wallStickTimer >= p.WallStickTime) vx -= accel * inertia;
                    }
                    else vx -= accel * inertia;
                }
                else if (right > 0f)
                {
                    s.airInertiaModifierL = 0f;
                    inertia += s.airInertiaModifierR;
                    if (onWall && wl)
                    {
                        s.movedFromWall = true;
                        if (s.wallStickTimer >= p.WallStickTime) vx += accel * inertia;
                    }
                    else vx += accel * inertia;
                }
                else
                {
                    if (onWall && !s.jumping)
                    {
                        if (wl) vx -= p.WallSlidePressure;
                        if (wr) vx += p.WallSlidePressure;
                    }
                    s.airInertiaModifierR = 0f;
                    s.airInertiaModifierL = 0f;
                }
                if (vx > maxSpeed) vx = maxSpeed;
                if (vx < -maxSpeed) vx = -maxSpeed;
            }

            if (left > 0f && right == 0f) s.facing = -1; else if (right > 0f && left == 0f) s.facing = 1;
            if (s.facing == 0) s.facing = 1;
            float jmod = s.jet ? p.JetJumpMod : 1f;

            // ---- jump logic (3444-3646; forcedJump branch and air jumps never apply) ----
            bool wallJumpThisFrame = false;
            if (onGround || (s.jumpGraceTimer < p.JumpGraceTime && vy <= 0f))
            {
                if (jump || jumpDown)
                {
                    if (justLanded && jumpDown)
                    {
                        s.canJump = true;
                        s.jumping = false;
                        s.loGravity = true;
                    }
                    if ((!s.jumping && s.canJump) || s.preJumpGraceTimer > 0f)
                    {
                        s.loGravity = true;
                        if (vy < 0f) vy = 0f;
                        vy += p.JumpSpeed * jmod;
                        s.jumping = true;
                        s.canJump = false;
                        s.preJumpGraceTimer = 0f;
                    }
                }
                else
                {
                    s.preJumpGraceTimer = 0f;
                    s.canJump = true;
                    s.jumping = false;
                    s.loGravity = true;
                }
                s.timeSinceJump = 0f;
            }
            else if (jump)
            {
                if (jumpDown && !s.jumping)
                {
                    s.preJumpGraceTimer = p.PreJumpGraceTime;
                    s.timeSinceJump = 0f;
                }
                s.preJumpGraceTimer -= dt;
                if (s.jumping) s.timeSinceJump += dt;
                s.loGravity = true;
                if (s.jet)
                {
                    // 3548-3556: basili ziplama = itki; baktigi yone zorunlu yatay hiz
                    s.loGravity = false;
                    s.jumping = true;
                    vy += p.JetThrust * p.JetVelMod(vy) * dt;
                    vx += s.facing * p.JetForced * dt;
                }
                if (vy <= p.VelocityPeak && !s.jet)
                {
                    s.jumping = false;
                    s.loGravity = false;
                }
                if (onWall && s.preJumpGraceTimer > 0f)
                {
                    // wall jump (3565-3629)
                    s.jumping = true;
                    s.canJump = false;
                    vx = 0f;
                    s.preJumpGraceTimer = 0f;
                    float push = p.RunSpeed * p.WallJumpHorizontalPush * (1f + sprintF * p.DefaultSprintExtraSpeed) * (s.jet ? p.JetWallJumpMod : 1f);
                    if (wl)
                    {
                        wallJumpThisFrame = true;
                        vx += push;
                        if (left != 0f) s.airInertiaModifierL = p.WallJumpInertiaModifier;
                        s.facing = left != 0f ? -1 : 1;
                    }
                    if (wr)
                    {
                        wallJumpThisFrame = true;
                        vx -= push;
                        if (right != 0f) s.airInertiaModifierR = p.WallJumpInertiaModifier;
                        s.facing = right != 0f ? 1 : -1;
                    }
                    vy = p.WallJumpVerticalPush * jmod;
                    s.loGravity = false;
                }
            }
            else
            {
                s.jumping = false;
                s.loGravity = false;
                if (onWall) s.canJump = true;
                s.preJumpGraceTimer = 0f;
            }

            // ---- gravity: Fall() (4158-4207) ----
            {
                float jc = p.JumpCapTransitionTime(s.timeSinceJump);
                if (s.loGravity) s.gravityTransitionTime = 0f;
                else s.gravityTransitionTime = MoveTowards(s.gravityTransitionTime, jc, dt);
                float mult;
                if (!onGround || s.jumping)
                {
                    float g = p.GravityCurve((s.jumping || !s.canJump || onWall) ? vy : 0f);
                    float t = jc > 0f ? s.gravityTransitionTime / jc : 1f;
                    mult = Lerp(p.loGravityMod, g, t);
                }
                else mult = p.GravityModOnGround;
                if (!(s.jet && s.jumping)) vy -= p.Gravity * mult * dt;   // 4175: jetpackle yukselirken yercekimi yok
                if (onWall)
                {
                    float term = -p.SlideTerminalVelocity;
                    if (inp.up > 0f && inp.down == 0f) term = -Lerp(p.SlideTerminalVelocity, p.SlowSlideTerminalVelocity, inp.up);
                    else if (inp.down > 0f && inp.up == 0f) term = -Lerp(p.SlideTerminalVelocity, p.FastSlideTerminalVelocity, inp.down);
                    if (vy < term) vy = MoveTowards(vy, term, p.WallFrictionForce * dt);
                }
                else if (vy < -p.FallTerminalVelocity) vy = -p.FallTerminalVelocity;
            }

            // ---- clamps (3796-3810) ----
            vx = Clamp(vx, -p.VMaxX, p.VMaxX);
            float vmaxy = Math.Max(p.VMaxY, p.JumpSpeed * 1.05f);
            vy = Clamp(vy, -vmaxy, vmaxy);

            // ---- feet (3820-3832) ----
            bool snapDown = false;
            if (feet)
            {
                if (vy < 0f) vy = 0f;
                snapDown = true;
            }

            // ---- walls (3846-3885) ----
            bool snapLeft = false, snapRight = false;
            if (wl && s.timeSinceJump > 0.01f)
            {
                if (left >= right && !jumpDown && !wallJumpThisFrame) { vx = 0f; snapLeft = true; }
            }
            if (wr && s.timeSinceJump > 0.01f)
            {
                if (right >= left && !jumpDown && !wallJumpThisFrame) { vx = 0f; snapRight = true; }
            }
            // (the "approachDistance" velocity clamps of 3862/3882 are what the X sweep below does)

            s.prevPrevVX = s.prevVX;
            s.prevVX = vx;

            // ---- integration: AABB sweep, X then Y (replaces Rigidbody2D) ----
            float hw = p.halfWidth, lo = -p.feetOffset, hi = p.topOffset, skin = p.skin;
            float x = s.x, y = s.y;

            // Hareketli zemin karakteri tasir (oyundaki BaseMotion).
            float cvx = 0f, cvy = 0f;
            if (feet)
            {
                ISimCarrier car = w as ISimCarrier;
                if (car != null) car.Carry(x - hw + skin, y + lo - p.groundSense - 0.08f, x + hw - skin, y + lo, out cvx, out cvy);
            }

            float dx = (vx + cvx) * dt;
            if (dx != 0f && MoveX(w, ref x, y, dx, hw, lo + skin, hi - skin)) vx = 0f;
            if (snapLeft && !snapRight) SnapX(w, ref x, y, -p.wallSense, hw, lo + skin, hi - skin);
            else if (snapRight && !snapLeft) SnapX(w, ref x, y, p.wallSense, hw, lo + skin, hi - skin);

            float dy = (vy + cvy) * dt;
            if (dy != 0f)
            {
                if (MoveY(w, x, ref y, dy, hw - skin, lo, hi)) vy = 0f;
                if (snapDown && cvy < 0f) SnapY(w, x, ref y, -p.groundSense, hw - skin, lo, hi);
            }
            else if (snapDown) SnapY(w, x, ref y, -p.groundSense, hw - skin, lo, hi);

            s.x = x; s.y = y; s.vx = vx; s.vy = vy;
            Sense(ref s, w, p);
            if (!s.dead)
            {
                ISimWarp ww = w as ISimWarp;
                if (ww != null) ww.TryWarp(ref s, p);
            }
        }

        // ---------------------------------------------------------------- helpers

        const int BisectIters = 10;

        static bool MoveX(ISimWorld w, ref float x, float y, float dx, float hw, float lo, float hi)
        {
            float nx = x + dx;
            if (!w.Solid(nx - hw, y + lo, nx + hw, y + hi)) { x = nx; return false; }
            float a = 0f, b = 1f;
            for (int i = 0; i < BisectIters; i++)
            {
                float m = (a + b) * 0.5f;
                nx = x + dx * m;
                if (w.Solid(nx - hw, y + lo, nx + hw, y + hi)) b = m; else a = m;
            }
            x += dx * a;
            return true;
        }

        static bool MoveY(ISimWorld w, float x, ref float y, float dy, float hw, float lo, float hi)
        {
            float ny = y + dy;
            if (!w.Solid(x - hw, ny + lo, x + hw, ny + hi)) { y = ny; return false; }
            float a = 0f, b = 1f;
            for (int i = 0; i < BisectIters; i++)
            {
                float m = (a + b) * 0.5f;
                ny = y + dy * m;
                if (w.Solid(x - hw, ny + lo, x + hw, ny + hi)) b = m; else a = m;
            }
            y += dy * a;
            return true;
        }

        // Snap = move up to |d| toward a surface the probe has seen; one query when already resting on it.
        static void SnapX(ISimWorld w, ref float x, float y, float d, float hw, float lo, float hi)
        {
            float t = x + (d > 0f ? 0.002f : -0.002f);
            if (w.Solid(t - hw, y + lo, t + hw, y + hi)) return;
            MoveX(w, ref x, y, d, hw, lo, hi);
        }

        static void SnapY(ISimWorld w, float x, ref float y, float d, float hw, float lo, float hi)
        {
            float t = y + (d > 0f ? 0.002f : -0.002f);
            if (w.Solid(x - hw, t + lo, x + hw, t + hi)) return;
            MoveY(w, x, ref y, d, hw, lo, hi);
        }

        static float MoveTowards(float current, float target, float maxDelta)
        {
            float d = target - current;
            if (Math.Abs(d) <= maxDelta) return target;
            return current + (d > 0f ? maxDelta : -maxDelta);
        }

        static float Clamp(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }

        static float Lerp(float a, float b, float t)
        {
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            return a + (b - a) * t;
        }
    }
}
