using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace PapaiNoel
{
    [BepInPlugin("com.usuario.papainoel", "Papai Noel", "1.2.0")]
    [BepInProcess("Among Us.exe")]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource Logger;

        public override void Load()
        {
            Logger = Log;
            Harmony.CreateAndPatchAll(typeof(Plugin).Assembly);
            Logger.LogInfo("[PapaiNoel] v1.2 carregado. Botao Presente ou tecla G.");
        }
    }

    // ============ AJUSTES (mexa aqui se quiser) ============
    internal static class Cfg
    {
        public const float Cooldown = 15f;        // segundos entre um presente e outro
        public const int MaxGifts = 5;            // máximo de presentes no chão ao mesmo tempo
        public const float TriggerRadius = 0.6f;  // distância pra "pisar" no presente
        public const float HeartAttackDelay = 1.5f; // tempo entre o "ataque cardíaco" aparecer e a morte
        public const string HeartAttackText = "Ataque cardiaco!";
        public const float Volume = 1f;           // volume dos sons (0 a 1)
        // O botão fica na MESMA posição do botão de kill, deslocado por este valor
        // (x positivo = mais pra esquerda, y positivo = mais pra cima)
        public static readonly Vector3 ButtonOffset = new Vector3(0f, 1.5f, 0f);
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
        public static AudioClip PopClip, BoomClip, HeartClip;

        // Só funciona se EU sou o dono da sala (inclui Modo Prática) e a partida está rolando
        public static string Why()
        {
            var c = AmongUsClient.Instance;
            if (c == null) return "AmongUsClient nulo";
            if (!c.AmHost) return "voce NAO e o dono da sala (AmHost=false)";
            if (c.GameState != InnerNet.InnerNetClient.GameStates.Started) return "partida nao iniciada (GameState=" + c.GameState + ")";
            if (PlayerControl.LocalPlayer == null) return "LocalPlayer nulo";
            if (PlayerControl.LocalPlayer.Data == null) return "LocalPlayer.Data nulo";
            return "ATIVO";
        }

        public static bool Active { get { return Why() == "ATIVO"; } }

        // ---------- sprites ----------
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

        // ---------- sons (gerados por código, sem arquivos) ----------
        static AudioClip MakeClip(string name, float seconds, Func<float, float> f)
        {
            int sr = 44100;
            int n = (int)(seconds * sr);
            var data = new float[n];
            for (int i = 0; i < n; i++)
                data[i] = Mathf.Clamp(f(i / (float)sr), -1f, 1f);
            var clip = AudioClip.Create(name, n, 1, sr, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
            return clip;
        }

        public static void EnsureSounds()
        {
            if (PopClip != null) return;
            var rnd = new System.Random(7);

            // "ding" curtinho ao colocar o presente
            PopClip = MakeClip("noel_pop", 0.3f, t =>
            {
                float env = Mathf.Exp(-t * 14f);
                return 0.5f * env * (Mathf.Sin(2f * Mathf.PI * 880f * t) + 0.5f * Mathf.Sin(2f * Mathf.PI * 1320f * t));
            });

            // explosão: ruído + grave que cai
            BoomClip = MakeClip("noel_boom", 1.0f, t =>
            {
                float noise = (float)(rnd.NextDouble() * 2.0 - 1.0);
                float low = Mathf.Sin(2f * Mathf.PI * (70f - 40f * t) * t);
                return 0.9f * (noise * Mathf.Exp(-t * 6f) * 0.7f + low * Mathf.Exp(-t * 3.5f));
            });

            // coração batendo: tum-tum, tum-tum
            HeartClip = MakeClip("noel_heart", 1.4f, t =>
            {
                float[] beats = { 0f, 0.22f, 0.8f, 1.02f };
                float v = 0f;
                foreach (var b in beats)
                {
                    float dt = t - b;
                    if (dt >= 0f) v += Mathf.Sin(2f * Mathf.PI * 55f * dt) * Mathf.Exp(-dt * 22f);
                }
                return 0.9f * v;
            });
        }

        public static void PlaySfx(AudioClip clip)
        {
            try
            {
                if (clip == null) return;
                var go = new GameObject("SfxNoel");
                var src = go.AddComponent<AudioSource>();
                src.clip = clip;
                src.volume = Cfg.Volume;
                src.spatialBlend = 0f;
                src.Play();
                UnityEngine.Object.Destroy(go, clip.length + 0.3f);
            }
            catch (Exception e)
            {
                Plugin.Logger.LogError("[PapaiNoel] erro no som: " + e.Message);
            }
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
            EnsureSounds();
            Vector2 pos = me.GetTruePosition();

            var go = new GameObject("PresenteNoel");
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = GiftSprite;
            go.transform.position = new Vector3(pos.x, pos.y, pos.y / 1000f + 0.0005f);
            go.transform.localScale = new Vector3(0.6f, 0.6f, 1f);

            Gifts.Add(new Gift { Obj = go, Pos = pos });
            Timer = Cfg.Cooldown;
            PlaySfx(PopClip);
            Plugin.Logger.LogInfo("[PapaiNoel] presente colocado");
        }

        public static void Explode(Vector2 pos)
        {
            EnsureSprites();
            EnsureSounds();
            PlaySfx(BoomClip);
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
        // de verdade (RpcMurderPlayer, feito pelo host) => a morte e o corpo aparecem pra todos.
        public static void HeartAttack(PlayerControl victim)
        {
            string original = victim.Data.PlayerName;
            PlaySfx(HeartClip);
            victim.RpcSetName(Cfg.HeartAttackText);
            Plugin.Logger.LogInfo("[PapaiNoel] ataque cardiaco em " + original);

            Schedule(Cfg.HeartAttackDelay, () =>
            {
                if (victim != null && victim.Data != null && !victim.Data.IsDead && MeetingHud.Instance == null)
                {
                    // a própria vítima como "assassina" => só cai morta, sem ataque de impostor.
                    // RpcMurderPlayer manda a morte pra TODOS os jogadores (não só pro host).
                    victim.RpcMurderPlayer(victim, true);
                    Plugin.Logger.LogInfo("[PapaiNoel] morte enviada pra todos: " + original);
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
                    try { act(); }
                    catch (Exception e) { Plugin.Logger.LogError("[PapaiNoel] erro em acao agendada: " + e); }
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
        static string lastWhy = "";
        static string lastErr = "";

        public static void Postfix(HudManager __instance)
        {
            try
            {
                string why = Noel.Why();
                if (why != lastWhy)
                {
                    lastWhy = why;
                    Plugin.Logger.LogInfo("[PapaiNoel] estado: " + why);
                }

                if (why != "ATIVO")
                {
                    if (Noel.Button != null) Noel.Button.gameObject.SetActive(false);
                    return;
                }

                Noel.EnsureSprites();
                Noel.EnsureSounds();
                var me = PlayerControl.LocalPlayer;

                // tecla de reserva: G coloca o presente
                if (Input.GetKeyDown(KeyCode.G)) Noel.PlaceGift();

                // cria o botão (clone do botão de kill) uma vez
                if (Noel.Button == null)
                {
                    var b = UnityEngine.Object.Instantiate(__instance.KillButton, __instance.KillButton.transform.parent);
                    b.name = "PresenteButton";
                    b.gameObject.SetActive(true);
                    b.graphic.sprite = Noel.GiftSprite;
                    b.OverrideText("Presente");

                    var pb = b.GetComponent<PassiveButton>();
                    pb.OnClick = new Button.ButtonClickedEvent();
                    pb.OnClick.AddListener((UnityAction)(() => Noel.PlaceGift()));

                    // mesma posição do botão de kill, só que mais acima
                    var ap = b.GetComponent<AspectPosition>();
                    var apKill = __instance.KillButton.GetComponent<AspectPosition>();
                    if (ap != null && apKill != null)
                    {
                        ap.Alignment = apKill.Alignment;
                        ap.DistanceFromEdge = apKill.DistanceFromEdge + Cfg.ButtonOffset;
                        ap.AdjustPosition();
                    }
                    Noel.Button = b;
                    Plugin.Logger.LogInfo("[PapaiNoel] botao criado");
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
            catch (Exception e)
            {
                string msg = e.GetType().Name + ": " + e.Message;
                if (msg != lastErr)
                {
                    lastErr = msg;
                    Plugin.Logger.LogError("[PapaiNoel] ERRO: " + e);
                }
            }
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
