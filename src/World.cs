using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace UCHBot
{
    // Duzeltmelerin acma kapama anahtarlari: olcumde tek tek denenebilsin diye.
    // Test bayraginda "feat=tags+field" gibi verilir; verilmezse hepsi aciktir.
    public static class Feat
    {
        // Gercek oyundaki varsayilan: yalniz olcumde zarar vermedigi gorulenler acik.
        public static bool Tags = false, Proj = false, Period = false, Sweep = false, Carry = false, Hole = false, Field = false, Settle = false, Freeze = false, Keep = true, Sync = false, Air = false, Feet = true, Spring = true, Coin = false, Walk = false, Human = true, Vary = true, PreRot = false, Portal = true, Jet = true, RotEval = false, BombOpen = true;
        public static void Parse(string list)
        {
            Tags = Proj = Period = Sweep = Carry = Hole = Field = Settle = Freeze = Keep = Sync = Air = Feet = Spring = Coin = Walk = Human = Vary = PreRot = Portal = Jet = RotEval = BombOpen = false;
            foreach (string f in list.ToLowerInvariant().Split('+'))
            {
                switch (f.Trim())
                {
                    case "tags": Tags = true; break;
                    case "proj": Proj = true; break;
                    case "period": Period = true; break;
                    case "sweep": Sweep = true; break;
                    case "carry": Carry = true; break;
                    case "hole": Hole = true; break;
                    case "field": Field = true; break;
                    case "settle": Settle = true; break;
                    case "freeze": Freeze = true; break;
                    case "keep": Keep = true; break;
                    case "sync": Sync = true; break;
                    case "air": Air = true; break;
                    case "feet": Feet = true; break;
                    case "spring": Spring = true; break;
                    case "coin": Coin = true; break;
                    case "walk": Walk = true; break;
                    case "human": Human = true; break;
                    case "vary": Vary = true; break;
                    case "prerot": PreRot = true; break;
                    case "portal": Portal = true; break;
                    case "jet": Jet = true; break;
                    case "roteval": RotEval = true; break;
                    case "bombopen": BombOpen = true; break;
                    case "all": Tags = Proj = Period = Sweep = Carry = Hole = Field = Settle = Freeze = Keep = Sync = Air = Feet = Spring = true; break;
                }
            }
        }
        public static string Describe()
        {
            return (Tags ? "tags " : "") + (Proj ? "proj " : "") + (Period ? "period " : "") + (Sweep ? "sweep " : "") + (Carry ? "carry " : "") + (Hole ? "hole " : "") + (Field ? "field " : "") + (Settle ? "settle " : "") + (Freeze ? "freeze " : "") + (Keep ? "keep " : "") + (Sync ? "sync " : "") + (Air ? "air " : "") + (Feet ? "feet " : "") + (Spring ? "spring " : "") + (Coin ? "coin " : "") + (Walk ? "walk " : "") + (Human ? "human " : "") + (Vary ? "vary " : "") + (PreRot ? "prerot " : "") + (Portal ? "portal " : "") + (Jet ? "jet " : "") + (RotEval ? "roteval " : "") + (BombOpen ? "bombopen" : "");
        }
    }

    // Bolumun kutu modeli: zemin, tehlike ve hedef kutulari. Planlayici bunu ayri bir is parcaciginda
    // kullandigi icin olusturulduktan sonra degismez (her yeniden planlamada yenisi kurulur).
    public sealed class BoxWorld
    {
        public struct Box { public float minx, miny, maxx, maxy; }
        public struct Mover { public Box b; public float vx, vy; public bool hazard; public Box[] path; }
        public struct Circle { public float x, y, r; }
        // Isinlayici: govde trig'e girince karakter (dx,dy)'ye konur, delay kadar donar; readyAt: kurulustan sonra hazir olacagi an.
        public struct Warp { public Box trig; public float dx, dy, delay, cool, readyAt; }
        public const float SampleDt = 0.05f;

        public Box[] solids;
        public Box[] hazards;
        public Mover[] movers;      // hareket ettigi gozlenen kutular; b, kurulus anindaki konumdur
        public Circle[] circles = new Circle[0]; // dairesel tehlike (kara delik cekim bolgesi)
        public Warp[] warps = new Warp[0];
        public Box[] jets = new Box[0];   // alinabilir jetpackler (govde degince karakter jetpackli olur)
        public int periodic;        // donemli hareketi cozulmus kutu sayisi
        public Box goal, start;
        public bool hasGoal, hasStart;
        public int pitCount;
        public float minX, maxX, minY, maxY; // disina cikan olmus sayilir

        public const float HolePullLimit = 4f; // bu hizdan guclu cekim kacilmaz sayilir

        public static bool Overlap(ref Box a, float minx, float miny, float maxx, float maxy)
        {
            return a.minx < maxx && a.maxx > minx && a.miny < maxy && a.maxy > miny;
        }

        public bool InGoal(float minx, float miny, float maxx, float maxy)
        {
            return hasGoal && Overlap(ref goal, minx, miny, maxx, maxy);
        }

        private static Box ToBox(Bounds b, float grow)
        {
            return new Box { minx = b.min.x - grow, miny = b.min.y - grow, maxx = b.max.x + grow, maxy = b.max.y + grow };
        }

        // ---- hareket izleme (ana is parcacigi): her carpistiricinin son 12 saniyelik kutulari ----
        private const int TrackN = 240;
        private sealed class Track
        {
            public Collider2D c;
            public Box[] b = new Box[TrackN];
            public int count, head;       // head: siradaki yazma yeri
            public int lastTick;
            public int period;            // ornek sayisi; 0 = donem bulunamadi
            public int periodTick;
            public float amp;
            public Box[] path; public int pathTick;
            public bool hazard;
            public int lastOnTick = -100000; public Box lastOn;
            public Box At(int back) { return b[((head - 1 - back) % TrackN + TrackN) % TrackN]; } // back=0 en yeni
        }
        private static readonly Dictionary<int, Track> tracks = new Dictionary<int, Track>();
        private static readonly List<Track> trackList = new List<Track>();
        private static int tick, lastRefreshTick = -1000;
        private static float lastFixedTime = -1f;
        private static int fixedSeen;
        private static readonly HashSet<int> loggedHoles = new HashSet<int>();
        private static readonly HashSet<int> loggedBitHazards = new HashSet<int>();

        // Carpistirici kapaliyken (yanip sonen alev gibi) kaydedilen bos ornek.
        private static readonly Box OffBox = new Box { minx = 2e7f, miny = 2e7f, maxx = 2e7f, maxy = 2e7f };
        public static bool IsOff(ref Box q) { return q.minx > 1e7f; }

        public static void ForgetMotion() { tracks.Clear(); trackList.Clear(); lastRefreshTick = -1000; }

        // ---- oyunun kendi tehlike olcutu: karakter govdesinin denetledigi etiket bitleri ----
        private static int projLayer = -2;
        private static int bodyLayer = -1, checkMask = (int)TagComparer.Tag.Hazard, ignoreMask = 0;
        private static void InitBody()
        {
            if (bodyLayer >= 0) return;
            Character ch = Object.FindObjectOfType<Character>();
            if (ch == null || ch.LowerBodyCollider == null) return;
            bodyLayer = ch.LowerBodyCollider.gameObject.layer;
            checkMask = (int)ch.LowerBodyCollider.checkTagMask;
            ignoreMask = (int)ch.LowerBodyCollider.ignoreTagMask;
            Plugin.Log.LogInfo("govde katmani=" + LayerMask.LayerToName(bodyLayer) + " denetlenen=" + ((TagComparer.Tag)checkMask) + " yoksayilan=" + ((TagComparer.Tag)ignoreMask));
            if ((checkMask & (int)TagComparer.Tag.Hazard) == 0) checkMask = (int)TagComparer.Tag.Hazard;
        }

        public static int TagMask(Collider2D c, bool deep)
        {
            CollisionTag ct;
            if (!CollisionTag.AllTags.TryGetValue(c, out ct) && deep) ct = c.GetComponent<CollisionTag>();
            if (ct != null) return (int)ct.bitMask;
            int m = 0;
            foreach (string part in c.tag.Split('_'))
            {
                TagComparer.Tag tg;
                if (TagComparer.stringToTagDict.TryGetValue(part, out tg)) m |= (int)tg;
            }
            return m;
        }

        // deep: kapali (elde tutulan) parcalarda CollisionTag bilesenine dogrudan bakilir.
        public static bool IsHazard(Collider2D c, bool deep = false)
        {
            if (!Feat.Tags) return false;
            InitBody();
            int m = TagMask(c, deep);
            if ((m & (int)TagComparer.Tag.Deathpit) != 0) return false; // cukurlar ayri ele aliniyor
            if (projLayer == -2) projLayer = LayerMask.NameToLayer("ProjectileTrigger");
            if (Feat.Proj && c.gameObject.layer == projLayer && c.enabled && c.GetComponentInParent<Projectile>() != null) return true;   // ok, alev, top: degince oldurur
            if ((m & ignoreMask) != 0 || (m & checkMask) == 0) return false;
            return bodyLayer < 0 || !Physics2D.GetIgnoreLayerCollision(c.gameObject.layer, bodyLayer);
        }

        private static bool Relevant(Collider2D c, int fixedLayer, int placedLayer)
        {
            if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) return false;
            if (IsHazard(c)) return true;
            int layer = c.gameObject.layer;
            if (layer != fixedLayer && layer != placedLayer && layer != 0) return false;
            string tag = c.tag;
            if (tag.StartsWith("Hazard")) return true;
            return tag.StartsWith("Solid") && !c.isTrigger;
        }

        // Her sabit adimda (kac bot olursa olsun) bir kez is gorur; 0,05 sn'de bir ornek alir.
        public static void SampleMotion()
        {
            if (Time.fixedTime == lastFixedTime) return;
            lastFixedTime = Time.fixedTime;
            if (++fixedSeen % 3 != 0) return;
            tick++;
            if (tick - lastRefreshTick >= 5)
            {
                lastRefreshTick = tick;
                int fl = LayerMask.NameToLayer("Fixed"), pl = LayerMask.NameToLayer("Placed");
                foreach (Collider2D c in Object.FindObjectsOfType<Collider2D>())
                {
                    int id = c.GetInstanceID();
                    if (tracks.ContainsKey(id) || !Relevant(c, fl, pl)) continue;
                    Track t = new Track { c = c, hazard = IsHazard(c) || c.tag.StartsWith("Hazard") };
                    tracks[id] = t;
                    trackList.Add(t);
                }
            }
            bool anyDead = false;
            for (int i = 0; i < trackList.Count; i++)
            {
                Track t = trackList[i];
                if (t.c == null) { anyDead = true; continue; }
                Box q;
                if (t.c.enabled && t.c.gameObject.activeInHierarchy)
                {
                    Bounds bd = t.c.bounds;
                    q = new Box { minx = bd.min.x, miny = bd.min.y, maxx = bd.max.x, maxy = bd.max.y };
                    t.lastOn = q; t.lastOnTick = tick;
                }
                else q = OffBox;
                t.b[t.head] = q;
                t.head = (t.head + 1) % TrackN;
                if (t.count < TrackN) t.count++;
                t.lastTick = tick;
                if (t.count >= 30 && tick - t.periodTick >= 10) { t.periodTick = tick; FindPeriod(t); }
            }
            if (anyDead)
            {
                trackList.RemoveAll(t => t.c == null);
                tracks.Clear();
                foreach (Track t in trackList) tracks[t.c.GetInstanceID()] = t;
            }
        }

        private static void FindPeriod(Track t)
        {
            int n = t.count, on = 0;
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            float s0 = float.MaxValue, s1 = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                Box q = t.At(i);
                if (IsOff(ref q)) continue;
                on++;
                float cx = q.minx + q.maxx, cy = q.miny + q.maxy; // iki kat merkez
                if (cx < x0) x0 = cx; if (cx > x1) x1 = cx; if (cy < y0) y0 = cy; if (cy > y1) y1 = cy;
                // Donen cisimlerde merkez sabit kalip kutu boyu degisebilir: boyut degisimini de say.
                float sz = (q.maxx - q.minx) + (q.maxy - q.miny);
                if (sz < s0) s0 = sz; if (sz > s1) s1 = sz;
            }
            t.period = 0;
            if (on == 0) return;
            t.amp = (x1 - x0 + y1 - y0) * 0.5f + (s1 - s0);
            if (on < n && t.amp < 1f) t.amp = 1f;   // yanip sonuyor
            if (t.amp < 0.4f) return;
            float limit = 0.04f * t.amp;
            int maxL = n * 2 / 3;
            for (int L = 10; L <= maxL; L++)
            {
                int m = n - L; if (m > L) m = L;
                float err = 0f;
                for (int i = 0; i < m; i++)
                {
                    Box a = t.At(i), b = t.At(i + L);
                    bool ao = IsOff(ref a), bo = IsOff(ref b);
                    if (ao && bo) continue;
                    if (ao || bo) { err += t.amp; continue; }
                    err += System.Math.Abs(a.minx - b.minx) + System.Math.Abs(a.maxx - b.maxx) + System.Math.Abs(a.miny - b.miny) + System.Math.Abs(a.maxy - b.maxy);
                }
                err /= m * 2f;
                if (err < limit) { t.period = L; return; }
            }
        }

        private static Box[] PathOf(Track tr)
        {
            if (tr.path == null || tr.pathTick != tr.lastTick || tr.path.Length != tr.period)
            {
                // path[P-1] = en yeni ornek; (P-1+k) % P, k ornek sonrasinin ongorusudur.
                Box[] np = new Box[tr.period];
                for (int i = 0; i < tr.period; i++) np[tr.period - 1 - i] = tr.At(i);
                tr.path = np; tr.pathTick = tr.lastTick;
            }
            return tr.path;
        }

        // Ana is parcaciginda cagrilir. exclude: dunyaya katilmayacak parca (elde tutulan).
        public static BoxWorld Build(Placeable exclude = null)
        {
            var solids = new List<Box>();
            var hazards = new List<Box>();
            var movers = new List<Mover>();
            var w = new BoxWorld();
            int fixedLayer = LayerMask.NameToLayer("Fixed");
            int placedLayer = LayerMask.NameToLayer("Placed");
            int pits = 0, periodicCount = 0;
            foreach (Collider2D c in Object.FindObjectsOfType<Collider2D>())
            {
                if (!c.enabled || !c.gameObject.activeInHierarchy) continue;
                int layer = c.gameObject.layer;
                string tag = c.tag;
                if (tag == "Goal") { w.goal = ToBox(c.bounds, 0f); w.hasGoal = true; continue; }
                if (tag == "Start") { w.start = ToBox(c.bounds, 0f); w.hasStart = true; continue; }
                // Olum cukuru (su, lav, bosluk): hangi katmanda olursa olsun tehlike.
                CollisionTag ct = c.GetComponent<CollisionTag>();
                if (ct != null && ct.ContainsAnyTag(TagComparer.Tag.Deathpit)) { hazards.Add(ToBox(c.bounds, 0f)); pits++; continue; }
                if (Feat.Spring && c.name == "Trigger")
                {
                    // Yay: firlatmasi simulatorde yok; ustune basmak plani bozuyor. Tetik alani tehlike sayilir (kacinilir).
                    Placeable sp = c.GetComponentInParent<Placeable>();
                    if (sp != null && sp != exclude && sp.Name != null && sp.Name.Contains("Spring")) { hazards.Add(ToBox(c.bounds, 0.1f)); continue; }
                }
                bool layerOk = layer == fixedLayer || layer == placedLayer || layer == 0;
                bool hazard = IsHazard(c) || (layerOk && tag.StartsWith("Hazard"));
                if (hazard && !(layerOk && tag.StartsWith("Hazard")) && loggedBitHazards.Count < 40 && loggedBitHazards.Add(c.GetInstanceID()))
                {
                    // Yalniz etiket bitleriyle tehlike sayilanlar: modelde yolu kapatan yanlis tehlikeyi bulmak icin.
                    Bounds hb = c.bounds;
                    Placeable hp = c.GetComponentInParent<Placeable>();
                    Plugin.Log.LogInfo("bit tehlikesi: " + (hp != null ? hp.Name + "/" : "") + c.name + " etiket=" + tag + " katman=" + LayerMask.LayerToName(layer) + " tur=" + c.GetType().Name + (c.isTrigger ? " tetik" : "") +
                                       " kutu=(" + hb.min.x.ToString("F1") + "," + hb.min.y.ToString("F1") + ")-(" + hb.max.x.ToString("F1") + "," + hb.max.y.ToString("F1") + ") bit=" + ((TagComparer.Tag)TagMask(c, false)));
                }
                bool solid = !hazard && layerOk && tag.StartsWith("Solid") && !c.isTrigger;
                // Yalniz bitlerle bulunan tehlikeler (bolumun "ic tehlike" kutulari): zeminin icine gomulu ince
                // seritler yuzeyden tasmis gibi gorunup butun zemini olumcul yapiyordu. Inceleri at, kalanini buyutme.
                bool bitOnly = hazard && !(layerOk && tag.StartsWith("Hazard"));
                if (bitOnly && (c.bounds.size.x < 0.3f || c.bounds.size.y < 0.3f)) continue;
                if (!hazard && !solid) continue;
                if (exclude != null && c.GetComponentInParent<Placeable>() == exclude) continue;

                Bounds bd = c.bounds;
                float vx = 0f, vy = 0f;
                Box[] path = null;
                Track tr;
                if (tracks.TryGetValue(c.GetInstanceID(), out tr) && tr.count >= 2 && tick - tr.lastTick <= 2)
                {
                    if (Feat.Period && tr.period > 0 && tr.count >= tr.period)
                    {
                        path = PathOf(tr);
                        periodicCount++;
                    }
                    else
                    {
                        Box q1 = tr.At(0), q0 = tr.At(1);
                        if (!IsOff(ref q1) && !IsOff(ref q0))
                        vx = ((q1.minx + q1.maxx) - (q0.minx + q0.maxx)) * 0.5f / SampleDt;
                        if (!IsOff(ref q1) && !IsOff(ref q0))
                        vy = ((q1.miny + q1.maxy) - (q0.miny + q0.maxy)) * 0.5f / SampleDt;
                        if (vx * vx + vy * vy < 0.09f || vx * vx + vy * vy > 2500f) { vx = 0f; vy = 0f; }
                    }
                }
                Box box = ToBox(bd, hazard ? (bitOnly ? -0.05f : 0.15f) : 0f);
                if (Feat.Sweep && hazard && path == null && tr != null && tr.count >= 2)
                {
                    // Donemi henuz cozulmemis hareketli tehlike (donen balta gibi): simdiye dek supurdugu
                    // alanin tamami tehlike sayilir; donem cozulunce zamanlamayla gecilir.
                    Box u = new Box { minx = bd.min.x, miny = bd.min.y, maxx = bd.max.x, maxy = bd.max.y };
                    for (int i = 0; i < tr.count; i++)
                    {
                        Box q = tr.At(i);
                        if (IsOff(ref q)) continue;
                        if (q.minx < u.minx) u.minx = q.minx; if (q.maxx > u.maxx) u.maxx = q.maxx;
                        if (q.miny < u.miny) u.miny = q.miny; if (q.maxy > u.maxy) u.maxy = q.maxy;
                    }
                    if ((u.maxx - u.minx) - bd.size.x > 0.3f || (u.maxy - u.miny) - bd.size.y > 0.3f)
                        hazards.Add(new Box { minx = u.minx - 0.15f, miny = u.miny - 0.15f, maxx = u.maxx + 0.15f, maxy = u.maxy + 0.15f });
                }
                if (path != null) movers.Add(new Mover { b = box, hazard = hazard, path = path });
                else if (vx != 0f || vy != 0f) movers.Add(new Mover { b = box, vx = vx, vy = vy, hazard = hazard });
                else if (hazard) hazards.Add(box);
                else solids.Add(box);
            }
            // Su an kapali olan (yanip sonen) carpistiricilar: donemi biliniyorsa ongorulur,
            // bilinmiyorsa ve yakin zamanda acik gorulduyse tehlikesi yerinde sayilir.
            for (int i = 0; Feat.Period && i < trackList.Count; i++)
            {
                Track tr = trackList[i];
                if (tr.c == null || (tr.c.enabled && tr.c.gameObject.activeInHierarchy)) continue;
                if (tick - tr.lastOnTick >= TrackN) continue;
                if (exclude != null && tr.c.GetComponentInParent<Placeable>() == exclude) continue;
                if (tr.period > 0 && tr.count >= tr.period)
                {
                    movers.Add(new Mover { b = tr.lastOn, hazard = tr.hazard, path = PathOf(tr) });
                    periodicCount++;
                }
                else if (tr.hazard)
                {
                    Box q = tr.lastOn;
                    hazards.Add(new Box { minx = q.minx - 0.15f, miny = q.miny - 0.15f, maxx = q.maxx + 0.15f, maxy = q.maxy + 0.15f });
                }
            }
            // Kara delikler: cekimin kacilamayacak kadar guclu oldugu daire tehlike sayilir.
            var circles = new List<Circle>();
            GameSettings gs = GameSettings.GetInstance();
            foreach (Blackhole bh in Object.FindObjectsOfType<Blackhole>())
            {
                if (!Feat.Hole || !bh.isActiveAndEnabled) continue;
                if (exclude != null && bh.GetComponentInParent<Placeable>() == exclude) continue;
                float cut = Mathf.Sqrt(Mathf.Max(bh.cutoffDistanceSqr, 0f));
                float r = bh.deathDistance + 1f;
                if (gs != null && gs.blackholeRange != null)
                {
                    for (float d = cut; d > 0f; d -= 0.25f)
                    {
                        if (Mathf.Abs(gs.blackholePull * gs.blackholeRange.Evaluate(d)) >= HolePullLimit) { if (d + 0.25f > r) r = d + 0.25f; break; }
                    }
                }
                Vector3 hp = bh.transform.position - bh.KillOffset;
                circles.Add(new Circle { x = hp.x, y = hp.y, r = r });
                if (loggedHoles.Add(bh.GetInstanceID()))
                {
                    var sb = new System.Text.StringBuilder();
                    if (gs != null && gs.blackholeRange != null)
                        for (float d = 0.5f; d <= cut + 0.01f; d += 0.5f) sb.Append(' ').Append(d.ToString("F1")).Append(':').Append((gs.blackholePull * gs.blackholeRange.Evaluate(d)).ToString("F1"));
                    Plugin.Log.LogInfo("kara delik @" + bh.transform.position.ToString("F1") + " olumMesafesi=" + bh.deathDistance.ToString("F2") + " kesme=" + cut.ToString("F1") + " kayma=" + bh.KillOffset.ToString("F2") + " tehlikeYaricapi=" + r.ToString("F2") + " cekim(mesafe:hiz)=" + sb);
                }
            }
            w.circles = circles.ToArray();
            if (Feat.Portal) w.warps = BuildWarps(exclude);
            if (Feat.Jet) w.jets = BuildJets(exclude);
            w.periodic = periodicCount;
            w.solids = solids.ToArray();
            w.hazards = hazards.ToArray();
            w.movers = movers.ToArray();
            w.ComputeLimits();
            // Oyunun kendi dusme siniri: karakter bu yuksekligin altina inerse olur.
            GameControl gc = LobbyManager.instance != null ? LobbyManager.instance.CurrentGameController : null;
            if (gc != null && gc.LevelLayout != null)
            {
                float kill = gc.LevelLayout.MinimumCharacterPosition - 0.44f + 0.4f;
                if (kill > w.minY) w.minY = kill;
            }
            w.pitCount = pits;
            return w;
        }

        // Teleporter.cs: yeni konan portal, eslesmemis en eski portala baglanir (ConnectToAnotherTeleporter);
        // govde (Player+Body) etkin carpistiriciya girince CanTeleport ise karakter Destination.TeleportPosition'a konur.
        private static readonly HashSet<int> loggedWarps = new HashSet<int>();
        private static BoxWorld.Warp[] BuildWarps(Placeable exclude)
        {
            var l = new List<Warp>();
            foreach (Teleporter tp in Teleporter.AllTeleporters)
            {
                if (tp == null || !tp.isActiveAndEnabled || !tp.Placed) continue;
                Teleporter d = tp.Destination;
                if (d == null || !d.Placed || tp.IsTemporarilyDisabled || d.IsTemporarilyDisabled) continue;
                if (exclude != null && (tp == exclude || d == exclude)) continue;
                if (tp.Blocked || d.Blocked) continue; // icinde parca var: ne zaman acilacagi bilinmiyor
                var acs = Traverse.Create(tp).Field("ActiveCollidersNew").GetValue<List<CheckColliding>>();
                if (acs == null || acs.Count == 0 || acs[0] == null) continue;
                BoxCollider2D bc = acs[0].GetComponent<BoxCollider2D>();
                if (bc == null) continue;
                Bounds b = bc.bounds;
                float ready = 0f;
                if (!tp.ready)
                {
                    float cd = Traverse.Create(tp).Field("coolDownTimer").GetValue<float>();
                    ready = Mathf.Max(cd, 0f) + 0.4f; // acilma canlandirmasi (setReadyTrue) icin pay
                }
                Vector3 dp = d.TeleportPosition.position;
                l.Add(new Warp { trig = ToBox(b, -0.05f), dx = dp.x, dy = dp.y, delay = tp.TimeToTeleport, cool = tp.CoolDownTime, readyAt = ready });
                if (loggedWarps.Add(tp.GetInstanceID()))
                    Plugin.Log.LogInfo("portal @" + tp.transform.position.ToString("F1") + " -> " + dp.ToString("F1") + " kutu=(" + b.min.x.ToString("F1") + "," + b.min.y.ToString("F1") + ")-(" + b.max.x.ToString("F1") + "," + b.max.y.ToString("F1") + ") sure=" + tp.TimeToTeleport.ToString("F2") + " bekleme=" + tp.CoolDownTime.ToString("F2") + " hazir=" + tp.ready);
            }
            return l.ToArray();
        }

        private static readonly HashSet<int> loggedJets = new HashSet<int>();
        private static Box[] BuildJets(Placeable exclude)
        {
            var l = new List<Box>();
            foreach (Jetpack j in Object.FindObjectsOfType<Jetpack>())
            {
                if (j == null || !j.isActiveAndEnabled || !j.Active || j.Carrier != null) continue;
                if (exclude != null && j == exclude) continue;
                bool any = false; Bounds u = default(Bounds);
                foreach (Collider2D c in j.GetComponentsInChildren<Collider2D>())
                {
                    if (!c.enabled || !c.isTrigger) continue;
                    if (!any) { u = c.bounds; any = true; } else u.Encapsulate(c.bounds);
                }
                if (!any) continue;
                l.Add(ToBox(u, -0.05f));
                if (loggedJets.Add(j.GetInstanceID()))
                    Plugin.Log.LogInfo("jetpack @" + j.transform.position.ToString("F1") + " kutu=(" + u.min.x.ToString("F1") + "," + u.min.y.ToString("F1") + ")-(" + u.max.x.ToString("F1") + "," + u.max.y.ToString("F1") + ")");
            }
            return l.ToArray();
        }

        private void ComputeLimits()
        {
            minX = float.MaxValue; maxX = float.MinValue; minY = float.MaxValue; maxY = float.MinValue;
            foreach (Box b in solids)
            {
                if (b.maxx - b.minx > 60f) continue; // dev taban kutusu sinirlari sisirmesin
                if (b.minx < minX) minX = b.minx;
                if (b.maxx > maxX) maxX = b.maxx;
                if (b.miny < minY) minY = b.miny;
                if (b.maxy > maxY) maxY = b.maxy;
            }
            minX -= 6f; maxX += 6f; minY -= 3f; maxY += 12f;
        }

        // ---- mesafe haritasi: hedeften, duvarlarin ve sabit tehlikelerin etrafindan dolasarak olculen uzaklik ----
        public const float Cell = 0.5f;
        private sealed class Field { public float[] d; public int gw, gh; public float x0, y0; }
        private Field field;
        private static readonly Dictionary<long, Field> fieldCache = new Dictionary<long, Field>();
        private static readonly object fieldLock = new object();

        private long Signature()
        {
            double a = solids.Length * 31.0 + hazards.Length * 17.0 + goal.minx * 7.0 + goal.miny * 3.0 + minX + minY * 5.0 + maxX * 11.0 + maxY * 13.0;
            for (int i = 0; i < solids.Length; i++) a += solids[i].minx * 1.37 + solids[i].miny * 2.11 + solids[i].maxx * 0.71 + solids[i].maxy * 0.53 + i * 0.001 * solids[i].minx;
            for (int i = 0; i < hazards.Length; i++) a += hazards[i].minx * 1.91 + hazards[i].miny * 0.83 + hazards[i].maxx * 0.47 + hazards[i].maxy * 1.13;
            return System.BitConverter.DoubleToInt64Bits(a);
        }

        private Field GetField()
        {
            if (field != null) return field;
            long sig = Signature();
            lock (fieldLock)
            {
                Field f;
                if (!fieldCache.TryGetValue(sig, out f))
                {
                    f = MakeField();
                    if (fieldCache.Count > 24) fieldCache.Clear();
                    fieldCache[sig] = f;
                }
                field = f;
            }
            return field;
        }

        private static void Block(bool[] blocked, Field f, Box b, float padX, float padDown, float padUp)
        {
            int i0 = (int)System.Math.Floor((b.minx - padX - f.x0) / Cell), i1 = (int)System.Math.Floor((b.maxx + padX - f.x0) / Cell);
            int j0 = (int)System.Math.Floor((b.miny - padUp - f.y0) / Cell), j1 = (int)System.Math.Floor((b.maxy + padDown - f.y0) / Cell);
            if (i0 < 0) i0 = 0; if (j0 < 0) j0 = 0; if (i1 >= f.gw) i1 = f.gw - 1; if (j1 >= f.gh) j1 = f.gh - 1;
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    // Hucre merkezi, karakter govdesinin merkezi sayilir.
                    float cx = f.x0 + (i + 0.5f) * Cell, cy = f.y0 + (j + 0.5f) * Cell;
                    if (cx > b.minx - padX && cx < b.maxx + padX && cy > b.miny - padUp && cy < b.maxy + padDown) blocked[j * f.gw + i] = true;
                }
        }

        private Field MakeField()
        {
            var f = new Field();
            f.x0 = minX; f.y0 = minY;
            f.gw = (int)System.Math.Ceiling((maxX - minX) / Cell) + 1;
            f.gh = (int)System.Math.Ceiling((maxY - minY) / Cell) + 1;
            if (f.gw < 1 || f.gh < 1 || f.gw * (long)f.gh > 400000 || !hasGoal) { f.gw = 0; f.gh = 0; f.d = new float[0]; return f; }
            int n = f.gw * f.gh;
            var blocked = new bool[n];
            // Govde yarim olculeri (biraz kisilmis): merkezden yana 0,35, asagi 0,7, yukari 0,7.
            foreach (Box b in solids) Block(blocked, f, b, 0.35f, 0.7f, 0.7f);
            foreach (Box b in hazards) Block(blocked, f, b, 0.3f, 0.6f, 0.6f);
            f.d = new float[n];
            for (int i = 0; i < n; i++) f.d[i] = -1f;
            var q = new Queue<int>();
            int gi0 = (int)System.Math.Floor((goal.minx - f.x0) / Cell), gi1 = (int)System.Math.Floor((goal.maxx - f.x0) / Cell);
            int gj0 = (int)System.Math.Floor((goal.miny - f.y0) / Cell), gj1 = (int)System.Math.Floor((goal.maxy - f.y0) / Cell);
            for (int j = gj0; j <= gj1; j++)
                for (int i = gi0; i <= gi1; i++)
                {
                    if (i < 0 || j < 0 || i >= f.gw || j >= f.gh) continue;
                    f.d[j * f.gw + i] = 0f; q.Enqueue(j * f.gw + i);
                }
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                int ci = c % f.gw, cj = c / f.gw;
                float dc = f.d[c];
                for (int k = 0; k < 4; k++)
                {
                    int ni = ci + (k == 0 ? 1 : k == 1 ? -1 : 0), nj = cj + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (ni < 0 || nj < 0 || ni >= f.gw || nj >= f.gh) continue;
                    int nc = nj * f.gw + ni;
                    if (f.d[nc] >= 0f || blocked[nc]) continue;
                    f.d[nc] = dc + Cell;
                    q.Enqueue(nc);
                }
            }
            return f;
        }

        // Govde merkezi (x, y) icin hedefe dolanarak uzaklik; bilinmiyorsa -1.
        public float PathDist(float x, float y)
        {
            Field f = GetField();
            if (f.gw == 0) return -1f;
            int i = (int)System.Math.Floor((x - f.x0) / Cell), j = (int)System.Math.Floor((y - f.y0) / Cell);
            if (i < 0 || j < 0 || i >= f.gw || j >= f.gh) return -1f;
            float best = f.d[j * f.gw + i];
            if (best >= 0f) return best;
            // Kapali hucrede (duvara yaslanmis) olabilir: yakin komsulara bak.
            for (int dj = -2; dj <= 2; dj++)
                for (int di = -2; di <= 2; di++)
                {
                    int a = i + di, b = j + dj;
                    if (a < 0 || b < 0 || a >= f.gw || b >= f.gh) continue;
                    float v = f.d[b * f.gw + a];
                    if (v >= 0f) { v += (System.Math.Abs(di) + System.Math.Abs(dj)) * Cell; if (best < 0f || v < best) best = v; }
                }
            return best;
        }

        // Yerlestirme denemeleri icin: ayni dunya + ek kutular (sinirlar degismez).
        public BoxWorld WithWarps(Warp[] extra)
        {
            var w = (BoxWorld)MemberwiseClone();
            var l = new List<Warp>(warps); l.AddRange(extra); w.warps = l.ToArray();
            return w;
        }

        public BoxWorld With(List<Box> extraSolids, List<Box> extraHazards)
        {
            var w = (BoxWorld)MemberwiseClone();
            w.field = null;
            if (extraSolids != null && extraSolids.Count > 0)
            {
                var l = new List<Box>(solids); l.AddRange(extraSolids); w.solids = l.ToArray();
            }
            if (extraHazards != null && extraHazards.Count > 0)
            {
                var l = new List<Box>(hazards); l.AddRange(extraHazards); w.hazards = l.ToArray();
            }
            return w;
        }
    }

    // Bir aramanin (tek is parcacigi) kullandigi zamanli gorunum: hareketli kutular t kadar ilerletilir.
    public sealed class TimedWorld : ISimWorld, ISimCarrier, ISimWarp
    {
        public readonly BoxWorld w;
        public float t;
        public TimedWorld(BoxWorld world) { w = world; }

        public bool TryWarp(ref SimState s, CharParams p)
        {
            float minx = s.x - p.halfWidth, miny = s.y - p.feetOffset, maxx = s.x + p.halfWidth, maxy = s.y + p.topOffset;
            if (!s.jet)
            {
                BoxWorld.Box[] j = w.jets;
                for (int i = 0; i < j.Length; i++) if (BoxWorld.Overlap(ref j[i], minx, miny, maxx, maxy)) { s.jet = true; break; }
            }
            BoxWorld.Warp[] a = w.warps;
            if (a.Length == 0 || s.warpCool > 0f) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (t < a[i].readyAt) continue;
                if (!BoxWorld.Overlap(ref a[i].trig, minx, miny, maxx, maxy)) continue;
                s.x = a[i].dx; s.y = a[i].dy;
                s.frozen = a[i].delay;
                s.warpCool = a[i].delay + a[i].cool + 0.4f;
                CharSim.Sense(ref s, this, p);
                s.dead = false; // donukken carpistiricilar kapali; cozulunce yeniden bakilir
                return true;
            }
            return false;
        }

        public bool Solid(float minx, float miny, float maxx, float maxy)
        {
            BoxWorld.Box[] a = w.solids;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].minx < maxx && a[i].maxx > minx && a[i].miny < maxy && a[i].maxy > miny) return true;
            }
            BoxWorld.Mover[] m = w.movers;
            for (int i = 0; i < m.Length; i++)
            {
                if (m[i].hazard) continue;
                if (m[i].path != null)
                {
                    // Ornekler arasi dogrusal aradegerleme: zemin puruzsuz hareket eder.
                    BoxWorld.Box[] pa = m[i].path;
                    float u = t / BoxWorld.SampleDt; int k0 = (int)u; float f = u - k0;
                    BoxWorld.Box q0 = pa[(pa.Length - 1 + k0) % pa.Length], q1 = pa[(pa.Length + k0) % pa.Length];
                    if (BoxWorld.IsOff(ref q0)) continue;
                    if (BoxWorld.IsOff(ref q1)) q1 = q0;
                    if (q0.minx + (q1.minx - q0.minx) * f < maxx && q0.maxx + (q1.maxx - q0.maxx) * f > minx &&
                        q0.miny + (q1.miny - q0.miny) * f < maxy && q0.maxy + (q1.maxy - q0.maxy) * f > miny) return true;
                    continue;
                }
                float et = (Feat.Sync && t > 0.4f) ? 0.4f : t; float dx = m[i].vx * et, dy = m[i].vy * et;
                if (m[i].b.minx + dx < maxx && m[i].b.maxx + dx > minx && m[i].b.miny + dy < maxy && m[i].b.maxy + dy > miny) return true;
            }
            return false;
        }

        // Verilen kutunun (ayak alti) degdigi hareketli zeminin hizi.
        public void Carry(float minx, float miny, float maxx, float maxy, out float vx, out float vy)
        {
            vx = 0f; vy = 0f;
            if (!Feat.Carry) return;
            BoxWorld.Mover[] m = w.movers;
            for (int i = 0; i < m.Length; i++)
            {
                if (m[i].hazard) continue;
                if (m[i].path != null)
                {
                    BoxWorld.Box[] pa = m[i].path;
                    float u = t / BoxWorld.SampleDt; int k0 = (int)u; float f = u - k0;
                    BoxWorld.Box q0 = pa[(pa.Length - 1 + k0) % pa.Length], q1 = pa[(pa.Length + k0) % pa.Length];
                    if (BoxWorld.IsOff(ref q0) || BoxWorld.IsOff(ref q1)) continue;
                    if (q0.minx + (q1.minx - q0.minx) * f < maxx && q0.maxx + (q1.maxx - q0.maxx) * f > minx &&
                        q0.miny + (q1.miny - q0.miny) * f < maxy && q0.maxy + (q1.maxy - q0.maxy) * f > miny)
                    {
                        vx = ((q1.minx + q1.maxx) - (q0.minx + q0.maxx)) * 0.5f / BoxWorld.SampleDt;
                        vy = (q1.maxy - q0.maxy) / BoxWorld.SampleDt;
                        if (vx * vx + vy * vy > 900f) { vx = 0f; vy = 0f; } // donem dikisindeki sicrama
                        return;
                    }
                    continue;
                }
                float et = (Feat.Sync && t > 0.4f) ? 0.4f : t; float dx = m[i].vx * et, dy = m[i].vy * et;
                if (m[i].b.minx + dx < maxx && m[i].b.maxx + dx > minx && m[i].b.miny + dy < maxy && m[i].b.maxy + dy > miny)
                {
                    vx = m[i].vx; vy = m[i].vy;
                    return;
                }
            }
        }

        public bool Hazard(float minx, float miny, float maxx, float maxy)
        {
            if (miny < w.minY || minx < w.minX || maxx > w.maxX) return true;
            BoxWorld.Box[] a = w.hazards;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].minx < maxx && a[i].maxx > minx && a[i].miny < maxy && a[i].maxy > miny) return true;
            }
            BoxWorld.Circle[] cs = w.circles;
            for (int i = 0; i < cs.Length; i++)
            {
                float px = cs[i].x < minx ? minx : (cs[i].x > maxx ? maxx : cs[i].x);
                float py = cs[i].y < miny ? miny : (cs[i].y > maxy ? maxy : cs[i].y);
                float ddx = px - cs[i].x, ddy = py - cs[i].y;
                if (ddx * ddx + ddy * ddy < cs[i].r * cs[i].r) return true;
            }
            BoxWorld.Mover[] m = w.movers;
            if (m.Length > 0)
            {
                // Dogrusal ongoru zamanla guvenilmezlesir: tehlike kutusunu t ile buyut.
                float grow = t < 1.2f ? 0.5f * t : 0.6f;
                for (int i = 0; i < m.Length; i++)
                {
                    if (!m[i].hazard) continue;
                    if (m[i].path != null)
                    {
                        // Komsu ornekler (bir once, iki sonra) tek tek + pay: zamanlama hatasini da kapsar.
                        BoxWorld.Box[] pa = m[i].path;
                        int k = pa.Length - 1 + (int)(t / BoxWorld.SampleDt);
                        const float pad = 0.3f;
                        for (int j = -1; j <= 2; j++)
                        {
                            BoxWorld.Box q = pa[(k + j) % pa.Length];
                            if (q.minx > 1e7f) continue;
                            if (q.minx - pad < maxx && q.maxx + pad > minx && q.miny - pad < maxy && q.maxy + pad > miny) return true;
                        }
                        continue;
                    }
                    float et = (Feat.Sync && t > 0.4f) ? 0.4f : t; float dx = m[i].vx * et, dy = m[i].vy * et;
                    if (m[i].b.minx + dx - grow < maxx && m[i].b.maxx + dx + grow > minx && m[i].b.miny + dy - grow < maxy && m[i].b.maxy + dy + grow > miny) return true;
                }
            }
            return false;
        }
    }
}
