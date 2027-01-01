using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.ui;

// The Reskin Manager's look. Everything inside the window is styled by Trl.uss, which ships inside
// the DLL as an asset bundle built from tools/ui-assets.
public static class MenuTheme
{
    private const string BundleName = "trlui.bundle";
    private const string RootClass = "trl-root";
    private const float Slant = 24f;

    private static readonly Color BlockTop = Color.white;
    private static readonly Color BlockBottom = new Color32(210, 210, 208, 255);
    private static readonly Color[] CutColors =
    {
        new Color32(130, 130, 130, 255),
        new Color32(87, 87, 87, 255),
        new Color32(60, 60, 60, 255),
    };

    private static AssetBundle bundle;
    private static StyleSheet styleSheet;

    public static void Apply(VisualElement root)
    {
        if (styleSheet == null) Load();
        if (styleSheet == null) return;
        root.AddToClassList(RootClass);
        root.styleSheets.Add(styleSheet);
    }

    public static void Teardown()
    {
        styleSheet = null;
        if (bundle == null) return;
        bundle.Unload(true);
        bundle = null;
    }

    public static bool IsThemed(VisualElement element)
    {
        for (var parent = element; parent != null; parent = parent.parent)
            if (parent.ClassListContains(RootClass)) return true;
        return false;
    }

    // A themed control drops the colours older code set on it in C#, so the stylesheet decides.
    public static void ClearInlineColorsWhenThemed(VisualElement element)
    {
        element.RegisterCallback<AttachToPanelEvent>(_ =>
        {
            if (!IsThemed(element)) return;
            element.style.backgroundColor = StyleKeyword.Null;
            element.style.color = StyleKeyword.Null;
        });
    }

    public static VisualElement CreateElement(string className, params VisualElement[] children)
    {
        var element = new VisualElement();
        element.AddToClassList(className);
        foreach (var child in children) element.Add(child);
        return element;
    }

    public static Label CreateLabel(string className, string text)
    {
        var label = new Label(text) { pickingMode = PickingMode.Ignore };
        label.AddToClassList(className);
        return label;
    }

    public static VisualElement CreateIcon(string name)
    {
        var icon = CreateElement("trl-icon");
        icon.AddToClassList($"trl-icon--{name}");
        icon.pickingMode = PickingMode.Ignore;
        return icon;
    }

    // The white slanted title with three grey cuts behind it.
    public static VisualElement CreateTitle(string title, string detail)
    {
        var text = CreateElement("trl-title__text", CreateLabel("trl-title__name", title),
            CreateLabel("trl-title__detail", detail));
        var block = CreateElement("trl-title__block", CreateIcon("palette"), text);
        PaintSlanted(block, 0f, BlockTop, BlockBottom);

        var row = CreateElement("trl-title", block);
        for (int i = 0; i < CutColors.Length; i++)
        {
            var cut = CreateElement("trl-title__cut");
            cut.AddToClassList($"trl-title__cut--{i + 1}");
            PaintSlanted(cut, Slant, CutColors[i], CutColors[i]);
            row.Add(cut);
        }
        return row;
    }

    private static void PaintSlanted(VisualElement element, float leftSlant, Color top, Color bottom)
    {
        element.generateVisualContent += context =>
        {
            Rect rect = element.layout;
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(top, 0f), new GradientColorKey(bottom, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            var painter = context.painter2D;
            painter.fillGradient = FillGradient.MakeLinearGradient(
                gradient, Vector2.zero, new Vector2(0f, rect.height), AddressMode.Clamp);
            painter.BeginPath();
            painter.MoveTo(new Vector2(leftSlant, 0f));
            painter.LineTo(new Vector2(rect.width, 0f));
            painter.LineTo(new Vector2(rect.width - Slant, rect.height));
            painter.LineTo(new Vector2(0f, rect.height));
            painter.ClosePath();
            painter.Fill();
        };
    }

    private static void Load()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BundleName);
        if (stream == null)
        {
            Plugin.LogError($"[MenuTheme] {BundleName} is missing from the DLL; the menu will look plain.");
            return;
        }
        var bytes = new byte[stream.Length];
        stream.Read(bytes, 0, bytes.Length);
        bundle = AssetBundle.LoadFromMemory(bytes);
        styleSheet = bundle == null ? null : bundle.LoadAllAssets<StyleSheet>()[0];
    }
}
