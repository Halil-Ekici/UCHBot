using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace UCHBot
{
    // Oyunun Controller sinifindan tureyen sahte kumanda. Oyun bunu gercek bir kumanda sanar;
    // bot butun kararlarini InputEvent gondererek uygular.
    public class BotController : Controller
    {
        // leader: yalniz kendi kendini denemede insanin yerini tutan surucu. Bolumu o secer.
        public bool leader;

        private bool joinRequested;
        private float joinTimer;
        private bool loggedJoin;

        private readonly Dictionary<InputEvent.InputKey, float> axis = new Dictionary<InputEvent.InputKey, float>();
        private readonly HashSet<InputEvent.InputKey> held = new HashSet<InputEvent.InputKey>();

        private float resendTimer;
        private readonly List<InputEvent.InputKey> resendKeys = new List<InputEvent.InputKey>();
        private float actTimer;      // art arda dugme basmayi sinirlar
        private float stateTime;     // bulunulan lobi durumunda gecen sure
        private LobbyPlayer.Status lastStatus = LobbyPlayer.Status.INACTIVE;
        private Character pickTarget;
        private Character lastTried;
        private int tries;
        private readonly HashSet<Character> rejected = new HashSet<Character>();

        private float dirTimer;
        private float jumpTimer;
        private float jumpHoldLeft;

        public override bool IsUsingPosition() { return false; }
        public override Vector2 GetVector(bool absolute = false) { return Vector2.zero; }
        public override void Reset() { }
        public override ControllerType GetControllerType() { return ControllerType.GENERIC; }

        public void RequestJoin()
        {
            joinRequested = true;
            joinTimer = 0.25f; // Start() calissin, global alicilar baglansin
        }

        // ---- girdi yardimcilari ----
        public void Tap(InputEvent.InputKey key)
        {
            connected = true;
            Notify(new InputEvent(Player, key, true, true));
            Notify(new InputEvent(Player, key, false, true));
        }

        private void Hold(InputEvent.InputKey key, bool down)
        {
            if (down == held.Contains(key)) return;
            if (down) held.Add(key); else held.Remove(key);
            Notify(new InputEvent(Player, key, down, true));
        }

        private void Axis(InputEvent.InputKey key, float v)
        {
            float old;
            axis.TryGetValue(key, out old);
            if (Mathf.Abs(old - v) < 0.05f && !(v == 0f && old != 0f)) return;
            axis[key] = v;
            Notify(new InputEvent(Player, key, v, true));
        }

        private void Steer(float x, float y)
        {
            Axis(InputEvent.InputKey.Left, x < 0f ? Mathf.Min(1f, -x) : 0f);
            Axis(InputEvent.InputKey.Right, x > 0f ? Mathf.Min(1f, x) : 0f);
            Axis(InputEvent.InputKey.Down, y < 0f ? Mathf.Min(1f, -y) : 0f);
            Axis(InputEvent.InputKey.Up, y > 0f ? Mathf.Min(1f, y) : 0f);
        }

        private void StandStill()
        {
            Steer(0f, 0f);
            Hold(InputEvent.InputKey.Jump, false);
        }

        // ---- ana dongu ----
        public override void Update()
        {
            base.Update();

            if (joinRequested)
            {
                joinTimer -= Time.unscaledDeltaTime;
                if (joinTimer <= 0f)
                {
                    joinRequested = false;
                    Tap(InputEvent.InputKey.Accept);
                }
                return;
            }

            if (Player == 0) return;
            TimeSinceLastInput = 0f; // bot hareketsiz dursa da AFK sayilmasin

            if (!loggedJoin)
            {
                loggedJoin = true;
                Plugin.Log.LogInfo(name + " yerel oyuncu oldu. Maske=" + Player + ", alici sayisi=" + receivers.Count);
            }

            Player p = PlayerManager.GetInstance().GetPlayer(GetLastPlayerNumber());
            if (p == null) return;

            actTimer -= Time.unscaledDeltaTime;

            // Oyun karakterin girdisini canlanma ve faz gecislerinde sifirliyor; basili tutulan
            // yon ve dugmeleri duzenli araliklarla yeniden bildir (gercek kumanda da surekli bildirir).
            resendTimer -= Time.unscaledDeltaTime;
            if (resendTimer <= 0f)
            {
                resendTimer = 0.15f;
                resendKeys.Clear();
                resendKeys.AddRange(axis.Keys);
                foreach (InputEvent.InputKey k in resendKeys) Notify(new InputEvent(Player, k, axis[k], false));
                resendKeys.Clear();
                resendKeys.AddRange(held);
                foreach (InputEvent.InputKey k in resendKeys) Notify(new InputEvent(Player, k, true, false));
            }

            if (p.AssociatedGamePlayer != null)
            {
                GameTick(p);
            }
            else if (p.AssociatedLobbyPlayer != null)
            {
                LobbyTick(p);
            }
        }

        // ---- mac ici: iskelet bot ----
        private GameControl.GamePhase lastPhase = GameControl.GamePhase.NONE;
        private PickableBlock boxTarget;
        private float boxTime;
        private bool hasPlaceTarget;
        private Vector3 placeTarget;
        private float placeTime;
        private float stuckTime;
        private GoalBlock goal;

        private void GameTick(Player p)
        {
            GameControl gc = LobbyManager.instance != null ? LobbyManager.instance.CurrentGameController : null;
            if (gc == null) return;
            if (gc.Phase != lastPhase)
            {
                lastPhase = gc.Phase;
                BoxWorld.ForgetMotion(); // tur basinda cisimler ilk konumuna doner: eski gecmis yaniltir
                if (gc.Phase == GameControl.GamePhase.PLAY) finishersThisRound = 0;
                coinFails = 0; coinAbandoned = false; coinHeldLogged = false; coinSeenLogged = false;
                roundSeed = Random.Range(1, 1000000);
                humanPause = Random.Range(0.1f, 0.9f) * temper; humanNext = Random.Range(2.5f, 7f) / temper; backStep = 0f; // tur basinda tepki gecikmesi
                if (gc.Phase == GameControl.GamePhase.PLACE && roundStamp != Time.frameCount)
                {
                    roundStamp = Time.frameCount;
                    if (roundsSeen++ > 0) finishersLastRound = finishersThisRound;
                }
                if (gc.Phase == GameControl.GamePhase.START) { finishersLastRound = -1; roundsSeen = 0; }
                roundReported = false;
                spawnNoted = false;
                StopRunning();
                StandStill();
                Hold(InputEvent.InputKey.Sprint, false);
                boxTarget = null;
                hasPlaceTarget = false;
                stuckTime = 0f;
                Plugin.Log.LogInfo(name + " faz: " + lastPhase);
                // Oyunun kendi puan tablosu: olcumde bitirme oranindan daha dogru olcut.
                myScore = 0; topOther = 0;
                try
                {
                    if (ScoreKeeper.Instance != null && p.AssociatedGamePlayer != null)
                    {
                        myScore = ScoreKeeper.Instance.GetPlayerTotal(p.AssociatedGamePlayer);
                        foreach (GamePlayer gp in gc.CurrentPlayerQueue)
                        {
                            if (gp == null || gp == p.AssociatedGamePlayer) continue;
                            int sc = ScoreKeeper.Instance.GetPlayerTotal(gp);
                            if (sc > topOther) topOther = sc;
                        }
                        if (lastPhase == GameControl.GamePhase.PLACE || lastPhase == GameControl.GamePhase.END)
                            Plugin.Log.LogInfo(name + " puan=" + myScore + " enIyiRakip=" + topOther);
                    }
                }
                catch (System.Exception) { }
            }
            switch (gc.Phase)
            {
                case GameControl.GamePhase.PLACE:
                    PlaceTick(p, gc);
                    break;
                case GameControl.GamePhase.PLAY:
                case GameControl.GamePhase.SUDDENDEATH:
                    PlayTick(p);
                    break;
            }
        }

        // ---- esya secimi: bolum gecilebiliyorsa tuzak, gecilemiyorsa platform ----
        private static int finishersThisRound, finishersLastRound = -1, roundsSeen, roundStamp = -1;
        private int myScore, topOther;
        private static readonly string[] TrapWords = { "Barbed", "Spike", "Saw", "Crossbow", "Blackhole", "BlackHole", "Flame", "Axe", "Wrecking", "Punch", "Hockey", "Tennis", "Cannon", "Bee", "Thwomp", "SpinningDeath", "Flipping", "Launcher" };
        private static readonly string[] PlatformWords = { "Plank", "Block", "Stairs", "Scaffold", "Platform", "Crumble", "Barrel", "Hay", "Mover", "Move", "Ferris", "Rotate", "Treadmill", "Pipe", "Tire" };

        private static bool HasWord(string n, string[] words)
        {
            foreach (string w in words) if (n.IndexOf(w, System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private PickableBlock ChooseItem(List<PickableBlock> blocks)
        {
            // Gecen tur kimse bitiremediyse bolum zor: yol acan parca. Bitiren olduysa: rakibi durduracak tuzak.
            bool known = finishersLastRound >= 0;
            bool passable = !known || finishersLastRound > 0;
            PickableBlock best = null;
            float bestScore = float.MinValue;
            string why = "";
            foreach (PickableBlock b in blocks)
            {
                string n = b.name;
                bool trap = HasWord(n, TrapWords);
                bool plat = !trap && HasWord(n, PlatformWords);
                bool coin = n.IndexOf("Coin", System.StringComparison.OrdinalIgnoreCase) >= 0;
                float score;
                if (!known) score = plat ? 2f : 1.5f;                 // ilk tur: once bolumu oynanir kil
                else if (!passable) score = plat ? 6f : (trap ? 0.2f : 1f);
                else if (myScore < topOther) score = coin ? 5f : (trap ? 4f : (plat ? 1f : 1.5f));   // gerideyim: para puan farkini kapatir
                else score = trap ? 4.5f : (coin ? 2f : (plat ? 0.5f : 1.5f));                         // ondeyim ya da esitiz: rakibi durdur
                score += Random.value * 1.5f;                          // botlar ayni parcaya yigilmasin
                foreach (string bw in Plugin.BoxWords) if (n.IndexOf(bw, System.StringComparison.OrdinalIgnoreCase) >= 0) score += 10f; // test: zorlanan parca
                if (score > bestScore) { bestScore = score; best = b; why = trap ? "tuzak" : (plat ? "platform" : (coin ? "para" : "diger")); }
            }
            Plugin.Log.LogInfo(name + " esya secimi: " + best.name + " (" + why + ") gecenTurBitiren=" + finishersLastRound + " secenek=" + blocks.Count);
            return best;
        }

        private float boxLogTimer;
        private int boxRetries;
        private float boxThink = -1f, boxSpeed = 0.7f, placeStill, placeWait = 0.4f, placeTotal;
        private int reversals, lastSignX, lastSignY, rotTries;
        private bool preRotated;
        private Vector3 lastPiecePos;
        private int randomTries;

        private void PlaceTick(Player p, GameControl gc)
        {
            int myNumber = p.AssociatedGamePlayer.networkNumber;

            // 1) Parti kutusu: bir parcanin ustune git ve al.
            PartyPickCursor pick = null;
            foreach (PartyPickCursor c in Object.FindObjectsOfType<PartyPickCursor>())
            {
                if (c.networkNumber == myNumber && c.Enabled) { pick = c; break; }
            }
            if (pick != null)
            {
                if (pick.hoveredPick is PickableBlock)
                {
                    Steer(0f, 0f);
                    if (actTimer <= 0f)
                    {
                        actTimer = 0.6f;
                        Plugin.Log.LogInfo(name + " kutudan aliyor: " + ((PickableBlock)pick.hoveredPick).name);
                        Tap(InputEvent.InputKey.Accept);
                    }
                    return;
                }
                // Insan gibi: kutu acilinca once biraz bak, sonra sec.
                if (boxThink < 0f) { boxThink = Random.value < 0.35f ? Random.Range(0.3f, 0.8f) : Random.Range(0.9f, 2.0f); boxSpeed = Random.Range(0.55f, 0.95f); }
                if (boxThink > 0f) { boxThink -= Time.deltaTime; if (boxThink <= 0f) boxThink = 0f; Steer(0f, 0f); return; }
                boxTime += Time.deltaTime;
                if (boxTarget == null || !boxTarget.gameObject.activeInHierarchy || boxTime > 2f)
                {
                    boxTime = 0f;
                    var blocks = new List<PickableBlock>();
                    foreach (PickableBlock b in Object.FindObjectsOfType<PickableBlock>())
                    {
                        // Yalniz kutunun icindekiler: envanter defterindeki parcalar da PickableBlock'tur ama uzaktadir.
                        if (b.gameObject.activeInHierarchy && ((Vector2)(b.transform.position - pick.transform.position)).sqrMagnitude < 49f) blocks.Add(b);
                    }
                    if (blocks.Count == 0) { Steer(0f, 0f); return; }
                    if (boxRetries++ == 0) boxTarget = ChooseItem(blocks);
                    else
                    {
                        // Ilk hedef alinamadi: imlece en yakin, oncekinden farkli parcaya git.
                        PickableBlock prev = boxTarget;
                        float bestD = float.MaxValue;
                        foreach (PickableBlock b in blocks)
                        {
                            if (b == prev && blocks.Count > 1) continue;
                            float dq = (b.transform.position - pick.transform.position).sqrMagnitude;
                            if (dq < bestD) { bestD = dq; boxTarget = b; }
                        }
                    }
                }
                Vector3 d = boxTarget.transform.position - pick.transform.position;
                d.z = 0f;
                boxLogTimer -= Time.deltaTime;
                if (boxLogTimer <= 0f)
                {
                    boxLogTimer = 2f;
                    Plugin.Log.LogInfo(name + " kutu: imlec=" + pick.transform.position.ToString("F1") + " hedef=" + boxTarget.name + "@" + boxTarget.transform.position.ToString("F1") + " deneme=" + boxRetries + " ustunde=" + (pick.hoveredPick != null ? pick.hoveredPick.GetType().Name : "yok"));
                }
                Vector2 sv = new Vector2(d.x / 1.5f, d.y / 1.5f);
                if (sv.magnitude > boxSpeed) sv = sv.normalized * boxSpeed; // her seferinde farkli hiz
                Steer(sv.x, sv.y);
                return;
            }
            boxThink = -1f;
            boxRetries = 0;
            boxLogTimer = 0f;

            // 2) Yerlestirme.
            PiecePlacementCursor cur = p.PlayerCursor as PiecePlacementCursor;
            if (cur == null || !cur.Enabled || cur.Piece == null) { Steer(0f, 0f); return; }
            VersusControl vc = gc as VersusControl;
            if (vc != null && vc.PartyBoxStillActive) { Steer(0f, 0f); return; }

            Bounds area = HarmonyLib.Traverse.Create(cur).Field("boundary").GetValue<Bounds>();
            if (area.extents.sqrMagnitude < 1f) area = new Bounds(cur.transform.position, new Vector3(30f, 16f, 0f));

            if (cur.Piece != evalPiece)
            {
                evalPiece = cur.Piece;
                candidates = null; candAngles = null; wantAngle = -1;
                candIndex = 0;
                randomTries = 0;
                reversals = 0; lastSignX = 0; lastSignY = 0; placeTotal = 0f; lastPiecePos = cur.Piece.transform.position; preRotated = false; rotTries = 0;
                hasPlaceTarget = false;
                StartEvaluation(cur.Piece, area);
            }
            if (evalTask != null)
            {
                if (!evalTask.IsCompleted) { Steer(0f, 0f); return; }
                if (evalTask.IsFaulted) Plugin.Log.LogWarning(name + " yer secimi hatasi: " + evalTask.Exception.InnerException);
                else
                {
                    candidates = evalTask.Result.positions;
                    candAngles = evalTask.Result.angles;
                    Plugin.Log.LogInfo(name + " yer secimi: " + evalTask.Result.info);
                }
                evalTask = null;
            }

            if (!hasPlaceTarget)
            {
                if (candidates != null && candIndex < candidates.Count)
                {
                    wantAngle = candAngles != null && candIndex < candAngles.Count ? candAngles[candIndex] : -1;
                    Vector2 c2 = candidates[candIndex++];
                    placeTarget = new Vector3(c2.x, c2.y, 0f);
                    targetIsPiece = true;
                }
                else
                {
                    // Aday kalmadi: birkac rastgele yer dene, sonra oldugu yerde bekle (parca saga sola titremesin).
                    if (++randomTries > 6) { Steer(0f, 0f); return; }
                    Vector3 c = area.center, e = area.extents * 0.6f;
                    placeTarget = new Vector3(c.x + Random.Range(-e.x, e.x), c.y + Random.Range(-e.y, e.y), 0f);
                    for (int tryN = 0; tryN < 12; tryN++)
                    {
                        Vector3 cand = new Vector3(Mathf.Round(c.x + Random.Range(-e.x, e.x)), Mathf.Round(c.y + Random.Range(-e.y, e.y)), 0f);
                        if (Physics2D.OverlapBox(cand, new Vector2(1.6f, 1.6f), 0f, LayerMask.GetMask("Fixed", "Placed")) == null) { placeTarget = cand; break; }
                    }
                    targetIsPiece = false;
                    wantAngle = -1;
                }
                hasPlaceTarget = true;
                placeTime = 0f;
                placeStill = 0f;
                placeWait = Random.Range(0.25f, 0.7f);
                rotTries = 0; angleTaps = 0;
                if (Feat.PreRot && !preRotated && cur.Piece.Name != null && HasWord(cur.Piece.Name, TrapWords) && Random.value < 0.3f)
                {
                    preRotated = true;
                    int turns = Random.Range(1, 4);
                    for (int ti = 0; ti < turns; ti++) Tap(InputEvent.InputKey.RotateRight);
                }
            }
            placeTime += Time.deltaTime;
            if (wantAngle >= 0 && actTimer <= 0f && angleTaps < 4)
            {
                int za = ((Mathf.RoundToInt(cur.Piece.transform.eulerAngles.z) % 360) + 360) % 360;
                if (za != wantAngle) { Tap(InputEvent.InputKey.RotateRight); angleTaps++; actTimer = 0.3f; }
            }
            {
                Vector3 pp = cur.Piece.transform.position;
                float mx = pp.x - lastPiecePos.x, my = pp.y - lastPiecePos.y;
                if (Mathf.Abs(mx) > 0.2f) { int sg = mx > 0f ? 1 : -1; if (lastSignX != 0 && sg != lastSignX) reversals++; lastSignX = sg; }
                if (Mathf.Abs(my) > 0.2f) { int sg = my > 0f ? 1 : -1; if (lastSignY != 0 && sg != lastSignY) reversals++; lastSignY = sg; }
                lastPiecePos = pp;
                placeTotal += Time.deltaTime;
            }
            Vector3 from = targetIsPiece ? cur.Piece.transform.position : cur.transform.position;
            Vector3 dd = placeTarget - from;
            dd.z = 0f;
            bool arrived = Mathf.Abs(dd.x) <= 0.55f && Mathf.Abs(dd.y) <= 0.55f;
            if (!arrived) placeStill = 0f;
            if (arrived || placeTime > 4f)
            {
                Steer(0f, 0f);
                placeStill += Time.deltaTime;
                if (placeStill < placeWait) return;     // insan gibi: yerine oturt, bir an bak, sonra onayla
                if (actTimer > 0f) return;
                actTimer = 0.5f;
                if (cur.Piece.CanPlace())
                {
                    Plugin.Log.LogInfo(name + " parcayi koyuyor: " + cur.Piece.Name + " @" + cur.Piece.transform.position.ToString("F1") + (targetIsPiece ? " (secilmis yer " + candIndex + ")" : " (rastgele)") + " sure=" + placeTotal.ToString("F1") + " geriDonus=" + reversals + " aci=" + Mathf.RoundToInt(cur.Piece.transform.eulerAngles.z) + (wantAngle >= 0 && wantAngle != 0 ? " hedefAci=" + wantAngle : ""));
                    Tap(InputEvent.InputKey.Accept);
                }
                else if (rotTries < 3)
                {
                    rotTries++;
                    Tap(InputEvent.InputKey.RotateRight);
                    actTimer = 0.4f;
                    return;
                }
                rotTries = 0;
                hasPlaceTarget = false; // konamadiysa siradaki aday
                return;
            }
            // Eksen basina olu bolge: hedef hucresine varinca o eksende dur (salinma olmasin).
            float sx = Mathf.Abs(dd.x) > 0.55f ? Mathf.Sign(dd.x) * Mathf.Clamp(Mathf.Abs(dd.x) / 3f, 0.35f, 1f) : 0f;
            float sy = Mathf.Abs(dd.y) > 0.55f ? Mathf.Sign(dd.y) * Mathf.Clamp(Mathf.Abs(dd.y) / 3f, 0.35f, 1f) : 0f;
            Steer(sx, sy);
        }

        // ---- yerlestirme beyni: adaylari planlayiciyla dene ----
        // Elde tutulan portal: tetik kutusu ve varis noktasi parcaya gore; eslesecegi bekleyen portal (varsa).
        private sealed class PortalInfo
        {
            public BoxWorld.Box trigRel; public float destRelX, destRelY;
            public bool hasPartner; public BoxWorld.Box partnerTrig; public float partnerX, partnerY, partnerCx, partnerCy;
            public float[] delayByDist; public float cool;
            public float Delay(float d) { int i = (int)d; if (i < 0) i = 0; if (i >= delayByDist.Length) i = delayByDist.Length - 1; return delayByDist[i]; }
        }

        private PortalInfo MakePortalInfo(Teleporter tp, Vector3 o)
        {
            BoxWorld.Box rel = default(BoxWorld.Box); bool got = false;
            foreach (Collider2D c in tp.GetComponentsInChildren<Collider2D>(true))
            {
                if (c.name != "TeleportCollider") continue;
                BoxWorld.Box wb;
                if (!GeoBox(c, out wb)) continue;
                rel = new BoxWorld.Box { minx = wb.minx - o.x + 0.05f, miny = wb.miny - o.y + 0.05f, maxx = wb.maxx - o.x - 0.05f, maxy = wb.maxy - o.y - 0.05f };
                got = true; break;
            }
            if (!got) return null;
            var pi = new PortalInfo { trigRel = rel, cool = tp.CoolDownTime };
            Vector3 dp = tp.TeleportPosition.position - o;
            pi.destRelX = dp.x; pi.destRelY = dp.y;
            pi.delayByDist = new float[80];
            GameSettings gs = GameSettings.GetInstance();
            for (int i = 0; i < 80; i++) pi.delayByDist[i] = gs != null && gs.teleporterTimeCurve != null ? gs.teleporterTimeCurve.Evaluate(i) : 1f;
            // Teleporter.ConnectToAnotherTeleporter: eslesmemis, konmus ilk portala baglanir.
            foreach (Teleporter u in Teleporter.AllTeleporters)
            {
                if (u == null || u == tp || !u.Placed || u.Destination != null) continue;
                foreach (Collider2D c in u.GetComponentsInChildren<Collider2D>(true))
                {
                    if (c.name != "TeleportCollider") continue;
                    BoxWorld.Box wb;
                    if (!GeoBox(c, out wb)) continue;
                    pi.hasPartner = true;
                    pi.partnerTrig = new BoxWorld.Box { minx = wb.minx + 0.05f, miny = wb.miny + 0.05f, maxx = wb.maxx - 0.05f, maxy = wb.maxy - 0.05f };
                    Vector3 up = u.TeleportPosition.position;
                    pi.partnerX = up.x; pi.partnerY = up.y;
                    pi.partnerCx = u.transform.position.x; pi.partnerCy = u.transform.position.y;
                    break;
                }
                break;
            }
            return pi;
        }

        private sealed class EvalResult { public List<Vector2> positions = new List<Vector2>(); public List<int> angles = new List<int>(); public string info = ""; }

        // Parcaya gore kutulari pivot (parca konumu) etrafinda saat yonunun tersine rot derece dondurur.
        private static List<BoxWorld.Box> RotBoxes(List<BoxWorld.Box> src, int rot)
        {
            if (rot == 0) return src;
            var l = new List<BoxWorld.Box>(src.Count);
            foreach (BoxWorld.Box b in src)
            {
                BoxWorld.Box r;
                if (rot == 90) r = new BoxWorld.Box { minx = -b.maxy, maxx = -b.miny, miny = b.minx, maxy = b.maxx };
                else if (rot == 180) r = new BoxWorld.Box { minx = -b.maxx, maxx = -b.minx, miny = -b.maxy, maxy = -b.miny };
                else r = new BoxWorld.Box { minx = b.miny, maxx = b.maxy, miny = -b.maxx, maxy = -b.minx };
                l.Add(r);
            }
            return l;
        }
        private Placeable evalPiece;
        private System.Threading.Tasks.Task<EvalResult> evalTask;
        private List<Vector2> candidates;
        private List<int> candAngles;
        private int wantAngle = -1, angleTaps;
        private int candIndex;
        private bool targetIsPiece;

        // Carpistiricinin dunya kutusunu, kapali olsa da, kendi geometrisinden hesaplar.
        private static bool GeoBox(Collider2D c, out BoxWorld.Box box)
        {
            box = default(BoxWorld.Box);
            Transform t = c.transform;
            var pts = new List<Vector2>();
            BoxCollider2D bc = c as BoxCollider2D;
            CircleCollider2D cc = c as CircleCollider2D;
            CapsuleCollider2D cap = c as CapsuleCollider2D;
            PolygonCollider2D pc = c as PolygonCollider2D;
            if (bc != null || cap != null)
            {
                Vector2 off = bc != null ? bc.offset : cap.offset;
                Vector2 h = (bc != null ? bc.size : cap.size) * 0.5f;
                pts.Add(off + new Vector2(-h.x, -h.y)); pts.Add(off + new Vector2(h.x, -h.y));
                pts.Add(off + new Vector2(-h.x, h.y)); pts.Add(off + new Vector2(h.x, h.y));
            }
            else if (cc != null)
            {
                float r = cc.radius;
                pts.Add(cc.offset + new Vector2(-r, -r)); pts.Add(cc.offset + new Vector2(r, -r));
                pts.Add(cc.offset + new Vector2(-r, r)); pts.Add(cc.offset + new Vector2(r, r));
            }
            else if (pc != null)
            {
                foreach (Vector2 q in pc.points) pts.Add(q + pc.offset);
            }
            else if (c.enabled && c.gameObject.activeInHierarchy)
            {
                Bounds b = c.bounds;
                box = new BoxWorld.Box { minx = b.min.x, miny = b.min.y, maxx = b.max.x, maxy = b.max.y };
                return true;
            }
            if (pts.Count == 0) return false;
            float minx = float.MaxValue, miny = float.MaxValue, maxx = float.MinValue, maxy = float.MinValue;
            foreach (Vector2 q in pts)
            {
                Vector3 wq = t.TransformPoint(q);
                if (wq.x < minx) minx = wq.x; if (wq.x > maxx) maxx = wq.x;
                if (wq.y < miny) miny = wq.y; if (wq.y > maxy) maxy = wq.y;
            }
            box = new BoxWorld.Box { minx = minx, miny = miny, maxx = maxx, maxy = maxy };
            return true;
        }

        // Yuzeye yapisan parcalar (buz, bal): zeminlerin acikta kalan ust kenarlarindan aday konum uretir.
        // Parcanin "RequiredCollider" kutusu zemin ust yuzeyine oturacak sekilde hizalanir.
        private static List<Vector2> SurfaceCandidates(Placeable piece)
        {
            Collider2D req = null;
            int attLayer = LayerMask.NameToLayer("Attachment");
            foreach (Collider2D c in piece.GetComponentsInChildren<Collider2D>(true))
            {
                if (c.name == "RequiredCollider" || (req == null && c.gameObject.layer == attLayer)) { req = c; if (c.name == "RequiredCollider") break; }
            }
            if (req == null) return null;
            BoxWorld.Box rb;
            if (!GeoBox(req, out rb)) return null;
            Vector3 o = piece.transform.position;
            float reqCx = (rb.minx + rb.maxx) * 0.5f - o.x, reqCy = (rb.miny + rb.maxy) * 0.5f - o.y;
            float halfW = System.Math.Max(0.4f, (rb.maxx - rb.minx) * 0.5f);

            BoxWorld w = BoxWorld.Build(piece);
            if (!w.hasGoal || !w.hasStart) return null;
            float sx = (w.start.minx + w.start.maxx) * 0.5f, sy = w.start.maxy, gx = (w.goal.minx + w.goal.maxx) * 0.5f, gy = (w.goal.miny + w.goal.maxy) * 0.5f;
            var scored = new List<KeyValuePair<float, Vector2>>();
            foreach (BoxWorld.Box b in w.solids)
            {
                float width = b.maxx - b.minx;
                if (width < halfW * 2f || width > 60f) continue;
                for (float x = b.minx + halfW; x <= b.maxx - halfW + 0.01f; x += 1f)
                {
                    // Ustu acik mi? (hemen ustunde baska zemin ya da tehlike olmasin)
                    bool covered = false;
                    foreach (BoxWorld.Box q in w.solids)
                    {
                        if (q.minx < x + halfW && q.maxx > x - halfW && q.miny < b.maxy + 0.9f && q.maxy > b.maxy + 0.05f) { covered = true; break; }
                    }
                    if (covered) continue;
                    if (x > w.start.minx - 1f && x < w.start.maxx + 1f && System.Math.Abs(b.maxy - sy) < 2.5f) continue; // dogma yerine koyma
                    // Baslangic-hedef dogrusuna yakin yuzeyler once (yolun ustunde ise yarar).
                    float t = ((x - sx) * (gx - sx) + (b.maxy - sy) * (gy - sy)) / ((gx - sx) * (gx - sx) + (gy - sy) * (gy - sy) + 0.001f);
                    if (t < 0f) t = 0f; if (t > 1f) t = 1f;
                    float px = sx + (gx - sx) * t, py = sy + (gy - sy) * t;
                    float dist = (float)System.Math.Sqrt((x - px) * (x - px) + (b.maxy - py) * (b.maxy - py));
                    scored.Add(new KeyValuePair<float, Vector2>(dist + Random.value * 2f, new Vector2(x - reqCx, b.maxy - reqCy)));
                }
            }
            scored.Sort((a, c) => a.Key.CompareTo(c.Key));
            var res = new List<Vector2>();
            for (int i = 0; i < scored.Count && i < 14; i++) res.Add(scored[i].Value);
            return res;
        }

        private struct PlacedInfo { public Vector2 pos; public bool trap; public Placeable piece; }

        // Bolume konmus parcalar (elde tutulan haric): bomba hedefi ve yogunluk olcumu icin.
        private static List<PlacedInfo> PlacedPieces(Placeable except)
        {
            var res = new List<PlacedInfo>();
            int placedLayer = LayerMask.NameToLayer("Placed");
            foreach (Placeable q in Object.FindObjectsOfType<Placeable>())
            {
                if (q == except || !q.gameObject.activeInHierarchy) continue;
                foreach (Collider2D c in q.GetComponentsInChildren<Collider2D>())
                {
                    if (!c.enabled || c.gameObject.layer != placedLayer) continue;
                    Vector3 ctr = c.bounds.center;
                    if (Mathf.Abs(ctr.x) > 500f || Mathf.Abs(ctr.y) > 500f) break; // kutudaki ya da defterdeki parca
                    res.Add(new PlacedInfo { pos = ctr, trap = q.Name != null && HasWord(q.Name, TrapWords), piece = q });
                    break;
                }
            }
            return res;
        }

        // Bomba: bos alani degil, konmus bir parcayi hedefler; once yola yakin tuzaklar.
        private static List<Vector2> BombCandidates(Placeable piece)
        {
            List<PlacedInfo> placed = PlacedPieces(piece);
            if (placed.Count == 0) return null;
            BoxWorld w = BoxWorld.Build(piece);
            float sx = 0f, sy = 0f, gx = 0f, gy = 0f;
            bool line = w.hasGoal && w.hasStart;
            if (line) { sx = (w.start.minx + w.start.maxx) * 0.5f; sy = w.start.maxy; gx = (w.goal.minx + w.goal.maxx) * 0.5f; gy = (w.goal.miny + w.goal.maxy) * 0.5f; }
            var scored = new List<KeyValuePair<float, Vector2>>();
            foreach (PlacedInfo q in placed)
            {
                float dist = 0f;
                if (line)
                {
                    float t = ((q.pos.x - sx) * (gx - sx) + (q.pos.y - sy) * (gy - sy)) / ((gx - sx) * (gx - sx) + (gy - sy) * (gy - sy) + 0.001f);
                    t = Mathf.Clamp01(t);
                    dist = Vector2.Distance(q.pos, new Vector2(sx + (gx - sx) * t, sy + (gy - sy) * t));
                }
                // Cevresinde baska parca varsa bir patlamada daha cok sey gider.
                int near = 0;
                foreach (PlacedInfo o in placed) if ((o.pos - q.pos).sqrMagnitude < 6.25f) near++;
                scored.Add(new KeyValuePair<float, Vector2>(dist - (q.trap ? 4f : 0f) - 0.8f * near + Random.value * 1.5f, new Vector2(Mathf.Round(q.pos.x), Mathf.Round(q.pos.y))));
            }
            scored.Sort((a, c) => a.Key.CompareTo(c.Key));
            var res = new List<Vector2>();
            for (int i = 0; i < scored.Count && i < 8; i++) res.Add(scored[i].Value);
            return res;
        }

        // Bomba yol acsin (kullanici istegi, 2026-12-08): her hedef parca icin "o parca olmasa" dunyasi kurulur,
        // planlayici hedefe varip varmadigina bakar; yolu acan (ya da en cok kisaltan) parca once patlatilir.
        private bool StartBombEvaluation(Placeable bombPiece, List<Vector2> order)
        {
            if (simParams == null)
            {
                Character any = Object.FindObjectOfType<Character>();
                if (any == null) return false;
                simParams = SimBridge.MakeParams(any);
            }
            List<PlacedInfo> placed = PlacedPieces(bombPiece);
            BoxWorld w0 = BoxWorld.Build(bombPiece);
            if (!w0.hasGoal || !w0.hasStart) return false;
            var worlds = new List<BoxWorld>(); var pos = new List<Vector2>();
            foreach (Vector2 c in order)
            {
                Placeable target = null; float bd = 2.25f;
                foreach (PlacedInfo q in placed) { float d = (q.pos - c).sqrMagnitude; if (d < bd) { bd = d; target = q.piece; } }
                if (target == null) continue;
                worlds.Add(BoxWorld.Build(target)); pos.Add(c);
            }
            if (worlds.Count == 0) return false;
            CharParams pr = simParams; string pname = bombPiece.Name;
            bool hs = Plugin.HasSpawn; float sx = Plugin.LastSpawn.x, sy = Plugin.LastSpawn.y;
            evalTask = System.Threading.Tasks.Task.Run(() => EvaluateBomb(w0, worlds, pos, pr, pname, hs, sx, sy));
            return true;
        }

        private static EvalResult EvaluateBomb(BoxWorld w0, List<BoxWorld> worlds, List<Vector2> pos, CharParams p, string pname, bool hasSpawn, float spawnX, float spawnY)
        {
            var res = new EvalResult();
            TimedWorld tw = new TimedWorld(w0);
            SimState s0 = hasSpawn ? CharSim.Init(spawnX, spawnY + 0.05f, tw, p)
                                   : CharSim.Init((w0.start.minx + w0.start.maxx) * 0.5f, w0.start.maxy + Planner.Feet, tw, p);
            SimInput none = default(SimInput);
            for (int k = 0; k < 90 && !s0.onGround; k++) CharSim.Step(ref s0, in none, tw, p);
            Plan basePlan = Planner.Search(s0, w0, p, 20000, 500);
            float baseTime = basePlan.actions.Length * 0.1f;
            var scored = new List<KeyValuePair<float, Vector2>>();
            int opens = 0;
            for (int i = 0; i < worlds.Count; i++)
            {
                Plan pl = Planner.Search(s0, worlds[i], p, 9000, 260);
                float t = pl.actions.Length * 0.1f, score;
                if (!basePlan.reachesGoal) { if (pl.reachesGoal) { score = 100f - t; opens++; } else score = 2f * (basePlan.bestH - pl.bestH); }
                else score = pl.reachesGoal ? 3f * (baseTime - t) : -5f;
                score -= 0.4f * i;   // esitlikte eski siralama (yola yakin tuzak, kalabalik yer)
                scored.Add(new KeyValuePair<float, Vector2>(score, pos[i]));
            }
            scored.Sort((a, b) => b.Key.CompareTo(a.Key));
            foreach (var kv in scored) { res.positions.Add(kv.Value); res.angles.Add(-1); }
            res.info = pname + " (bomba, yol denetimli) yol=" + basePlan.reachesGoal + " sure=" + baseTime.ToString("F1") + " hedef parca=" + scored.Count + " yolAcan=" + opens +
                       (scored.Count > 0 ? " enIyiPuan=" + scored[0].Key.ToString("F1") + "@" + scored[0].Value.ToString("F1") : "");
            return res;
        }

        private void StartEvaluation(Placeable piece, Bounds area)
        {
            evalTask = null;
            // Yuzeye tutunmasi gereken parca (buz, bal, dikenli tel): havadaki adaylar konamaz, yuzey adaylarini kullan.
            foreach (Collider2D rc in piece.GetComponentsInChildren<Collider2D>(true))
            {
                if (rc.name != "RequiredCollider") continue;
                // Yapiskanli (Glue) hareketli platformlar da RequiredCollider tasir ama zemin ustune degil serbest konur:
                // yuzey adaylariyla 75 alimin 33'u konabildi (0.22'de 8'de 6). Onlar sekil degerlendirmesine gider.
                if (piece.Name != null && piece.Name.IndexOf("Glue", System.StringComparison.OrdinalIgnoreCase) >= 0) break;
                List<Vector2> sc = SurfaceCandidates(piece);
                if (sc != null && sc.Count > 0)
                {
                    candidates = sc;
                    Plugin.Log.LogInfo(name + " yer secimi: " + piece.Name + " (yuzey parcasi) aday=" + sc.Count);
                    return;
                }
                break;
            }
            var relS = new List<BoxWorld.Box>();
            var relH = new List<BoxWorld.Box>();
            Vector3 o = piece.transform.position;
            // Elde tutulan parcanin "konmus" carpistiricilari kapalidir (bounds bos doner); sekli geometriden hesapla.
            int placedLayer = LayerMask.NameToLayer("Placed");
            foreach (Collider2D c in piece.GetComponentsInChildren<Collider2D>(true))
            {
                bool hz = BoxWorld.IsHazard(c, true) || (c.gameObject.layer == placedLayer && c.tag.StartsWith("Hazard"));
                if (!hz && c.gameObject.layer != placedLayer) continue;
                bool so = !hz && c.tag.StartsWith("Solid") && !c.isTrigger;
                if (!hz && !so) continue;
                BoxWorld.Box wb;
                if (!GeoBox(c, out wb)) continue;
                var box = new BoxWorld.Box { minx = wb.minx - o.x, miny = wb.miny - o.y, maxx = wb.maxx - o.x, maxy = wb.maxy - o.y };
                if (box.maxx - box.minx < 0.05f || box.maxy - box.miny < 0.05f) continue;
                if (hz) relH.Add(box); else relS.Add(box);
            }
            PortalInfo portal = Feat.Portal && piece is Teleporter ? MakePortalInfo((Teleporter)piece, o) : null;
            if (portal != null) Plugin.Log.LogInfo(name + " yer secimi: portal" + (portal.hasPartner ? " (eslesecegi portal @" + portal.partnerCx.ToString("F1") + "," + portal.partnerCy.ToString("F1") + ")" : " (ilk portal)"));
            if (relS.Count == 0 && relH.Count == 0 && portal == null)
            {
                var sb = new System.Text.StringBuilder();
                int n = 0;
                foreach (Collider2D c in piece.GetComponentsInChildren<Collider2D>(true))
                {
                    if (n++ >= 10) break;
                    sb.Append(" [").Append(c.name).Append('|').Append(c.tag).Append('|').Append(LayerMask.LayerToName(c.gameObject.layer)).Append('|')
                      .Append(c.GetType().Name).Append(c.enabled ? "|acik" : "|kapali").Append(c.gameObject.activeInHierarchy ? "" : "|pasif").Append(c.isTrigger ? "|t" : "").Append(']');
                }
                if (piece.Name != null && piece.Name.IndexOf("Bomb", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    List<Vector2> bomb = BombCandidates(piece);
                    if (Feat.BombOpen && bomb != null && bomb.Count > 0 && StartBombEvaluation(piece, bomb)) return;
                    if (bomb != null && bomb.Count > 0)
                    {
                        candidates = bomb;
                        Plugin.Log.LogInfo(name + " yer secimi: " + piece.Name + " (bomba) hedef parca=" + bomb.Count);
                        return;
                    }
                }
                List<Vector2> surf = SurfaceCandidates(piece);
                if (surf != null && surf.Count > 0)
                {
                    candidates = surf;
                    Plugin.Log.LogInfo(name + " yer secimi: " + piece.Name + " (yuzey parcasi) aday=" + surf.Count);
                    return;
                }
                Plugin.Log.LogInfo(name + " yer secimi: parcanin sekli okunamadi (" + piece.Name + "), rastgele konacak:" + sb);
                return;
            }
            if (simParams == null)
            {
                Character any = Object.FindObjectOfType<Character>();
                if (any == null) return;
                simParams = SimBridge.MakeParams(any);
            }
            BoxWorld w = BoxWorld.Build(piece);
            CharParams pr = simParams;
            int seed = Random.Range(0, int.MaxValue);
            float ax0 = area.min.x + 1f, ax1 = area.max.x - 1f, ay0 = area.min.y + 1f, ay1 = area.max.y - 1f;
            string pname = piece.Name;
            bool hs = Plugin.HasSpawn; float sx = Plugin.LastSpawn.x, sy = Plugin.LastSpawn.y;
            var placedNow = new List<Vector2>();
            foreach (PlacedInfo pi2 in PlacedPieces(piece)) placedNow.Add(pi2.pos);
            int curAng = ((Mathf.RoundToInt(piece.transform.eulerAngles.z) % 360) + 360) % 360;
            evalTask = System.Threading.Tasks.Task.Run(() => Evaluate(w, relS, relH, pr, ax0, ax1, ay0, ay1, seed, pname, hs, sx, sy, placedNow, portal, curAng));
        }

        private static bool Replay(Plan plan, SimState s, BoxWorld w, CharParams p)
        {
            TimedWorld tw = new TimedWorld(w);
            for (int i = 0; i < plan.actions.Length; i++)
            {
                SimInput inp = plan.actions[i];
                for (int k = 0; k < Planner.Chunk; k++)
                {
                    CharSim.Step(ref s, in inp, tw, p);
                    if (s.dead) return false;
                    if (w.InGoal(s.x - Planner.HalfW, s.y - Planner.Feet, s.x + Planner.HalfW, s.y + Planner.Top)) return true;
                }
            }
            return false;
        }

        private static EvalResult Evaluate(BoxWorld w, List<BoxWorld.Box> relS, List<BoxWorld.Box> relH, CharParams p,
                                           float ax0, float ax1, float ay0, float ay1, int seed, string pname,
                                           bool hasSpawn, float spawnX, float spawnY, List<Vector2> placed, PortalInfo portal = null, int curAngle = 0)
        {
            var res = new EvalResult();
            if (!w.hasStart || !w.hasGoal) { res.info = "baslangic ya da hedef kutusu yok"; return res; }
            var rng = new System.Random(seed);
            TimedWorld tw = new TimedWorld(w);
            // Baslangic: biliniyorsa gercek dogma noktasi, yoksa baslangic kutusunun ustunden birakilir.
            SimState s0 = hasSpawn ? CharSim.Init(spawnX, spawnY + 0.05f, tw, p)
                                   : CharSim.Init((w.start.minx + w.start.maxx) * 0.5f, w.start.maxy + Planner.Feet, tw, p);
            SimInput none = default(SimInput);
            for (int k = 0; k < 90 && !s0.onGround; k++) CharSim.Step(ref s0, in none, tw, p);
            if (s0.dead) { res.info = "baslangic noktasi simulatorde olumcul"; return res; }

            Plan basePlan = Planner.Search(s0, w, p, 20000, 500);
            float baseTime = basePlan.actions.Length * 0.1f;
            bool isHazard = relH.Count > 0;
            SimState[] path = basePlan.states;
            float gx = (w.goal.minx + w.goal.maxx) * 0.5f, gy = (w.goal.miny + w.goal.maxy) * 0.5f;

            var scored = new List<KeyValuePair<float, Vector3>>();
            // Feat.RotEval: dondurulmus sekiller de planlayiciyla denenir (0.23'te baştan rastgele dondurme yolu kapatiyordu).
            int[] rots = Feat.RotEval && portal == null && (relS.Count + relH.Count) > 0 ? new[] { 0, 90, 180, 270 } : new[] { 0 };
            int rotsTried = rots.Length, blockers = 0; const float rotJitter = 1.2f;
            int reachCount = 0;
            bool ignoreCrowd = rng.NextDouble() < 0.25;   // dortte bir: yogunluga aldirma (yogun yere de konabilsin)
            for (int n = 0; n < 16; n++)
            {
                float cx, cy;
                SimState anchor = path[rng.Next(path.Length)];
                if (!basePlan.reachesGoal && !isHazard)
                {
                    // Yol yok: kismi yolun sonu ile hedef arasina basamak dene.
                    SimState end = path[path.Length - 1];
                    float f = 0.15f + 0.7f * (float)rng.NextDouble();
                    cx = end.x + (gx - end.x) * f;
                    cy = end.y + (gy - end.y) * f - 1f;
                }
                else { cx = anchor.x; cy = anchor.y; }
                cx += ((float)rng.NextDouble() - 0.5f) * 8f;
                cy += ((float)rng.NextDouble() - 0.5f) * 6f;
                cx = (float)System.Math.Round(cx * 2f) / 2f;
                cy = (float)System.Math.Round(cy * 2f) / 2f;
                if (cx < ax0) cx = ax0; if (cx > ax1) cx = ax1;
                if (cy < ay0) cy = ay0; if (cy > ay1) cy = ay1;

                foreach (int rot in rots)
                {
                    List<BoxWorld.Box> relSr = RotBoxes(relS, rot), relHr = RotBoxes(relH, rot);
                    var exS = new List<BoxWorld.Box>();
                    var exH = new List<BoxWorld.Box>();
                    bool blocksEnds = false;
                    foreach (BoxWorld.Box b in relSr)
                    {
                        var q = new BoxWorld.Box { minx = b.minx + cx, miny = b.miny + cy, maxx = b.maxx + cx, maxy = b.maxy + cy };
                        exS.Add(q);
                        if (BoxWorld.Overlap(ref q, w.start.minx, w.start.miny, w.start.maxx, w.start.maxy + 1.5f) ||
                            BoxWorld.Overlap(ref q, w.goal.minx, w.goal.miny, w.goal.maxx, w.goal.maxy)) blocksEnds = true;
                    }
                    foreach (BoxWorld.Box b in relHr)
                    {
                        var q = new BoxWorld.Box { minx = b.minx + cx - 0.15f, miny = b.miny + cy - 0.15f, maxx = b.maxx + cx + 0.15f, maxy = b.maxy + cy + 0.15f };
                        exH.Add(q);
                        if (BoxWorld.Overlap(ref q, w.start.minx, w.start.miny, w.start.maxx, w.start.maxy + 1.5f)) blocksEnds = true;
                    }
                    if (blocksEnds) continue;
                    // Mevcut zeminin icine giren aday gecersizdir (imlec oraya gidip "konamaz" isaretiyle bekliyordu).
                    bool inside = false;
                    foreach (BoxWorld.Box q in exS)
                    {
                        for (int si = 0; si < w.solids.Length && !inside; si++)
                        {
                            BoxWorld.Box sb = w.solids[si];
                            if (sb.minx < q.maxx - 0.1f && sb.maxx > q.minx + 0.1f && sb.miny < q.maxy - 0.1f && sb.maxy > q.miny + 0.1f) inside = true;
                        }
                        if (inside) break;
                    }
                    if (inside) continue;

                    // Once ucuz denetim: eski plan bu parcayla da hedefe variyor mu? Varmiyorsa yeniden ara.
                    BoxWorld w2 = w.With(exS, exH);
                    if (portal != null)
                    {
                        var tq = new BoxWorld.Box { minx = portal.trigRel.minx + cx, miny = portal.trigRel.miny + cy, maxx = portal.trigRel.maxx + cx, maxy = portal.trigRel.maxy + cy };
                        bool inSolid = false;
                        for (int si = 0; si < w.solids.Length && !inSolid; si++) { BoxWorld.Box sb2 = w.solids[si]; if (BoxWorld.Overlap(ref sb2, tq.minx + 0.2f, tq.miny + 0.2f, tq.maxx - 0.2f, tq.maxy - 0.2f)) inSolid = true; }
                        if (inSolid) continue;
                        if (portal.hasPartner)
                        {
                            float pd = (float)System.Math.Sqrt((cx - portal.partnerCx) * (cx - portal.partnerCx) + (cy - portal.partnerCy) * (cy - portal.partnerCy));
                            float dl = portal.Delay(pd);
                            w2 = w.WithWarps(new[] {
                                new BoxWorld.Warp { trig = portal.partnerTrig, dx = cx + portal.destRelX, dy = cy + portal.destRelY, delay = dl, cool = portal.cool },
                                new BoxWorld.Warp { trig = tq, dx = portal.partnerX, dy = portal.partnerY, delay = dl, cool = portal.cool } });
                        }
                    }
                    Plan pl = basePlan;
                    bool replayOk = basePlan.reachesGoal && Replay(basePlan, s0, w2, p);
                    if (!replayOk) pl = rots.Length > 1 ? Planner.Search(s0, w2, p, 5000, 140) : Planner.Search(s0, w2, p, 9000, 260);
                    float t = pl.actions.Length * 0.1f;
                    float dist = float.MaxValue;
                    foreach (SimState ps in path)
                    {
                        float dx = ps.x - cx, dy = ps.y + 0.4f - cy;
                        float dq = dx * dx + dy * dy;
                        if (dq < dist) dist = dq;
                    }
                    dist = (float)System.Math.Sqrt(dist);
                    float close = dist < 3f ? 3f - dist : 0f;
                    float score;
                    if (pl.reachesGoal) reachCount++;
                    if (isHazard)
                    {
                        // Tuzak: yola yakin olsun ama bolum gecilebilir kalsin.
                        // Yolu kapatan tuzak: eskiden elenirdi. Feat.RotEval ile elenmez (kullanici istegi, 2026-12-08: "elenmesin"), yalniz odul almaz.
                    if (basePlan.reachesGoal && !pl.reachesGoal) { score = Feat.RotEval ? close - 1f : -100f; if (Feat.RotEval) blockers++; }
                        else score = close + (pl.reachesGoal && basePlan.reachesGoal ? 2f * (t - baseTime) + (replayOk ? 0f : 4f) : 0f);
                    }
                    else if (!basePlan.reachesGoal)
                    {
                        // Yol yoktu: yol acan parca en iyisi.
                        score = pl.reachesGoal ? 100f - t : -pl.bestH;
                    }
                    else
                    {
                        // Yol vardi: bozma; kisaltiyorsa daha iyi.
                        score = pl.reachesGoal ? 3f * (baseTime - t) + 0.3f * close : -100f;
                    }
                    if (!ignoreCrowd && placed != null && score > -50f)
                    {
                        int crowd = 0;
                        foreach (Vector2 q in placed) { float qx = q.x - cx, qy = q.y - cy; if (qx * qx + qy * qy < 12.25f) crowd++; }
                        score -= 0.9f * (crowd > 5 ? 5 : crowd);
                    }
                    scored.Add(new KeyValuePair<float, Vector3>(score + (rot != 0 ? rotJitter * (float)rng.NextDouble() : 0f), new Vector3(cx, cy, (curAngle + rot) % 360)));
                }
            }
            scored.Sort((a, b) => b.Key.CompareTo(a.Key));
            foreach (var kv in scored) if (kv.Key > -50f) { res.positions.Add(new Vector2(kv.Value.x, kv.Value.y)); res.angles.Add((int)kv.Value.z); }
            res.info = pname + (portal != null ? (portal.hasPartner ? " (portal, eslesir)" : " (portal, ilk)") : isHazard ? " (tuzak)" : " (zemin)") + " yol=" + basePlan.reachesGoal + " sure=" + baseTime.ToString("F1") +
                       " aday=" + scored.Count + " gecilebilir=" + reachCount + " uygun=" + res.positions.Count +
                       (scored.Count > 0 ? " enIyiPuan=" + scored[0].Key.ToString("F1") + "@" + scored[0].Value.ToString("F1") + (rotsTried > 1 ? " acilar=" + rotsTried + " yoluKapatan=" + blockers : "") : "");
            return res;
        }

        // ---- kosu beyni: simulator ustunde arama, plani izleme ----
        private const int Lead = 18;                 // planlama gecikmesi payi (sabit adim)
        private Plan plan, pendingPlan;
        private int planFixed;                       // gecerli planin basindan beri gecen sabit adim
        private System.Threading.Tasks.Task<Plan> planTask;
        private int taskApplyAt;
        private int fixedCount;
        private bool running;
        private CharParams simParams;
        private float planLogTimer;
        private float checkTimer;
        private bool roundReported;
        private bool spawnNoted;
        private float lastWorldMinY;
        private int lastPits, lastMovers, lastPeriodic, lastWarps;

        private float stuckTimer;
        private float bestRemain = float.MaxValue, lastRemain = float.MaxValue;
        private bool givingUp;

        private readonly string[] trace = new string[40];
        private int traceHead;
        private Character runChar;

        private void DumpTrace()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < trace.Length; i++)
            {
                string t = trace[(traceHead + i) % trace.Length];
                if (t != null) sb.Append("\n    ").Append(t);
            }
            Plugin.Log.LogInfo(name + " olum izi:" + sb);
            System.Array.Clear(trace, 0, trace.Length);
        }

        private void StopRunning()
        {
            runChar = null;
            stuckTimer = 0f;
            bestRemain = float.MaxValue; lastRemain = float.MaxValue;
            if (givingUp) { givingUp = false; Hold(InputEvent.InputKey.Suicide, false); }
            running = false;
            plan = null;
            pendingPlan = null;
            if (Feat.Sync) planTask = null; // onceki turun aramasi yeni tura sizmasin
        }

        private SimInput PlanInputAt(int fixedStep)
        {
            if (plan != null)
            {
                int idx = fixedStep / Planner.Chunk;
                if (idx >= 0 && idx < plan.actions.Length) return plan.actions[idx];
            }
            return default(SimInput);
        }

        private void ApplyInput(SimInput i)
        {
            Steer(i.right - i.left, 0f);
            Hold(InputEvent.InputKey.Sprint, i.sprint);
            Hold(InputEvent.InputKey.Jump, i.jump);
        }

        // Elindeki plan, karakterin su anki gercek durumundan ve dunyanin su anki halinden hala hedefe variyor mu?
        // planDies: yeniden oynatmada karakter oluyor mu (yalnizca hedefi kaciriyorsa false).
        private bool planDies;
        private float invalidLogTimer;
        private bool PlanStillGood(Character ch, BoxWorld w)
        {
            planDies = false;
            if (plan == null || !plan.reachesGoal) return false;
            TimedWorld tw = new TimedWorld(w);
            SimState s = SimBridge.ReadState(ch, held.Contains(InputEvent.InputKey.Jump), tw, simParams);
            int total = plan.actions.Length * Planner.Chunk;
            float worst = 0f; int worstAt = -1;
            int limit = Feat.Sync ? total + Planner.Chunk : total;
            for (int k = planFixed; k < limit; k++)
            {
                if (k % Planner.Chunk == 0 && k / Planner.Chunk < plan.states.Length)
                {
                    SimState ps = plan.states[k / Planner.Chunk];
                    float e = System.Math.Abs(ps.x - s.x) + System.Math.Abs(ps.y - s.y);
                    if (e > worst) { worst = e; worstAt = k; }
                }
                tw.t = (k - planFixed) / 60f;
                SimInput inp = PlanInputAt(k < total ? k : total - 1);
                CharSim.Step(ref s, in inp, tw, simParams);
                if (s.dead)
                {
                    planDies = true;
                    LogInvalid("oluyor adim=" + (k - planFixed) + " sim=(" + s.x.ToString("F1") + "," + s.y.ToString("F1") + ")", worst, worstAt, ch);
                    return false;
                }
                if (w.InGoal(s.x - Planner.HalfW, s.y - Planner.Feet, s.x + Planner.HalfW, s.y + Planner.Top)) return true;
            }
            LogInvalid("hedefi kaciriyor sim=(" + s.x.ToString("F1") + "," + s.y.ToString("F1") + ")", worst, worstAt, ch);
            return false;
        }

        private void LogInvalid(string why, float worst, int worstAt, Character ch)
        {
            if (Time.time < invalidLogTimer) return;
            invalidLogTimer = Time.time + 1.5f;
            Plugin.Log.LogInfo(name + " plan gecersiz: " + why + " planAdim=" + planFixed + "/" + (plan.actions.Length * Planner.Chunk) + " enBuyukSapma=" + worst.ToString("F2") + "@" + (worstAt - planFixed) +
                               " konum=" + ch.transform.position.ToString("F1") + " hiz=" + ch.Velocity.ToString("F1") + (ch.OnGround ? " yer" : " hava"));
        }

        // ---- para: bosta bir para varsa once ona, alinca bayraga ----
        private float humanPause, humanNext = 5f, backStep, backDir;
        private int roundSeed = 1;
        private readonly float temper = Random.Range(0.6f, 1.6f); // botun mizaci: kucukse aceleci, buyukse temkinli
        private int coinFails;
        private bool coinAbandoned, coinHeldLogged, taskForCoin, coinSeenLogged;

        // Dunyanin hedefini paraya cevirir; cevirdiyse true doner.
        private bool ApplyCoinGoal(BoxWorld w, Character ch)
        {
            if (!Feat.Coin || coinAbandoned) return false;
            Coin best = null;
            float bd = float.MaxValue;
            foreach (Coin c in Object.FindObjectsOfType<Coin>())
            {
                if (!c.isActiveAndEnabled) continue;
                if (c.Carrier == ch)
                {
                    if (!coinHeldLogged) { coinHeldLogged = true; Plugin.Log.LogInfo(name + " parayi aldi, bayraga gidiyor"); }
                    return false;
                }
                if (c.Carrier != null) continue;
                float d = (c.transform.position - ch.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = c; }
            }
            if (best == null) return false;
            Vector3 q = best.transform.position;
            if (!coinSeenLogged) { coinSeenLogged = true; Plugin.Log.LogInfo(name + " paraya yoneliyor @" + q.ToString("F1")); }
            w.goal = new BoxWorld.Box { minx = q.x - 0.6f, miny = q.y - 0.6f, maxx = q.x + 0.6f, maxy = q.y + 0.6f };
            w.hasGoal = true;
            return true;
        }

        private bool warping, hadJet, jetFlyLogged;
        private static bool InTeleport(Character ch)
        {
            foreach (Teleporter tp in Teleporter.AllTeleporters)
                if (tp != null && Traverse.Create(tp).Field("ChrInTeleport").GetValue<Character>() == ch) return true;
            return false;
        }

        private static bool UsesWarp(Plan p)
        {
            for (int i = 0; i < p.states.Length; i++) if (p.states[i].frozen > 0f || p.states[i].warpCool > 0f) return true;
            return false;
        }

        private void RunTick(Character ch)
        {
            running = true;
            runChar = ch;
            if (simParams == null) simParams = SimBridge.MakeParams(ch);
            if (ch.OnGround && !spawnNoted) { spawnNoted = true; Plugin.LastSpawn = ch.transform.position; Plugin.HasSpawn = true; }
            if (Feat.Portal && ch.Frozen && InTeleport(ch))
            {
                // Isinlanirken karakter donuk: plan donmayi zaten iceriyor, denetleme ve yeniden planlama yok.
                if (!warping) { warping = true; Plugin.Log.LogInfo(name + " isinlaniyor @" + ch.transform.position.ToString("F1") + (plan != null && UsesWarp(plan) ? " (planli)" : " (plansiz)")); }
                stuckTimer = 0f;
                return;
            }
            warping = false;
            if (Feat.Jet)
            {
                bool hj = ch.HasJetpack;
                if (hj && !hadJet) Plugin.Log.LogInfo(name + " jetpack aldi @" + ch.transform.position.ToString("F1") + (plan != null && plan.states.Length > 0 && plan.states[plan.states.Length - 1].jet ? " (planli)" : " (plansiz)"));
                if (hj && plan != null && !jetFlyLogged && !ch.OnGround && held.Contains(InputEvent.InputKey.Jump)) { jetFlyLogged = true; Plugin.Log.LogInfo(name + " jetpackle ucuyor @" + ch.transform.position.ToString("F1")); }
                if (!hj) jetFlyLogged = false;
                hadJet = hj;
            }

            // Ilerleyemiyor mu? Hedefe varan plan yoksa ve elindeki kismi plan bittiyse takilmistir.
            // Hedefe varan plani yoksa ve hedefe olan tahmini uzakligi bir suredir azalmiyorsa takilmistir
            // (oldugu yerde ileri geri gezinmek ilerleme sayilmaz).
            if (plan != null && plan.reachesGoal && (!Feat.Sync || planFixed < plan.actions.Length * Planner.Chunk)) { stuckTimer = 0f; bestRemain = float.MaxValue; }
            else
            {
                if (lastRemain < bestRemain - 0.08f) { bestRemain = lastRemain; stuckTimer = 0f; }
                else stuckTimer += Time.deltaTime;
            }
            if (stuckTimer > 12f && !givingUp)
            {
                // Yol yok: insanlarin yaptigi gibi vazgec, tur bitebilsin.
                givingUp = true;
                Plugin.Log.LogInfo(name + " yol bulamadi, vazgecti konum=" + ch.transform.position.ToString("F1"));
            }
            if (givingUp)
            {
                plan = null;
                Steer(0f, 0f);
                Hold(InputEvent.InputKey.Jump, false);
                Hold(InputEvent.InputKey.Suicide, true);
                return;
            }

            if (Feat.Human)
            {
                if (humanPause > 0f)
                {
                    humanPause -= Time.deltaTime;
                    plan = null; pendingPlan = null; planTask = null;
                    Hold(InputEvent.InputKey.Jump, false);
                    Hold(InputEvent.InputKey.Sprint, false);
                    if (backStep > 0f) { backStep -= Time.deltaTime; Steer(-backDir, 0f); } else Steer(0f, 0f);
                    return;
                }
                humanNext -= Time.deltaTime;
                if (humanNext <= 0f && ch.OnGround && plan != null)
                {
                    humanNext = Random.Range(4f, 10f) / temper;
                    // Durmak guvenli mi? Girdisiz 0,7 sn sonra yerde ve sag olmali.
                    BoxWorld hw = BoxWorld.Build();
                    TimedWorld htw = new TimedWorld(hw);
                    SimState hs = SimBridge.ReadState(ch, held.Contains(InputEvent.InputKey.Jump), htw, simParams);
                    SimInput none = default(SimInput);
                    bool safe = true;
                    for (int k = 0; k < 42 && safe; k++) { htw.t = k / 60f; CharSim.Step(ref hs, in none, htw, simParams); if (hs.dead) safe = false; }
                    if (safe && hs.onGround)
                    {
                        humanPause = Random.Range(0.25f, 0.9f);
                        backStep = 0f;
                        if (Random.value < 0.3f && Mathf.Abs(ch.Velocity.x) > 1f)
                        {
                            // Bir adim geri: once simulatorde dene.
                            backDir = Mathf.Sign(ch.Velocity.x);
                            SimState bs = SimBridge.ReadState(ch, false, htw, simParams);
                            SimInput back = Planner.MakeInput(backDir > 0f ? -1 : 1, false, true);
                            bool bsafe = true;
                            for (int k = 0; k < 60 && bsafe; k++) { htw.t = k / 60f; if (k < 20) CharSim.Step(ref bs, in back, htw, simParams); else CharSim.Step(ref bs, in none, htw, simParams); if (bs.dead) bsafe = false; }
                            if (bsafe && bs.onGround) backStep = 0.33f;
                        }
                        return;
                    }
                }
            }

            if (planTask != null && planTask.IsCompleted)
            {
                if (planTask.IsFaulted) Plugin.Log.LogWarning(name + " planlama hatasi: " + planTask.Exception.InnerException);
                else pendingPlan = planTask.Result;
                planTask = null;
            }
            if (pendingPlan != null && fixedCount >= taskApplyAt)
            {
                if (taskForCoin && !pendingPlan.reachesGoal && ++coinFails >= 3 && !coinAbandoned)
                {
                    coinAbandoned = true; // paraya yol yok: bu tur vazgec, bayraga git
                    Plugin.Log.LogInfo(name + " paradan vazgecti (yol bulunamadi)");
                    pendingPlan = null;
                    plan = null;
                    return;
                }
                bool wasIdle = plan == null || planFixed >= plan.actions.Length * Planner.Chunk;
                // Hedefe varan plani, hedefe varmayanla degistirme (yeniden oynatmada olmuyorsa): havada
                // butcesi yetmeyen bir arama karakteri girdisiz birakip dusuruyordu.
                if (Feat.Keep && !wasIdle && plan.reachesGoal && !pendingPlan.reachesGoal && !planDies)
                {
                    pendingPlan = null;
                    return;
                }
                if ((Feat.Sync || Feat.Air) && !wasIdle && pendingPlan.actions.Length == 0 && !ch.OnGround)
                {
                    pendingPlan = null; // havadayken girdisiz kalma: eldeki plani surdur
                    return;
                }
                // Havadayken, kalan adimi olan bir plani yalniz hedefe varan bir plan degistirebilir
                // (35 dusmenin 22'si: kismi plan havada bos ya da kisa bir planla degisip girdisiz kaliyordu).
                if (Feat.Air && !wasIdle && !ch.OnGround && !pendingPlan.reachesGoal)
                {
                    pendingPlan = null;
                    return;
                }
                if (Feat.Sync) checkTimer = 0.2f;
                plan = pendingPlan;
                // Karakter dururken hesaplanan plan gec gelse de bastan uygulanir.
                planFixed = wasIdle ? 0 : fixedCount - taskApplyAt;
                pendingPlan = null;
                planLogTimer -= 0.3f;
                if (planLogTimer <= 0f)
                {
                    planLogTimer = 2f;
                    Plugin.Log.LogInfo(name + " plan: hedef=" + plan.reachesGoal + " adim=" + plan.actions.Length + " dugum=" + plan.expanded + " ms=" + plan.millis + " kalan=" + plan.bestH.ToString("F2") + " altSinir=" + lastWorldMinY.ToString("F1") + " cukur=" + lastPits + " hareketli=" + lastMovers + " donemli=" + lastPeriodic + (lastWarps > 0 ? " portal=" + lastWarps + (UsesWarp(plan) ? " isinlanmali" : "") : "") + (plan.states.Length > 0 && plan.states[plan.states.Length - 1].jet ? (plan.states[0].jet ? " jetpackli" : " jetpack-alacak") : "") + " konum=" + ch.transform.position.ToString("F1"));
                }
            }
            checkTimer -= Time.deltaTime;
            if (planTask == null && pendingPlan == null && checkTimer <= 0f)
            {
                checkTimer = 0.1f;
                BoxWorld w = BoxWorld.Build();
                bool forCoin = ApplyCoinGoal(w, ch);
                lastWorldMinY = w.minY; lastPits = w.pitCount; lastMovers = w.movers.Length; lastPeriodic = w.periodic; lastWarps = w.warps.Length;
                lastRemain = Planner.Remaining(ch.transform.position.x, ch.transform.position.y, w);
                // Plan hala gecerliyse dokunma; dunya degistiyse (hareketli cisim, sapma) yeniden planla.
                if (PlanStillGood(ch, w)) return;
                TimedWorld tw = new TimedWorld(w);
                SimState actual = SimBridge.ReadState(ch, held.Contains(InputEvent.InputKey.Jump), tw, simParams);
                SimState s = actual;
                for (int k = 0; k < Lead; k++)
                {
                    tw.t = k / 60f;
                    SimInput inp = PlanInputAt(planFixed + k);
                    CharSim.Step(ref s, in inp, tw, simParams);
                }
                int lead = Lead;
                if (Feat.Air && plan != null)
                {
                    int remain = plan.actions.Length * Planner.Chunk - planFixed;
                    if (remain < 0) remain = 0;
                    if (remain < lead)
                    {
                        // Plan bitmek uzere: bitis durumundan ara, bitince devral (girdisiz bosluk olmasin).
                        lead = remain;
                        s = actual;
                        for (int k = 0; k < lead; k++)
                        {
                            tw.t = k / 60f;
                            SimInput inp2 = PlanInputAt(planFixed + k);
                            CharSim.Step(ref s, in inp2, tw, simParams);
                        }
                    }
                }
                if (s.dead) { s = actual; if (Feat.Sync || Feat.Air) lead = 0; }
                taskApplyAt = fixedCount + lead;
                CharParams pr = simParams;
                // Takildiysa daha derin ara (karakter durdugu icin gecikme sorun degil).
                bool deep = stuckTimer > 2.5f;
                int maxN = deep ? 60000 : 8000, maxMs = deep ? 1500 : 230;
                taskForCoin = forCoin;
                int vseed = roundSeed; float vamt = Feat.Vary ? 0.45f : 0f;
                planTask = System.Threading.Tasks.Task.Run(() => Planner.Search(s, w, pr, maxN, maxMs, lead / 60f, vseed, vamt));
            }
        }

        // ---- olcum (yalniz kendi kendini denemede, surucu yapar) ----
        private int calStep = -1;
        private float calTime;
        private string calTag = "";
        private Character calChar;
        private System.Text.StringBuilder calLog;

        private void FixedUpdate()
        {
            fixedCount++;
            if (Feat.Sync && lastPhase == GameControl.GamePhase.PLAY) BoxWorld.SampleMotion();
            if (running)
            {
                BoxWorld.SampleMotion();
                SimInput pi = PlanInputAt(planFixed);
                if (runChar != null && (plan != null ? planFixed % 6 == 0 : fixedCount % 6 == 0))
                {
                    // Iz: gercek durum ile planin ayni andaki ongorusu (olunce gunluge dokulur).
                    Vector3 tq = runChar.transform.position; Vector2 tv = runChar.Velocity;
                    string pl = "-";
                    if (plan != null)
                    {
                        int idx = planFixed / Planner.Chunk, rem = planFixed % Planner.Chunk;
                        if (idx < plan.states.Length) pl = plan.states[idx].x.ToString("F1") + "," + plan.states[idx].y.ToString("F1") + (rem != 0 ? "~" + rem : "") + (plan.reachesGoal ? " H" : " k") + " " + idx + "/" + plan.actions.Length;
                        else pl = "bitti";
                    }
                    trace[traceHead] = (fixedCount / 60f).ToString("F1") + " g=(" + tq.x.ToString("F1") + "," + tq.y.ToString("F1") + ") v=(" + tv.x.ToString("F1") + "," + tv.y.ToString("F1") + ")" + (runChar.OnGround ? " yer" : " hava") +
                                       " girdi=" + (pi.right - pi.left).ToString("F0") + (pi.jump ? "J" : "") + " plan=" + pl;
                    traceHead = (traceHead + 1) % trace.Length;
                }
                ApplyInput(pi);
                planFixed++;
            }
            if (calLog == null || calChar == null || calTag == "") return;
            Vector3 q = calChar.transform.position;
            Vector2 v = calChar.Velocity;
            calLog.Append(calTag).Append(',').Append(calTime.ToString("F3")).Append(',')
                  .Append(q.x.ToString("F3")).Append(',').Append(q.y.ToString("F3")).Append(',')
                  .Append(v.x.ToString("F3")).Append(',').Append(v.y.ToString("F3")).Append(',')
                  .Append(calChar.OnGround ? 1 : 0).Append('\n');
            calTime += Time.fixedDeltaTime;
        }

        private void CalNext(string tag) { calStep++; calTime = 0f; calTag = tag; }

        // true donerse olcum suruyor demektir.
        private bool Calibrate(Character ch)
        {
            if (calStep == -1)
            {
                calChar = ch;
                calLog = new System.Text.StringBuilder("tag,t,x,y,vx,vy,ground\n");
                Plugin.Calibrating = true;
                StandStill();
                CalNext("wait");
            }
            switch (calStep)
            {
                case 0: if (calTime > 1.5f && ch.OnGround) { Hold(InputEvent.InputKey.Jump, true); CalNext("fulljump"); } break;
                case 1:
                    if (calTime > 0.9f) Hold(InputEvent.InputKey.Jump, false);
                    if (calTime > 0.3f && ch.OnGround) { Hold(InputEvent.InputKey.Jump, false); CalNext("rest1"); }
                    break;
                case 2: if (calTime > 0.6f) { Hold(InputEvent.InputKey.Jump, true); CalNext("tapjump"); } break;
                case 3:
                    if (calTime > 0.04f) Hold(InputEvent.InputKey.Jump, false);
                    if (calTime > 0.3f && ch.OnGround) CalNext("rest2");
                    break;
                case 4: if (calTime > 0.6f) { Steer(1f, 0f); CalNext("walk"); } break;
                case 5: if (calTime > 0.45f) { Steer(0f, 0f); CalNext("stop1"); } break;
                case 6: if (calTime > 0.8f) { Steer(-1f, 0f); Hold(InputEvent.InputKey.Sprint, true); CalNext("sprint"); } break;
                case 7: if (calTime > 0.45f) { Steer(0f, 0f); Hold(InputEvent.InputKey.Sprint, false); CalNext("stop2"); } break;
                case 8: if (calTime > 0.8f) { Steer(1f, 0f); Hold(InputEvent.InputKey.Jump, true); CalNext("runjump"); } break;
                case 9:
                    if (calTime > 0.9f) Hold(InputEvent.InputKey.Jump, false);
                    if (calTime > 0.2f) Steer(-1f, 0f); // havada geri don: hava kontrolunu olc
                    if (calTime > 0.3f && ch.OnGround) { StandStill(); CalNext("end"); }
                    break;
                case 10:
                    if (calTime > 0.3f)
                    {
                        System.IO.File.WriteAllText(System.IO.Path.Combine(Plugin.DataDir, "calib.csv"), calLog.ToString());
                        Plugin.Log.LogInfo("[olcum] bitti, calib.csv yazildi");
                        calLog = null; calTag = ""; calStep = 99;
                        Plugin.Calibrating = false;
                    }
                    break;
            }
            if (ch.Dead || ch.Dying) { calLog = null; calTag = ""; calStep = 99; Plugin.Calibrating = false; Plugin.Log.LogWarning("[olcum] karakter oldu, olcum yarim"); }
            return calStep < 99;
        }

        private void PlayTick(Player p)
        {
            Character ch = p.PlayerCharacter;
            if (ch != null && !roundReported && (ch.Success || ch.Dead || ch.Dying))
            {
                roundReported = true;
                Plugin.Log.LogInfo(name + (ch.Success ? " HEDEFE ULASTI" : " oldu") + " konum=" + ch.transform.position.ToString("F1"));
                if (!ch.Success) DumpTrace(); else { System.Array.Clear(trace, 0, trace.Length); finishersThisRound++; }
            }
            if (ch == null || !ch.Enabled || ch.Success || ch.Dead || ch.Dying)
            {
                StopRunning();
                StandStill();
                Hold(InputEvent.InputKey.Sprint, false);
                return;
            }
            // Geri sayimda karakter donuktur: plani o sirada isletmek zaman cizelgesini kaydirir.
            if (Feat.Freeze && (ch.Frozen || ch.Paused || ch.SoftPaused || ch.Waiting)) { StopRunning(); StandStill(); return; }
            if (Plugin.WantCalibration && leader && Calibrate(ch)) return;
            if (Plugin.Calibrating) { StandStill(); return; }
            if (Plugin.UsePlanner) { RunTick(ch); return; }
            if (goal == null) goal = Object.FindObjectOfType<GoalBlock>();
            float dir = 1f;
            if (goal != null) dir = Mathf.Sign(goal.transform.position.x - ch.transform.position.x);
            Steer(dir, 0f);
            Hold(InputEvent.InputKey.Sprint, true);

            float dt = Time.deltaTime;
            if (Mathf.Abs(ch.Velocity.x) < 0.5f) stuckTime += dt; else stuckTime = 0f;

            if (held.Contains(InputEvent.InputKey.Jump))
            {
                jumpHoldLeft -= dt;
                if (jumpHoldLeft <= 0f) Hold(InputEvent.InputKey.Jump, false);
            }
            else
            {
                jumpTimer -= dt;
                if (jumpTimer <= 0f || stuckTime > 0.25f)
                {
                    jumpTimer = Random.Range(0.3f, 1.0f);
                    jumpHoldLeft = Random.Range(0.15f, 0.5f);
                    stuckTime = 0f;
                    Hold(InputEvent.InputKey.Jump, true);
                }
            }
        }

        // ---- agac ev lobisi ----
        private void LobbyTick(Player p)
        {
            LobbyPlayer lp = p.AssociatedLobbyPlayer;
            Plugin.HasSpawn = false; // lobideyiz: onceki bolumun dogma noktasi gecersiz
            if (lp.PlayerStatus != lastStatus)
            {
                lastStatus = lp.PlayerStatus;
                stateTime = 0f;
                Plugin.Log.LogInfo(name + " lobi durumu: " + lastStatus);
            }
            stateTime += Time.deltaTime;

            if (lp.PlayerStatus == LobbyPlayer.Status.CURSOR)
            {
                PickCharacter(p);
            }
            else if (lp.PlayerStatus == LobbyPlayer.Status.CHARACTER || lp.PlayerStatus == LobbyPlayer.Status.READY)
            {
                Character ch = p.PlayerCharacter;
                if (ch == null) return;
                if (leader) LeaderVote(ch); else FollowVote(ch);
            }
        }

        private void PickCharacter(Player p)
        {
            LobbyCursor cur = p.PlayerCursor as LobbyCursor;
            if (cur == null) return;

            if (cur.over != null && !cur.over.Picked && !rejected.Contains(cur.over))
            {
                Steer(0f, 0f);
                if (actTimer <= 0f)
                {
                    actTimer = 0.7f;
                    if (cur.over != lastTried) { lastTried = cur.over; tries = 0; }
                    tries++;
                    if (tries > 2)
                    {
                        // Secilemiyor (ornegin kilitli karakter): bunu birak, baskasina git.
                        Plugin.Log.LogInfo(name + " secemedi, vazgecti: " + cur.over.CharacterSprite);
                        rejected.Add(cur.over);
                        pickTarget = null;
                    }
                    else
                    {
                        Plugin.Log.LogInfo(name + " karakter seciyor: " + cur.over.CharacterSprite);
                        Tap(InputEvent.InputKey.Accept);
                    }
                }
                return;
            }

            if (pickTarget == null || pickTarget.Picked || !pickTarget.gameObject.activeInHierarchy || rejected.Contains(pickTarget))
            {
                var free = new List<Character>();
                foreach (Character c in Object.FindObjectsOfType<Character>())
                {
                    if (!c.Picked && c.Enabled && c.gameObject.activeInHierarchy && !rejected.Contains(c)) free.Add(c);
                }
                if (free.Count == 0) { Steer(0f, 0f); return; }
                pickTarget = free[Random.Range(0, free.Count)];
                Plugin.Log.LogInfo(name + " hedef karakter: " + pickTarget.CharacterSprite + " (" + free.Count + " bos)");
            }

            Vector3 d = pickTarget.transform.position + new Vector3(0f, 0.6f, 0f) - cur.transform.position;
            Steer(d.x / 2.5f, d.y / 2.5f);
        }

        // Surucu: secilebilir ilk bolum resminin onune gecer (yalniz kendi kendini denemede).
        private void LeaderVote(Character ch)
        {
            StandStill();
            if (stateTime < 2f || actTimer > 0f) return;
            foreach (LevelPortal portal in Object.FindObjectsOfType<LevelPortal>())
            {
                if (portal.Votes.ContainsKey(ch)) return; // zaten oy veriyor
            }
            LevelPortal best = null;
            var avail = new System.Text.StringBuilder();
            foreach (LevelPortal portal in Object.FindObjectsOfType<LevelPortal>())
            {
                if (portal is CustomLevelPortal || portal.Locked || !portal.gameObject.activeInHierarchy) continue;
                if (portal.TargetLevel >= GameState.LevelName.RANDOM || portal.TargetLevel == GameState.LevelName.BLANKLEVEL) continue;
                avail.Append(portal.TargetLevel).Append(" ");
                if (best == null || portal.TargetLevel.ToString() == Plugin.TestLevel) best = portal;
            }
            if (best == null) { Plugin.Log.LogWarning(name + " uygun bolum kapisi bulamadi"); actTimer = 5f; return; }
            Collider2D col = best.GetComponent<Collider2D>();
            Vector3 pos = col != null ? col.bounds.center : best.transform.position + Vector3.up;
            Plugin.Log.LogInfo(name + " acik bolumler: " + avail);
            Plugin.Log.LogInfo(name + " bolum seciyor: " + best.TargetLevel + " konum=" + pos.ToString("F1") + " kapi=" + best.transform.position.ToString("F1"));
            ch.PositionCharacter(pos);
            actTimer = 4f;
        }

        // Bot: insan (ya da surucu) hangi bolume oy veriyorsa yanina gider. Kosu beyni yazilana kadar
        // lobide yurumek yerine dogrudan yanina konur; bu yalniz bolum secimini etkiler.
        private void FollowVote(Character ch)
        {
            LevelPortal target = null;
            Character leaderChar = null;
            foreach (LevelPortal portal in Object.FindObjectsOfType<LevelPortal>())
            {
                if (portal.Votes.ContainsKey(ch)) { StandStill(); return; }
                foreach (Character voter in portal.Votes.Keys)
                {
                    if (voter == null || voter.LocalPlayer == null) continue;
                    BotController bc = voter.LocalPlayer.UseController as BotController;
                    if (bc == null || bc.leader) { target = portal; leaderChar = voter; }
                }
            }
            if (target == null) { if (Plugin.Wander) WanderTick(); else FollowHuman(ch); return; }

            StandStill();
            if (actTimer > 0f) return;
            Vector3 pos = leaderChar.transform.position + new Vector3(Random.value < 0.5f ? -0.9f : 0.9f, 0.3f, 0f);
            Plugin.Log.LogInfo(name + " oy veren oyuncunun yanina gidiyor: " + target.TargetLevel);
            ch.PositionCharacter(pos);
            actTimer = 3f;
        }

        // ---- lobide insani (kendi kendini denemede surucuyu) takip ----
        private float followFar;
        private void FollowHuman(Character ch)
        {
            Character human = null;
            float best = float.MaxValue;
            foreach (Character c in Object.FindObjectsOfType<Character>())
            {
                if (c == ch || c.LocalPlayer == null || !c.gameObject.activeInHierarchy) continue;
                BotController bc = c.LocalPlayer.UseController as BotController;
                if (bc != null && !bc.leader) continue; // baska bir bot
                float dq = (c.transform.position - ch.transform.position).sqrMagnitude;
                if (dq < best) { best = dq; human = c; }
            }
            if (human == null) { StandStill(); Hold(InputEvent.InputKey.Sprint, false); return; }
            float dt = Time.deltaTime;
            Vector3 d = human.transform.position - ch.transform.position;
            float adx = Mathf.Abs(d.x);
            float slot = 1.2f + (GetLastPlayerNumber() % 3) * 0.8f; // her bot biraz farkli uzaklikta durur
            if (held.Contains(InputEvent.InputKey.Jump))
            {
                jumpHoldLeft -= dt;
                if (jumpHoldLeft <= 0f) Hold(InputEvent.InputKey.Jump, false);
            }
            if (adx < slot && Mathf.Abs(d.y) < 2f)
            {
                Steer(0f, 0f);
                Hold(InputEvent.InputKey.Sprint, false);
                followFar = 0f;
                return;
            }
            Steer(adx > 0.4f ? Mathf.Sign(d.x) : 0f, 0f);
            Hold(InputEvent.InputKey.Sprint, adx > 5f);
            bool blocked = adx > 1f && Mathf.Abs(ch.Velocity.x) < 0.5f;
            if (!held.Contains(InputEvent.InputKey.Jump))
            {
                jumpTimer -= dt;
                if (jumpTimer <= 0f && ch.OnGround && (d.y > 1.2f || blocked))
                {
                    jumpTimer = 0.35f;
                    jumpHoldLeft = d.y > 2.5f ? 0.45f : 0.2f;
                    Hold(InputEvent.InputKey.Jump, true);
                }
            }
            // Uzun sure yetisemediyse (arada engel var) yanina konur.
            followFar += dt;
            if (followFar > 6f && best > 64f)
            {
                followFar = 0f;
                ch.PositionCharacter(human.transform.position + new Vector3(d.x > 0f ? -slot : slot, 0.3f, 0f));
            }
        }

        // ---- rastgele gezinme ----
        private void WanderTick()
        {
            if (!Plugin.Wander) { StandStill(); return; }
            float dt = Time.deltaTime;
            dirTimer -= dt;
            if (dirTimer <= 0f)
            {
                dirTimer = Random.Range(0.3f, 1.2f);
                Steer(Random.Range(-1, 2), 0f);
            }
            if (held.Contains(InputEvent.InputKey.Jump))
            {
                jumpHoldLeft -= dt;
                if (jumpHoldLeft <= 0f) Hold(InputEvent.InputKey.Jump, false);
            }
            else
            {
                jumpTimer -= dt;
                if (jumpTimer <= 0f)
                {
                    jumpTimer = Random.Range(0.5f, 2.0f);
                    jumpHoldLeft = Random.Range(0.08f, 0.4f);
                    Hold(InputEvent.InputKey.Jump, true);
                }
            }
        }
    }
}
