using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using C3;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TextureRoller
{
    // In-frame texture palette: replaces the vanilla "Preset Colors" header
    // row with tabs (vanilla / Favorites / categories) inside the vanilla
    // frame. All layout numbers live in palette-ui.ini (mtime-reloaded).
    // Behavior and orientation features: docs/dives/17 (UI layer).
    public class PaletteUI
    {
        public static string INI => Paths.PaletteIni;

        readonly RollCodes codes;
        readonly Favorites favorites;
        readonly Func<Color32?> currentTint;

        public PaletteUI(RollCodes codes, Favorites favorites, Func<Color32?> currentTint)
        {
            this.codes = codes;
            this.favorites = favorites;
            this.currentTint = currentTint;
        }

        GameObject tabBar, gridScroll;
        GameObject presetHeaderRow, presetRow, customHeaderRow, customScrollRow;
        ScrollRect vanillaScroll;          // vanilla custom-colors list
        float vanillaScrollMemory;         // its remembered scroll offset
        RectTransform gridContent;
        readonly List<GameObject> cells = new List<GameObject>();
        readonly List<Image> tabBgs = new List<Image>();
        readonly List<string> catNames = new List<string>();
        readonly Dictionary<int, Sprite> thumbs = new Dictionary<int, Sprite>();
        int curTab;
        // position memory (in-memory, process lifetime): last grid scroll
        // offset per tab; lastSeenSel detects out-of-band selection changes
        // (material picker) that should override the remembered position
        readonly Dictionary<int, float> scrollMemory = new Dictionary<int, float>();
        int lastSeenSel = -1;
        UIText labelTemplate;
        bool addedCustomLayout;
        float origCustomPref = -1f;
        float origCustomFlex = -1f;
        Vector2 vanillaCell = new Vector2(86f, 86f);
        float selSpacing;
        LayoutElement gridLe;
        Transform presetContainer;
        GridLayoutGroup gridGgl;
        // fixed-window takeover: disabled fitters + original size, restored on teardown
        readonly List<ContentSizeFitter> killedFitters = new List<ContentSizeFitter>();
        RectTransform frameRt; Vector2 origFrameSize; bool resized;
        DateTime iniTime;
        Dictionary<string, string> ini;

        // key = default; missing keys are appended to the user's file on
        // load so new tunables surface without clobbering edits
        // 0 / -1 = auto: derived from the vanilla frame at build time
        // (bar width from the section rect, cell size from the vanilla
        // preset grid, grid height from the Paint tab's total height)
        static readonly string[,] DEFAULTS =
        {
            { "tab_h", "30" }, { "tab_pad", "12" }, { "tab_spacing", "3" },
            { "tab_font", "16" }, { "tab_bar_width", "0" },
            { "tab_active", "#D98019" }, { "tab_idle", "#26262E" },
            // 0 = vanilla auto-fit (default). Set both > 0 to pin the
            // window to a fixed size instead (fitters disabled while open)
            { "window_w", "0" }, { "window_h", "0" },
            { "grid_height", "0" }, { "grid_height_extra", "50" },
            { "cell_w", "0" }, { "cell_h", "0" }, { "cell_spacing", "-1" },
            { "label_h", "24" }, { "cell_font", "11" },
            { "custom_height", "264" },
            { "scroll_speed", "45" }, { "vanilla_scroll_speed", "45" },
        };

        // ini accessors: key = palette-ui.ini entry; def = value when the
        // key is missing or unparsable (never written back)
        float F(string key, float def)
        {
            string v; float f;
            return ini != null && ini.TryGetValue(key, out v) &&
                float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : def;
        }

        Color C(string key, Color def)
        {
            string v;
            if (ini == null || !ini.TryGetValue(key, out v)) return def;
            v = v.TrimStart('#');
            if (v.Length != 6) return def;
            try
            {
                return new Color(
                    Convert.ToInt32(v.Substring(0, 2), 16) / 255f,
                    Convert.ToInt32(v.Substring(2, 2), 16) / 255f,
                    Convert.ToInt32(v.Substring(4, 2), 16) / 255f);
            }
            catch { return def; }
        }

        bool LoadIni()
        {
            try
            {
                if (!File.Exists(INI))
                    WriteGuard.WriteAllText(INI,
                        "# Texture Roller palette layout — edit freely, then close/reopen the\n" +
                        "# color UI (RMB with the paint roller) to apply. No relaunch needed.\n");
                DateTime stamp = File.GetLastWriteTimeUtc(INI);
                if (ini != null && stamp == iniTime) return false;
                // sectionless key=value file: Library.ParseIni's "" section
                // (one parser for every ini in the mod)
                ini = Library.ParseIni(INI)[""];
                var missing = new StringBuilder();
                for (int i = 0; i < DEFAULTS.GetLength(0); i++)
                    if (!ini.ContainsKey(DEFAULTS[i, 0]))
                    {
                        missing.Append(DEFAULTS[i, 0]).Append(" = ").Append(DEFAULTS[i, 1]).Append("\n");
                        ini[DEFAULTS[i, 0]] = DEFAULTS[i, 1];
                    }
                if (missing.Length > 0) WriteGuard.AppendAllText(INI, missing.ToString());
                iniTime = File.GetLastWriteTimeUtc(INI);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[TextureRoller] palette ini: " + e);
                return false;
            }
        }

        public void OnShowFrame()
        {
            try
            {
                ColorToolFrame frame = AccessTools.StaticFieldRefAccess<ColorToolFrame>(typeof(ColorToolFrame), "singleton");
                if (frame == null || codes.Count == 0) return;
                // streaming-squeeze telltale, logged at a moment the user is
                // actively judging textures: desired > target means the mip
                // streamer is degrading SOMETHING below full quality right
                // now (only vanilla can be squeezed — runtime textures
                // don't stream). The audit trail for blur reports.
                Debug.Log("[TextureRoller] tex-mem MB: desired " + (Texture.desiredTextureMemory / 1048576) +
                          " target " + (Texture.targetTextureMemory / 1048576) +
                          " total " + (Texture.totalTextureMemory / 1048576) +
                          " nonStreaming " + (Texture.nonStreamingTextureMemory / 1048576) +
                          " budget " + QualitySettings.streamingMipmapsMemoryBudget);
                LogStreamingMipLevels();
                bool changed = LoadIni();
                if (tabBar == null || changed) { Teardown(); Build(frame); }
                // remembered position by default; a selection that changed
                // since the last open (material picker, first open) wins —
                // jump to its category tab and scroll it into view
                int showTab = Mathf.Clamp(curTab, 0, catNames.Count + 1);
                int scrollToCode = -1;
                RollCodes.Entry selEntry;
                int selCode = SelectedCode(out selEntry);
                if (selCode >= 0 && selCode != lastSeenSel)
                {
                    // the selection changed since the last open (material
                    // picker, or a swatch click last session): scroll it
                    // into view — on the remembered tab when it lives
                    // there, else on its home category tab. The remembered
                    // offset only wins when the selection didn't change.
                    if (EntriesForTab(showTab).Exists(kv => kv.Key == selCode))
                        scrollToCode = selCode;
                    else
                    {
                        int homeTab = catNames.IndexOf(selEntry.category ?? "Textures") + 2;
                        if (homeTab >= 2) { showTab = homeTab; scrollToCode = selCode; }
                    }
                }
                lastSeenSel = selCode;
                ShowTab(showTab, scrollToCode);
            }
            catch (Exception e) { Debug.LogError("[TextureRoller] palette: " + e); }
        }

        public void Teardown()
        {
            if (presetHeaderRow != null) presetHeaderRow.SetActive(true);
            if (presetRow != null) presetRow.SetActive(true);
            if (customHeaderRow != null) customHeaderRow.SetActive(true);
            if (customScrollRow != null) customScrollRow.SetActive(true);
            foreach (ContentSizeFitter f in killedFitters) if (f != null) f.enabled = true;
            killedFitters.Clear();
            if (resized && frameRt != null) { frameRt.sizeDelta = origFrameSize; resized = false; }
            if (customScrollRow != null)
            {
                LayoutElement le = customScrollRow.GetComponent<LayoutElement>();
                if (le != null)
                {
                    if (addedCustomLayout) UnityEngine.Object.Destroy(le);
                    else { le.preferredHeight = origCustomPref; le.flexibleHeight = origCustomFlex; }
                }
                addedCustomLayout = false;
            }
            if (tabBar != null) UnityEngine.Object.Destroy(tabBar);
            if (gridScroll != null) UnityEngine.Object.Destroy(gridScroll);
            tabBar = null; gridScroll = null; gridContent = null;
            cells.Clear(); tabBgs.Clear();
        }

        // walk up from a field-referenced inner container to its row (the
        // section container's DIRECT child) — no name guessing
        static GameObject RowOf(Transform inner, Transform section)
        {
            Transform t = inner;
            while (t.parent != null && t.parent != section) t = t.parent;
            return t.gameObject;
        }

        void Build(ColorToolFrame frame)
        {
            catNames.Clear();
            foreach (KeyValuePair<int, RollCodes.Entry> kv in Sorted())
                if (!catNames.Contains(kv.Value.category ?? "Textures"))
                    catNames.Add(kv.Value.category ?? "Textures");

            Transform sel = frame.container_preset.transform.parent;   // Container_ColorSelection
            presetRow = RowOf(frame.container_preset.transform, sel);
            customScrollRow = RowOf(frame.container_custom.transform, sel);
            presetHeaderRow = null; customHeaderRow = null;
            foreach (Transform child in sel)
                if (child.name.StartsWith("Header_"))
                {
                    if (presetHeaderRow == null) presetHeaderRow = child.gameObject;
                    else if (customHeaderRow == null) customHeaderRow = child.gameObject;
                }

            // the vanilla custom-colors list scrolls very slowly — courtesy bump
            vanillaScroll = customScrollRow.GetComponent<ScrollRect>()
                   ?? customScrollRow.GetComponentInChildren<ScrollRect>(true);
            if (vanillaScroll != null)
            {
                vanillaScroll.scrollSensitivity = F("vanilla_scroll_speed", 45f);
                // position memory, same courtesy the texture tabs get
                if (vanillaScroll.content != null && vanillaScrollMemory > 0f)
                    vanillaScroll.content.anchoredPosition = new Vector2(
                        vanillaScroll.content.anchoredPosition.x, vanillaScrollMemory);
            }

            // label template: the real header text object — correct font
            // asset and style for free (size is forced uniform below).
            // Field, not local: cell star buttons clone it too (ShowTab)
            labelTemplate = presetHeaderRow != null
                ? presetHeaderRow.GetComponentInChildren<UIText>(true) : null;

            // tab bar replaces the Preset Colors header row. Flow layout:
            // each tab is sized to its measured label width and tabs run
            // left-to-right, wrapping when the row is full — no grid cells,
            // so no per-tab autosize shrink to keep font sizes uniform
            float tabH = F("tab_h", 30f), tabSp = F("tab_spacing", 3f);
            float tabPad = F("tab_pad", 12f), tabFont = F("tab_font", 16f);
            float barW = F("tab_bar_width", 0f);
            if (barW <= 0f) barW = ((RectTransform)sel).rect.width - 8f;
            if (barW <= 0f) barW = 690f;   // frame not laid out yet: last resort
            tabBar = new GameObject("troller_tabs",
                typeof(RectTransform), typeof(LayoutElement));
            tabBar.transform.SetParent(sel, false);
            if (presetHeaderRow != null)
            {
                tabBar.transform.SetSiblingIndex(presetHeaderRow.transform.GetSiblingIndex());
                presetHeaderRow.SetActive(false);
            }
            // tab order: vanilla presets, then the Favorites meta-category
            // (the curation shortlist gets the front seat), then Library~
            // categories — ShowTab's index mapping mirrors this
            int nTabs = catNames.Count + 2;
            float x = 0f, rowY = 0f;
            for (int i = 0; i < nTabs; i++)
            {
                int idx = i;
                string label = i == 0 ? "Preset Colors" : i == 1 ? "* Favorites" : catNames[i - 2];
                var tGo = new GameObject("troller_tab",
                    typeof(RectTransform), typeof(Image), typeof(Button));
                tGo.transform.SetParent(tabBar.transform, false);
                Image img = tGo.GetComponent<Image>();
                img.color = C("tab_idle", new Color(0.15f, 0.15f, 0.18f));
                tabBgs.Add(img);
                Button btn = tGo.GetComponent<Button>();
                btn.targetGraphic = img;
                btn.onClick.AddListener(() => ShowTab(idx));
                float tabW = 100f;
                if (labelTemplate != null)
                {
                    GameObject lbl = UnityEngine.Object.Instantiate(labelTemplate.gameObject, tGo.transform, false);
                    var lrt = (RectTransform)lbl.transform;
                    lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one;
                    lrt.offsetMin = Vector2.zero; lrt.offsetMax = Vector2.zero;
                    UIText ut = lbl.GetComponent<UIText>();
                    ut.setText(label);
                    ut.setTextColor(Color.white);
                    TextMeshProUGUI tmp = lbl.GetComponentInChildren<TextMeshProUGUI>(true);
                    if (tmp != null)
                    {
                        tmp.enableAutoSizing = false;      // uniform size across tabs
                        tmp.fontSize = tabFont;
                        tmp.alignment = TextAlignmentOptions.Center;
                        tmp.enableWordWrapping = false;
                        tabW = tmp.GetPreferredValues(label).x + 2f * tabPad;
                    }
                }
                var trt = (RectTransform)tGo.transform;
                trt.anchorMin = trt.anchorMax = new Vector2(0f, 1f);
                trt.pivot = new Vector2(0f, 1f);
                if (x > 0f && x + tabW > barW) { x = 0f; rowY += tabH + tabSp; }
                trt.anchoredPosition = new Vector2(x, -rowY);
                trt.sizeDelta = new Vector2(tabW, tabH);
                x += tabW + tabSp;
            }
            tabBar.GetComponent<LayoutElement>().preferredHeight = rowY + tabH;

            // fixed window size across tabs: the vanilla custom-colors list
            // gets an explicit taller height, tuned so both tab types total
            // the same
            LayoutElement custLe = customScrollRow.GetComponent<LayoutElement>();
            if (custLe == null)
            {
                custLe = customScrollRow.AddComponent<LayoutElement>();
                addedCustomLayout = true;
            }
            else
            {
                origCustomPref = custLe.preferredHeight;
                origCustomFlex = custLe.flexibleHeight;
            }
            custLe.preferredHeight = F("custom_height", 264f);
            custLe.flexibleHeight = 0f;

            // swatch grid in a scroll view, same row slot as the vanilla
            // sections it replaces while a texture tab is active
            gridScroll = new GameObject("troller_scroll",
                typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            gridScroll.transform.SetParent(sel, false);
            gridScroll.transform.SetSiblingIndex(tabBar.transform.GetSiblingIndex() + 1);
            // fully transparent: a tinted panel here would stack on the
            // frame background and make texture pages darker than the
            // vanilla sections (raycast still works at alpha 0, so wheel
            // scrolling over empty grid space is unaffected)
            gridScroll.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            VerticalLayoutGroup vlg0 = sel.GetComponent<VerticalLayoutGroup>();
            selSpacing = vlg0 != null ? vlg0.spacing : 0f;

            // FIXED WINDOW opt-in: the vanilla frame is content-sized; kill
            // every ContentSizeFitter on the frame chain and pin the window
            // to window_w x window_h — both tabs get the identical window
            // by definition, content rows just fill it. window_w/h = 0
            // keeps vanilla auto-fit behavior.
            float winW = F("window_w", 0f), winH = F("window_h", 0f);
            if (winW > 0f && winH > 0f)
            {
                frameRt = (RectTransform)frame.transform;
                if (frameRt.anchorMin == frameRt.anchorMax)   // point-anchored: sizeDelta IS the size
                {
                    // kill only WINDOW-sizing fitters: a fitter inside a
                    // ScrollRect sizes that scroll view's CONTENT, and
                    // killing it collapses content to viewport height —
                    // the "vanilla custom colors won't scroll" bug
                    foreach (ContentSizeFitter f in frame.GetComponentsInChildren<ContentSizeFitter>(true))
                        if (f.enabled && f.GetComponentInParent<ScrollRect>() == null)
                        { f.enabled = false; killedFitters.Add(f); }
                    if (!resized) origFrameSize = frameRt.sizeDelta;
                    frameRt.sizeDelta = new Vector2(winW, winH);
                    resized = true;
                }
                else Debug.LogWarning("[TextureRoller] frame is stretch-anchored; window_w/h skipped");
            }
            gridLe = gridScroll.GetComponent<LayoutElement>();
            gridLe.preferredHeight = 460f;   // corrected on first tab switch
            var viewport = new GameObject("viewport", typeof(RectTransform), typeof(RectMask2D));
            var vrt = (RectTransform)viewport.transform;
            vrt.SetParent(gridScroll.transform, false);
            vrt.anchorMin = Vector2.zero; vrt.anchorMax = Vector2.one;
            vrt.offsetMin = Vector2.zero; vrt.offsetMax = Vector2.zero;
            var content = new GameObject("content",
                typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
            gridContent = (RectTransform)content.transform;
            gridContent.SetParent(viewport.transform, false);
            gridContent.anchorMin = new Vector2(0f, 1f); gridContent.anchorMax = Vector2.one;
            gridContent.pivot = new Vector2(0.5f, 1f);
            gridContent.offsetMin = Vector2.zero; gridContent.offsetMax = Vector2.zero;
            GridLayoutGroup ggl = content.GetComponent<GridLayoutGroup>();
            // consistency with the vanilla swatches: same cell footprint
            // (label height added below the icon) and same spacing, read
            // straight from the vanilla preset grid
            presetContainer = frame.container_preset.transform;
            gridGgl = ggl;
            GridLayoutGroup vGrid = frame.container_preset.GetComponent<GridLayoutGroup>();
            float vSp = vGrid != null ? vGrid.spacing.x : 4f;
            float labelH = F("label_h", 24f);
            float csp = F("cell_spacing", -1f);
            ggl.cellSize = new Vector2(vanillaCell.x, vanillaCell.y + labelH);   // corrected on tab switch
            ggl.spacing = new Vector2(csp >= 0f ? csp : vSp, csp >= 0f ? csp : vSp);
            ggl.padding = new RectOffset(4, 4, 4, 4);
            // Flexible: columns fill whatever width the row actually has —
            // no hardcoded column count to wrap early
            ggl.constraint = GridLayoutGroup.Constraint.Flexible;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            ScrollRect sr = gridScroll.GetComponent<ScrollRect>();
            sr.content = gridContent; sr.viewport = vrt;
            sr.horizontal = false; sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = F("scroll_speed", 45f);
            gridScroll.SetActive(false);
            Debug.Log("[TextureRoller] palette built (" + catNames.Count + " categories); tunables: " + INI);
        }

        List<KeyValuePair<int, RollCodes.Entry>> Sorted()
        {
            var all = new List<KeyValuePair<int, RollCodes.Entry>>(codes.Entries);
            all.Sort((a, b) => a.Value.order.CompareTo(b.Value.order));
            return all;
        }

        // idx: 0 = the vanilla Preset Colors tab (restore vanilla rows),
        // 1 = Favorites (file order), 2..N+1 = catNames[idx-2] (swap in
        // the swatch grid for that selection). scrollToCode >= 0 scrolls
        // that material's cell into view instead of the remembered offset.
        void ShowTab(int idx) { ShowTab(idx, -1); }

        void ShowTab(int idx, int scrollToCode)
        {
            if (gridScroll == null) return;
            // outgoing tab keeps its place — this is the "remember where I
            // was" half; the restore lives at the bottom
            if (gridContent != null && gridScroll.activeSelf)
                scrollMemory[curTab] = gridContent.anchoredPosition.y;
            if (curTab == 0 && vanillaScroll != null && vanillaScroll.content != null)
                vanillaScrollMemory = vanillaScroll.content.anchoredPosition.y;
            curTab = idx;
            bool paint = idx == 0;
            if (presetRow != null) presetRow.SetActive(paint);
            if (customHeaderRow != null) customHeaderRow.SetActive(paint);
            if (customScrollRow != null) customScrollRow.SetActive(paint);
            gridScroll.SetActive(!paint);
            Color active = C("tab_active", new Color(0.85f, 0.5f, 0.1f));
            Color idle = C("tab_idle", new Color(0.15f, 0.15f, 0.18f));
            for (int i = 0; i < tabBgs.Count; i++)
                if (tabBgs[i] != null) tabBgs[i].color = i == idx ? active : idle;
            if (paint) return;
            // height match, measured from the REAL laid-out vanilla rows
            // (valid here: the paint tab has rendered at least once) — the
            // window must not change size between tabs
            float gh = F("grid_height", 0f);
            if (gh <= 0f && gridLe != null)
            {
                gh = ((RectTransform)presetRow.transform).rect.height
                   + (customHeaderRow != null ? ((RectTransform)customHeaderRow.transform).rect.height : 0f)
                   + ((RectTransform)customScrollRow.transform).rect.height
                   + 2f * selSpacing
                   + F("grid_height_extra", 50f);   // residual the row sum misses — nudge to taste
                if (gh < 100f) gh = 460f;
            }
            if (gridLe != null && gh > 0f) gridLe.preferredHeight = gh;
            // icon size: measure a REAL laid-out vanilla swatch — the
            // container's grid settings do not match its rendered swatch
            // size, so only the live rect is trustworthy; manual
            // cell_w/cell_h still override
            float cw = F("cell_w", 0f), ch = F("cell_h", 0f);
            if ((cw <= 0f || ch <= 0f) && presetContainer != null && presetContainer.childCount > 0)
            {
                Rect r = ((RectTransform)presetContainer.GetChild(0)).rect;
                if (r.width > 10f) vanillaCell = new Vector2(r.width, r.height);
            }
            if (cw > 0f) vanillaCell.x = cw;
            if (ch > 0f) vanillaCell.y = ch;
            Debug.Log("[TextureRoller] palette measured: swatch=" + vanillaCell +
                " gridH=" + gh + " presetKids=" + (presetContainer != null ? presetContainer.childCount : -1));
            float lh0 = F("label_h", 24f);
            if (gridGgl != null) gridGgl.cellSize = new Vector2(vanillaCell.x, vanillaCell.y + lh0);
            foreach (GameObject c in cells) if (c != null) UnityEngine.Object.Destroy(c);
            cells.Clear();
            float lh = F("label_h", 24f);
            RollCodes.Entry selEntry;
            int selCode = SelectedCode(out selEntry);
            List<KeyValuePair<int, RollCodes.Entry>> entries = EntriesForTab(idx);
            int scrollToIndex = -1;
            for (int i = 0; i < entries.Count; i++)
            {
                BuildCell(entries[i].Key, entries[i].Value, selCode, lh);
                if (entries[i].Key == scrollToCode) scrollToIndex = i;
            }
            RestoreScroll(idx, scrollToIndex);
        }

        // tab 1: the favorites file's own order (curation order is
        // meaningful); category tabs: registry palette order
        List<KeyValuePair<int, RollCodes.Entry>> EntriesForTab(int idx)
        {
            var list = new List<KeyValuePair<int, RollCodes.Entry>>();
            if (idx <= 0) return list;   // preset tab: no texture cells
            if (idx >= 2)
            {
                string cat = catNames[idx - 2];
                foreach (KeyValuePair<int, RollCodes.Entry> kv in Sorted())
                    if ((kv.Value.category ?? "Textures") == cat) list.Add(kv);
                return list;
            }
            var bySlug = new Dictionary<string, KeyValuePair<int, RollCodes.Entry>>();
            foreach (KeyValuePair<int, RollCodes.Entry> kv in codes.Entries)
                bySlug[kv.Value.slug] = kv;
            foreach (string slug in favorites.Slugs)
            {
                KeyValuePair<int, RollCodes.Entry> kv;
                if (bySlug.TryGetValue(slug, out kv)) list.Add(kv);
            }
            return list;
        }

        // the roller's current tint, decoded to a registry code (or -1):
        // what the highlight border and open-time jump key off
        int SelectedCode(out RollCodes.Entry entry)
        {
            entry = null;
            Color32? tint = currentTint != null ? currentTint() : null;
            if (tint == null) return -1;
            if (!codes.TryDecode(tint.Value.r, tint.Value.g, tint.Value.b, out entry)) return -1;
            return RollCodes.CodeFrom(tint.Value.r, tint.Value.g, tint.Value.b);
        }

        void BuildCell(int code, RollCodes.Entry e, int selCode, float lh)
        {
            // wrapper cell: the vanilla entry (chrome + icon, internals
            // untouched = EXACT color-swatch footprint) anchored to the
            // top, its label reparented OUT to a bare line below — no
            // background, no chrome around the text
            var cell = new GameObject("troller_cell", typeof(RectTransform));
            cell.transform.SetParent(gridContent, false);

            // selection border: created FIRST so it draws behind the
            // swatch — a tab_active frame around the material the roller
            // currently carries ("what's on my roller?" at a glance)
            if (code == selCode)
            {
                var border = new GameObject("troller_sel", typeof(RectTransform), typeof(Image));
                border.transform.SetParent(cell.transform, false);
                var brt = (RectTransform)border.transform;
                brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 1f);
                brt.pivot = new Vector2(0.5f, 1f);
                brt.anchoredPosition = new Vector2(0f, 4f);
                brt.sizeDelta = new Vector2(vanillaCell.x + 8f, vanillaCell.y + 8f);
                border.GetComponent<Image>().color = C("tab_active", new Color(0.85f, 0.5f, 0.1f));
            }

            GameObject go = UnityEngine.Object.Instantiate(ResourceDB.ui_colorToolEntry, cell.transform, false);
            var ert = (RectTransform)go.transform;
            ert.anchorMin = ert.anchorMax = new Vector2(0.5f, 1f);
            ert.pivot = new Vector2(0.5f, 1f);
            ert.anchoredPosition = Vector2.zero;
            ert.sizeDelta = vanillaCell;
            ColorToolEntry entry = go.GetComponent<ColorToolEntry>();
            entry.init(new Character.ClientData.ColorEntry(0, e.display ?? e.slug,
                RollCodes.EncodeColor(code)), true);
            Sprite sp = Thumb(code, e);
            if (sp != null)
            {
                entry.uiImage_preview.sprite = sp;
                entry.uiImage_preview.color = Color.white;
            }
            if (entry.uiText_description != null)
            {
                var lrt = (RectTransform)entry.uiText_description.transform;
                lrt.SetParent(cell.transform, false);
                lrt.anchorMin = new Vector2(0f, 1f); lrt.anchorMax = Vector2.one;
                lrt.pivot = new Vector2(0.5f, 1f);
                lrt.anchoredPosition = new Vector2(0f, -vanillaCell.y);
                lrt.sizeDelta = new Vector2(0f, lh);
                entry.uiText_description.setTextColor(
                    code == selCode ? C("tab_active", new Color(0.85f, 0.5f, 0.1f)) : Color.white);
                TextMeshProUGUI ltmp = entry.uiText_description.GetComponentInChildren<TextMeshProUGUI>(true);
                if (ltmp != null)
                {
                    ltmp.enableAutoSizing = false;
                    ltmp.fontSize = F("cell_font", 11f);
                    ltmp.alignment = TextAlignmentOptions.Center;
                }
            }
            BuildStar(cell, e.slug);
            cells.Add(cell);
        }

        // star toggle, top-right over the swatch: feeds the Favorites
        // file. Drawn after (= above) the vanilla entry, so its raycast
        // wins over the swatch's own select-click on that corner. ASCII
        // '*' rather than a star glyph — guaranteed present in the game
        // font.
        void BuildStar(GameObject cell, string slug)
        {
            var star = new GameObject("troller_fav", typeof(RectTransform), typeof(Image), typeof(Button));
            star.transform.SetParent(cell.transform, false);
            var srt = (RectTransform)star.transform;
            srt.anchorMin = srt.anchorMax = new Vector2(0.5f, 1f);
            srt.pivot = new Vector2(1f, 1f);
            srt.anchoredPosition = new Vector2(vanillaCell.x / 2f - 3f, -3f);
            srt.sizeDelta = new Vector2(22f, 22f);
            Image bg = star.GetComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.55f);
            TextMeshProUGUI starTmp = null;
            if (labelTemplate != null)
            {
                GameObject lbl = UnityEngine.Object.Instantiate(labelTemplate.gameObject, star.transform, false);
                var lrt = (RectTransform)lbl.transform;
                lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one;
                lrt.offsetMin = Vector2.zero; lrt.offsetMax = Vector2.zero;
                lbl.GetComponent<UIText>().setText("*");
                starTmp = lbl.GetComponentInChildren<TextMeshProUGUI>(true);
                if (starTmp != null)
                {
                    starTmp.enableAutoSizing = false;
                    starTmp.fontSize = 20f;
                    starTmp.alignment = TextAlignmentOptions.Center;
                    starTmp.enableWordWrapping = false;
                }
            }
            Color starOn = new Color(1f, 0.82f, 0.29f);
            Color starOff = new Color(0.55f, 0.55f, 0.55f);
            if (starTmp != null) starTmp.color = favorites.Contains(slug) ? starOn : starOff;
            Button btn = star.GetComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(() =>
            {
                bool nowFavorite = favorites.Toggle(slug);
                // un-starring FROM the favorites tab removes the cell —
                // rebuild; elsewhere just recolor the star in place
                if (curTab == 1) ShowTab(1);
                else if (starTmp != null) starTmp.color = nowFavorite ? starOn : starOff;
            });
        }

        // scrollToIndex >= 0: put that cell's row at the top of the view;
        // else restore the tab's remembered offset. Layout is forced so
        // clamping happens against real content height (a raw restore
        // could park the view past the end and show blank space).
        void RestoreScroll(int idx, int scrollToIndex)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(gridContent);
            float y = 0f;
            if (scrollToIndex >= 0 && gridGgl != null)
            {
                float cellW = gridGgl.cellSize.x + gridGgl.spacing.x;
                float cellH = gridGgl.cellSize.y + gridGgl.spacing.y;
                // first-ever open: the parent chain may not be laid out yet
                // and the content width reads 0 — fall back to the section
                // container's width so the column count stays sane
                float gridW = gridContent.rect.width;
                if (gridW <= cellW && gridScroll.transform.parent != null)
                    gridW = ((RectTransform)gridScroll.transform.parent).rect.width;
                int columns = Mathf.Max(1, Mathf.FloorToInt(
                    (gridW - gridGgl.padding.horizontal + gridGgl.spacing.x) / cellW));
                y = scrollToIndex / columns * cellH;
            }
            else scrollMemory.TryGetValue(idx, out y);
            float viewH = ((RectTransform)gridScroll.transform).rect.height;
            if (viewH <= 0f) viewH = gridLe != null ? gridLe.preferredHeight : 460f;
            float maxY = Mathf.Max(0f, gridContent.rect.height - viewH);
            gridContent.anchoredPosition = new Vector2(0f, Mathf.Clamp(y, 0f, maxY));
        }

        // Names the vanilla textures the game's own streamer is holding at
        // reduced mips RIGHT NOW (its policy is distance-per-texture-array;
        // requestedMipmapLevel > 0 = deliberately degraded). The blur-report
        // companion to the tex-mem line: histogram + the reduced textures
        // by name, so "decor looks soft" becomes "which texture, what mip".
        void LogStreamingMipLevels()
        {
            try
            {
                Type sysType = AccessTools.TypeByName("BackendTextureStreamingSystem");
                if (sysType == null) return;
                object sys = AccessTools.Field(sysType, "singleton")?.GetValue(null);
                if (sys == null) return;
                var textures = AccessTools.Field(sysType, "streamingTextures")?.GetValue(sys)
                               as IEnumerable<Texture2D>;
                if (textures == null) return;
                var perLevel = new Dictionary<int, int>();
                var fullRes = new StringBuilder();
                var reducedBldg = new StringBuilder();
                int fullCount = 0, reducedCount = 0;
                foreach (Texture2D tex in textures)
                {
                    if (tex == null) continue;
                    int level = tex.requestedMipmapLevel;
                    perLevel.TryGetValue(level, out int n);
                    perLevel[level] = n + 1;
                    // the interesting names are inverted from the usual: with
                    // the world stuck at L3, the FULL-RES set is short enough
                    // to list outright, plus any building/decor texture still
                    // reduced (the surfaces blur reports are about)
                    if (level <= 0 && fullCount++ < 40)
                        fullRes.Append(' ').Append(tex.name).Append(":L").Append(level);
                    else if (level > 0 && reducedCount < 25 &&
                             (tex.name.IndexOf("bldg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              tex.name.IndexOf("decor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              tex.name.IndexOf("build", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        reducedCount++;
                        reducedBldg.Append(' ').Append(tex.name).Append(":L").Append(level);
                    }
                }
                var histogram = new StringBuilder();
                foreach (KeyValuePair<int, int> kv in perLevel)
                    histogram.Append(" L").Append(kv.Key).Append("x").Append(kv.Value);
                var instanceTable = AccessTools.Field(sysType, "gameObjectIdtoStreamingInstanceId")?.GetValue(sys)
                                    as System.Collections.IDictionary;
                Debug.Log("[TextureRoller] streaming mips:" + histogram +
                          "; instances " + (instanceTable != null ? instanceTable.Count.ToString() : "?") +
                          "; full-res:" + fullRes +
                          (reducedCount > 0 ? "; reduced bldg/decor:" + reducedBldg : "; no bldg/decor reduced"));
            }
            catch (Exception e) { LogOnce.Error("mip-diagnostic", e); }
        }

        Sprite Thumb(int code, RollCodes.Entry e)
        {
            Sprite sp;
            if (thumbs.TryGetValue(code, out sp)) return sp;
            Texture2D tex = e.mat != null ? e.mat.GetTexture("_MainTex") as Texture2D : null;
            if (tex == null) return null;
            sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                               new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            thumbs[code] = sp;
            return sp;
        }
    }

    [HarmonyPatch(typeof(ColorToolFrame), "showFrame")]
    static class Patch_ShowFrame
    {
        static void Postfix() => Mod.Instance?.Palette.OnShowFrame();
    }
}
