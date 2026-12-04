using Godot;

namespace MultipleSaveGames;

internal static class CardArt
{
    // Preserve the stock card's layout (including transparent margins in a texture).
    // Replacing the underlying texture directly can change a Container's minimum size.
    internal static TextureRect Replace(Control target, Texture2D artwork)
    {
        var layer = Ui.ArtRect(artwork);
        var stock = target as TextureRect;
        Texture2D? original = stock?.Texture ?? (target as NinePatchRect)?.Texture;
        var sourceSize = original?.GetSize() ?? Vector2.One;
        var used = new Rect2(Vector2.Zero, Vector2.One);
        if (original != null)
        {
            using var image = original.GetImage();
            if (image != null && !image.IsEmpty() && (!image.IsCompressed() || image.Decompress() == Error.Ok))
            {
                var box = image.GetUsedRect();
                if (box.HasArea()) used = new Rect2((Vector2)box.Position / image.GetSize(), (Vector2)box.Size / image.GetSize());
            }
        }
        // The native button already cached its HSV material in _Ready. A shader
        // that ignores vertex color could otherwise draw through the new paper.
        target.Material = null;
        target.SelfModulate = Colors.Transparent;
        target.AddChild(layer);
        target.MoveChild(layer, 0);
        void Align()
        {
            Vector2 bounds = target.Size, drawn = bounds, pos = Vector2.Zero;
            if (stock != null && sourceSize.X > 0 && sourceSize.Y > 0)
            {
                switch (stock.StretchMode)
                {
                    case TextureRect.StretchModeEnum.Keep:
                    case TextureRect.StretchModeEnum.KeepCentered:
                        drawn = sourceSize;
                        break;
                    case TextureRect.StretchModeEnum.KeepAspect:
                    case TextureRect.StretchModeEnum.KeepAspectCentered:
                        drawn = sourceSize * Math.Min(bounds.X / sourceSize.X, bounds.Y / sourceSize.Y);
                        break;
                }
                if (stock.StretchMode is TextureRect.StretchModeEnum.KeepAspectCentered or TextureRect.StretchModeEnum.KeepCentered)
                    pos = (bounds - drawn) / 2;
            }
            layer.Position = pos + drawn * used.Position;
            layer.Size = drawn * used.Size;
        }
        target.Resized += Align;
        Align();
        return layer;
    }

    // Sample the paper's alpha so the highlight follows its torn edge.
    internal static ShaderMaterial FocusOutline() => new()
    {
        Shader = new Shader { Code = """
            shader_type canvas_item;
            void fragment() {
                vec4 ink = texture(TEXTURE, UV);
                vec2 d = TEXTURE_PIXEL_SIZE * 3.0;
                float edge = max(max(texture(TEXTURE, UV + vec2(d.x, 0.0)).a, texture(TEXTURE, UV - vec2(d.x, 0.0)).a),
                                 max(texture(TEXTURE, UV + vec2(0.0, d.y)).a, texture(TEXTURE, UV - vec2(0.0, d.y)).a));
                COLOR = vec4(mix(vec3(1.0, 0.84, 0.38), ink.rgb * 1.10, ink.a), max(ink.a, edge));
            }
            """ }
    };
}
