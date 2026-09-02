using System;
using System.Collections.Generic;
using UnityEngine;

namespace TextureRoller
{
    // Per-site suppression for hot-path patch failures (setColor fires per
    // streamed building): first occurrence logs in full, repeats suppressed.
    public static class LogOnce
    {
        static readonly HashSet<string> seen = new HashSet<string>();

        public static void Error(string context, Exception ex)
        {
            string key = context + "|" + ex.GetType().Name + "|" + ex.Message;
            if (seen.Add(key))
                Debug.LogError("[TextureRoller] " + context + ": " + ex + "\n(identical further errors suppressed)");
        }
    }
}
