using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using GTA;
using GTA.Math;
using GTA.Native;

namespace StreamTok.GtaV.Effects
{
    /// <summary>
    /// Modo Navidad. Se enciende desde el menú F7 (sección Navidad) o con la acción christmas_mode, y queda guardado
    /// en StreamTok.Christmas.txt (carpeta scripts). Todo lo demás del mod funciona igual: solo cambia el estilo.
    ///
    ///  - Clima navideño con nieve, y huellas en la nieve.
    ///  - Cartel "¡Feliz Año Nuevo 2027!" arriba de la pantalla, con guirnalda de luces.
    ///  - Gorros navideños pegados a la cabeza de las personas cercanas (jugador, pilotos, peatones).
    ///  - Autos con neón rojo y verde que parpadea, humo de las llantas navideño y pintura roja/verde/blanca
    ///    en los vehículos que genera el mod (incluidos los de la carrera).
    ///
    /// Todo se activa y se desactiva sin dejar rastro. Ajustes en el .ini ([Christmas]): ver StreamTokMod.
    /// </summary>
    internal static class Christmas
    {
        private const int WeatherEveryMs = 60000;
        private const int VehiclesEveryMs = 1000;
        private const int BlinkEveryMs = 450;
        private const int HatsEveryMs = 1500;
        private const int MaxLit = 30;

        // Colores navideños.
        private static readonly Color Red = Color.FromArgb(215, 25, 40);
        private static readonly Color Green = Color.FromArgb(15, 140, 60);
        private static readonly Color White = Color.FromArgb(245, 245, 245);
        private static readonly Color Gold = Color.FromArgb(240, 190, 40);

        private static string _file;
        private static Action<string> _log = _ => { };
        private static Random _rng = new Random();

        // Ajustes (del .ini).
        private static string _text = "¡Feliz Año Nuevo 2027!";
        private static string[] _hatModels = new string[0];
        private static Vector3 _hatPos = new Vector3(0.12f, 0f, 0f);
        private static Vector3 _hatRot = new Vector3(0f, -90f, 90f);
        private static float _hatRadius = 70f;
        private static int _maxHats = 30;
        private static bool _lights = true;
        private static bool _hatFallbackCone;
        private static bool _keepWeather = true;

        // Estado (guardado en el archivo).
        private static bool _enabled;
        private static bool _hats = true;
        private static bool _banner = true;
        private static bool _street = true;

        // Estado en ejecución.
        private static int _nextWeather, _nextVehicles, _nextBlink, _nextHats;
        private static bool _phase;
        private static bool _hatModelResolved;
        private static Model _hatModel;
        private static bool _hatModelOk;
        private static bool _hatWarned;
        private static readonly Dictionary<int, Vehicle> _lit = new Dictionary<int, Vehicle>();
        private static readonly Dictionary<int, HatEntry> _hatEntries = new Dictionary<int, HatEntry>();

        // Dibujo.
        private static GTA.UI.TextElement _bannerText;
        private static GTA.UI.ContainerElement _bulb;

        // Natives que pueden tener otro nombre según la versión de ScriptHookVDotNet: se buscan por nombre.
        private static readonly Opt FootSteps = new Opt("SET_FORCE_PED_FOOTSTEPS_TRACKS", "_SET_FORCE_PED_FOOTSTEPS_TRACKS");
        private static readonly Opt VehTrails = new Opt("SET_FORCE_VEHICLE_TRAILS", "_SET_FORCE_VEHICLE_TRAILS");
        private static readonly Opt NeonOn = new Opt("SET_VEHICLE_NEON_ENABLED", "_SET_VEHICLE_NEON_LIGHT_ENABLED", "_SET_VEHICLE_NEON_LIGHT_ENABLED_");
        private static readonly Opt NeonColor = new Opt("SET_VEHICLE_NEON_COLOUR", "_SET_VEHICLE_NEON_LIGHTS_COLOUR", "SET_VEHICLE_NEON_LIGHTS_COLOUR");
        private static readonly Opt SmokeColor = new Opt("SET_VEHICLE_TYRE_SMOKE_COLOR", "SET_VEHICLE_TYRE_SMOKE_COLOUR");

        public static bool Enabled => _enabled;
        public static bool HatsOn => _hats;
        public static bool BannerOn => _banner;

        /// <summary>Decoración dentro del mundo: calles cercanas, bordes de la pista y letreros flotantes.</summary>
        public static bool StreetOn => _street;

        // ================================================================ arranque y estado

        public static void Init(string baseDirectory, Action<string> log, Random rng, string text, string hatModelsCsv,
            string hatOffset, string hatRotation, float hatRadius, int maxHats, bool lights, bool hatFallbackCone, bool keepWeather)
        {
            _log = log ?? (_ => { });
            _rng = rng ?? new Random();
            _file = Path.Combine(baseDirectory, "StreamTok.Christmas.txt");

            string clean = TextUtil.Clean(text, 40);
            if (clean != null) _text = clean;

            var models = new List<string>();
            foreach (string m in (hatModelsCsv ?? "").Split(','))
            {
                string name = m.Trim();
                if (name.Length > 0) models.Add(name);
            }
            _hatModels = models.ToArray();
            _hatPos = ParseVector(hatOffset, _hatPos);
            _hatRot = ParseVector(hatRotation, _hatRot);
            _hatRadius = Math.Max(10f, Math.Min(150f, hatRadius));
            _maxHats = Math.Max(0, Math.Min(60, maxHats));
            _lights = lights;
            _hatFallbackCone = hatFallbackCone;
            _keepWeather = keepWeather;

            try
            {
                // Formato: "activo;gorros;cartel;calles" con 0/1 (ej. "1;1;1;1"). Admite el formato viejo de 3 valores.
                if (File.Exists(_file))
                {
                    string[] p = File.ReadAllText(_file).Trim().Split(';');
                    _enabled = p.Length > 0 && p[0].Trim() == "1";
                    _hats = p.Length <= 1 || p[1].Trim() == "1";
                    _banner = p.Length <= 2 || p[2].Trim() == "1";
                    _street = p.Length <= 3 || p[3].Trim() == "1";
                }
                _log($"Navidad: {(_enabled ? "ENCENDIDO" : "apagado")} (gorros: {(_hats ? "sí" : "no")}, cartel: {(_banner ? "sí" : "no")}, calles: {(_street ? "sí" : "no")}).");
            }
            catch (Exception ex)
            {
                _log($"Navidad: no se pudo leer lo guardado: {ex.Message}");
            }

            if (_enabled)
            {
                _nextWeather = 0; // aplica el clima en el primer frame
            }
        }

        public static void SetEnabled(bool on)
        {
            if (on == _enabled) return;
            _enabled = on;
            Save();
            _log($"Navidad: {(on ? "ENCENDIDO" : "apagado")}");

            if (on)
            {
                _nextWeather = 0;
                _nextVehicles = 0;
                _nextHats = 0;
                GTA.UI.Notification.Show("~r~Modo ~g~Navidad~s~ activado");
            }
            else
            {
                Revert();
                GTA.UI.Notification.Show("Modo Navidad apagado");
            }
        }

        public static void SetHats(bool on)
        {
            _hats = on;
            Save();
            _log($"Navidad: gorros {(on ? "sí" : "no")}");
            if (!on) RemoveHats();
            else _nextHats = 0;
        }

        public static void SetBanner(bool on)
        {
            _banner = on;
            Save();
            _log($"Navidad: cartel {(on ? "sí" : "no")}");
        }

        public static void SetStreet(bool on)
        {
            _street = on;
            Save();
            _log($"Navidad: calles y pistas {(on ? "sí" : "no")}");
            if (!on)
            {
                ChristmasWorld.Clear();
                _signs.Clear();
            }
        }

        private static void Save()
        {
            try
            {
                if (_file != null)
                {
                    File.WriteAllText(_file, (_enabled ? "1" : "0") + ";" + (_hats ? "1" : "0") + ";" + (_banner ? "1" : "0") + ";" + (_street ? "1" : "0"));
                }
            }
            catch (Exception ex)
            {
                _log($"Navidad: no se pudo guardar: {ex.Message}");
            }
        }

        /// <summary>Al recargar el script o cerrar el juego: se quita todo lo puesto (el estado guardado no cambia).</summary>
        public static void Clear()
        {
            foreach (Dress d in _dressed) DeleteDress(d);
            _dressed.Clear();
            if (!_enabled && _lit.Count == 0 && _hatEntries.Count == 0 && _signs.Count == 0) return; // nada puesto: no se toca el clima de otros modos
            try { Revert(); } catch { /* cerrando */ }
        }

        private static void Revert()
        {
            RemoveHats();
            foreach (Vehicle v in _lit.Values)
            {
                try
                {
                    if (v != null && v.Exists())
                    {
                        SetNeon(v, false);
                        Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 20, false);
                    }
                }
                catch { /* el vehículo ya no existe */ }
            }
            _lit.Clear();
            ForceTracks(false);
            ChristmasWorld.Clear();
            _signs.Clear();

            // Que el juego retome su clima normal.
            Function.Call(Hash.CLEAR_WEATHER_TYPE_PERSIST);
        }

        // ================================================================ cada frame

        public static void Update()
        {
            if (!_enabled) return;

            int now = Game.GameTime;
            ForceTracks(true);

            if (now >= _nextWeather)
            {
                // KeepWeather=true: se vuelve a poner cada minuto (si un viewer cambia el clima, la Navidad regresa).
                // false: se pone una sola vez al encender.
                _nextWeather = _keepWeather ? now + WeatherEveryMs : int.MaxValue;
                Function.Call(Hash.SET_WEATHER_TYPE_NOW_PERSIST, "XMAS");
            }

            if (_lights)
            {
                if (now >= _nextVehicles)
                {
                    _nextVehicles = now + VehiclesEveryMs;
                    LightUpVehicles();
                }
                if (now >= _nextBlink)
                {
                    _nextBlink = now + BlinkEveryMs;
                    _phase = !_phase;
                    BlinkLights();
                }
            }

            ChristmasWorld.Update(_street);

            if (_hats && now >= _nextHats)
            {
                _nextHats = now + HatsEveryMs;
                UpdateHats();
            }
        }

        // ================================================================ nieve y huellas

        private static void ForceTracks(bool on)
        {
            FootSteps.Call(on);
            VehTrails.Call(on);
        }

        // ================================================================ vehículos

        /// <summary>
        /// Pinta un vehículo con los colores de Navidad (rojo, verde o blanco, con el detalle en otro de ellos).
        /// Lo usan Spawner (todo lo que genera el mod) y la carrera.
        /// </summary>
        public static void PaintVehicle(Vehicle v)
        {
            if (v == null || !v.Exists()) return;

            Color[] body = { Red, Green, White };
            int i = _rng.Next(body.Length);
            Color primary = body[i];
            Color secondary = i == 2 ? Red : (_rng.Next(2) == 0 ? White : Gold);
            Function.Call(Hash.SET_VEHICLE_CUSTOM_PRIMARY_COLOUR, v.Handle, (int)primary.R, (int)primary.G, (int)primary.B);
            Function.Call(Hash.SET_VEHICLE_CUSTOM_SECONDARY_COLOUR, v.Handle, (int)secondary.R, (int)secondary.G, (int)secondary.B);
        }

        private static void LightUpVehicles()
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;

            // Los que ya no existen se sacan de la lista.
            List<int> gone = null;
            foreach (KeyValuePair<int, Vehicle> kv in _lit)
            {
                if (kv.Value == null || !kv.Value.Exists())
                {
                    (gone ?? (gone = new List<int>())).Add(kv.Key);
                }
            }
            if (gone != null) foreach (int h in gone) _lit.Remove(h);

            if (_lit.Count >= MaxLit) return;

            if (player.IsInVehicle()) Decorate(player.CurrentVehicle);
            foreach (Vehicle v in World.GetNearbyVehicles(player, 70f))
            {
                if (_lit.Count >= MaxLit) break;
                Decorate(v);
            }
        }

        private static void Decorate(Vehicle v)
        {
            if (v == null || !v.Exists() || _lit.ContainsKey(v.Handle)) return;

            _lit[v.Handle] = v;
            SetNeon(v, true);
            SetNeonColors(v, _rng.Next(2) == 0);
            Function.Call(Hash.TOGGLE_VEHICLE_MOD, v.Handle, 20, true); // humo de llantas
            SmokeColor.Call(v.Handle, _rng.Next(2) == 0 ? 215 : 15, _rng.Next(2) == 0 ? 140 : 25, 40);
        }

        private static void BlinkLights()
        {
            foreach (Vehicle v in _lit.Values)
            {
                if (v == null || !v.Exists()) continue;
                // Mitad rojo / mitad verde según el vehículo, y se intercambian en cada parpadeo.
                SetNeonColors(v, ((v.Handle & 1) == 0) == _phase);
            }
        }

        private static void SetNeon(Vehicle v, bool on)
        {
            for (int i = 0; i < 4; i++) NeonOn.Call(v.Handle, i, on);
        }

        private static void SetNeonColors(Vehicle v, bool red)
        {
            Color c = red ? Red : Green;
            NeonColor.Call(v.Handle, (int)c.R, (int)c.G, (int)c.B);
        }

        // ================================================================ gorros

        private sealed class HatEntry
        {
            public Ped Ped;
            public Prop Hat;
            public bool IsPlayer;
        }

        private static bool ResolveHatModel()
        {
            if (_hatModelResolved) return _hatModelOk;
            _hatModelResolved = true;

            var candidates = new List<string>(_hatModels);
            if (_hatFallbackCone) candidates.Add("prop_roadcone02a");

            foreach (string name in candidates)
            {
                try
                {
                    var m = new Model(name);
                    if (m.IsInCdImage && m.IsValid)
                    {
                        _hatModel = m;
                        _hatModelOk = true;
                        _log($"Navidad: gorro = '{name}'.");
                        return true;
                    }
                    _log($"Navidad: el modelo de gorro '{name}' no existe en esta versión del juego.");
                }
                catch (Exception ex)
                {
                    _log($"Navidad: modelo de gorro '{name}' inválido: {ex.Message}");
                }
            }

            _log("Navidad: no se encontró ningún modelo de gorro (revisa [Christmas] HatModels en el .ini); no se ponen gorros.");
            if (!_hatWarned)
            {
                _hatWarned = true;
                GTA.UI.Notification.Show("~y~Navidad~s~: no hay modelo de gorro (mira el log)");
            }
            return false;
        }

        private static void UpdateHats()
        {
            if (_maxHats <= 0 || !ResolveHatModel()) return;

            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;

            _hatModel.Request();
            if (!_hatModel.IsLoaded) return; // se carga en unos frames; se reintenta en el siguiente ciclo

            // Quita los gorros de quien ya no existe, murió lejos o salió del radio.
            List<int> remove = null;
            foreach (KeyValuePair<int, HatEntry> kv in _hatEntries)
            {
                HatEntry e = kv.Value;
                bool lost = e.Ped == null || !e.Ped.Exists() || e.Hat == null || !e.Hat.Exists()
                            || (!e.IsPlayer && e.Ped.Position.DistanceTo(player.Position) > _hatRadius + 40f);
                if (lost)
                {
                    DeleteHat(e);
                    (remove ?? (remove = new List<int>())).Add(kv.Key);
                }
            }
            if (remove != null) foreach (int h in remove) _hatEntries.Remove(h);

            // En primera persona el gorro del jugador taparía la cámara.
            bool firstPerson = (player.IsInVehicle()
                ? Function.Call<int>(Hash.GET_FOLLOW_VEHICLE_CAM_VIEW_MODE)
                : Function.Call<int>(Hash.GET_FOLLOW_PED_CAM_VIEW_MODE)) == 4;
            if (_hatEntries.TryGetValue(player.Handle, out HatEntry mine) && mine.Hat != null && mine.Hat.Exists())
            {
                mine.Hat.IsVisible = !firstPerson;
            }

            // El jugador primero, después los que estén cerca.
            GiveHat(player, true, firstPerson);
            foreach (Ped p in World.GetNearbyPeds(player, _hatRadius))
            {
                if (_hatEntries.Count >= _maxHats) break;
                if (p == null || !p.Exists() || p.IsDead || !p.IsHuman || IsDressed(p)) continue;
                GiveHat(p, false, false);
            }
        }

        private static void GiveHat(Ped ped, bool isPlayer, bool hidden)
        {
            if (_hatEntries.ContainsKey(ped.Handle)) return;
            if (!isPlayer && _hatEntries.Count >= _maxHats) return;

            Prop hat = World.CreateProp(_hatModel, ped.Position + new Vector3(0f, 0f, 1f), Vector3.Zero, false, false);
            if (hat == null) return;

            Function.Call(Hash.SET_ENTITY_COLLISION, hat.Handle, false, false);
            hat.AttachTo(ped.Bones[Bone.SkelHead], _hatPos, _hatRot);
            if (hidden) hat.IsVisible = false;
            _hatEntries[ped.Handle] = new HatEntry { Ped = ped, Hat = hat, IsPlayer = isPlayer };
        }

        private static void DeleteHat(HatEntry e)
        {
            try
            {
                if (e.Hat != null && e.Hat.Exists()) e.Hat.Delete();
            }
            catch { /* ya no existe */ }
        }

        private static void RemoveHats()
        {
            foreach (HatEntry e in _hatEntries.Values) DeleteHat(e);
            _hatEntries.Clear();
            if (_hatModelOk)
            {
                try { _hatModel.MarkAsNoLongerNeeded(); } catch { /* sin modelo */ }
            }
        }

        // ================================================================ cartel

        /// <summary>Llamar cada frame: cartel "¡Feliz Año Nuevo 2027!" con guirnalda de luces arriba de la pantalla.</summary>
        public static void Draw()
        {
            if (!_enabled) return;
            if (_street) DrawSigns();
            if (!_banner) return;

            if (_bannerText == null)
            {
                _bannerText = new GTA.UI.TextElement("", PointF.Empty, 0.95f, Color.White, GTA.UI.Font.ChaletLondon, GTA.UI.Alignment.Center, true, true);
                _bulb = new GTA.UI.ContainerElement(PointF.Empty, new SizeF(6f, 8f), Color.White);
            }

            int t = Game.GameTime;
            float width = GTA.UI.Screen.ScaledWidth;

            // Guirnalda: luces que cambian de color en cadena, colgando en curva.
            const int Bulbs = 40;
            Color[] cycle = { Red, Gold, Green, White };
            for (int i = 0; i < Bulbs; i++)
            {
                float x = (i + 0.5f) * width / Bulbs;
                float sag = (float)Math.Sin((i % 5) / 5.0 * Math.PI) * 5f;
                _bulb.Position = new PointF(x, 2f + sag);
                _bulb.Color = cycle[(i + t / 350) % cycle.Length];
                _bulb.Draw();
            }

            _bannerText.Caption = _text;
            _bannerText.Color = ((t / 700) & 1) == 0 ? Color.FromArgb(255, 235, 50, 60) : Color.FromArgb(255, 90, 235, 120);
            _bannerText.Position = new PointF(width / 2f, 18f);
            _bannerText.Draw();
        }

        // ================================================================ Papá Noel (personajes con la habilidad "santa")

        private const string SackModel = "p_para_bag_xmas_s";
        private static Vector3 _sackPos = new Vector3(0f, -0.18f, 0f);
        private static Vector3 _sackRot = new Vector3(0f, 90f, 0f);

        private sealed class Dress
        {
            public Ped Ped;
            public readonly List<Prop> Props = new List<Prop>();
        }

        private static readonly List<Dress> _dressed = new List<Dress>();

        /// <summary>Posición de la bolsa de regalos en la espalda (del .ini). El gorro usa la misma posición que el resto de gorros.</summary>
        public static void ConfigureSanta(string sackOffset, string sackRotation)
        {
            _sackPos = ParseVector(sackOffset, _sackPos);
            _sackRot = ParseVector(sackRotation, _sackRot);
        }

        /// <summary>
        /// Le pone a un Papá Noel su gorro y su bolsa de regalos a la espalda. Devuelve true cuando terminó
        /// (también si no hay modelo de gorro o de bolsa en esta versión del juego); false = los modelos cargan, reintentar.
        /// Funciona con el Modo Navidad apagado.
        /// </summary>
        public static bool TryDressSanta(Ped ped)
        {
            if (ped == null || !ped.Exists()) return true;

            bool hat = ResolveHatModel();
            var sack = new Model(SackModel);
            bool bag = sack.IsInCdImage && sack.IsValid;

            if (hat) _hatModel.Request();
            if (bag) sack.Request();
            if ((hat && !_hatModel.IsLoaded) || (bag && !sack.IsLoaded)) return false;

            var dress = new Dress { Ped = ped };
            if (hat)
            {
                Prop p = World.CreateProp(_hatModel, ped.Position + new Vector3(0f, 0f, 1f), Vector3.Zero, false, false);
                if (p != null)
                {
                    Function.Call(Hash.SET_ENTITY_COLLISION, p.Handle, false, false);
                    p.AttachTo(ped.Bones[Bone.SkelHead], _hatPos, _hatRot);
                    dress.Props.Add(p);
                }
            }
            if (bag)
            {
                Prop p = World.CreateProp(sack, ped.Position + new Vector3(0f, 0f, 1f), Vector3.Zero, false, false);
                if (p != null)
                {
                    Function.Call(Hash.SET_ENTITY_COLLISION, p.Handle, false, false);
                    p.AttachTo(ped.Bones[Bone.SkelSpine3], _sackPos, _sackRot);
                    dress.Props.Add(p);
                }
            }
            _dressed.Add(dress);
            return true;
        }

        private static bool IsDressed(Ped ped)
        {
            foreach (Dress d in _dressed)
            {
                if (d.Ped == ped) return true;
            }
            return false;
        }

        /// <summary>Llamar cada frame: quita el gorro y la bolsa de los Papá Noel que ya no existen.</summary>
        public static void UpdateSantas()
        {
            for (int i = _dressed.Count - 1; i >= 0; i--)
            {
                Dress d = _dressed[i];
                if (d.Ped != null && d.Ped.Exists() && !d.Ped.IsDead) continue;
                DeleteDress(d);
                _dressed.RemoveAt(i);
            }
        }

        private static void DeleteDress(Dress d)
        {
            foreach (Prop p in d.Props)
            {
                try { if (p != null && p.Exists()) p.Delete(); } catch { /* ya no existe */ }
            }
        }

        // ================================================================ letreros flotantes en el mundo

        private sealed class Sign
        {
            public object Owner;
            public Vector3 Pos;
        }

        private static readonly List<Sign> _signs = new List<Sign>();
        private static GTA.UI.TextElement _signText;

        /// <summary>Un letrero "¡Feliz Navidad!" flotando en el mundo. <paramref name="owner"/> lo identifica para quitarlo después.</summary>
        public static void AddSign(object owner, Vector3 pos)
        {
            _signs.Add(new Sign { Owner = owner, Pos = pos });
        }

        public static void RemoveSigns(object owner)
        {
            _signs.RemoveAll(x => ReferenceEquals(x.Owner, owner));
        }

        private static void DrawSigns()
        {
            if (_signs.Count == 0) return;

            if (_signText == null)
            {
                _signText = new GTA.UI.TextElement("", PointF.Empty, 0.6f, Color.White, GTA.UI.Font.ChaletLondon, GTA.UI.Alignment.Center, true, true);
            }

            Vector3 cam = GameplayCamera.Position;
            int t = Game.GameTime;
            for (int i = 0; i < _signs.Count; i++)
            {
                Sign s = _signs[i];
                float dist = s.Pos.DistanceTo(cam);
                if (dist > 75f) continue;

                PointF screen = GTA.UI.Screen.WorldToScreen(s.Pos);
                if (screen.IsEmpty) continue;

                // Si hay un edificio o el terreno de por medio, no se dibuja.
                if (World.Raycast(cam, s.Pos, IntersectFlags.Map).DidHit) continue;

                // Más lejos, más chico; a más de ~60 m se desvanece.
                float scale = Math.Max(0.3f, Math.Min(0.95f, 24f / Math.Max(1f, dist)));
                int alpha = dist < 55f ? 255 : (int)(255f * (75f - dist) / 20f);
                bool red = (((t / 700) + i) & 1) == 0;
                _signText.Scale = scale;
                _signText.Caption = _text;
                _signText.Color = red ? Color.FromArgb(alpha, 235, 50, 60) : Color.FromArgb(alpha, 90, 235, 120);
                _signText.Position = screen;
                _signText.Draw();
            }
        }

        // ================================================================ utilidades

        private static Vector3 ParseVector(string s, Vector3 fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            string[] p = s.Split(',');
            if (p.Length != 3) return fallback;
            if (float.TryParse(p[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                && float.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                && float.TryParse(p[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            {
                return new Vector3(x, y, z);
            }
            return fallback;
        }

        /// <summary>Un native que puede llamarse distinto según la versión de SHVDN: se busca por nombre una sola vez.</summary>
        private sealed class Opt
        {
            private readonly string[] _names;
            private Hash _hash;
            private bool _found, _tried;

            public Opt(params string[] names) { _names = names; }

            public void Call(params InputArgument[] args)
            {
                if (!_tried)
                {
                    _tried = true;
                    foreach (string n in _names)
                    {
                        if (Enum.TryParse(n, out Hash h) && Enum.IsDefined(typeof(Hash), h))
                        {
                            _hash = h;
                            _found = true;
                            break;
                        }
                    }
                    if (!_found) _log($"Navidad: este native no existe en tu SHVDN ({_names[0]}); se omite.");
                }
                if (_found) Function.Call(_hash, args);
            }
        }
    }
}
