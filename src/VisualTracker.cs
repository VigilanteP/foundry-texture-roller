using System.Collections.Generic;
using UnityEngine;

namespace TextureRoller
{
    // World-scoped tracking state: what entity lives at which visual key,
    // what template it is, and what color it currently wears. Owned by
    // Mod; Reset() runs on world unload so no entry outlives its world.
    public class VisualTracker
    {
        readonly Dictionary<ulong, Vector3Int> keyByEntity = new Dictionary<ulong, Vector3Int>();
        // key -> BOT identifier: setColor's only handle on WHAT it is
        // painting (the proxy template has no identifier field)
        readonly Dictionary<Vector3Int, string> identByKey = new Dictionary<Vector3Int, string>();
        // every color that flows through setColor, by position: the client
        // has no entity-color getter, and the setColor tap sees every
        // streamed building — the material picker's data source
        readonly Dictionary<Vector3Int, Color32> colorByKey = new Dictionary<Vector3Int, Color32>();

        // Key = position quantized to the half-meter lattice — the JOIN between
        // setColor's matrix and StreamIn's event; float slop meets at equal keys.
        public static Vector3Int KeyFor(Vector3 pos) => new Vector3Int(
            Mathf.RoundToInt(pos.x * 2f), Mathf.RoundToInt(pos.y * 2f), Mathf.RoundToInt(pos.z * 2f));

        public void RecordColor(Vector3Int key, Color32 color) => colorByKey[key] = color;

        public bool TryGetIdent(Vector3Int key, out string ident) => identByKey.TryGetValue(key, out ident);

        public bool TryGetColorForEntity(ulong entityId, out Color32 color)
        {
            color = default;
            Vector3Int key;
            return keyByEntity.TryGetValue(entityId, out key) && colorByKey.TryGetValue(key, out color);
        }

        // Stream-in: record entityId -> key and key -> identifier. The
        // off-event carries no position and getProxy has a ByRef return
        // (uninvokable via reflection), so the in-event records what the
        // out-event will need.
        public void OnStreamIn(ref PollEventData_MachineVisibilityOn evt)
        {
            BuildableObjectTemplate bot = ItemTemplateManager.getBuildableObjectTemplate(evt.buildableObjectTemplateId);
            if (bot == null) return;
            Vector3 pos;
            Quaternion rot;
            Vector3Int size;
            evt.getWorldPosRot(bot.canBeRotatedAroundXAxis, bot.size, out pos, out rot, out size);
            Vector3Int key = KeyFor(pos);
            keyByEntity[evt.entityId] = key;
            if (bot.identifier != null) identByKey[key] = bot.identifier;
        }

        // Stream-out: drop everything recorded for the entity. Returns the
        // key so the caller can destroy the stand-in visual living there.
        public bool TryForget(ulong entityId, out Vector3Int key)
        {
            if (!keyByEntity.TryGetValue(entityId, out key)) return false;
            keyByEntity.Remove(entityId);
            identByKey.Remove(key);
            colorByKey.Remove(key);
            return true;
        }

        public void Reset()
        {
            keyByEntity.Clear();
            identByKey.Clear();
            colorByKey.Clear();
        }
    }
}
