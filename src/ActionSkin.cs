using Godot;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

namespace MultipleSaveGames;

internal static class ActionSkin
{
    private sealed record Skin(StyleBox Face, StyleBox? Outline);
    private static Skin? affirmative, negative;
    private static bool loaded;

    // Read the popup artwork off-tree. Only the archive button receives input,
    // so the popup's global Confirm/Cancel shortcuts are never registered.
    internal static void Load()
    {
        if (loaded) return;
        var popup = NGenericPopup.Create();
        if (popup == null) return;
        try
        {
            affirmative = Read(popup.GetNode<Control>("VerticalPopup/YesButton"));
            negative = Read(popup.GetNode<Control>("VerticalPopup/NoButton"));
            loaded = true;
        }
        finally { popup.Free(); }
    }

    private static Skin? Read(Control source)
    {
        StyleBox? face = Artwork(source.GetNode<Control>("%Image"));
        return face == null ? null : new Skin(face, Artwork(source.GetNode<Control>("%Outline")));
    }

    private static StyleBox? Artwork(Control node)
    {
        if (node is Panel or PanelContainer)
            return (StyleBox)node.GetThemeStylebox("panel").Duplicate();
        Texture2D? texture = node switch { TextureRect t => t.Texture, NinePatchRect n => n.Texture, _ => null };
        if (texture == null)
        {
            foreach (var child in node.GetChildren().OfType<Control>())
                if (Artwork(child) is { } art) return art;
            return null;
        }
        var box = new StyleBoxTexture { Texture = texture };
        if (node is NinePatchRect nine)
            foreach (var side in Enum.GetValues<Side>()) box.SetTextureMargin(side, nine.GetPatchMargin(side));
        return box;
    }

    internal static void Apply(Button button, bool primary)
    {
        if ((primary ? affirmative : negative) is not { } skin) return;
        StyleBox Tint(StyleBox template, Color color)
        {
            var style = (StyleBox)template.Duplicate();
            if (style is StyleBoxTexture texture) texture.ModulateColor *= color;
            if (style is StyleBoxFlat flat) flat.BgColor *= color;
            foreach (var side in Enum.GetValues<Side>()) style.SetContentMargin(side, 2);
            return style;
        }
        button.AddThemeStyleboxOverride("normal", Tint(skin.Face, Colors.White));
        button.AddThemeStyleboxOverride("hover", Tint(skin.Face, new Color(1.18f,1.18f,1.18f)));
        var pressed = Tint(skin.Face, new Color(.78f,.78f,.78f));
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeStyleboxOverride("disabled", Tint(skin.Face, new Color(.45f,.45f,.45f)));
        if (skin.Outline == null) return;
        var outline = Tint(skin.Outline, new Color("ffe466"));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        var edge = new Control { ShowBehindParent = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        button.AddChild(edge);
        edge.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        edge.Draw += () =>
        {
            if (!button.Disabled && (button.HasFocus() || button.IsHovered()))
                edge.DrawStyleBox(outline, new Rect2(Vector2.Zero, edge.Size).Grow(2));
        };
        button.Draw += edge.QueueRedraw;
    }
}
