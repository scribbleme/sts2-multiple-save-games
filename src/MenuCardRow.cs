using Godot;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace MultipleSaveGames;

internal static class MenuCardRow
{
    internal const string RowName = "MultipleSaveGamesCards";

    internal static void Install(Control parent, NSubmenuButton host, NBackButton? back)
    {
        if (parent.HasNode(RowName)) return;
        var cards = parent.GetChildren().OfType<NSubmenuButton>().ToArray();
        var viewport = parent.GetViewport();
        // A Node2D carries the fit transform independently of both Container sorting and
        // the game's hover tween, which animates the button itself back to scale 1.
        var focused = cards.FirstOrDefault(card => card.HasFocus());
        var row = new Node2D { Name = RowName };
        parent.AddChild(row);
        parent.MoveChild(row, cards[0].GetIndex());
        var nativeSize = host.Size.Max(host.GetCombinedMinimumSize());
        foreach (var card in cards)
        {
            var size = card.Size;
            if (size.X <= 0 || size.Y <= 0) size = nativeSize;
            card.Reparent(row, false);
            card.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
            card.Size = size;
        }

        void Layout()
        {
            if (!row.IsInsideTree()) return;
            var bounds = parent.GetGlobalTransformWithCanvas().AffineInverse() * viewport.GetVisibleRect();
            var visible = cards.Where(card => card.Visible).ToArray();
            if (!bounds.HasArea() || visible.Length == 0) return;
            var faces = visible.Select(Footprint).ToArray();
            float widest = faces.Max(face => face.Size.X);
            float tallest = faces.Max(face => face.Size.Y);
            if (widest <= 0 || tallest <= 0) return;

            // Reserve room for the native 2.5% hover animation between paper edges.
            float gap = widest * (visible.Length >= 4 ? .065f : .13f);
            float width = faces.Sum(face => face.Size.X) + gap * (visible.Length - 1);
            float scale = Math.Min(1f, Math.Min(bounds.Size.X * .94f / width, bounds.Size.Y * .94f / tallest));
            Vector2 center = bounds.GetCenter();
            if (visible.Length >= 4 && back?.GetNodeOrNull<Control>("Image") is { } backImage)
            {
                // Use the resting position, even while the original back arrow animates in.
                var toParent = parent.GetGlobalTransform().AffineInverse();
                var arrow = backImage.GetGlobalTransform() * new Rect2(Vector2.Zero, backImage.Size);
                arrow.Position += back.Get(NBackButton.PropertyName._showPos).AsVector2() - back.GlobalPosition;
                arrow = toParent * arrow;
                var first = new Rect2(center - new Vector2(width, faces[0].Size.Y) * scale / 2,
                    faces[0].Size * scale);
                if (first.Intersects(arrow.Grow(gap * scale / 2)))
                {
                    float leftEdge = arrow.End.X + gap * scale;
                    float rightEdge = bounds.End.X - bounds.Size.X * .03f;
                    if (leftEdge < rightEdge)
                    {
                        scale = Math.Min(scale, (rightEdge - leftEdge) / width);
                        center.X = Math.Max(center.X, leftEdge + width * scale / 2);
                    }
                }
            }
            row.Scale = Vector2.One * scale;
            row.Position = center;
            float left = -width / 2;
            for (int i = 0; i < visible.Length; i++)
            {
                var card = visible[i];
                var face = faces[i];
                card.Position = new Vector2(left - face.Position.X, -face.GetCenter().Y);
                left += face.Size.X + gap;
                card.FocusNeighborLeft = card.GetPathTo(visible[(i + visible.Length - 1) % visible.Length]);
                card.FocusNeighborRight = card.GetPathTo(visible[(i + 1) % visible.Length]);
            }
        }
        foreach (var card in cards) card.VisibilityChanged += Layout;
        viewport.SizeChanged += Layout;
        parent.ItemRectChanged += Layout;
        row.TreeExiting += () =>
        {
            viewport.SizeChanged -= Layout;
            parent.ItemRectChanged -= Layout;
        };
        Layout();
        if (focused?.IsVisibleInTree() == true) focused.GrabFocus();
    }

    private static Rect2 Footprint(NSubmenuButton card)
    {
        var button = new Rect2(Vector2.Zero, card.Size);
        var paper = card.GetNode<Control>("BgPanel");
        var rect = new Rect2(Vector2.Zero, paper.Size);
        if (paper is TextureRect { Texture: { } texture } image &&
            image.StretchMode is TextureRect.StretchModeEnum.Keep or TextureRect.StretchModeEnum.KeepCentered)
        {
            var origin = image.StretchMode == TextureRect.StretchModeEnum.KeepCentered
                ? (image.Size - texture.GetSize()) / 2 : Vector2.Zero;
            rect = rect.Merge(new Rect2(origin, texture.GetSize()));
        }
        return button.Merge(paper.GetTransform() * rect);
    }
}
