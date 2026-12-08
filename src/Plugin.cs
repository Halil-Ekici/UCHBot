using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UCHBot
{
    // F6: agac ev lobisinde bir bot ekler (en cok 3). F7: botlarin rastgele gezinmesini ac/kapat.
    // Kendi kendini deneme: BepInEx\config\UCHBot.autotest dosyasi varsa eklenti menuden yerel oyuna
    // kendisi girer (insan yerine bir "surucu" kumanda), bot ekler, durumu gunluge ve ekran goruntusune yazar.
    [BepInPlugin("pusula.uchbot", "UCHBot", "0.29.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static bool Wander = false; // F7: lobide rastgele gezinme (kapaliyken botlar insani takip eder)
        private readonly List<BotController> bots = new List<BotController>();

        private bool autotest;
        private int state;
        private float timer;
        private int dumps;
        private BotController driver;
        // Test ciktilari (ekran goruntusu, olcum dosyalari): BepInEx\UCHBot altinda.
        private static readonly string ShotDir = Path.Combine(Paths.BepInExRootPath, "UCHBot", "shots");

        private void Awake()
        {
            Log = Logger;
            autotest = File.Exists(Path.Combine(Paths.ConfigPath, "UCHBot.autotest"));
            Log.LogInfo("UCHBot yuklendi. F6: bot ekle, F7: gezinmeyi ac/kapat. autotest=" + autotest + " penceresiz=" + Application.isBatchMode);
            try
            {
                var h = new HarmonyLib.Harmony("pusula.uchbot");
                h.Patch(HarmonyLib.AccessTools.Method(typeof(Character), "setupDeath"),
                        postfix: new HarmonyLib.HarmonyMethod(typeof(Plugin), nameof(OnKill)));
            }
            catch (System.Exception ex) { Log.LogWarning("olum kaydi kurulamadi: " + ex.Message); }
            if (autotest)
            {
                Application.runInBackground = true;
                Directory.CreateDirectory(ShotDir);
                Directory.CreateDirectory(DataDir);
                // Bayrak dosyasinin icerigi: "calib", "bots=3", "level=ROOFTOPS" gibi bosluklu secenekler.
                string cfg = File.ReadAllText(Path.Combine(Paths.ConfigPath, "UCHBot.autotest"));
                WantCalibration = cfg.Contains("calib");
                foreach (string tok in cfg.Split(' ', '\r', '\n', ','))
                {
                    if (tok.StartsWith("feat=")) Feat.Parse(tok.Substring(5));
                    if (tok.StartsWith("bots=")) int.TryParse(tok.Substring(5), out testBots);
                    if (tok.StartsWith("level=")) TestLevel = tok.Substring(6).Trim().ToUpperInvariant();
                    if (tok.StartsWith("box=")) BoxWords = tok.Substring(4).Trim().Split('+');
                }
                Log.LogInfo("ozellikler: " + Feat.Describe());
                if (BoxWords.Length > 0)
                {
                    // Yalniz testte: kutuya her tur verilen parcalar zorla konur (portal ve jetpack nadir cikiyor).
                    try
                    {
                        new HarmonyLib.Harmony("pusula.uchbot.box").Patch(HarmonyLib.AccessTools.Method(typeof(PartyBox), "ChoosePieces"),
                            prefix: new HarmonyLib.HarmonyMethod(typeof(Plugin), nameof(ForceBox)));
                        Log.LogInfo("test kutusu: " + string.Join("+", BoxWords));
                    }
                    catch (System.Exception ex) { Log.LogWarning("test kutusu kurulamadi: " + ex.Message); }
                }
                if (testBots < 1) testBots = 1;
                if (testBots > 3) testBots = 3;
            }
        }

        public static string[] BoxWords = new string[0];
        private static bool loggedBox;
        private static void ForceBox(ref List<Placeable> forceBlocks)
        {
            try
            {
                var l = forceBlocks != null ? new List<Placeable>(forceBlocks) : new List<Placeable>();
                foreach (string word in BoxWords)
                {
                    Placeable found = null;
                    foreach (Placeable pl in Resources.FindObjectsOfTypeAll<Placeable>())
                    {
                        if (pl == null || pl.PickableBlock == null || pl.gameObject.scene.IsValid()) continue; // yalniz kalip (prefab)
                        if (string.Equals(pl.name, word, System.StringComparison.OrdinalIgnoreCase)) { found = pl; break; }
                        if (found == null && pl.name.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0) found = pl;
                    }
                    if (found != null && !loggedBox) Log.LogInfo("test kutusu: " + word + " -> " + found.name);
                    if (found != null) l.Insert(0, found);
                    else Log.LogInfo("test kutusu: kalip bulunamadi: " + word);
                }
                forceBlocks = l;
            }
            catch (System.Exception ex) { Log.LogWarning("test kutusu: " + ex.Message); }
            loggedBox = true;
        }

        // Botlarin olum nedenini gunluge yazar (ayar yaparken neyin oldurdugunu gormek icin).
        private static void OnKill(Character __instance, string cause)
        {
            try
            {
                if (__instance == null || __instance.LocalPlayer == null) return;
                BotController bc = __instance.LocalPlayer.UseController as BotController;
                if (bc == null) return;
                Log.LogInfo(bc.name + " olum nedeni: " + cause + " konum=" + __instance.transform.position.ToString("F1"));
                if (cause != "Falling" && cause != "Suicide")
                {
                    // Oldugu yerdeki carpistiricilar: modelde eksik tehlikeyi bulmak icin.
                    Vector3 q = __instance.transform.position;
                    var sb = new System.Text.StringBuilder();
                    int n = 0;
                    foreach (Collider2D c in Physics2D.OverlapBoxAll(new Vector2(q.x, q.y + 0.4f), new Vector2(1.8f, 2.6f), 0f))
                    {
                        if (c.GetComponentInParent<Character>() != null) continue;
                        if (n++ >= 8) break;
                        Placeable pl = c.GetComponentInParent<Placeable>();
                        sb.Append(" [").Append(pl != null ? pl.Name + "/" : "").Append(c.name).Append('|').Append(c.tag).Append('|').Append(LayerMask.LayerToName(c.gameObject.layer)).Append('|')
                          .Append((TagComparer.Tag)BoxWorld.TagMask(c, true)).Append(c.isTrigger ? "|t" : "").Append(BoxWorld.IsHazard(c) ? "|TEHLIKE" : "").Append(']');
                    }
                    Log.LogInfo(bc.name + " olum yerindekiler:" + sb);
                }
            }
            catch (System.Exception) { }
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F6)) AddBot();
            if (Input.GetKeyDown(KeyCode.F7))
            {
                Wander = !Wander;
                Log.LogInfo("Gezinme: " + Wander);
            }
            if (Input.GetKeyDown(KeyCode.F8))
            {
                UsePlanner = !UsePlanner;
                Log.LogInfo("Kosu beyni: " + UsePlanner);
            }
            if (autotest) AutoTest();
        }

        internal static readonly string DataDir = Path.Combine(Paths.BepInExRootPath, "UCHBot", "data");
        internal static bool WantCalibration;
        internal static Vector3 LastSpawn;        // son turda bir botun dogdugu nokta (yerlestirme beyni icin)
        internal static bool HasSpawn;
        internal static string TestLevel = "FARM";
        private int testBots = 1;
        private int botsAdded;
        internal static bool UsePlanner = true;   // F8 ile kapatilip eski rastgele ziplamaya donulebilir
        internal static bool Calibrating;
        private bool levelDumped;

        // Sahnedeki butun carpistiricilari dosyaya yazar (hangi katman zemin, hangisi tehlike: bunu ogrenmek icin).
        private void DumpLevel()
        {
            var sb = new StringBuilder("layer|tag|trigger|type|minx|miny|maxx|maxy|name|root|comps\n");
            foreach (Collider2D c in Object.FindObjectsOfType<Collider2D>())
            {
                if (!c.enabled || !c.gameObject.activeInHierarchy) continue;
                Bounds b = c.bounds;
                var comps = new StringBuilder();
                foreach (MonoBehaviour mb in c.GetComponents<MonoBehaviour>()) if (mb != null) comps.Append(mb.GetType().Name).Append(' ');
                Placeable pl = c.GetComponentInParent<Placeable>();
                sb.Append(LayerMask.LayerToName(c.gameObject.layer)).Append('|').Append(c.tag).Append('|').Append(c.isTrigger ? 1 : 0).Append('|')
                  .Append(c.GetType().Name).Append('|')
                  .Append(b.min.x.ToString("F2")).Append('|').Append(b.min.y.ToString("F2")).Append('|')
                  .Append(b.max.x.ToString("F2")).Append('|').Append(b.max.y.ToString("F2")).Append('|')
                  .Append(c.name).Append('|').Append(c.transform.root.name).Append(pl != null ? "/P:" + pl.Name : "").Append('|').Append(comps).Append('\n');
            }
            File.WriteAllText(Path.Combine(DataDir, "colliders.txt"), sb.ToString());
            var ch = Object.FindObjectOfType<Character>();
            if (ch != null)
            {
                var s2 = new StringBuilder();
                foreach (var f in typeof(Character).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (f.FieldType == typeof(float) || f.FieldType == typeof(Vector2)) s2.Append(f.Name).Append('=').Append(f.GetValue(ch)).Append('\n');
                    if (f.FieldType == typeof(AnimationCurve))
                    {
                        var curve = (AnimationCurve)f.GetValue(ch);
                        s2.Append(f.Name).Append("=curve");
                        if (curve != null) foreach (var k in curve.keys) s2.Append(" (").Append(k.time.ToString("F3")).Append(',').Append(k.value.ToString("F3")).Append(')');
                        s2.Append('\n');
                    }
                }
                s2.Append("fixedDeltaTime=").Append(Time.fixedDeltaTime).Append('\n');
                s2.Append("gravity=").Append(Physics2D.gravity).Append('\n');
                File.WriteAllText(Path.Combine(DataDir, "character.txt"), s2.ToString());
            }
            Log.LogInfo("[autotest] bolum dokumu yazildi");
        }

        private float muteTimer;

        private void AutoTest()
        {
            timer += Time.unscaledDeltaTime;
            // Test sirasinda oyunun sesi kullaniciyi rahatsiz etmesin: ses motorunu askida tut.
            muteTimer -= Time.unscaledDeltaTime;
            if (muteTimer <= 0f)
            {
                muteTimer = 2f;
                try { AkSoundEngine.Suspend(false); } catch (System.Exception) { }
            }
            switch (state)
            {
                case 0: // ana menuyu bekle
                    if (Object.FindObjectOfType<MainMenuControl>() != null && timer > 4f)
                    {
                        driver = NewController("UCHDriver", true);
                        Log.LogInfo("[autotest] surucu kumanda olusturuldu");
                        Next();
                    }
                    break;
                case 1: // ana menude Accept: once acilis ekranini gecer, sonra ana oyuncu olur
                    if (ControllerMonitor.Instance.IsMainControllerSet)
                    {
                        Log.LogInfo("[autotest] surucu ana kumanda oldu. " + Dump());
                        Next();
                    }
                    else if (timer > 1.5f)
                    {
                        timer = 0f;
                        driver.Tap(InputEvent.InputKey.Accept);
                    }
                    break;
                case 2: // yerel oyunu baslat
                    if (timer > 3f)
                    {
                        var home = Object.FindObjectOfType<TabletMainMenuHome>();
                        if (home == null) { Log.LogWarning("[autotest] TabletMainMenuHome yok"); timer = 0f; break; }
                        home.OnClickStartGame(null);
                        Log.LogInfo("[autotest] yerel oyun baslatildi");
                        Next();
                    }
                    break;
                case 3: // agac evi bekle
                    if (Object.FindObjectOfType<LevelSelectController>() != null)
                    {
                        Log.LogInfo("[autotest] agac ev yuklendi");
                        Next();
                    }
                    break;
                case 4:
                    if (timer > (botsAdded == 0 ? 6f : 3f))
                    {
                        AddBot();
                        botsAdded++;
                        timer = 0f;
                        if (botsAdded >= testBots) Next();
                    }
                    break;
                case 5: // gozle
                    if (!levelDumped)
                    {
                        var gcc = Object.FindObjectOfType<GameControl>();
                        if (gcc != null && gcc.Phase == GameControl.GamePhase.PLAY) { levelDumped = true; DumpLevel(); }
                    }
                    if (timer > 5f)
                    {
                        timer = 0f;
                        dumps++;
                        Log.LogInfo("[autotest] #" + dumps + " " + Dump());
                        if (dumps % 2 == 0) Shot("t" + dumps.ToString("00"));
                        if (dumps >= 50) { Log.LogInfo("[autotest] bitti"); state = 99; }
                    }
                    break;
            }
        }

        private void Next() { state++; timer = 0f; }

        private void Shot(string name)
        {
            try { ScreenCapture.CaptureScreenshot(Path.Combine(ShotDir, name + ".png")); }
            catch (System.Exception ex) { Log.LogWarning("ekran goruntusu alinamadi: " + ex.Message); }
        }

        internal static string Dump()
        {
            var sb = new StringBuilder();
            sb.Append("sahne=").Append(SceneManager.GetActiveScene().name);
            sb.Append(" mod=").Append(GameSettings.GetInstance().GameMode);
            foreach (Player p in PlayerManager.GetInstance().Players)
            {
                if (p == null) continue;
                sb.Append(" | P").Append(p.Number);
                sb.Append(" ").Append(p.UseController != null ? p.UseController.name : "kumandasiz");
                var lp = p.AssociatedLobbyPlayer;
                sb.Append(" lobi=").Append(lp != null ? lp.PlayerStatus.ToString() : "yok");
                sb.Append(" oyun=").Append(p.AssociatedGamePlayer != null ? "var" : "yok");
                var ch = p.PlayerCharacter;
                sb.Append(" kar=").Append(ch != null ? ch.CharacterSprite + "@" + ch.transform.position.ToString("F1") + (ch.OnGround ? "g" : "h") : "yok");
                var cu = p.PlayerCursor;
                sb.Append(" iml=").Append(cu != null ? cu.GetType().Name + "@" + cu.transform.position.ToString("F1") : "yok");
            }
            foreach (var portal in Object.FindObjectsOfType<LevelPortal>())
            {
                if (portal.Votes.Count > 0) sb.Append(" | oy:").Append(portal.TargetLevel).Append("=").Append(portal.Votes.Count);
            }
            var gc = Object.FindObjectOfType<GameControl>();
            if (gc != null) sb.Append(" | ").Append(gc.GetType().Name).Append(" faz=").Append(gc.Phase);
            return sb.ToString();
        }

        private static BotController NewController(string name, bool leader)
        {
            var go = new GameObject(name);
            Object.DontDestroyOnLoad(go);
            var c = go.AddComponent<BotController>();
            c.leader = leader;
            return c;
        }

        private void AddBot()
        {
            bots.RemoveAll(b => b == null);
            if (Object.FindObjectOfType<LevelSelectController>() == null)
            {
                Log.LogWarning("Bot yalniz agac ev lobisinde eklenir (LevelSelectController yok).");
                return;
            }
            if (LobbyManager.instance != null && LobbyManager.instance.IsInOnlineGame)
            {
                // Cevrim ici: yalniz oda sahibi, yalniz arkadas ya da davet odasinda. Herkese acik odada
                // (tanimadiklari kisilerin girdigi) bot eklenmez.
                if (!LobbyManager.instance.IsHost)
                {
                    Log.LogWarning("Cevrim ici odada botu yalniz oda sahibi ekler.");
                    return;
                }
                GameSettings gs = GameSettings.GetInstance();
                if (gs == null || gs.lobbyPrivacy == MatchmakingLobby.Visibility.PUBLIC)
                {
                    Log.LogWarning("Herkese acik odada bot eklenmez. Odayi 'Arkadaslar' ya da 'Davetle' yapin.");
                    return;
                }
                Log.LogInfo("Cevrim ici oda (" + gs.lobbyPrivacy + "): bot ekleniyor.");
            }
            if (bots.Count >= 3)
            {
                Log.LogWarning("En cok 3 bot.");
                return;
            }
            var bot = NewController("UCHBot_" + (bots.Count + 1), false);
            bots.Add(bot);
            bot.RequestJoin();
            Log.LogInfo(bot.name + " olusturuldu, lobiye katilma istendi.");
        }
    }
}
