// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 2.6.0: the temperature tooltip names what can even out day and night, between the water part and the "People" note.
// * Only where the difference between day and night itself costs habitability: the same air at its average temperature all day would
//   need lighter gear.
// * Nitrogen or helium: only while there is little enough of it that some more (0.1 atm) still makes the swing at least 5% smaller, and
//   the air stays below the pressure where it is too dense. Realistic Climate works that out from the world's own size, day and air.
// * Shades plus mirrors: Realistic Mirrors and Shades says whether they can and whether both are in use already.
// Without those mods the lines that depend on them stay away.
using System;
using System.Text;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;
using HarmonyLib;

namespace HabitabilityRework
{
    static partial class Hab
    {
        const string EvenMark = "<link=\"hreven\"></link>";
        const double EvenStepAtm = 0.1, EvenWorth = 0.95;
        static Func<ObjectInfo, string, double, double> rcSwingWithGas;
        static Func<ObjectInfo, bool> rmsCouldEvenOut;
        static bool evenLooked;

        static void FindEvenOut()
        {
            if (evenLooked) return;
            evenLooked = true;
            var t = AccessTools.TypeByName("RealisticClimate.Climate");
            var m = t != null ? AccessTools.Method(t, "SwingWithGas") : null;
            if (m != null) rcSwingWithGas = AccessTools.MethodDelegate<Func<ObjectInfo, string, double, double>>(m);
            t = AccessTools.TypeByName("MirrorReadout.AutoShade");
            m = t != null ? AccessTools.Method(t, "CouldEvenOut") : null;
            if (m != null) rmsCouldEvenOut = AccessTools.MethodDelegate<Func<ObjectInfo, bool>>(m);
        }

        // Does the day/night difference cost habitability here?
        static bool SwingHurts(Env e)
        {
            var flat = e;
            flat.Tmin = flat.Tmax = e.Tmean;
            string w;
            return !e.station && Gear(e, out w) > Gear(flat, out w);
        }

        internal static string EvenHints(ObjectInfo o, Env e)
        {
            if (!SwingHurts(e)) return "";
            FindEvenOut();
            var sb = new StringBuilder();
            Func<string, bool> gas = id => rcSwingWithGas != null && e.P + EvenStepAtm <= NarcosisAtm && rcSwingWithGas(o, id, EvenStepAtm) <= EvenWorth;
            if (gas("nitrogen")) sb.Append("\nNitrogen can be used to even out temperature.");
            if (gas("hel3")) sb.Append("\nHelium can be used to even out temperature.");
            if (rmsCouldEvenOut != null && rmsCouldEvenOut(o)) sb.Append("\nShades plus mirrors can be used to even out the temperature.");
            return sb.ToString();
        }

        static void AddEvenHints(UIBasicInfoHabitabilityParameters ui, ObjectInfo o, Env e)
        {
            ShowToolTip tip;
            if (Elem(ui, "temperature", out tip) == null || tip == null) return;
            string cur = tip.CustomTextFromCode ?? "";
            if (cur.Contains(EvenMark) || cur.Contains(NoteMark)) return;
            string hints = EvenHints(o, e);
            if (hints != "") tip.CustomTextFromCode = cur.TrimEnd('\n') + "\n" + EvenMark + hints;
        }
    }
}
