using HarmonyLib;
using UnityEngine;

namespace UCHBot
{
    // Oyundaki karakterin durumunu simulator durumuna cevirir.
    public static class SimBridge
    {
        public static CharParams MakeParams(Character ch)
        {
            // Egriler olcume uydurulmus halleriyle kullanilir: planlayici ayri is parcaciginda calisir,
            // Unity'nin AnimationCurve nesnesine oradan dokunmak istemiyoruz.
            CharParams p = CharParams.Calibrated();
            p.RunSpeed = ch.RunSpeed;
            p.RunAccel = ch.RunAccel;
            p.AirInertia = ch.AirInertia;
            p.VelocityPeak = ch.VelocityPeak;
            Modifiers m = Modifiers.GetInstance();
            if (m != null)
            {
                p.JetThrust = m.jetpackThrust; p.JetJumpMod = m.JetpackJumpSpeedModifier; p.JetWallJumpMod = m.JetpackWallJumpSpeedModifier; p.JetForced = m.JetpackHorizontalForcedSpeed;
                if (m.jetpackVelocityModifier != null && m.jetpackVelocityModifier.length > 0)
                {
                    // Egri ana is parcaciginda orneklenir (planlayici ayri is parcaciginda).
                    var ts = new float[81]; var vs = new float[81];
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < 81; i++) { ts[i] = -40f + i; vs[i] = m.jetpackVelocityModifier.Evaluate(ts[i]); if (i % 5 == 0) sb.Append(' ').Append(ts[i].ToString("F0")).Append(':').Append(vs[i].ToString("F2")); }
                    p.JetVelMod = Curve.Linear(ts, vs);
                    Plugin.Log.LogInfo("jetpack ayarlari: itki=" + p.JetThrust + " ziplama=" + p.JetJumpMod + " duvar=" + p.JetWallJumpMod + " yatay=" + p.JetForced + " egri(vy:carpan)=" + sb);
                }
            }
            return p;
        }

        private static float F(Traverse t, string name, float fallback)
        {
            Traverse f = t.Field(name);
            return f.FieldExists() ? f.GetValue<float>() : fallback;
        }

        private static bool B(Traverse t, string name, bool fallback)
        {
            Traverse f = t.Field(name);
            return f.FieldExists() ? f.GetValue<bool>() : fallback;
        }

        public static SimState ReadState(Character ch, bool jumpHeld, ISimWorld w, CharParams p)
        {
            Vector3 pos = ch.transform.position;
            SimState s = CharSim.Init(pos.x, pos.y, w, p);
            Vector2 v = ch.Velocity;
            s.vx = v.x;
            s.vy = v.y;
            Traverse t = Traverse.Create(ch);
            if (Feat.Sync)
            {
                // Algilanan ayak temasini koru; "az once yerde miydi" bilgisini oyundan al (inis ziplamasi icin).
                s.wasOnGround = ch.OnGround;
                s.dead = false;
            }
            else
            {
                s.onGround = ch.OnGround;
                s.wasOnGround = s.onGround;
            }
            s.onWall = B(t, "onWall", false);
            s.jumping = B(t, "jumping", false);
            s.canJump = B(t, "canJump", true);
            s.loGravity = B(t, "loGravity", true);
            s.movedFromWall = B(t, "movedFromWall", true);
            s.jumpHeld = jumpHeld;
            s.leftInput = F(t, "leftInput", 0f);
            s.rightInput = F(t, "rightInput", 0f);
            s.leftResponseTime = F(t, "leftResponseTime", 0f);
            s.rightResponseTime = F(t, "rightResponseTime", 0f);
            s.prevVX = F(t, "previousVX", v.x);
            s.prevPrevVX = F(t, "previousPreviousVX", v.x);
            s.jumpGraceTimer = F(t, "jumpGraceTimer", 0f);
            s.preJumpGraceTimer = F(t, "PreJumpGraceTimer", 0f);
            s.wallStickTimer = F(t, "wallStickTimer", 999f);
            s.timeSinceJump = F(t, "timeSinceJump", 0f);
            s.gravityTransitionTime = F(t, "gravityTransitionTime", 0f);
            s.airInertiaModifierL = F(t, "airInertiaModifierL", 0f);
            s.airInertiaModifierR = F(t, "airInertiaModifierR", 0f);
            s.lastJumpDownTimer = ch.lastJumpDownTimer;
            if (Feat.Jet) s.jet = ch.HasJetpack;
            Traverse fc = t.Field("facing");
            s.facing = fc.FieldExists() ? fc.GetValue<int>() : (v.x < 0f ? -1 : 1);
            if (s.facing == 0) s.facing = 1;
            return s;
        }
    }
}
