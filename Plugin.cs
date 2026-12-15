using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace PapaiNoel
{
    [BepInPlugin("com.usuario.papainoel", "Papai Noel", "1.0.0")]
    [BepInProcess("Among Us.exe")]
    public class Plugin : BasePlugin
    {
        public override void Load()
        {
            Harmony.CreateAndPatchAll(typeof(Plugin).Assembly);
        }
    }

    // ============ AJUSTES (mexa aqui se quiser) ============
    internal static class Cfg
    {
        public const float Cooldown = 15f;      // segundos entre um presente e outro
        public const int MaxGifts = 5;          // máximo de presentes no chão ao mesmo tempo
        public const float TriggerRadius = 0.6f; // distância pra "pisar" no presente
        public const float HeartAttackDelay = 1.5f; // tempo entre o "ataque cardíaco" aparecer e a morte
        public const string HeartAttackText = "Ataque cardiaco!";
        // Posição do botão na tela (distância da borda direita/inferior)
        public static readonly Vector3 ButtonPos = new Vector3(2.9f, 0.7f, -9f);
    }

    internal class Gift
    {
        public GameObject Obj;
        public Vector2 Pos;
    }

    internal class Fx
    {
        public GameObject Go;
        public SpriteRenderer Sr;
        public Vector2 Vel;
        public float Start;
        public bool Ring;
        public Color Col;
    }

    internal static class Noel
    {
        public static readonly List<Gift> Gifts = new List<Gift>();
        public static readonly List<Fx> Effects = new List<Fx>();
        public static readonly List<KeyValuePair<float, Action>> Scheduled = new List<KeyValuePair<float, Action>>();
        public static KillButton Button;
        public static float Timer = 10f;
        public static Sprite GiftSprite, CircleSprite, SquareSprite;

        // Só funciona se EU sou o dono da sala (inclui Modo Prática) e a partida está rolando
        public static bool Active
        {
            get
            {
                var c = AmongUsClient.Instance;
                return c != null && c.AmHost
                    && c.GameState == InnerNet.InnerNetClient.GameStates.Started
                    && PlayerControl.LocalPlayer != null
                    && PlayerControl.LocalPlayer.Data != null;
            }
        }

        public static Sprite Make(int w, int h, Func<int, int, Color> px)
        {
            var tex = new Texture2D(w, h);
            tex.filterMode = FilterMode.Point;
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    tex.SetPixel(x, y, px(x, y));
            tex.Apply();
            tex.hideFlags = HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
            var sp = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), w);
            sp.hideFlags = HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
            return sp;
        }

        public static void EnsureSprites()
        {
            if (GiftSprite != null) return;

            // Presente: caixa vermelha com fita amarela em cruz e borda escura
            GiftSprite = Make(32, 32, (x, y) =>
            {
                if (x < 3 || y < 3 || x > 28 || y > 28) return new Color(0.45f, 0.05f, 0.05f, 1f);
                bool ribbon = (x >= 14 && x <= 17) || (y >= 14 && y <= 17);
                if (ribbon) return new Color(1f, 0.85f, 0.2f, 1f);
                return new Color(0.85f, 0.1f, 0.1f, 1f);
            });

            CircleSprite = Make(32, 32, (x, y) =>
            {
                float dx = x - 15.5f, dy = y - 15.5f;
                return (dx * dx + dy * dy <= 15.5f * 15.5f) ? Color.white : new Color(0, 0, 0, 0);
            });

            SquareSprite = Make(4, 4, (x, y) => Color.white);
        }

        public static void Schedule(float delay, Action a)
        {
            Scheduled.Add(new KeyValuePair<float, Action>(Time.time + delay, a));
        }

        public static void ClearGifts()
        {
            foreach (var g in Gifts)
                if (g.Obj != null) UnityEngine.Object.Destroy(g.Obj);
            Gifts.Clear();
        }

        public static void ResetAll()
        {
            ClearGifts();
            foreach (var f in Effects)
                if (f.Go != null) UnityEngine.Object.Destroy(f.Go);
            Effects.Clear();
            Scheduled.Clear();
            Timer = 10f;
        }

        public static void PlaceGift()
        {
            if (!Active) return;
            var me = PlayerControl.LocalPlayer;
            if (me.Data.IsDead || !me.CanMove) return;
            if (Timer > 0f || Gifts.Count >= Cfg.MaxGifts) return;

            EnsureSprites();
            Vector2 pos = me.GetTruePosition();

            var go = new GameObject("PresenteNoel");
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = GiftSprite;
            go.transform.position = new Vector3(pos.x, pos.y, pos.y / 1000f + 0.0005f);
            go.transform.localScale = new Vector3(0.6f, 0.6f, 1f);

            Gifts.Add(new Gift { Obj = go, Pos = pos });
            Timer = Cfg.Cooldown;
        }

        public static void Explode(Vector2 pos)
        {
            EnsureSprites();
            // anel de explosão
            SpawnFx(CircleSprite, pos, Vector2.zero, new Color(1f, 0.55f, 0.1f, 1f), true);
            // pedacinhos de presente voando
            Color[] cols =
            {
                new Color(0.9f, 0.1f, 0.1f, 1f), new Color(1f, 0.85f, 0.2f, 1f), new Color(0.1f, 0.7f, 0.2f, 1f)
            };
            for (int i = 0; i < 12; i++)
            {
                float ang = UnityEngine.Random.Range(0f, 6.2832f);
                float spd = UnityEngine.Random.Range(2f, 4.5f);
                var vel = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * spd;
                SpawnFx(SquareSprite, pos, vel, cols[i % cols.Length], false);
            }
        }

        static void SpawnFx(Sprite sprite, Vector2 pos, Vector2 vel, Color col, bool ring)
        {
            var go = new GameObject("FxNoel");
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            sr.color = col;
            sr.sortingOrder = 50;
            go.transform.position = new Vector3(pos.x, pos.y, -5f);
            go.transform.localScale = ring ? new Vector3(0.3f, 0.3f, 1f) : new Vector3(0.12f, 0.12f, 1f);
            Effects.Add(new Fx { Go = go, Sr = sr, Vel = vel, Start = Time.time, Ring = ring, Col = col });
        }

        // Ataque cardíaco: o nome da vítima muda pra TODOS verem, depois ela morre
        // de verdade (RpcMurderPlayer, feito pelo host) => o corpo aparece pra todo mundo.
        public static void HeartAttack(PlayerControl victim)
        {
            string original = victim.Data.PlayerName;
            victim.RpcSetName(Cfg.HeartAttackText);

            Schedule(Cfg.HeartAttackDelay, () =>
            {
                if (victim != null && victim.Data != null && !victim.Data.IsDead && MeetingHud.Instance == null)
                {
                    // a própria vítima como "assassina" => só cai morta, sem ataque de impostor
                    victim.RpcMurderPlayer(victim, true);
                }
                Schedule(0.6f, () =>
                {
                    if (victim != null) victim.RpcSetName(original);
                });
            });
        }

        public static void Tick()
        {
            // ações agendadas
            for (int i = Scheduled.Count - 1; i >= 0; i--)
            {
                if (Time.time >= Scheduled[i].Key)
                {
                    var act = Scheduled[i].Value;
                    Scheduled.RemoveAt(i);
                    try { act(); } catch { }
                }
            }

            // efeitos visuais
            for (int i = Effects.Count - 1; i >= 0; i--)
            {
                var f = Effects[i];
                if (f.Go == null) { Effects.RemoveAt(i); continue; }
                float k = (Time.time - f.Start) / 0.7f;
                if (k >= 1f) { UnityEngine.Object.Destroy(f.Go); Effects.RemoveAt(i); continue; }
                var c = f.Col; c.a = 1f - k; f.Sr.color = c;
                if (f.Ring)
                {
                    float s = 0.3f + 2.2f * k;
                    f.Go.transform.localScale = new Vector3(s, s, 1f);
                }
                else
                {
                    var p = f.Go.transform.position;
                    p.x += f.Vel.x * Time.deltaTime;
                    p.y += f.Vel.y * Time.deltaTime;
                    f.Go.transform.position = p;
                    f.Go.transform.Rotate(0f, 0f, 360f * Time.deltaTime);
                }
            }

            // pisou no presente?
            for (int gi = Gifts.Count - 1; gi >= 0; gi--)
            {
                var g = Gifts[gi];
                foreach (var p in PlayerControl.AllPlayerControls)
                {
                    if (p == null || p.Data == null) continue;
                    if (p.AmOwner || p.Data.IsDead || p.Data.Disconnected) continue;
                    if (p.Data.Role != null && p.Data.Role.IsImpostor) continue; // só inocentes
                    if (Vector2.Distance(p.GetTruePosition(), g.Pos) > Cfg.TriggerRadius) continue;

                    Explode(g.Pos);
                    if (g.Obj != null) UnityEngine.Object.Destroy(g.Obj);
                    Gifts.RemoveAt(gi);
                    HeartAttack(p);
                    break;
                }
            }
        }
    }

    [HarmonyPatch(typeof(HudManager), nameof(HudManager.Update))]
    internal static class HudUpdatePatch
    {
        public static void Postfix(HudManager __instance)
        {
            if (!Noel.Active)
            {
                if (Noel.Button != null) Noel.Button.gameObject.SetActive(false);
                return;
            }

            Noel.EnsureSprites();
            var me = PlayerControl.LocalPlayer;

            // cria o botão (clone do botão de kill) uma vez
            if (Noel.Button == null)
            {
                var b = UnityEngine.Object.Instantiate(__instance.KillButton, __instance.KillButton.transform.parent);
                b.name = "PresenteButton";
                b.graphic.sprite = Noel.GiftSprite;
                b.OverrideText("Presente");
                var pb = b.GetComponent<PassiveButton>();
                pb.OnClick = new Button.ButtonClickedEvent();
                pb.OnClick.AddListener((UnityAction)(() => Noel.PlaceGift()));
                var ap = b.GetComponent<AspectPosition>();
                if (ap != null)
                {
                    ap.Alignment = AspectPosition.EdgeAlignments.RightBottom;
                    ap.DistanceFromEdge = Cfg.ButtonPos;
                    ap.AdjustPosition();
                }
                Noel.Button = b;
            }

            bool show = !me.Data.IsDead && MeetingHud.Instance == null && !Minigame.Instance
                        && ShipStatus.Instance != null;
            Noel.Button.gameObject.SetActive(show);

            if (me.CanMove && Noel.Timer > 0f) Noel.Timer -= Time.deltaTime;
            if (Noel.Timer < 0f) Noel.Timer = 0f;

            bool ready = Noel.Timer <= 0f && Noel.Gifts.Count < Cfg.MaxGifts;
            Noel.Button.SetCoolDown(Noel.Timer, Cfg.Cooldown);
            Noel.Button.graphic.color = ready ? Color.white : new Color(1f, 1f, 1f, 0.45f);

            Noel.Tick();
        }
    }

    // limpa tudo ao começar um mapa novo e a cada reunião
    [HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.Start))]
    internal static class ShipStartPatch
    {
        public static void Postfix() { Noel.ResetAll(); }
    }

    [HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Start))]
    internal static class MeetingStartPatch
    {
        public static void Postfix() { Noel.ClearGifts(); }
    }
}
