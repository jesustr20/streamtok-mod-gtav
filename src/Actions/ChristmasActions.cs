using System.Collections.Generic;
using StreamTok.GtaV.Effects;

namespace StreamTok.GtaV.Actions
{
    /// <summary>Modo Navidad (ver Effects/Christmas.cs). Vale con cualquier otro modo encendido o apagado.</summary>
    internal static class ChristmasActions
    {
        public static IEnumerable<ActionDef> All()
        {
            yield return new ActionDef("christmas_mode", "Modo Navidad", false,
                new[] { ParamDef.Bool("enabled", true) },
                ctx => Christmas.SetEnabled(ctx.Bool("enabled")));

            yield return new ActionDef("christmas_hats", "Navidad: gorros", false,
                new[] { ParamDef.Bool("enabled", true) },
                ctx => Christmas.SetHats(ctx.Bool("enabled")));

            yield return new ActionDef("christmas_street", "Navidad: calles y pistas", false,
                new[] { ParamDef.Bool("enabled", true) },
                ctx => Christmas.SetStreet(ctx.Bool("enabled")));

            yield return new ActionDef("christmas_banner", "Navidad: cartel", false,
                new[] { ParamDef.Bool("enabled", true) },
                ctx => Christmas.SetBanner(ctx.Bool("enabled")));
        }
    }
}
