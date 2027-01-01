// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The game saves a notice by its type only. One of ours, made from a copy of the game's, would come back after a load with the
// original's words ("Cyclical Mission cannot be created"), so it is kept out of the save.
using System;
using System.Collections;
using HarmonyLib;
using Game;
using Game.Info;
using Manager;
using ScriptableObjectScripts;

namespace CyclicFastestFix
{
    static class UnsavedNotice
    {
        static readonly System.Reflection.FieldInfo saved = AccessTools.Field(typeof(NotificationManager), "notificationsDataSave");

        static IList List(NotificationManager nm)
        {
            try { var s = saved == null ? null : saved.GetValue(nm); return s == null ? null : AccessTools.Field(s.GetType(), "listNotification").GetValue(s) as IList; }
            catch { return null; }
        }

        internal static void Show(NotificationManager nm, NotificationData note, Company company, ObjectInfo at, params object[] words)
        {
            var list = List(nm);
            int before = list == null ? 0 : list.Count;
            nm.ShowNotification(note, company, at, null, words);
            if (list != null && list.Count == before + 1) list.RemoveAt(before);
        }
    }
}
