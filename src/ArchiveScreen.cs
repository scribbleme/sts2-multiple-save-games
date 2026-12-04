using Godot;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace MultipleSaveGames;

// A sibling of the host menu in the game's existing viewport and navigation stack.
internal sealed partial class ArchiveScreen : NSubmenu
{
    internal Picker? Picker { get; set; }
    private bool openingLobby;
    internal bool DirectionalInput { get; set; }

    internal void RestoreFocus(Control control)
    {
        if (DirectionalInput) control.GrabFocus();
        else if (control.HasFocus()) control.ReleaseFocus();
    }
    protected override Control? InitialFocusedControl => Picker?.PreferredFocus;
    public override void _Ready()
    {
        // The game's submenu stack can be inset. Size this page to the viewport in
        // the stack's coordinate system so drawing and hit testing share a transform.
        var parent = GetParent<Control>();
        var viewport = GetViewport();
        SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
        void Fit()
        {
            var bounds = parent.GetGlobalTransformWithCanvas().AffineInverse() * viewport.GetVisibleRect();
            Position = bounds.Position;
            Size = bounds.Size;
        }
        viewport.SizeChanged += Fit;
        parent.ItemRectChanged += Fit;
        TreeExiting += () =>
        {
            viewport.SizeChanged -= Fit;
            parent.ItemRectChanged -= Fit;
        };
        Fit();
    }

    public override void _Input(InputEvent input)
    {
        if (Visible && NModalContainer.Instance?.OpenModal == null)
        {
            if (input is InputEventJoypadButton || input is InputEventKey { Pressed: true, Keycode: Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down })
                DirectionalInput = true;
            else if (input is InputEventMouseButton { Pressed: true } || input is InputEventMouseMotion motion && motion.Relative.LengthSquared() > 0)
                DirectionalInput = false;
            Picker?.HandleInput(input);
        }
    }

    internal async Task<bool> Perform(NSubmenu host, Operation op, Func<Task<bool>> action)
    {
        if (_stack.Peek() != this) throw new InvalidOperationException("Archive is no longer active.");
        if (op is not (Operation.Start or Operation.Resume)) return await action();
        // Restore the game's host screen (it owns the loading overlay) before routing a slot.
        openingLobby = true;
        try
        {
            _stack.Pop();
            return await action();
        }
        catch
        {
            if (!GodotObject.IsInstanceValid(this)) throw;
            if (_stack.Peek() == host && NModalContainer.Instance?.OpenModal == null) _stack.Push(this);
            else QueueFree();
            throw;
        }
        finally { openingLobby = false; }
    }

    public override void OnSubmenuClosed()
    {
        base.OnSubmenuClosed();
        if (!openingLobby) QueueFree();
    }

    internal void Leave()
    {
        if (!GodotObject.IsInstanceValid(this)) return;
        if (_stack.Peek() == this) _stack.Pop();
        else QueueFree();
    }
}
