using System.Collections.Generic;

namespace UCHBot
{
    public sealed class Plan
    {
        public SimInput[] actions;   // her biri Planner.Chunk sabit adim boyunca uygulanir
        public SimState[] states;    // states[i]: actions[i] uygulanmadan onceki durum; son eleman bitis durumu
        public bool reachesGoal;
        public float bestH;          // ulasilan en iyi dugumun hedefe kalan tahmini suresi
        public int expanded;
        public long millis;
    }

    // Karakter simulatoru ustunde A* (girdi dizisi aramasi). Dunya ve parametreler degismez oldugu icin
    // ayri bir is parcaciginda calistirilabilir.
    public static class Planner
    {
        public const int Chunk = 6;            // 0,1 sn
        public const float HalfW = 0.43f, Feet = 0.44f, Top = 1.19f;
        private const float Weight = 1.6f;     // sezgisel agirligi (hiz icin en iyiden biraz odun)

        private sealed class Node
        {
            public SimState s;
            public float g, f, h;
            public Node parent;
            public sbyte dir;
            public bool jump, walk;
        }

        // Son dort eylem yurume (kosmadan): cikinti ve tuzak yaninda daha az hiz, daha ince ayar (Feat.Walk).
        private static readonly sbyte[] Dirs = { 1, 1, 0, 0, -1, -1, 1, 1, -1, -1 };
        private static readonly bool[] Jumps = { false, true, false, true, false, true, false, true, false, true };
        private static readonly bool[] Walks = { false, false, false, false, false, false, true, true, true, true };

        public static SimInput MakeInput(int dir, bool jump, bool walk = false)
        {
            SimInput i = default(SimInput);
            i.left = dir < 0 ? 1f : 0f;
            i.right = dir > 0 ? 1f : 0f;
            i.jump = jump;
            i.sprint = dir != 0 && !walk;
            return i;
        }

        // Kutuya varis suresi tahmini (yatayda kosu, dikeyde ziplama/dusme).
        private static float HBox(float cx, float cy, ref BoxWorld.Box b)
        {
            float dx = cx < b.minx ? b.minx - cx : (cx > b.maxx ? cx - b.maxx : 0f);
            float up = cy < b.miny ? b.miny - cy : 0f;
            float down = cy > b.maxy ? cy - b.maxy : 0f;
            float tx = dx / 12.8f, ty = up / 9f + down / 20f;
            return tx > ty ? tx : ty;
        }

        private static float H(ref SimState s, BoxWorld w)
        {
            float h = H0(ref s, w);
            BoxWorld.Warp[] a = w.warps;
            if (a.Length == 0 || h <= 0f) return h;
            // Isinlayicidan gecen yol: girise varis + donma + cikistan hedefe.
            float cx = s.x, cy = s.y + 0.4f;
            for (int i = 0; i < a.Length; i++)
            {
                if (s.frozen > 0f) break;
                float hv = HBox(cx, cy, ref a[i].trig) + a[i].delay + HBox(a[i].dx, a[i].dy + 0.4f, ref w.goal);
                if (hv < h) h = hv;
            }
            return h;
        }

        private static float H0(ref SimState s, BoxWorld w)
        {
            if (!w.hasGoal) return 0f;
            if (Feat.Field)
            {
                float pd = w.PathDist(s.x, s.y + 0.375f);
                if (pd >= 0f) return pd / 12.8f;
            }
            float cx = s.x, cy = s.y + 0.4f;
            float dx = cx < w.goal.minx ? w.goal.minx - cx : (cx > w.goal.maxx ? cx - w.goal.maxx : 0f);
            float up = cy < w.goal.miny ? w.goal.miny - cy : 0f;
            float down = cy > w.goal.maxy ? cy - w.goal.maxy : 0f;
            float tx = dx / 12.8f, ty = up / 9f + down / 20f;
            return (tx > ty ? tx : ty) + (Feat.Field ? 2f : 0f); // haritada yeri yok: ulasilamaz bolge, cezali
        }

        public static float Remaining(float x, float y, BoxWorld w)
        {
            SimState s = default(SimState);
            s.x = x; s.y = y;
            return H(ref s, w);
        }

        private static long Key(ref SimState s, bool jump)
        {
            long qx = (long)System.Math.Floor(s.x * 4f) + 4096;
            long qy = (long)System.Math.Floor(s.y * 4f) + 4096;
            long qvx = (long)System.Math.Floor(s.vx / 3.3f) + 32;
            long qvy = (long)System.Math.Floor(s.vy / 4f) + 32;
            long k = qx;
            k = k * 8192 + qy;
            k = k * 64 + qvx;
            k = k * 64 + qvy;
            k = k * 2 + (s.onGround ? 1 : 0);
            k = k * 2 + (jump ? 1 : 0);
            // Donukken konum ve hiz degismez: kalan donma suresi anahtarda olmazsa isinlanma sonrasi butun dugumler budanir.
            int fz = s.frozen > 0f ? (int)(s.frozen * 10f) + 1 : 0; if (fz > 30) fz = 30;
            k = k * 32 + fz + (fz == 0 && s.warpCool > 0f ? 31 : 0);
            k = k * 2 + (s.jet ? 1 : 0);
            return k;
        }

        // Kismi planin bittigi yerde girdi kesilince karakter guvenle duruyor mu? (Cikintinin ucunda
        // hizla biten plan, karakteri hiziyla bosluga ucurur.)
        private static bool Settles(SimState s, float t, TimedWorld tw, CharParams p)
        {
            SimInput none = default(SimInput);
            for (int k = 0; k < 36; k++)
            {
                tw.t = t + k * (1f / 60f);
                CharSim.Step(ref s, in none, tw, p);
                if (s.dead) return false;
            }
            return s.onGround && System.Math.Abs(s.vx) < 1.5f;
        }

        public static Plan Search(SimState start, BoxWorld w, CharParams p, int maxExpand, int maxMillis, float t0 = 0f, int seed = 0, float vary = 0f)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            TimedWorld tw = new TimedWorld(w);
            bool timed = w.movers.Length > 0;
            var open = new Heap();
            var best = new Dictionary<long, float>(8192);
            Node root = new Node { s = start, g = 0f };
            root.h = H(ref root.s, w);
            root.f = root.h * Weight;
            open.Push(root);
            Node bestNode = root;
            Node goalNode = null;
            int expanded = 0;
            const float dtChunk = Chunk / 60f;

            while (open.Count > 0 && expanded < maxExpand)
            {
                if ((expanded & 63) == 0 && sw.ElapsedMilliseconds > maxMillis) break;
                Node n = open.Pop();
                expanded++;
                int nAct = Feat.Walk ? 10 : 6;
                for (int a = 0; a < nAct; a++)
                {
                    SimState s = n.s;
                    SimInput inp = MakeInput(Dirs[a], Jumps[a], Walks[a]);
                    bool dead = false, goal = false;
                    for (int k = 0; k < Chunk; k++)
                    {
                        tw.t = t0 + n.g + k * (1f / 60f);
                        CharSim.Step(ref s, in inp, tw, p);
                        if (s.dead) { dead = true; break; }
                        if (w.InGoal(s.x - HalfW, s.y - Feet, s.x + HalfW, s.y + Top)) { goal = true; break; }
                    }
                    if (dead) continue;
                    float g = n.g + dtChunk;
                    if (vary > 0f)
                    {
                        // Bota ve tura ozgu maliyet dokusu: yakin secenekler arasinda her bot baska rotayi yeger.
                        int hx = (int)System.Math.Floor(s.x / 3f), hy = (int)System.Math.Floor(s.y / 3f);
                        uint hsh = (uint)(hx * 73856093) ^ (uint)(hy * 19349663) ^ (uint)(seed * 83492791);
                        hsh ^= hsh >> 13; hsh *= 0x5bd1e995; hsh ^= hsh >> 15;
                        g += dtChunk * vary * ((hsh & 1023) / 1023f);
                    }
                    Node c = new Node { s = s, g = g, parent = n, dir = Dirs[a], jump = Jumps[a], walk = Walks[a] };
                    if (goal) { c.h = 0f; goalNode = c; break; }
                    long key = Key(ref s, Jumps[a]);
                    if (timed) key = key * 64 + ((long)(g * 5f) & 63);
                    float old;
                    if (best.TryGetValue(key, out old) && old <= g) continue;
                    best[key] = g;
                    c.h = H(ref c.s, w);
                    c.f = g + c.h * Weight;
                    open.Push(c);
                    // Kismi plan icin: hedefe en yakin, yerde duran dugum (havada biten plan bosluga atlatir).
                    if (c.s.onGround && c.h < bestNode.h && (!Feat.Settle || Settles(c.s, t0 + g, tw, p))) bestNode = c;
                }
                if (goalNode != null) break;
            }

            Node end = goalNode ?? bestNode;
            var acts = new List<SimInput>();
            var states = new List<SimState>();
            states.Add(end.s);
            for (Node q = end; q.parent != null; q = q.parent)
            {
                acts.Add(MakeInput(q.dir, q.jump, q.walk));
                states.Add(q.parent.s);
            }
            acts.Reverse();
            states.Reverse();
            return new Plan
            {
                actions = acts.ToArray(),
                states = states.ToArray(),
                reachesGoal = goalNode != null,
                bestH = end.h,
                expanded = expanded,
                millis = sw.ElapsedMilliseconds
            };
        }

        // f degerine gore en kucuk yigin.
        private sealed class Heap
        {
            private readonly List<Node> a = new List<Node>(4096);
            public int Count { get { return a.Count; } }

            public void Push(Node n)
            {
                a.Add(n);
                int i = a.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) >> 1;
                    if (a[parent].f <= a[i].f) break;
                    Node t = a[parent]; a[parent] = a[i]; a[i] = t;
                    i = parent;
                }
            }

            public Node Pop()
            {
                Node top = a[0];
                int last = a.Count - 1;
                a[0] = a[last];
                a.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = i * 2 + 1, r = l + 1, m = i;
                    if (l < last && a[l].f < a[m].f) m = l;
                    if (r < last && a[r].f < a[m].f) m = r;
                    if (m == i) break;
                    Node t = a[m]; a[m] = a[i]; a[i] = t;
                    i = m;
                }
                return top;
            }
        }
    }
}
