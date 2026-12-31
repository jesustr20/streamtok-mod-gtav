using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using GTA;

namespace StreamTok.GtaV.Characters
{
    /// <summary>Un personaje custom: modelo (cómo se ve) + habilidades (cómo pelea).</summary>
    internal sealed class CharacterDef
    {
        public string Id;
        public string Name;
        public string Model;
        public int Health;
        public string Weapon;
        public HashSet<string> Abilities = new HashSet<string>();
        public Color AuraColor = Color.Gold;

        /// <summary>Color del ki / Kamehameha. Si no se indica, usa el del aura.</summary>
        public Color? EnergyColor;

        public Color Energy => EnergyColor ?? AuraColor;

        /// <summary>Imagen para el panel de StreamTok (ruta o URL). Opcional.</summary>
        public string Image;

        /// <summary>Potencia de los poderes (explosiones de ki, empujones). 1 = normal.</summary>
        public float PowerScale = 1f;

        public bool Has(string ability) => Abilities.Contains(ability);
    }

    /// <summary>
    /// Lee los personajes de scripts\StreamTok.Characters.json. Si el archivo no existe, lo crea
    /// con ejemplos (modelos normales de GTA) para que el streamer tenga un punto de partida.
    /// Cada personaje se valida: si su modelo no está instalado, no aparece y queda en el log.
    /// </summary>
    internal static class CharacterCatalog
    {
        public const string FileName = "StreamTok.Characters.json";

        /// <summary>Habilidades disponibles en esta versión.</summary>
        public static readonly string[] Supported =
        {
            "super_strength", "tank", "gunslinger", "aura",   // v0.7
            "energy_blast", "flight", "dodge", "speed",        // v0.8
            "gift_bombs", "santa",                             // Navidad: lanza regalos que explotan; gorro y bolsa de Papá Noel
        };

        /// <summary>
        /// Modelos de Papá Noel (add-on peds que instaló el streamer), del ini [Christmas] SantaModels. Se prueba el primero que exista;
        /// si ninguno está instalado, se usa un señor gordo del juego base con su gorro y su bolsa.
        /// </summary>
        public static string[] SantaModels = new string[0];

        /// <summary>Habilidades planeadas: se aceptan en el JSON pero aún no hacen nada.</summary>
        public static readonly string[] Planned = { };

        private static readonly Dictionary<string, Color> AuraColors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["gold"] = Color.FromArgb(255, 255, 200, 40),
            ["blue"] = Color.FromArgb(255, 60, 140, 255),
            ["red"] = Color.FromArgb(255, 255, 40, 40),
            ["green"] = Color.FromArgb(255, 60, 255, 90),
            ["purple"] = Color.FromArgb(255, 170, 60, 255),
            ["white"] = Color.FromArgb(255, 240, 240, 255),
        };

        private const string DefaultJson = @"{
  ""_ayuda"": ""Personajes custom de StreamTok. model = nombre interno del modelo (de GTA o de un add-on ped instalado). abilities: super_strength, tank, gunslinger, aura, energy_blast (ki y Kamehameha), flight (volar), dodge (esquivar), speed (súper velocidad). auraColor / energyColor: gold, blue, red, green, purple, white o #RRGGBB. image: foto para el panel de StreamTok (ruta o URL, opcional). weapon: none, pistol, smg, rifle, mg, rpg, bat, knife. Tras editar, pulsa Insert en el juego."",
  ""characters"": [
    { ""id"": ""bruto"",    ""name"": ""Bruto"",          ""model"": ""u_m_y_babyd"",         ""health"": 2500, ""weapon"": ""none"",   ""abilities"": [""super_strength""] },
    { ""id"": ""jefe"",     ""name"": ""Jefe blindado"",  ""model"": ""u_m_y_juggernaut_01"", ""health"": 5000, ""weapon"": ""mg"",     ""abilities"": [""tank""] },
    { ""id"": ""sicario"",  ""name"": ""El Sicario"",     ""model"": ""s_m_m_highsec_01"",    ""health"": 800,  ""weapon"": ""pistol"", ""abilities"": [""gunslinger""] },
    { ""id"": ""guerrero"", ""name"": ""Guerrero de aura"", ""model"": ""u_m_y_imporage"",     ""health"": 3000, ""weapon"": ""none"",   ""abilities"": [""super_strength"", ""aura""], ""auraColor"": ""gold"" }
  ]
}";

        /// <summary>
        /// validateModels=false se usa SOLO desde el exportador de catálogo (tools/catalog-export),
        /// que corre sin GTA V abierto: ahí no se puede llamar a model.IsInCdImage (es un native).
        /// El mod real siempre llama con el valor por defecto (true).
        /// </summary>
        public static List<CharacterDef> Load(string directory, Action<string> log, bool validateModels = true)
        {
            string path = Path.Combine(directory, FileName);
            string json;

            try
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, DefaultJson, new UTF8Encoding(false));
                    log($"Personajes: no existía {FileName}; se creó con ejemplos.");
                }
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                log($"Personajes: no se pudo leer/crear {FileName} ({ex.Message}); se usan los ejemplos.");
                json = DefaultJson;
            }

            List<CharacterDef> parsed;
            try
            {
                parsed = Parse(json, log);
            }
            catch (Exception ex)
            {
                log($"Personajes: {FileName} tiene un error de formato ({ex.Message}); se usan los ejemplos.");
                parsed = Parse(DefaultJson, log);
            }

            AddSantas(parsed, validateModels, log);

            var valid = new List<CharacterDef>();
            foreach (CharacterDef c in parsed)
            {
                if (validateModels)
                {
                    var model = new Model(c.Model);
                    if (!model.IsInCdImage || !model.IsPed)
                    {
                        log($"Personajes: '{c.Id}' omitido: el modelo '{c.Model}' no está instalado o no es un personaje.");
                        continue;
                    }
                }
                if (valid.Any(v => v.Id == c.Id))
                {
                    log($"Personajes: '{c.Id}' omitido: id repetido.");
                    continue;
                }
                valid.Add(c);
            }

            log($"Personajes: {valid.Count} disponibles ({string.Join(", ", valid.Select(v => v.Id))}).");
            return valid;
        }

        /// <summary>
        /// Los Papá Noel armados vienen incluidos (no hace falta el JSON): si el JSON ya define un personaje con el mismo id,
        /// ese manda y se puede cambiar a gusto.
        /// </summary>
        private static void AddSantas(List<CharacterDef> parsed, bool validate, Action<string> log)
        {
            string model = null;
            var candidates = new List<string>(SantaModels);
            candidates.Add("a_m_m_genfat_01");
            candidates.Add("a_m_m_genfat_02");
            foreach (string name in candidates)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!validate)
                {
                    model = name.Trim();
                    break;
                }
                var m = new Model(name.Trim());
                if (m.IsInCdImage && m.IsPed)
                {
                    model = name.Trim();
                    break;
                }
            }
            if (model == null) return;
            log($"Personajes: los Papa Noel usan el modelo '{model}'.");

            var santas = new[]
            {
                new CharacterDef
                {
                    Id = "papa_noel", Name = "Papá Noel armado", Model = model, Health = 1500, Weapon = "firework",
                    Abilities = new HashSet<string> { "santa", "gunslinger", "aura" }, AuraColor = Color.FromArgb(255, 230, 40, 40),
                },
                new CharacterDef
                {
                    Id = "papa_noel_misiles", Name = "Papá Noel regalo-misil", Model = model, Health = 3000, Weapon = "homing",
                    Abilities = new HashSet<string> { "santa", "tank", "gift_bombs", "aura" }, AuraColor = Color.FromArgb(255, 40, 200, 80),
                },
                new CharacterDef
                {
                    Id = "papa_noel_dulce", Name = "Papá Noel bastón de caramelo", Model = model, Health = 2500, Weapon = "candy_cane",
                    Abilities = new HashSet<string> { "santa", "super_strength", "aura" }, AuraColor = Color.Gold,
                },
            };
            foreach (CharacterDef s in santas)
            {
                if (!parsed.Any(p => string.Equals(p.Id, s.Id, StringComparison.OrdinalIgnoreCase))) parsed.Add(s);
            }
        }

        private static List<CharacterDef> Parse(string json, Action<string> log)
        {
            var root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var result = new List<CharacterDef>();

            if (!root.TryGetValue("characters", out object list) || !(list is IEnumerable items))
            {
                throw new FormatException("falta la lista \"characters\"");
            }

            foreach (object item in items)
            {
                if (!(item is Dictionary<string, object> d))
                {
                    continue;
                }

                string id = Str(d, "id");
                string model = Str(d, "model");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(model))
                {
                    log("Personajes: se omitió uno sin 'id' o sin 'model'.");
                    continue;
                }

                var c = new CharacterDef
                {
                    Id = id.Trim(),
                    Name = Str(d, "name") ?? id,
                    Model = model.Trim(),
                    Health = Math.Max(100, Math.Min(Int(d, "health", 1000), 100000)),
                    Weapon = (Str(d, "weapon") ?? "none").ToLowerInvariant(),
                };

                if (d.TryGetValue("abilities", out object abilities) && abilities is IEnumerable list2)
                {
                    foreach (object a in list2)
                    {
                        string ability = a?.ToString().Trim().ToLowerInvariant();
                        if (Supported.Contains(ability))
                        {
                            c.Abilities.Add(ability);
                        }
                        else if (Planned.Contains(ability))
                        {
                            log($"Personajes: '{c.Id}' usa '{ability}', que todavía no está disponible; se ignora.");
                        }
                        else
                        {
                            log($"Personajes: '{c.Id}' tiene una habilidad desconocida '{ability}'; se ignora.");
                        }
                    }
                }

                c.Image = Str(d, "image");
                c.AuraColor = ParseColor(Str(d, "auraColor"), c.AuraColor);
                string energy = Str(d, "energyColor");
                if (!string.IsNullOrWhiteSpace(energy))
                {
                    c.EnergyColor = ParseColor(energy, c.AuraColor);
                }
                result.Add(c);
            }

            return result;
        }

        private static Color ParseColor(string value, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }
            if (AuraColors.TryGetValue(value.Trim(), out Color named))
            {
                return named;
            }
            string hex = value.Trim().TrimStart('#');
            if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            {
                return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            }
            return fallback;
        }

        private static string Str(Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out object v) ? v?.ToString() : null;

        private static int Int(Dictionary<string, object> d, string key, int fallback)
        {
            if (!d.TryGetValue(key, out object v) || v == null)
            {
                return fallback;
            }
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }
    }
}
