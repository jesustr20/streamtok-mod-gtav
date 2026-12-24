using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

namespace StreamTok.GtaV.Effects
{
    /// <summary>
    /// Decoración navideña dentro del mundo (Modo Navidad, ver Christmas.cs): árboles de Navidad, pinos con nieve,
    /// arbustos con adornos, regalos, muñecos de nieve y farolas con nieve a los lados de las calles cercanas al jugador,
    /// con letreros flotantes de "Feliz Navidad".
    ///
    /// Solo existe lo que está cerca del jugador: lo lejano se borra y lo nuevo aparece de a poco (nunca se pasa del límite
    /// de objetos del juego). Todo es decorativo: sin colisión, no estorba ni vuelca autos. Los modelos se buscan por nombre
    /// y se usan solo los que existen en tu versión del juego (el log dice cuáles).
    ///
    /// La carrera usa los mismos modelos para decorar los bordes de la pista (ver Race/RaceScenery.cs).
    /// </summary>
    internal static class ChristmasWorld
    {
        private const int RefreshEveryMs = 900;
        private const int CreatePerFrame = 2;
        private const float MinGap = 9f;        // distancia mínima entre dos adornos de la calle
        private const float MinFromPlayer = 9f; // no aparecen encima del jugador
        private const int SignEvery = 5;        // uno de cada 5 adornos lleva letrero flotante

        private sealed class Kind
        {
            public string Label;
            public int Weight;
            public string[] Candidates;
            public readonly List<string> Valid = new List<string>();
        }

        private static readonly Kind[] Kinds =
        {
            new Kind { Label = "arboles de Navidad", Weight = 3, Candidates = new[] { "m25_2_prop_m52_xmas_tree", "prop_xmas_tree_int", "xm_prop_x17_xmas_tree_int", "xs3_prop_int_xmas_tree_01" } },
            new Kind { Label = "pinos con nieve", Weight = 3, Candidates = new[] { "prop_snow_tree_03_e", "prop_snow_tree_04_d", "prop_snow_tree_03_h" } },
            new Kind { Label = "arbustos con adornos", Weight = 2, Candidates = new[] { "prop_bush_ornament_01", "prop_bush_ornament_02", "prop_bush_ornament_03", "prop_bush_ornament_04" } },
            new Kind { Label = "regalos", Weight = 2, Candidates = new[] { "xm3_prop_xm3_present_01a" } },
            new Kind { Label = "munecos de nieve", Weight = 1, Candidates = new[] { "xm3_prop_xm3_snowman_01a", "xm3_prop_xm3_snowman_01b", "xm3_prop_xm3_snowman_01c", "m25_2_prop_m52_snowman_01a" } },
            new Kind { Label = "farolas y bancas con nieve", Weight = 1, Candidates = new[] { "prop_snow_streetlight01", "prop_snow_bench_01" } },
        };

        private sealed class Deco
        {
            public Prop Prop;
            public Vector3 Pos;
        }

        private sealed class Pending
        {
            public string Model;
            public Vector3 Pos;
            public float Heading;
            public bool Sign;
            public int Tries;
        }

        private static Action<string> _log = _ => { };
        private static Random _rng = new Random();
        private static int _max = 60;
        private static float _radius = 130f;
        private static bool _resolved;
        private static bool _any;
        private static int _nextRefresh;
        private static int _placed;
        private static readonly List<Deco> _deco = new List<Deco>();
        private static readonly List<Pending> _pending = new List<Pending>();

        public static void Init(Action<string> log, Random rng, int max, float radius)
        {
            _log = log ?? (_ => { });
            _rng = rng ?? new Random();
            _max = Math.Max(0, Math.Min(150, max));
            _radius = Math.Max(40f, Math.Min(300f, radius));
        }

        /// <summary>Busca qué modelos existen en esta versión del juego (una sola vez). true si hay al menos uno.</summary>
        public static bool Resolve()
        {
            if (_resolved) return _any;
            _resolved = true;

            foreach (Kind k in Kinds)
            {
                foreach (string name in k.Candidates)
                {
                    try
                    {
                        var m = new Model(name);
                        if (m.IsInCdImage && m.IsValid) k.Valid.Add(name);
                    }
                    catch
                    {
                        // modelo raro: se omite
                    }
                }
                _log($"Navidad (mundo): {k.Label}: {(k.Valid.Count > 0 ? string.Join(", ", k.Valid) : "ninguno en esta version del juego")}");
                if (k.Valid.Count > 0) _any = true;
            }

            if (!_any) _log("Navidad (mundo): no hay ningun modelo de decoracion; no se decora.");
            return _any;
        }

        /// <summary>Todos los modelos usables (para que la carrera los pida una vez).</summary>
        public static IEnumerable<string> AllModels()
        {
            if (!Resolve()) yield break;
            foreach (Kind k in Kinds)
            {
                foreach (string name in k.Valid) yield return name;
            }
        }

        /// <summary>Un modelo al azar, con más peso para árboles y pinos; null si no hay ninguno.</summary>
        public static string PickModel(Random rng)
        {
            if (!Resolve()) return null;

            int total = 0;
            foreach (Kind k in Kinds)
            {
                if (k.Valid.Count > 0) total += k.Weight;
            }
            if (total == 0) return null;

            int roll = rng.Next(total);
            foreach (Kind k in Kinds)
            {
                if (k.Valid.Count == 0) continue;
                if (roll < k.Weight) return k.Valid[rng.Next(k.Valid.Count)];
                roll -= k.Weight;
            }
            return null;
        }

        // ================================================================ cada frame

        public static void Update(bool on)
        {
            if (!on || _max <= 0 || !Resolve()) return;

            CreatePending();

            int now = Game.GameTime;
            if (now < _nextRefresh) return;
            _nextRefresh = now + RefreshEveryMs;
            Refresh();
        }

        private static void Refresh()
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;

            Vector3 here = player.Position;

            // Se borra lo que quedó lejos.
            for (int i = _deco.Count - 1; i >= 0; i--)
            {
                Deco d = _deco[i];
                bool gone = d.Prop == null || !d.Prop.Exists();
                if (gone || d.Pos.DistanceTo(here) > _radius + 60f)
                {
                    Christmas.RemoveSigns(d);
                    if (!gone) EntityDelete(d.Prop);
                    _deco.RemoveAt(i);
                }
            }

            // Dentro de un interior no se decora.
            if (Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, player.Handle) != 0) return;

            // Se completa hasta el máximo, unos pocos por vuelta.
            int tries = 0;
            while (_deco.Count + _pending.Count < _max && tries < 4)
            {
                tries++;
                double angle = _rng.NextDouble() * Math.PI * 2.0;
                float dist = 25f + (float)_rng.NextDouble() * (_radius - 25f);
                Vector3 sample = new Vector3(here.X + (float)Math.Cos(angle) * dist, here.Y + (float)Math.Sin(angle) * dist, here.Z);

                if (!TryRoadSide(sample, here.Z, out Vector3 pos, out float heading)) continue;
                if (pos.DistanceTo(here) < MinFromPlayer) continue;
                if (TooClose(pos)) continue;

                string model = PickModel(_rng);
                if (model == null) return;

                _placed++;
                _pending.Add(new Pending { Model = model, Pos = pos, Heading = heading, Sign = _placed % SignEvery == 0 });
            }
        }

        /// <summary>Un punto a un lado de la calle más cercana a <paramref name="sample"/>; false si no hay calle o queda en otra altura.</summary>
        private static bool TryRoadSide(Vector3 sample, float playerZ, out Vector3 pos, out float heading)
        {
            pos = Vector3.Zero;
            heading = 0f;

            var nodePos = new OutputArgument();
            var nodeHeading = new OutputArgument();
            bool ok = Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                sample.X, sample.Y, sample.Z, nodePos, nodeHeading, 1, 3.0f, 0);
            if (!ok) return false;

            Vector3 node = nodePos.GetResult<Vector3>();
            float h = nodeHeading.GetResult<float>();
            if (Math.Abs(node.Z - playerZ) > 14f) return false; // puente o túnel: otra altura

            // Perpendicular a la calle: el rumbo 0 mira al norte y crece hacia la izquierda.
            double rad = h * Math.PI / 180.0;
            var right = new Vector3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
            int side = _rng.Next(2) == 0 ? -1 : 1;
            float offset = 9f + (float)_rng.NextDouble() * 4f;

            Vector3 p = node + right * (side * offset);
            float ground = World.GetGroundHeight(new Vector3(p.X, p.Y, node.Z + 4f));
            if (ground <= 0f) return false;
            p.Z = ground;

            pos = p;
            heading = (float)(_rng.NextDouble() * 360.0);
            return true;
        }

        private static bool TooClose(Vector3 pos)
        {
            foreach (Deco d in _deco)
            {
                if (d.Pos.DistanceTo(pos) < MinGap) return true;
            }
            foreach (Pending p in _pending)
            {
                if (p.Pos.DistanceTo(pos) < MinGap) return true;
            }
            return false;
        }

        private static void CreatePending()
        {
            int made = 0;
            for (int i = 0; i < _pending.Count && made < CreatePerFrame; )
            {
                Pending p = _pending[i];
                var model = new Model(p.Model);
                model.Request();
                if (!model.IsLoaded)
                {
                    // Todavía cargando; si tarda demasiado se descarta.
                    if (++p.Tries > 300) _pending.RemoveAt(i); else i++;
                    continue;
                }

                _pending.RemoveAt(i);
                Prop prop = World.CreateProp(model, p.Pos, new Vector3(0f, 0f, p.Heading), false, true);
                if (prop == null) continue;

                made++;
                prop.IsPositionFrozen = true;
                Function.Call(Hash.SET_ENTITY_COLLISION, prop.Handle, false, false);

                var deco = new Deco { Prop = prop, Pos = p.Pos };
                _deco.Add(deco);
                if (p.Sign) Christmas.AddSign(deco, p.Pos + new Vector3(0f, 0f, 7.5f));
            }
        }

        private static void EntityDelete(Prop prop)
        {
            try { if (prop != null && prop.Exists()) prop.Delete(); } catch { /* ya no existe */ }
        }

        /// <summary>Apaga todo: borra la decoración y suelta los modelos.</summary>
        public static void Clear()
        {
            foreach (Deco d in _deco)
            {
                Christmas.RemoveSigns(d);
                EntityDelete(d.Prop);
            }
            _deco.Clear();
            _pending.Clear();

            if (_resolved)
            {
                foreach (Kind k in Kinds)
                {
                    foreach (string name in k.Valid)
                    {
                        try { new Model(name).MarkAsNoLongerNeeded(); } catch { /* sin modelo */ }
                    }
                }
            }
        }
    }
}
