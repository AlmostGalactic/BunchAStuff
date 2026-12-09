using FruktSharedLibrary.Entities;
using Il2CppLVA.Limbs;
using Il2CppLVA.NodesHierarchy.Benchmark.Variants;
using Il2CppLVA.Puppeteers.Variants.Humanoid;
using UnityEngine;
using Random = UnityEngine.Random;

namespace BunchAStuff
{
    // How a fighter's body moves, on top of the arms (Fights.cs). The game animates people standing or walking;
    // this bends the spine, chest and head over that through FruktSharedLibrary's body poses, which the physical
    // body follows with its own weight. Everything is in degrees, measured from the body (BonePose): turn is a
    // twist to their right, bend tips forwards, lean tips over to their right.
    internal static partial class Fights
    {
        // A boxer's stance: chest turned so the left shoulder leads, chin tucked, a slight crouch over the hips.
        private const float StanceTurn = 18f;
        private const float StanceBend = 4f;
        private const float ChinTuck = 7f;

        private static void Animate(Fighter fighter, float now)
        {
            float tired = 1f - fighter.Stamina;
            float turn = StanceTurn, bend = StanceBend + tired * 6f, lean = 0f;
            float headTurn = 0f, headBend = ChinTuck + tired * 4f, headLean = 0f;

            // Never quite still: a bounce on the balls of the feet, and the weight rocking side to side.
            float beat = now * 5.5f + fighter.Phase;
            bend += Mathf.Sin(beat) * 2.5f * fighter.Stamina;
            lean += Mathf.Sin(beat * 0.5f) * 3.5f;
            headLean -= Mathf.Sin(beat * 0.5f) * 2f;

            // The punch: the body throws it, not just the arm.
            if (fighter.Fist != null)
            {
                float t = now - fighter.PunchStarted;
                float side = fighter.RightHand ? 1f : -1f;
                float drive = Drive(t);
                switch (fighter.Kind)
                {
                    case Punch.Jab:
                        // The lead shoulder snaps forward a little more.
                        turn += 12f * drive;
                        bend += 4f * drive;
                        break;
                    case Punch.Cross:
                        // Rear hip and shoulder rotate all the way through, weight onto the front foot.
                        turn -= 42f * drive;
                        bend += 8f * drive;
                        lean -= 5f * drive;
                        break;
                    case Punch.Hook:
                        // Loads up turning away, then whips round.
                        turn -= side * 50f * drive;
                        lean += side * 6f * drive;
                        headTurn += side * 8f * drive;
                        break;
                    case Punch.Uppercut:
                        // Dips and drops to that side, then drives up through the legs and chest.
                        float dip = Mathf.Clamp01(1f - Mathf.Abs(drive + 0.3f) * 2.5f);
                        bend += 18f * dip - 14f * Mathf.Max(0f, drive);
                        lean += side * 10f * dip;
                        turn -= side * 22f * drive;
                        break;
                    case Punch.Body:
                        // Drops level with the stomach and digs in.
                        bend += 24f * Mathf.Max(0f, drive) + 6f;
                        lean += side * 10f * drive;
                        turn -= side * 26f * drive;
                        break;
                    case Punch.Shove:
                        bend += 12f * drive;
                        break;
                }
            }

            // Slipping a punch: the head moves off the line, down and to the side, and comes back.
            float slip = Bell(now - fighter.SlipAt, 0.45f);
            if (slip > 0f)
            {
                lean += fighter.SlipSide * 18f * slip;
                bend += 12f * slip;
                headLean += fighter.SlipSide * 8f * slip;
            }

            // A punch caught on the gloves knocks them back a touch.
            float block = Snap(now - fighter.BlockAt, 0.25f);
            bend -= 6f * block;
            headBend -= 6f * block;

            // Taking one: the head snaps away from it, a body shot folds them over.
            float hit = Snap(now - fighter.HitAt, 0.5f) * Mathf.Clamp(fighter.HitPower, 0.4f, 1.6f);
            if (hit > 0f)
            {
                if (fighter.HitHead)
                {
                    headTurn += fighter.HitSide * 35f * hit;
                    headBend -= (fighter.HitUp ? 45f : 25f) * hit;
                    headLean += fighter.HitSide * 12f * hit;
                    bend -= 8f * hit;
                    turn += fighter.HitSide * 10f * hit;
                }
                else
                {
                    bend += 32f * hit;
                    headBend += 12f * hit;
                    turn += fighter.HitSide * 8f * hit;
                }
            }

            // Rocked: unsteady, chin dropping, swaying.
            if (now < fighter.Dazed)
            {
                lean += Mathf.Sin(now * 3.1f + fighter.Phase) * 10f;
                bend += 6f;
                headBend += 15f;
                headLean += Mathf.Sin(now * 2.3f) * 8f;
            }

            // The head turns back against the chest, so the eyes stay on the other person.
            float lower = turn * 0.4f, upper = turn * 0.6f;
            headTurn -= turn;

            var me = fighter.Me;
            me.SetBonePose(HPBoneType.Spine1, new BonePose(lower, bend * 0.6f, lean * 0.6f), 1f, 0.06f);
            me.SetBonePose(HPBoneType.Spine2, new BonePose(upper, bend * 0.4f, lean * 0.4f), 1f, 0.06f);
            me.SetBonePose(HPBoneType.Head, new BonePose(headTurn, headBend, headLean), 1f, 0.05f);
        }

        /// <summary>
        /// How far a punch's body motion has got: a small load-up the other way while the arm cocks (to -0.3), all
        /// the way through as it lands (1), and back to the stance as the arm comes home (0).
        /// </summary>
        private static float Drive(float t)
        {
            if (t < PunchWindUp)
                return -0.3f * Smooth(t / PunchWindUp);
            if (t < PunchOut)
                return Mathf.Lerp(-0.3f, 1f, Smooth(Mathf.Clamp01((t - PunchWindUp) / ((PunchOut - PunchWindUp) * 0.6f))));
            return Mathf.Lerp(1f, 0f, Smooth(Mathf.Clamp01((t - PunchOut) / PunchBack)));
        }

        private static float Smooth(float x) => x * x * (3f - 2f * x);

        /// <summary>Up and back down over <paramref name="length"/> seconds; 0 outside it.</summary>
        private static float Bell(float t, float length) => t < 0f || t > length ? 0f : Mathf.Sin(Mathf.PI * t / length);

        /// <summary>A sharp hit that eases off over <paramref name="length"/> seconds; 0 outside it.</summary>
        private static float Snap(float t, float length)
        {
            if (t < 0f || t > length)
                return 0f;
            const float attack = 0.04f;
            return t < attack ? t / attack : Mathf.Exp(-(t - attack) * 6f / length);
        }

        /// <summary>A fresh, alert fighter sometimes slips a punch to the head instead of taking it on the gloves.</summary>
        private static void TrySlip(Fighter defender, Punch kind)
        {
            float now = Time.time;
            if (kind is Punch.Body or Punch.Shove || defender.Fist != null || now < defender.Dazed || now - defender.SlipAt < 1f)
                return;
            if (Random.value > 0.3f * defender.Stamina)
                return;
            defender.SlipAt = now;
            // Hooks are slipped by going under them, towards the side they come from; straight punches either way.
            defender.SlipSide = Random.value < 0.5f ? 1f : -1f;
        }

        /// <summary>Starts the defender's reaction to a punch that landed.</summary>
        private static void React(Fighter defender, AbstractLimb struck, Vector3 direction, float power, bool upward)
        {
            defender.HitAt = Time.time;
            defender.HitPower = power;
            defender.HitHead = struck.GetHumanPart() == HumanoidNodeTagValue.Head;
            defender.HitUp = upward;
            float across = defender.Frame != null ? defender.Frame.InverseTransformDirection(direction).x : 0f;
            defender.HitSide = Mathf.Abs(across) < 0.15f ? (Random.value < 0.5f ? 1f : -1f) : Mathf.Sign(across);
        }
    }
}
