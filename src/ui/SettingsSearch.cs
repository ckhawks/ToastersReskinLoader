// Settings search — the box at the top of the Reskin Manager sidebar.
//
// Index: when a search starts (box goes from empty to non-empty), every
// settings page in IndexedPages is built into a detached element and its
// rows are collected. Rows are found by the classes the shared builders add:
// UITools.CreateConfigurationRow (RowClass), SettingsUI.Note (NoteClass,
// the note right after a row describes it) and SettingsUI.Header
// (HeaderClass, context for the rows under it). The index is dropped when the
// box is cleared, so the next search sees fresh values.
//
// Results: the indexed rows themselves are moved into the content pane, so
// toggles and sliders work right there (their callbacks write the config the
// same as on their own page). Results are grouped by page; clicking a page
// heading opens that page and flashes the matching rows. Any page whose name
// matches (including reskin pages, which aren't indexed) gets a jump link.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.ui.sections;

namespace ToasterReskinLoader.ui;

internal static class SettingsSearch
{
    public const string RowClass = "trl-config-row";
    public const string NoteClass = "trl-config-note";
    public const string HeaderClass = "trl-config-header";
    public const string SubHeaderClass = "trl-config-subheader";

    // Settings pages to index, in sidebar order. Reskin pages are left out:
    // building them touches the locker room previews.
    private static readonly (string Page, Action<VisualElement> Build)[] IndexedPages =
    {
        ("Minimap", MinimapSection.CreateSection),
        ("Chat", ChatSection.CreateSection),
        ("Scoreboard", ScoreboardSection.CreateSection),
        ("Player HUD", PlayerHudSection.CreateSection),
        ("Rendering", RenderingSection.CreateSection),
        ("Interface", InterfaceSection.CreateSection),
        ("Fixes", FixesSection.CreateSection),
        ("Input & Camera", InputCameraSection.CreateSection),
        ("Server Browser", ServerBrowserSection.CreateSection),
        ("Multiplayer", MultiplayerSection.CreateSection),
        ("Developer", DeveloperSection.CreateSection),
        ("Privacy", PrivacySection.CreateSection),
    };

    private sealed class Hit
    {
        public string Page;
        public int PageOrder;
        public int Order;
        public string Label;
        public string Header;
        public string SubHeader;
        public VisualElement Row;
        public VisualElement Note;
        public string LabelLower;
        public string Haystack;
    }

    private static readonly Regex _tags = new Regex("<[^>]+>", RegexOptions.Compiled);

    private static List<Hit> _index;
    private static TextField _field;
    private static Label _placeholder;

    public static bool Active => _field != null && !string.IsNullOrWhiteSpace(_field.value);

    // -- Search box ----------------------------------------------------

    public static VisualElement CreateSearchBox()
    {
        var box = new VisualElement();
        box.style.paddingLeft = 8;
        box.style.paddingRight = 8;
        box.style.paddingTop = 8;
        box.style.paddingBottom = 8;
        box.style.backgroundColor = new StyleColor(new Color(64f / 255f, 64f / 255f, 64f / 255f, 1));
        // Separates the pinned box from the page list scrolling under it.
        box.style.borderBottomWidth = 1;
        box.style.borderBottomColor = new StyleColor(new Color(0.14f, 0.14f, 0.14f));

        _field = UITools.CreateConfigurationTextField("");
        _field.style.marginLeft = 0;
        _field.style.marginRight = 0;
        box.Add(_field);

        // TextField has no placeholder on every Unity version the game has
        // shipped, so overlay a label while the box is empty.
        _placeholder = new Label("Search settings");
        _placeholder.pickingMode = PickingMode.Ignore;
        _placeholder.style.position = Position.Absolute;
        _placeholder.style.left = 18;
        _placeholder.style.top = 0;
        _placeholder.style.bottom = 0;
        _placeholder.style.unityTextAlign = TextAnchor.MiddleLeft;
        _placeholder.style.fontSize = 16;
        _placeholder.style.color = new Color(1f, 1f, 1f, 0.35f);
        box.Add(_placeholder);

        _field.RegisterValueChangedCallback(evt =>
        {
            _placeholder.style.display = string.IsNullOrEmpty(evt.newValue) ? DisplayStyle.Flex : DisplayStyle.None;
            OnQueryChanged(evt.newValue);
        });

        return box;
    }

    // Called when the user picks a page from the sidebar: empty the box
    // without re-rendering, since the page is about to be built anyway.
    public static void ClearSilently()
    {
        _index = null;
        if (_field == null || string.IsNullOrEmpty(_field.value)) return;
        // SetValueWithoutNotify, not value + a suppress flag: during a click
        // the ChangeEvent is queued and lands after the flag is reset, which
        // re-rendered the page a frame after it opened.
        _field.SetValueWithoutNotify("");
        if (_placeholder != null) _placeholder.style.display = DisplayStyle.Flex;
    }

    // Drops the cached search box and index (called when the menu is torn down), so a
    // rebuilt menu never reads a field from the old, detached tree.
    public static void Reset()
    {
        _index = null;
        _field = null;
        _placeholder = null;
    }

    private static void OnQueryChanged(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            _index = null;
            ReskinManagerMenu.CreateContentForSection(ReskinManagerMenu.selectedSectionIndex);
            return;
        }
        _index ??= BuildIndex();
        ShowResults(query);
    }

    // -- Index ---------------------------------------------------------

    private static List<Hit> BuildIndex()
    {
        var hits = new List<Hit>();
        for (int p = 0; p < IndexedPages.Length; p++)
        {
            var (page, build) = IndexedPages[p];
            var scratch = new VisualElement();
            try { build(scratch); }
            catch (Exception e)
            {
                Plugin.LogWarning($"[Search] indexing '{page}' failed: {e.Message}");
                continue;
            }
            string header = "";
            string subHeader = "";
            Collect(scratch, page, p, ref header, ref subHeader, hits);
        }
        return hits;
    }

    // Depth-first in document order so each row picks up the headings above it.
    // A Header starts a new group and clears the SubHeader under it.
    private static void Collect(VisualElement parent, string page, int pageOrder,
        ref string header, ref string subHeader, List<Hit> hits)
    {
        int count = parent.childCount;
        for (int i = 0; i < count; i++)
        {
            var child = parent[i];
            if (child.style.display.value == DisplayStyle.None && child.style.display.keyword == StyleKeyword.Undefined)
                continue;

            if (child.ClassListContains(HeaderClass) && child is Label h)
            {
                header = Clean(h.text);
                subHeader = "";
                continue;
            }

            if (child.ClassListContains(SubHeaderClass) && child is Label sh)
            {
                subHeader = Clean(sh.text);
                continue;
            }

            if (child.ClassListContains(RowClass))
            {
                var label = child.Q<Label>();
                string text = label != null ? Clean(label.text) : "";
                if (text.Length == 0) continue;

                VisualElement note = null;
                if (i + 1 < count && parent[i + 1].ClassListContains(NoteClass))
                    note = parent[i + 1];
                string noteText = note is Label nl ? Clean(nl.text) : "";

                hits.Add(new Hit
                {
                    Page = page,
                    PageOrder = pageOrder,
                    Order = hits.Count,
                    Label = text,
                    Header = header,
                    SubHeader = subHeader,
                    Row = child,
                    Note = note,
                    LabelLower = text.ToLowerInvariant(),
                    Haystack = (page + " " + header + " " + subHeader + " " + text + " " + noteText).ToLowerInvariant(),
                });
                continue;
            }

            Collect(child, page, pageOrder, ref header, ref subHeader, hits);
        }
    }

    private static string Clean(string s) => string.IsNullOrEmpty(s) ? "" : _tags.Replace(s, "").Trim();

    // -- Results -------------------------------------------------------

    private static void ShowResults(string query)
    {
        var root = ReskinManagerMenu.contentScrollViewContent;
        if (root == null) return;

        PuckPreview.Hide();
        ChangingRoomHelper.ShowBaseFocus();
        root.Clear();

        var title = new Label("Search");
        title.style.fontSize = 30;
        title.style.color = Color.white;
        root.Add(title);

        string[] terms = query.ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

        // Pages whose name matches, as jump links.
        bool anyPage = false;
        foreach (var page in ReskinManagerMenu.sections)
        {
            if (!MatchesAll(page.ToLowerInvariant(), terms)) continue;
            root.Add(PageLink(page, null, "Open the " + page + " page"));
            anyPage = true;
        }
        if (anyPage) SettingsUI.Separator(root);

        // Settings. Rows whose own label matches sort ahead of rows that only
        // match through their page, header or note; pages stay grouped.
        var matches = new List<Hit>();
        foreach (var hit in _index)
            if (MatchesAll(hit.Haystack, terms)) matches.Add(hit);

        var pageBest = new Dictionary<string, int>();
        foreach (var hit in matches)
        {
            int score = MatchesAll(hit.LabelLower, terms) ? 0 : 1;
            if (!pageBest.TryGetValue(hit.Page, out int best) || score < best)
                pageBest[hit.Page] = score;
        }
        matches.Sort((a, b) =>
        {
            int c = pageBest[a.Page].CompareTo(pageBest[b.Page]);
            if (c != 0) return c;
            c = a.PageOrder.CompareTo(b.PageOrder);
            return c != 0 ? c : a.Order.CompareTo(b.Order);
        });

        string currentPage = null;
        string currentPath = null;
        List<string> pageLabels = null;
        foreach (var hit in matches)
        {
            if (hit.Page != currentPage)
            {
                currentPage = hit.Page;
                currentPath = null;
                pageLabels = new List<string>();
                var heading = PageLink(hit.Page, pageLabels, hit.Page);
                heading.style.marginTop = root.childCount > 1 ? 16 : 4;
                root.Add(heading);
            }
            // The headings the row sits under on its page, so short labels
            // like "Sticks" say which group they belong to.
            string path = hit.Header + "\n" + hit.SubHeader;
            if (path != currentPath)
            {
                currentPath = path;
                var crumb = Breadcrumb(hit.Header, hit.SubHeader);
                if (crumb != null) root.Add(crumb);
            }
            pageLabels.Add(hit.Label);
            root.Add(hit.Row);
            if (hit.Note != null) root.Add(hit.Note);
        }

        if (matches.Count == 0 && !anyPage)
        {
            var none = UITools.CreateConfigurationLabel($"No settings match \"{query.Trim()}\".");
            none.style.marginTop = 12;
            none.style.color = new Color(0.7f, 0.7f, 0.7f);
            root.Add(none);
        }
    }

    private static readonly Color CrumbColor = new Color(0.7f, 0.7f, 0.7f);

    // "Glossiness > Apply To" in small gray text, the separator drawn as a
    // chevron. Null when the row has no heading.
    private static VisualElement Breadcrumb(string header, string subHeader)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(header)) parts.Add(header);
        if (!string.IsNullOrEmpty(subHeader)) parts.Add(subHeader);
        if (parts.Count == 0) return null;

        var crumb = new VisualElement();
        crumb.style.flexDirection = FlexDirection.Row;
        crumb.style.alignItems = Align.Center;
        crumb.style.marginTop = 6;
        crumb.style.marginBottom = 2;
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                var sep = new ChevronIcon(CrumbColor, 6f, 9f, 1.5f);
                sep.style.marginLeft = 6;
                sep.style.marginRight = 6;
                crumb.Add(sep);
            }
            var part = new Label(parts[i]);
            part.style.fontSize = 14;
            part.style.color = CrumbColor;
            part.style.paddingLeft = 0;
            part.style.paddingRight = 0;
            part.style.marginLeft = 0;
            part.style.marginRight = 0;
            crumb.Add(part);
        }
        return crumb;
    }

    private static bool MatchesAll(string haystack, string[] terms)
    {
        foreach (var t in terms)
            if (haystack.IndexOf(t, StringComparison.Ordinal) < 0) return false;
        return true;
    }

    // A clickable page heading. Opens the page and, when labels are given,
    // scrolls to and flashes those rows there.
    private static readonly Color LinkColor = new Color(0.55f, 0.8f, 1f);

    private static VisualElement PageLink(string page, List<string> flashLabels, string text)
    {
        var link = new VisualElement();
        link.style.flexDirection = FlexDirection.Row;
        link.style.alignItems = Align.Center;
        link.style.alignSelf = Align.FlexStart;
        link.style.marginTop = 4;
        link.style.marginBottom = 4;

        var label = new Label($"<b>{text}</b>");
        label.pickingMode = PickingMode.Ignore;
        label.style.fontSize = 18;
        label.style.color = LinkColor;
        label.style.paddingLeft = 0;
        label.style.marginLeft = 0;
        link.Add(label);

        var chevron = new ChevronIcon(LinkColor);
        chevron.style.marginLeft = 8;
        link.Add(chevron);

        void SetColor(Color c)
        {
            label.style.color = c;
            chevron.SetColor(c);
        }
        link.RegisterCallback<MouseEnterEvent>(_ => SetColor(Color.white));
        link.RegisterCallback<MouseLeaveEvent>(_ => SetColor(LinkColor));
        link.RegisterCallback<ClickEvent>(_ =>
        {
            ReskinManagerMenu.UpdateToSectionByName(page);
            if (flashLabels != null && flashLabels.Count > 0) FlashRows(flashLabels);
        });
        return link;
    }

    // Right-pointing chevron drawn as a vector stroke, so it stays sharp at
    // any UI scale without shipping or looking up an icon asset.
    private sealed class ChevronIcon : VisualElement
    {
        private Color _color;
        private readonly float _lineWidth;

        public ChevronIcon(Color color, float width = 8f, float height = 12f, float lineWidth = 2f)
        {
            _color = color;
            _lineWidth = lineWidth;
            pickingMode = PickingMode.Ignore;
            style.width = width;
            style.height = height;
            style.flexShrink = 0;
            generateVisualContent += Draw;
        }

        public void SetColor(Color color)
        {
            _color = color;
            MarkDirtyRepaint();
        }

        private void Draw(MeshGenerationContext ctx)
        {
            var r = contentRect;
            if (r.width <= 0f || r.height <= 0f) return;
            var p = ctx.painter2D;
            p.strokeColor = _color;
            p.lineWidth = _lineWidth;
            p.lineCap = LineCap.Round;
            p.lineJoin = LineJoin.Round;
            float inset = _lineWidth * 0.75f;
            p.BeginPath();
            p.MoveTo(new Vector2(inset, inset));
            p.LineTo(new Vector2(r.width - inset, r.height * 0.5f));
            p.LineTo(new Vector2(inset, r.height - inset));
            p.Stroke();
        }
    }

    private static void FlashRows(List<string> labels)
    {
        var root = ReskinManagerMenu.contentScrollViewContent;
        if (root == null) return;

        VisualElement first = null;
        foreach (var row in root.Query<VisualElement>(className: RowClass).ToList())
        {
            var label = row.Q<Label>();
            if (label == null || !labels.Contains(Clean(label.text))) continue;
            first ??= row;
            row.style.backgroundColor = new Color(0.55f, 0.8f, 1f, 0.25f);
            row.schedule.Execute(() => row.style.backgroundColor = StyleKeyword.Null).ExecuteLater(1500);
        }
        if (first == null) return;

        // Wait a frame so the new page has a layout to scroll within. The page
        // may have been rebuilt by then, so check the row is still in it; and
        // never let this throw, since a throwing scheduled item re-runs every
        // frame and floods the UI.
        var scroll = root.GetFirstAncestorOfType<ScrollView>();
        if (scroll == null) return;
        root.schedule.Execute(() =>
        {
            try
            {
                if (first.panel != null && scroll.contentContainer.Contains(first))
                    scroll.ScrollTo(first);
            }
            catch (Exception e) { Plugin.LogWarning("[Search] scroll to setting failed: " + e.Message); }
        }).ExecuteLater(50);
    }
}
