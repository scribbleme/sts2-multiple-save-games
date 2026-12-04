using Godot;

namespace MultipleSaveGames;

internal static class Ui
{
    internal static readonly Color Cream = new("f4e5c9"), Gold = new("f5c85a"), Muted = new("c3c4b4");
    private static readonly Dictionary<string, Texture2D> Art = [];

    internal static Texture2D Texture(string file)
    {
        if (Art.TryGetValue(file, out var texture)) return texture;
        using var image = new Image();
        var result = image.LoadPngFromBuffer(Godot.FileAccess.GetFileAsBytes($"res://MultipleSaveGames/art/{file}.png"));
        if (result != Error.Ok) throw new IOException($"{file}.png: {result}");
        return Art[file] = ImageTexture.CreateFromImage(image);
    }

    internal static T Box<T>(Node parent, T node, float x, float y, float w, float h) where T : Control
    {
        parent.AddChild(node);
        node.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        node.Position = new(x, y);
        node.Size = new(w, h);
        return node;
    }

    internal static TextureRect ArtRect(Texture2D texture) => new()
    {
        Texture = texture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore
    };

    internal static Label Label(string value, int size, Color color)
    {
        var node = new Label { Text = value, VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = Control.MouseFilterEnum.Ignore };
        node.AddThemeFontSizeOverride("font_size", size);
        node.AddThemeColorOverride("font_color", color);
        node.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, .8f));
        node.AddThemeConstantOverride("shadow_offset_y", 2);
        return node;
    }

    internal static StyleBoxFlat Style(string fill, string edge, int weight = 2)
    {
        var style = new StyleBoxFlat { BgColor = new Color(fill), BorderColor = new Color(edge),
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 4, ContentMarginBottom = 4 };
        style.SetBorderWidthAll(weight);
        style.SetCornerRadiusAll(5);
        return style;
    }

    internal static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.All, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        var focus = Style("00000000", "ffe466", 3);
        focus.DrawCenter = false;
        button.AddThemeStyleboxOverride("normal", Style(primary ? "245a63" : "263c42", primary ? "60979b" : "56696a"));
        button.AddThemeStyleboxOverride("hover", Style("365a5e", "ffe466", 3));
        button.AddThemeStyleboxOverride("pressed", Style("18353b", "f7ce65", 3));
        button.AddThemeStyleboxOverride("hover_pressed", Style("24474a", "ffe466", 3));
        button.AddThemeStyleboxOverride("focus", focus);
        button.AddThemeStyleboxOverride("disabled", Style("232e30", "3b4849"));
        button.AddThemeColorOverride("font_color", Cream);
        button.AddThemeColorOverride("font_disabled_color", new Color("858b87"));
        button.AddThemeFontSizeOverride("font_size", 21);
        ActionSkin.Apply(button, primary);
        button.ClipText = true;
        button.Resized += Fit;
        button.TreeEntered += () => Callable.From(Fit).CallDeferred();
        void Fit()
        {
            if (!GodotObject.IsInstanceValid(button) || button.Size.X < 1) return;
            var font = button.GetThemeFont("font");
            int size = 21;
            while (size > 12 && font.GetStringSize(text, fontSize: size).X > button.Size.X - 20) size--;
            button.AddThemeFontSizeOverride("font_size", size);
        }
        button.Pressed += click;
        return button;
    }

    internal static StyleBoxFlat ScrollStyle(string fill)
    {
        var style = new StyleBoxFlat { BgColor = new Color(fill), ContentMarginLeft = 3, ContentMarginRight = 3 };
        style.SetCornerRadiusAll(3);
        return style;
    }

    internal static StyleBoxFlat RowStyle(bool selected, bool hover)
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(hover ? "28403ce8" : selected ? "1e3632da" : "0e2222b8"),
            BorderColor = new Color(hover ? "f4ce67" : "ebb650"),
            BorderWidthLeft = selected || hover ? 4 : 0
        };
        return style;
    }

    internal static Button ListButton(Action select)
    {
        var row = new Button { FocusMode = Control.FocusModeEnum.All, MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(0, 69), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var focus = new StyleBoxFlat { DrawCenter = false, BorderColor = new Color("e7be59"),
            BorderWidthLeft = 4, BorderWidthBottom = 1 };
        row.AddThemeStyleboxOverride("focus", focus);
        row.AddThemeStyleboxOverride("pressed", RowStyle(true, true));
        row.Pressed += select;
        return row;
    }

    internal static void Clear(Node parent)
    {
        foreach (Node n in parent.GetChildren()) { parent.RemoveChild(n); n.QueueFree(); }
    }
}
