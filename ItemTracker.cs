using System;
using System.Collections.Generic;
using HarmonyLib;

namespace AIBridge
{
    /// <summary>
    /// Tracks every GameItem created during the run via a Harmony postfix on
    /// GameItem.Create (the game's only item factory). Item inventories are
    /// plain C# objects with no scene presence, so this registry is the only
    /// reliable way to enumerate "all items" from outside.
    /// </summary>
    public static class ItemTracker
    {
        private static readonly List<GameItem> items = new List<GameItem>();
        private const int MAX_ENTRIES = 20000;

        public static void Register(GameItem item)
        {
            if (item == null) return;
            lock (items)
            {
                if (items.Count >= MAX_ENTRIES) return;
                if (!items.Contains(item)) items.Add(item);
            }
        }

        public static IEnumerable<GameItem> All()
        {
            lock (items)
                return new List<GameItem>(items);
        }

        public static int Count
        {
            get { lock (items) return items.Count; }
        }

        public static void Clear()
        {
            lock (items) items.Clear();
        }
    }

    [HarmonyPatch(typeof(GameItem), "Create",
        new Type[] { typeof(string), typeof(string), typeof(PixelWindow) })]
    public static class GameItemCreatePatch
    {
        public static void Postfix(GameItem __result)
        {
            try { ItemTracker.Register(__result); } catch { }
        }
    }

    [HarmonyPatch(typeof(GameItem), MethodType.Constructor,
        new Type[] { typeof(string), typeof(PixelWindow) })]
    public static class GameItemCtorPatch
    {
        public static void Postfix(GameItem __instance)
        {
            try { ItemTracker.Register(__instance); } catch { }
        }
    }
}
